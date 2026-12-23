using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace IcarusSaveBackup;

public sealed class SaveSnapshot
{
    public string ZipName { get; init; } = "";
    internal IReadOnlyList<RestoreGroup> Groups { get; init; } = [];
    public string CharacterName { get; init; } = "";
    public long? Xp { get; init; }
    public long? Level { get; init; }
    public bool HasDeadPlayer { get; init; }
    internal Dictionary<string, bool> CharacterDeaths { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Abandoned { get; init; }
    public DateTime? LastPlayed { get; init; }
    public int? TalentCount { get; init; }
    public string Location { get; init; } = "";
    public string ProspectId { get; init; } = "";
    public string Map { get; init; } = "";
    public string Biome { get; init; } = "";
    public string Difficulty { get; init; } = "";
    public string State { get; init; } = "";
    public int? ElapsedSeconds { get; init; }
    public string Host { get; init; } = "";
    public int? Credits { get; init; }
    public int? Exotics { get; init; }
    public int? Biomass { get; init; }
    public int? Refunds { get; init; }
    public int? Loadouts { get; init; }
    public long? TimeSurvived { get; init; }
    public long? Distance { get; init; }
    public long? TreesFelled { get; init; }
    public long? WoodCollected { get; init; }
    public long? StoneMined { get; init; }
    public long? WolfKills { get; init; }
    public int? Accolades { get; init; }
    public int? BestiaryAnimals { get; init; }
    public int? BestiaryFish { get; init; }
}

public static class SaveStats
{
    public static SaveSnapshot FromZip(string zipPath)
    {
        var snapshot = new SaveSnapshot { ZipName = Path.GetFileName(zipPath) };
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return Read(zip, snapshot.ZipName);
        }
        catch
        {
            return snapshot;
        }
    }

    private static SaveSnapshot Read(ZipArchive zip, string zipName)
    {
        var deaths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var character = ReadCharacter(zip, deaths);
        var prospect = ReadProspect(zip);
        var workshop = ReadWorkshop(zip);
        var trackers = ReadTrackers(zip);
        var bestiary = ReadBestiary(zip);

        return new SaveSnapshot
        {
            ZipName = zipName,
            Groups = new RestorePlan(zip).Groups,
            CharacterName = character.Name,
            Xp = character.Xp,
            Level = trackers.Level,
            HasDeadPlayer = character.Dead,
            CharacterDeaths = deaths,
            Abandoned = character.Abandoned,
            LastPlayed = character.LastPlayed,
            TalentCount = character.Talents,
            Location = character.Location,
            ProspectId = prospect.Id,
            Map = ProspectInfo.HumanizeMap(prospect.Map),
            Biome = HumanizeToken(prospect.Biome),
            Difficulty = prospect.Difficulty,
            State = prospect.State,
            ElapsedSeconds = prospect.Elapsed,
            Host = HumanizeHost(prospect.Host),
            Credits = workshop.Credits,
            Exotics = workshop.Exotics,
            Biomass = workshop.Biomass,
            Refunds = workshop.Refunds,
            Loadouts = workshop.Loadouts,
            TimeSurvived = trackers.TimeSurvived,
            Distance = trackers.Distance,
            TreesFelled = trackers.TreesFelled,
            WoodCollected = trackers.WoodCollected,
            StoneMined = trackers.StoneMined,
            WolfKills = trackers.WolfKills,
            Accolades = trackers.Accolades,
            BestiaryAnimals = bestiary.Animals,
            BestiaryFish = bestiary.Fish
        };
    }

