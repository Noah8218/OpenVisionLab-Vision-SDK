#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace OpenVisionLab.FirstInspection;

internal sealed record ReplayProfile(int Version, string CameraId, string SettingsRevision, string ModelRevision, int Width, int Height, int Stride, FramePixelFormat Format, double Scale, double Offset, ushort? MissingValue, byte MissingGray, int MaximumItems, long MaximumRawBytes, FrameRunMode Mode, string SourceFile, string SourceSha256, int AcquisitionTimeoutMilliseconds = 0, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CalibrationId = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CalibrationRevision = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SimilarityCalibration? Calibration = null)
{
    internal FrameSettings Validate()
    {
        if ((Version != 1 && Version != 2) || string.IsNullOrWhiteSpace(CameraId) || ModelRevision != "horizontal-caliper-v1" || SourceFile != "source.raw" || SourceSha256 == null || SourceSha256.Length != 64 || !SourceSha256.All(Uri.IsHexDigit)
            || !Enum.IsDefined(Mode) || MaximumItems < 2 || MaximumItems > 32 || MaximumRawBytes < 1 || MaximumRawBytes > 256 * 1024 * 1024 || Width < 32 || Height < 32) throw new InvalidDataException("Unsupported or invalid Host profile.");
        FrameSettings settings = new FrameSettings(SettingsRevision, Width, Height, Stride, Format, Scale, Offset, MissingValue, MissingGray, ModelRevision, AcquisitionTimeoutMilliseconds, CalibrationId, CalibrationRevision);
        if (MaximumRawBytes < settings.RawBytes * 2L) throw new InvalidDataException("Host budget must hold the selected teach frame and a new shot.");
        return settings;
    }
}

internal static class ReplayProfileStore
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, IncludeFields = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter() } };
    internal static ReplayProfile Load(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(path) || new FileInfo(path).Length < 1 || new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("Host profile is missing, empty or exceeds its limit.");
        ReplayProfile profile = JsonSerializer.Deserialize<ReplayProfile>(File.ReadAllBytes(path), Json) ?? throw new InvalidDataException("Host profile is empty.");
        _ = profile.Validate();
        return profile;
    }
    internal static void SaveNew(string path, ReplayProfile profile, CancellationToken token)
    {
        _ = profile.Validate();
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".host-profile-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            HostOutputBundle.WriteNew(temporary, JsonSerializer.SerializeToUtf8Bytes(profile, Json), token);
            _ = Load(temporary, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal static byte[] ReadRaw(string profilePath, ReplayProfile profile, CancellationToken token)
    {
        FrameSettings settings = profile.Validate();
        string sourcePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilePath))!, profile.SourceFile);
        if (!File.Exists(sourcePath) || new FileInfo(sourcePath).Length != settings.RawBytes) throw new InvalidDataException("Source length differs from the confirmed frame profile.");
        byte[] raw = File.ReadAllBytes(sourcePath);
        if (Convert.ToHexString(SHA256.HashData(raw)) != profile.SourceSha256) throw new InvalidDataException("Source bytes differ from the confirmed profile hash.");
        token.ThrowIfCancellationRequested();
        return raw;
    }
}
