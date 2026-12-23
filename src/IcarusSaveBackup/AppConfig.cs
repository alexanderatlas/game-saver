using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace IcarusSaveBackup;

public enum MapPosition { Bottom, Top, Right }

public sealed class AppSettings
{
    public string WatchFolder { get; set; } = @"%LOCALAPPDATA%\Icarus\Saved\PlayerData";
    public string BackupFolder { get; set; } = DefaultBackupFolder();
    public int DebounceSeconds { get; set; } = 10;
    public int KeepCount { get; set; } = 80;
    public bool IncludeGameBackups { get; set; }
    public bool StartWithWindows { get; set; } = true;
    public bool BackupOnStart { get; set; } = true;
    public bool UseSqlite { get; set; } = true;
    public bool BackupDatabaseDaily { get; set; } = true;
    public int DatabaseCopies { get; set; } = 7;
    public bool ProtectDeath { get; set; } = true;
    public bool ProtectMountLoss { get; set; } = true;
    public bool ProtectInventoryLoss { get; set; } = true;
    public bool ProtectBuildingLoss { get; set; }
    public int LossPercent { get; set; } = 30;
    public bool ProtectFirstProspect { get; set; } = true;
    public bool ProtectSessionStart { get; set; }
    public bool ProtectSessionEnd { get; set; } = true;
    public bool ProtectLevelUp { get; set; }
    public int AutoProtectCount { get; set; } = 20;
    public int AutoProtectDays { get; set; } = 30;
    public bool HoldBackups { get; set; }
    public bool ShowAutosaveOverlay { get; set; } = true;
    public int ManageWidth { get; set; }
    public int ManageHeight { get; set; }
    public bool ManageMaximized { get; set; }
    public int ManageSplitter { get; set; }
    public int ManageRightMapSplitter { get; set; }
    public MapPosition ManageMapPosition { get; set; } = MapPosition.Bottom;
    public bool ShowLossMap { get; set; } = true;
    public bool? LossTools { get; set; }
    public bool? LossWeapons { get; set; }
    public bool? LossAlterations { get; set; }
    public bool? LossAttachments { get; set; }
    public bool? LossAmmo { get; set; }
    public bool? LossOther { get; set; }
    public List<string>? LossCategories { get; set; }
    public bool? LossPlayer { get; set; }
    public bool? LossMount { get; set; }
    public bool? LossBase { get; set; }

    internal AppSettings Copy()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.LossCategories = LossCategories?.ToList();
        return copy;
    }

    public static string DefaultBackupFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IcarusSaveHistory");
}

public static class AppPaths
{
    public static string AppDataFolder { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IcarusSaveBackup");

    public static string SettingsFile => Path.Combine(AppDataFolder, "settings.json");
    public static string DatabaseFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IcarusSaveBackup", "icarus.db");
    public static string LogFile => Path.Combine(AppDataFolder, "backup.log");
    public static string LastHashFile => Path.Combine(AppDataFolder, "last-hash.txt");
    public static string LastHashesFile => Path.Combine(AppDataFolder, "last-hashes.json");
    public static string ItemKindsFile => Path.Combine(AppDataFolder, "item-kinds.json");
    public static string ItemKindsWikiStampFile => Path.Combine(AppDataFolder, "item-kinds-wiki.txt");
    public static string ItemHistoryFile => Path.Combine(AppDataFolder, "item-history.jsonl");
    public static string ItemHistoryStateFile => Path.Combine(AppDataFolder, "item-history-state.json");
    public static string ItemIconsFolder => Path.Combine(AppDataFolder, "item-icons");

    public static string Expand(string path)
    {
        return Environment.ExpandEnvironmentVariables(path.Trim());
    }
}

public static class AppConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public const string RunValueName = "IcarusSaveBackup";

    public static AppSettings Load()
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        if (!File.Exists(AppPaths.SettingsFile))
        {
            var created = new AppSettings();
            Save(created);
            return created;
        }

