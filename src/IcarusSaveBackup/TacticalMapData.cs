using System.IO.Compression;
using System.Text.Json.Nodes;

namespace IcarusSaveBackup;

// Neither path means a history record whose original snapshot is no longer retained.
internal sealed record MapSource(string Prospect, string? Archive = null, string? WatchFolder = null,
    DateTime? LiveTime = null);

internal sealed class TacticalMapData(string prospect)
{
    internal sealed record Cave(PointF Position, string? Biome);

    internal sealed class Sector
    {
        public List<string> Markers { get; } = [];
        public HashSet<BaseSite> Sites { get; } = [];
        public List<InventoryItem> Items { get; } = [];
    }

    public string Prospect { get; } = prospect;
    public string World { get; private set; } = "";
    public Dictionary<string, Sector> Sectors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Cave> Caves { get; } = [];
    public string? Player => Locate("Player");
    private readonly Dictionary<string, string?> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public static string Square(PointF point) => $"{(char)('A' + (int)point.X)}{(int)point.Y + 1}";

    public void AddSite(string square, BaseSite site) => SectorAt(square).Sites.Add(site);

    public void AddMarker(string square, string name)
    {
        SectorAt(square).Markers.Add(name);
        // Several players or mounts can share the same inventory label.
        if (!_hosts.TryAdd(name, square) && _hosts[name] != square)
        {
            _hosts[name] = null;
        }
    }

    private Sector SectorAt(string square)
    {
        if (!Sectors.TryGetValue(square, out var sector))
        {
            Sectors[square] = sector = new Sector();
        }
        return sector;
    }

    public string? Locate(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }
        const string pouch = "Pouch · ";
        var host = location.StartsWith(pouch, StringComparison.OrdinalIgnoreCase) ? location[pouch.Length..] : location;
        if (host.StartsWith("Base · ", StringComparison.OrdinalIgnoreCase))
        {
            var square = host.Split(" · ", 3)[1];
            return InventoryReader.IsMapSquare(square) ? square.ToUpperInvariant() : null;
        }
        return _hosts.GetValueOrDefault(host);
    }

    public void AddItem(InventoryItem item)
    {
        if (Locate(item.Source) is { } square)
        {
            var sector = SectorAt(square);
            sector.Items.Add(item);
            if (item.Site != null) sector.Sites.Add(item.Site);
        }
    }

    public static TacticalMapData Read(MapSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var map = new TacticalMapData(source.Prospect);
        JsonNode? root;
        if (source.WatchFolder is { } watch)
        {
            if (!LossFinder.LiveProspects(watch).TryGetValue(source.Prospect, out var path))
            {
                throw new InvalidDataException("Live prospect not found.");
            }
            var stamp = File.GetLastWriteTime(path);
            root = UeSaveBlob.LoadJson(path);
            if ((source.LiveTime is { } expected && stamp != expected) || File.GetLastWriteTime(path) != stamp)
            {
                throw new InvalidDataException("Live save changed. Search again.");
            }
        }
        else if (!string.IsNullOrEmpty(source.Archive))
        {
            using var zip = ZipFile.OpenRead(source.Archive);
            var matches = InventoryReader.ProspectEntries(zip).Where(e =>
                Path.GetFileNameWithoutExtension(e.Name).Equals(source.Prospect, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(Path.GetDirectoryName(e.FullName)), "Prospects", StringComparison.OrdinalIgnoreCase) &&
                !e.FullName.Contains(BackupService.RestoreSafetyFolderName, StringComparison.OrdinalIgnoreCase) &&
                !e.FullName.Contains(".backup", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidDataException(matches.Length == 0 ? "Prospect not in this backup." :
                    "Multiple profiles have this prospect name.");
            }
            using var stream = matches[0].Open();
            root = JsonNode.Parse(stream);
        }
        else
        {
            return map;
        }

        token.ThrowIfCancellationRequested();
        if (root is null)
        {
            throw new InvalidDataException("Empty prospect file.");
        }
        var key = root["ProspectInfo"]?["ProspectDTKey"]?.GetValue<string>() ?? "";
        map.World = ProspectInfo.HumanizeMap(key);
        InventoryReader.PopulateMap(map, UeSaveBlob.ReadBlob(root));
        return map;
    }
}
