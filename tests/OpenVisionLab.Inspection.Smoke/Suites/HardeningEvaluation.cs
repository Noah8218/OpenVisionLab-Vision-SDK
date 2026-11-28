using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Property;
using OpenVisionLab.Vision2D.Tool;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.Vision2D.Result;
using static OpenVisionLab.Inspection.Smoke.SmokeAssert;

namespace OpenVisionLab.Inspection.Smoke
{
    // Opt-in measurement path, separate from deterministic functional smoke.
    internal static class HardeningEvaluation
    {
        private const int Warmups = 3, Repeats = 30, SoakFrames = 200;
        private static readonly string[] CacheNames = { "rotatedModels", "scaledModels", "searchModels" };
        private static readonly string[] CacheArrayNames = { "OffsetXValues", "OffsetYValues", "UnitDxValues", "UnitDyValues" };
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

        internal static int Run(string directory, string imageManifest)
        {
            string root = Path.GetFullPath(directory);
            Require(root.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(root), "Choose a new D: study directory.");
            Directory.CreateDirectory(root);
            using Process process = Process.GetCurrentProcess();
            using Mat template = EdgePoseRefinementSmokeSuite.CreateTemplate();
            var native = process.Modules.Cast<ProcessModule>().Where(m => string.Equals(m.ModuleName, "OpenCvSharpExtern.dll", StringComparison.OrdinalIgnoreCase)).Select(m => new { m.FileName, Sha256 = Hash(m.FileName) }).ToArray();
            Require(native.Length == 1, "Expected exactly one loaded OpenCvSharpExtern native runtime after template creation.");
            Write(root, "plan.json", new
            {
                Warmups, Repeats, SoakFrames, FixedSeed = 8218, Threshold = 0.6,
                Percentile = "nearest-rank: sorted[ceil(p*N)-1]; no claim of stable tail latency from 30 samples",
                Timing = "external complete Execute including source/snapshot/metrics; internal Elapsed retained separately",
                SafetyPrivateGrowthBytes = 128L * 1024 * 1024, ProductionMemoryBudget = "not supplied",
                Scope = "bounded local regression/measurement, no field accuracy or production soak claim; no forced GC",
                Oracle = "authored affine pose and absent constant image; image crops have no independent field ground truth",
                TemplatePngSha256 = Convert.ToHexString(SHA256.HashData(template.ToBytes(".png", Array.Empty<int>()))),
                ImageManifestSha256 = Hash(imageManifest), AngleGrid = "-5,0,5 degrees", ScaleGrid = "0.95,1.0,1.05", SearchStep = 2,
                CacheBytes = "numeric array payload lower bound; excludes object headers, point lists and scaled models; process memory measured separately",
                CpuWorkers = Environment.ProcessorCount, Parallelism = "one serialized Tool; existing internal search policy",
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                Binaries = new[] { typeof(HardeningEvaluation).Assembly, typeof(EdgeBasedTemplateMatchingTool).Assembly, typeof(HeightMap3D).Assembly, typeof(Mat).Assembly }
                    .Select(a => new { a.FullName, a.Location, Sha256 = Hash(a.Location), Version = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion }).ToArray(),
                Native = native
            });
            var accuracy = new List<object>();
            var timing = new List<object>();
            foreach (bool refine in new[] { false, true })
            {
                using EdgeBasedTemplateMatchingTool tool = EdgePoseRefinementSmokeSuite.CreateTool(template, refine);
                foreach (string condition in new[] { "exact", "off-grid", "brightness", "noise", "occlusion", "absent", "repeated", "cropped" })
                {
                    double angle = condition == "off-grid" ? 2.5 : 0;
                    double scale = condition == "off-grid" ? 1.025 : 1;
                    using Mat image = EdgePoseRefinementSmokeSuite.CreateSource(template, angle, scale);
                    if (condition == "brightness") image.ConvertTo(image, image.Type(), 0.7, 13);
                    if (condition == "noise")
                    {
                        Random random = new Random(8218);
                        for (int y = 0; y < image.Rows; y++)
                        for (int x = 0; x < image.Cols; x++) image.Set(y, x, (byte)Math.Max(0, Math.Min(255, image.At<byte>(y, x) + random.Next(-8, 9))));
                    }
                    if (condition == "occlusion") Cv2.Rectangle(image, new Rect(45, 30, 20, 25), Scalar.All(17), -1);
                    if (condition == "absent") image.SetTo(Scalar.All(33));
                    if (condition == "cropped") { image.SetTo(Scalar.All(17)); using Mat clipped = new Mat(image, new Rect(120, 40, 24, 64)); using Mat part = new Mat(template, new Rect(0, 0, 24, 64)); part.CopyTo(clipped); }
                    if (condition == "repeated") { using Mat second = new Mat(image, new Rect(0, 0, 64, 64)); template.CopyTo(second); }
                    long coldStart = Stopwatch.GetTimestamp();
                    using VisionToolResult result = tool.Execute(image);
                    double coldElapsed = Stopwatch.GetElapsedTime(coldStart).TotalMilliseconds;
                    var match = tool.results.FirstOrDefault();
                    Point2d truth = EdgePoseRefinementSmokeSuite.ExpectedPoint(new Point2d(32, 32), angle, scale);
                    bool poseOracle = condition == "exact" || condition == "off-grid" || condition == "brightness" || condition == "noise";
                    accuracy.Add(new
                    {
                        Condition = condition, Refine = refine, result.Success, Error = result.ErrorName, Count = tool.results.Count,
                        FirstExecuteOnTool = condition == "exact", TotalMilliseconds = coldElapsed, InternalMilliseconds = result.Elapsed.TotalMilliseconds,
                        AuthoredFullTargetCount = condition == "absent" || condition == "cropped" ? 0 : condition == "repeated" ? 2 : 1,
                        PositionErrorPx = poseOracle && match != null ? (double?)EdgePoseRefinementSmokeSuite.Distance(new Point2d(match.Center.X, match.Center.Y), truth) : null,
                        AngleErrorDegrees = poseOracle && match != null ? (double?)Math.Abs(match.Angle - angle) : null,
                        ScaleError = poseOracle && match != null ? (double?)Math.Abs(match.Scale - scale) : null,
                        Score = match?.Score, CacheEntries = CacheEntries(tool), CacheNumericArrayPayloadBytes = CachePayloadBytes(tool)
                    });
                }
                foreach (int width in new[] { 320, 1024 })
                {
                    using Mat image = new Mat(width * 3 / 4, width, MatType.CV_8UC1, Scalar.All(17));
                    using (Mat small = EdgePoseRefinementSmokeSuite.CreateSource(template, 2.5, 1.025))
                    using (Mat region = new Mat(image, new Rect(0, 0, small.Width, small.Height))) small.CopyTo(region);
                    for (int warm = 0; warm < Warmups; warm++) { using VisionToolResult ignored = tool.Execute(image); }
                    var raw = new List<object>();
                    var milliseconds = new List<double>();
                    for (int repeat = 0; repeat < Repeats; repeat++)
                    {
                        long allocation = GC.GetTotalAllocatedBytes(false);
                        long start = Stopwatch.GetTimestamp();
                        using VisionToolResult result = tool.Execute(image);
                        double total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        milliseconds.Add(total);
                        process.Refresh();
                        raw.Add(new { repeat, result.Success, Error = result.ErrorName, TotalMilliseconds = total, InternalMilliseconds = result.Elapsed.TotalMilliseconds,
                            ManagedAllocationBytes = GC.GetTotalAllocatedBytes(false) - allocation, process.PrivateMemorySize64, process.WorkingSet64, process.PeakWorkingSet64, CacheEntries = CacheEntries(tool), CacheNumericArrayPayloadBytes = CachePayloadBytes(tool) });
                    }
                    timing.Add(new { Width = width, Height = image.Height, Type = image.Type().ToString(), StrideBytes = image.Step(), Refine = refine,
                        P50 = Percentile(milliseconds, 0.50), P95 = Percentile(milliseconds, 0.95), P99 = Percentile(milliseconds, 0.99), Max = milliseconds.Max(), Samples = raw });
                }
            }
            Write(root, "accuracy.json", accuracy);
            Write(root, "latency.json", timing);

            var soak = new List<object>();
            using (EdgeBasedTemplateMatchingTool tool = EdgePoseRefinementSmokeSuite.CreateTool(template, true))
            using (Mat first = EdgePoseRefinementSmokeSuite.CreateSource(template, 0, 1))
            using (VisionToolResult retained = tool.Execute(first))
            {
                byte retainedPixel = retained.ResultImage.At<byte>(0, 0);
                process.Refresh();
                long startPrivate = process.PrivateMemorySize64;
                for (int frame = 0; frame < SoakFrames; frame++)
                {
                    using Mat image = EdgePoseRefinementSmokeSuite.CreateSource(template, 0.5 + (frame % 12) * 0.15, 0.99 + (frame % 12) * 0.001);
                    string action = frame % 37 == 0 ? "invalid" : frame % 19 == 0 ? "pre-cancel" : frame % 11 == 0 ? "absent" : "present";
                    if (action == "absent") image.SetTo(Scalar.All(33));
                    using Mat invalid = new Mat();
                    using CancellationTokenSource cancellation = new CancellationTokenSource();
                    if (action == "pre-cancel") cancellation.Cancel();
                    string outcome;
                    long allocation = GC.GetTotalAllocatedBytes(false);
                    long start = Stopwatch.GetTimestamp();
                    try
                    {
                        using VisionToolResult result = tool.Execute(action == "invalid" ? invalid : image, cancellation.Token);
                        outcome = result.Success ? "Success" : result.ErrorName;
                        if (action == "absent") Require(result.ResultImage.At<byte>(0, 0) == 33, "Soak retained an old result frame.");
                        if (action == "present") Require(result.Success, "Recovery after an induced failure did not match.");
                    }
                    catch (OperationCanceledException) { outcome = "Canceled"; }
                    long allocatedBytes = GC.GetTotalAllocatedBytes(false) - allocation;
                    Require(retained.ResultImage.At<byte>(0, 0) == retainedPixel, "Retained snapshot changed during soak.");
                    process.Refresh();
                    soak.Add(new { frame, action, outcome, ManagedAllocationBytes = allocatedBytes, TotalMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                        process.PrivateMemorySize64, process.PeakWorkingSet64, ManagedHeapBytes = GC.GetTotalMemory(false), Gc0 = GC.CollectionCount(0), Gc1 = GC.CollectionCount(1), Gc2 = GC.CollectionCount(2), CacheEntries = CacheEntries(tool), CacheNumericArrayPayloadBytes = CachePayloadBytes(tool) });
                    Require(process.PrivateMemorySize64 - startPrivate <= 128L * 1024 * 1024, "Local study safety memory guard exceeded; not a production memory qualification.");
                }
                tool.Dispose();
                Require(!retained.ResultImage.IsDisposed, "Retained result must outlive Tool disposal.");
            }
            Write(root, "soak.json", soak);
            var arrays = new List<object>();
            double[,] source = new double[512, 512];
            source[0, 0] = 5;
            for (int repeat = 0; repeat < Repeats; repeat++)
            {
                long allocation = GC.GetTotalAllocatedBytes(false), start = Stopwatch.GetTimestamp();
                HeightMap3D map = HeightMap3D.FromArray(source, 0, 0, 1, 1, "mm", "mm", "synthetic");
                double[] copy = map.CopyValues();
                source[0, 0] = 77; copy[0] = 88;
                Require(map.GetHeight(0, 0) == 5, "HeightMap defensive snapshots changed.");
                source[0, 0] = 5;
                arrays.Add(new { repeat, TotalMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds, ManagedAllocationBytes = GC.GetTotalAllocatedBytes(false) - allocation, FlattenedArrayArithmeticBytes = 512L * 512 * 8 });
            }
            Write(root, "heightmap-copy.json", arrays);
            var images = new List<object>();
            foreach (string path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(imageManifest)))
            {
                using Mat raw = Cv2.ImRead(path, ImreadModes.Unchanged);
                if (raw.Empty() || raw.Depth() != MatType.CV_8U || (raw.Channels() != 1 && raw.Channels() != 3 && raw.Channels() != 4))
                { images.Add(new { path, Sha256 = Hash(path), Outcome = "Unsupported input; no silent depth conversion" }); continue; }
                using Mat gray = new Mat();
                if (raw.Channels() == 1) raw.CopyTo(gray);
                else Cv2.CvtColor(raw, gray, raw.Channels() == 3 ? ColorConversionCodes.BGR2GRAY : ColorConversionCodes.BGRA2GRAY);
                if (gray.Width > 640 || gray.Height > 480) Cv2.Resize(gray, gray, new Size(), Math.Min(640D / gray.Width, 480D / gray.Height), Math.Min(640D / gray.Width, 480D / gray.Height));
                string preview = Path.Combine(root, "image-" + images.Count + ".png");
                Cv2.ImWrite(preview, gray);
                int side = Math.Min(96, Math.Min(gray.Width, gray.Height) / 2);
                using Mat region = new Mat(gray, new Rect((gray.Width - side) / 2, (gray.Height - side) / 2, side, side));
                using EdgeBasedTemplateMatchingTool tool = EdgePoseRefinementSmokeSuite.CreateTool(region, false);
                tool.property.USE_FIND_ANGLE = false; tool.property.USE_FIND_SCALE = false;
                using VisionToolResult result = tool.Execute(gray);
                images.Add(new { path, Sha256 = Hash(path), Width = raw.Width, Height = raw.Height, Type = raw.Type().ToString(), Preview = preview,
                    Scope = "self-crop execution only; no independent field truth, no product OK/NG inference", result.Success, Error = result.ErrorName, Count = tool.results.Count });
            }
            Write(root, "images.json", images);
            Console.WriteLine("Hardening study finished: " + root);
            return 0;
        }

