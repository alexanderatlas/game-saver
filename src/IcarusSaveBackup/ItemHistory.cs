using System.Text.Json;
using System.Text.Json.Serialization;

namespace IcarusSaveBackup;

public sealed record ItemChange(
    DateTime At,
    DateTime? From,
    string Zip,
    string Prospect,
    string Name,
    string Kind,
    string Action,
    int Delta,
    int Before,
    int After,
    string FromPlace,
    string ToPlace);

public sealed record ItemHistoryQuery(
    DateTime From,
    DateTime To,
    string? Prospect,
    IReadOnlySet<string>? Places,
    IReadOnlySet<string>? Categories,
    string? Text);

public static class ItemHistory
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(365 * 3);

    private const int StateVersion = 1;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static HistoryState _state = new();
    private static bool _loaded;
    private static bool _backfilling;
    private static readonly List<string> Pending = [];
    private static List<ItemChange> _lastChanges = [];

    public static DateTime MinAt => DateTime.Now - MaxAge;

    internal static bool StartDatabase(string path, bool create)
    {
        lock (Gate)
        {
            if (!SqliteIndex.Start(path, create)) return false;
            // A backup may have completed in file mode while the prompt was open.
            _loaded = false;
            try
            {
                Ensure();
                return SqliteIndex.Enabled;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not load SQLite item history: {ex.Message}");
                SqliteIndex.UseFiles();
                return false;
            }
        }
    }

    public static void AppendFromZip(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            return;
        }

        IReadOnlyList<InventoryItem> items;
        try
        {
            items = InventoryReader.ForZip(zipPath);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read inventory for item history: {ex.Message}");
            return;
        }

        Append(zipPath, items, File.GetLastWriteTime(zipPath));
    }

    public static void Append(string zipPath, IReadOnlyList<InventoryItem> items, DateTime at)
    {
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            return;
        }

        lock (Gate)
        {
            Ensure();
            if (!_state.Backfilled)
            {
                RememberPending(zipPath);
                return;
            }

            AppendLocked(zipPath, items, at);
        }
    }

    public static IReadOnlyList<ItemChange> PlayerInventoryLosses()
    {
        lock (Gate)
        {
            return _lastChanges.Where(IsPlayerInventoryLoss).ToList();
        }
    }

    private static bool IsPlayerInventoryLoss(ItemChange row)
    {
        if (!string.Equals(row.Action, "lost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!row.FromPlace.Equals("Player", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsQuantityNoise(row.Kind))
        {
            return false;
        }

        var category = ItemCategory.Of(row.Name, row.Kind);
        return category is ItemCategory.Tool or ItemCategory.Weapon
            or ItemCategory.Alteration or ItemCategory.Attachment;
    }

    private static void AppendLocked(string zipPath, IReadOnlyList<InventoryItem> items, DateTime at,
        Dictionary<string, DateTime>? recordedThrough = null)
    {
        _lastChanges = [];
        if (items.Count == 0)
        {
            return;
        }

        var zip = Path.GetFileName(zipPath);
        var batches = new List<HistoryBatch>();
        foreach (var group in items.GroupBy(ProspectOf, StringComparer.OrdinalIgnoreCase))
        {
            var prospect = group.Key;
            var stacks = group
                .Select(item => new HistoryStack(
                    item.Name,
                    item.Count,
                    item.Source,
                    ItemKinds.Resolve(item.Name, item.Kind),
                    prospect))
                .ToList();

            _state.Last.TryGetValue(prospect, out var previous);
            if (previous is not null &&
                string.Equals(previous.Zip, zip, StringComparison.OrdinalIgnoreCase))
            {
                previous.At = at;
                previous.Stacks = stacks;
                continue;
            }

            if (previous is { Stacks.Count: > 0 } &&
                (recordedThrough == null || at > recordedThrough.GetValueOrDefault(prospect)))
            {
                var changes = Diff(previous.Stacks, stacks);
                if (changes.Count > 0)
                {
                    batches.Add(new HistoryBatch
                    {
                        At = at,
                        From = previous.At,
                        Zip = zip,
                        Prospect = prospect,
                        Changes = changes
                    });
                }
            }

            _state.Last[prospect] = new HistorySnapshot
            {
                Zip = zip,
                At = at,
                Stacks = stacks
            };
        }

        _lastChanges = ToChanges(batches).ToList();
        Persist(batches, _lastChanges);
    }

    private static IEnumerable<ItemChange> ToChanges(IEnumerable<HistoryBatch> batches)
    {
        foreach (var batch in batches)
        {
            foreach (var change in batch.Changes)
            {
                yield return new ItemChange(
                    batch.At,
                    batch.From,
                    batch.Zip,
                    batch.Prospect,
                    change.Name,
                    change.Kind,
                    change.Action,
                    change.Delta,
                    change.Before,
                    change.After,
                    change.From,
                    change.To);
            }
        }
    }

    public static void EnsureBackfill(string backupFolder, IProgress<string>? progress = null)
    {
        lock (Gate)
        {
            Ensure();
            if (_state.Backfilled)
            {
                return;
            }

            if (_backfilling)
            {
                Monitor.Wait(Gate, TimeSpan.FromMinutes(10));
                return;
            }

            _backfilling = true;
            _state.Last.Clear();
        }

        try
        {
            // A lost state file or interrupted backfill must not erase history from rotated ZIPs.
            var recordedThrough = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            void Remember(string prospect, DateTime at)
            {
                if (at > recordedThrough.GetValueOrDefault(prospect))
                {
                    recordedThrough[prospect] = at;
                }
            }

            if (SqliteIndex.Enabled)
            {
                if (!SqliteIndex.VisitHistory(DateTime.MinValue, DateTime.MaxValue, null, row => Remember(row.Prospect, row.At)))
                {
                    throw new IOException("Could not check existing SQLite history for backfill.");
                }
            }
            else
            {
                foreach (var batch in ReadBatches())
                {
                    Remember(batch.Prospect, batch.At);
                }
            }

            if (string.IsNullOrWhiteSpace(backupFolder) || !Directory.Exists(backupFolder))
            {
                FinishBackfill(progress, 0);
                return;
            }

            List<FileInfo> zips;
            try
            {
                zips = Directory.GetFiles(backupFolder, "IcarusSave_*.zip")
                    .Select(path => new FileInfo(path))
                    .OrderBy(info => info.LastWriteTimeUtc)
                    .ToList();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not list backups for item history: {ex.Message}");
                FinishBackfill(progress, 0);
                return;
            }

            for (var i = 0; i < zips.Count; i++)
            {
                var zip = zips[i];
                progress?.Report($"Building item history · {i + 1}/{zips.Count} · {zip.Name}");
                try
                {
                    var items = InventoryReader.ForZip(zip.FullName);
                    lock (Gate)
                    {
                        Ensure();
                        AppendLocked(zip.FullName, items, zip.LastWriteTime, recordedThrough);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Could not add {zip.Name} to item history: {ex.Message}");
                }
            }

            FinishBackfill(progress, zips.Count);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Item history backfill failed: {ex.Message}");
            lock (Gate)
            {
                _backfilling = false;
                Monitor.PulseAll(Gate);
            }
        }
    }

    private static void FinishBackfill(IProgress<string>? progress, int zipCount)
    {
        List<string> pending;
        lock (Gate)
        {
            _state.Backfilled = true;
            _backfilling = false;
            pending = Pending.ToList();
            Pending.Clear();
            Persist([], []);
            Monitor.PulseAll(Gate);
        }

        foreach (var path in pending)
        {
            try
            {
                AppendFromZip(path);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not add pending {Path.GetFileName(path)} to item history: {ex.Message}");
            }
        }

        progress?.Report($"Item history ready · {zipCount} backup(s).");
        AppLog.Info($"Item history backfill finished ({zipCount} zip(s)).");
    }

    private static void RememberPending(string zipPath)
    {
        if (!Pending.Exists(path => string.Equals(path, zipPath, StringComparison.OrdinalIgnoreCase)))
        {
            Pending.Add(zipPath);
        }
    }

    public static IReadOnlyList<ItemChange> Query(ItemHistoryQuery query)
    {
        var rows = new List<ItemChange>();
        Visit(query, rows.Add);
        return rows
            .OrderByDescending(row => row.At)
            .ThenBy(row => row.Prospect, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static IEnumerable<ItemChange> ReadAllChanges() => ToChanges(ReadBatches());

    private static IEnumerable<HistoryBatch> ReadBatches()
    {
        var path = AppPaths.ItemHistoryFile;
        if (!File.Exists(path))
        {
            yield break;
        }

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            HistoryBatch? batch;
            try
            {
                batch = JsonSerializer.Deserialize<HistoryBatch>(line, JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (batch?.Changes is { Count: > 0 })
            {
                yield return batch;
            }
        }
    }

    // The finder only needs the latest sightings, not a sorted copy of every change.
    internal static void Visit(ItemHistoryQuery query, Action<ItemChange> visit)
    {
        var min = MinAt;
        var from = query.From < min ? min : query.From;
        lock (Gate)
        {
            Ensure();
            void Accept(ItemChange row)
            {
                if (Matches(row, query))
                {
                    visit(row);
                }
            }

            if (SqliteIndex.Enabled)
            {
                if (!SqliteIndex.VisitHistory(from, query.To, query.Prospect, Accept))
                {
                    throw new IOException("Could not read SQLite item history. Check the backup log.");
                }
                return;
            }

            try
            {
                var batches = ReadBatches().Where(batch =>
                    batch.At >= from && batch.At <= query.To &&
                    (string.IsNullOrWhiteSpace(query.Prospect) ||
                     string.Equals(batch.Prospect, query.Prospect, StringComparison.OrdinalIgnoreCase)));
                foreach (var row in ToChanges(batches))
                {
                    Accept(row);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Could not read item history: {ex.Message}");
            }
        }
    }

    public static IReadOnlyList<string> Prospects()
    {
        lock (Gate)
        {
            Ensure();
            return _state.Last.Keys
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    private static bool Matches(ItemChange row, ItemHistoryQuery query)
    {
        if (query.Places is { Count: > 0 })
        {
            var from = PlaceGroup(row.FromPlace);
            var to = PlaceGroup(row.ToPlace);
            if (!query.Places.Contains(from) && !query.Places.Contains(to))
            {
                return false;
            }
        }

        if (query.Categories is { Count: > 0 })
        {
            var category = ItemCategory.Of(row.Name, row.Kind);
            if (!query.Categories.Contains(category))
            {
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(query.Text))
        {
            return true;
        }

        var tokens = query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (!row.Name.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.Kind.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.Action.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.FromPlace.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.ToPlace.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.Prospect.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !row.Zip.Contains(token, StringComparison.CurrentCultureIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static string PlaceGroup(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return "";
        }

        if (source.StartsWith("Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return "Pouch";
        }

        if (source.StartsWith("Player", StringComparison.OrdinalIgnoreCase))
        {
            return "Player";
        }

        if (source.StartsWith("Base", StringComparison.OrdinalIgnoreCase))
        {
            return "Base";
        }

        if (source.Equals("Workshop", StringComparison.OrdinalIgnoreCase))
        {
            return "Workshop";
        }

        if (source.StartsWith("Loadout", StringComparison.OrdinalIgnoreCase))
        {
            return "Loadout";
        }

        if (source.StartsWith("Mount", StringComparison.OrdinalIgnoreCase))
        {
            return "Mount";
        }

        return "Other";
    }

    private static List<ChangeLine> Diff(IReadOnlyList<HistoryStack> before, IReadOnlyList<HistoryStack> after)
    {
        var oldMap = Sum(before);
        var newMap = Sum(after);
        var keys = oldMap.Keys.Union(newMap.Keys).ToList();
        var lost = new List<(StackKey Key, int Count, string Kind, int Before, int After)>();
        var gained = new List<(StackKey Key, int Count, string Kind, int Before, int After)>();
        var counted = new List<ChangeLine>();

        foreach (var key in keys)
        {
            oldMap.TryGetValue(key, out var oldStack);
            newMap.TryGetValue(key, out var newStack);
            var oldCount = oldStack?.Count ?? 0;
            var newCount = newStack?.Count ?? 0;
            if (oldCount == newCount)
            {
                continue;
            }

            var kind = string.IsNullOrWhiteSpace(newStack?.Kind) ? oldStack?.Kind ?? "" : newStack.Kind;
            if (oldCount == 0)
            {
                gained.Add((key, newCount, kind, 0, newCount));
            }
            else if (newCount == 0)
            {
                lost.Add((key, oldCount, kind, oldCount, 0));
            }
            else if (!IsQuantityNoise(kind))
            {
                counted.Add(new ChangeLine
                {
                    Name = key.Name,
                    Kind = kind,
                    Action = "count",
                    Delta = newCount - oldCount,
                    Before = oldCount,
                    After = newCount,
                    From = key.Source,
                    To = key.Source
                });
            }
        }

        var changes = new List<ChangeLine>(counted);
        var gainedBy = gained
            .GroupBy(item => (item.Key.Name, item.Key.Prospect), NameProspectComparer.Instance)
            .ToDictionary(group => group.Key, group => group.ToList(), NameProspectComparer.Instance);

        foreach (var item in lost.OrderByDescending(entry => entry.Count))
        {
            var pairKey = (item.Key.Name, item.Key.Prospect);
            if (gainedBy.TryGetValue(pairKey, out var matches))
            {
                var matchIndex = matches.FindIndex(entry =>
                    !string.Equals(entry.Key.Source, item.Key.Source, StringComparison.OrdinalIgnoreCase));
                if (matchIndex >= 0)
                {
                    var match = matches[matchIndex];
                    var moved = Math.Min(item.Count, match.Count);
                    changes.Add(new ChangeLine
                    {
                        Name = item.Key.Name,
                        Kind = string.IsNullOrWhiteSpace(item.Kind) ? match.Kind : item.Kind,
                        Action = "moved",
                        Delta = moved,
                        Before = item.Before,
                        After = match.After,
                        From = item.Key.Source,
                        To = match.Key.Source
                    });

                    var lostLeft = item.Count - moved;
                    var gainedLeft = match.Count - moved;
                    matches.RemoveAt(matchIndex);
                    if (gainedLeft > 0)
                    {
                        matches.Add((match.Key, gainedLeft, match.Kind, 0, gainedLeft));
                    }

                    if (lostLeft > 0)
                    {
                        changes.Add(LostLine(item.Key, lostLeft, item.Kind, lostLeft));
                    }

                    continue;
                }
            }

            changes.Add(LostLine(item.Key, item.Count, item.Kind, item.Before));
        }

        foreach (var group in gainedBy.Values)
        {
            foreach (var item in group)
            {
                changes.Add(new ChangeLine
                {
                    Name = item.Key.Name,
                    Kind = item.Kind,
                    Action = "gained",
                    Delta = item.Count,
                    Before = 0,
                    After = item.After,
                    From = "",
                    To = item.Key.Source
                });
            }
        }

        return changes;
    }

    private static ChangeLine LostLine(StackKey key, int count, string kind, int before) => new()
    {
        Name = key.Name,
        Kind = kind,
        Action = "lost",
        Delta = -count,
        Before = before,
        After = 0,
        From = key.Source,
        To = ""
    };

    private static Dictionary<StackKey, HistoryStack> Sum(IEnumerable<HistoryStack> stacks)
    {
        var map = new Dictionary<StackKey, HistoryStack>();
        foreach (var stack in stacks)
        {
            var key = new StackKey(stack.Name, stack.Source, stack.Prospect);
            if (map.TryGetValue(key, out var current))
            {
                map[key] = current with { Count = current.Count + stack.Count };
            }
            else
            {
                map[key] = stack;
            }
        }

        return map;
    }

    private static bool IsQuantityNoise(string kind) =>
        kind is "Disposable";

    private static string ProspectOf(InventoryItem item) =>
        string.IsNullOrWhiteSpace(item.Prospect) ? "Account" : item.Prospect;

    private static void Persist(List<HistoryBatch> batches, IReadOnlyList<ItemChange> changes)
    {
        _state.Version = StateVersion;
        if (SqliteIndex.Enabled)
        {
            // Never advance the persisted diff baseline without committing its changes.
            if (SqliteIndex.SaveHistory(JsonSerializer.SerializeToUtf8Bytes(_state, JsonOptions), changes))
            {
                return;
            }
            SqliteIndex.UseFiles();
        }
        if (batches.Count > 0)
        {
            WriteBatches(batches);
        }
        if (!_backfilling)
        {
            SaveState();
        }
    }

    private static void WriteBatches(List<HistoryBatch> batches)
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        PruneIfNeeded();
        using var stream = new FileStream(
            AppPaths.ItemHistoryFile,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read);
        using var writer = new StreamWriter(stream);
        foreach (var batch in batches)
        {
            writer.WriteLine(JsonSerializer.Serialize(batch, JsonOptions));
        }
    }

    private static void PruneIfNeeded()
    {
        var path = AppPaths.ItemHistoryFile;
        if (!File.Exists(path))
        {
            return;
        }

        var cutoff = DateTime.UtcNow - MaxAge;
        if (_state.PrunedUtc is { } pruned && pruned > DateTime.UtcNow.AddDays(-1))
        {
            return;
        }

        try
        {
            var kept = new List<string>();
            var dropped = false;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var batch = JsonSerializer.Deserialize<HistoryBatch>(line, JsonOptions);
                    if (batch?.At.ToUniversalTime() < cutoff)
                    {
                        dropped = true;
                        continue;
                    }
                }
                catch
                {
                    dropped = true;
                    continue;
                }

                kept.Add(line);
            }

            if (dropped)
            {
                var temp = path + ".tmp";
                File.WriteAllLines(temp, kept);
                File.Move(temp, path, overwrite: true);
            }

            _state.PrunedUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not prune item history: {ex.Message}");
        }
    }

    private static void Ensure()
    {
        if (_loaded)
        {
            return;
        }

        if (SqliteIndex.Enabled && SqliteIndex.LoadHistory(ReadAllChanges, MergeLegacyState) is { } bytes)
        {
            _state = DecodeState(bytes);
        }
        else
        {
            if (SqliteIndex.Enabled) SqliteIndex.UseFiles();
            _state = LoadState();
        }
        _state.Last = new(_state.Last, StringComparer.OrdinalIgnoreCase);
        _loaded = true;
    }

    private static HistoryState DecodeState(byte[] bytes) =>
        JsonSerializer.Deserialize<HistoryState>(bytes, JsonOptions)
        ?? throw new InvalidDataException("Invalid SQLite history state.");

    private static byte[] MergeLegacyState(byte[]? previous)
    {
        var files = LoadState();
        var state = previous == null ? files : DecodeState(previous);
        if (previous != null)
        {
            state.Last = new(state.Last, StringComparer.OrdinalIgnoreCase);
            foreach (var (prospect, snapshot) in files.Last)
            {
                if (!state.Last.TryGetValue(prospect, out var current) || snapshot.At > current.At)
                {
                    state.Last[prospect] = snapshot;
                }
            }
            state.Backfilled |= files.Backfilled;
        }
        return JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
    }

    private static HistoryState LoadState()
    {
        try
        {
            if (!File.Exists(AppPaths.ItemHistoryStateFile))
            {
                return new HistoryState();
            }

            var json = File.ReadAllText(AppPaths.ItemHistoryStateFile);
            return JsonSerializer.Deserialize<HistoryState>(json, JsonOptions) ?? new HistoryState();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read item history state: {ex.Message}");
            return new HistoryState();
        }
    }

    private static void SaveState()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            File.WriteAllText(
                AppPaths.ItemHistoryStateFile,
                JsonSerializer.Serialize(_state, JsonOptions));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not write item history state: {ex.Message}");
        }
    }

    private readonly record struct StackKey(string Name, string Source, string Prospect);

    private sealed class NameProspectComparer : IEqualityComparer<(string Name, string Prospect)>
    {
        public static NameProspectComparer Instance { get; } = new();

        public bool Equals((string Name, string Prospect) x, (string Name, string Prospect) y) =>
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Prospect, y.Prospect, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Name, string Prospect) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Prospect));
    }

    private sealed class HistoryState
    {
        public int Version { get; set; }
        public bool Backfilled { get; set; }
        public DateTime? PrunedUtc { get; set; }
        public Dictionary<string, HistorySnapshot> Last { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class HistorySnapshot
    {
        public string Zip { get; set; } = "";
        public DateTime At { get; set; }
        public List<HistoryStack> Stacks { get; set; } = [];
    }

    private sealed record HistoryStack(string Name, int Count, string Source, string Kind, string Prospect);

    private sealed class HistoryBatch
    {
        public DateTime At { get; set; }
        public DateTime? From { get; set; }
        public string Zip { get; set; } = "";
        public string Prospect { get; set; } = "";
        public List<ChangeLine> Changes { get; set; } = [];
    }

    private sealed class ChangeLine
    {
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Action { get; set; } = "";
        public int Delta { get; set; }
        public int Before { get; set; }
        public int After { get; set; }
        public string From { get; set; } = "";
        public string To { get; set; } = "";
    }
}
