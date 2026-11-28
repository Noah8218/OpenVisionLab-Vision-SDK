#nullable enable
using System;
using System.Threading;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.FirstInspection;

namespace OpenVisionLab.FrameReplay.Services;

internal sealed record ReplaySetup(int Version, string ProfileFile, string ProfileSha256, FrameRunMode Mode, bool Diagnostics);
internal static class ReplaySetupStore
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter() } };
    internal static string PathFor(string profile) => Path.Combine(Path.GetDirectoryName(profile)!, ".replay-" + Path.GetFileName(profile) + ".json");
    internal static string Hash(string path) { using FileStream input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)); }
    internal static ReplaySetup? Load(string profile)
    {
        string path = PathFor(profile);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("Saved replay setup is too large. Reset it explicitly.");
        ReplaySetup setup = JsonSerializer.Deserialize<ReplaySetup>(File.ReadAllBytes(path), Json) ?? throw new InvalidDataException("Saved replay setup is empty.");
        if (setup.Version != 1 || setup.ProfileFile != Path.GetFileName(profile) || setup.ProfileSha256 != Hash(profile) || !Enum.IsDefined(setup.Mode)) throw new InvalidDataException("Saved replay setup is stale or incompatible. Reset it explicitly; no replay was started.");
        return setup;
    }
    internal static void Save(string profile, FrameRunMode mode, bool diagnostics)
    {
        string path = PathFor(profile), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        if (File.Exists(path)) _ = Load(profile); // Never overwrite an unrelated or stale settings file silently.
        try
        {
            HostOutputBundle.WriteNew(temporary, JsonSerializer.SerializeToUtf8Bytes(new ReplaySetup(1, Path.GetFileName(profile), Hash(profile), mode, diagnostics), Json), CancellationToken.None);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal static void Reset(string profile) { string path = PathFor(profile); if (File.Exists(path)) File.Delete(path); }
}
