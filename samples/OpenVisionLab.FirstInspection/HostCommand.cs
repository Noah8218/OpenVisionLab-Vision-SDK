using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

// Files and synthetic acquisition are consumer responsibilities. This opt-in console route
// does not connect to hardware, change equipment state, or introduce a camera/UI SDK.
internal static class HostCommand
{
    internal const string Usage = "host prepare <new-directory> | host load <host.json> | host run <host.json> <new-output-directory> | host verify-output <output-directory> | host retry <host.json> <original-command-id> <new-output-directory> | host bind-calibration <host.json> <calibration.json> <new-profile-beside-source.json> | host reset-calibration <host.json> <new-profile-beside-source.json>. Binding/reset restores settings only. Retry never replaces old output. Device-free simulation; no machine OK.";
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        WriteIndented = true, IncludeFields = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static int Run(List<string> args, CancellationToken token, string commandId)
    {
        if (args.Count == 3 && args[1] == "verify-output")
        {
            HostOutputVerification verification;
            try { verification = HostOutputBundle.Verify(args[2], token); }
            catch (Exception error) { error.Data["FailureStage"] = "VerifyOutput"; throw; }
            HostOutcome outcome = verification.Status == "Complete" ? HostOutcome.Completed(false, true)
                : verification.Status == "Incomplete" ? HostOutcome.Completed(false, false).WithFailure("VerifyOutput", "BundleIncomplete", null, verification.Reason)
                : HostOutcome.Faulted().WithFailure("VerifyOutput", "BundleCorrupt", verification.ErrorType, verification.Reason);
            Write(new { Status = verification.Status, Outcome = outcome, Bundle = verification, InspectionPerformed = false, MachineDecision = "NotProvided" }, commandId);
            return HostOutcome.ExitCode(outcome);
        }
        if (args.Count == 3 && args[1] == "prepare")
        {
            string directory = Path.GetFullPath(args[2]);
            if (Directory.Exists(directory) || File.Exists(directory)) throw new ArgumentException("Choose a new Host preparation directory.");
            const int width = 65, height = 49, stride = width * 2 + 3;
            byte[] raw = new byte[stride * height];
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = width * 2; x < stride; x++) raw[y * stride + x] = 0xA5;
            }
            // A smooth sigmoid supplies an isolated derivative peak; padding remains original raw data.
            for (int y = 0; y < height; y++)
            {
                ushort value = (ushort)Math.Round((20 + 200 / (1 + Math.Exp(-(y - 24.25) / .7))) * 256, MidpointRounding.AwayFromZero);
                for (int x = 0; x < width; x++) { raw[y * stride + x * 2] = (byte)value; raw[y * stride + x * 2 + 1] = (byte)(value >> 8); }
            }
            ReplayProfile profile = new ReplayProfile(1, "SimulatedCamera-A", "settings-v1", "horizontal-caliper-v1", width, height, stride, FramePixelFormat.Gray16LittleEndian, 1.0 / 256, 0, null, 0, 4, raw.Length * 4L, FrameRunMode.Continuous, "source.raw", Hash(raw), 5000);
            _ = profile.Validate();
            Directory.CreateDirectory(directory);
            string source = Path.Combine(directory, profile.SourceFile), path = Path.Combine(directory, "host.json");
            HostOutputBundle.WriteNew(source, raw, token);
            ReplayProfileStore.SaveNew(path, profile, token);
            Write(new { Status = "HostPrepared", Profile = path, ProfileSha256 = HashFile(path), Source = source, SourceSha256 = HashFile(source), Settings = profile, Connected = false, Started = false, ProbePerformed = false, InspectionPerformed = false }, commandId);
            return 0;
        }
        if (args.Count == 3 && args[1] == "load")
        {
            string path = Path.GetFullPath(args[2]);
            ReplayProfile profile = ReplayProfileStore.Load(path, token);
            Write(new { Status = "HostLoadedOnly", Settings = profile, ProfileSha256 = HashFile(path), Connected = false, Started = false, ProbePerformed = false, InspectionPerformed = false }, commandId);
            return 0;
        }
        if (args.Count == 4 && args[1] == "run") return Inspect(Path.GetFullPath(args[2]), Path.GetFullPath(args[3]), token, commandId);
        if (args.Count == 4 && args[1] == "reset-calibration")
        {
            string source = Path.GetFullPath(args[2]), destination = Path.GetFullPath(args[3]);
            if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Save the reset profile beside its source.raw.");
            ReplayProfile reset = ReplayProfileStore.Load(source, token) with { Version = 1, Calibration = null, CalibrationId = null, CalibrationRevision = null };
            ReplayProfileStore.SaveNew(destination, reset, token);
            Write(new { Status = "CalibrationResetOnly", Profile = destination, Settings = reset, InspectionPerformed = false, ProbePerformed = false }, commandId);
            return 0;
        }
        if (args.Count == 5 && args[1] == "bind-calibration")
        {
            ReplayProfile original = ReplayProfileStore.Load(Path.GetFullPath(args[2]), token);
            string calibrationPath = Path.GetFullPath(args[3]);
            if (!File.Exists(calibrationPath) || new FileInfo(calibrationPath).Length > 64 * 1024) throw new InvalidDataException("Calibration file is missing or exceeds its size limit.");
            SimilarityCalibration calibration = JsonSerializer.Deserialize<SimilarityCalibration>(File.ReadAllBytes(calibrationPath), Json) ?? throw new InvalidDataException("Calibration is empty.");
            if (!calibration.TryValidate(out string reason)) throw new InvalidDataException(reason);
            string destination = Path.GetFullPath(args[4]);
            if (!string.Equals(Path.GetDirectoryName(destination), Path.GetDirectoryName(Path.GetFullPath(args[2])), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Save the bound profile beside its source.raw; copying a profile alone does not move its acquisition input.");
            ReplayProfile bound = original with { Version = 2, Calibration = calibration, CalibrationId = calibration.CalibrationId, CalibrationRevision = calibration.Revision };
            ReplayProfileStore.SaveNew(destination, bound, token);
            Write(new { Status = "CalibrationBoundOnly", Profile = destination, Settings = bound, InspectionPerformed = false, ProbePerformed = false, PhysicalAccuracy = "NotVerified" }, commandId);
            return 0;
        }
        if (args.Count == 5 && args[1] == "retry" && Guid.TryParseExact(args[3], "N", out _)) return Inspect(Path.GetFullPath(args[2]), Path.GetFullPath(args[4]), token, commandId, args[3]);
        throw new ArgumentException("Usage: " + Usage);
    }

    private static int Inspect(string profilePath, string output, CancellationToken token, string commandId, string? retryOfCommandId = null)
    {
        ReplayProfile profile = ReplayProfileStore.Load(profilePath, token);
        FrameSettings settings = profile.Validate();
        if (Directory.Exists(output) || File.Exists(output)) throw new ArgumentException("Choose a new Host output directory; existing outputs are never replaced.");
        string sourcePath = Path.Combine(Path.GetDirectoryName(profilePath)!, profile.SourceFile);
        byte[] source = ReplayProfileStore.ReadRaw(profilePath, profile, token);
        _ = Cv2.GetVersionString(); // Native loading happens only in the explicit run route.
        CaliperFrameInspector tool = new CaliperFrameInspector(profile.Calibration);
        FrameSession session = new FrameSession(profile.CameraId, profile.MaximumItems, profile.MaximumRawBytes, (frame, cancellation) =>
        {
            Console.Error.WriteLine("HostInspectionStarted|CommandId=" + commandId + "|ShotId=" + frame.Context.ShotId);
            return tool.Inspect(frame, cancellation);
        }, commandId);
        bool stopped = false, released = false;
        FrameStopResult? shutdown = null;
        Exception? failure = null;
        List<FrameTicket> acceptedTickets = new List<FrameTicket>();
        List<FrameTerminal> outcomes = new List<FrameTerminal>();
        List<object> artifacts = new List<object>();
        FrameTeaching? teaching = null;
        FrameSnapshot? display = null;
        try
        {
            session.UpdateSettings(settings);
            session.Connect();
            long generation = session.Start(profile.Mode, token);
            if (session.Start(profile.Mode, token) != generation) throw new InvalidOperationException("Duplicate Start changed the active generation.");
            int count = profile.Mode == FrameRunMode.SingleShot ? 1 : 3;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!session.TryTrigger("trigger-" + i, out FrameTicket? ticket, out string reason))
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Explicit trigger rejected: " + reason);
                }
                acceptedTickets.Add(ticket);
                byte[] borrowed = (byte[])source.Clone();
                if (!session.Receive(ticket, borrowed, "simulated-frame-" + i, i, 1000 - i, "simulated-clock-A"))
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Simulated callback rejected.");
                }
                Array.Fill(borrowed, (byte)0xEE); // Producer reuses its borrowed buffer immediately after callback return.
                if (!session.WaitForOutcomes(TimeSpan.FromSeconds(10), token)) throw new InvalidOperationException("Inspection did not produce its correlated terminal outcome.");
                if (i == 0) teaching = session.SelectTeachFrame(ticket.ShotId, profile.ModelRevision);
                display = session.LatestDisplay;
                FrameTerminal[] terminal = session.DrainOutcomes();
                if (terminal.Length != 1 || terminal[0].Ticket.ShotId != ticket.ShotId) throw new InvalidOperationException("Terminal shot correlation differs.");
                outcomes.Add(terminal[0]);
            }
            shutdown = session.Stop(TimeSpan.FromSeconds(10));
            stopped = shutdown.Complete;
            if (!stopped || shutdown.Error != null) throw new InvalidOperationException("Shutdown failed: " + shutdown.OutstandingOwner, shutdown.Error);
            tool.Dispose();
            session.Disconnect(TimeSpan.FromSeconds(1));
            session.Dispose(); released = true;
            try { Directory.CreateDirectory(output); } catch (Exception error) { error.Data["FailureStage"] = "Save"; throw; }
            foreach (FrameTerminal terminal in outcomes)
            {
                token.ThrowIfCancellationRequested();
                FrameSnapshot frame = terminal.Frame!;
                string prefix = Path.Combine(output, frame.Context.ShotId);
                string raw = prefix + ".raw", gray = prefix + ".gray8", preview = prefix + ".rgba";
                HostOutputBundle.WriteNew(raw, frame.CopyRaw(), token); HostOutputBundle.WriteNew(gray, frame.CreateGray8(), token); HostOutputBundle.WriteNew(preview, frame.CreatePreviewRgba(), token);
                artifacts.Add(new { frame.Context.ShotId, Raw = new { Path = raw, Sha256 = HashFile(raw), IncludesRowPadding = true }, Gray8 = new { Path = gray, Sha256 = HashFile(gray) }, PreviewRgba = new { Path = preview, Sha256 = HashFile(preview), Alpha = 255 } });
            }
            string teachRaw = Path.Combine(output, "teach.raw"), teachPath = Path.Combine(output, "teach.json");
            HostOutputBundle.WriteNew(teachRaw, teaching!.Frame.CopyRaw(), token);
            HostOutputBundle.WriteNew(teachPath, JsonSerializer.SerializeToUtf8Bytes(new { teaching.Frame.Context, teaching.ModelRevision, teaching.SettingsRevision, Raw = teachRaw, RawSha256 = HashFile(teachRaw) }, Json), token);
            string restored = Path.Combine(output, "confirmed-host.json");
            HostOutputBundle.WriteNew(Path.Combine(output, profile.SourceFile), source, token);
            ReplayProfileStore.SaveNew(restored, profile, token);
            bool measured = outcomes.All(o => o.Inspection.MeasurementEstablished), accepted = outcomes.All(o => o.Inspection.Execution == "Completed" && o.Inspection.Decision == "Pass");
            HostOutcome summary = HostOutcome.Summarize(outcomes.Select(o => o.Inspection.Outcome));
            object report = new
            {
                SchemaVersion = 2, CommandId = commandId, RetryOfCommandId = retryOfCommandId, ShotId = (string?)null, Outcome = summary, Status = accepted ? "HostInspected" : "HostInspectionFailed", Mode = profile.Mode, Producer = "DeviceFreeSimulation", Input = sourcePath, InputSha256 = Hash(source),
                ProfileSha256 = HashFile(profilePath), Settings = profile, Outcomes = outcomes.Select(TerminalReport),
                Display = display!.Context, Teaching = new { teaching.Frame.Context, teaching.ModelRevision, teaching.SettingsRevision, Path = teachPath, Sha256 = HashFile(teachPath) }, Artifacts = artifacts,
                RestoredProfile = restored, RestoredProfileSha256 = HashFile(restored), session.AcceptedCount, session.TerminalCount, session.RejectedCount, session.DisplayDroppedCount,
                ShutdownComplete = stopped, InspectionPerformed = true, MeasurementEstablished = measured, MachineDecision = "NotProvided", Units = "source-pixels", ComputeSession = "NotRequiredByCpuCaliper",
                Packages = Program.PackageIdentities(), NativeRuntimes = Program.NativeIdentities(), Unverified = "Real camera/driver/firmware, hardware timing and physical metrology; no UI framework is implemented."
            };
            string reportPath = Path.Combine(output, "result.json");
            token.ThrowIfCancellationRequested();
            HostOutputBundle.WriteNew(reportPath, System.Text.Encoding.UTF8.GetBytes(HostOutcome.Serialize(report, commandId, null, Json)), token);
            try { HostOutputBundle.Publish(output, new HostOutputIdentity(commandId, outcomes.Select(o => o.ShotId).ToArray(), profile.CameraId, profile.SettingsRevision, profile.ModelRevision, HashFile(profilePath), HashFile(restored), HashFile(teachPath), profile.SourceSha256, retryOfCommandId), token); }
            catch (Exception error) { error.Data["FailureStage"] = "Save"; throw; }
            Write(report, commandId);
            return HostOutcome.ExitCode(summary);
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            if (!released)
            {
                shutdown ??= session.Stop(TimeSpan.FromSeconds(10));
                stopped = shutdown.Complete;
                outcomes.AddRange(session.DrainOutcomes());
                if (stopped) { tool.Dispose(); session.Disconnect(TimeSpan.FromSeconds(1)); session.Dispose(); released = true; }
                else Console.Error.WriteLine("Host shutdown incomplete|CommandId=" + commandId + "; in-use Tool retained: " + shutdown.OutstandingOwner);
            }
            if (failure != null)
            {
                HostOutcome commandCause = failure is OperationCanceledException && token.IsCancellationRequested
                    ? HostOutcome.Canceled().WithFailure(failure.Data["FailureStage"] as string ?? "Cancellation", "Canceled", failure.GetType().FullName, failure.Message)
                    : HostOutcome.Faulted(failure.Data["FailureStage"] as string ?? "InputOrExecution", failure);
                HostCommandFailure.Capture(failure, outcomes.Select(o => o.Inspection.Outcome), commandCause);
                // Preserve accepted/terminal identities even when cancellation or saving leaves no result file.
                failure.Data["HostContext"] = JsonSerializer.SerializeToElement(new
                {
                    CommandId = commandId, AcceptedTickets = acceptedTickets, Outcomes = outcomes.Select(TerminalReport),
                    session.AcceptedCount, session.TerminalCount, ShutdownComplete = stopped,
                    OutstandingOwner = shutdown?.OutstandingOwner, ShutdownErrorType = shutdown?.Error?.GetBaseException().GetType().FullName,
                    ShutdownErrorMessage = shutdown?.Error?.GetBaseException().Message
                }, Json);
            }
        }
    }

    private static object TerminalReport(FrameTerminal shot) => new { SchemaVersion = 2, shot.CommandId, shot.ShotId, shot.Ticket, Context = shot.Frame?.Context, Outcome = shot.Inspection };

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string HashFile(string path) { using FileStream stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static void Write(object report, string commandId) => HostOutcome.Write(report, commandId, null, Json);
}
