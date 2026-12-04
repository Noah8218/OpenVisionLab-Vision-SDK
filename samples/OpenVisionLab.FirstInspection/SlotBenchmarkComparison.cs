using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.FirstInspection;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record HalconObservation(
    [property: JsonRequired] string Id, [property: JsonRequired] string ImageSha256,
    [property: JsonRequired] string Status, [property: JsonRequired] string Decision,
    [property: JsonRequired] double? WidthPx, [property: JsonRequired] double ElapsedMs, string? Reason = null);

internal sealed record HalconObservations(string Engine, string EngineVersion, string RunId, string RunKind, string TimingScope, string RuntimeSha256,
    string? HardwareId, string? ThreadPolicy, string? Backend, string RecipeSha256, string ManifestSha256,
    string FileSha256, byte[] RawBytes, IReadOnlyDictionary<string, HalconObservation> ById);

internal static partial class SlotBenchmarkComparison
{
    private const string InspectionTimingScope = "InspectionOnDecodedFrame";

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ImportedRun(
        [property: JsonRequired] int Version, [property: JsonRequired] string Engine, [property: JsonRequired] string EngineVersion,
        [property: JsonRequired] string RunId, [property: JsonRequired] string TimingScope, [property: JsonRequired] string DatasetId,
        [property: JsonRequired] string ConditionId, [property: JsonRequired] string Split, [property: JsonRequired] string SectionId,
        [property: JsonRequired] string Unit, [property: JsonRequired] string ManifestSha256,
        [property: JsonRequired] string RecipeSha256, [property: JsonRequired] string RuntimeSha256, [property: JsonRequired] string RunKind,
        [property: JsonRequired] HalconObservation[] Rows, string? HardwareId = null, string? ThreadPolicy = null, string? Backend = null);

    private sealed record Observation(BenchmarkCase Sample, string Status, string? Decision, double? WidthPx, double? ElapsedMs);
    private sealed record Percentiles(int Count, double? P50, double? P95);

    internal static HalconObservations LoadExternal(string path, BenchmarkManifest manifest, string manifestSha256,
        double? minimumWidthPx, double? maximumWidthPx, CancellationToken token)
    {
        byte[] bytes = SlotBundle.ReadBytes(path, 16 * 1024 * 1024, token);
        ReadOnlyMemory<byte> payload = bytes;
        if (payload.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) payload = payload[3..];
        using var json = JsonDocument.Parse(payload);
        RejectDuplicateProperties(json.RootElement);
        return ReadRun(json.RootElement, bytes, manifest, manifestSha256, minimumWidthPx, maximumWidthPx, null, token);
    }

