using System.IO.Compression;
using System.Text.Json;

namespace IcarusSaveBackup;

public sealed record ProspectSnapshot(string Id, string Map, bool HasDeadPlayer = false)
{
    public static ProspectSnapshot Empty { get; } = new("", "", false);

    public string GroupKey =>
        !string.IsNullOrWhiteSpace(Id) ? Id.Trim() :
        !string.IsNullOrWhiteSpace(Map) ? Map.Trim() :
        "unknown";

    public string Display
    {
        get
        {
            var map = ProspectInfo.HumanizeMap(Map);
            if (string.IsNullOrWhiteSpace(Id))
            {
                return map;
            }

            if (string.IsNullOrWhiteSpace(map) ||
                Id.Contains(map, StringComparison.OrdinalIgnoreCase))
            {
                return Id;
            }

            return $"{Id} — {map}";
        }
    }

    public string Slug => ProspectInfo.Slug(GroupKey);

    public bool SameGroup(ProspectSnapshot other) =>
        string.Equals(GroupKey, other.GroupKey, StringComparison.OrdinalIgnoreCase);
}

public static class ProspectInfo
{
    public static ProspectSnapshot FromZip(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return Read(
                ReadZipJson(zip, "Characters.json"),
                ReadAssociatedFromZip(zip),
                ReadProspectFileNames(zip));
        }
        catch
        {
            return ProspectSnapshot.Empty;
        }
    }

    public static ProspectSnapshot FromFolder(string watch)
    {
        try
        {
            if (!Directory.Exists(watch))
            {
                return ProspectSnapshot.Empty;
            }

            var characters = Directory.EnumerateFiles(watch, "Characters.json", SearchOption.AllDirectories)
                .Where(path => !HasIgnoredFolder(path))
                .SelectMany(ReadWrappedJsonFile)
                .ToList();
            var associated = Directory.EnumerateFiles(watch, "AssociatedProspects*.json", SearchOption.AllDirectories)
                .Where(path => !HasIgnoredFolder(path))
                .Select(ReadAssociatedFromText)
                .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Id) || !string.IsNullOrWhiteSpace(item.Map));

            var names = Directory.EnumerateFiles(watch, "*.json", SearchOption.AllDirectories)
                .Where(path => !HasIgnoredFolder(path) && IsProspectsFile(path))
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Read(characters, associated, names);
        }
        catch
        {
            return ProspectSnapshot.Empty;
        }
    }

    public static string Slug(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "unknown";
        }

        var chars = key.Trim().Select(ch =>
            char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
        var slug = new string(chars);
        while (slug.Contains("__", StringComparison.Ordinal))
        {
            slug = slug.Replace("__", "_", StringComparison.Ordinal);
        }

        slug = slug.Trim('_');
        if (slug.Length == 0)
        {
            return "unknown";
        }

        return slug.Length <= 60 ? slug : slug[..60];
    }

    public static string HumanizeMap(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "";
        }

        if (key.StartsWith("OpenWorld_", StringComparison.OrdinalIgnoreCase))
        {
            return key["OpenWorld_".Length..];
        }

        return key.Replace('_', ' ');
    }

    private static ProspectSnapshot Read(
        IReadOnlyList<string> characterJson,
        (string Id, string Map) associated,
        IReadOnlyList<string>? prospectFiles = null)
    {
        var lastIds = new List<string>();
        var dead = false;
        foreach (var json in characterJson)
        {
            using var doc = TryParse(json);
            if (doc is null)
            {
                continue;
            }

            var root = doc.RootElement;
            if (root.TryGetProperty("LastProspectId", out var id) &&
                id.ValueKind == JsonValueKind.String &&
                id.GetString() is { Length: > 0 } value &&
                !lastIds.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                lastIds.Add(value);
            }

            if (IsTrue(root, "IsDead"))
            {
                dead = true;
            }
        }

        var name = FirstNonEmpty(associated.Id, lastIds.FirstOrDefault());
        if (string.IsNullOrWhiteSpace(name) && prospectFiles is { Count: > 0 })
        {
            name = prospectFiles[0];
        }

        return new ProspectSnapshot(name ?? "", associated.Map ?? "", dead);
    }

    private static List<string> ReadProspectFileNames(ZipArchive zip) =>
        zip.Entries
            .Where(entry =>
                entry.FullName.Contains("Prospects/", StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.Contains(@"Prospects\", StringComparison.OrdinalIgnoreCase))
            .Select(entry => Path.GetFileNameWithoutExtension(entry.Name))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string> ReadZipJson(ZipArchive zip, string fileName)
    {
        var entry = zip.Entries.FirstOrDefault(item =>
            item.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        return entry is null ? [] : ReadWrappedJson(entry).ToList();
    }

    private static (string Id, string Map) ReadAssociatedFromZip(ZipArchive zip)
    {
        foreach (var entry in zip.Entries)
        {
            if (!entry.Name.StartsWith("AssociatedProspects", StringComparison.OrdinalIgnoreCase) ||
                !entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var json in ReadWrappedJson(entry))
            {
                var parsed = ParseAssociatedInner(json);
                if (!string.IsNullOrWhiteSpace(parsed.Id) || !string.IsNullOrWhiteSpace(parsed.Map))
                {
                    return parsed;
                }
            }
        }

        return ("", "");
    }

    private static (string Id, string Map) ReadAssociatedFromText(string path)
    {
        foreach (var json in ReadWrappedJsonFile(path))
        {
            var parsed = ParseAssociatedInner(json);
            if (!string.IsNullOrWhiteSpace(parsed.Id) || !string.IsNullOrWhiteSpace(parsed.Map))
            {
                return parsed;
            }
        }

        return ("", "");
    }

    private static (string Id, string Map) ParseAssociatedInner(string json)
    {
        using var doc = TryParse(json);
        if (doc is null)
        {
            return ("", "");
        }

        var root = doc.RootElement;
        if (root.TryGetProperty("AssociatedProspect", out var prospect) &&
            prospect.ValueKind == JsonValueKind.Object)
        {
            return (GetString(prospect, "ProspectID"), GetString(prospect, "ProspectDTKey"));
        }

        return ("", "");
    }

    private static IEnumerable<string> ReadWrappedJsonFile(string path) =>
        ReadWrappedJsonText(File.ReadAllText(path));

    private static IEnumerable<string> ReadWrappedJson(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return ReadWrappedJsonText(reader.ReadToEnd());
    }

    private static List<string> ReadWrappedJsonText(string text)
    {
        using var doc = TryParse(text);
        if (doc is null)
        {
            return [];
        }

        var inner = new List<string>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } json)
                    {
                        inner.Add(json);
                    }
                }
            }
        }

        return inner.Count > 0 ? inner : [text];
    }

    private static JsonDocument? TryParse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.True;

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static bool IsProspectsFile(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part.Equals("Prospects", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasIgnoredFolder(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part.Equals(BackupService.RestoreSafetyFolderName, StringComparison.OrdinalIgnoreCase));
    }
}
