using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IcarusSaveBackup;

public static class ItemKinds
{
    public const string Undefined = "Undefined";

    private const string WikiUrl = "https://icarus.wiki.gg/wiki/Module:Data/ItemsStatic?action=raw";
    private static readonly TimeSpan WikiRetry = TimeSpan.FromHours(12);
    private static readonly HttpClient Http = CreateHttp();
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static bool _loaded;
    private static bool _dirty;
    private static DateTime _fileWriteUtc;

    public static string Of(string rowName)
    {
        if (string.IsNullOrWhiteSpace(rowName) ||
            string.Equals(rowName, "None", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        lock (Gate)
        {
            Ensure();
            if (Map.TryGetValue(rowName, out var kind) && !string.IsNullOrWhiteSpace(kind))
            {
                return kind;
            }

            Map[rowName] = Undefined;
            _dirty = true;
            return Undefined;
        }
    }

    public static string Resolve(string name, string storedKind)
    {
        var row = ToRowName(name);
        lock (Gate)
        {
            Ensure();
            if (Map.TryGetValue(row, out var mapped) && IsKnown(mapped))
            {
                return mapped;
            }
        }

        if (IsKnown(storedKind))
        {
            return storedKind;
        }

        return string.IsNullOrWhiteSpace(row) ? storedKind ?? "" : Of(row);
    }

    public static string Group(string kind) => kind switch
    {
        "Tool" or "Weapon" => "Tool",
        "Disposable" => "Disposable",
        Undefined => Undefined,
        "Deployable" => "Deployable",
        "Upgrade" => "Upgrade",
        _ => ""
    };

    public static string ToRowName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "";
        }

        return name.Trim().Replace(' ', '_');
    }

    public static void Flush()
    {
        lock (Gate)
        {
            Ensure();
            if (_dirty)
            {
                Save();
            }
        }
    }

    public static void TryUpdateFromWiki()
    {
        try
        {
            lock (Gate)
            {
                Ensure();
                if (!ShouldFetchWiki())
                {
                    return;
                }
            }

            AppLog.Info("Updating item kinds from icarus.wiki.gg...");
            using var response = Http.GetAsync(WikiUrl).GetAwaiter().GetResult();
            StampWikiAttempt();
            if (!response.IsSuccessStatusCode)
            {
                AppLog.Warn($"Item kinds wiki returned {(int)response.StatusCode} {response.ReasonPhrase}.");
                return;
            }

            var lua = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var parsed = ParseWiki(lua);
            if (parsed.Count == 0)
            {
                AppLog.Warn("Item kinds wiki had no tagged rows.");
                return;
            }

            var added = 0;
            lock (Gate)
            {
                Ensure();
                foreach (var pair in parsed)
                {
                    if (!Map.TryGetValue(pair.Key, out var current) ||
                        string.IsNullOrWhiteSpace(current) ||
                        current == Undefined)
                    {
                        Map[pair.Key] = pair.Value;
                        added++;
                    }
                }

                if (added > 0)
                {
                    _dirty = true;
                    Save();
                }
            }

            StampWikiSuccess();
            AppLog.Info(added > 0
                ? $"Updated {added} item kind(s) from wiki."
                : "Item kinds wiki had no new names.");
        }
        catch (Exception ex)
        {
            StampWikiAttempt();
            AppLog.Warn($"Could not update item kinds from wiki: {ex.Message}");
        }
    }

    private static bool IsKnown(string? kind) =>
        !string.IsNullOrWhiteSpace(kind) && kind != Undefined;

    private static void Ensure()
    {
        ReloadIfExternalChanged();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        LoadEmbedded();
        if (File.Exists(AppPaths.ItemKindsFile))
        {
            LoadExternal();
        }
        else
        {
            _dirty = true;
            Save();
        }
    }

    private static void ReloadIfExternalChanged()
    {
        var path = AppPaths.ItemKindsFile;
        if (!_loaded || !File.Exists(path))
        {
            return;
        }

        var write = File.GetLastWriteTimeUtc(path);
        if (write <= _fileWriteUtc)
        {
            return;
        }

        LoadExternal();
        _fileWriteUtc = write;
    }

    private static void LoadEmbedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith("ItemKinds.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return;
        }

        try
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                return;
            }

            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            Merge(loaded);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not load bundled item kinds: {ex.Message}");
        }
    }

    private static void LoadExternal()
    {
        try
        {
            var json = File.ReadAllText(AppPaths.ItemKindsFile);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            Merge(loaded);
            _fileWriteUtc = File.GetLastWriteTimeUtc(AppPaths.ItemKindsFile);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read {AppPaths.ItemKindsFile}: {ex.Message}");
        }
    }

    private static void Merge(Dictionary<string, string>? loaded)
    {
        if (loaded is null)
        {
            return;
        }

        foreach (var pair in loaded)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
            {
                continue;
            }

            Map[pair.Key] = pair.Value;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            var ordered = Map
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            var path = AppPaths.ItemKindsFile;
            File.WriteAllText(path, JsonSerializer.Serialize(ordered, JsonOptions));
            _fileWriteUtc = File.GetLastWriteTimeUtc(path);
            _dirty = false;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not write item kinds: {ex.Message}");
        }
    }

    private static bool ShouldFetchWiki()
    {
        var stamp = ReadStamp();
        if (stamp is null)
        {
            return true;
        }

        return DateTime.UtcNow - stamp > WikiRetry;
    }

    private static DateTime? ReadStamp()
    {
        try
        {
            var path = AppPaths.ItemKindsWikiStampFile;
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path).Trim();
            return DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                ? at.ToUniversalTime()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static void StampWikiAttempt() => WriteStamp(DateTime.UtcNow);

    private static void StampWikiSuccess() => WriteStamp(DateTime.UtcNow);

    private static void WriteStamp(DateTime utc)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            File.WriteAllText(AppPaths.ItemKindsWikiStampFile, utc.ToString("o"));
        }
        catch
        {
            // Stamp is best-effort.
        }
    }

    private static Dictionary<string, string> ParseWiki(string lua)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parts = Regex.Split(lua, "Name = \"");
        foreach (var part in parts.Skip(1))
        {
            var end = part.IndexOf('"');
            if (end < 1)
            {
                continue;
            }

            var name = part[..end];
            var body = part.Length > 2500 ? part[..2500] : part;
            var kind = KindFromTags(body);
            if (kind is not null)
            {
                map[name] = kind;
            }
        }

        return map;
    }

    private static string? KindFromTags(string body)
    {
        if (body.Contains("Item.Tool", StringComparison.Ordinal))
        {
            return "Tool";
        }

        if (body.Contains("Item.Weapon", StringComparison.Ordinal))
        {
            return "Weapon";
        }

        if (body.Contains("Item.Consumable", StringComparison.Ordinal) ||
            body.Contains("Item.Medicine", StringComparison.Ordinal) ||
            body.Contains("Item.Ammo", StringComparison.Ordinal))
        {
            return "Disposable";
        }

        if (body.Contains("Item.Deployable", StringComparison.Ordinal))
        {
            return "Deployable";
        }

        if (body.Contains("Item.Upgrade", StringComparison.Ordinal))
        {
            return "Upgrade";
        }

        return null;
    }

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IcarusSaveBackup/1.0 (item-kinds refresh)");
        return client;
    }
}
