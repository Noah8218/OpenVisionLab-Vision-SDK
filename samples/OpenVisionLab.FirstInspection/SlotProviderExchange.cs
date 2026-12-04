using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenVisionLab.FirstInspection;

internal sealed record ProviderTiming([property: JsonRequired] int WarmupIterations, [property: JsonRequired] string WarmupScope,
    [property: JsonRequired] int MeasuredIterations, [property: JsonRequired] string RowStatistic);
internal sealed record ProviderLock(string Engine, string EngineVersion, string RecipeSha256, string RuntimeSha256,
    string HardwareId, string ThreadPolicy, string Backend, ProviderTiming? Timing = null);

internal static partial class SlotBenchmarkComparison
{
    private static readonly string[] ProviderNames = { "HALCON", "Euresys Open eVision", "Cognex VisionPro" };
    private static readonly JsonSerializerOptions ExchangeJson = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    private sealed record ExchangeLock(int Version, string ManifestSha256, DateTimeOffset LockedAt, ProviderLock[] Providers);
    private sealed record Envelope(string LockSha256, JsonElement Run, ProviderTiming? Timing = null);
    internal sealed record Exchange(byte[] LockBytes, string LockSha256, IReadOnlyDictionary<string, HalconObservations> Runs,
        IReadOnlyDictionary<string, ProviderLock> Identities);

    internal static Exchange LoadProviders(IReadOnlyList<string> paths, BenchmarkManifest manifest, string manifestHash,
        double? minimumWidthPx, double? maximumWidthPx, CancellationToken token)
    {
        static (byte[] Bytes, T Value) Read<T>(string path, CancellationToken token)
        {
            byte[] bytes = SlotBundle.ReadBytes(path, 16 * 1024 * 1024, token);
            ReadOnlyMemory<byte> json = bytes;
            if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            using var document = JsonDocument.Parse(json);
            RejectDuplicateProperties(document.RootElement);
            return (bytes, document.RootElement.Deserialize<T>(ExchangeJson) ?? throw new InvalidDataException("Missing v2 exchange data."));
        }

        var (lockBytes, frozen) = Read<ExchangeLock>(paths[0], token);
        string lockHash = SlotBundle.Hash(lockBytes);
        if (frozen.Version != 2 || !HashEquals(manifestHash, frozen.ManifestSha256) || frozen.LockedAt == default ||
            frozen.Providers == null || frozen.Providers.Length > ProviderNames.Length)
            throw new InvalidDataException("Invalid v2 provider lock or manifest digest.");
        var identities = new Dictionary<string, ProviderLock>(StringComparer.Ordinal);
        foreach (var identity in frozen.Providers)
        {
            if (identity == null || !ProviderNames.Contains(identity.Engine) ||
                !IsHash(identity.RecipeSha256) || !IsHash(identity.RuntimeSha256) ||
                new[] { identity.EngineVersion, identity.HardwareId, identity.ThreadPolicy, identity.Backend }.Any(string.IsNullOrWhiteSpace) ||
                !identities.TryAdd(identity.Engine, identity))
                throw new InvalidDataException("Invalid or duplicate v2 provider identity.");
            if (identity.Timing is ProviderTiming timing && (timing.WarmupIterations < 0 || timing.MeasuredIterations < 1 ||
                timing.WarmupScope is not ("PerCase" or "PerRun") || timing.RowStatistic is not ("Single" or "Mean" or "Median") ||
                timing.RowStatistic == "Single" && timing.MeasuredIterations != 1))
                throw new InvalidDataException("Invalid v2 timing protocol.");
            if (identity.Engine == "HALCON" && (manifest.ExpectedHalconRecipeSha256 is string recipe && !HashEquals(recipe, identity.RecipeSha256) ||
                manifest.ExpectedHalconRuntimeSha256 is string runtime && !HashEquals(runtime, identity.RuntimeSha256)))
                throw new InvalidDataException("Provider lock conflicts with HALCON identity in the manifest.");
        }
        var runs = new Dictionary<string, HalconObservations>(StringComparer.Ordinal);
        foreach (string path in paths.Skip(1))
        {
            var (bytes, envelope) = Read<Envelope>(path, token);
            if (!HashEquals(lockHash, envelope.LockSha256) || envelope.Run.ValueKind != JsonValueKind.Object ||
                !envelope.Run.TryGetProperty("Engine", out var engine) || engine.ValueKind != JsonValueKind.String ||
                !identities.TryGetValue(engine.GetString()!, out var identity))
                throw new InvalidDataException("Observation requires a matching lock digest and registered provider.");
            if (envelope.Timing != identity.Timing) throw new InvalidDataException("Timing protocol differs from the provider lock.");
            var run = ReadRun(envelope.Run, bytes, manifest, manifestHash, minimumWidthPx, maximumWidthPx, identity, token);
            if (!runs.TryAdd(identity.Engine, run)) throw new InvalidDataException("Duplicate provider submission.");
        }
        return new Exchange(lockBytes, lockHash, runs, identities);
    }

