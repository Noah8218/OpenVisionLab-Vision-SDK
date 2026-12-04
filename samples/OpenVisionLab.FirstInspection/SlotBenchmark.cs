using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenVisionLab.FirstInspection;

internal sealed record BenchmarkPoseTruth([property: JsonRequired] double ReferenceX, [property: JsonRequired] double ReferenceY,
    [property: JsonRequired] double CurrentX, [property: JsonRequired] double CurrentY, [property: JsonRequired] double ClockwiseDegrees);

internal sealed record BenchmarkCase(string Id, string PartId, string LotId, string SessionId, string Image, string ImageSha256,
    string TruthClass, double? TruthWidthPx = null, string? TruthSource = null, BenchmarkPoseTruth? Pose = null,
    string? RemountId = null);

internal sealed record BenchmarkManifest(int Version, string DatasetId, string ConditionId, string Split, string SectionId, string Unit,
    string Bundle, string BundleSha256, BenchmarkCase[] Cases, string? ExpectedHalconRecipeSha256 = null, string? ExpectedHalconRuntimeSha256 = null);

internal sealed record BenchmarkLane(string Status, string Decision, double? WidthPx, string? Stage, string? Reason)
{
    internal static BenchmarkLane From(SlotInspection inspection) => new(inspection.Status, inspection.Outcome.Decision,
        inspection.WidthPx, inspection.Outcome.FailureStage, inspection.Outcome.ErrorCode);
}

internal sealed record BenchmarkRow([property: JsonIgnore] BenchmarkCase Sample, BenchmarkLane Detected, BenchmarkLane? AtTruthPose,
    double? PositionErrorPx, double? AngleErrorDegrees, double? SignedAngleErrorDegrees, double ReadMs, double DetectedMs,
    double? AtTruthPoseMs, string Diagnosis, string EvidenceDirectory, HalconObservation? Halcon, string? ExternalRunKind)
{
    public string Id => Sample.Id;
    public string PartId => Sample.PartId;
    public string LotId => Sample.LotId;
    public string SessionId => Sample.SessionId;
    public string ImageSha256 => Sample.ImageSha256;
    public string TruthClass => Sample.TruthClass;
    public double? TruthWidthPx => Sample.TruthWidthPx;
    public string? TruthSource => Sample.TruthSource;
    public double? DetectedWidthErrorPx => Detected.WidthPx - TruthWidthPx;
    public double? AtTruthPoseWidthErrorPx => AtTruthPose?.WidthPx - TruthWidthPx;
}

