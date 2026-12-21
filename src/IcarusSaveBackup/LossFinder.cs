namespace IcarusSaveBackup;

public enum ItemStatus { Lost, Owned, Unknown }

public sealed record ItemLoss(
    string Name,
    string Kind,
    string Place,
    int Quantity,
    string Prospect,
    string ProspectKey,
    string LastSeenZip,
    string LastSeenPath,
    DateTime LastSeenTime,
    DateTime? LiveTime,
    ItemStatus Status,
    string Location)
{
    public bool CanInsert => Status == ItemStatus.Lost && Quantity > 0 &&
        LiveTime.HasValue && File.Exists(LastSeenPath);
}

public sealed record LossQuery(
    IReadOnlySet<string> Categories,
    bool Player,
    bool Mount,
    bool Base,
    string Name = "",
    ItemStatus? Status = ItemStatus.Lost,
    bool IncludeHistory = false)
{
    public static LossQuery Default { get; } = new(
        new HashSet<string>(ItemCategory.DefaultLossCategories, StringComparer.OrdinalIgnoreCase),
        true,
        true,
        true);

    public bool AnyKind => Categories.Count > 0;

    public bool AnyPlace => Player || Mount || Base;
}

public static class LossFinder
{
    private static readonly Dictionary<string, string> DisplayNames = LoadDisplayNames();

    public static string DisplayName(string name) =>
        DisplayNames.GetValueOrDefault(ItemKinds.ToRowName(name), name);

    private static Dictionary<string, string> LoadDisplayNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(LossFinder).Assembly.GetManifestResourceStream("icarus-item-names.txt");
        if (stream is null)
        {
            return names;
        }

