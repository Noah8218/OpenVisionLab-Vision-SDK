#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Diagnostics.CodeAnalysis;

namespace OpenVisionLab.FirstInspection;

// File publication and recovery belong to the Host. Paths in the manifest are flat bundle-relative names.
internal sealed record HostOutputIdentity(string CommandId, string[] ShotIds, string CameraId, string SettingsRevision, string ModelRevision, string ProfileSha256, string RestoredProfileSha256, string TeachingSha256, string SourceSha256, string? RetryOfCommandId = null);
internal sealed record HostOutputFile(string Path, long Bytes, string Sha256);
internal sealed record HostOutputManifest(int SchemaVersion, HostOutputIdentity Identity, HostOutputFile[] Files);
internal sealed record HostOutputMarker(int SchemaVersion, string CommandId, string ManifestSha256);
internal sealed record HostOutputVerification(string Status, string Reason, string? CommandId, int VerifiedFiles, string? ErrorType = null);

internal static class HostOutputBundle
{
    internal const string ManifestName = "bundle.manifest.json", MarkerName = "complete.marker.json";
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
    private static readonly string[] MetadataFiles = { "teach.raw", "teach.json", "confirmed-host.json", "source.raw", "result.json" };
    private static readonly char[] InvalidFilenameCharacters = { '/', '\\', ':' };

    internal static void Publish(string directory, HostOutputIdentity identity, CancellationToken token, Action? beforeMarker = null)
    {
        string root = Path.GetFullPath(directory);
        HostOutputFile[] files = RequiredFiles(identity.ShotIds).Select(name =>
        {
            token.ThrowIfCancellationRequested();
            string path = Inside(root, name);
            return new HostOutputFile(name, new FileInfo(path).Length, Hash(path));
        }).ToArray();
        HostOutputManifest manifest = new HostOutputManifest(1, identity, files);
        Validate(root, manifest, token);
        WriteNew(Path.Combine(root, ManifestName), JsonSerializer.SerializeToUtf8Bytes(manifest, Json), token);
        beforeMarker?.Invoke(); // Internal checkpoint for deterministic interruption evidence.
        WriteNew(Path.Combine(root, MarkerName), JsonSerializer.SerializeToUtf8Bytes(new HostOutputMarker(1, identity.CommandId, Hash(Path.Combine(root, ManifestName))), Json), token);
    }