internal static class SlotBenchmark
{
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, WriteIndented = true };

    internal static object Run(string manifestPath, string outputPath, string? externalPath, CancellationToken token,
        IReadOnlyList<string>? providerPaths = null)
    {
        token.ThrowIfCancellationRequested();
        string manifestFullPath = Path.GetFullPath(manifestPath);
        string sourceDirectory = Path.GetDirectoryName(manifestFullPath)!;
        var (manifestBytes, manifest) = ReadManifest(manifestFullPath, token);
        string manifestHash = SlotBundle.Hash(manifestBytes);
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputPath));
        string parent = Path.GetDirectoryName(destination) ?? throw new InvalidDataException("Choose a new report folder.");
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Benchmark report destination already exists.");

        string bundlePath = Path.GetFullPath(manifest.Bundle, sourceDirectory);
        SlotBundle bundle = SlotBundle.Open(bundlePath, token);
        if (!string.Equals(bundle.BundleSha256, manifest.BundleSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Bundle SHA-256 differs from the frozen manifest.");
        if (bundle.Recipe.MinimumWidthMm.HasValue)
            throw new InvalidDataException("Version 1 compares pixel widths and optional pixel tolerances only.");
        var exchange = providerPaths == null ? null : SlotBenchmarkComparison.LoadProviders(providerPaths, manifest, manifestHash,
            bundle.Recipe.MinimumWidthPx, bundle.Recipe.MaximumWidthPx, token);
        HalconObservations? external = externalPath == null ? null : SlotBenchmarkComparison.LoadExternal(externalPath, manifest,
            manifestHash, bundle.Recipe.MinimumWidthPx, bundle.Recipe.MaximumWidthPx, token);
        if (external != null && (manifest.ExpectedHalconRecipeSha256 != null &&
                !string.Equals(external.RecipeSha256, manifest.ExpectedHalconRecipeSha256, StringComparison.OrdinalIgnoreCase) ||
            manifest.ExpectedHalconRuntimeSha256 != null &&
                !string.Equals(external.RuntimeSha256, manifest.ExpectedHalconRuntimeSha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("External recipe or runtime SHA-256 differs from the identity locked in the manifest.");

        string working = Path.Combine(parent, "." + Path.GetFileName(destination) + "-" + Guid.NewGuid().ToString("N") + ".inprogress");
        Directory.CreateDirectory(working);
        string? activeCase = null;
        try
        {
            File.WriteAllBytes(Path.Combine(working, "manifest.input.json"), manifestBytes);
            // This request contains geometry and file identities only. Ground truth and SDK observations stay with the evaluator.
            object request = new
            {
                Version = 1, manifest.DatasetId, manifest.ConditionId, manifest.Split, manifest.SectionId, manifest.Unit,
                ManifestSha256 = manifestHash, bundle.Header.ReferenceImageSha256, bundle.Header.Width, bundle.Header.Height,
                CoordinateFrame = "Pixel centers; X right, Y down. Scan angles clockwise from +X. Fixed scale.",
                ReferenceDatumRoi = bundle.Recipe.DatumRoi, SearchRoi = bundle.Recipe.SearchRoi,
                TaughtSection = bundle.Recipe.Section, LeftEdge = bundle.Recipe.Left, RightEdge = bundle.Recipe.Right,
                bundle.Recipe.MaxNonparallelDegrees, bundle.Recipe.MinAngleDegrees, bundle.Recipe.MaxAngleDegrees,
                bundle.Recipe.MaxTranslationPx, bundle.Recipe.MinimumWidthPx, bundle.Recipe.MaximumWidthPx,
                manifest.ExpectedHalconRecipeSha256, manifest.ExpectedHalconRuntimeSha256,
                TimingScope = "InspectionOnDecodedFrame", Cases = manifest.Cases.Select(item => new { item.Id, item.ImageSha256 })
            };
            if (exchange != null)
            {
                var v2Request = JsonSerializer.SerializeToNode(request)!.AsObject();
                v2Request["Version"] = 2;
                v2Request["LockSha256"] = exchange.LockSha256;
                v2Request.Remove("ExpectedHalconRecipeSha256");
                v2Request.Remove("ExpectedHalconRuntimeSha256");
                request = v2Request;
            }
            Write(Path.Combine(working, "external-request.json"), request);
            if (external != null) File.WriteAllBytes(Path.Combine(working, "halcon.input.json"), external.RawBytes);
            var rows = new List<BenchmarkRow>(manifest.Cases.Length);
            var timer = Stopwatch.StartNew();
            foreach (BenchmarkCase sample in manifest.Cases)
            {
                token.ThrowIfCancellationRequested();
                activeCase = sample.Id;
                // Artifact names belong to this runner. A caller-supplied case ID never becomes a path.
                string relative = "cases/" + (rows.Count + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                string caseDir = Path.Combine(working, relative);
                var execution = SlotBenchmarkExecution.Run(bundle, Path.GetFullPath(sample.Image, sourceDirectory),
                    sample.ImageSha256, sample.Pose, caseDir, token);
                Write(Path.Combine(caseDir, "detected.json"), execution.Detected);
                if (execution.AtTruthPose != null) Write(Path.Combine(caseDir, "at-truth-pose.json"), execution.AtTruthPose);
                Write(Path.Combine(caseDir, "pose.json"), new { sample.Id, execution.PoseTruth, execution.ProjectedReferenceDatum,
                    execution.PositionErrorPx, execution.SignedAngleErrorDegrees, execution.AngleErrorDegrees, execution.TimingScope });
                var detected = BenchmarkLane.From(execution.Detected);
                var atTruth = execution.AtTruthPose == null ? null : BenchmarkLane.From(execution.AtTruthPose);
                rows.Add(new BenchmarkRow(sample, detected, atTruth, execution.PositionErrorPx, execution.AngleErrorDegrees,
                    execution.SignedAngleErrorDegrees, execution.ReadMs, execution.DetectedMs, execution.AtTruthPoseMs,
                    Diagnose(sample, detected, atTruth), relative, external?.ById[sample.Id], external?.RunKind));
            }
            activeCase = null;
            timer.Stop();
            object summary = SlotBenchmarkComparison.Summarize(manifest, rows, external);
            JsonElement? providerEvidence = null;
            if (exchange != null)
            {
                providerEvidence = JsonSerializer.SerializeToElement(SlotBenchmarkComparison.WriteProviders(working, exchange, rows));
                Write(Path.Combine(working, "providers.json"), providerEvidence.Value);
                var v2Summary = JsonSerializer.SerializeToNode(summary)!.AsObject();
                v2Summary.Remove("ExternalProvenance");
                v2Summary.Remove("Halcon");
                v2Summary.Remove("DetectedVsHalcon");
                v2Summary["ProviderComparison"] = JsonSerializer.SerializeToNode(new { Version = 2, Report = "providers.json",
                    exchange.LockSha256, SubmittedProviders = exchange.Runs.Count,
                    ExternalExecutionCount = providerEvidence.Value.GetProperty("ExternalExecutionCount").GetInt32() });
                summary = v2Summary;
            }
            Write(Path.Combine(working, "summary.json"), summary);
            if (exchange == null) Write(Path.Combine(working, "rows.json"), rows);
            else Write(Path.Combine(working, "rows.json"), rows.Select(row => SlotBenchmarkComparison.ProviderRow(row, exchange)));
            string hostBinary = Assembly.GetExecutingAssembly().Location;
            object provenance;
            using (FileStream binary = File.OpenRead(hostBinary))
                provenance = new
                {
                    Version = 1, ManifestPath = manifestFullPath, ManifestSha256 = manifestHash, BundlePath = bundlePath,
                    bundle.BundleSha256, bundle.Header.RecipeSha256, bundle.Header.ModelSha256, bundle.Header.ReferenceImageSha256,
                    manifest.DatasetId, manifest.ConditionId, manifest.Split, manifest.SectionId, manifest.Unit,
                    Section = bundle.Recipe.Section, LeftEdge = bundle.Recipe.Left, RightEdge = bundle.Recipe.Right,
                    bundle.Recipe.MinimumWidthPx, bundle.Recipe.MaximumWidthPx,
                    PoseConvention = "Pixel centers, X right, Y down; truth rotation in degrees clockwise from reference to current, scale 1.",
                    InputSourceBase = sourceDirectory, NativeRuntimes = Program.NativeIdentities(), Packages = Program.PackageIdentities(),
                    HostSha256 = Convert.ToHexString(SHA256.HashData(binary)), Framework = RuntimeInformation.FrameworkDescription,
                    OS = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    LogicalProcessorCount = Environment.ProcessorCount, SdkBackend = "CPU",
                    ExternalRunKind = external?.RunKind, ExternalFileSha256 = external?.FileSha256, ExternalRecipeSha256 = external?.RecipeSha256,
                    ExternalRuntimeSha256 = external?.RuntimeSha256,
                    CaseLoopMs = timer.Elapsed.TotalMilliseconds,
                    Timing = "CaseLoopMs includes frame reads, SDK inspections, visualizations and case file output. It excludes bundle setup and final report assembly. Individual inspection timings start with a decoded frame.",
                    Qualification = "NotEvaluated"
                };
            if (exchange != null)
            {
                var v2Provenance = JsonSerializer.SerializeToNode(provenance)!.AsObject();
                v2Provenance["Version"] = 2;
                v2Provenance["ProviderLockSha256"] = exchange.LockSha256;
                v2Provenance["ProviderLockInput"] = "providers.lock.input.json";
                v2Provenance["ProviderReport"] = "providers.json";
                foreach (string legacy in new[] { "ExternalRunKind", "ExternalFileSha256", "ExternalRecipeSha256", "ExternalRuntimeSha256" })
                    v2Provenance.Remove(legacy);
                provenance = v2Provenance;
            }
            Write(Path.Combine(working, "provenance.json"), provenance);
            SlotBenchmarkReport.Write(Path.Combine(working, "report.html"), manifest, rows, summary, external?.RunKind, providerEvidence);
            token.ThrowIfCancellationRequested();
            Directory.Move(working, destination);
            if (exchange != null)
                return new { Status = "BenchmarkCompleted", ExchangeVersion = 2, manifest.DatasetId, ManifestSha256 = manifestHash,
                    Cases = rows.Count, SubmittedProviders = exchange.Runs.Count,
                    ExternalExecutionCount = exchange.Runs.Values.Count(r => r.RunKind == "ExternalExecution"),
                    Qualification = "NotEvaluated", OutputDirectory = destination, Report = Path.Combine(destination, "report.html") };
            return new { Status = "BenchmarkCompleted", manifest.DatasetId, ManifestSha256 = manifestHash, manifest.SectionId,
                Cases = rows.Count, HalconImported = external != null, ExternalRunKind = external?.RunKind, Qualification = "NotEvaluated",
                OutputDirectory = destination, Report = Path.Combine(destination, "report.html") };
        }
        catch (Exception error)
        {
            // Retain partial diagnostics for a failed run. Only a completed run takes the requested name.
            try { Write(Path.Combine(working, "failure.json"), new { Status = "Incomplete", CaseId = activeCase, Error = error.Message }); }
            catch (IOException) { }
            Console.Error.WriteLine("Incomplete benchmark evidence: " + working);
            throw;
        }
    }

    internal static (byte[] Bytes, BenchmarkManifest Manifest) ReadManifest(string path, CancellationToken token, bool auditMissingProvenance = false)
    {
        byte[] bytes = SlotBundle.ReadBytes(path, 16 * 1024 * 1024, token);
        ReadOnlyMemory<byte> payload = bytes;
        if (payload.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) payload = payload[3..];
        using var document = JsonDocument.Parse(payload);
        SlotBenchmarkComparison.RejectDuplicateProperties(document.RootElement);
        var manifest = document.RootElement.Deserialize<BenchmarkManifest>(Json) ?? throw new InvalidDataException("A benchmark manifest is required.");
        Validate(manifest, token, auditMissingProvenance);
        return (bytes, manifest);
    }

    private static void Validate(BenchmarkManifest m, CancellationToken token, bool auditMissingProvenance)
    {
        static bool Empty(string? value) => string.IsNullOrWhiteSpace(value);
        static bool Hash(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);
        if (m.Version != 1 || m.Unit != "px" || Empty(m.DatasetId) || Empty(m.ConditionId) || Empty(m.Split) ||
            Empty(m.SectionId) || Empty(m.Bundle) || !Hash(m.BundleSha256) || m.Cases == null || m.Cases.Length == 0 ||
            (m.ExpectedHalconRecipeSha256 != null && !Hash(m.ExpectedHalconRecipeSha256)) ||
            (m.ExpectedHalconRuntimeSha256 != null && !Hash(m.ExpectedHalconRuntimeSha256)))
            throw new InvalidDataException("Invalid or empty pixel benchmark manifest.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in m.Cases)
        {
            token.ThrowIfCancellationRequested();
            if (s == null || Empty(s.Id) || !ids.Add(s.Id) || !auditMissingProvenance && (Empty(s.PartId) || Empty(s.LotId) || Empty(s.SessionId)) ||
                Empty(s.Image) || !Hash(s.ImageSha256) || !images.Add(s.ImageSha256))
                throw new InvalidDataException("Every case needs group IDs, a unique ID and a unique frozen image SHA-256.");
            if (s.TruthClass is not ("Good" or "Bad" or "Absent" or "Unknown") ||
                s.TruthWidthPx is double width && (!double.IsFinite(width) || width <= 0) ||
                s.TruthClass == "Absent" && (s.Pose != null || s.TruthWidthPx.HasValue) ||
                (s.TruthClass != "Unknown" || s.Pose != null || s.TruthWidthPx.HasValue) && Empty(s.TruthSource))
                throw new InvalidDataException("Inconsistent or unattributed independent truth for case: " + s.Id);
        }
    }

    private static string Diagnose(BenchmarkCase sample, BenchmarkLane detected, BenchmarkLane? atTruth)
    {
        if (sample.TruthClass == "Absent") return detected.WidthPx.HasValue ? "WidthReturnedOnAbsentTarget" : "NoWidthOnAbsentTarget";
        if (atTruth == null) return "NoIndependentPose";
        if (detected.WidthPx.HasValue) return atTruth.WidthPx.HasValue ? "BothMeasured" : "DetectedPoseOnlyMeasured";
        if (atTruth.WidthPx.HasValue)
            return detected.Stage == "Datum" ? "DatumRejectedButTruthPoseMeasured" : "OnlyTruthPoseMeasured";
        return "NeitherPoseProducedWidth";
    }

    private static void Write<T>(string file, T value)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value, Json);
    }
}