        using var reader = new StreamReader(stream);
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            if (fields.Length >= 2)
            {
                names[fields[0]] = fields[1];
            }
        }

        return names;
    }

    public static IReadOnlyList<ItemLoss> Find(
        IReadOnlyList<HistoryZip> zips,
        LossQuery query,
        string? watchFolder = null,
        IProgress<string>? progress = null)
    {
        if (!query.AnyKind || !query.AnyPlace)
        {
            return [];
        }

        var results = new List<ItemLoss>();
        var filter = query.Name.Trim().Replace('_', ' ');
        var seen = ReadSightings(zips, query, filter, progress);
        var live = LiveProspects(watchFolder);
        foreach (var prospect in seen.Keys.Union(live.Keys, StringComparer.OrdinalIgnoreCase))
        {
            if (query.Status == ItemStatus.Lost && !seen.ContainsKey(prospect))
            {
                continue;
            }

            progress?.Report($"Checking live inventory · {prospect}");
            var previous = seen.GetValueOrDefault(prospect) ?? [];
            var current = new List<InventoryItem>();
            DateTime? liveTime = null;
            if (live.TryGetValue(prospect, out var path))
            {
                var stamp = File.GetLastWriteTime(path);
                var items = InventoryReader.FromProspectFile(path);
                if (items is not null && File.Exists(path) && File.GetLastWriteTime(path) == stamp)
                {
                    liveTime = stamp;
                    current.AddRange(items.Where(item => Matches(item, query, filter)));
                }
            }

            if (liveTime is { } at && query.Status is null or ItemStatus.Owned)
            {
                foreach (var item in current.Where(item => PlaceWanted(PlaceOf(item.Source), query)))
                {
                    previous.TryGetValue(item.Name, out var backup);
                    results.Add(new ItemLoss(item.Name, ItemCategory.Of(item.Name, item.Kind), PlaceOf(item.Source),
                        item.Count, prospect, prospect, backup?.Zip ?? "", backup?.Path ?? "",
                        at, at, ItemStatus.Owned, item.Source));
                }
            }

            var status = liveTime.HasValue ? ItemStatus.Lost : ItemStatus.Unknown;
            if (query.Status is null || query.Status == status)
            {
                var owned = current.ToLookup(item => item.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var (name, snapshot) in previous)
                {
                    foreach (var (source, count) in MissingQuantities(snapshot, owned[name]))
                    {
                        var place = PlaceOf(source);
                        if (PlaceWanted(place, query))
                        {
                            results.Add(new ItemLoss(name, snapshot.Category, place, count, prospect, prospect,
                                snapshot.Zip, snapshot.Path, snapshot.At, liveTime, status, source));
                        }
                    }
                }
            }
        }

        return results
            .OrderByDescending(loss => loss.LastSeenTime)
            .ThenBy(loss => loss.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(loss => loss.Location, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, Dictionary<string, Sighting>> ReadSightings(
        IReadOnlyList<HistoryZip> zips, LossQuery query, string filter, IProgress<string>? progress)
    {
        var seen = new Dictionary<string, Dictionary<string, Sighting>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < zips.Count; i++)
        {
            var zip = zips[i];
            progress?.Report($"Reading backup {i + 1}/{zips.Count} · {zip.Name}");
            try
            {
                // A single ZIP may contain worlds other than the active prospect.
                foreach (var item in InventoryReader.ForZip(zip.Path))
                {
                    if (Matches(item, query, filter))
                    {
                        Remember(seen, item, zip.Time, zip.Name, zip.Path);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not read inventory from {zip.Name}: {ex.Message}");
            }
        }

        if (query.IncludeHistory)
        {
            progress?.Report("Checking three-year item history...");
            var history = new ItemHistoryQuery(ItemHistory.MinAt, DateTime.Now, null, null, query.Categories, null);
            ItemHistory.Visit(history, change =>
            {
                // A loss is logged against the *next* ZIP, which no longer has the item.
                var before = change.Action == "lost";
                var at = before ? change.From : change.At;
                if (at is null || at < history.From)
                {
                    return;
                }

                var item = new InventoryItem(change.Name, before ? change.Before : change.After,
                    before ? change.FromPlace : change.ToPlace, change.Kind, change.Prospect);
                if (Matches(item, query, filter))
                {
                    Remember(seen, item, at.Value, before ? "" : change.Zip, "");
                }
            });
        }

        return seen;
    }

    private static IEnumerable<(string Source, int Count)> MissingQuantities(
        Sighting snapshot, IEnumerable<InventoryItem> owned)
    {
        // Count across the whole prospect before filtering locations. Moving an
        // item from a player to a chest must not make it recoverable a second time.
        var remaining = snapshot.Locations.Values.Sum() - owned.Sum(item => item.Count);
        foreach (var (source, count) in snapshot.Locations)
        {
            if (remaining <= 0)
            {
                yield break;
            }

            var have = owned.Where(item => item.Source.Equals(source, StringComparison.OrdinalIgnoreCase))
                .Sum(item => item.Count);
            var missing = Math.Min(remaining, count - have);
            if (missing > 0)
            {
                remaining -= missing;
                yield return (source, missing);
            }
        }
    }

    public static string PlaceOf(string source)
    {
        const string pouch = "Pouch · ";
        var host = source.StartsWith(pouch, StringComparison.OrdinalIgnoreCase) ? source[pouch.Length..] : source;
        return ItemHistory.PlaceGroup(host);
    }

    private sealed record Sighting(DateTime At, string Zip, string Path, string Category)
    {
        public Dictionary<string, int> Locations { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static void Remember(Dictionary<string, Dictionary<string, Sighting>> seen,
        InventoryItem item, DateTime at, string zip, string path)
    {
        if (!seen.TryGetValue(item.Prospect, out var world))
        {
            seen[item.Prospect] = world = new(StringComparer.OrdinalIgnoreCase);
        }

        if (!world.TryGetValue(item.Name, out var snapshot) || at > snapshot.At)
        {
            world[item.Name] = snapshot = new Sighting(at, zip, path, ItemCategory.Of(item.Name, item.Kind));
        }

        // Never count both a ZIP and a history event for the same snapshot.
        if (snapshot.At == at && snapshot.Path == path)
        {
            snapshot.Locations[item.Source] = item.Count;
        }
    }

    private static bool PlaceWanted(string place, LossQuery query) => place switch
    {
        "Player" => query.Player,
        "Mount" => query.Mount,
        "Base" => query.Base,
        _ => false
    };

    private static bool Matches(InventoryItem item, LossQuery query, string filter) =>
        item.Count > 0 && !string.IsNullOrWhiteSpace(item.Prospect) &&
        PlaceOf(item.Source) is "Player" or "Mount" or "Base" &&
        (filter.Length == 0 || item.Name.Replace('_', ' ').Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            DisplayName(item.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
        query.Categories.Contains(ItemCategory.Of(item.Name, item.Kind));

    internal static Dictionary<string, string> LiveProspects(string? watch)
    {
        if (string.IsNullOrWhiteSpace(watch) || !Directory.Exists(watch))
        {
            return [];
        }

        return Directory.EnumerateFiles(watch, "*.json", SearchOption.AllDirectories)
            .Where(path =>
                string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "Prospects", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(BackupService.RestoreSafetyFolderName, StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(".backup", StringComparison.OrdinalIgnoreCase))
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(File.GetLastWriteTimeUtc).First(),
                StringComparer.OrdinalIgnoreCase);
    }
}
