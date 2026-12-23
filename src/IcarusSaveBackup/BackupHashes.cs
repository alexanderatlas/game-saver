using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IcarusSaveBackup;

// New ZIPs carry their own manifest. Older ZIPs still use the original external record.
internal sealed record BackupHashes(int Version, string Source, DateTime RecordedUtc, BackupHashes.GroupHash[] Groups)
{
    internal const string FolderName = "Hashes";
    internal const string EntryName = FolderName + "/manifest.sha256.json";
    // Keep a format marker even if the entry is removed before importing into a new history.
    internal const string ArchiveComment = "IcarusSaveBackup/" + EntryName;
    private const int CurrentVersion = 1;
    private const string Captured = "BeforeBackup";
    private const string Existing = "ExistingZip";
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    internal sealed record FileHash(string Path, string Sha256);
    internal sealed record GroupHash(string Name, string Sha256, FileHash[] Files);

    internal static bool IsMetadataPath(string relative) =>
        relative.StartsWith(FolderName + "/", StringComparison.OrdinalIgnoreCase) ||
        relative.StartsWith(FolderName + "\\", StringComparison.OrdinalIgnoreCase);

    internal static string PathFor(string zipPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(zipPath))!, FolderName,
            Path.GetFileName(zipPath) + ".sha256.json");

    // A missing manifest after the initial upgrade must never trigger a new baseline
    // at restore time, even if the entire Hashes directory has been removed.
    internal static void InitializeExisting(string root)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        var marker = Path.Combine(AppPaths.AppDataFolder, "HashBaselines", key + ".done");
        if (File.Exists(marker)) return;

        // Retry temporarily unavailable legacy ZIPs without accepting later additions
        // or silently replacing the checksums of an already recorded backup.
        var retryFile = Path.ChangeExtension(marker, ".pending");
        var retry = File.Exists(retryFile)
            ? File.ReadAllLines(retryFile).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        var unavailable = new List<string>();
        const string pattern = "IcarusSave_*.zip";
        var archive = Path.Combine(root, BackupService.ArchiveFolderName);
        var paths = Directory.EnumerateFiles(root, pattern);
        if (Directory.Exists(archive))
            paths = paths.Concat(Directory.EnumerateFiles(archive, pattern, SearchOption.AllDirectories));

        var count = 0;
        foreach (var path in paths)
        {
            if ((retry != null && !retry.Contains(path)) || File.Exists(PathFor(path))) continue;
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var plan = new RestorePlan(zip);
                if (plan.HashEntry != null) continue;
                FromZip(plan).Save(path);
                count++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                if (ex is IOException or UnauthorizedAccessException) unavailable.Add(path);
                AppLog.Warn($"Could not record existing SHA-256 hashes for {path}: {ex.Message}");
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        if (unavailable.Count > 0) File.WriteAllLines(retryFile, unavailable);
        else
        {
            File.WriteAllText(marker, root);
            if (retry != null) File.Delete(retryFile);
        }
        if (count > 0) AppLog.Info($"Recorded initial SHA-256 hashes for {count} existing backups.");
    }

    internal static bool InsideWatchFolder(AppSettings settings)
    {
        var relative = Path.GetRelativePath(AppConfig.WatchFolder(settings), AppConfig.BackupFolder(settings));
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    [JsonIgnore]
    internal string SnapshotHash => Digest(Groups.SelectMany(group => group.Files));

    internal static BackupHashes FromSnapshot(string root, IReadOnlyList<string> files)
    {
        var groups = RestorePlan.GroupFiles(files.Select(file => Path.GetRelativePath(root, file)));
        return Create(Captured, groups, relative => File.OpenRead(Path.Combine(root, relative)));
    }

    internal static BackupHashes FromZip(RestorePlan plan) =>
        Create(Existing, plan.Groups, relative => plan.Entry(relative).Open());

    private static BackupHashes Create(string source, IReadOnlyList<RestoreGroup> groups, Func<string, Stream> open) =>
        new(CurrentVersion, source, DateTime.UtcNow, groups.Select(group => ComputeGroup(group, open)).ToArray());

    private static GroupHash ComputeGroup(RestoreGroup group, Func<string, Stream> open)
    {
        var files = group.Files.Select(relative =>
        {
            using var stream = open(relative);
            return new FileHash(relative.Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(stream)));
        }).ToArray();
        return new GroupHash(group.Label, Digest(files), files);
    }

    // Include paths as well as contents. ZIP entry order and compression do not affect the result.
    private static string Digest(IEnumerable<FileHash> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            var name = Encoding.UTF8.GetBytes(file.Path);
            hash.AppendData(BitConverter.GetBytes(name.Length));
            hash.AppendData(name);
            hash.AppendData(Convert.FromHexString(file.Sha256));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal void WriteTo(ZipArchive zip)
    {
        zip.Comment = ArchiveComment;
        using var stream = zip.CreateEntry(EntryName, CompressionLevel.SmallestSize).Open();
        JsonSerializer.Serialize(stream, this, Format);
    }

    // Only initial baselines for legacy backups need a file beside the ZIP.
    internal void Save(string zipPath)
    {
        var path = PathFor(zipPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Format));
            File.Move(temp, path, overwrite: false);
        }
        finally { File.Delete(temp); }
    }

    internal static string VerifyZip(string zipPath, RestoreGroup? group = null)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var plan = new RestorePlan(zip);
        var (verified, record) = Verify(zipPath, plan, group == null ? null : [group]);
        var source = record.Source == Existing ? "Baseline recorded from an existing ZIP" : "Recorded before compression";
        var hashes = record.Groups.Where((_, i) => verified.Contains(plan.Groups[i])).Take(6)
            .Select(item => $"{item.Name}\n{item.Sha256}");
        var count = verified.Sum(g => g.Files.Count);
        return $"SHA-256 verified for {count} {(count == 1 ? "file" : "files")} in {Path.GetFileName(zipPath)}.\n" +
            $"{source} on {record.RecordedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}.\n\n" +
            string.Join("\n\n", hashes) + (verified.Count > 6 ? $"\n… and {verified.Count - 6} more groups" : "") +
            $"\n\nHash record\n{RecordLocation(zipPath, plan)}";
    }

    private static string RecordLocation(string zipPath, RestorePlan plan) =>
        plan.HashEntry is { } entry ? $"{Path.GetFileName(zipPath)} → {entry.FullName}" : PathFor(zipPath);

    internal static (IReadOnlyList<RestoreGroup> Groups, BackupHashes Record) Verify(string zipPath, RestorePlan plan,
        IReadOnlyList<RestoreGroup>? selection = null)
    {
        var selected = selection == null ? plan.Groups : plan.Resolve(selection);
        var path = RecordLocation(zipPath, plan);
        if (plan.HashEntry == null && !File.Exists(path))
            throw new InvalidDataException($"Missing SHA-256 record. Recover the original file from a trusted copy.\n{path}");

        BackupHashes? expected;
        try
        {
            using var stream = plan.HashEntry?.Open() ?? File.OpenRead(path);
            expected = JsonSerializer.Deserialize<BackupHashes>(stream);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"Unreadable SHA-256 record.\n{path}", ex);
        }

        if (expected is not { Version: CurrentVersion, Source: Captured or Existing, Groups: not null } ||
            expected.RecordedUtc == default || expected.Groups.Length != plan.Groups.Count)
            throw new InvalidDataException($"SHA-256 record is invalid or the backup groups changed.\n{path}");

        for (var i = 0; i < plan.Groups.Count; i++)
        {
            var group = plan.Groups[i];
            var saved = expected.Groups[i];
            if (saved?.Files == null || saved.Name != group.Label ||
                !saved.Files.Select(f => f?.Path).SequenceEqual(group.Files.Select(f => f.Replace('\\', '/'))))
                throw new InvalidDataException($"SHA-256 file list mismatch for {group.Label}.");
            if (!selected.Contains(group)) continue;

            var actual = ComputeGroup(group, relative => plan.Entry(relative).Open());
            for (var j = 0; j < actual.Files.Length; j++)
                if (actual.Files[j].Sha256 != saved.Files[j].Sha256)
                    throw new InvalidDataException($"SHA-256 mismatch for {group.Label}.\n{actual.Files[j].Path}");
            if (actual.Sha256 != saved.Sha256)
                throw new InvalidDataException($"SHA-256 mismatch for {group.Label}.");
        }
        return (selected, expected);
    }
}