    private static HalconObservations ReadRun(JsonElement json, byte[] bytes, BenchmarkManifest manifest, string manifestSha256,
        double? minimumWidthPx, double? maximumWidthPx, ProviderLock? identity, CancellationToken token)
    {
        var run = json.Deserialize<ImportedRun>() ?? throw new InvalidDataException("Missing external observation run.");
        if (identity == null && (run.Version != 1 || run.Engine != "HALCON" || string.IsNullOrWhiteSpace(run.EngineVersion) || string.IsNullOrWhiteSpace(run.RunId)))
            throw new InvalidDataException("Expected HALCON observations version 1 with an engine version and a run identifier.");
        if (identity != null && (run.Version != 2 || run.Engine != identity.Engine || run.EngineVersion != identity.EngineVersion ||
            !HashEquals(identity.RecipeSha256, run.RecipeSha256) || !HashEquals(identity.RuntimeSha256, run.RuntimeSha256) ||
            run.HardwareId != identity.HardwareId || run.ThreadPolicy != identity.ThreadPolicy || run.Backend != identity.Backend ||
            string.IsNullOrWhiteSpace(run.RunId)))
            throw new InvalidDataException("Provider identity, environment or SHA-256 differs from the v2 lock.");
        if (run.RunKind is not ("ExternalExecution" or "ImporterSelfTest") || !IsHash(run.RuntimeSha256))
            throw new InvalidDataException("External observations require RunKind=ExternalExecution or ImporterSelfTest and a runtime binary or runtime-manifest SHA-256.");
        if (new[] { run.HardwareId, run.ThreadPolicy, run.Backend }.Any(value => value != null && string.IsNullOrWhiteSpace(value)))
            throw new InvalidDataException("HardwareId, ThreadPolicy and Backend must identify the supplied environment when present.");
        if (run.DatasetId != manifest.DatasetId || run.ConditionId != manifest.ConditionId || run.Split != manifest.Split ||
            run.SectionId != manifest.SectionId || run.Unit != "px" || run.Unit != manifest.Unit ||
            !IsHash(run.ManifestSha256) || !HashEquals(run.ManifestSha256, manifestSha256))
            throw new InvalidDataException("External dataset, condition, split, section, unit or raw manifest SHA-256 differs.");
        if (!IsHash(run.RecipeSha256) || run.TimingScope != InspectionTimingScope)
            throw new InvalidDataException("External observations require a recipe SHA-256 and TimingScope=InspectionOnDecodedFrame.");
        if (run.Rows == null || run.Rows.Length != manifest.Cases.Length)
            throw new InvalidDataException("External observations must contain exactly one row per manifest case.");

        var cases = manifest.Cases.ToDictionary(sample => sample.Id, StringComparer.Ordinal);
        var byId = new Dictionary<string, HalconObservation>(StringComparer.Ordinal);
        foreach (var row in run.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row == null || string.IsNullOrWhiteSpace(row.Id) || !cases.TryGetValue(row.Id, out var sample) ||
                !IsHash(row.ImageSha256) || !HashEquals(row.ImageSha256, sample.ImageSha256) || !byId.TryAdd(row.Id, row))
                throw new InvalidDataException($"External observation repeats or mismatches a case ID or image SHA-256: '{row?.Id}'.");
            if (!double.IsFinite(row.ElapsedMs) || row.ElapsedMs < 0 || row.Status is not ("Measured" or "NotMeasured" or "Faulted"))
                throw new InvalidDataException($"External case '{row.Id}' has an invalid status or elapsed time.");
            if (row.Status == "Measured")
            {
                if (!row.WidthPx.HasValue || !double.IsFinite(row.WidthPx.Value) || row.WidthPx.Value <= 0)
                    throw new InvalidDataException($"External measured case '{row.Id}' requires a positive finite pixel width.");
                string expectedDecision = minimumWidthPx.HasValue && maximumWidthPx.HasValue
                    ? (row.WidthPx.Value >= minimumWidthPx.Value && row.WidthPx.Value <= maximumWidthPx.Value ? "Pass" : "Fail")
                    : "NotEvaluated";
                if (row.Decision != expectedDecision)
                    throw new InvalidDataException($"External case '{row.Id}' decision differs from the frozen pixel tolerance; expected '{expectedDecision}'.");
            }
            else if (row.WidthPx.HasValue || row.Decision != "NotEvaluated" || string.IsNullOrWhiteSpace(row.Reason))
                throw new InvalidDataException($"External {row.Status} case '{row.Id}' requires a reason, null width and NotEvaluated decision.");
        }
        token.ThrowIfCancellationRequested();
        return new HalconObservations(run.Engine, run.EngineVersion, run.RunId, run.RunKind, run.TimingScope, run.RuntimeSha256.ToUpperInvariant(),
            run.HardwareId, run.ThreadPolicy, run.Backend, run.RecipeSha256.ToUpperInvariant(), run.ManifestSha256.ToUpperInvariant(),
            SlotBundle.Hash(bytes), bytes, new ReadOnlyDictionary<string, HalconObservation>(byId));
    }

    internal static void RejectDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"Duplicate benchmark JSON property '{property.Name}'.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private static bool IsHash(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);
    private static bool HashEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static object Summarize(BenchmarkManifest manifest, IReadOnlyList<BenchmarkRow> rows, HalconObservations? external)
    {
        if (rows.Count != manifest.Cases.Length) throw new InvalidDataException("The benchmark summary requires one execution row per manifest case.");
        var detected = rows.Select(r => FromSdk(r.Sample, r.Detected, r.DetectedMs)).ToArray();
        var atPose = rows.Select(r => FromSdk(r.Sample, r.AtTruthPose, r.AtTruthPoseMs)).ToArray();
        var imported = external == null ? null : rows.Select(r =>
        {
            var observation = external.ById[r.Sample.Id];
            return new Observation(r.Sample, observation.Status, observation.Decision, observation.WidthPx, observation.ElapsedMs);
        }).ToArray();
        var poseTruth = rows.Where(r => r.Sample.Pose != null).ToArray();
        return new
        {
            manifest.DatasetId, manifest.ConditionId, manifest.Split, manifest.SectionId, manifest.Unit,
            ManifestCaseCount = manifest.Cases.Length,
            QuantileMethod = "Nearest rank ceil(p*n) over the reported finite observations; null for n=0.",
            ExternalProvenance = external == null ? null : new
            {
                Engine = "HALCON", external.EngineVersion, external.RunId, external.RunKind, external.RuntimeSha256,
                external.HardwareId, external.ThreadPolicy, external.Backend, external.FileSha256, external.RecipeSha256, external.ManifestSha256, external.TimingScope,
                Source = external.RunKind == "ImporterSelfTest" ? "Synthetic importer self-test observations."
                    : "Caller-declared external execution and runtime identity. File and case hashes bind the observations to this manifest."
            },
            SdkDetected = Lane(detected, InspectionTimingScope),
            SdkAtTruthPose = Lane(atPose, "MeasurementAtSuppliedPoseOnDecodedFrame"),
            Halcon = imported == null ? null : Lane(imported, InspectionTimingScope),
            DetectedPoseAccuracy = new
            {
                TruthAvailable = poseTruth.Length, MissingTruth = rows.Count - poseTruth.Length,
                PositionErrorPx = Distribution(poseTruth.Where(r => r.PositionErrorPx.HasValue).Select(r => Math.Abs(r.PositionErrorPx!.Value))),
                AbsoluteAngleErrorDegrees = Distribution(poseTruth.Where(r => r.AngleErrorDegrees.HasValue).Select(r => Math.Abs(r.AngleErrorDegrees!.Value)))
            },
            DetectedVsTruthPose = Pair(detected, atPose),
            DetectedVsHalcon = imported == null ? null : Pair(detected, imported)
        };
    }

    private static Observation FromSdk(BenchmarkCase sample, BenchmarkLane? result, double? elapsedMs)
    {
        if (result == null) return new Observation(sample, "NotRun", null, null, null);
        string status = result.Status switch
        {
            "Measured" or "MeasuredPass" or "MeasuredFail" or "MeasuredNotEvaluated" => "Measured",
            "NotMeasured" or "Faulted" => result.Status,
            _ => throw new InvalidDataException($"Unexpected SDK inspection status '{result.Status}' for '{sample.Id}'.")
        };
        return new Observation(sample, status, result.Decision, result.WidthPx, elapsedMs);
    }

    private static object Lane(Observation[] items, string timingScope)
    {
        int measured = items.Count(o => o.Status == "Measured");
        int notRun = items.Count(o => o.Status == "NotRun");
        int truthAvailable = items.Count(o => o.Sample.TruthWidthPx.HasValue);
        double[] differences = items.Where(o => o.WidthPx.HasValue && o.Sample.TruthWidthPx.HasValue)
            .Select(o => o.WidthPx!.Value - o.Sample.TruthWidthPx!.Value).ToArray();
        return new
        {
            Cases = items.Length, Attempted = items.Length - notRun, NotRun = notRun, Measured = measured,
            NotMeasured = items.Count(o => o.Status == "NotMeasured"), Faulted = items.Count(o => o.Status == "Faulted"),
            MeasurementCoverageOfCases = items.Length == 0 ? (double?)null : measured / (double)items.Length,
            Pass = items.Count(o => o.Decision == "Pass"), Fail = items.Count(o => o.Decision == "Fail"),
            NotEvaluated = items.Count(o => o.Decision == "NotEvaluated"),
            FalseAcceptsOnBad = items.Count(o => o.Sample.TruthClass == "Bad" && o.Decision == "Pass"),
            FalseRejectsOnGood = items.Count(o => o.Sample.TruthClass == "Good" && o.Decision == "Fail"),
            ClassOutcomes = new[] { "Good", "Bad", "Unknown", "Absent" }.Select(truthClass =>
            {
                var group = items.Where(o => o.Sample.TruthClass == truthClass).ToArray();
                return new
                {
                    TruthClass = truthClass, Cases = group.Length, Decided = group.Count(o => o.Decision is "Pass" or "Fail"),
                    Pass = group.Count(o => o.Decision == "Pass"), Fail = group.Count(o => o.Decision == "Fail"),
                    NotEvaluated = group.Count(o => o.Decision == "NotEvaluated"), NotRun = group.Count(o => o.Status == "NotRun"),
                    Measured = group.Count(o => o.Status == "Measured"), NotMeasured = group.Count(o => o.Status == "NotMeasured"),
                    Faulted = group.Count(o => o.Status == "Faulted")
                };
            }).ToArray(),
            WidthAccuracy = new
            {
                TruthAvailable = truthAvailable, MissingTruth = items.Length - truthAvailable, Paired = differences.Length,
                SignedMeanBiasPx = Mean(differences), AbsoluteErrorPx = Distribution(differences.Select(Math.Abs))
            },
            TimingScope = timingScope, InspectionMs = Distribution(items.Where(o => o.ElapsedMs.HasValue).Select(o => o.ElapsedMs!.Value))
        };
    }

    private static object Pair(Observation[] first, Observation[] second)
    {
        // Both arrays are derived from the same manifest rows in the same order; external observations were joined by ID and hash.
        var pairs = first.Zip(second, (a, b) => (A: a, B: b)).ToArray();
        var shared = pairs.Where(p => p.A.WidthPx.HasValue && p.B.WidthPx.HasValue)
            .Select(p => p.A.WidthPx!.Value - p.B.WidthPx!.Value).ToArray();
        return new
        {
            Cases = pairs.Length, BothMeasured = shared.Length,
            FirstOnlyMeasured = pairs.Count(p => p.A.WidthPx.HasValue && !p.B.WidthPx.HasValue),
            SecondOnlyMeasured = pairs.Count(p => !p.A.WidthPx.HasValue && p.B.WidthPx.HasValue),
            NeitherMeasured = pairs.Count(p => !p.A.WidthPx.HasValue && !p.B.WidthPx.HasValue),
            SignedMeanFirstMinusSecondPx = Mean(shared), AbsoluteWidthDifferencePx = Distribution(shared.Select(Math.Abs)),
            OutcomeCombinations = pairs.GroupBy(p => (FirstStatus: p.A.Status, FirstDecision: p.A.Decision, SecondStatus: p.B.Status, SecondDecision: p.B.Decision))
                .Select(group => new { group.Key.FirstStatus, group.Key.FirstDecision, group.Key.SecondStatus, group.Key.SecondDecision, Count = group.Count() }).ToArray()
        };
    }

    private static Percentiles Distribution(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        if (sorted.Length == 0) return new Percentiles(0, null, null);
        if (!double.IsFinite(sorted[0]) || !double.IsFinite(sorted[^1])) throw new InvalidDataException("Benchmark observations must be finite.");
        return new Percentiles(sorted.Length, sorted[(int)Math.Ceiling(.50 * sorted.Length) - 1], sorted[(int)Math.Ceiling(.95 * sorted.Length) - 1]);
    }

    private static double? Mean(double[] values)
    {
        if (values.Length == 0) return null;
        double scale = values.Max(v => Math.Abs(v));
        return scale == 0 ? 0 : values.Average(v => v / scale) * scale;
    }
}
