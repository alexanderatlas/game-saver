using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;

namespace IcarusSaveBackup;

internal static class DatabaseBackup
{
    private static readonly object Gate = new();
    private const string DailyFormat = "'icarus-'yyyy-MM-dd'.db'";
    private const string ManualFormat = "'icarus-manual-'yyyyMMdd-HHmmss-fffffff'.db'";
    private const string EntryName = "icarus.db";

    internal static void RunDaily(AppSettings settings)
    {
        if (!SqliteIndex.Enabled || settings.HoldBackups || !settings.BackupDatabaseDaily) return;
        try { Create(settings, manual: false); }
        catch (Exception ex) { AppLog.Warn($"Daily database backup failed: {ex.Message}"); }
    }

    internal static string Create(AppSettings settings, bool manual)
    {
        lock (Gate)
        {
            var folder = Path.Combine(AppConfig.BackupFolder(settings), "DatabaseBackups");
            Directory.CreateDirectory(folder);
            CompressLegacyBackups(folder);
            var now = DateTime.Now;
            var name = now.ToString(manual ? ManualFormat : DailyFormat, CultureInfo.InvariantCulture);
            var path = Path.Combine(folder, name + ".zip");
            if (!manual && File.Exists(path)) return path;

            // The live database may have uncheckpointed rows. Use SQLite's online
            // backup API and publish only after the closed copy passes verification.
            var temp = Path.Combine(Path.GetTempPath(), $"icarus-{Guid.NewGuid():N}.tmp");
            try
            {
                SqliteIndex.BackupTo(temp);
                CompressVerifiedCopy(temp, path);
            }
            finally
            {
                File.Delete(temp);
            }
            AppLog.Info($"Verified database backup: {path}");
            if (!manual)
            {
                var previous = Directory.EnumerateFiles(folder, "icarus-*.db.zip")
                    .Where(file => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), DailyFormat,
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date < now.Date)
                    .OrderDescending(StringComparer.Ordinal)
                    .Skip(Math.Max(0, settings.DatabaseCopies - 1));
                foreach (var old in previous) File.Delete(old);
            }
            return path;
        }
    }

    private static void CompressLegacyBackups(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "icarus-*.db"))
        {
            if (!DateTime.TryParseExact(Path.GetFileName(file), [DailyFormat, ManualFormat],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                File.Exists(file + "-wal") || File.Exists(file + "-shm") || File.Exists(file + "-journal")) continue;

            try
            {
                SqliteIndex.VerifyBackup(file);
                var archive = file + ".zip";
                // An older watcher can recreate today's plain copy after conversion.
                // Only remove a duplicate if the existing ZIP contains the exact same bytes.
                if (File.Exists(archive))
                {
                    using var input = File.OpenRead(file);
                    VerifyArchive(input, archive);
                }
                else
                {
                    CompressVerifiedCopy(file, archive);
                }
                File.Delete(file);
                AppLog.Info($"Compressed existing database backup: {file}.zip");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not compress database backup {file}: {ex.Message}");
            }
        }
    }

    private static void CompressVerifiedCopy(string source, string destination)
    {
        // Keep the partial ZIP beside its destination for an atomic rename, even
        // when the SQLite snapshot and the backup folder are on different drives.
        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using var input = File.OpenRead(source);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            using (var output = zip.CreateEntry(EntryName, CompressionLevel.SmallestSize).Open())
                input.CopyTo(output);

            VerifyArchive(input, temp);
            File.Move(temp, destination);
        }
        finally { File.Delete(temp); }
    }

    private static void VerifyArchive(FileStream input, string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        var entry = zip.GetEntry(EntryName);
        if (zip.Entries.Count != 1 || entry == null || entry.Length != input.Length)
            throw new InvalidDataException("Expected a single complete icarus.db in the ZIP.");
        input.Position = 0;
        using var extracted = entry.Open();
        if (!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(extracted)))
            throw new InvalidDataException("Database ZIP verification failed.");
    }
}
