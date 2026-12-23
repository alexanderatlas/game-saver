using System.IO.Compression;
using System.Text.RegularExpressions;

namespace IcarusSaveBackup;

internal sealed record RestoreGroup(string Label, string? Prospect, IReadOnlyList<string> Files)
{
    internal bool IsUserData => Prospect == null;
}

// Both the original snapshot and its ZIP must use exactly the same restore groups.
internal sealed class RestorePlan
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(Names);
    internal IReadOnlyList<RestoreGroup> Groups { get; }
    internal ZipArchiveEntry? HashEntry { get; }

    internal static IReadOnlyList<RestoreGroup> Preview(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return new RestorePlan(zip).Groups;
    }

    internal RestorePlan(ZipArchive zip)
    {
        // Older ZIPs can include game backup chains even if the setting is now off.
        var filter = new AppSettings { IncludeGameBackups = true };
        var requiresHashes = zip.Comment == BackupHashes.ArchiveComment;
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var metadata = BackupHashes.IsMetadataPath(path);
            if (metadata) requiresHashes = true;
            if (Path.EndsInDirectorySeparator(path)) continue;
            var parts = path.Split(Path.DirectorySeparatorChar);
            if (parts.Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') ||
                               p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException($"Invalid backup path '{entry.FullName}'.");
            if (metadata)
            {
                if (!Names.Equals(entry.FullName.Replace('\\', '/'), BackupHashes.EntryName)) continue;
                if (HashEntry != null) throw new InvalidDataException("Duplicate SHA-256 record in the ZIP.");
                HashEntry = entry;
                continue;
            }
            if (!SaveFilter.IsBackupFile(path, filter)) continue;
            if (!_entries.TryAdd(path, entry))
                throw new InvalidDataException($"Duplicate backup file '{path}'.");
        }
        if (requiresHashes && HashEntry == null)
            throw new InvalidDataException($"Missing SHA-256 record in the ZIP.\n{BackupHashes.EntryName}");
        Groups = GroupFiles(_entries.Keys);
    }

    internal static IReadOnlyList<RestoreGroup> GroupFiles(IEnumerable<string> relativePaths)
    {
        var accounts = new HashSet<string>(Names);
        var worlds = new Dictionary<string, List<string>>(Names);
        var shared = new List<string>();
        foreach (var path in relativePaths)
        {
            var parts = path.Split(Path.DirectorySeparatorChar);
            var index = Array.FindIndex(parts, part => Names.Equals(part, "Prospects"));
            if (parts.Length > 1 && (index == 1 || parts[0].All(char.IsAsciiDigit) ||
                (parts.Length == 2 && (Names.Equals(parts[1], "Characters.json") || Names.Equals(parts[1], "Profile.json")))))
                accounts.Add(parts[0]);

            if (index < 0)
            {
                shared.Add(path);
                continue;
            }

            // Match the exact world stem, including dots and spaces, before any rolling suffix.
            var file = Regex.Replace(parts[^1], @"\.(backup(_\d+)?|old|org)$", "", RegexOptions.IgnoreCase);
            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Length == 0) throw new InvalidDataException($"Missing prospect name in '{path}'.");
            var key = Path.Combine(Path.GetDirectoryName(path)!, stem);
            if (!worlds.TryGetValue(key, out var files)) worlds[key] = files = [];
            files.Add(path);
        }

        string Account(string path)
        {
            var first = path.Split(Path.DirectorySeparatorChar)[0];
            return accounts.Contains(first) ? first : "";
        }

        var multiple = worlds.Keys.Concat(shared).Select(Account).Distinct(Names).Count() > 1;
        string Label(string name, string path) =>
            multiple && Account(path) is { Length: > 0 } account ? $"{name}  ·  {account}" : name;

        var groups = new List<RestoreGroup>();
        foreach (var account in shared.GroupBy(Account, Names).OrderBy(group => group.Key, Names))
            groups.Add(new RestoreGroup(Label("User data", account.First()), null, account.Order(Names).ToArray()));
        foreach (var (world, files) in worlds.OrderBy(pair => pair.Key, Names))
            groups.Add(new RestoreGroup(Label($"Prospect  ·  {Path.GetFileName(world)}", world),
                Path.GetFileName(world), files.Order(Names).ToArray()));

        if (groups.Count == 0) throw new InvalidDataException("This ZIP contains no Icarus save files.");
        return groups;
    }

    // Recheck the selection against the open archive before touching live files.
    internal IReadOnlyList<RestoreGroup> Resolve(IReadOnlyList<RestoreGroup> selected)
    {
        if (selected.Count == 0) throw new InvalidOperationException("Select at least one prospect or user data.");
        var matches = Groups.Where(group => selected.Any(choice => choice.IsUserData == group.IsUserData &&
            choice.Files.SequenceEqual(group.Files, Names))).ToList();
        if (matches.Count != selected.Count)
            throw new InvalidDataException("The backup contents changed. Reopen Restore and check the selection.");
        return matches;
    }

    internal ZipArchiveEntry Entry(string relativePath) => _entries[relativePath];
}
