using System.IO.Compression;
using System.Text.Json;

namespace IcarusSaveBackup;

public sealed class BackupResult
{
    public bool Success { get; init; }
    public bool SkippedUnchanged { get; init; }
    public bool ProtectionChanged { get; init; }
    public string? ZipPath { get; init; }
    public string Message { get; init; } = "";
    public long Bytes { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
}

public sealed partial class BackupService
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ZipMarkSet _pinned;
    private readonly ZipMarkSet _restored;
    private AppSettings _settings;

    public BackupService(AppSettings settings)
    {
        _settings = settings;
        string Folder() => Path.GetFullPath(AppConfig.BackupFolder(_settings));
        _pinned = new ZipMarkSet(_gate, "pinned.json", Folder);
        _restored = new ZipMarkSet(_gate, "restored.json", Folder);
        LoadHashes();
    }

    public event Action<BackupResult>? Completed;

    public AppSettings Settings
    {
        get { lock (_gate) return _settings; }
        set { lock (_gate) _settings = value; }
    }

    public const string RestoreSafetyFolderName = "_IcarusSaveBackup";
    public const int RestoreSafetyKeepCount = 10;

    public BackupResult? LastResult { get; private set; }
    public DateTime? LastSuccessUtc { get; private set; }

    public IReadOnlyList<HistoryZip> ListHistory()
    {
        var dest = AppConfig.BackupFolder(Settings);
        if (!Directory.Exists(dest))
        {
            return [];
        }

        ConsolidateHistory();

        return Snapshots(dest)
            .Select(info =>
            {
                var stats = SaveStats.FromZip(info.FullName);
                var prospect = new ProspectSnapshot(stats.ProspectId, stats.Map, stats.HasDeadPlayer);
                return WithProtection(new HistoryZip(
                    info.FullName,
                    info.Name,
                    info.LastWriteTime,
                    info.Length,
                    prospect.Display,
                    prospect.HasDeadPlayer,
                    prospect.GroupKey,
                    stats,
                    _pinned.Contains(info.FullName),
                    _restored.Contains(info.FullName),
                    ReadNote(info.FullName)));
            })
            .ToList();
    }

    public IReadOnlyList<HistoryZip> ListHistoryKeys()
    {
        var dest = AppConfig.BackupFolder(Settings);
        if (!Directory.Exists(dest)) return [];
        ConsolidateHistory();
        // LossFinder reads each stack's actual prospect, including inactive worlds.
        return Snapshots(dest).Select(info => new HistoryZip(info.FullName, info.Name, info.LastWriteTime,
            info.Length, "", false, "", new SaveSnapshot { ZipName = info.Name })).ToList();
    }

    internal const string ArchiveFolderName = "_LegacyArchive";
    private const string Pattern = "IcarusSave_*.zip";

