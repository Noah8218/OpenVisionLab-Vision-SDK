using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using OpenVisionLab.Vision2D.Result;
using OpenVisionLab.Vision2D.Tool;

namespace OpenVisionLab.FirstInspection;

internal sealed record SlotPose([property: JsonRequired] double X, [property: JsonRequired] double Y,
    [property: JsonRequired] double Angle, [property: JsonRequired] double Scale)
{
    internal static SlotPose From(MatchingResult pose) => new(pose.Center.X, pose.Center.Y, pose.Angle, pose.Scale);
    internal MatchingResult ToMatch() => new(0, 0, new Point2f((float)X, (float)Y), new Rect2f(), Angle, Scale);
}

internal sealed record SlotHeader(string Kind, int Version, int Width, int Height, string ReferenceImageSha256,
    string RecipeSha256, string ModelSha256, SlotPose ReferencePose);

internal sealed record SlotBundle(SlotHeader Header, SlotRecipe Recipe, EdgeTemplateModelArtifact Model, string BundleSha256)
{
    internal const int MaxRecipeBytes = 64 * 1024;
    private const string Kind = "fixtured-slot-width-px";

    internal static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    internal static byte[] ReadBytes(string path, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using FileStream stream = File.OpenRead(path);
        if (stream.Length < 1 || stream.Length > limit) throw new InvalidDataException("Invalid file size: " + path);
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    internal static T ReadJson<T>(byte[] content) where T : class
    {
        ReadOnlySpan<byte> bytes = content;
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        return JsonSerializer.Deserialize<T>(bytes, SlotRecipe.Json) ?? throw new InvalidDataException("Missing " + typeof(T).Name);
    }

    internal static SlotBundle Open(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using FileStream file = File.OpenRead(path);
        if (file.Length < 1 || file.Length > 70 * 1024 * 1024) throw new InvalidDataException("Invalid slot bundle size.");
        string bundleHash = Convert.ToHexString(SHA256.HashData(file));
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        string[] names = { "slot.json", "recipe.json", "model.bin" };
        if (zip.Entries.Count != names.Length || names.Any(name => zip.Entries.Count(entry => entry.FullName == name) != 1))
            throw new InvalidDataException("Slot bundle must contain exactly slot.json, recipe.json and model.bin.");
        SlotHeader header = ReadJson<SlotHeader>(Program.ReadEntry(zip.GetEntry("slot.json")!, MaxRecipeBytes, token));
        byte[] recipeBytes = Program.ReadEntry(zip.GetEntry("recipe.json")!, MaxRecipeBytes, token);
        byte[] modelBytes = Program.ReadEntry(zip.GetEntry("model.bin")!, EdgeTemplateModelArtifactCodec.MaximumArtifactByteCount, token);
        if (header.Kind != Kind || header.Version != 1 || header.ReferencePose == null ||
            header.ReferenceImageSha256?.Length != 64 || !header.ReferenceImageSha256.All(Uri.IsHexDigit) ||
            header.RecipeSha256 != Hash(recipeBytes) || header.ModelSha256 != Hash(modelBytes))
            throw new InvalidDataException("Invalid slot bundle kind, schema, reference identity or content hash.");
        SlotRecipe recipe = ReadJson<SlotRecipe>(recipeBytes);
        recipe.Validate(header.Width, header.Height, header.ReferenceImageSha256);
        SlotPose pose = header.ReferencePose;
        SlotRect crop = recipe.DatumRoi;
        if (!SlotRecipe.PointInFrame(pose.X - crop.X, pose.Y - crop.Y, crop.Width, crop.Height) ||
            !double.IsFinite(pose.Angle) || pose.Angle < recipe.MinAngleDegrees || pose.Angle > recipe.MaxAngleDegrees || pose.Scale != 1)
            throw new InvalidDataException("Reference pose is outside the taught mark or fixed-scale angle range.");
        EdgeTemplateModelArtifact model = EdgeTemplateModelArtifactCodec.Decode(modelBytes, token);
        if (model.SourceId != header.ReferenceImageSha256 || model.Width != crop.Width || model.Height != crop.Height ||
            model.SourceChannels != 1 || model.Points.Count == 0)
            throw new InvalidDataException("Learned model does not match the reference image identity, crop or channel.");
        return new SlotBundle(header, recipe, model, bundleHash);
    }

    internal EdgeBasedTemplateMatchingTool RestoreMatcher(CancellationToken token)
    {
        var matcher = Recipe.CreateMatcher();
        try { matcher.SetLearnedModel(Model, token); return matcher; }
        catch { matcher.Dispose(); throw; }
    }

    internal static SlotBundle SaveNew(string path, int width, int height, string referenceHash, SlotPose referencePose,
        byte[] recipeBytes, byte[] modelBytes, CancellationToken token)
    {
        var header = new SlotHeader(Kind, 1, width, height, referenceHash, Hash(recipeBytes), Hash(modelBytes), referencePose);
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".slot-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (var entry in new[] { ("slot.json", JsonSerializer.SerializeToUtf8Bytes(header, SlotRecipe.Json)), ("recipe.json", recipeBytes), ("model.bin", modelBytes) })
                {
                    token.ThrowIfCancellationRequested();
                    using var stream = zip.CreateEntry(entry.Item1).Open();
                    stream.Write(entry.Item2);
                }
            }
            SlotBundle verified = Open(temporary, token);
            using (verified.RestoreMatcher(token)) { }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, false);
            return verified;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