        try
        {
            var json = File.ReadAllText(AppPaths.SettingsFile);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            if (IsLegacyDocumentsPath(loaded.BackupFolder))
            {
                loaded.BackupFolder = AppSettings.DefaultBackupFolder();
                Save(loaded);
            }

            return loaded;
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not read settings; using defaults.", ex);
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.AppDataFolder);
        Normalize(settings);
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
    }

    public static void Normalize(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.WatchFolder))
        {
            settings.WatchFolder = @"%LOCALAPPDATA%\Icarus\Saved\PlayerData";
        }

        if (string.IsNullOrWhiteSpace(settings.BackupFolder))
        {
            settings.BackupFolder = AppSettings.DefaultBackupFolder();
        }

        settings.DebounceSeconds = Math.Clamp(settings.DebounceSeconds, 2, 120);
        settings.KeepCount = Math.Clamp(settings.KeepCount, 1, 5000);
        settings.DatabaseCopies = Math.Clamp(settings.DatabaseCopies, 1, 365);
        settings.LossPercent = Math.Clamp(settings.LossPercent, 1, 100);
        settings.AutoProtectCount = Math.Clamp(settings.AutoProtectCount, 1, 5000);
        settings.AutoProtectDays = Math.Clamp(settings.AutoProtectDays, 1, 3650);
        if (settings.ManageWidth > 0)
        {
            settings.ManageWidth = Math.Clamp(settings.ManageWidth, 1100, 8000);
        }

        if (settings.ManageHeight > 0)
        {
            settings.ManageHeight = Math.Clamp(settings.ManageHeight, 520, 8000);
        }

        settings.ManageSplitter = Math.Max(0, settings.ManageSplitter);
        settings.ManageRightMapSplitter = Math.Max(0, settings.ManageRightMapSplitter);
        if (!Enum.IsDefined(settings.ManageMapPosition))
        {
            settings.ManageMapPosition = MapPosition.Bottom;
        }

        settings.LossTools ??= true;
        settings.LossWeapons ??= true;
        settings.LossAlterations ??= false;
        settings.LossAttachments ??= false;
        settings.LossAmmo ??= false;
        settings.LossOther ??= false;
        settings.LossPlayer ??= true;
        settings.LossMount ??= true;
        settings.LossBase ??= true;
        settings.LossCategories = NormalizeLossCategories(settings.LossCategories, settings);
    }

    private static List<string> NormalizeLossCategories(List<string>? current, AppSettings settings)
    {
        if (current is not null)
        {
            return current
                .Where(name => ItemCategory.All.Contains(name, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var migrated = new List<string>();
        if (settings.LossTools is not false)
        {
            migrated.Add(ItemCategory.Tool);
        }

        if (settings.LossWeapons is not false)
        {
            migrated.Add(ItemCategory.Weapon);
        }

        if (settings.LossAlterations is true)
        {
            migrated.Add(ItemCategory.Alteration);
        }

        if (settings.LossAttachments is true)
        {
            migrated.Add(ItemCategory.Attachment);
        }

        if (settings.LossAmmo is true)
        {
            migrated.Add(ItemCategory.Ammo);
        }

        if (settings.LossOther is true)
        {
            migrated.Add(ItemCategory.Other);
        }

        return migrated.Count > 0 ? migrated : [.. ItemCategory.DefaultLossCategories];
    }

    private static bool IsLegacyDocumentsPath(string path) =>
        path.Contains(@"%USERPROFILE%\Documents\IcarusSaveHistory", StringComparison.OrdinalIgnoreCase);

    public static string WatchFolder(AppSettings settings) => AppPaths.Expand(settings.WatchFolder);
    public static string BackupFolder(AppSettings settings) => AppPaths.Expand(settings.BackupFolder);

    public static void ApplyStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\"");
        }
        else if (key.GetValue(RunValueName) is not null)
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    public static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
        return key?.GetValue(RunValueName) is string;
    }
}