        private sealed record HostStudyFrame(Dictionary<string, double> Timings, CaliperMeasurementEvidence Measurement, bool Success);

        internal static int RunHostCaliper(string directory)
        {
            string root = Path.GetFullPath(directory);
            Require(root.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(root), "Choose a new D: Host/Caliper study directory.");
            Directory.CreateDirectory(root);
            using Process process = Process.GetCurrentProcess();
            const int width = 65, height = 49, stride = 133;
            byte[] raw = new byte[stride * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                ushort value = (ushort)Math.Round((20 + 200 / (1 + Math.Exp(-(y - 24.25) / .7))) * 256);
                raw[y * stride + 2 * x] = (byte)value; raw[y * stride + 2 * x + 1] = (byte)(value >> 8);
            }
            File.WriteAllBytes(Path.Combine(root, "input.raw"), raw);
            RotatedCaliperToolProperty options = new RotatedCaliperToolProperty { CenterX = 32, CenterY = 24, AngleDegrees = 0, StationCount = 9, StationPitch = 3, ScanLength = 16, ScanSampleCount = 17, TangentWidth = 2, TangentSampleCount = 3, Polarity = CaliperPolarity.Rising, MinimumContrast = 5 };
            Write(root, "algorithm-settings.json", options);
            var cohorts = new List<object>();
            foreach (bool retainResults in new[] { false, true })
            {
                string cohort = Path.Combine(root, retainResults ? "retained-results" : "released-results");
                Directory.CreateDirectory(cohort);
                List<VisionToolResult> held = new List<VisionToolResult>();
                RotatedCaliperTool tool = new RotatedCaliperTool(); tool.SetProperty(options);
                FrameSession session = new FrameSession("synthetic-study", 6, raw.Length * 6L, (frame, token) =>
                {
                    long begin = Stopwatch.GetTimestamp();
                    Dictionary<string, double> times = new Dictionary<string, double>
                    {
                        ["TriggerToCallback"] = Stopwatch.GetElapsedTime(frame.Context.Ticket.AcceptedTimestamp, frame.Context.CallbackReceivedTimestamp).TotalMilliseconds,
                        ["CallbackCopyAndSnapshot"] = Stopwatch.GetElapsedTime(frame.Context.CallbackReceivedTimestamp, frame.SnapshotReadyTimestamp).TotalMilliseconds,
                        ["QueueWait"] = Stopwatch.GetElapsedTime(frame.SnapshotReadyTimestamp, begin).TotalMilliseconds
                    };
                    byte[] gray = frame.CreateGray8(); times["RawToGray8"] = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                    long matStart = Stopwatch.GetTimestamp();
                    using Mat image = new Mat(height, width, MatType.CV_8UC1);
                    System.Runtime.InteropServices.Marshal.Copy(gray, 0, image.Data, gray.Length);
                    times["Gray8ToMat"] = Stopwatch.GetElapsedTime(matStart).TotalMilliseconds;
                    long run = Stopwatch.GetTimestamp();
                    VisionToolResult result = tool.Execute(image, token);
                    try
                    {
                        times["Execute"] = Stopwatch.GetElapsedTime(run).TotalMilliseconds;
                        times["SamplingFit"] = result.Metrics["Caliper.SamplingFitMilliseconds"];
                        times["ExecuteInputValidationSnapshotEvidence"] = Math.Max(0, times["Execute"] - times["SamplingFit"]);
                        if (retainResults) held.Add(result);
                        return new FrameInspection(HostOutcome.Caliper(result, result.CaliperMeasurement), new HostStudyFrame(times, result.CaliperMeasurement, result.Success));
                    }
                    finally { if (!retainResults) result.Dispose(); }
                });
                List<object> samples = new List<object>();
                List<Dictionary<string, double>> distributions = new List<Dictionary<string, double>>();
                long drained = 0;
                session.UpdateSettings(new FrameSettings("study-settings-v1", width, height, stride, FramePixelFormat.Gray16LittleEndian, 1D / 256, 0, modelRevision: "study-caliper-v1"));
                session.Connect(); session.Start(FrameRunMode.Continuous);
                try
                {
                    for (int index = 0; index < Warmups + SoakFrames; index++)
                    {
                        long allocation = GC.GetTotalAllocatedBytes(false);
                        Require(session.TryTrigger("frame-" + index, out FrameTicket ticket, out _), "Study trigger rejected within its bounded capacity.");
                        Require(session.Receive(ticket, raw, "synthetic-" + index, index, index, "synthetic-clock"), "Study callback rejected.");
                        Require(session.WaitForOutcomes(TimeSpan.FromSeconds(5)), "Study inspection timed out.");
                        FrameTerminal terminal = session.DrainOutcomes().Single(); drained++;
                        HostStudyFrame measured = (HostStudyFrame)terminal.Inspection.Evidence;
                        Require(measured.Success, "Authored smooth line must establish geometry during the bounded Host study.");
                        if (index == 0) session.SelectTeachFrame(ticket.ShotId, "study-caliper-v1");
                        Dictionary<string, double> times = measured.Timings; // Worker has finished; the Host now owns this measurement row.
                        long stage = Stopwatch.GetTimestamp();
                        byte[] evidence = JsonSerializer.SerializeToUtf8Bytes(new { terminal.CommandId, terminal.ShotId, terminal.Frame.Context, measured.Measurement }, Json);
                        times["EvidenceSerialization"] = Stopwatch.GetElapsedTime(stage).TotalMilliseconds;
                        stage = Stopwatch.GetTimestamp(); byte[] preview = terminal.Frame.CreatePreviewRgba();
                        times["Preview"] = Stopwatch.GetElapsedTime(stage).TotalMilliseconds;
                        stage = Stopwatch.GetTimestamp(); byte[] savedRaw = terminal.Frame.CopyRaw(), savedGray = terminal.Frame.CreateGray8();
                        times["SavePreparationCopies"] = Stopwatch.GetElapsedTime(stage).TotalMilliseconds;
                        string output = Path.Combine(cohort, index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)); Directory.CreateDirectory(output);
                        stage = Stopwatch.GetTimestamp();
                        foreach ((string name, byte[] bytes) in new[] { ("frame.raw", savedRaw), ("frame.gray8", savedGray), ("preview.rgba", preview), ("evidence.json", evidence) }) HostOutputBundle.WriteNew(Path.Combine(output, name), bytes, CancellationToken.None);
                        times["AtomicFileSave"] = Stopwatch.GetElapsedTime(stage).TotalMilliseconds;
                        times["EndToEnd"] = Stopwatch.GetElapsedTime(ticket.AcceptedTimestamp).TotalMilliseconds;
                        Require(times.Values.All(v => double.IsFinite(v) && v >= 0), "Measured phases must be finite monotonic intervals.");
                        process.Refresh();
                        if (index >= Warmups)
                        {
                            distributions.Add(times);
                            samples.Add(new { Index = index - Warmups, terminal.ShotId, TimesMilliseconds = times, ManagedAllocationBytes = GC.GetTotalAllocatedBytes(false) - allocation,
                                ManagedHeapBytes = GC.GetTotalMemory(false), Gc0 = GC.CollectionCount(0), Gc1 = GC.CollectionCount(1), Gc2 = GC.CollectionCount(2), process.PrivateMemorySize64, process.WorkingSet64,
                                RawReservedBytes = session.OutstandingBytes, session.OutstandingItems, UnconsumedTerminals = session.TerminalCount - drained, RetainedResultOwners = held.Count, AlgorithmCacheEntries = 0 });
                        }
                    }
                }
                finally
                {
                    FrameStopResult stopped = session.Stop(TimeSpan.FromSeconds(5));
                    Require(stopped.Complete, "Study stop timed out; in-use Tool/Session owners must remain retained.");
                    tool.Dispose(); session.Disconnect(TimeSpan.FromSeconds(5)); session.Dispose();
                    foreach (VisionToolResult result in held) { Require(!result.ResultImage.IsDisposed, "Retained result did not survive Tool shutdown."); result.Dispose(); }
                }
                var memory = samples.Select(s => JsonSerializer.SerializeToElement(s)).ToArray();
                double privateSlope = (memory.Last().GetProperty("PrivateMemorySize64").GetInt64() - memory.First().GetProperty("PrivateMemorySize64").GetInt64()) / (double)(SoakFrames - 1);
                cohorts.Add(new { RetainResults = retainResults, Warmups, Frames = SoakFrames, PrivateBytesEndpointSlopePerFrame = privateSlope, PrivateBytesMaximum = memory.Max(s => s.GetProperty("PrivateMemorySize64").GetInt64()),
                    Phases = distributions.First().Keys.ToDictionary(key => key, key => Distribution(distributions.Select(row => row[key]))), Samples = samples,
                    AfterRelease = new { session.OutstandingBytes, session.OutstandingItems, RetainedResultOwners = 0, ToolReleased = true }, ForcedGc = false });
            }
            Write(root, "host-timing-memory.json", cohorts);
            RunCaliperAccuracy(root);
            Write(root, "host-caliper-plan.json", new
            {
                Warmups, MeasuredFramesPerCohort = SoakFrames, Width = width, Height = height, StrideBytes = stride, Format = "Gray16LittleEndian padded rows", InputSha256 = Hash(Path.Combine(root, "input.raw")), SettingsSha256 = Hash(Path.Combine(root, "algorithm-settings.json")),
                Parallelism = "one Host producer; one serialized FrameSession worker/Tool; independent retained/released cohorts", Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"), Environment.ProcessorCount,
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                Binaries = new[] { typeof(HardeningEvaluation).Assembly, typeof(RotatedCaliperTool).Assembly, typeof(Mat).Assembly }.Select(a => new { a.Location, a.FullName, Sha256 = Hash(a.Location), Mvid = a.ManifestModule.ModuleVersionId }),
                Native = process.Modules.Cast<ProcessModule>().Where(m => m.ModuleName.Equals("OpenCvSharpExtern.dll", StringComparison.OrdinalIgnoreCase)).Select(m => new { m.FileName, Sha256 = Hash(m.FileName) }).ToArray(),
                Boundaries = "Synthetic local bounded measurement; no production takt, hours-long soak, physical calibration or field acceptance. CallbackCopyAndSnapshot includes acquisition validation; ExecuteInputValidationSnapshotEvidence is Execute minus timed sampling/fit, not a pure snapshot-only timer. AtomicFileSave uses the actual Host temporary-write/flush/move owner for four frame files, excludes full multi-file bundle publication. Endpoint memory slope is descriptive, not a leak verdict. No forced GC or performance acceptance target."
            });
            Console.WriteLine("Host/Caliper study finished: " + root); return 0;
        }

        private static void RunCaliperAccuracy(string root)
        {
            var forward = MeasureLineError(0, 1, 22, 0, 1, 10, 20);
            var reversed = MeasureLineError(0, -1, -22, 0, 1, 10, 20);
            var perpendicular = MeasureLineError(1, 0, 10, 0, 1, 10, 20);
            Require(forward.Offset == 2 && reversed.Offset == 2 && forward.AngleDegrees == 0 && reversed.AngleDegrees == 0
                && perpendicular.Offset == 0 && perpendicular.AngleDegrees == 90, "Line accuracy oracle must preserve equivalent normal signs and separate offset from angle.");
            string images = Path.Combine(root, "caliper-inputs"); Directory.CreateDirectory(images);
            List<object> cases = new List<object>();
            foreach (CaliperShape shape in new[] { CaliperShape.Line, CaliperShape.Circle })
            foreach (double pose in shape == CaliperShape.Line ? new[] { 0D, 27D, 89D } : new[] { 15.25D, 30.5D })
            foreach (double phase in new[] { 0D, .25D, .5D })
            foreach (double blur in new[] { .55D, 1.2D })
            foreach (double contrast in new[] { 40D, 200D })
            foreach (double noise in new[] { 0D, 2D })
            foreach (string condition in shape == CaliperShape.Circle ? new[] { "full", "partial-arc", "multiple-edge", "outlier" } : new[] { "full", "multiple-edge", "outlier" })
            {
                const double cx = 95.25D, cy = 79.5D;
                double radians = pose * Math.PI / 180D, nx = -Math.Sin(radians), ny = Math.Cos(radians);
                using Mat image = new Mat(160, 192, MatType.CV_8UC1);
                Random random = new Random(8218);
                for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    double dx = x - cx, dy = y - cy, azimuth = Math.Atan2(dy, dx) * 180D / Math.PI;
                    double distance = shape == CaliperShape.Line ? nx * dx + ny * dy - phase : Math.Sqrt(dx * dx + dy * dy) - pose - phase;
                    if (condition == "outlier" && (shape == CaliperShape.Line ? Math.Abs(dx) < 2 : Math.Abs(azimuth) < 8)) distance -= 3;
                    double intensity = 20 + contrast / (1 + Math.Exp(-distance / blur));
                    if (condition == "multiple-edge") intensity = 20 + contrast * .5 / (1 + Math.Exp(-(distance - 2) / blur)) + contrast * .5 / (1 + Math.Exp(-(distance + 2) / blur));
                    if (condition == "partial-arc" && Math.Abs(azimuth) > 70) intensity = 20;
                    intensity += noise * (random.NextDouble() * 2 - 1);
                    image.Set(y, x, (byte)Math.Clamp(Math.Round(intensity), 0, 255));
                }
                RotatedCaliperToolProperty options = new RotatedCaliperToolProperty { Shape = shape, CenterX = cx, CenterY = cy, AngleDegrees = shape == CaliperShape.Line ? pose : 0, Radius = shape == CaliperShape.Circle ? pose : 30,
                    StationCount = shape == CaliperShape.Line ? 17 : 32, StationPitch = 3, StartAngleDegrees = 0, AngularPitchDegrees = 11.25, ScanLength = 16, ScanSampleCount = 33, TangentWidth = 2, TangentSampleCount = 3, MinimumContrast = 1, Polarity = CaliperPolarity.Rising };
                using RotatedCaliperTool tool = new RotatedCaliperTool(); tool.SetProperty(options);
                using VisionToolResult result = tool.Execute(image);
                CaliperMeasurementEvidence evidence = result.CaliperMeasurement;
                var lineError = evidence?.Line == null ? ((double Offset, double AngleDegrees)?)null : MeasureLineError(evidence.Line.NormalX, evidence.Line.NormalY, evidence.Line.SignedDistance, nx, ny, cx + phase * nx, cy + phase * ny);
                double? signedError = shape == CaliperShape.Line ? lineError?.Offset
                    : evidence?.Circle == null ? null : evidence.Circle.Radius - (pose + phase);
                string path = Path.Combine(images, cases.Count.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".png"); Cv2.ImWrite(path, image);
                cases.Add(new { Shape = shape.ToString(), Pose = pose, Phase = phase, BlurSigmaLikeWidthPx = blur, Contrast = contrast, UniformNoiseAmplitude = noise, Condition = condition, Input = path, InputSha256 = Hash(path), Settings = options,
                    result.Success, Error = result.ErrorName, MeasurementEstablished = evidence?.MeasurementEstablished ?? false, Acceptance = evidence?.Acceptance.ToString(), SignedErrorPx = signedError,
                    FittedLine = evidence?.Line, LineAngleErrorDegrees = lineError?.AngleDegrees,
                    CenterErrorPx = evidence?.Circle == null ? (double?)null : Math.Sqrt(Math.Pow(evidence.Circle.CenterX - cx, 2) + Math.Pow(evidence.Circle.CenterY - cy, 2)),
                    Stations = evidence?.Stations.GroupBy(s => s.Status).ToDictionary(g => g.Key.ToString(), g => g.Count()), Used = evidence?.UsedPointIds.Count, Excluded = evidence?.ExcludedPointIds.Count });
            }
            Write(root, "caliper-accuracy.json", cases);
            var rows = cases.Select(c => JsonSerializer.SerializeToElement(c)).ToArray();
            Write(root, "caliper-summary.json", rows.GroupBy(r => r.GetProperty("Shape").GetString() + "/" + r.GetProperty("Condition").GetString()).Select(group => new
            {
                Case = group.Key, Count = group.Count(), GeometryFailures = group.Count(r => !r.GetProperty("MeasurementEstablished").GetBoolean()),
                GeometryFailureRate = group.Count(r => !r.GetProperty("MeasurementEstablished").GetBoolean()) / (double)group.Count(),
                SignedErrorPixels = Distribution(group.Where(r => r.GetProperty("SignedErrorPx").ValueKind == JsonValueKind.Number).Select(r => r.GetProperty("SignedErrorPx").GetDouble())),
                AbsoluteErrorPixels = Distribution(group.Where(r => r.GetProperty("SignedErrorPx").ValueKind == JsonValueKind.Number).Select(r => Math.Abs(r.GetProperty("SignedErrorPx").GetDouble()))),
                LineAngleErrorDegrees = Distribution(group.Where(r => r.GetProperty("LineAngleErrorDegrees").ValueKind == JsonValueKind.Number).Select(r => r.GetProperty("LineAngleErrorDegrees").GetDouble())),
                Boundary = "Independent analytic sigmoid/radial fixture before 8-bit quantization and bilinear sampling; synthetic diagnostic only. Line error is signed perpendicular offset at the authored line center with normal aligned to the analytic normal; direction error is separate. Multiple-edge/outlier variants have altered support, not a promised error tolerance. No physical or customer accuracy approval."
            }));
        }

        private static (double Offset, double AngleDegrees) MeasureLineError(double nx, double ny, double distance, double expectedNx, double expectedNy, double expectedX, double expectedY)
        {
            double dot = nx * expectedNx + ny * expectedNy;
            return ((dot < 0 ? -1 : 1) * (distance - nx * expectedX - ny * expectedY), Math.Acos(Math.Clamp(Math.Abs(dot), 0, 1)) * 180 / Math.PI);
        }

        private static object Distribution(IEnumerable<double> samples)
        {
            List<double> values = samples.ToList();
            return new { Count = values.Count, SignedMean = values.Count == 0 ? (double?)null : values.Average(), P50 = values.Count == 0 ? (double?)null : Percentile(values, .5), P95 = values.Count == 0 ? (double?)null : Percentile(values, .95), P99 = values.Count == 0 ? (double?)null : Percentile(values, .99), Max = values.Count == 0 ? (double?)null : values.Max() };
        }

        private static int CacheEntries(EdgeBasedTemplateMatchingTool tool)
        {
            object store = typeof(EdgeBasedTemplateMatchingTool).GetField("modelStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);
            object cache = store.GetType().GetProperty("Current").GetValue(store);
            return cache == null ? 0 : CacheNames.Sum(name => ((IDictionary)cache.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cache)).Count);
        }

        private static double Percentile(List<double> values, double fraction) => values.OrderBy(value => value).ElementAt(Math.Max(0, (int)Math.Ceiling(fraction * values.Count) - 1));
        private static long CachePayloadBytes(EdgeBasedTemplateMatchingTool tool)
        {
            object store = typeof(EdgeBasedTemplateMatchingTool).GetField("modelStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);
            object cache = store.GetType().GetProperty("Current").GetValue(store);
            if (cache == null) return 0;
            IDictionary models = (IDictionary)cache.GetType().GetField("rotatedModels", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(cache);
            long bytes = 0;
            foreach (object model in models.Values)
            foreach (string name in CacheArrayNames) bytes += Buffer.ByteLength((Array)model.GetType().GetProperty(name).GetValue(model));
            return bytes;
        }
        private static string Hash(string path) { using FileStream file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
        private static void Write(string root, string name, object value) => File.WriteAllText(Path.Combine(root, name), JsonSerializer.Serialize(value, Json));
    }
}
