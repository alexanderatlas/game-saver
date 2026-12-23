using System.Text.Json;

namespace IcarusSaveBackup;

// A missing world is unknown, not a world with zero items or buildings.
internal sealed class WorldCounts(string prospect)
{
    public string Prospect { get; } = prospect;
    public long? Items { get; set; }
    public int? Pieces { get; set; }
    public Dictionary<string, int>? Mounts { get; set; }

    internal IEnumerable<string> Losses(WorldCounts after, AppSettings settings)
    {
        if (!Prospect.Equals(after.Prospect, StringComparison.OrdinalIgnoreCase)) yield break;
        if (settings.ProtectMountLoss && Mounts != null && after.Mounts != null)
        {
            foreach (var (name, count) in Mounts)
            {
                var remaining = after.Mounts.GetValueOrDefault(name);
                if (remaining < count) yield return $"Before mount disappearance: {name} ({count} → {remaining})";
            }
        }

        bool Significant(long before, long now) =>
            before > 0 && (before - now) * 100.0 >= before * (double)settings.LossPercent;
        if (settings.ProtectInventoryLoss && Items is long a && after.Items is long b && Significant(a, b))
            yield return $"Before inventory decrease ({a:N0} → {b:N0} units)";
        if (settings.ProtectBuildingLoss && Pieces is int p && after.Pieces is int q && Significant(p, q))
            yield return $"Before building loss ({p:N0} → {q:N0} estimated player pieces)";
    }
}

public sealed partial class BackupService
{
    private sealed record AutoMark(DateTime? ProtectedUtc, string[] Reasons);
    private string? _sessionLast;
    private (string Path, DateTime Modified, Dictionary<string, WorldCounts> Counts)? _previousWorlds;

    private static string ProtectionPath(string path) => path + ".auto.json";

    private static AutoMark? ReadMark(string path)
    {
        var file = ProtectionPath(path);
        if (!File.Exists(file)) return null;
        try
        {
            var mark = JsonSerializer.Deserialize<AutoMark>(File.ReadAllText(file));
            if (mark?.Reasons is not { Length: > 0 }) throw new InvalidDataException("Missing protection reasons.");
            return mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            AppLog.Warn($"Could not read {file}: {ex.Message}");
            // Never rotate a ZIP just because its protection metadata cannot be read.
            return new AutoMark(DateTime.MaxValue, ["Protection record unreadable"]);
        }
    }

    private static void WriteMark(string path, AutoMark mark)
    {
        var file = ProtectionPath(path);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(mark));
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private bool Active(AutoMark? mark) =>
        mark?.ProtectedUtc >= DateTime.UtcNow.AddDays(-Settings.AutoProtectDays);

    private bool IsProtected(string path) => _pinned.Contains(path) || Active(ReadMark(path));

    private HistoryZip WithProtection(HistoryZip zip)
    {
        var mark = ReadMark(zip.Path);
        if (mark == null) return zip;
        var active = Active(mark);
        return zip with
        {
            AutoProtected = active,
            AutoNote = (active ? "Auto-preserved: " : "Previously auto-preserved: ") + string.Join("; ", mark.Reasons)
        };
    }

    internal void ReleaseProtection(string path)
    {
        lock (_gate)
        {
            if (IsHistoryZip(path) && ReadMark(path) is { } mark)
                WriteMark(path, mark with { ProtectedUtc = null });
        }
    }

    private void Preserve(string path, IEnumerable<string> reasons)
    {
        var additions = reasons.ToArray();
        if (additions.Length == 0) return;
        lock (_gate)
        {
            if (!IsHistoryZip(path)) return;
            var old = ReadMark(path);
            if (old?.ProtectedUtc == DateTime.MaxValue) return;
            var all = (old?.Reasons ?? []).Concat(additions).Distinct().ToArray();
            WriteMark(path, new AutoMark(DateTime.UtcNow, all));
            AppLog.Info($"Auto-preserved {Path.GetFileName(path)}: {string.Join("; ", additions)}");
        }
    }