    internal static object WriteProviders(string directory, Exchange exchange, IReadOnlyList<BenchmarkRow> rows)
    {
        File.WriteAllBytes(Path.Combine(directory, "providers.lock.input.json"), exchange.LockBytes);
        var lanes = new List<object>();
        var measured = new Dictionary<string, Observation[]> { ["SDK"] = rows.Select(r => FromSdk(r.Sample, r.Detected, r.DetectedMs)).ToArray() };
        var diagnostics = new Dictionary<string, Observation[]>();
        foreach (string engine in ProviderNames)
        {
            if (!exchange.Runs.TryGetValue(engine, out var run))
            {
                lanes.Add(new { Engine = engine, Status = "NotProvided", ManifestCases = rows.Count, SubmittedRows = 0 });
                continue;
            }
            string input = engine + ".input.json";
            File.WriteAllBytes(Path.Combine(directory, input), run.RawBytes);
            var observations = rows.Select(r =>
            {
                var value = run.ById[r.Id];
                return new Observation(r.Sample, value.Status, value.Decision, value.WidthPx, value.ElapsedMs);
            }).ToArray();
            bool declaredExecution = run.RunKind == "ExternalExecution";
            (declaredExecution ? measured : diagnostics).Add(engine, observations);
            lanes.Add(new { Engine = engine, Status = run.RunKind, ManifestCases = rows.Count, SubmittedRows = observations.Length,
                run.RunId, run.EngineVersion, run.FileSha256, Input = input, run.RecipeSha256, run.RuntimeSha256,
                run.HardwareId, run.ThreadPolicy, run.Backend, run.TimingScope, exchange.Identities[engine].Timing,
                Execution = declaredExecution ? Lane(observations, run.TimingScope) : null,
                ImporterSelfTest = declaredExecution ? null : Lane(observations, run.TimingScope) });
        }
        object[] Pairs(Dictionary<string, Observation[]> observations) => observations.SelectMany((a, i) => observations.Skip(i + 1).Select(b =>
            new { First = a.Key, Second = b.Key, Widths = Pair(a.Value, b.Value),
                Timing = CompareTiming(exchange.Identities.GetValueOrDefault(a.Key), exchange.Identities.GetValueOrDefault(b.Key), a.Value, b.Value) })).ToArray();
        return new { Version = 2, exchange.LockSha256, ManifestCases = rows.Count, ExternalExecutionCount = measured.Count - 1,
            Providers = lanes, ExecutionPairs = Pairs(measured), ImporterSelfTestPairs = Pairs(diagnostics) };
    }

    internal static JsonObject ProviderRow(BenchmarkRow row, Exchange exchange)
    {
        var output = JsonSerializer.SerializeToNode(row)!.AsObject();
        output.Remove("Halcon");
        output.Remove("ExternalRunKind");
        output["Providers"] = JsonSerializer.SerializeToNode(ProviderNames.Select(engine =>
        {
            exchange.Runs.TryGetValue(engine, out var run);
            return new { Engine = engine, SubmissionKind = run?.RunKind ?? "NotProvided", Observation = run?.ById[row.Id] };
        }));
        return output;
    }

    private static object CompareTiming(ProviderLock? first, ProviderLock? second, Observation[] a, Observation[] b)
    {
        var differences = new List<string>();
        if (first?.Timing == null || second?.Timing == null) differences.Add("ProtocolNotProvided");
        if (first != null && second != null)
        {
            if (first.HardwareId != second.HardwareId) differences.Add("HardwareId");
            if (first.ThreadPolicy != second.ThreadPolicy) differences.Add("ThreadPolicy");
            if (first.Backend != second.Backend) differences.Add("Backend");
            if (first.Timing != null && second.Timing != null && first.Timing != second.Timing) differences.Add("TimingProtocol");
        }
        var eligible = a.Zip(b).Where(p => p.First.Status == "Measured" && p.Second.Status == "Measured" &&
            p.First.Decision == p.Second.Decision).ToArray();
        return new { Status = differences.Count > 0 ? "NotComparable" : eligible.Length == 0 ? "NoPairedMeasurements" : "Comparable",
            Differences = differences, ManifestCases = a.Length, BothMeasuredSameDecision = eligible.Length,
            FirstMinusSecondMs = differences.Count == 0 && eligible.Length > 0
                ? Distribution(eligible.Select(p => p.First.ElapsedMs!.Value - p.Second.ElapsedMs!.Value)) : null };
    }
}
