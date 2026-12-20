using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IcarusSaveBackup;

public sealed class BackupResult
{
    public bool Success { get; init; }
    public bool SkippedUnchanged { get; init; }
    public string? ZipPath { get; init; }
    public string Message { get; init; } = "";
    public long Bytes { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
}

public sealed class BackupService
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);
    private readonly ZipMarkSet _restored;
    private AppSettings _settings;
    private string? _pinnedFolder;

    public BackupService(AppSettings settings)
    {
        _settings = settings;
        _restored = new ZipMarkSet(_gate, "restored.json", () => Path.GetFullPath(AppConfig.BackupFolder(_settings)));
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

        MigrateLooseZips();

        return Directory.GetFiles(dest, "IcarusSave_*.zip", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .Select(info =>
            {
                var stats = SaveStats.FromZip(info.FullName);
                var prospect = new ProspectSnapshot(stats.ProspectId, stats.Map, stats.HasDeadPlayer);
                return new HistoryZip(
                    info.FullName,
                    info.Name,
                    info.LastWriteTime,
                    info.Length,
                    prospect.Display,
                    prospect.HasDeadPlayer,
                    prospect.GroupKey,
                    stats,
                    IsPinned(info.FullName),
                    _restored.Contains(info.FullName),
                    ReadNote(info.FullName));
            })
            .ToList();
    }

    public IReadOnlyList<HistoryZip> ListHistoryKeys()
    {
        var dest = AppConfig.BackupFolder(Settings);
        if (!Directory.Exists(dest))
        {
            return [];
        }

        MigrateLooseZips();

        return Directory.GetFiles(dest, "IcarusSave_*.zip", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .Select(info =>
            {
                var prospect = InventoryReader.PeekProspect(info.FullName) ?? "";
                var snapshot = new SaveSnapshot
                {
                    ZipName = info.Name,
                    ProspectId = prospect
                };
                return new HistoryZip(
                    info.FullName,
                    info.Name,
                    info.LastWriteTime,
                    info.Length,
                    prospect,
                    false,
                    prospect,
                    snapshot,
                    IsPinned(info.FullName),
                    _restored.Contains(info.FullName),
                    ReadNote(info.FullName));
            })
            .ToList();
    }

    public int MigrateLooseZips()
    {
        var dest = AppConfig.BackupFolder(Settings);
        if (!Directory.Exists(dest))
        {
            return 0;
        }

        var moved = 0;
        foreach (var path in Directory.GetFiles(dest, "IcarusSave_*.zip"))
        {
            try
            {
                var prospect = ProspectInfo.FromZip(path);
                var dir = Path.Combine(dest, prospect.Slug);
                Directory.CreateDirectory(dir);
                var target = UniqueZipPath(dir, Path.GetFileName(path));
                if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Move(path, target);
                MoveOrDeleteNote(path, target);
                RemapPin(path, target);
                _restored.Remap(path, target);
                InventoryReader.MoveSidecar(path, target);
                moved++;
                AppLog.Info($"Moved {Path.GetFileName(path)} into {prospect.Slug}\\.");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not migrate {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        if (moved > 0)
        {
            AppLog.Info($"Migrated {moved} history zip(s) into prospect folders.");
        }

        return moved;
    }

    private bool IsHistoryZip(string full)
    {
        var dest = Path.GetFullPath(AppConfig.BackupFolder(Settings));
        var destPrefix = dest.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
        return full.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(full).StartsWith("IcarusSave_", StringComparison.OrdinalIgnoreCase) &&
               full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(full);
    }

    public bool DeleteHistory(string zipPath)
    {
        var full = Path.GetFullPath(zipPath);
        lock (_gate)
        {
            if (!IsHistoryZip(full) || IsPinned(full))
            {
                return false;
            }

            File.Delete(full);
            MoveOrDeleteNote(full);
            RemovePin(full);
            _restored.Remove(full);
            InventoryReader.DeleteSidecar(full);
        }

        AppLog.Info($"Deleted history zip {Path.GetFileName(full)}.");
        return true;
    }

    public const int MaxNoteLength = 120;

    private static string NotePath(string zipPath) => zipPath + ".note.txt";

    private static string ReadNote(string zipPath)
    {
        var path = NotePath(zipPath);
        try
        {
            return File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() ?? "" : "";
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
        if (note.Length > MaxNoteLength || note.Contains('\r') || note.Contains('\n'))
        {
            throw new ArgumentException($"Use one line of up to {MaxNoteLength} characters.");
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

    private static void MoveOrDeleteNote(string zipPath, string? target = null)
    {
        var path = NotePath(zipPath);
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            if (target is null)
            {
                File.Delete(path);
            }
            else
            {
                File.Move(path, NotePath(target));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not move or remove note for {Path.GetFileName(zipPath)}: {ex.Message}");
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

            EnsurePinsUnlocked();
            var key = PinKeyUnlocked(full);
            if (flagged)
            {
                _pinned.Add(key);
            }
            else
            {
                _pinned.Remove(key);
                _pinned.Remove(Path.GetFileName(full));
            }

            SavePinsUnlocked();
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

    public int DeleteHistoryForProspect(string prospectKey)
    {
        if (string.IsNullOrWhiteSpace(prospectKey))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var zip in ListHistory())
        {
            if (!string.Equals(zip.ProspectKey, prospectKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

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

    public RestoreResult Restore(string zipPath)
    {
        var settings = Settings;
        AppConfig.Normalize(settings);
        var watch = AppConfig.WatchFolder(settings);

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

            var safetyFolder = CopyIncrementalSafety(watch, settings);
            CycleDirectories(Path.Combine(watch, RestoreSafetyFolderName), RestoreSafetyKeepCount);
            ExtractZipSafely(zipPath, watch);
            try
            {
                RememberLiveHash(watch, settings);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Restored files, but could not refresh the save hash: {ex.Message}");
            }

            _restored.Add(zipPath);
            var message = safetyFolder is null
                ? $"Restored {Path.GetFileName(zipPath)}. No live files were present to copy aside."
                : $"Restored {Path.GetFileName(zipPath)}. Previous live files are in {safetyFolder}";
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
            return new RestoreResult { Message = $"Restore failed: {ex.Message}" };
        }
    }

    public BackupResult Run(string reason)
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

            Directory.CreateDirectory(dest);
            MigrateLooseZips();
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
                var prospect = ProspectInfo.FromFolder(snapshot.Root);
                var hashFiles = FilesForProspect(snapshot.Root, snapshot.Files, prospect);
                var hash = HashFiles(snapshot.Root, hashFiles);
                if (string.Equals(hash, HashFor(prospect.GroupKey), StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.Info($"Skipped unchanged {prospect.GroupKey} save after {reason}.");
                    return Finish(new BackupResult
                    {
                        Success = true,
                        SkippedUnchanged = true,
                        Message = "Save unchanged; no new zip."
                    });
                }

                var prospectDir = Path.Combine(dest, prospect.Slug);
                Directory.CreateDirectory(prospectDir);
                CycleOldestZips(dest, prospectDir, prospect, settings.KeepCount);

                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var zipPath = UniqueZipPath(prospectDir, $"IcarusSave_{stamp}.zip");
                var tempZip = zipPath + ".partial";
                if (File.Exists(tempZip))
                {
                    File.Delete(tempZip);
                }

                ZipFile.CreateFromDirectory(snapshot.Root, tempZip, CompressionLevel.SmallestSize, includeBaseDirectory: false);
                File.Move(tempZip, zipPath, overwrite: false);
                InventoryReader.Capture(zipPath);

                RememberHash(prospect.GroupKey, hash);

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

    private string? CopyIncrementalSafety(string watch, AppSettings settings)
    {
        var files = LiveFiles(watch, settings);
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

        var prospect = ProspectInfo.FromFolder(watch);
        var hashFiles = FilesForProspect(watch, files, prospect);
        RememberHash(prospect.GroupKey, HashFiles(watch, hashFiles));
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
                AppLog.Info("Found legacy last-hash.txt; per-prospect hashes will be written on the next backup.");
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

    private static List<string> FilesForProspect(string root, List<string> files, ProspectSnapshot prospect)
    {
        if (string.IsNullOrWhiteSpace(prospect.Id))
        {
            return files;
        }

        var id = prospect.Id;
        return files.Where(file =>
        {
            if (!IsProspectsPath(root, file))
            {
                return true;
            }

            var name = Path.GetFileName(file);
            return name.StartsWith(id, StringComparison.OrdinalIgnoreCase);
        }).ToList();
    }

    private static bool IsProspectsPath(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part.Equals("Prospects", StringComparison.OrdinalIgnoreCase));
    }

    private static string HashFiles(string root, List<string> files)
    {
        using var sha = SHA256.Create();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            sha.TransformBlock(Encoding.UTF8.GetBytes(relative), 0, relative.Length, null, 0);
            sha.TransformBlock([0], 0, 1, null, 0);
            var bytes = File.ReadAllBytes(file);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    private static void ExtractZipSafely(string zipPath, string watch)
    {
        var watchFull = Path.GetFullPath(watch).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }

            var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Any(part => part is "." or "..") ||
                parts.Any(part => part.Equals(RestoreSafetyFolderName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var destination = Path.GetFullPath(Path.Combine(watch, relative));
            if (!destination.StartsWith(watchFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Zip entry is outside the save folder: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name) || relative.EndsWith(Path.DirectorySeparatorChar))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            ExtractEntryWithRetry(entry, destination);
        }
    }

    private static void ExtractEntryWithRetry(ZipArchiveEntry entry, string destination)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(300);
            }
        }

        throw new IOException($"Could not write '{destination}' while Icarus still had it open.", last);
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
        var path = Path.Combine(dest, name);
        if (!File.Exists(path))
        {
            return path;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        for (var i = 2; i < 100; i++)
        {
            path = Path.Combine(dest, $"{stem}_{i}.zip");
            if (!File.Exists(path))
            {
                return path;
            }
        }

        return Path.Combine(dest, $"{stem}_{Guid.NewGuid():N}.zip");
    }

    private void CycleOldestZips(string dest, string prospectDir, ProspectSnapshot prospect, int keepCount)
    {
        var zips = new List<FileInfo>();
        if (Directory.Exists(prospectDir))
        {
            zips.AddRange(Directory.GetFiles(prospectDir, "IcarusSave_*.zip").Select(path => new FileInfo(path)));
        }

        if (Directory.Exists(dest))
        {
            foreach (var path in Directory.GetFiles(dest, "IcarusSave_*.zip"))
            {
                try
                {
                    if (ProspectInfo.FromZip(path).SameGroup(prospect))
                    {
                        zips.Add(new FileInfo(path));
                    }
                }
                catch
                {
                    // Leave unclassified loose zips alone.
                }
            }
        }

        var rotating = zips
            .DistinctBy(info => info.FullName, StringComparer.OrdinalIgnoreCase)
            .Where(info => !IsPinned(info.FullName))
            .OrderBy(info => info.LastWriteTimeUtc)
            .ToList();

        var room = Math.Max(0, keepCount - 1);
        while (rotating.Count > room)
        {
            var oldest = rotating[0];
            rotating.RemoveAt(0);
            try
            {
                if (DeleteHistory(oldest.FullName))
                {
                    AppLog.Info($"Cycled out oldest {prospect.GroupKey} backup {oldest.Name}.");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not delete old backup {oldest.Name}: {ex.Message}");
            }
        }
    }

    private bool IsPinned(string zipPath)
    {
        lock (_gate)
        {
            EnsurePinsUnlocked();
            var full = Path.GetFullPath(zipPath);
            return _pinned.Contains(PinKeyUnlocked(full)) ||
                   _pinned.Contains(Path.GetFileName(full));
        }
    }

    private void RemapPin(string oldPath, string newPath)
    {
        lock (_gate)
        {
            EnsurePinsUnlocked();
            var oldKey = PinKeyUnlocked(oldPath);
            var oldName = Path.GetFileName(oldPath);
            if (!_pinned.Remove(oldKey) && !_pinned.Remove(oldName))
            {
                return;
            }

            _pinned.Add(PinKeyUnlocked(newPath));
            SavePinsUnlocked();
        }
    }

    private void RemovePin(string zipPath)
    {
        lock (_gate)
        {
            EnsurePinsUnlocked();
            if (_pinned.Remove(PinKeyUnlocked(zipPath)) || _pinned.Remove(Path.GetFileName(zipPath)))
            {
                SavePinsUnlocked();
            }
        }
    }

    private void EnsurePinsUnlocked()
    {
        var dest = Path.GetFullPath(AppConfig.BackupFolder(_settings));
        if (string.Equals(_pinnedFolder, dest, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _pinnedFolder = dest;
        _pinned.Clear();
        var file = Path.Combine(dest, "pinned.json");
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
                    _pinned.Add(item.Trim());
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not read flagged backups: {ex.Message}");
        }
    }

    private void SavePinsUnlocked()
    {
        var dest = _pinnedFolder ?? Path.GetFullPath(AppConfig.BackupFolder(_settings));
        Directory.CreateDirectory(dest);
        File.WriteAllText(
            Path.Combine(dest, "pinned.json"),
            JsonSerializer.Serialize(
                _pinned.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToList(),
                new JsonSerializerOptions { WriteIndented = true }));
    }

    private string PinKeyUnlocked(string zipPath)
    {
        var dest = _pinnedFolder ?? Path.GetFullPath(AppConfig.BackupFolder(_settings));
        return Path.GetRelativePath(dest, Path.GetFullPath(zipPath));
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
                return _items.Contains(Key(full)) || _items.Contains(Path.GetFileName(full));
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
                var oldName = Path.GetFileName(oldPath);
                if (!_items.Remove(oldKey) && !_items.Remove(oldName))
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
                if (_items.Remove(Key(zipPath)) || _items.Remove(Path.GetFileName(zipPath)))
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
            File.WriteAllText(
                Path.Combine(dest, _fileName),
                JsonSerializer.Serialize(
                    _items.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToList(),
                    new JsonSerializerOptions { WriteIndented = true }));
        }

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
    string Note = "");

public sealed class RestoreResult
{
    public bool Success { get; init; }
    public string? SafetyFolder { get; init; }
    public string Message { get; init; } = "";
}
