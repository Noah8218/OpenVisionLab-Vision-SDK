using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.FrameReplay.Services;
using OpenVisionLab.FrameReplay.ViewModels;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class FrameReplaySmokeSuite
    {
        private sealed class CallbackProgress(Action<ReplayFrame> callback) : IProgress<ReplayFrame> { public void Report(ReplayFrame value) => callback(value); }
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Replay DEV13 shared profile and setup save reload reopen never inspect implicitly", TestSetup);
            yield return new SmokeCase("Replay DEV13 single continuous cancellation duplicate Start and retained snapshots", TestReplay);
            yield return new SmokeCase("Replay DEV13 incomplete Stop retains inspector and retries before restart", TestPendingShutdown);
        }
        private static string Prepare()
        {
            string root = Path.Combine(Path.GetTempPath(), "replay-" + Guid.NewGuid().ToString("N"));
            Require(Path.GetPathRoot(root).Equals(@"D:\", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(@"D:\"), "Replay fixtures must remain on D:.");
            Directory.CreateDirectory(root);
            const int width = 65, height = 49, stride = 133;
            byte[] raw = new byte[stride * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                ushort value = (ushort)Math.Round((20 + 200 / (1 + Math.Exp(-(y - 24.25) / .7))) * 256);
                raw[y * stride + 2 * x] = (byte)value; raw[y * stride + 2 * x + 1] = (byte)(value >> 8);
            }
            File.WriteAllBytes(Path.Combine(root, "source.raw"), raw);
            ReplayProfile profile = new ReplayProfile(1, "Replay", "settings", "horizontal-caliper-v1", width, height, stride, FramePixelFormat.Gray16LittleEndian, 1D / 256, 0, null, 0, 4, raw.Length * 4L, FrameRunMode.SingleShot, "source.raw", Convert.ToHexString(SHA256.HashData(raw)), 5000);
            string path = Path.Combine(root, "host.json"); ReplayProfileStore.SaveNew(path, profile, CancellationToken.None);
            Console.WriteLine("Replay evidence: " + root); return path;
        }
        private static void TestSetup()
        {
            string path = Prepare();
            using Process process = Process.GetCurrentProcess();
            int before = process.Modules.Cast<ProcessModule>().Count(m => m.ModuleName.Equals("OpenCvSharpExtern.dll", StringComparison.OrdinalIgnoreCase));
            ReplayViewModel first = new ReplayViewModel(new FrameReplayRunner(), path);
            first.LoadCommand.ExecuteAsync().GetAwaiter().GetResult();
            Require(!first.HasError && first.LatestFrame == null && first.RunCommand.CanExecute(null) && !first.StopCommand.CanExecute(null), "Profile restore must expose a ready state without execution.");
            first.SelectedMode = FrameRunMode.Continuous; first.Diagnostics = false;
            first.SaveSetupCommand.ExecuteAsync().GetAwaiter().GetResult();
            Require(!first.HasError && File.Exists(ReplaySetupStore.PathFor(path)), "Explicit setup save failed.");
            ReplayViewModel reopened = new ReplayViewModel(new FrameReplayRunner(), path);
            reopened.LoadCommand.ExecuteAsync().GetAwaiter().GetResult();
            Require(!reopened.HasError && reopened.SelectedMode == FrameRunMode.Continuous && !reopened.Diagnostics && reopened.LatestFrame == null && reopened.TeachingFrame == null, "Fresh ViewModel must restore visible settings without replay/teaching.");
            process.Refresh();
            int after = process.Modules.Cast<ProcessModule>().Count(m => m.ModuleName.Equals("OpenCvSharpExtern.dll", StringComparison.OrdinalIgnoreCase));
            Require(after == before, "Load/setup restoration must not load an OpenCV native runtime.");
            ReplayProfile changed = ReplayProfileStore.Load(path, CancellationToken.None) with { SettingsRevision = "changed" };
            string alternate = Path.Combine(Path.GetDirectoryName(path), "changed.json"); ReplayProfileStore.SaveNew(alternate, changed, CancellationToken.None);
            File.Copy(alternate, path, true); // Owned fixture; stale hash must be surfaced before reuse.
            ReplayViewModel stale = new ReplayViewModel(new FrameReplayRunner(), path); stale.LoadCommand.ExecuteAsync().GetAwaiter().GetResult();
            Require(stale.HasError && !stale.RunCommand.CanExecute(null) && stale.LatestFrame == null, "Stale setup must remain visible and block implicit reuse.");
            stale.ResetSetupCommand.ExecuteAsync().GetAwaiter().GetResult();
            Require(!stale.HasError && stale.SelectedMode == FrameRunMode.SingleShot && stale.Diagnostics && stale.RunCommand.CanExecute(null), "Explicit reset must restore profile defaults without running.");
        }
        private static void TestReplay()
        {
            string path = Prepare(); ReplayProfile profile = ReplayProfileStore.Load(path, CancellationToken.None); byte[] raw = ReplayProfileStore.ReadRaw(path, profile, CancellationToken.None);
            FrameReplayRunner runner = new FrameReplayRunner(); ReplayFrame retained = null;
            runner.RunAsync(profile, raw, FrameRunMode.SingleShot, true, new CallbackProgress(frame => retained = frame), CancellationToken.None).GetAwaiter().GetResult();
            Require(retained != null && retained.Outcome.Decision == "Pass" && retained.PreviewRgba.Where((value, index) => index % 4 == 3).All(value => value == 255), "Single replay must inspect and display an opaque owned frame.");
            byte[] snapshot = retained.Snapshot.CopyRaw();
            using CancellationTokenSource cancel = new CancellationTokenSource();
            using ManualResetEventSlim entered = new ManualResetEventSlim(), release = new ManualResetEventSlim();
            Task active = runner.RunAsync(profile, raw, FrameRunMode.Continuous, false, new CallbackProgress(frame => { entered.Set(); release.Wait(); }), cancel.Token);
            try
            {
                Require(entered.Wait(5000), "Continuous replay did not publish its first frame.");
                RequireThrows<InvalidOperationException>(() => runner.RunAsync(profile, raw, FrameRunMode.SingleShot, false, new CallbackProgress(_ => { }), CancellationToken.None));
                cancel.Cancel(); release.Set(); RequireThrows<OperationCanceledException>(() => active.GetAwaiter().GetResult());
            }
            finally { release.Set(); cancel.Cancel(); try { active.GetAwaiter().GetResult(); } catch (OperationCanceledException) { } }
            Require(!runner.HasPendingShutdown && retained.Snapshot.CopyRaw().SequenceEqual(snapshot) && retained.Evidence.Measurement.MeasurementEstablished, "Cancellation or another replay mutated retained teaching/display evidence.");
        }
        private static void TestPendingShutdown()
        {
            string path = Prepare(); ReplayProfile profile = ReplayProfileStore.Load(path, CancellationToken.None); byte[] raw = ReplayProfileStore.ReadRaw(path, profile, CancellationToken.None);
            using ManualResetEventSlim entered = new ManualResetEventSlim(), release = new ManualResetEventSlim();
            using CancellationTokenSource cancel = new CancellationTokenSource();
            FrameReplayRunner runner = new FrameReplayRunner(TimeSpan.FromMilliseconds(80), () => { entered.Set(); release.Wait(); });
            Task active = runner.RunAsync(profile, raw, FrameRunMode.SingleShot, true, new CallbackProgress(_ => { }), cancel.Token);
            try
            {
                Require(entered.Wait(5000), "Replay worker did not enter the owner barrier.");
                cancel.Cancel(); RequireThrows<InvalidOperationException>(() => active.GetAwaiter().GetResult());
                Require(runner.HasPendingShutdown, "Timed-out replay must retain its worker/inspector owner.");
                object inspector = typeof(FrameReplayRunner).GetField("pendingInspector", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runner);
                Require(!(bool)inspector.GetType().GetField("disposed", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(inspector), "An active inspector was prematurely disposed.");
                RequireThrows<InvalidOperationException>(() => runner.RunAsync(profile, raw, FrameRunMode.SingleShot, false, new CallbackProgress(_ => { }), CancellationToken.None));
                release.Set(); Require(runner.RetryShutdownAsync().GetAwaiter().GetResult() && !runner.HasPendingShutdown, "Explicit Stop retry must release the terminated owner.");
            }
            finally { release.Set(); try { active.GetAwaiter().GetResult(); } catch (InvalidOperationException) { } runner.RetryShutdownAsync().GetAwaiter().GetResult(); }
        }
    }
}
