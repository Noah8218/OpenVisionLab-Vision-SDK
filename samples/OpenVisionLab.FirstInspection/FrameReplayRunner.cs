#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisionLab.FirstInspection;

internal sealed record ReplayFrame(FrameSnapshot Snapshot, byte[] PreviewRgba, CaliperFrameEvidence Evidence, HostOutcome Outcome, long RawReservedBytes, int OutstandingItems);

// Replay is a Host adapter. It never changes the inspection queue to latest-only; only the View's preview is replaced.
internal sealed class FrameReplayRunner
{
    private readonly object gate = new object();
    private FrameSession? pendingSession;
    private CaliperFrameInspector? pendingInspector;
    private int running;
    private readonly TimeSpan stopTimeout;
    private readonly Action? inspectionCheckpoint;
    internal FrameReplayRunner(TimeSpan? stopTimeout = null, Action? inspectionCheckpoint = null)
    {
        this.stopTimeout = stopTimeout ?? TimeSpan.FromSeconds(5);
        if (this.stopTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(stopTimeout));
        this.inspectionCheckpoint = inspectionCheckpoint;
    }
    internal bool HasPendingShutdown { get { lock (gate) return pendingSession != null; } }

    internal Task RunAsync(ReplayProfile profile, byte[] raw, FrameRunMode mode, bool diagnostics, IProgress<ReplayFrame> progress, CancellationToken token)
    {
        if (HasPendingShutdown || Interlocked.CompareExchange(ref running, 1, 0) != 0) throw new InvalidOperationException("Complete the current replay and retained shutdown before another Start.");
        return Task.Run(async () =>
        {
            CaliperFrameInspector? inspector = null;
            FrameSession? session = null;
            Exception? failure = null;
            try
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    inspector = new CaliperFrameInspector(profile.Calibration, diagnostics);
                    session = new FrameSession(profile.CameraId, profile.MaximumItems, profile.MaximumRawBytes, (frame, cancellation) => { inspectionCheckpoint?.Invoke(); return inspector.Inspect(frame, cancellation); });
                    session.UpdateSettings(profile.Validate()); session.Connect(); session.Start(mode, token);
                    long sequence = 0;
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        if (!session.TryTrigger("replay-" + sequence, out FrameTicket? ticket, out string reason)) throw new InvalidOperationException("Replay trigger rejected: " + reason);
                        if (!session.Receive(ticket, raw, "replay-frame-" + sequence, sequence, sequence, "synthetic-replay-clock")) token.ThrowIfCancellationRequested();
                        if (!session.WaitForOutcomes(TimeSpan.FromSeconds(10), token)) throw new TimeoutException("Replay terminal wait exceeded its deadline.");
                        FrameTerminal terminal = session.DrainOutcomes().Single();
                        if (terminal.Frame == null || terminal.Inspection.Evidence is not CaliperFrameEvidence evidence)
                            throw new InvalidDataException(terminal.Inspection.Outcome.ErrorMessage ?? "Replay did not produce a frame inspection.");
                        progress.Report(new ReplayFrame(terminal.Frame, terminal.Frame.CreatePreviewRgba(), evidence, terminal.Inspection.Outcome, session.OutstandingBytes, session.OutstandingItems));
                        sequence++;
                        if (mode == FrameRunMode.Continuous) await Task.Delay(100, token).ConfigureAwait(false); // Display pacing, not a production camera/takt contract.
                    } while (mode == FrameRunMode.Continuous);
                }
                catch (Exception error) { failure = error; }
                if (session == null) inspector?.Dispose();
                else
                {
                    FrameStopResult stopped = session.Stop(stopTimeout);
                    if (!stopped.Complete)
                    {
                        lock (gate) { pendingSession = session; pendingInspector = inspector; }
                        throw new InvalidOperationException("Shutdown is incomplete; in-use owners are retained. Retry Stop: " + stopped.OutstandingOwner, failure);
                    }
                    inspector?.Dispose(); session.Disconnect(TimeSpan.FromSeconds(1)); session.Dispose();
                    if (stopped.Error != null) throw failure == null ? new InvalidOperationException("Replay shutdown failed.", stopped.Error) : new AggregateException("Replay and shutdown failed.", failure, stopped.Error);
                }
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            }
            finally { Interlocked.Exchange(ref running, 0); }
        }, CancellationToken.None); // Always enter cleanup, including pre-cancellation.
    }

    internal Task<bool> RetryShutdownAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            if (pendingSession == null) return true;
            FrameStopResult stopped = pendingSession.Stop(stopTimeout);
            if (!stopped.Complete) return false;
            pendingInspector?.Dispose(); pendingSession.Disconnect(TimeSpan.FromSeconds(1)); pendingSession.Dispose();
            pendingSession = null; pendingInspector = null;
            if (stopped.Error != null) throw new InvalidOperationException("Retained replay shutdown failed.", stopped.Error);
            return true;
        }
    });
}