    private static (string Name, long? Xp, bool Dead, bool Abandoned, DateTime? LastPlayed, int? Talents, string Location)
        ReadCharacter(ZipArchive zip, Dictionary<string, bool> deaths)
    {
        string name = "";
        long? xp = null;
        var dead = false;
        var abandoned = false;
        DateTime? lastPlayed = null;
        int? talents = null;
        var location = "";

        foreach (var json in ReadNamedJson(zip, "Characters.json"))
        {
            using var doc = TryParse(json);
            if (doc is null)
            {
                continue;
            }

            var root = doc.RootElement;
            var characterName = GetString(root, "CharacterName");
            name = FirstNonEmpty(name, characterName);
            if (characterName.Length > 0)
                deaths[characterName] = IsTrue(root, "IsDead");
            if (root.TryGetProperty("XP", out var xpEl) && xpEl.TryGetInt64(out var xpVal))
            {
                xp = xpVal;
            }

            dead = dead || IsTrue(root, "IsDead");
            abandoned = abandoned || IsTrue(root, "IsAbandoned");
            lastPlayed ??= UnixTime(root, "TimeLastPlayed");
            if (root.TryGetProperty("Talents", out var talentEl) && talentEl.ValueKind == JsonValueKind.Array)
            {
                talents = talentEl.GetArrayLength();
            }

            location = FirstNonEmpty(location, HumanizeToken(GetString(root, "Location")));
        }

        return (name, xp, dead, abandoned, lastPlayed, talents, location);
    }