    private static IOrderedEnumerable<FileInfo> Snapshots(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles(Pattern)
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .ThenByDescending(info => info.Name, StringComparer.OrdinalIgnoreCase);

    // Only old releases wrote ZIPs in individual prospect folders. Flatten them once,
    // keeping overflow outside the managed history so an upgrade never rotates it away.
    internal void ConsolidateHistory()
    {
        lock (_gate)
        {
            var dest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppConfig.BackupFolder(_settings)));
            if (!Directory.Exists(dest) || BackupHashes.InsideWatchFolder(_settings)) return;
            ConsolidateFolders(dest);
            BackupHashes.InitializeExisting(dest);
        }
    }

    private void ConsolidateFolders(string dest)
    {
        var old = new DirectoryInfo(dest).EnumerateDirectories()
            .Where(dir => !dir.Name.Equals(ArchiveFolderName, StringComparison.OrdinalIgnoreCase) &&
                !dir.Name.Equals(BackupHashes.FolderName, StringComparison.OrdinalIgnoreCase) &&
                !dir.Name.Equals("DatabaseBackups", StringComparison.OrdinalIgnoreCase) && dir.LinkTarget == null)
            .SelectMany(dir => dir.EnumerateFiles(Pattern)).ToList();
        if (old.Count == 0) return;

        var unprotected = 0;
        var archived = 0;
        var moved = 0;
        foreach (var info in old.Concat(Snapshots(dest)).OrderByDescending(file => file.LastWriteTimeUtc)
                     .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase))
        {
            var path = info.FullName;
            var overflow = !IsProtected(path) && ++unprotected > _settings.KeepCount;
            var targetFolder = overflow
                ? Path.Combine(dest, ArchiveFolderName, Path.GetRelativePath(dest, info.DirectoryName!))
                : dest;
            if (info.DirectoryName!.Equals(targetFolder, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Directory.CreateDirectory(targetFolder);
                var target = UniqueZipPath(targetFolder, info.Name);
                MoveSnapshot(path, target);
                if (overflow) archived++;
                else moved++;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not consolidate {path}: {ex.Message}");
            }
        }
        AppLog.Info($"Consolidated {moved} backups. Moved {archived} older backups into {ArchiveFolderName}.");
    }

    private void MoveSnapshot(string path, string target)
    {
        // Keep the original ZIP and its metadata together if a move fails.
        var moved = new Stack<(string From, string To)>();
        try
        {
            var hashes = BackupHashes.PathFor(path);
            if (File.Exists(hashes))
            {
                var next = BackupHashes.PathFor(target);
                Directory.CreateDirectory(Path.GetDirectoryName(next)!);
                File.Move(hashes, next);
                moved.Push((hashes, next));
            }
            foreach (var suffix in new[] { ".note.txt", ".auto.json", ".items.json", "" })
            {
                if (suffix.Length > 0 && !File.Exists(path + suffix)) continue;
                File.Move(path + suffix, target + suffix);
                moved.Push((path + suffix, target + suffix));
            }
            _pinned.Remap(path, target);
            _restored.Remap(path, target);
            SqliteIndex.MoveInventory(path, target);
        }
        catch
        {
            foreach (var (from, to) in moved) File.Move(to, from);
            _pinned.Remap(target, path);
            _restored.Remap(target, path);
            throw;
        }
    }

    private bool IsHistoryZip(string full)
    {
        var dest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppConfig.BackupFolder(Settings)));
        return string.Equals(Path.GetDirectoryName(full), dest, StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(full).StartsWith("IcarusSave_", StringComparison.OrdinalIgnoreCase) &&
               full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(full);
    }

    public bool DeleteHistory(string zipPath)
    {
        var full = Path.GetFullPath(zipPath);
        lock (_gate)
        {
            if (!IsHistoryZip(full) || IsProtected(full))
            {
                return false;
            }

            File.Delete(full);
            DeleteSidecar(NotePath(full));
            DeleteSidecar(ProtectionPath(full));
            DeleteSidecar(BackupHashes.PathFor(full));
            _pinned.Remove(full);
            _restored.Remove(full);
            InventoryReader.DeleteSidecar(full);
        }

        AppLog.Info($"Deleted history zip {Path.GetFileName(full)}.");
        return true;
    }

    public const int MaxNoteLength = 500;

    private static string NotePath(string zipPath) => zipPath + ".note.txt";

    private static string ReadNote(string zipPath)
    {
        var path = NotePath(zipPath);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not read note for {Path.GetFileName(zipPath)}: {ex.Message}");
            return "";
        }
    }

    public void SetNote(string zipPath, string note)
    {
        var full = Path.GetFullPath(zipPath);
        note = note.Trim();
        if (note.Length > MaxNoteLength)
        {
            throw new ArgumentException($"Use up to {MaxNoteLength} characters.");
        }

        lock (_gate)
        {
            if (!IsHistoryZip(full))
            {
                throw new IOException("This backup is no longer in the history folder.");
            }

            var path = NotePath(full);
            if (note.Length == 0)
            {
                File.Delete(path);
                return;
            }

            var temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, note);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    private static void DeleteSidecar(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not remove {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    public bool SetFlagged(string zipPath, bool flagged)
    {
        var full = Path.GetFullPath(zipPath);
        lock (_gate)
        {
            if (!IsHistoryZip(full))
            {
                return false;
            }

            if (flagged) _pinned.Add(full);
            else _pinned.Remove(full);
        }

        AppLog.Info($"{(flagged ? "Flagged" : "Unflagged")} {Path.GetFileName(full)}.");
        return true;
    }

    public int DeleteAllHistory()
    {
        var deleted = 0;
        foreach (var zip in ListHistory())
        {
            try
            {
                if (DeleteHistory(zip.Path))
                {
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not delete {zip.Name}: {ex.Message}");
            }
        }

        return deleted;
    }


    public RestoreResult Restore(string zipPath) => Restore(zipPath, null);

    internal RestoreResult Restore(string zipPath, IReadOnlyList<RestoreGroup>? selection)
    {
        var settings = Settings;
        AppConfig.Normalize(settings);
        var watch = AppConfig.WatchFolder(settings);
        string? safetyFolder = null;

        try
        {
            if (GameProcess.IsIcarusRunning())
            {
                return new RestoreResult
                {
                    Message = "Icarus is running. Close the game, then restore."
                };
            }

            if (!File.Exists(zipPath))
            {
                return new RestoreResult { Message = $"Backup zip is missing: {zipPath}" };
            }

            if (!Directory.Exists(watch))
            {
                return new RestoreResult { Message = $"Watch folder is missing: {watch}" };
            }

            using var zip = ZipFile.OpenRead(zipPath);
            var plan = new RestorePlan(zip);
            var (groups, _) = BackupHashes.Verify(zipPath, plan, selection);
            var files = groups.SelectMany(group => group.Files).ToList();
            safetyFolder = CopyIncrementalSafety(watch, settings, files);
            CycleDirectories(Path.Combine(watch, RestoreSafetyFolderName), RestoreSafetyKeepCount);
            ExtractZipSafely(plan, files, watch);
            try
            {
                RememberLiveHash(watch, settings);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Restored files, but could not refresh the save hash: {ex.Message}");
            }

            _restored.Add(zipPath);
            var restored = string.Join(", ", groups.Select(group => group.Label));
            var fileCount = files.Count == 1 ? "1 file" : $"{files.Count} files";
            var message = $"SHA-256 verified. Restored {restored} from {Path.GetFileName(zipPath)} ({fileCount})." +
                (safetyFolder is null ? " No live files were present to copy aside." :
                    $" Previous live files are in {safetyFolder}");
            AppLog.Info(message);
            return new RestoreResult
            {
                Success = true,
                SafetyFolder = safetyFolder,
                Message = message
            };
        }
        catch (Exception ex)
        {
            AppLog.Error($"Restore failed for {zipPath}.", ex);
            return new RestoreResult
            {
                SafetyFolder = safetyFolder,
                Message = $"Restore failed: {ex.Message}" +
                    (safetyFolder is null ? "" : $" Previous live files are in {safetyFolder}")
            };
        }
    }

    public BackupResult Run(string reason) => Run(reason, playing: false, ending: false);

    internal BackupResult Run(string reason, bool playing, bool ending)
    {
        var settings = Settings;
        AppConfig.Normalize(settings);
        var watch = AppConfig.WatchFolder(settings);
        var dest = AppConfig.BackupFolder(settings);

        try
        {
            if (!Directory.Exists(watch))
            {
                return Finish(new BackupResult
                {
                    Message = $"Watch folder is missing: {watch}"
                });
            }

            if (BackupHashes.InsideWatchFolder(settings))
                throw new InvalidOperationException("Choose a backup folder outside the Icarus save folder.");
            Directory.CreateDirectory(dest);
            ConsolidateHistory();
            var files = LiveFiles(watch, settings);

            if (files.Count == 0)
            {
                return Finish(new BackupResult
                {
                    Message = "No live Icarus save files found yet."
                });
            }

            var snapshot = CopySnapshot(watch, files);
            try
            {
                var manifest = BackupHashes.FromSnapshot(snapshot.Root, snapshot.Files);
                var hash = manifest.SnapshotHash;
                if (IsUnchanged(dest, hash))
                {
                    AppLog.Info($"Skipped unchanged save after {reason}.");
                    return Finish(new BackupResult
                    {
                        Success = true,
                        SkippedUnchanged = true,
                        ProtectionChanged = ending && EndSession(settings),
                        Message = "Save unchanged; no new zip."
                    });
                }

                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var zipPath = UniqueZipPath(dest, $"IcarusSave_{stamp}.zip");
                PublishSnapshot(snapshot.Root, zipPath, manifest);
                var counts = new Dictionary<string, WorldCounts>(StringComparer.OrdinalIgnoreCase);
                InventoryReader.Capture(zipPath, counts);

                // Preserve the previous save before rotation, even when KeepCount is one.
                try
                {
                    ProtectImportantSaves(zipPath, counts, settings, playing, ending);
                    CycleOldestZips(dest, zipPath, settings.KeepCount);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Could not finish protection and rotation for {zipPath}: {ex.Message}");
                }

                RememberHash(Path.GetFullPath(dest), hash);

                var bytes = new FileInfo(zipPath).Length;
                AppLog.Info($"Backed up {files.Count} files to {zipPath} ({bytes:N0} bytes) after {reason}.");
                return Finish(new BackupResult
                {
                    Success = true,
                    ZipPath = zipPath,
                    Bytes = bytes,
                    Message = $"Saved {Path.GetFileName(zipPath)}"
                });
            }
            finally
            {
                TryDelete(snapshot.TempRoot);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Backup failed after {reason}.", ex);
            return Finish(new BackupResult
            {
                Message = $"Backup failed: {ex.Message}"
            });
        }
    }

    private BackupResult Finish(BackupResult result)
    {
        if (result.Success && !result.SkippedUnchanged && result.ZipPath is not null)
        {
            LastSuccessUtc = result.Time.ToUniversalTime();
        }

        if (!result.SkippedUnchanged)
        {
            LastResult = result;
        }
        else if (LastResult is null)
        {
            LastResult = result;
        }

        Completed?.Invoke(result);
        return result;
    }

    private static List<string> LiveFiles(string watch, AppSettings settings) =>
        Directory.EnumerateFiles(watch, "*", SearchOption.AllDirectories)
            .Where(path => SaveFilter.IsBackupFile(path, settings))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private string? CopyIncrementalSafety(string watch, AppSettings settings, IReadOnlyList<string> selected)
    {
        // Include existing targets even if capture of game backup chains has since been disabled.
        var files = LiveFiles(watch, settings)
            .Union(selected.Select(path => Path.Combine(watch, path)).Where(File.Exists), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            return null;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var root = Path.Combine(watch, RestoreSafetyFolderName);
        var targetRoot = Path.Combine(root, stamp);
        if (Directory.Exists(targetRoot))
        {
            targetRoot = Path.Combine(root, $"{stamp}_{Guid.NewGuid():N}"[..24]);
        }

        Directory.CreateDirectory(targetRoot);
        foreach (var source in files)
        {
            var relative = Path.GetRelativePath(watch, source);
            var target = Path.Combine(targetRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyWithRetry(source, target);
        }

        AppLog.Info($"Copied {files.Count} live files to {targetRoot} before restore.");
        return targetRoot;
    }

    private void RememberLiveHash(string watch, AppSettings settings)
    {
        var files = LiveFiles(watch, settings);
        if (files.Count == 0)
        {
            return;
        }

        RememberHash(Path.GetFullPath(AppConfig.BackupFolder(settings)), BackupHashes.FromSnapshot(watch, files).SnapshotHash);
    }

    private string? HashFor(string key)
    {
        lock (_gate)
        {
            return _hashes.TryGetValue(key, out var hash) ? hash : null;
        }
    }

    private void RememberHash(string key, string hash)
    {
        lock (_gate)
        {
            _hashes[key] = hash;
            PersistHashesUnlocked();
        }
    }

    private void LoadHashes()
    {
        try
        {
            if (File.Exists(AppPaths.LastHashesFile))
            {
                var json = File.ReadAllText(AppPaths.LastHashesFile);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (loaded is null)
                {
                    return;
                }

                foreach (var pair in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    {
                        _hashes[pair.Key] = pair.Value;
                    }
                }

                return;
            }

            if (File.Exists(AppPaths.LastHashFile))
            {
                AppLog.Info("Found legacy last-hash.txt. The next backup will record a full snapshot hash.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read save hashes: {ex.Message}");
        }
    }

    private void PersistHashesUnlocked()
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        File.WriteAllText(AppPaths.LastHashesFile, JsonSerializer.Serialize(_hashes, new JsonSerializerOptions
        {
            WriteIndented = true
        }));

        try
        {
            if (File.Exists(AppPaths.LastHashFile))
            {
                File.Delete(AppPaths.LastHashFile);
            }
        }
        catch
        {
            // Legacy file cleanup is best-effort.
        }
    }

    private bool IsUnchanged(string dest, string current)
    {
        var key = Path.GetFullPath(dest);
        if (HashFor(key) is { } last)
            return last == current && Directory.EnumerateFiles(dest, Pattern).Any();

        // On upgrade the saved hashes cover individual prospects. Compare the complete
        // latest ZIP once so startup cannot evict an older save just to create a duplicate.
        var latest = Snapshots(dest).FirstOrDefault();
        if (latest == null) return false;
        try
        {
            using var zip = ZipFile.OpenRead(latest.FullName);
            var previous = BackupHashes.FromZip(new RestorePlan(zip)).SnapshotHash;
            if (previous != current) return false;
            RememberHash(key, current);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not compare the latest ZIP: {ex.Message}");
            return false;
        }
    }

    private static void PublishSnapshot(string root, string zipPath, BackupHashes manifest)
    {
        var partial = zipPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                manifest.WriteTo(zip);
                foreach (var file in manifest.Groups.SelectMany(group => group.Files))
                    zip.CreateEntryFromFile(Path.Combine(root, file.Path), file.Path, CompressionLevel.SmallestSize);
            }
            using (var zip = ZipFile.OpenRead(partial))
            {
                var plan = new RestorePlan(zip);
                BackupHashes.Verify(zipPath, plan);
            }
            File.Move(partial, zipPath, overwrite: false);
        }
        catch
        {
            DeleteSidecar(partial);
            throw;
        }
    }

    private static void ExtractZipSafely(RestorePlan plan, IReadOnlyList<string> files, string watch)
    {
        var watchFull = Path.GetFullPath(watch).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;

        // Finish reading every selected file before replacing any live save.
        var staged = new List<(string Temp, string Destination)>();
        try
        {
            foreach (var relative in files)
            {
                var destination = Path.GetFullPath(Path.Combine(watch, relative));
                if (!destination.StartsWith(watchFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Zip entry is outside the save folder: {relative}");

                var directory = Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(directory);
                var temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                var entry = plan.Entry(relative);
                using var input = entry.Open();
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add((temp, destination));
                input.CopyTo(output);
                if (output.Length != entry.Length)
                    throw new InvalidDataException($"Incomplete backup file '{relative}'.");
            }

            if (GameProcess.IsIcarusRunning())
                throw new InvalidOperationException("Icarus is running. Close the game, then restore.");
            foreach (var (temp, destination) in staged)
                ReplaceWithRetry(temp, destination);
        }
        finally
        {
            foreach (var (temp, _) in staged)
                File.Delete(temp);
        }
    }

    private static void ReplaceWithRetry(string temp, string destination)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                File.Move(temp, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(300);
            }
        }

        throw new IOException($"Could not replace '{destination}'. {last?.Message}", last);
    }

    private static (string TempRoot, string Root, List<string> Files) CopySnapshot(string watch, List<string> files)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "IcarusSaveBackup", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(tempRoot, "snapshot");
        Directory.CreateDirectory(root);
        var copied = new List<string>();

        foreach (var source in files)
        {
            var relative = Path.GetRelativePath(watch, source);
            var target = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyWithRetry(source, target);
            copied.Add(target);
        }

        return (tempRoot, root, copied);
    }

    private static void CopyWithRetry(string source, string target)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(300);
            }
        }

        throw new IOException($"Could not read '{source}' while Icarus still had it open.", last);
    }

    private static string UniqueZipPath(string dest, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(dest, i == 1 ? name : $"{stem}_{i}.zip");
            if (!File.Exists(path) && !Directory.Exists(path) && !File.Exists(NotePath(path)) && !File.Exists(ProtectionPath(path)) &&
                !File.Exists(InventoryReader.SidecarPath(path)) && !File.Exists(BackupHashes.PathFor(path))) return path;
        }
    }

    private void CycleOldestZips(string dest, string newest, int keepCount)
    {
        // A clock correction can make the new save look older than existing ones.
        var room = Math.Max(0, keepCount - (IsProtected(newest) ? 0 : 1));
        var expired = Snapshots(dest)
            .Where(info => !info.FullName.Equals(newest, StringComparison.OrdinalIgnoreCase) && !IsProtected(info.FullName))
            .Skip(room).Reverse().ToList();
        foreach (var info in expired)
        {
            try
            {
                if (DeleteHistory(info.FullName)) AppLog.Info($"Cycled out {info.Name}.");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not delete old backup {info.Name}: {ex.Message}");
            }
        }
    }


    private static void CycleDirectories(string root, int keepCount)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        var dirs = Directory.GetDirectories(root)
            .Select(path => new DirectoryInfo(path))
            .OrderBy(info => info.CreationTimeUtc)
            .ToList();

        while (dirs.Count > keepCount)
        {
            var oldest = dirs[0];
            dirs.RemoveAt(0);
            try
            {
                oldest.Delete(recursive: true);
                AppLog.Info($"Cycled out oldest restore copy {oldest.Name}.");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not delete restore copy {oldest.Name}: {ex.Message}");
            }
        }
    }

    private sealed class ZipMarkSet
    {
        private readonly object _gate;
        private readonly string _fileName;
        private readonly Func<string> _folder;
        private readonly HashSet<string> _items = new(StringComparer.OrdinalIgnoreCase);
        private string? _loadedFolder;

        public ZipMarkSet(object gate, string fileName, Func<string> folder)
        {
            _gate = gate;
            _fileName = fileName;
            _folder = folder;
        }

        public bool Contains(string zipPath)
        {
            lock (_gate)
            {
                Ensure();
                var full = Path.GetFullPath(zipPath);
                return _items.Contains(Key(full)) || HasLegacyName(full);
            }
        }

        public void Add(string zipPath)
        {
            lock (_gate)
            {
                Ensure();
                _items.Add(Key(Path.GetFullPath(zipPath)));
                Save();
            }
        }

        public void Remap(string oldPath, string newPath)
        {
            lock (_gate)
            {
                Ensure();
                var oldKey = Key(oldPath);
                if (!_items.Remove(oldKey) && !(HasLegacyName(oldPath) && _items.Remove(Path.GetFileName(oldPath))))
                {
                    return;
                }

                _items.Add(Key(newPath));
                Save();
            }
        }

        public void Remove(string zipPath)
        {
            lock (_gate)
            {
                Ensure();
                if (_items.Remove(Key(zipPath)))
                {
                    Save();
                }
            }
        }

        private void Ensure()
        {
            var dest = _folder();
            if (string.Equals(_loadedFolder, dest, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _loadedFolder = dest;
            _items.Clear();
            var file = Path.Combine(dest, _fileName);
            if (!File.Exists(file))
            {
                return;
            }

            try
            {
                var loaded = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file));
                if (loaded is null)
                {
                    return;
                }

                foreach (var item in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(item))
                    {
                        _items.Add(item.Trim());
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not read {_fileName}: {ex.Message}");
            }
        }

        private void Save()
        {
            var dest = _loadedFolder ?? _folder();
            Directory.CreateDirectory(dest);
            var file = Path.Combine(dest, _fileName);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(_items.Order(StringComparer.OrdinalIgnoreCase),
                    new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
        }

        // A bare name belongs to the root ZIP when two prospect folders used the same timestamp.
        private bool HasLegacyName(string path) =>
            _items.Contains(Path.GetFileName(path)) &&
            !File.Exists(Path.Combine(_loadedFolder!, Path.GetFileName(path)));

        private string Key(string zipPath) =>
            Path.GetRelativePath(_loadedFolder ?? _folder(), Path.GetFullPath(zipPath));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Temp cleanup is best-effort.
        }
    }
}

public sealed record HistoryZip(
    string Path,
    string Name,
    DateTime Time,
    long Bytes,
    string Prospect,
    bool Dead,
    string ProspectKey,
    SaveSnapshot Stats,
    bool Flagged = false,
    bool Restored = false,
    string Note = "")
{
    public bool AutoProtected { get; init; }
    public string AutoNote { get; init; } = "";
    public bool Protected => Flagged || AutoProtected;
    public DateTime SavedAt
    {
        get
        {
            var parts = System.IO.Path.GetFileNameWithoutExtension(Name).Split('_');
            return parts.Length >= 3 && DateTime.TryParseExact(parts[1] + parts[2], "yyyyMMddHHmmss",
                null, System.Globalization.DateTimeStyles.None, out var stamp) ? stamp : Time;
        }
    }
    public string FullNote => AutoNote.Length == 0 ? Note :
        Note.Length == 0 ? AutoNote : Note + Environment.NewLine + AutoNote;
}

public sealed class RestoreResult
{
    public bool Success { get; init; }
    public string? SafetyFolder { get; init; }
    public string Message { get; init; } = "";
}
