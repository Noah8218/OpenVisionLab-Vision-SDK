using System.Security.Cryptography;
using System.Text.Json;

namespace OpenVisionLab.InspectionQualification;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal static T Read<T>(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var document = JsonDocument.Parse(stream);
        CheckKeys(document.RootElement);
        return document.RootElement.Deserialize<T>(Json) ?? throw new InvalidDataException("Empty input document.");
    }

    private static void CheckKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) CheckKeys(item);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name)) throw new InvalidDataException("Repeated JSON field: " + property.Name);
                CheckKeys(property.Value);
            }
        }
    }

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static bool KnownIdentifier(string? value)
    {
        string? id = value?.Trim();
        return !string.IsNullOrEmpty(id) && !id.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            && !id.StartsWith("unknown-", StringComparison.OrdinalIgnoreCase);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length is < 3 or > 4)
                throw new ArgumentException("Expected policy batch.json result.json [observations.json], risk study.json result.json, cost study.json result.json, or alarm study.json result.json.");
            bool alarm = args[0] == "alarm";
            if (alarm && args.Length != 3) throw new ArgumentException("Expected alarm <input or -> <output or ->.");
            byte[] bytes;
            if (alarm && args[1] == "-")
            {
                using var buffer = new MemoryStream();
                Console.OpenStandardInput().CopyTo(buffer);
                bytes = buffer.ToArray();
            }
            else bytes = File.ReadAllBytes(args[1]);
            object result = args[0] switch
            {
                "policy" => PolicyReplay.Evaluate(bytes, args.Length == 4 ? File.ReadAllBytes(args[3]) : null),
                "risk" when args.Length == 3 => DecisionRisk.Evaluate(bytes),
                "cost" when args.Length == 3 => ReplacementCost.Evaluate(bytes),
                "alarm" when args.Length == 3 => AlarmAttribution.Evaluate(bytes),
                _ => throw new ArgumentException("Unknown command or unexpected argument.")
            };
            if (alarm && args[2] == "-")
            {
                Console.WriteLine(JsonSerializer.Serialize(result, Json));
                return 0;
            }
            string output = Path.GetFullPath(args[2]);
            string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, result, Json);
                File.Move(temporary, output);
            }
            finally { File.Delete(temporary); }
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (InvalidDataException e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
