using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using OpenVisionLab.FirstInspection;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    internal static class HostOutputBundleSmokeSuite
    {
        internal static IEnumerable<SmokeCase> Cases()
        {
            yield return new SmokeCase("Host output DEV08 interrupted process remains incomplete and a new bundle recovers", TestInterruptedProcess);
            yield return new SmokeCase("Host output DEV08 failed publication preserves data and existing completed output", TestPublicationFailure);
        }

        internal static int InterruptedWriter(string directory, string pipeName)
        {
            HostOutputIdentity identity = Prepare(directory);
            HostOutputBundle.Publish(directory, identity, CancellationToken.None, () =>
            {
                using NamedPipeClientStream pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                pipe.Connect(10000); pipe.WriteByte(1); pipe.Flush();
                pipe.ReadByte(); // Parent kills only this owned child after observing durable manifest publication.
            });
            return 0;
        }

        private static void TestInterruptedProcess()
        {
            string root = NewRoot(), incomplete = Path.Combine(root, "interrupted"), recovered = Path.Combine(root, "recovered");
            string pipeName = "ovl-output-" + Guid.NewGuid().ToString("N");
            using NamedPipeServerStream pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            ProcessStartInfo start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach (string argument in new[] { "--host-output-interruption", incomplete, pipeName }) start.ArgumentList.Add(argument);
            using Process child = Process.Start(start);
            var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
            try
            {
                Require(pipe.WaitForConnectionAsync().Wait(15000), "Owned child did not reach publication barrier.");
                Require(pipe.ReadByte() == 1 && File.Exists(Path.Combine(incomplete, HostOutputBundle.ManifestName)) && !File.Exists(Path.Combine(incomplete, HostOutputBundle.MarkerName)), "The interruption point must be between manifest and marker.");
                child.Kill(true); Require(child.WaitForExit(10000), "Owned child failed to exit after termination.");
                Require(HostOutputBundle.Verify(incomplete, CancellationToken.None).Status == "Incomplete", "A killed writer must never appear complete.");
                HostOutputIdentity identity = Prepare(recovered);
                HostOutputBundle.Publish(recovered, identity, CancellationToken.None);
                Require(HostOutputBundle.Verify(recovered, CancellationToken.None).Status == "Complete", "A fresh directory must recover without overwriting the interrupted bundle.");
                File.WriteAllText(Path.Combine(root, "process-evidence.json"), JsonSerializer.Serialize(new { child.Id, child.ExitCode, ChildAssembly = Assembly.GetExecutingAssembly().Location, ChildSha256 = Hash(Assembly.GetExecutingAssembly().Location), Interrupted = incomplete, Recovered = recovered, Result = "Incomplete -> new Complete", PhysicalPowerLoss = "NotRun" }));
            }
            finally
            {
                if (!child.HasExited) { child.Kill(true); child.WaitForExit(10000); }
                File.WriteAllText(Path.Combine(root, "child.stdout.log"), stdout.GetAwaiter().GetResult());
                File.WriteAllText(Path.Combine(root, "child.stderr.log"), stderr.GetAwaiter().GetResult());
            }
        }

        private static void TestPublicationFailure()
        {
            string root = NewRoot(), output = Path.Combine(root, "write-failure");
            HostOutputIdentity identity = Prepare(output);
            RequireThrows<IOException>(() => HostOutputBundle.Publish(output, identity, CancellationToken.None, () => throw new IOException("authored publication failure")));
            Require(HostOutputBundle.Verify(output, CancellationToken.None).Status == "Incomplete", "Failure before the marker cannot publish completeness.");
            string canceled = Path.Combine(root, "canceled");
            HostOutputIdentity canceledIdentity = Prepare(canceled);
            using CancellationTokenSource cancel = new CancellationTokenSource();
            RequireThrows<OperationCanceledException>(() => HostOutputBundle.Publish(canceled, canceledIdentity, cancel.Token, cancel.Cancel));
            Require(HostOutputBundle.Verify(canceled, CancellationToken.None).Status == "Incomplete" && Directory.GetFiles(canceled, ".bundle-*.tmp").Length == 0, "Canceled publication must retain incomplete data without a marker or temporary file.");
            string valid = Path.Combine(root, "valid");
            HostOutputIdentity recovered = Prepare(valid); HostOutputBundle.Publish(valid, recovered, CancellationToken.None);
            string before = Hash(Path.Combine(valid, HostOutputBundle.MarkerName));
            RequireThrows<IOException>(() => HostOutputBundle.Publish(valid, recovered, CancellationToken.None));
            Require(Hash(Path.Combine(valid, HostOutputBundle.MarkerName)) == before && HostOutputBundle.Verify(valid, CancellationToken.None).Status == "Complete", "An existing completed output must survive duplicate publication.");
        }

        private static string NewRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "host-output-" + Guid.NewGuid().ToString("N"));
            Require(Path.GetPathRoot(root).Equals(@"D:\", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(@"D:\"), "Host output test files must be on D:.");
            Directory.CreateDirectory(root); Console.WriteLine("Host output evidence: " + root); return root;
        }

        private static HostOutputIdentity Prepare(string root)
        {
            Directory.CreateDirectory(root);
            JsonSerializerOptions json = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            FrameSettings settings = new FrameSettings("settings", 3, 2, 4, FramePixelFormat.Gray8, 1, 0, modelRevision: "model");
            FrameTicket ticket = new FrameTicket("camera", "session", 1, "shot", "trigger", settings, "command");
            FrameContext context = new FrameContext(ticket, "frame", 1, 1, "clock");
            byte[] raw = { 1, 2, 3, 99, 4, 5, 6, 99 };
            FrameSnapshot snapshot = new FrameSnapshot(context, raw);
            foreach (string file in new[] { "shot.raw", "teach.raw", "source.raw" }) File.WriteAllBytes(Path.Combine(root, file), raw);
            File.WriteAllBytes(Path.Combine(root, "shot.gray8"), snapshot.CreateGray8()); File.WriteAllBytes(Path.Combine(root, "shot.rgba"), snapshot.CreatePreviewRgba());
            string sourceHash = Hash(Path.Combine(root, "source.raw"));
            object profile = new { CameraId = "camera", SettingsRevision = "settings", ModelRevision = "model", Width = 3, Height = 2, Stride = 4, SourceSha256 = sourceHash };
            File.WriteAllText(Path.Combine(root, "confirmed-host.json"), JsonSerializer.Serialize(profile, json));
            string profileHash = Hash(Path.Combine(root, "confirmed-host.json"));
            File.WriteAllText(Path.Combine(root, "teach.json"), JsonSerializer.Serialize(new { Context = context, SettingsRevision = "settings", ModelRevision = "model", RawSha256 = sourceHash }, json));
            string teachingHash = Hash(Path.Combine(root, "teach.json"));
            object Artifact(string name) => new { Path = Path.Combine(root, name), Sha256 = Hash(Path.Combine(root, name)) };
            File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { SchemaVersion = 2, CommandId = "command", ProfileSha256 = profileHash, RestoredProfileSha256 = profileHash, InputSha256 = sourceHash, Settings = profile,
                Teaching = new { Sha256 = teachingHash }, Outcomes = new[] { new { CommandId = "command", ShotId = "shot", Ticket = ticket, Context = context } },
                Artifacts = new[] { new { ShotId = "shot", Raw = Artifact("shot.raw"), Gray8 = Artifact("shot.gray8"), PreviewRgba = Artifact("shot.rgba") } } }, json));
            return new HostOutputIdentity("command", new[] { ticket.ShotId }, "camera", "settings", "model", profileHash, profileHash, teachingHash, sourceHash);
        }
        private static string Hash(string path) { using FileStream input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)); }
    }
}