    private static (string Id, string Map, string Biome, string Difficulty, string State, int? Elapsed, string Host)
        ReadProspect(ZipArchive zip)
    {
        foreach (var entry in zip.Entries)
        {
            if (!entry.Name.StartsWith("AssociatedProspects", StringComparison.OrdinalIgnoreCase) ||
                !entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var json in ReadEntryJson(entry))
            {
                using var doc = TryParse(json);
                if (doc is null)
                {
                    continue;
                }

                var root = doc.RootElement;
                if (!root.TryGetProperty("AssociatedProspect", out var prospect) ||
                    prospect.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var biome = "";
                if (prospect.TryGetProperty("AssociatedMembers", out var members) &&
                    members.ValueKind == JsonValueKind.Array &&
                    members.GetArrayLength() > 0)
                {
                    biome = GetString(members[0], "Status");
                }

                var host = "";
                if (root.TryGetProperty("HostedBy", out var hosted) && hosted.ValueKind == JsonValueKind.Object)
                {
                    host = GetString(hosted, "LastHostType");
                }

                int? elapsed = null;
                if (prospect.TryGetProperty("ElapsedTime", out var timeEl) && timeEl.TryGetInt32(out var timeVal))
                {
                    elapsed = timeVal;
                }

                return (
                    GetString(prospect, "ProspectID"),
                    GetString(prospect, "ProspectDTKey"),
                    biome,
                    GetString(prospect, "Difficulty"),
                    GetString(prospect, "ProspectState"),
                    elapsed,
                    host);
            }
        }

        return ("", "", "", "", "", null, "");
    }

    private static (int? Credits, int? Exotics, int? Biomass, int? Refunds, int? Loadouts) ReadWorkshop(ZipArchive zip)
    {
        int? credits = null, exotics = null, biomass = null, refunds = null, loadouts = null;
        foreach (var json in ReadNamedJson(zip, "Profile.json"))
        {
            using var doc = TryParse(json);
            if (doc is null || !doc.RootElement.TryGetProperty("MetaResources", out var resources) ||
                resources.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in resources.EnumerateArray())
            {
                var row = GetString(item, "MetaRow");
                if (!item.TryGetProperty("Count", out var countEl) || !countEl.TryGetInt32(out var count))
                {
                    continue;
                }

                switch (row)
                {
                    case "Credits": credits = count; break;
                    case "Exotic1": exotics = count; break;
                    case "Biomass": biomass = count; break;
                    case "Refund": refunds = count; break;
                }
            }
        }

        foreach (var json in ReadNamedJson(zip, "Loadouts.json"))
        {
            using var doc = TryParse(json);
            if (doc is not null &&
                doc.RootElement.TryGetProperty("Loadouts", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                loadouts = list.GetArrayLength();
            }
        }

        return (credits, exotics, biomass, refunds, loadouts);
    }

    private static (long? Level, long? TimeSurvived, long? Distance, long? TreesFelled, long? WoodCollected, long? StoneMined, long? WolfKills, int? Accolades)
        ReadTrackers(ZipArchive zip)
    {
        foreach (var json in ReadNamedJson(zip, "Accolades.json"))
        {
            using var doc = TryParse(json);
            if (doc is null)
            {
                continue;
            }

            var root = doc.RootElement;
            int? accolades = null;
            if (root.TryGetProperty("CompletedAccolades", out var completed) &&
                completed.ValueKind == JsonValueKind.Array)
            {
                accolades = completed.GetArrayLength();
            }

            if (!root.TryGetProperty("PlayerTrackers", out var trackers) ||
                trackers.ValueKind != JsonValueKind.Object)
            {
                return (null, null, null, null, null, null, null, accolades);
            }

            return (
                Tracker(trackers, "LevelReached"),
                Tracker(trackers, "TimeSurvived"),
                Tracker(trackers, "DistanceTraveled"),
                Tracker(trackers, "TreesFelled"),
                Tracker(trackers, "WoodCollected"),
                Tracker(trackers, "StoneMined"),
                Tracker(trackers, "WolfKills"),
                accolades);
        }

        return (null, null, null, null, null, null, null, null);
    }

    private static (int? Animals, int? Fish) ReadBestiary(ZipArchive zip)
    {
        foreach (var json in ReadNamedJson(zip, "BestiaryData.json"))
        {
            using var doc = TryParse(json);
            if (doc is null)
            {
                continue;
            }

            var root = doc.RootElement;
            int? animals = null, fish = null;
            if (root.TryGetProperty("BestiaryTracking", out var animalsEl) &&
                animalsEl.ValueKind == JsonValueKind.Array)
            {
                animals = animalsEl.GetArrayLength();
            }

            if (root.TryGetProperty("FishTracking", out var fishEl) &&
                fishEl.ValueKind == JsonValueKind.Array)
            {
                fish = fishEl.GetArrayLength();
            }

            return (animals, fish);
        }

        return (null, null);
    }

    private static long? Tracker(JsonElement trackers, string rowName)
    {
        var needle = $"RowName=\"{rowName}\"";
        foreach (var property in trackers.EnumerateObject())
        {
            if (!property.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.TryGetInt64(out var value))
            {
                return value;
            }
        }

        return null;
    }

    internal static IEnumerable<string> ReadNamedJson(ZipArchive zip, string fileName)
    {
        var entry = zip.Entries.FirstOrDefault(item =>
            item.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        return entry is null ? [] : ReadEntryJson(entry);
    }

    internal static IEnumerable<string> ReadEntryJson(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return Unwrap(reader.ReadToEnd());
    }

    private static List<string> Unwrap(string text)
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

    internal static JsonDocument? TryParse(string json)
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
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    internal static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static DateTime? UnixTime(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || !value.TryGetInt64(out var seconds) || seconds <= 0)
        {
            return null;
        }

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
        }
        catch
        {
            return null;
        }
    }

    private static string HumanizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        if (value.StartsWith("Prospect_", StringComparison.OrdinalIgnoreCase))
        {
            value = value["Prospect_".Length..];
        }

        return value.Replace('_', ' ');
    }

    private static string HumanizeHost(string value) => value switch
    {
        "LocalHost" => "Local",
        "" => "",
        _ => value
    };

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    public static string FormatNumber(long? value) =>
        value is null ? "—" : value.Value.ToString("N0", CultureInfo.CurrentCulture);

    public static string FormatDistance(long? value) =>
        value is null ? "—" : $"{FormatNumber(value)} game units";

    public static string FormatDuration(int? seconds)
    {
        if (seconds is null or < 0)
        {
            return "—";
        }

        var time = TimeSpan.FromSeconds(seconds.Value);
        if (time.TotalHours >= 48)
        {
            return $"{(int)time.TotalHours}h";
        }

        if (time.TotalHours >= 1)
        {
            return $"{(int)time.TotalHours}h {time.Minutes}m";
        }

        return $"{time.Minutes}m";
    }

    public static string FormatHours(long? seconds)
    {
        if (seconds is null or < 0)
        {
            return "—";
        }

        return $"{seconds.Value / 3600}h";
    }

    public static string OrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;
}
