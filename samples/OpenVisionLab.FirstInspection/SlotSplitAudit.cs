using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace OpenVisionLab.FirstInspection;

internal static class SlotSplitAudit
{
    private sealed record Entry(string ManifestSha256, string DatasetId, string ConditionId, string Split, string SectionId,
        string Id, string? PartId, string? LotId, string? SessionId, string? RemountId, string TruthClass, string ImageSha256, string PixelSha256, int Width, int Height);

    internal static int Run(string destination, IEnumerable<string> manifests, CancellationToken token, Action<object> write)
    {
        destination = Path.GetFullPath(destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Choose a new audit report path.");
        var entries = new List<Entry>();
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in manifests)
        {
            string path = Path.GetFullPath(name);
            var (bytes, manifest) = SlotBenchmark.ReadManifest(path, token, auditMissingProvenance: true);
            string sha = SlotBundle.Hash(bytes);
            if (!sources.TryAdd(sha, path)) throw new InvalidDataException("The same manifest bytes were supplied twice.");
            foreach (var sample in manifest.Cases)
            {
                string frame = Path.GetFullPath(sample.Image, Path.GetDirectoryName(path)!);
                using var image = SlotCommand.ReadGray8(frame, out string rawSha, token);
                if (!string.Equals(rawSha, sample.ImageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Frame bytes differ from the frozen manifest: " + sample.Id);
                entries.Add(new(sha, manifest.DatasetId, manifest.ConditionId, manifest.Split.Trim(), manifest.SectionId, sample.Id,
                    sample.PartId?.Trim(), sample.LotId?.Trim(), sample.SessionId?.Trim(), sample.RemountId?.Trim(), sample.TruthClass, rawSha, PixelHash(image, token), image.Width, image.Height));
            }
        }
        var groups = entries.GroupBy(e => e.PixelSha256).ToArray();
        var repeats = groups.Where(g => g.Count() > 1).Select(g => new
        {
            PixelSha256 = g.Key, Cases = g.Count(), UniqueFileHashes = g.Select(e => e.ImageSha256).Distinct().Count(),
            Splits = g.Select(e => e.Split).Distinct().ToArray(), Entries = g.ToArray()
        }).ToArray();
        int cross = repeats.Count(g => g.Splits.Length > 1);
        var lots = entries.Where(e => Known(e.LotId)).GroupBy(e => e.LotId).Where(CrossesSplits)
            .Select(g => new { LotId = g.Key, Rows = g.ToArray() }).ToArray();
        var parts = entries.Where(e => Known(e.LotId) && Known(e.PartId)).GroupBy(e => (e.LotId, e.PartId))
            .Where(CrossesSplits).Select(g => new { g.Key.LotId, g.Key.PartId, Rows = g.ToArray() }).ToArray();
        var mounts = entries.Where(e => Known(e.LotId) && Known(e.PartId) && Known(e.RemountId))
            .GroupBy(e => (e.LotId, e.PartId, e.RemountId)).Where(CrossesSplits)
            .Select(g => new { g.Key.LotId, g.Key.PartId, g.Key.RemountId, Rows = g.ToArray() }).ToArray();
        var unverified = entries.Where(e => !Known(e.LotId) || !Known(e.PartId) || !Known(e.SessionId) || !Known(e.RemountId)).ToArray();
        bool physicalOverlap = lots.Length != 0 || parts.Length != 0 || mounts.Length != 0;
        string status = cross != 0 ? "CrossSplitPixelOverlap" : physicalOverlap ? "CrossSplitPhysicalOverlap" : "NoCrossSplitPixelOverlap";
        string physicalStatus = physicalOverlap ? "Overlap" : unverified.Length != 0 ? "IncompleteProvenance" : "NoCrossSplitPhysicalOverlap";
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, new { Version = 2, Status = status, Manifests = sources,
                    ManifestCases = entries.Count, UniqueEncodedFiles = entries.Select(e => e.ImageSha256).Distinct().Count(),
                    UniqueDecodedFrames = groups.Length, CrossSplitGroups = cross, DuplicateGroups = repeats,
                    PhysicalStatus = physicalStatus, CrossSplitLots = lots, CrossSplitParts = parts, CrossSplitRemounts = mounts,
                    IncompleteProvenanceCases = unverified.Length, IncompleteProvenanceRows = unverified, Rows = entries }, SlotRecipe.Json);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
        }
        finally { File.Delete(temporary); }
        write(new { Status = status, PhysicalStatus = physicalStatus, ManifestCases = entries.Count, UniqueDecodedFrames = groups.Length,
            CrossSplitGroups = cross, IncompleteProvenanceCases = unverified.Length, Report = destination });
        return cross == 0 && !physicalOverlap ? 0 : 2;
    }

    private static bool CrossesSplits(IEnumerable<Entry> rows) => rows.Select(e => e.Split).Distinct(StringComparer.Ordinal).Skip(1).Any();

    private static bool Known(string? key) => !string.IsNullOrWhiteSpace(key) &&
        !key.Equals("unknown", StringComparison.OrdinalIgnoreCase) && !key.StartsWith("unknown-", StringComparison.OrdinalIgnoreCase);

    // Same byte convention as EdgeFeatureSupportEvidence.DecodedFrameSha256. Slot inputs are native Gray8.
    private static string PixelHash(Mat image, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes("OVL-EdgeFeatureSupport:decoded-u8:v1\0"));
        Span<byte> shape = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(shape, image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(shape[4..], image.Height);
        BinaryPrimitives.WriteInt32LittleEndian(shape[8..], 1);
        hash.AppendData(shape);
        var row = new byte[image.Width];
        for (int y = 0; y < image.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            Marshal.Copy(image.Ptr(y), row, 0, row.Length);
            hash.AppendData(row);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