    internal static HostOutputVerification Verify(string directory, CancellationToken token)
    {
        string root = Path.GetFullPath(directory);
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(root) || !File.Exists(Path.Combine(root, MarkerName))) return new HostOutputVerification("Incomplete", "Completion marker is absent; no completed bundle is asserted.", null, 0);
        string? commandId = null;
        try
        {
            HostOutputMarker marker = Read<HostOutputMarker>(Inside(root, MarkerName));
            commandId = marker.CommandId;
            Check(marker.SchemaVersion == 1 && SafeId(commandId), "Unsupported or invalid completion marker.");
            string manifestPath = Inside(root, ManifestName);
            Check(File.Exists(manifestPath) && Hash(manifestPath) == marker.ManifestSha256, "Completed manifest is missing or its hash differs.");
            HostOutputManifest manifest = Read<HostOutputManifest>(manifestPath);
            Check(manifest.Identity != null && manifest.Identity.CommandId == commandId, "Marker and manifest command identity differ.");
            Validate(root, manifest, token);
            return new HostOutputVerification("Complete", "Marker, required files, hashes and recorded identities agree.", commandId, manifest.Files.Length);
        }
        catch (Exception error) when (error is InvalidDataException || error is JsonException || error is ArgumentException || error is InvalidOperationException || error is KeyNotFoundException || error is OverflowException)
        {
            return new HostOutputVerification("Corrupt", error.Message, commandId, 0, error.GetType().FullName);
        }
    }

    private static IEnumerable<string> RequiredFiles(IEnumerable<string> shots) => shots.SelectMany(id => new[] { id + ".raw", id + ".gray8", id + ".rgba" }).Concat(MetadataFiles);

    private static void Validate(string root, HostOutputManifest manifest, CancellationToken token)
    {
        HostOutputIdentity identity = manifest.Identity;
        Check(manifest.SchemaVersion == 1 && identity != null && SafeId(identity.CommandId) && identity.ShotIds != null && identity.ShotIds.Length >= 1 && identity.ShotIds.Length <= 32, "Invalid bundle identity or schema.");
        Check(identity.ShotIds.All(SafeId) && identity.ShotIds.Distinct(StringComparer.Ordinal).Count() == identity.ShotIds.Length, "Shot identities must be unique safe names.");
        Check(!string.IsNullOrWhiteSpace(identity.CameraId) && !string.IsNullOrWhiteSpace(identity.SettingsRevision) && !string.IsNullOrWhiteSpace(identity.ModelRevision), "Camera/settings/model identity is missing.");
        string[] expected = RequiredFiles(identity.ShotIds).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Check(manifest.Files != null && manifest.Files.All(f => f != null) && manifest.Files.Select(f => f.Path).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected), "Manifest must list exactly the required bundle-relative files.");
        Dictionary<string, HostOutputFile> files = manifest.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (HostOutputFile file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            string path = Inside(root, file.Path);
            Check(File.Exists(path) && new FileInfo(path).Length == file.Bytes && Hash(path) == file.Sha256, "Required file is missing or bytes/hash differ: " + file.Path);
        }
        using JsonDocument resultDocument = ReadDocument(Inside(root, "result.json"));
        using JsonDocument profileDocument = ReadDocument(Inside(root, "confirmed-host.json"));
        using JsonDocument teachingDocument = ReadDocument(Inside(root, "teach.json"));
        JsonElement result = resultDocument.RootElement, profile = profileDocument.RootElement, teaching = teachingDocument.RootElement;
        Check(Same(result, "CommandId", identity.CommandId) && result.GetProperty("SchemaVersion").GetInt32() == 2, "Result command/schema differs.");
        if (identity.RetryOfCommandId != null) Check(SafeId(identity.RetryOfCommandId) && Same(result, "RetryOfCommandId", identity.RetryOfCommandId), "Retry origin command differs.");
        Check(Same(result, "ProfileSha256", identity.ProfileSha256) && Same(result, "RestoredProfileSha256", identity.RestoredProfileSha256) && files["confirmed-host.json"].Sha256 == identity.RestoredProfileSha256, "Profile identity/hash differs.");
        Check(Same(result, "InputSha256", identity.SourceSha256) && Same(profile, "SourceSha256", identity.SourceSha256) && files["source.raw"].Sha256 == identity.SourceSha256, "Source identity/hash differs.");
        Check(files["teach.json"].Sha256 == identity.TeachingSha256 && Same(result.GetProperty("Teaching"), "Sha256", identity.TeachingSha256), "Teaching identity/hash differs.");
        foreach (JsonElement settings in new[] { profile, result.GetProperty("Settings") })
            Check(Same(settings, "CameraId", identity.CameraId) && Same(settings, "SettingsRevision", identity.SettingsRevision) && Same(settings, "ModelRevision", identity.ModelRevision), "Camera/settings/model revision differs.");
        Check(JsonSerializer.Serialize(profile) == JsonSerializer.Serialize(result.GetProperty("Settings")), "Restored settings differ from the result snapshot.");
        JsonElement[] outcomes = result.GetProperty("Outcomes").EnumerateArray().ToArray();
        Check(outcomes.Select(o => o.GetProperty("ShotId").GetString()).SequenceEqual(identity.ShotIds), "Result shots differ from the manifest.");
        long width = profile.GetProperty("Width").GetInt32(), height = profile.GetProperty("Height").GetInt32(), stride = profile.GetProperty("Stride").GetInt32();
        Check(width > 0 && height > 0 && stride >= width, "Invalid saved frame size.");
        foreach (JsonElement outcome in outcomes)
        {
            string shot = outcome.GetProperty("ShotId").GetString()!;
            Check(Same(outcome, "CommandId", identity.CommandId), "Terminal command identity differs.");
            ValidateContext(outcome.GetProperty("Context"), identity, shot);
            JsonElement ticket = outcome.GetProperty("Ticket");
            Check(Same(ticket, "CommandId", identity.CommandId) && Same(ticket, "ShotId", shot), "Terminal ticket identity differs.");
            Check(files[shot + ".raw"].Bytes == checked(stride * height) && files[shot + ".gray8"].Bytes == checked(width * height) && files[shot + ".rgba"].Bytes == checked(width * height * 4), "Saved pixel payload size differs.");
        }
        Check(Same(teaching, "ModelRevision", identity.ModelRevision) && Same(teaching, "SettingsRevision", identity.SettingsRevision), "Teaching model/settings revision differs.");
        string teachingShot = teaching.GetProperty("Context").GetProperty("ShotId").GetString()!;
        Check(identity.ShotIds.Contains(teachingShot), "Teaching refers to a shot outside the bundle.");
        ValidateContext(teaching.GetProperty("Context"), identity, teachingShot);
        Check(files["teach.raw"].Sha256 == files[teachingShot + ".raw"].Sha256 && Same(teaching, "RawSha256", files["teach.raw"].Sha256), "Teaching raw differs from its selected shot.");
        JsonElement[] artifacts = result.GetProperty("Artifacts").EnumerateArray().ToArray();
        Check(artifacts.Select(a => a.GetProperty("ShotId").GetString()).SequenceEqual(identity.ShotIds), "Artifact shots differ.");
        foreach (JsonElement artifact in artifacts)
        foreach ((string role, string suffix) in new[] { ("Raw", ".raw"), ("Gray8", ".gray8"), ("PreviewRgba", ".rgba") })
        {
            string name = artifact.GetProperty("ShotId").GetString() + suffix;
            JsonElement entry = artifact.GetProperty(role);
            Check(Path.GetFileName(entry.GetProperty("Path").GetString()) == name && Same(entry, "Sha256", files[name].Sha256), "Artifact path/hash differs: " + name);
        }
    }

    private static void ValidateContext(JsonElement context, HostOutputIdentity identity, string shot)
    {
        Check(Same(context, "CommandId", identity.CommandId) && Same(context, "ShotId", shot) && Same(context, "CameraId", identity.CameraId)
            && Same(context, "SettingsRevision", identity.SettingsRevision) && Same(context, "ModelRevision", identity.ModelRevision), "Frame context identity differs.");
        JsonElement ticket = context.GetProperty("Ticket"), settings = ticket.GetProperty("Settings");
        Check(Same(ticket, "CommandId", identity.CommandId) && Same(ticket, "ShotId", shot) && Same(settings, "Revision", identity.SettingsRevision) && Same(settings, "ModelRevision", identity.ModelRevision), "Frame ticket/settings identity differs.");
    }

    private static string Inside(string root, string name)
    {
        Check(!string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name && name != "." && name != ".." && name.IndexOfAny(InvalidFilenameCharacters) < 0, "Bundle path must be a flat relative filename.");
        string path = Path.Combine(root, name);
        Check(!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "Bundle evidence cannot refer through a file link.");
        return path;
    }
    private static T Read<T>(string path)
    {
        Check(new FileInfo(path).Length <= 1024 * 1024, "Bundle metadata exceeds its size limit.");
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Bundle metadata is empty.");
    }
    private static JsonDocument ReadDocument(string path)
    {
        Check(new FileInfo(path).Length <= 16 * 1024 * 1024, "Bundle evidence JSON exceeds its size limit.");
        return JsonDocument.Parse(File.ReadAllBytes(path));
    }
    private static bool Same(JsonElement value, string name, string expected) => value.TryGetProperty(name, out JsonElement actual) && actual.ValueKind == JsonValueKind.String && actual.GetString() == expected;
    private static bool SafeId(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && value.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
    private static void Check([DoesNotReturnIf(false)] bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
    private static string Hash(string path) { using FileStream input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)); }
    internal static void WriteNew(string path, byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, ".bundle-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(data); stream.Flush(true); }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, false);
        }
        catch (Exception error) { error.Data["FailureStage"] = "Save"; throw; }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
