namespace IcarusSaveBackup;

public static class SaveFilter
{
    private static readonly HashSet<string> IgnoredNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam_autocloud.vdf"
    };

    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Logs", "Crashes", "Config", "CrashReportClient", "ExtraData", "SaveGames",
        BackupService.RestoreSafetyFolderName
    };

    public static bool IsTriggerFile(string path, AppSettings settings)
    {
        return IsIncluded(path, settings, forTrigger: true);
    }

    public static bool IsBackupFile(string path, AppSettings settings)
    {
        return IsIncluded(path, settings, forTrigger: false);
    }

    private static bool IsIncluded(string path, AppSettings settings, bool forTrigger)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name) || IgnoredNames.Contains(name))
        {
            return false;
        }

        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("~", StringComparison.Ordinal) ||
            name.StartsWith("~$"))
        {
            return false;
        }

        if (HasIgnoredFolder(path))
        {
            return false;
        }

        // A manually unpacked ZIP can leave its metadata in the root of PlayerData.
        if (path.Contains(BackupHashes.FolderName, StringComparison.OrdinalIgnoreCase) &&
            BackupHashes.IsMetadataPath(Path.IsPathRooted(path)
                ? Path.GetRelativePath(AppConfig.WatchFolder(settings), path) : path))
            return false;

        var isGameBackup = name.Contains(".backup", StringComparison.OrdinalIgnoreCase) ||
                           name.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ||
                           name.EndsWith(".org", StringComparison.OrdinalIgnoreCase);

        if (isGameBackup)
        {
            return settings.IncludeGameBackups && !forTrigger;
        }

        var ext = Path.GetExtension(name);
        return ext.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".dat", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".fog", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasIgnoredFolder(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(IgnoredFolders.Contains);
    }
}
