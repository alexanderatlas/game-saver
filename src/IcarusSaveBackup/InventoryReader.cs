using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IcarusSaveBackup;

public sealed record InventoryItem(string Name, int Count, string Source, string Kind = "", string Prospect = "")
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal BaseSite? Site { get; init; }
}

public static partial class InventoryReader
{
    private const int SidecarVersion = 12;
    private static readonly byte[] ItemStaticNeedle = "ItemStaticData\0"u8.ToArray();
    private static readonly byte[] InventoryIndexNeedle = "InventoryIndex\0"u8.ToArray();
    private static readonly byte[] InventoryInfoNeedle = "InventoryInfo\0"u8.ToArray();
    private static readonly byte[] ActorClassNeedle = "ActorClassName\0"u8.ToArray();
    private static readonly byte[] TranslationNeedle = "Translation\0"u8.ToArray();
    private static readonly byte[] StatIndexNeedle = "\u0006\0\0\0Index\0"u8.ToArray();
    private static readonly byte[] ValueNeedle = "Value\0"u8.ToArray();
    private static readonly Dictionary<string, string> BiomeTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CF"] = "Forest",
        ["AC"] = "Arctic",
        ["AR"] = "Arctic",
        ["DC"] = "Desert",
        ["DS"] = "Desert",
        ["SW"] = "Swamp",
        ["GL"] = "Grasslands",
        ["TU"] = "Tundra",
        ["IC"] = "Arctic",
        ["RV"] = "Riverlands",
        ["RI"] = "Riverlands",
        ["CN"] = "Canyon",
        ["CA"] = "Canyon",
        ["VO"] = "Volcanic",
        ["VL"] = "Volcanic",
        ["LC"] = "Volcanic",
        ["LA"] = "Lava",
        ["AS"] = "Ashlands"
    };
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "None", ""
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string SidecarPath(string zipPath) => zipPath + ".items.json";

    private static string? InventoryStamp(string zipPath)
    {
        if (!SqliteIndex.Enabled)
        {
            return null;
        }

        var stamp = SqliteIndex.Stamp(zipPath);
        return stamp.Length == 0 ? null : stamp;
    }

    // Resume interrupted imports without rereading inventories already in SQLite.
    internal static void ImportInventories(string folder)
    {
        if (!SqliteIndex.Enabled || !Directory.Exists(folder)) return;
        var imported = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "IcarusSave_*.zip"))
        {
            if (!SqliteIndex.Enabled) return;
            try
            {
                if (InventoryStamp(path) is not { } stamp || SqliteIndex.HasInventory(path, stamp)) continue;
                ForZip(path);
                if (SqliteIndex.HasInventory(path, stamp)) imported++;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not import inventory for {Path.GetFileName(path)}: {ex.Message}");
            }
        }
        AppLog.Info($"SQLite inventory import complete: {imported} added.");
    }

    public static string? PeekProspect(string zipPath)
    {
        try
        {
            if (InventoryStamp(zipPath) is { } stamp && SqliteIndex.Prospect(zipPath, stamp) is { } cached)
            {
                return cached;
            }

            var sidecar = SidecarPath(zipPath);
            if (!File.Exists(sidecar))
            {
                return ParentProspect(zipPath);
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(sidecar));
            if (!doc.RootElement.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return ParentProspect(zipPath);
            }

            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("prospect", out var prospect) &&
                    prospect.ValueKind == JsonValueKind.String)
                {
                    var name = prospect.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
        }
        catch
        {
            // Sidecar peek is best-effort.
        }

        return ParentProspect(zipPath);
    }

    private static string? ParentProspect(string zipPath)
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(zipPath));
        return string.IsNullOrWhiteSpace(folder) ? null : folder.Replace('_', ' ');
    }

    internal static bool ContainsItem(string zipPath, string item)
    {
        if (item.All(char.IsAscii) && InventoryStamp(zipPath) is { } stamp &&
            SqliteIndex.ContainsItem(zipPath, stamp, SidecarVersion, item) is bool found)
            return found;

        return ForZip(zipPath).Any(stack => stack.Name.Contains(item, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<InventoryItem> ForZip(string zipPath, bool includeSites = false)
    {
        if (!TryLoad(zipPath, includeSites, out var items))
        {
            if (!TryReadZip(zipPath, out items)) return [];
            ItemKinds.Flush();
            TrySave(zipPath, items);
        }

        return includeSites ? items : WithoutSites(items);
    }

    // History and recovery use the original stack identity. Splitting a row for display
    // must not create a move, overwrite a quantity or make an item recoverable twice.
    private static IReadOnlyList<InventoryItem> WithoutSites(IReadOnlyList<InventoryItem> items) =>
        !items.Any(item => item.Site != null) ? items : items
            .GroupBy(item => new StackKey(item.Name, item.Source, item.Kind, item.Prospect))
            .Select(group => group.First() with { Site = null, Count = group.Sum(item => item.Count) })
            .ToList();

    public static bool Capture(string zipPath) => Capture(zipPath, null);

    internal static bool Capture(string zipPath, Dictionary<string, WorldCounts>? counts)
    {
        try
        {
            if (!TryReadZip(zipPath, out var items, counts)) return false;
            ItemKinds.Flush();
            var saved = TrySave(zipPath, items);
            ItemHistory.Append(zipPath, WithoutSites(items), File.GetLastWriteTime(zipPath));
            return saved;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not store inventory for {Path.GetFileName(zipPath)}: {ex.Message}");
            return false;
        }
    }

    public static void MoveSidecar(string oldZipPath, string newZipPath)
    {
        SqliteIndex.MoveInventory(oldZipPath, newZipPath);
        var from = SidecarPath(oldZipPath);
        var to = SidecarPath(newZipPath);
        try
        {
            if (File.Exists(from))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (File.Exists(to))
                {
                    File.Delete(to);
                }

                File.Move(from, to);
                return;
            }

            if (!SqliteIndex.Enabled && File.Exists(newZipPath) && !File.Exists(to))
            {
                ForZip(newZipPath);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not move inventory sidecar for {Path.GetFileName(newZipPath)}: {ex.Message}");
        }
    }

    public static void DeleteSidecar(string zipPath)
    {
        SqliteIndex.ForgetInventory(zipPath);
        try
        {
            var path = SidecarPath(zipPath);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not delete inventory sidecar for {Path.GetFileName(zipPath)}: {ex.Message}");
        }
    }

    public static IReadOnlyList<InventoryItem> FromZip(string zipPath) =>
        TryReadZip(zipPath, out var items) ? items : [];

    internal static bool TryReadZip(string zipPath, out IReadOnlyList<InventoryItem> items,
        Dictionary<string, WorldCounts>? counts = null)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            items = Read(zip, counts);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read inventory from {Path.GetFileName(zipPath)}: {ex.Message}");
            items = [];
            return false;
        }
    }

    // Null means we cannot establish ownership. An empty, readable world is different.
    public static IReadOnlyList<InventoryItem>? FromProspectFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var bags = new Dictionary<StackKey, int>(64);
            var prospect = Path.GetFileNameWithoutExtension(path);
            var raw = UeSaveBlob.ReadBlob(UeSaveBlob.LoadJson(path));
            if (!AddWorldItems(bags, raw, prospect, includeSites: false))
            {
                return null;
            }
            ItemKinds.Flush();
            return bags
                .Select(pair => new InventoryItem(
                    pair.Key.Name,
                    pair.Value,
                    pair.Key.Source,
                    pair.Key.Kind,
                    pair.Key.Prospect))
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read live inventory from {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static bool TryLoad(string zipPath, bool includeSites, out IReadOnlyList<InventoryItem> items)
    {
        var sidecar = SidecarPath(zipPath);
        items = [];
        try
        {
            var stamp = InventoryStamp(zipPath);
            var compatibleVersion = includeSites ? SidecarVersion : 11;
            var stacks = stamp == null ? null : SqliteIndex.Inventory(zipPath, stamp, SidecarVersion, compatibleVersion);
            if (stacks == null)
            {
                if (!File.Exists(sidecar) ||
                    (stamp != null && File.GetLastWriteTimeUtc(sidecar) < File.GetLastWriteTimeUtc(zipPath)))
                {
                    return false;
                }
                var file = JsonSerializer.Deserialize<InventoryFile>(File.ReadAllText(sidecar), JsonOptions);
                if (file?.Items == null || (file.Version != SidecarVersion && file.Version != compatibleVersion))
                {
                    return false;
                }

                stacks = file.Items;
                if (stamp != null && stamp == InventoryStamp(zipPath))
                {
                    SqliteIndex.StoreInventory(zipPath, stamp, file.Version, stacks);
                }
            }

            items = stacks.Select(item => item with { Kind = ItemKinds.Resolve(item.Name, item.Kind) }).ToList();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read {Path.GetFileName(sidecar)}: {ex.Message}");
        }

        return false;
    }

    private static bool TrySave(string zipPath, IReadOnlyList<InventoryItem> items)
    {
        try
        {
            if (SqliteIndex.Enabled)
            {
                // A failed database write is recoverable from the ZIP itself.
                return InventoryStamp(zipPath) is { } stamp &&
                       SqliteIndex.StoreInventory(zipPath, stamp, SidecarVersion, items);
            }
            var sidecar = SidecarPath(zipPath);
            var file = new InventoryFile
            {
                Version = SidecarVersion,
                Zip = Path.GetFileName(zipPath),
                CapturedUtc = DateTime.UtcNow,
                Items = items.ToList()
            };
            File.WriteAllText(sidecar, JsonSerializer.Serialize(file, JsonOptions));
            AppLog.Info($"Stored {items.Count} inventory stack(s) for {Path.GetFileName(zipPath)}.");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not write inventory sidecar for {Path.GetFileName(zipPath)}: {ex.Message}");
            return false;
        }
    }

    private sealed class InventoryFile
    {
        public int Version { get; set; }
        public string Zip { get; set; } = "";
        public DateTime CapturedUtc { get; set; }
        public List<InventoryItem> Items { get; set; } = [];
    }

    private static IReadOnlyList<InventoryItem> Read(ZipArchive zip, Dictionary<string, WorldCounts>? counts)
    {
        var bags = new Dictionary<StackKey, int>(64);

        foreach (var json in SaveStats.ReadNamedJson(zip, "MetaInventory.json"))
        {
            AddJsonItems(bags, json, "Workshop", "Items", "");
        }

        var loadoutIndex = 0;
        foreach (var json in SaveStats.ReadNamedJson(zip, "Loadouts.json"))
        {
            using var doc = SaveStats.TryParse(json);
            if (doc is null ||
                !doc.RootElement.TryGetProperty("Loadouts", out var list) ||
                list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var loadout in list.EnumerateArray())
            {
                loadoutIndex++;
                var source = $"Loadout {loadoutIndex}";
                if (loadout.TryGetProperty("EnviroSuit", out var suit))
                {
                    AddJsonItem(bags, suit, source, "");
                }

                if (loadout.TryGetProperty("MetaItems", out var items) &&
                    items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        AddJsonItem(bags, item, source, "");
                    }
                }
            }
        }

        foreach (var entry in ProspectEntries(zip))
        {
            var prospect = Path.GetFileNameWithoutExtension(entry.Name);
            WorldCounts? world = null;
            if (counts != null)
            {
                world = new WorldCounts(prospect);
                counts[entry.FullName.Replace('\\', '/')] = world;
            }
            foreach (var raw in ReadProspectBlob(entry))
            {
                AddWorldItems(bags, raw, prospect, counts: world);
            }
        }

        return bags
            .Select(pair => new InventoryItem(
                pair.Key.Name,
                pair.Value,
                pair.Key.Source,
                pair.Key.Kind,
                pair.Key.Prospect) { Site = pair.Key.Site })
            .OrderBy(item => item.Prospect, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Source, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void AddJsonItems(
        Dictionary<StackKey, int> bags,
        string json,
        string source,
        string arrayName,
        string prospect)
    {
        using var doc = SaveStats.TryParse(json);
        if (doc is null ||
            !doc.RootElement.TryGetProperty(arrayName, out var items) ||
            items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in items.EnumerateArray())
        {
            AddJsonItem(bags, item, source, prospect);
        }
    }

    private static void AddJsonItem(
        Dictionary<StackKey, int> bags,
        JsonElement item,
        string source,
        string prospect)
    {
        if (!item.TryGetProperty("ItemStaticData", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var name = SaveStats.GetString(data, "RowName");
        if (SkipNames.Contains(name))
        {
            return;
        }

        var count = 1;
        if (item.TryGetProperty("ItemDynamicData", out var dyn) &&
            dyn.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in dyn.EnumerateArray())
            {
                if (SaveStats.GetString(row, "PropertyType") != "ItemableStack")
                {
                    continue;
                }

                if (row.TryGetProperty("Value", out var value) && value.TryGetInt32(out var stack) && stack > 0)
                {
                    count = stack;
                }

                break;
            }
        }

        Add(bags, name, source, count, prospect);
    }

    internal static IEnumerable<ZipArchiveEntry> ProspectEntries(ZipArchive zip) =>
        zip.Entries.Where(entry =>
            entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            (entry.FullName.Contains("Prospects/", StringComparison.OrdinalIgnoreCase) ||
             entry.FullName.Contains(@"Prospects\", StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<byte[]> ReadProspectBlob(ZipArchiveEntry entry)
    {
        foreach (var json in SaveStats.ReadEntryJson(entry))
        {
            using var doc = SaveStats.TryParse(json);
            if (doc is null ||
                !doc.RootElement.TryGetProperty("ProspectBlob", out var blob) ||
                blob.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var text = SaveStats.GetString(blob, "BinaryBlob");
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            byte[] compressed;
            try
            {
                compressed = Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                continue;
            }

            var unzipped = InflateZlib(compressed);
            if (unzipped.Length > 0)
            {
                yield return unzipped;
            }
        }
    }

    private static byte[] InflateZlib(byte[] compressed)
    {
        if (compressed.Length < 3 || compressed[0] != 0x78)
        {
            return [];
        }

        try
        {
            using var input = new MemoryStream(compressed, 2, compressed.Length - 2, writable: false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            return output.ToArray();
        }
        catch
        {
            return [];
        }
    }

    private readonly record struct StackKey(string Name, string Source, string Kind, string Prospect, BaseSite? Site = null);

    private readonly record struct WorldItem(string Name, int Count, int? Link);

    private static TacticalMapData.PlayerModel CharacterModel(List<WorldItem> items)
    {
        // Only trust the character's head skin, not clothing or other carried gear.
        var male = items.Any(i => i.Name.StartsWith("Skin_Head_Male_", StringComparison.OrdinalIgnoreCase));
        var female = items.Any(i => i.Name.StartsWith("Skin_Head_Female_", StringComparison.OrdinalIgnoreCase));
        if (male == female) return TacticalMapData.PlayerModel.Unknown;
        return female ? TacticalMapData.PlayerModel.Female : TacticalMapData.PlayerModel.Male;
    }

    private readonly record struct ActorSpan(string Class, int Start, int End);

    private readonly record struct ContainerBag(int Index, string Info, List<WorldItem> Items);

    internal static void PopulateMap(TacticalMapData map, byte[] raw)
    {
        var bags = new Dictionary<StackKey, int>();
        if (!AddWorldItems(bags, raw, map.Prospect, map))
        {
            throw new InvalidDataException("No readable actors in this prospect.");
        }

        foreach (var (key, count) in bags)
        {
            map.AddItem(new InventoryItem(key.Name, count, key.Source, key.Kind, key.Prospect) { Site = key.Site });
        }
    }

    private static bool AddWorldItems(Dictionary<StackKey, int> bags, byte[] raw, string prospect,
        TacticalMapData? map = null, bool includeSites = true, WorldCounts? counts = null)
    {
        var actors = FindActors(raw);
        var sites = includeSites ? new SiteIndex(raw, actors, map) : null;
        var containers = new Dictionary<int, ContainerBag>();
        foreach (var actor in actors)
        {
            if (!string.Equals(actor.Class, "InventoryContainerManager", StringComparison.Ordinal))
            {
                continue;
            }

            containers = ReadManagerContainers(raw, actor.Start, actor.End);
        }

        var used = new HashSet<int>();
        var pouchQueues = PouchQueues(containers);

        foreach (var actor in actors)
        {
            if (string.Equals(actor.Class, "InventoryContainerManager", StringComparison.Ordinal))
            {
                continue;
            }

            var position = GridPosition(ReadTranslation(raw, actor.Start, actor.End));
            var grid = position is { } point ? TacticalMapData.Square(point) : "";
            var place = PlaceFor(actor.Class, grid);
            var items = ReadItems(raw, actor.Start, actor.End);
            if (map is not null && position is { } at)
            {
                const string cavePrefix = "BP_CaveEntrance_";
                if (actor.Class.StartsWith(cavePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var code = actor.Class[cavePrefix.Length..].Split('_', 2)[0];
                    map.Caves.Add(new(at, BiomeTokens.GetValueOrDefault(code)));
                }
                else if (place == "Player")
                {
                    map.AddMarker(at, place, CharacterModel(items));
                }
                else if (place.StartsWith("Mount · ", StringComparison.Ordinal))
                {
                    map.AddMarker(at, place);
                }
                else if (actor.Class == "BP_DropShip_C")
                {
                    map.AddMarker(at, "Dropship");
                }
            }
            // Empty storage, beds and benches still mark a base when their foundation is known.
            if (items.Count == 0)
            {
                if (map != null && position.HasValue && sites != null &&
                    (actor.Class.StartsWith("BP_Bed_", StringComparison.Ordinal) ||
                     actor.Class.Contains("Cupboard", StringComparison.Ordinal) ||
                     actor.Class.Contains("CraftingBench", StringComparison.Ordinal) ||
                     actor.Class.Contains("_Crate_", StringComparison.Ordinal)))
                {
                    sites.Classify(raw, actor, position, hasItems: false);
                }
                continue;
            }
            var equipmentPosition = map != null && actor.Class != "BP_DropShip_C" ? position : null;
            var site = place.StartsWith("Base · ", StringComparison.Ordinal)
                ? sites?.Classify(raw, actor, equipmentPosition, hasItems: true)
                : null;
            foreach (var item in items)
            {
                Add(bags, item.Name, place, item.Count, prospect, site);
                AttachInner(bags, item, place, containers, used, pouchQueues, prospect, site);
            }
        }

        if (map != null) sites?.AddHouses(map);
        foreach (var queue in pouchQueues.Values)
        {
            while (queue.Count > 0)
            {
                var bag = queue.Dequeue();
                if (!used.Add(bag.Index))
                {
                    continue;
                }

                foreach (var content in bag.Items)
                {
                    Add(bags, content.Name, "Pouch · Player", content.Count, prospect);
                }
            }
        }

        if (actors.Count > 0 && counts != null && prospect.Equals(counts.Prospect, StringComparison.OrdinalIgnoreCase))
        {
            counts.Pieces = sites?.PlayerPieceCount;
            counts.Mounts = actors.Where(a => a.Class.Contains("BP_Mount_", StringComparison.Ordinal))
                .GroupBy(a => MountName(a.Class)).ToDictionary(g => g.Key, g => g.Count());
            counts.Items = bags.Where(pair => pair.Key.Prospect.Equals(prospect, StringComparison.OrdinalIgnoreCase))
                .Sum(pair => (long)pair.Value);
        }
        return actors.Count > 0;
    }

    private static Dictionary<string, Queue<ContainerBag>> PouchQueues(Dictionary<int, ContainerBag> containers)
    {
        var queues = new Dictionary<string, Queue<ContainerBag>>(StringComparer.OrdinalIgnoreCase);
        foreach (var bag in containers.Values.Where(item => IsPouch(item.Info)).OrderBy(item => item.Index))
        {
            var key = PouchFamily(bag.Info);
            if (!queues.TryGetValue(key, out var queue))
            {
                queue = new Queue<ContainerBag>();
                queues[key] = queue;
            }

            queue.Enqueue(bag);
        }

        return queues;
    }

    private static void AttachInner(
        Dictionary<StackKey, int> bags,
        WorldItem item,
        string place,
        Dictionary<int, ContainerBag> containers,
        HashSet<int> used,
        Dictionary<string, Queue<ContainerBag>> pouchQueues,
        string prospect,
        BaseSite? site)
    {
        ContainerBag? bag = null;
        if (item.Link is int link &&
            used.Add(link) &&
            containers.TryGetValue(link, out var linked))
        {
            bag = linked;
        }
        else if (IsPouch(item.Name))
        {
            bag = TakePouch(pouchQueues, used, item.Name);
        }

        if (bag is null)
        {
            return;
        }

        var inner = InnerPlace(place, item.Name, bag.Value.Info);
        foreach (var content in bag.Value.Items)
        {
            Add(bags, content.Name, inner, content.Count, prospect, site);
        }
    }

    private static ContainerBag? TakePouch(
        Dictionary<string, Queue<ContainerBag>> pouchQueues,
        HashSet<int> used,
        string itemName)
    {
        if (pouchQueues.TryGetValue(PouchFamily(itemName), out var preferred))
        {
            var match = DequeueUnused(preferred, used);
            if (match is not null)
            {
                return match;
            }
        }

        foreach (var queue in pouchQueues.Values)
        {
            var match = DequeueUnused(queue, used);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static ContainerBag? DequeueUnused(Queue<ContainerBag> queue, HashSet<int> used)
    {
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            if (used.Add(next.Index))
            {
                return next;
            }
        }

        return null;
    }

    private static List<ActorSpan> FindActors(byte[] raw)
    {
        var marks = new List<(int At, string Class)>();
        var offset = 0;
        while (offset < raw.Length)
        {
            var found = IndexOf(raw, ActorClassNeedle, offset, raw.Length);
            if (found < 0)
            {
                break;
            }

            var p = found + ActorClassNeedle.Length;
            if (TryReadLenString(raw, ref p, out var type) &&
                type == "NameProperty" &&
                p + 9 <= raw.Length)
            {
                p += 9;
                if (TryReadLenString(raw, ref p, out var className) &&
                    !string.IsNullOrWhiteSpace(className))
                {
                    marks.Add((found, className));
                }
            }

            offset = found + ActorClassNeedle.Length;
        }

        var actors = new List<ActorSpan>(marks.Count);
        for (var i = 0; i < marks.Count; i++)
        {
            var start = i == 0 ? 0 : marks[i - 1].At;
            actors.Add(new ActorSpan(marks[i].Class, start, marks[i].At));
        }

        return actors;
    }

    private static Dictionary<int, ContainerBag> ReadManagerContainers(byte[] raw, int start, int end)
    {
        var indexes = new List<(int At, int Index, string Info)>();
        var offset = start;
        while (offset < end)
        {
            var found = IndexOf(raw, InventoryIndexNeedle, offset, end);
            if (found < 0)
            {
                break;
            }

            var p = found + InventoryIndexNeedle.Length;
            if (TryReadLenString(raw, ref p, out var type) &&
                type == "IntProperty" &&
                TryReadIntValue(raw, ref p, out var index) &&
                index >= 0)
            {
                indexes.Add((found, index, ReadInventoryInfo(raw, p, end)));
            }

            offset = found + InventoryIndexNeedle.Length;
        }

        var containers = new Dictionary<int, ContainerBag>();
        for (var i = 0; i < indexes.Count; i++)
        {
            if (containers.ContainsKey(indexes[i].Index))
            {
                continue;
            }

            var to = i + 1 < indexes.Count ? indexes[i + 1].At : end;
            containers[indexes[i].Index] = new ContainerBag(
                indexes[i].Index,
                indexes[i].Info,
                ReadItems(raw, indexes[i].At, to));
        }

        return containers;
    }

    private static string ReadInventoryInfo(byte[] raw, int start, int end)
    {
        var found = IndexOf(raw, InventoryInfoNeedle, start, Math.Min(end, start + 160));
        if (found < 0)
        {
            return "";
        }

        var p = found + InventoryInfoNeedle.Length;
        if (!TryReadLenString(raw, ref p, out var type) || type != "NameProperty" || p + 9 > raw.Length)
        {
            return "";
        }

        p += 9;
        return TryReadLenString(raw, ref p, out var info) ? info : "";
    }

    private static List<WorldItem> ReadItems(byte[] raw, int start, int end)
    {
        var items = new List<WorldItem>();
        var offset = start;
        while (offset < end)
        {
            var found = IndexOf(raw, ItemStaticNeedle, offset, end);
            if (found < 0)
            {
                break;
            }

            if (TryReadItem(raw, found, end, out var item))
            {
                items.Add(item);
            }

            offset = found + ItemStaticNeedle.Length;
        }

        return items;
    }

    private static bool TryReadItem(byte[] raw, int at, int limit, out WorldItem item)
    {
        item = default;
        var p = at + ItemStaticNeedle.Length;
        if (!TryReadLenString(raw, ref p, out var type) || type != "NameProperty" || p + 9 > raw.Length)
        {
            return false;
        }

        p += 9;
        if (!TryReadLenString(raw, ref p, out var name) || SkipNames.Contains(name))
        {
            return false;
        }

        var statsEnd = IndexOf(raw, "AdditionalStats\0"u8.ToArray(), p, Math.Min(limit, p + 900));
        if (statsEnd < 0)
        {
            statsEnd = Math.Min(limit, p + 900);
        }

        var count = 1;
        int? link = null;
        var cursor = p;
        while (cursor < statsEnd)
        {
            var statAt = IndexOf(raw, StatIndexNeedle, cursor, statsEnd);
            if (statAt < 0)
            {
                break;
            }

            var q = statAt + StatIndexNeedle.Length;
            if (!TryReadLenString(raw, ref q, out type) || type != "IntProperty" || !TryReadIntValue(raw, ref q, out var stat))
            {
                cursor = statAt + 1;
                continue;
            }

            var valueAt = IndexOf(raw, ValueNeedle, q, Math.Min(statsEnd, q + 48));
            if (valueAt < 0)
            {
                break;
            }

            var v = valueAt + ValueNeedle.Length;
            if (!TryReadLenString(raw, ref v, out type) || !TryReadIntValue(raw, ref v, out var value))
            {
                cursor = valueAt + ValueNeedle.Length;
                continue;
            }

            if (stat == 7 && value > 0)
            {
                count = value;
            }
            else if (stat == 13 && value > 0)
            {
                link = value;
            }

            cursor = v;
        }

        item = new WorldItem(name, count, link);
        return true;
    }

    private static bool TryReadIntValue(byte[] raw, ref int p, out int value)
    {
        value = 0;
        if (p + 13 > raw.Length)
        {
            return false;
        }

        var size = BitConverter.ToInt32(raw, p);
        var flag = raw[p + 8];
        p += 9;
        if (flag != 0)
        {
            p += 16;
        }

        if (size != 4 || p + 4 > raw.Length)
        {
            return false;
        }

        value = BitConverter.ToInt32(raw, p);
        p += 4;
        return true;
    }

    private static string PlaceFor(string className, string grid)
    {
        if (className.Contains("PlayerCharacter", StringComparison.Ordinal))
        {
            return "Player";
        }

        if (className.Contains("BP_Mount_", StringComparison.Ordinal))
        {
            return "Mount · " + MountName(className);
        }

        var container = FriendlyClass(className);
        return string.IsNullOrEmpty(grid)
            ? "Base · " + container
            : $"Base · {grid} · {container}";
    }

    private static string InnerPlace(string host, string itemName, string info)
    {
        if (!IsPouch(itemName) && !IsPouch(info))
        {
            return host;
        }

        if (host.Equals("Player", StringComparison.OrdinalIgnoreCase))
        {
            return "Pouch · Player";
        }

        var parts = host.Split(" · ", 3, StringSplitOptions.None);
        if (parts[0].Equals("Mount", StringComparison.OrdinalIgnoreCase))
        {
            return parts.Length > 1 ? $"Pouch · Mount · {parts[1]}" : "Pouch · Mount";
        }

        if (parts[0].Equals("Base", StringComparison.OrdinalIgnoreCase) &&
            parts.Length > 1 &&
            (IsMapSquare(parts[1]) || BiomeTokens.ContainsValue(parts[1])))
        {
            return $"Pouch · Base · {parts[1]}";
        }

        return "Pouch · Base";
    }

    private static string MountName(string className)
    {
        var name = FriendlyClass(className);
        if (name.StartsWith("Mount ", StringComparison.OrdinalIgnoreCase))
        {
            name = name["Mount ".Length..].Trim();
        }

        return string.IsNullOrEmpty(name) ? "Mount" : name;
    }

    internal static bool IsMapSquare(string value)
    {
        if (value.Length is < 2 or > 3)
        {
            return false;
        }

        var col = char.ToUpperInvariant(value[0]);
        if (col is < 'A' or > 'P')
        {
            return false;
        }

        return int.TryParse(value.AsSpan(1), out var row) && row is >= 1 and <= 16;
    }

    internal const float MetersPerSquare = 504f;

    private static PointF? GridPosition((float X, float Y)? at)
    {
        if (at is null)
        {
            return null;
        }

        const float halfMapM = 4032f;
        var x = (at.Value.X / 100f + halfMapM) / MetersPerSquare;
        var y = (at.Value.Y / 100f + halfMapM) / MetersPerSquare;
        return x is >= 0 and < 16 && y is >= 0 and < 16 ? new PointF(x, y) : null;
    }

    private static (float X, float Y)? ReadTranslation(byte[] raw, int start, int end)
    {
        var last = -1;
        var offset = start;
        while (offset < end)
        {
            var found = IndexOf(raw, TranslationNeedle, offset, end);
            if (found < 0)
            {
                break;
            }

            last = found;
            offset = found + TranslationNeedle.Length;
        }

        if (last < 0)
        {
            return null;
        }

        var p = last + TranslationNeedle.Length;
        if (!TryReadLenString(raw, ref p, out var type) ||
            type != "StructProperty" ||
            p + 8 > raw.Length)
        {
            return null;
        }

        p += 8;
        if (!TryReadLenString(raw, ref p, out var structName) ||
            structName != "Vector" ||
            p + 29 > raw.Length)
        {
            return null;
        }

        p += 17;
        var x = BitConverter.ToSingle(raw, p);
        var y = BitConverter.ToSingle(raw, p + 4);
        if (float.IsNaN(x) || float.IsNaN(y) || Math.Abs(x) < 1 && Math.Abs(y) < 1)
        {
            return null;
        }

        return (x, y);
    }

    private static string PouchFamily(string name)
    {
        if (name.Contains("Seed_Pouch_T2", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Seed Pouch T2", StringComparison.OrdinalIgnoreCase))
        {
            return "Seed_Pouch_T2";
        }

        if (name.Contains("Seed_Pouch", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Seed Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return "Seed_Pouch";
        }

        return "Pouch_Generic";
    }

    private static bool IsPouch(string name) =>
        name.Contains("Pouch", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("SaddlePouch", StringComparison.OrdinalIgnoreCase);

    private static string FriendlyClass(string className)
    {
        var name = className;
        if (name.StartsWith("BP_", StringComparison.Ordinal))
        {
            name = name[3..];
        }

        if (name.EndsWith("_C", StringComparison.Ordinal))
        {
            name = name[..^2];
        }

        return name.Replace('_', ' ').Trim();
    }

    private static bool TryReadLenString(byte[] raw, ref int p, out string value)
    {
        value = "";
        if (p + 4 > raw.Length)
        {
            return false;
        }

        var length = BitConverter.ToInt32(raw, p);
        if (length <= 1 || length > 400)
        {
            return false;
        }

        if (p + 4 + length > raw.Length)
        {
            return false;
        }

        value = Encoding.ASCII.GetString(raw, p + 4, length - 1);
        p += 4 + length;
        return true;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start, int end)
    {
        var last = Math.Min(haystack.Length, end) - needle.Length;
        var first = needle[0];
        for (var i = start; i <= last; i++)
        {
            if (haystack[i] != first)
            {
                continue;
            }

            var matched = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return i;
            }
        }

        return -1;
    }

    private static void Add(
        Dictionary<StackKey, int> bags,
        string rowName,
        string source,
        int count,
        string prospect,
        BaseSite? site = null)
    {
        var key = new StackKey(Humanize(rowName), source, ItemKinds.Of(rowName), prospect, site);
        bags[key] = bags.TryGetValue(key, out var current) ? current + count : count;
    }

    private static string Humanize(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        return name.Replace('_', ' ').Trim();
    }
}