    private void LimitProtection(string folder, AppSettings settings)
    {
        lock (_gate)
        {
            var marks = Directory.EnumerateFiles(folder, "IcarusSave_*.zip.auto.json")
                .Select(file => file[..^".auto.json".Length])
                .Where(File.Exists)
                .Select(path => (Path: path, Mark: ReadMark(path)))
                .Where(item => item.Mark?.ProtectedUtc != null && item.Mark.ProtectedUtc != DateTime.MaxValue)
                .OrderByDescending(item => item.Mark!.ProtectedUtc);
            var kept = 0;
            foreach (var (path, mark) in marks)
            {
                if (!Active(mark) || ++kept > settings.AutoProtectCount)
                    WriteMark(path, mark! with { ProtectedUtc = null });
            }
        }
    }

    private bool EndSession(AppSettings settings)
    {
        var last = _sessionLast;
        _sessionLast = null;
        if (!settings.ProtectSessionEnd || last == null || !IsHistoryZip(last)) return false;
        Preserve(last, ["Last save of game session"]);
        LimitProtection(Path.GetDirectoryName(last)!, settings);
        return true;
    }

    private void ProtectImportantSaves(string path, Dictionary<string, WorldCounts> counts,
        AppSettings settings, bool playing, bool ending)
    {
        var folder = Path.GetDirectoryName(path)!;
        var previous = Snapshots(folder).FirstOrDefault(file =>
            !file.FullName.Equals(path, StringComparison.OrdinalIgnoreCase))?.FullName;
        var currentReasons = new List<string>();

        if (playing || ending)
        {
            if (_sessionLast == null && settings.ProtectSessionStart)
                currentReasons.Add("First save of game session");
            _sessionLast = path;
        }
        if (ending)
        {
            if (settings.ProtectSessionEnd) currentReasons.Add("Last save of game session");
            _sessionLast = null;
        }

        if (previous == null)
        {
            if (settings.ProtectFirstProspect && counts.Count > 0)
                currentReasons.Add("First backup of this prospect");
        }
        else
        {
            var beforeReasons = new List<string>();
            if (settings.ProtectDeath || settings.ProtectLevelUp)
            {
                var before = SaveStats.FromZip(previous);
                var after = SaveStats.FromZip(path);
                if (settings.ProtectDeath)
                {
                    foreach (var (name, dead) in after.CharacterDeaths)
                        if (dead && before.CharacterDeaths.TryGetValue(name, out var wasDead) && !wasDead)
                            beforeReasons.Add($"Last save before character death: {name}");
                    if (beforeReasons.Count == 0 && !before.HasDeadPlayer && after.HasDeadPlayer &&
                        before.CharacterName.Length == 0 && after.CharacterName.Length == 0)
                        beforeReasons.Add("Last save before character death");
                }
                if (settings.ProtectLevelUp && after.Level > before.Level)
                    currentReasons.Add($"Level reached: {after.Level}");
            }

            if (settings.ProtectFirstProspect || settings.ProtectInventoryLoss || settings.ProtectMountLoss || settings.ProtectBuildingLoss)
            {
                var prior = new Dictionary<string, WorldCounts>(StringComparer.OrdinalIgnoreCase);
                if (_previousWorlds is { } cached && cached.Path == previous &&
                    cached.Modified == File.GetLastWriteTimeUtc(previous))
                    prior = cached.Counts;
                else
                    InventoryReader.TryReadZip(previous, out _, prior);

                foreach (var (file, world) in counts)
                {
                    if (prior.TryGetValue(file, out var earlier))
                        beforeReasons.AddRange(earlier.Losses(world, settings).Select(reason => $"{world.Prospect} · {reason}"));
                    else if (settings.ProtectFirstProspect)
                        currentReasons.Add($"First backup of this prospect: {world.Prospect}");
                }
            }
            Preserve(previous, beforeReasons);
        }
        _previousWorlds = (path, File.GetLastWriteTimeUtc(path), counts);
        Preserve(path, currentReasons);
        LimitProtection(folder, settings);
    }
}
