#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.FrameReplay.Commands;
using OpenVisionLab.FrameReplay.Services;

namespace OpenVisionLab.FrameReplay.ViewModels;

internal sealed class ReplayViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly JsonSerializerOptions ProfileJson = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly FrameReplayRunner runner;
    private readonly List<AsyncCommand> commands = new List<AsyncCommand>();
    private ReplayProfile? profile;
    private byte[]? raw;
    private string loadedPath = "", loadedHash = "", profilePath, profileDetails = "", status = "프로필을 불러온 뒤 재생하세요.";
    private FrameRunMode selectedMode = FrameRunMode.SingleShot;
    private bool diagnostics = true, loading, running, stopping, closing, staleSetup, canClose, hasError;
    private ReplayFrame? latestFrame, teachingFrame;
    private CancellationTokenSource? cancellation;
    private Task? replayTask, ioTask;
    private int runIdentity;

    internal ReplayViewModel(FrameReplayRunner runner, string initialProfile)
    {
        this.runner = runner; profilePath = initialProfile;
        AsyncCommand Command(Func<Task> execute, Func<bool> allowed)
        {
            AsyncCommand command = new AsyncCommand(execute, allowed, Fail); commands.Add(command); return command;
        }
        LoadCommand = Command(LoadAsync, () => !IsWorking && !runner.HasPendingShutdown && !string.IsNullOrWhiteSpace(ProfilePath));
        RunCommand = Command(RunAsync, () => IsCurrentProfile && !IsWorking && !staleSetup && !runner.HasPendingShutdown);
        StopCommand = Command(StopAsync, () => !stopping && (running || runner.HasPendingShutdown));
        TeachCommand = Command(() => { TeachingFrame = LatestFrame; Status = "현재 표시 프레임을 티칭용으로 고정했습니다. 자동 학습은 실행하지 않습니다."; return Task.CompletedTask; }, () => LatestFrame != null && !loading && !closing);
        SaveSetupCommand = Command(SaveSetupAsync, () => IsCurrentProfile && !IsWorking && !staleSetup);
        ResetSetupCommand = Command(ResetSetupAsync, () => IsCurrentProfile && !IsWorking);
        CloseCommand = Command(CloseAsync, () => !closing && !CanClose);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string ProfilePath { get => profilePath; set { profilePath = value; Changed(); Refresh(); } }
    public string ProfileDetails { get => profileDetails; private set { profileDetails = value; Changed(); } }
    public string Status { get => status; private set { status = value; Changed(); } }
    public bool HasError { get => hasError; private set { hasError = value; Changed(); } }
    public bool IsWorking => loading || running || stopping || closing;
    public bool CanEdit => !IsWorking;
    public bool CanClose { get => canClose; private set { canClose = value; Changed(); } }
    public FrameRunMode[] Modes { get; } = Enum.GetValues<FrameRunMode>();
    public FrameRunMode SelectedMode { get => selectedMode; set { selectedMode = value; Changed(); } }
    public bool Diagnostics { get => diagnostics; set { diagnostics = value; Changed(); } }
    public ReplayFrame? LatestFrame { get => latestFrame; private set { latestFrame = value; Changed(); Changed(nameof(LatestSummary)); Changed(nameof(DiagnosticLabels)); Refresh(); } }
    public ReplayFrame? TeachingFrame { get => teachingFrame; private set { teachingFrame = value; Changed(); Changed(nameof(TeachingSummary)); } }
    public string[] DiagnosticLabels => LatestFrame?.Evidence.Overlays.Where(o => o.Label.StartsWith("Caliper station ", StringComparison.Ordinal) || o.Label.StartsWith("Caliper fitted line", StringComparison.Ordinal)).Select(o => o.Label).ToArray() ?? Array.Empty<string>();
    public string LatestSummary => LatestFrame == null ? "재생 전 · 설비 판정 NotProvided" : FormattableString.Invariant($"{LatestFrame.Snapshot.Context.FrameId} · Shot {LatestFrame.Snapshot.Context.ShotId}\n실행 {LatestFrame.Outcome.Execution} · 품질 {LatestFrame.Outcome.Decision} · 설비 판정 NotProvided\n픽셀 기하 {(LatestFrame.Evidence.Measurement?.MeasurementEstablished == true ? "성립" : "미성립")} · 물리 변환 {LatestFrame.Evidence.Physical.Evaluation} {LatestFrame.Evidence.Physical.Unit}\nHost 예약 {LatestFrame.RawReservedBytes:N0} bytes / {LatestFrame.OutstandingItems} items");
    public string TeachingSummary => TeachingFrame == null ? "선택한 티칭 프레임이 없습니다." : "고정 Shot " + TeachingFrame.Snapshot.Context.ShotId + "\n모델 " + TeachingFrame.Snapshot.Context.ModelRevision + " · 표시 프레임이 바뀌어도 보존됩니다.";
    public AsyncCommand LoadCommand { get; }
    public AsyncCommand RunCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand TeachCommand { get; }
    public AsyncCommand SaveSetupCommand { get; }
    public AsyncCommand ResetSetupCommand { get; }
    public AsyncCommand CloseCommand { get; }
    private bool IsCurrentProfile => profile != null && string.Equals(ProfilePath, loadedPath, StringComparison.OrdinalIgnoreCase);

    private async Task LoadAsync()
    {
        loading = true; HasError = false; Status = "프로필과 raw 스냅샷을 읽는 중입니다. 검사는 실행하지 않습니다."; Refresh();
        try
        {
            string path = Path.GetFullPath(ProfilePath);
            var task = Task.Run(() =>
            {
                ReplayProfile loaded = ReplayProfileStore.Load(path, CancellationToken.None);
                byte[] snapshot = ReplayProfileStore.ReadRaw(path, loaded, CancellationToken.None);
                ReplaySetup? setup = null; string warning = "";
                try { setup = ReplaySetupStore.Load(path); } catch (Exception error) when (error is InvalidDataException || error is IOException || error is JsonException || error is UnauthorizedAccessException) { warning = error.Message; }
                return (loaded, snapshot, setup, warning, hash: ReplaySetupStore.Hash(path));
            });
            ioTask = task; var value = await task;
            profile = value.loaded; raw = value.snapshot; loadedPath = path; loadedHash = value.hash; ProfilePath = path;
            SelectedMode = value.setup?.Mode ?? profile.Mode; Diagnostics = value.setup?.Diagnostics ?? true;
            staleSetup = value.warning.Length != 0; HasError = staleSetup;
            ProfileDetails = JsonSerializer.Serialize(profile, ProfileJson);
            LatestFrame = null; TeachingFrame = null;
            Status = staleSetup ? value.warning + " 기본값 버튼으로 저장 설정을 초기화하세요. 재생은 시작되지 않았습니다." : "준비됨 — 설정과 입력을 복원했습니다. 재생 전입니다.";
        }
        finally { loading = false; ioTask = null; Refresh(); }
    }

    private async Task RunAsync()
    {
        if (profile == null || raw == null) return;
        running = true; HasError = false; Status = "실행 중 — 장비 없는 raw 재생입니다."; Refresh();
        int identity = ++runIdentity;
        cancellation = new CancellationTokenSource();
        Progress<ReplayFrame> progress = new Progress<ReplayFrame>(frame => { if (identity == runIdentity && !closing) LatestFrame = frame; });
        try
        {
            ioTask = Task.Run(() => { if (ReplaySetupStore.Hash(loadedPath) != loadedHash) throw new InvalidDataException("프로필 파일이 바뀌었습니다. 다시 불러오세요."); });
            await ioTask; ioTask = null;
            replayTask = runner.RunAsync(profile, raw, SelectedMode, Diagnostics, progress, cancellation.Token);
            await replayTask;
            Status = "완료 — 결과와 표시 프레임을 보존했습니다. 설비 판정은 제공하지 않습니다.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = "중지됨 — 진행 중 owner의 종료를 확인했습니다."; }
        finally { running = false; replayTask = null; ioTask = null; cancellation.Dispose(); cancellation = null; Refresh(); }
    }

    private async Task StopAsync()
    {
        stopping = true; Status = "중지 중 — 검사 worker와 callback 종료를 기다립니다."; Refresh();
        try
        {
            cancellation?.Cancel();
            Task? active = replayTask;
            if (active != null) { try { await active; } catch (OperationCanceledException) { } catch (Exception error) { Status = error.Message; HasError = true; } }
            if (runner.HasPendingShutdown && !await runner.RetryShutdownAsync()) { HasError = true; Status = "종료가 완료되지 않아 owner를 보존했습니다. 중지를 다시 시도하세요."; return; }
            Status = "중지됨 — 검사 owner가 종료되었습니다.";
        }
        finally { stopping = false; Refresh(); }
    }

    private async Task SaveSetupAsync()
    {
        if (profile == null) return;
        loading = true; Refresh();
        try
        {
            string path = loadedPath, expected = loadedHash; FrameRunMode mode = SelectedMode; bool show = Diagnostics;
            ioTask = Task.Run(() => { if (ReplaySetupStore.Hash(path) != expected) throw new InvalidDataException("프로필이 바뀌었습니다. 다시 불러오세요."); ReplaySetupStore.Save(path, mode, show); });
            await ioTask; Status = "재생 설정을 이 프로필 옆에 저장했습니다. 재생은 시작되지 않았습니다."; HasError = false;
        }
        finally { loading = false; ioTask = null; Refresh(); }
    }
    private async Task ResetSetupAsync()
    {
        if (profile == null) return;
        loading = true; Refresh();
        try { ioTask = Task.Run(() => ReplaySetupStore.Reset(loadedPath)); await ioTask; staleSetup = false; SelectedMode = profile.Mode; Diagnostics = true; HasError = false; Status = "기본 설정으로 복원했습니다. 재생 전입니다."; }
        finally { loading = false; ioTask = null; Refresh(); }
    }
    private async Task CloseAsync()
    {
        closing = true; Refresh();
        try
        {
            Task? pending = ioTask;
            if (pending != null) { try { await pending; } catch { /* The owning command reports its error. */ } }
            await StopAsync();
            if (!runner.HasPendingShutdown && !running) CanClose = true;
        }
        finally { closing = false; Refresh(); }
    }
    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        if (!CanClose) throw new InvalidOperationException("Replay shutdown is incomplete; the ViewModel retains its in-use owner.");
    }
    private void Fail(Exception error) { HasError = true; Status = "오류 — " + error.GetBaseException().Message; Refresh(); }
    private void Refresh() { Changed(nameof(IsWorking)); Changed(nameof(CanEdit)); foreach (AsyncCommand command in commands) command.Notify(); }
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
