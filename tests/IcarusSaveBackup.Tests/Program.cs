using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using IcarusSaveBackup;
using Microsoft.Data.Sqlite;

internal static class Program
{
    private static void Check(bool pass, string what)
    {
        if (!pass) throw new InvalidOperationException(what);
        Console.WriteLine($"PASS {what}");
    }

    [STAThread]
    private static void Main()
    {
        try
        {
            Application.SetHighDpiMode(Environment.GetCommandLineArgs().Contains("--unscaled")
                ? HighDpiMode.DpiUnaware : HighDpiMode.PerMonitorV2);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => Fail(e.Exception);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            RunTests();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private static void Fail(Exception ex)
    {
        Console.Error.WriteLine($"IcarusSaveBackup.Tests failed: {ex}");
        Environment.ExitCode = 1;
    }

    private static void RunTests()
    {
        var root = Directory.CreateTempSubdirectory("IcarusTests-");
        try
        {
            AppPaths.AppDataFolder = root.CreateSubdirectory("Settings").FullName;
            var settings = new AppSettings
            {
                WatchFolder = root.CreateSubdirectory("PlayerData").FullName,
                BackupFolder = root.CreateSubdirectory("History").FullName,
                KeepCount = 1, ProtectFirstProspect = false, ProtectLevelUp = true,
                ProtectSessionStart = true, DatabaseCopies = 2
            };
            AppConfig.Save(settings);
            settings = AppConfig.Load();
            Check(settings.ProtectSessionStart && !settings.ProtectFirstProspect && settings.DatabaseCopies == 2,
                "settings round trip");
            TestSettings(settings);
            TestEvents(settings);
            TestCounts(settings);
            TestSelectiveRestore(root.CreateSubdirectory("Restore"));
            TestHashes(root.CreateSubdirectory("Hashes"));
            TestSharedHistory(root.CreateSubdirectory("Shared"));
            TestDatabase(settings, Path.Combine(root.FullName, "source.db"));
        }
        finally { root.Delete(true); }
    }

    private static void TestEvents(AppSettings settings)
    {
        var backup = new BackupService(settings);
        var folder = Directory.CreateDirectory(Path.Combine(settings.WatchFolder, "Account"));
        var worlds = folder.CreateSubdirectory("Prospects");
        void Json(string name, object data) =>
            File.WriteAllText(Path.Combine(folder.FullName, name + ".json"), JsonSerializer.Serialize(data));
        string Save(bool dead, int level, bool mount, bool session = false, string prospect = "Olympus")
        {
            Json("Characters", new { CharacterName = "Ana", IsDead = dead, LastProspectId = prospect });
            Json("AssociatedProspects", new { AssociatedProspect = new { ProspectID = prospect } });
            Json("Accolades", new { PlayerTrackers = new Dictionary<string, int> { ["RowName=\"LevelReached\""] = level } });
            Json("MetaInventory", new { Items = new[] { new { ItemStaticData = new { RowName = "Iron_Ore" } } } });
            File.WriteAllText(Path.Combine(worlds.FullName, prospect + ".json"), World(mount));
            var result = backup.Run("test", session, false);
            return result.ZipPath ?? throw new InvalidOperationException(result.Message);
        }
        HistoryZip Get(string path) => backup.ListHistory().Single(z => z.Path == path);

        var alive = Save(false, 10, true);
        var note = new string('x', 490) + "\r\nMy notes";
        backup.SetNote(alive, note);
        var dead = Save(true, 10, false);
        var prior = Get(alive);
        Check(prior.AutoProtected && !prior.Flagged && !Get(dead).Protected && prior.FullNote.Contains("death: Ana") &&
              prior.FullNote.Contains("mount disappearance") && prior.Note == note, "preserve before rotation and retain 500-character note");
        Check(!backup.DeleteHistory(alive), "automatic protection blocks deletion");
        backup.SetNote(alive, "");
        Check(Get(alive).FullNote.Contains("death") && Get(alive).AutoProtected, "reasons survive manual note deletion");
        backup.SetFlagged(alive, true);
        var level = Save(false, 11, false, true);
        Check(Get(level).FullNote.Contains("Level reached: 11") && Get(level).FullNote.Contains("First save"),
            "level gain and first session save");
        var exit = backup.Run("exit", false, true);
        Check(exit.SkippedUnchanged && exit.ProtectionChanged && Get(level).AutoNote.Contains("Last save"),
            "game exit protects the last ZIP without duplicating it");

        settings.ProtectFirstProspect = true;
        var other = Save(true, 12, false, prospect: "Styx");
        Check(Get(other).AutoNote.Contains("First backup") && Get(level).AutoNote.Contains("death") &&
              Get(other).Stats.Groups.Select(g => g.Prospect).SequenceEqual([null, "Olympus", "Styx"]),
            "shared character protection across worlds and separate prospect files");
        TestFilters(backup.ListHistory(), prior);
        TestForms(settings, backup, prior);
        settings.AutoProtectCount = 1;
        var newest = Save(false, 13, false);
        Check(!Get(alive).AutoProtected && Get(alive).Flagged && Get(newest).AutoProtected,
            "automatic count limit leaves manual flags intact");
        backup.ReleaseProtection(newest);
        Check(!Get(newest).Protected && Get(newest).FullNote.Contains("Previously"), "manual release retains reason");
        var record = other + ".auto.json";
        File.WriteAllText(record, JsonSerializer.Serialize(new { ProtectedUtc = DateTime.UtcNow.AddDays(-31), Reasons = new[] { "First" } }));
        Check(!Get(other).Protected, "time expiry");
        backup.DeleteAllHistory();
        Check(File.Exists(alive) && !File.Exists(other) && !File.Exists(record), "bulk deletion respects flags and cleans metadata");
    }

    private static string World(bool mount)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Fastest, true))
        using (var writer = new BinaryWriter(z))
        {
            void Name(string value)
            {
                writer.Write(value.Length + 1);
                writer.Write(Encoding.ASCII.GetBytes(value + "\0"));
            }
            void Actor(string type)
            {
                Name("ActorClassName");
                Name("NameProperty");
                writer.Write(new byte[9]);
                Name(type);
            }
            Actor("BP_PlayerCharacter_C");
            if (mount) Actor("BP_Mount_Moa_C");
        }
        return JsonSerializer.Serialize(new { ProspectBlob = new { BinaryBlob = output.ToArray() } });
    }

    private static void TestCounts(AppSettings settings)
    {
        var before = new WorldCounts("Olympus") { Items = 100, Pieces = 20 };
        var after = new WorldCounts("Olympus") { Items = 70, Pieces = 14 };
        Check(before.Losses(after, settings).Count() == 1, "30% loss threshold and building rule disabled");
        settings.ProtectBuildingLoss = true;
        Check(before.Losses(after, settings).Count() == 2, "building and inventory loss");
        after.Items = 71;
        after.Pieces = null;
        Check(!before.Losses(after, settings).Any() && !before.Losses(new WorldCounts("Olympus"), settings).Any(),
            "below threshold or unreadable world does not trigger protection");
    }

    private static IEnumerable<Control> Children(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Children(c).Prepend(c));

    private static void TestSelectiveRestore(DirectoryInfo root)
    {
        var settings = new AppSettings
        {
            WatchFolder = root.CreateSubdirectory("Live").FullName,
            BackupFolder = root.CreateSubdirectory("History").FullName
        };
        var backup = new BackupService(settings);
        const string first = "Account/Prospects/Home.json";
        const string chain = first + ".backup_1";
        const string second = "Account/Prospects/Home #2.json";
        string[] shared = ["Account/Characters.json", "Account/Profile.json", "Account/AssociatedProspects_Slot_0.json",
            "Account/Loadout/Loadouts.json", "Account/MapData/Terrain_019.fog", "Account/flags_1.dat"];
        string[] all = [first, chain, second, .. shared];
        string Live(string file) => Path.Combine(settings.WatchFolder, file);
        string Read(string file) => File.ReadAllText(Live(file));
        void Reset()
        {
            foreach (var file in all)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Live(file))!);
                File.WriteAllText(Live(file), "live");
            }
        }
        string Archive(string name, params string[] files)
        {
            var path = Path.Combine(settings.BackupFolder, $"IcarusSave_{name}.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var file in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open());
                writer.Write("saved");
            }
            return path;
        }

        Reset();
        var path = Archive("20260101_123456", [.. all, "Account/_IcarusSaveBackup/Old.json", "Account/Logs/log.json"]);
        var groups = RestorePlan.Preview(path);
        var home = groups.Single(g => g.Label.EndsWith("Home"));
        var other = groups.Single(g => g.Label.EndsWith("Home #2"));
        var user = groups.Single(g => g.IsUserData);
        Check(groups.Count == 3 && home.Files.Count == 2 && other.Files.Count == 1 &&
            user.Files.Count == shared.Length, "separate same-prefix prospects, game backup chains and shared user data");
        var single = Archive("single", first, shared[0]);
        var blocked = Archive("blocked", first, "Account/Blocked/Profile.json");
        var history = backup.ListHistory().Single(z => z.Path == path);
        using (var child = new RestoreOptionsForm(history, history.Stats.Groups.Single(group => group.Prospect == "Home")))
            Check(child.SelectedGroups.Single().Prospect == "Home", "a child preselects only its own files");
        using (var dialog = new RestoreOptionsForm(history, null) { Opacity = 0 })
        {
            dialog.Show();
            var choices = Children(dialog).OfType<CheckedListBox>().Single();
            var files = Children(dialog).OfType<ListBox>().Single(box => box is not CheckedListBox);
            var review = (Button)dialog.AcceptButton!;
            Check(review.Enabled && dialog.SelectedGroups.Count == 3 && files.Items.Count == all.Length,
                "the backup root preselects every group");
            Children(dialog).OfType<Button>().Single(b => b.Text == "Clear").PerformClick();
            choices.SetItemChecked(choices.Items.IndexOf(history.Stats.Groups.Single(g => g.Prospect == "Home #2")), true);
            Check(review.Enabled && dialog.SelectedGroups.Single().Prospect == "Home #2" &&
                files.Items.Cast<string>().Single() == second.Replace('/', '\\'), "preview lists only the chosen prospect");
            Children(dialog).OfType<Button>().Single(b => b.Text == "Select all").PerformClick();
            Check(dialog.SelectedGroups.Count == 3 && files.Items.Count == all.Length &&
                Children(dialog).OfType<Label>().Any(l => l.Text.Contains("associations")),
                "select all previews every save file and warns about shared data");
            dialog.Size = dialog.MinimumSize;
            dialog.PerformLayout();
            Check(choices.ClientSize.Height >= choices.ItemHeight * 3 && files.ClientSize.Height >= files.ItemHeight &&
                dialog.RectangleToScreen(dialog.ClientRectangle).Contains(review.RectangleToScreen(review.ClientRectangle)),
                $"restore choices and review fit at minimum size at {dialog.DeviceDpi} DPI");
            Children(dialog).OfType<Button>().Single(b => b.Text == "Clear").PerformClick();
            Check(!review.Enabled && files.Items.Count == 0, "clear disables restore");
            dialog.Close();
        }

        Check(RestorePlan.Preview(single).Count == 2 && RestorePlan.Preview(Archive("user", shared)).Single().IsUserData &&
            !RestorePlan.Preview(Archive("world", second)).Single().IsUserData, "only offer groups present in the ZIP");
        Check(!backup.Restore(path, []).Success && !backup.Restore(single, [other]).Success &&
            !Directory.Exists(Live(BackupService.RestoreSafetyFolderName)) && all.All(f => Read(f) == "live"),
            "empty and stale selections fail before making a safety copy");
        var unsafeZip = Archive("unsafe", first, "../escape.json");
        Check(!backup.Restore(unsafeZip).Success && !File.Exists(Path.Combine(root.FullName, "escape.json")) &&
            Read(first) == "live", "invalid archive paths rejected before overwriting any files");
        File.WriteAllText(Live("Account/Blocked"), "file in place of a directory");
        Check(backup.Restore(blocked) is { Success: false, SafetyFolder: not null } && Read(first) == "live" &&
            !Directory.EnumerateFiles(settings.WatchFolder, "*.tmp", SearchOption.AllDirectories).Any(),
            "failure while staging a later file leaves earlier files unchanged and removes temporary files");

        var result = backup.Restore(path, [home]);
        Check(result.Success && Read(first) == "saved" && Read(chain) == "saved" && Read(second) == "live" &&
            shared.All(f => Read(f) == "live"), "restore one world only");
        Check(result.SafetyFolder != null && all.All(f => File.ReadAllText(Path.Combine(result.SafetyFolder, f)) == "live") &&
            backup.ListHistory().Single(z => z.Path == path).Restored, "complete safety copy and restored history mark");
        Reset();
        Check(backup.Restore(path, [user]).Success && shared.All(f => Read(f) == "saved") &&
            Read(first) == "live" && Read(chain) == "live" && Read(second) == "live", "restore only shared user data");
        Reset();
        Check(backup.Restore(path, [other, user]).Success && shared.All(f => Read(f) == "saved") &&
            Read(second) == "saved" && Read(first) == "live" && Read(chain) == "live", "combine user data and one world");
        Reset();
        Check(backup.Restore(path, [home, other]).Success && Read(first) == "saved" && Read(second) == "saved" &&
            shared.All(f => Read(f) == "live"), "restore both worlds without user data");
        Reset();
        Check(backup.Restore(single).Success && Read(first) == "saved" && Read(second) == "live" &&
            Read(shared[0]) == "saved", "full restore keeps worlds absent from an older ZIP");
        Reset();
        Check(backup.Restore(path, groups).Success && all.All(f => Read(f) == "saved") &&
            !File.Exists(Live("Account/_IcarusSaveBackup/Old.json")) && !File.Exists(Live("Account/Logs/log.json")),
            "restore all save groups without ignored files");
        var accounts = Archive("accounts", first, shared[0], @"Other\Prospects\Home.json", @"Other\Characters.json");
        var choicesByAccount = RestorePlan.Preview(accounts);
        Check(choicesByAccount.Count == 4 && choicesByAccount.Select(g => g.Label).Distinct().Count() == 4 &&
            choicesByAccount.All(g => g.Files.Count == 1), "distinguish identical world names and user data across accounts");
    }

    private static void TestHashes(DirectoryInfo root)
    {
        var settings = new AppSettings
        {
            WatchFolder = root.CreateSubdirectory("Live").FullName,
            BackupFolder = root.CreateSubdirectory("History").FullName,
            ProtectFirstProspect = false, KeepCount = 1
        };
        var backup = new BackupService(settings);
        const string a = "Account/Prospects/A.json";
        const string b = "Account/Prospects/B.json";
        const string profile = "Account/Profile.json";
        const string map = "Account/MapData/Terrain_019.fog";
        string[] files = [a, b, profile, map];
        string Live(string path) => Path.Combine(settings.WatchFolder, path);
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Live(file))!);
            File.WriteAllText(Live(file), "{}");
        }

        var first = backup.Run("test checksums");
        var path = first.ZipPath ?? throw new Exception(first.Message);
        const string hashes = "Hashes/manifest.sha256.json";
        string ReadRecord()
        {
            using var zip = ZipFile.OpenRead(path);
            using var reader = new StreamReader(zip.GetEntry(hashes)!.Open());
            return reader.ReadToEnd();
        }
        var original = ReadRecord();
        var manifest = JsonSerializer.Deserialize<BackupHashes>(original)!;
        var sha = Convert.ToHexString(SHA256.HashData("{}"u8));
        Check(manifest.Source == "BeforeBackup" && manifest.Groups.Length == 3 &&
            manifest.Groups.Single(g => g.Name == "User data").Files.Length == 2 &&
            manifest.Groups.All(g => g.Sha256.Length == 64) && manifest.Groups.Select(g => g.Sha256).Distinct().Count() == 3 &&
            manifest.Groups.SelectMany(g => g.Files).All(f => f.Sha256 == sha),
            "new ZIP has independent SHA-256 hashes per world, shared data and individual file");
        using (var zip = ZipFile.OpenRead(path))
            Check(zip.Entries.Count == files.Length + 1 && files.All(file => zip.GetEntry(file) != null) &&
                !Directory.Exists(Path.Combine(settings.BackupFolder, "Hashes")) &&
                Directory.GetFiles(settings.WatchFolder, "*", SearchOption.AllDirectories).Length == files.Length,
                "the ZIP carries its own hash record without writing it to PlayerData or external storage");
        Check(backup.Run("repeat").SkippedUnchanged && ReadRecord() == original,
            "unchanged save leaves the original hash record untouched");

        var groups = RestorePlan.Preview(path);
        var worldA = groups.Single(g => g.Prospect == "A");
        var worldB = groups.Single(g => g.Prospect == "B");
        var user = groups.Single(g => g.IsUserData);
        var verification = BackupHashes.VerifyZip(path, worldA);
        Check(verification.Contains(hashes) && verification.Contains(manifest.Groups.Single(g => g.Name == worldA.Label).Sha256) &&
            !verification.Contains(manifest.Groups.Single(g => g.Name == worldB.Label).Sha256) &&
            manifest.Groups.All(g => BackupHashes.VerifyZip(path).Contains(g.Sha256)),
            "manual SHA-256 verification reports only selected checksums or the full backup");

        var imported = settings.Copy();
        imported.WatchFolder = root.CreateSubdirectory("ImportedLive").FullName;
        imported.BackupFolder = root.CreateSubdirectory("ImportedHistory").FullName;
        var copy = Path.Combine(imported.BackupFolder, "IcarusSave_renamed.zip");
        File.Copy(path, copy);
        var portable = new BackupService(imported);
        var importedGroups = portable.ListHistory().Single().Stats.Groups;
        Check(BackupHashes.VerifyZip(copy).Contains("Recorded before compression") &&
            importedGroups.SelectMany(g => g.Files).Count() == files.Length && !File.Exists(BackupHashes.PathFor(copy)),
            "a renamed ZIP keeps the original hash record when imported into a fresh history");
        Check(portable.Restore(copy).Success &&
            files.All(file => File.ReadAllText(Path.Combine(imported.WatchFolder, file)) == "{}") &&
            !Directory.Exists(Path.Combine(imported.WatchFolder, "Hashes")),
            "a copied ZIP alone restores all game files without extracting hash metadata");
        var otherHistory = imported.Copy();
        otherHistory.BackupFolder = root.CreateSubdirectory("Comparison").FullName;
        File.Copy(copy, Path.Combine(otherHistory.BackupFolder, Path.GetFileName(copy)));
        Check(new BackupService(otherHistory).Run("compare imported ZIP").SkippedUnchanged,
            "the embedded manifest does not change duplicate detection");

        var legacy = settings.Copy();
        legacy.BackupFolder = root.CreateSubdirectory("Legacy").FullName;
        var locked = Path.Combine(legacy.BackupFolder, "IcarusSave_locked.zip");
        var recorded = Path.Combine(legacy.BackupFolder, "IcarusSave_recorded.zip");
        ZipFile.CreateFromDirectory(settings.WatchFolder, locked);
        File.Copy(locked, recorded);
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            new BackupService(legacy).ConsolidateHistory();
        File.Delete(BackupHashes.PathFor(recorded));
        new BackupService(legacy).ConsolidateHistory();
        Check(!File.Exists(BackupHashes.PathFor(recorded)) && BackupHashes.VerifyZip(locked).Contains("existing ZIP") &&
            BackupHashes.VerifyZip(locked).Contains(BackupHashes.PathFor(locked)),
            "only temporarily unavailable legacy ZIPs are retried after initial baselining");
        foreach (var file in files) File.WriteAllText(Live(file), "live");
        void Blocked(RestoreResult result, string reason)
        {
            Check(!result.Success && result.Message.Contains("SHA-256") && result.SafetyFolder == null &&
                files.All(f => File.ReadAllText(Live(f)) == "live") && !Directory.Exists(Live(BackupService.RestoreSafetyFolderName)) &&
                !backup.ListHistory().Single().Restored, reason);
        }
        void ReplaceEntry(string name, string? contents)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
            zip.GetEntry(name)?.Delete();
            if (contents == null) return;
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(contents);
        }
        Blocked(backup.Restore(recorded), "a missing legacy hash record still blocks restore");
        ReplaceEntry(hashes, null);
        new BackupService(settings).ConsolidateHistory();
        Blocked(backup.Restore(path), "deleted hash record cannot be regenerated by opening history or restarting");
        var damaged = settings.Copy();
        damaged.BackupFolder = root.CreateSubdirectory("Damaged").FullName;
        var damagedCopy = Path.Combine(damaged.BackupFolder, Path.GetFileName(path));
        File.Copy(path, damagedCopy);
        new BackupService(damaged).ConsolidateHistory();
        Check(!File.Exists(BackupHashes.PathFor(damagedCopy)), "a ZIP missing its embedded hashes cannot be baselined as legacy");
        Blocked(backup.Restore(damagedCopy), "a missing embedded record blocks restore even on first import");
        manifest.Save(path);
        Blocked(backup.Restore(path), "an external record cannot replace a missing embedded record");
        ReplaceEntry(hashes, "{");
        Blocked(backup.Restore(path), "malformed embedded record blocks restore despite a valid external copy");
        ReplaceEntry(hashes, original.Replace(manifest.Groups[0].Sha256, new string('0', 64)));
        Blocked(backup.Restore(path, [user]), "modified embedded group hash blocks restore");
        ReplaceEntry(hashes, original);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry(@"hashes\MANIFEST.sha256.json");
        Blocked(backup.Restore(path), "duplicate embedded records are rejected regardless of case and separator");
        ReplaceEntry(@"hashes\MANIFEST.sha256.json", null);
        ReplaceEntry(map, "[]");
        Blocked(backup.Restore(path, [user]), "one altered map file blocks the entire user data group");
        ReplaceEntry(map, "{}");
        ReplaceEntry(b, "[]");
        Blocked(backup.Restore(path), "one modified prospect blocks full restore without live changes");
        Blocked(backup.Restore(path, [user, worldB]), "a mismatched component blocks every selected group");
        Check(backup.Restore(path, [worldA]).Success && File.ReadAllText(Live(a)) == "{}" &&
            files.Where(f => f != a).All(f => File.ReadAllText(Live(f)) == "live"),
            "an intact world can still be recovered separately");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.GetEntry(b)!.Delete();
        Check(!backup.Restore(path).Success, "an omitted world cannot pass full restore verification");

        File.WriteAllText(Live(profile), """{"Credits":10}""");
        var next = backup.Run("rotate");
        Check(next.ZipPath != null && !File.Exists(path) && !File.Exists(BackupHashes.PathFor(path)) &&
            BackupHashes.VerifyZip(next.ZipPath).Contains(hashes) && backup.DeleteHistory(next.ZipPath) &&
            !File.Exists(next.ZipPath), "rotation and manual deletion remove the correct ZIPs and legacy records");

        var unavailable = settings.Copy();
        unavailable.BackupFolder = root.CreateSubdirectory("Unavailable").FullName;
        File.WriteAllText(Path.Combine(unavailable.BackupFolder, "Hashes"), "blocked directory");
        Directory.CreateDirectory(Live("Hashes"));
        File.WriteAllText(Live(hashes), "unpacked metadata");
        var standalone = new BackupService(unavailable).Run("blocked external hash storage");
        Check(standalone.ZipPath != null && BackupHashes.VerifyZip(standalone.ZipPath).Contains(hashes) &&
            !SaveFilter.IsTriggerFile(Live(hashes), settings) &&
            RestorePlan.Preview(standalone.ZipPath).SelectMany(g => g.Files).Count() == files.Length,
            "new ZIPs ignore manually unpacked hash metadata and work without external hash storage");
        var nested = settings.Copy();
        nested.BackupFolder = Live("History");
        Check(!new BackupService(nested).Run("nested").Success && !Directory.Exists(nested.BackupFolder),
            "a backup folder inside PlayerData cannot write hashes into live saves");
    }

    private static void TestSharedHistory(DirectoryInfo root)
    {
        var live = root.CreateSubdirectory("Live");
        var history = root.CreateSubdirectory("History");
        var settings = new AppSettings
        {
            WatchFolder = live.FullName, BackupFolder = history.FullName, KeepCount = 2,
            ProtectFirstProspect = false, ProtectMountLoss = false
        };
        var worlds = live.CreateSubdirectory("Account/Prospects");
        var inactive = Path.Combine(worlds.FullName, "Home.json");
        File.WriteAllText(inactive, World(false));
        var one = history.CreateSubdirectory("Home");
        var two = history.CreateSubdirectory("Home_2");
        string Old(DirectoryInfo folder, int minute)
        {
            var path = Path.Combine(folder.FullName, $"IcarusSave_20260201_10{minute:00}00.zip");
            ZipFile.CreateFromDirectory(live.FullName, path);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 2, 1, 10, minute, 0, DateTimeKind.Utc));
            return path;
        }
        string Key(string path) => Path.GetRelativePath(history.FullName, path);
        var pinned = Old(one, 1);
        var auto = Old(one, 2);
        File.WriteAllText(auto + ".auto.json", JsonSerializer.Serialize(new { ProtectedUtc = DateTime.UtcNow, Reasons = new[] { "Keep" } }));
        var overflow = Old(one, 3);
        File.WriteAllText(overflow + ".note.txt", "Old note");
        File.WriteAllText(overflow + ".items.json", "{}");
        File.WriteAllText(overflow + ".auto.json", JsonSerializer.Serialize(new { ProtectedUtc = (DateTime?)null, Reasons = new[] { "Old" } }));
        var account = Path.Combine(live.FullName, "Account");
        File.WriteAllText(Path.Combine(account, "AssociatedProspects.json"), """{"AssociatedProspect":{"ProspectID":"Home #2"}}""");
        File.WriteAllText(Path.Combine(worlds.FullName, "Home #2.json"), World(false));
        var recent = Old(two, 4);
        var latest = Old(two, 5);
        File.WriteAllText(recent + ".note.txt", "New note");
        File.WriteAllText(Path.Combine(history.FullName, "pinned.json"), JsonSerializer.Serialize(new[] { Key(pinned) }));
        File.WriteAllText(Path.Combine(history.FullName, "restored.json"), JsonSerializer.Serialize(new[] { Key(recent) }));
        var archive = Path.Combine(history.FullName, BackupService.ArchiveFolderName);
        var archived = Path.Combine(archive, Key(overflow));
        using (var source = ZipFile.OpenRead(overflow)) BackupHashes.FromZip(new RestorePlan(source)).Save(overflow);
        var archivedHashes = File.ReadAllText(BackupHashes.PathFor(overflow));
        var service = new BackupService(settings);
        service.ConsolidateHistory();
        var saves = service.ListHistory();
        Check(saves.Count == 4 && saves[0].Name == Path.GetFileName(latest) &&
            saves.All(zip => Path.GetDirectoryName(zip.Path) == history.FullName) &&
            saves.Count(zip => !zip.Protected) == 2, "one shared limit plus protected snapshots after consolidation");
        Check(saves.Single(zip => zip.Name == Path.GetFileName(pinned)).Flagged &&
            saves.Single(zip => zip.Name == Path.GetFileName(auto)).AutoProtected &&
            saves.Single(zip => zip.Restored).Note == "New note", "migration preserves flags, automatic protection, notes and restore marks");
        Check(File.Exists(archived) && File.Exists(archived + ".items.json") && File.Exists(archived + ".auto.json") &&
            File.ReadAllText(archived + ".note.txt") == "Old note" && !File.Exists(overflow) &&
            !service.DeleteHistory(archived) && service.ListHistoryKeys().Count == 4,
            "archive contains excess older snapshots and sidecars and stays outside normal history");
        Check(File.ReadAllText(BackupHashes.PathFor(archived)) == archivedHashes && !File.Exists(BackupHashes.PathFor(overflow)) &&
            saves.All(z => JsonSerializer.Deserialize<BackupHashes>(File.ReadAllText(BackupHashes.PathFor(z.Path)))?.Source == "ExistingZip"),
            "migration moves recorded hashes with archived backups and baselines existing ZIPs once");
        Check(service.Run("upgrade").SkippedUnchanged && new BackupService(settings).Run("restart").SkippedUnchanged,
            "upgrade compares all files to the newest ZIP and restart skips duplicates");
        File.WriteAllText(inactive, World(true));
        var changed = service.Run("inactive-only change");
        Check(changed.ZipPath != null && Path.GetDirectoryName(changed.ZipPath) == history.FullName &&
            RestorePlan.Preview(changed.ZipPath).Count == 3 && service.ListHistory().Count == 4 &&
            !File.Exists(Path.Combine(history.FullName, Path.GetFileName(recent))) && File.Exists(archived),
            "a change to an inactive world creates a complete snapshot and rotates the oldest unprotected ZIP globally");
        settings.ProtectMountLoss = true;
        File.WriteAllText(inactive, World(false));
        Check(service.Run("inactive mount loss").Success &&
            service.ListHistory().Single(z => z.Path == changed.ZipPath).AutoNote.Contains("Home · Before mount"),
            "check automatic loss protection separately for each world");
        File.WriteAllText(Path.Combine(account, "Profile.json"), "{}");
        Check(service.Run("user data only").ZipPath != null && service.Run("duplicate").SkippedUnchanged,
            "user data changes trigger exactly one shared snapshot");
        service.DeleteAllHistory();
        Check(File.Exists(archived) && service.ListHistory().All(z => z.Protected), "bulk delete cannot touch archived or protected saves");
    }

    private static void TestFilters(IReadOnlyList<HistoryZip> zips, HistoryZip prior)
    {
        using var filters = new BackupFilters();
        var search = Children(filters).OfType<TextBox>().First();
        search.Text = "DEATH";
        Check(zips.Count(filters.Matches) == 2, "search automatic notes");
        search.Text = "Olympus";
        Check(zips.All(filters.Matches), "prospect search includes inactive worlds");
        search.Text = "my notes";
        Check(filters.Matches(prior), "search personal notes");
        var life = Children(filters).OfType<ComboBox>().Single();
        life.SelectedIndex = 2;
        Check(!filters.Matches(prior), "combine character state with note search");
        filters.ClearFilters();
        Check(!filters.Active && zips.All(filters.Matches), "clear filters");
        var dates = Children(filters).OfType<DateTimePicker>().ToArray();
        foreach (var date in dates) { date.Value = prior.SavedAt.Date; date.Checked = true; }
        Check(filters.Matches(prior) && !filters.Matches(prior with { Name = "a.zip", Time = prior.SavedAt.AddDays(-1) }) &&
            !filters.Matches(prior with { Name = "b.zip", Time = prior.SavedAt.AddDays(1) }), "inclusive date range");
        filters.ClearFilters();
        var menu = Children(filters).OfType<Button>().First().ContextMenuStrip!;
        foreach (ToolStripMenuItem option in menu.Items) option.Checked = true;
        var all = prior with { Restored = true, Flagged = true };
        Check(filters.Matches(all) && !filters.Matches(all with { Flagged = false }) &&
            !filters.Matches(all with { Restored = false }) && !filters.Matches(all with { AutoProtected = false }) &&
            !filters.Matches(all with { Note = "", AutoNote = "" }), "combine flag, restore, protection and note filters");
        Check(BackupFilters.WithItem(zips.ToList(), "iron ore", default).Count == zips.Count &&
            BackupFilters.WithItem(zips.ToList(), "missing", default).Count == 0, "inventory search");
    }

    private static void TestSettings(AppSettings settings)
    {
        using var options = new SettingsForm(settings) { ShowInTaskbar = false, Opacity = 0 };
        options.Show();
        var database = Children(options).OfType<GroupBox>().Single(g => g.Text.StartsWith("SQLite"));
        var controls = Children(database).ToList();
        var storage = controls.OfType<CheckBox>().Single(c => c.Text.StartsWith("Use SQLite"));
        var daily = controls.OfType<CheckBox>().Single(c => c.Text.StartsWith("Back up daily"));
        var copies = controls.OfType<NumericUpDown>().Single();
        Check(Children(options).OfType<CheckBox>().Any(c => c.Text.Contains("mount")) &&
            controls.OfType<Label>().Any(l => l.Text == "Daily copies to keep") &&
            storage.Checked == settings.UseSqlite && daily.Checked == settings.BackupDatabaseDaily &&
            copies.Value == settings.DatabaseCopies, "SQLite storage, daily backups and retention share one settings group");
        Check(storage.Bottom <= daily.Top && daily.Bottom <= copies.Top &&
            controls.All(c => database.RectangleToScreen(database.ClientRectangle).Contains(c.RectangleToScreen(c.ClientRectangle))),
            $"SQLite settings fit on separate rows at {options.DeviceDpi} DPI");
        storage.Checked = false;
        daily.Checked = false;
        copies.Value = 14;
        ((Button)options.AcceptButton!).PerformClick();
        Check(options.Settings is { UseSqlite: false, BackupDatabaseDaily: false, DatabaseCopies: 14 } &&
            settings is { UseSqlite: true, BackupDatabaseDaily: true, DatabaseCopies: 2 },
            "saving the SQLite group updates all three values on the settings copy");
    }

    private static void TestForms(AppSettings settings, BackupService backup, HistoryZip prior)
    {
        using var watcher = new SaveWatcher(settings, backup);
        using var manager = new RestoreForm(settings, backup, watcher) { Text = "IcarusSaveBackup.Tests · Save management" };
        using var editor = new BackupNoteForm(prior);
        var filters = Children(manager).OfType<BackupFilters>().Single();
        var tree = Children(manager).OfType<TreeView>().Single();
        foreach (var control in Children(filters)) _ = control.Handle;
        var history = backup.ListHistory();
        Check(!filters.Active && tree.Nodes.Cast<TreeNode>().Select(n => ((HistoryZip)n.Tag!).Path)
            .SequenceEqual(history.Select(z => z.Path)), "one newest-first root per snapshot");
        Check(tree.Nodes[0].Nodes.Cast<TreeNode>().Select(n => ((RestoreGroup)n.Tag!).Prospect)
            .SequenceEqual([null, "Olympus", "Styx"]), "user data followed by the worlds in this ZIP");
        Check(new[] { tree.Nodes[0], tree.Nodes[0].Nodes[0], tree.Nodes[0].Nodes[1] }.All(node =>
            node.ContextMenuStrip!.Items.Cast<ToolStripItem>().Any(item => item.Text == "Verify SHA-256")),
            "SHA-256 verification is available on backups, user data and individual worlds");
        Check(editor.Note == prior.Note && Children(editor).OfType<Label>().Any(l => l.Text == prior.AutoNote),
            "editor keeps automatic reasons outside the 500-character field");
        Children(filters).OfType<TextBox>().First().Text = "mount disappearance";
        manager.NotifyBackup();
        Check(tree.Nodes.Count == 1 && tree.Nodes[0].Nodes.Count == 2, "filters persist through backup refresh");
        filters.ClearFilters();
        Check(tree.Nodes.Count == history.Count, "clear restores all snapshots");
        manager.ShowInTaskbar = false;
        manager.Opacity = 0;
        manager.Show();
        var latest = tree.Nodes[0];
        latest.Expand();
        tree.SelectedNode = latest.Nodes[1];
        manager.NotifyBackup();
        Check(tree.Nodes[0].IsExpanded && tree.SelectedNode?.Tag is RestoreGroup { Prospect: "Olympus" } &&
            !Children(manager).OfType<Button>().Single(b => b.Text.StartsWith("Delete ")).Enabled,
            "refresh retains the selected child and prevents deleting the whole backup from a child");
        TestFilterLayout(manager, filters);
        filters.ClearFilters();
        manager.Size = manager.MinimumSize;
        TestLostItems(manager, tree, prior);
        manager.Close();
    }

    private static void WaitFor(Func<bool> ready)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            if (timer.Elapsed.TotalSeconds > 10) throw new TimeoutException("Waiting for the test form to update.");
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static void TestLostItems(RestoreForm manager, TreeView tree, HistoryZip prior)
    {
        var pages = manager.Controls.OfType<TabControl>().Single();
        var details = Children(pages.TabPages[0]).OfType<TabControl>().Single();
        var lost = Children(pages.TabPages[1]).OfType<LossPanel>().Single();
        static bool Fits(Control control)
        {
            var bounds = control.RectangleToScreen(control.ClientRectangle);
            for (var parent = control.Parent; parent != null; parent = parent.Parent)
            {
                if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds)) return false;
            }
            return control.Visible;
        }
        Check(pages.TabPages.Cast<TabPage>().Select(t => t.Text).SequenceEqual(["Backups", "Lost items"]) &&
            details.TabPages.Cast<TabPage>().Select(t => t.Text).SequenceEqual(["Statistics", "Inventory", "Item history"]),
            "backup details stay together beside embedded Lost items");
        var selected = tree.Nodes.Cast<TreeNode>()
            .Single(n => ((HistoryZip)n.Tag!).Path == prior.Path);
        tree.SelectedNode = selected;
        details.SelectedIndex = 1;
        var inventory = Children(details.SelectedTab!).OfType<ListView>().Single();
        WaitFor(() => inventory.Items.Count > 0);
        inventory.Items[0].Selected = true;
        var query = Children(lost).OfType<TextBox>().Single(t => t.PlaceholderText.StartsWith("Search by"));
        var prospect = Children(lost).OfType<ComboBox>().Single(c => c.Items.Contains("All prospects"));
        Button Shortcut() => Children(details.SelectedTab!).OfType<Button>().Single(b => b.Text == "Find lost items");
        Check(Fits(Shortcut()), "inventory shortcut fits at minimum size");
        Shortcut().PerformClick();
        WaitFor(() => lost.SearchButton.Enabled);
        Check(lost.Visible && query.Text == inventory.Items[0].Text && prospect.Text == prior.ProspectKey &&
            manager.AcceptButton == lost.SearchButton && manager.CancelButton == lost.BackButton,
            "inventory shortcut searches selected item and prospect inside manager");
        query.Text = "Knife";
        prospect.SelectedItem = "Styx";
        lost.BackButton.PerformClick();
        Check(manager.DialogResult == DialogResult.None && pages.SelectedIndex == 0 && details.SelectedIndex == 1 &&
            tree.SelectedNode == selected && inventory.Items[0].Selected && manager.AcceptButton == null,
            "return preserves backup selection and inventory without closing manager");
        pages.SelectedIndex = 1;
        Check(query.Text == "Knife" && prospect.Text == "Styx", "manual lost filters survive tab changes");
        pages.SelectedIndex = 0;
        details.SelectedIndex = 2;
        var history = Children(details.SelectedTab!).OfType<ListView>().Single();
        WaitFor(() => Children(details.SelectedTab!).OfType<Button>().Single(b => b.Text == "Show").Enabled);
        var change = new ItemChange(DateTime.Now, null, prior.Name, "Styx", "Steel Axe", "Tool", "lost", -1, 1, 0, "Player", "");
        var row = history.Items.Add(new ListViewItem(change.Name) { Tag = change });
        row.Selected = true;
        Check(Fits(Shortcut()), "history shortcut fits at minimum size");
        Shortcut().PerformClick();
        WaitFor(() => lost.SearchButton.Enabled);
        Check(lost.Visible && query.Text == change.Name && prospect.Text == change.Prospect,
            "history shortcut uses the row's own prospect");
        var filter = Children(lost).OfType<TextBox>().Single(box => box.PlaceholderText == "Filter destinations");
        var targets = Children(lost).OfType<ListView>().Single(list => list.Columns[0].Text == "Destination");
        _ = targets.Handle;
        var choices = Enumerable.Range(1, 100)
            .Select(i => new InsertTargetChoice(i.ToString(), $"Crate {i}", 2, 20, 18, false)).ToArray();
        // Exercise the destination list without reading a live prospect or running an insert.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(LossPanel).GetField("_choices", flags)!
            .SetValue(lost, choices);
        filter.Text = "Crate";
        Check(targets.Items.Count == choices.Length && targets.SelectedItems.Count == 1, "lost item destinations loaded");
        targets.Items[98].Selected = true;
        filter.Text = "Crate 99";
        Check(targets.Items.Count == 1 && targets.SelectedItems.Count == 1 &&
            Equals(targets.SelectedItems[0].Tag, choices[98]), "destination selection survives filtering");
        filter.Text = "missing";
        Check(targets.Items.Count == 0, "no matching destinations");
        filter.Clear();
        Check(targets.Items.Count == choices.Length && targets.SelectedItems.Count == 1, "all destinations restored after clearing");
        var top = targets.Items[65];
        targets.TopItem = top;
        pages.SelectedIndex = 0;
        pages.SelectedIndex = 1;
        Check(targets.TopItem == top && targets.SelectedItems.Count == 1, "destination scroll and selection survive tab changes");

        var loss = new ItemLoss("Steel Axe", "Tool", "Player", 1, "Olympus", "Olympus",
            prior.Name, prior.Path, prior.Time, DateTime.Now, ItemStatus.Lost, "Player");
        var review = typeof(LossPanel).GetMethod("ShowReview", flags)!;
        var insert = Children(lost).OfType<Button>().Single(b => b.Text == "Insert selected");
        var confirm = Children(lost).OfType<Button>().Single(b => b.Text == "Confirm insert");
        var results = Children(lost).OfType<ListView>().Single(list => list.Columns[0].Text == "Item");
        Check(Fits(insert) && !insert.Enabled && !confirm.Visible, "Insert selected stays visible without an item");
        typeof(LossPanel).GetField("_listedProspect", flags)!.SetValue(lost, loss.ProspectKey);
        var missing = results.Items.Add(new ListViewItem(loss.Name) { Tag = loss });
        missing.Selected = true;
        WaitFor(() => insert.Enabled);
        Check(Fits(insert) && !confirm.Visible, "recoverable selection enables Insert selected before review");
        var risk = Children(lost).OfType<CheckBox>().Single(c => c.Text.Contains("corrupt"));
        var report = new StructureReport(true, true, "Olympus.json", "Changed layout", ["new"], []);
        void Review(StructureReport r) => review.Invoke(lost, [new List<ItemLoss> { loss }, choices[0], r]);
        Review(report);
        Check(risk.Visible && !confirm.Enabled && !targets.Visible && !lost.SearchButton.Enabled &&
            Children(lost).OfType<TextBox>().Any(t => t.Visible && t.ReadOnly && t.Text.Contains(prior.Name)),
            "inline schema warning requires separate acknowledgement");
        risk.Checked = true;
        Check(confirm.Enabled && Fits(confirm) && !insert.Visible, "Confirm insert fits after acknowledgement");
        lost.BackButton.PerformClick();
        Check(!confirm.Visible && Fits(insert) && insert.Enabled && targets.Visible && !risk.Checked && lost.SearchButton.Enabled,
            "cancel returns to destinations and resets confirmation");
        Review(report with { RoundTripOk = false });
        Check(!confirm.Visible && !risk.Visible, "unreadable structure blocks confirmation");
        lost.BackButton.PerformClick();
        Review(report with { SchemaChanged = false });
        pages.SelectedIndex = 0;
        pages.SelectedIndex = 1;
        Check(!confirm.Visible && targets.Visible && lost.SearchButton.Enabled, "leaving recovery drops pending confirmation");

        var map = lost.Map!;
        map.ShowSource(new MapSource("Styx"));
        WaitFor(() => map.ExpandButton.Enabled);
        map.ExpandButton.PerformClick();
        var large = pages.SelectedTab!.Controls.OfType<TacticalMapPanel>().Single();
        Check(large.Visible && !lost.Visible && manager.CancelButton == large.ExpandButton, "map expands inside the tab");
        large.ExpandButton.PerformClick();
        Check(lost.Visible && large.IsDisposed && manager.CancelButton == lost.BackButton &&
            lost.BackButton.DialogResult == DialogResult.None, "map returns to lost results");
        map.ExpandButton.PerformClick();
        pages.SelectedIndex = 0;
        pages.SelectedIndex = 1;
        Check(lost.Visible && pages.SelectedTab!.Controls.Count == 1, "switching tabs dismisses expanded map");
        missing.Selected = false;
        var owned = results.Items.Add(new ListViewItem("Steel Axe") { Tag = loss with { Status = ItemStatus.Owned } });
        owned.Selected = true;
        var viewBackup = Children(lost).OfType<Button>().Single(b => b.Text == "View backup");
        WaitFor(() => viewBackup.Enabled);
        Check(Fits(insert) && !insert.Enabled,
            "owned items can be inspected but cannot be recovered");
        viewBackup.PerformClick();
        Check(pages.SelectedIndex == 0 && details.SelectedIndex == 0 && tree.SelectedNode == selected,
            "view backup navigates to the source statistics");
    }

    private static void TestFilterLayout(Form manager, BackupFilters filters)
    {
        var menu = Children(filters).OfType<Button>().First().ContextMenuStrip!;
        foreach (ToolStripMenuItem option in menu.Items) option.Checked = true;
        foreach (var width in new[] { 1100, 1500, 2400 })
        {
            manager.Width = width;
            manager.PerformLayout();
            foreach (var control in Children(filters))
            {
                var content = control switch
                {
                    TextBox box => box.PlaceholderText,
                    ComboBox => "Any state",
                    DateTimePicker => "2000-12-31",
                    _ => control.Text
                };
                var space = control switch { DateTimePicker => 44, ComboBox => 23, TextBox => 6, _ => 0 };
                var required = TextRenderer.MeasureText(content, control.Font).Width + control.LogicalToDeviceUnits(space);
                if (control.Width < required || !control.Parent!.ClientRectangle.Contains(control.Bounds))
                    throw new InvalidOperationException($"{content} needs {required}px, got {control.Bounds} in {control.Parent!.ClientSize}");
            }
            Check(filters.Parent!.ClientRectangle.Contains(filters.Bounds), $"filter bar fits {width}px at {filters.DeviceDpi} DPI");
        }
    }

    private static void TestDatabase(AppSettings settings, string source)
    {
        Check(SqliteIndex.Start(source, true), "isolated database setup");
        var zip = Directory.GetFiles(settings.BackupFolder, "*.zip", SearchOption.AllDirectories).Single();
        TestMigrationCollision(Path.Combine(Path.GetDirectoryName(source)!, "Collision"), zip);
        Check(InventoryReader.ContainsItem(zip, "Iron Ore") && InventoryReader.ContainsItem(zip, "IRON") &&
            !InventoryReader.ContainsItem(zip, "%") && SqliteIndex.Enabled, "SQLite inventory import and literal substring search");
        using var db = new SqliteConnection($"Data Source={source};Pooling=False");
        db.Open();
        db.Execute("PRAGMA journal_mode=WAL; CREATE TABLE sample(n INTEGER); INSERT INTO sample VALUES(42);");
        var folder = Directory.CreateDirectory(Path.Combine(settings.BackupFolder, "DatabaseBackups"));
        string Daily(int days) => Path.Combine(folder.FullName, $"icarus-{DateTime.Today.AddDays(-days):yyyy-MM-dd}.db.zip");
        var legacy = Path.ChangeExtension(Daily(1), null);
        var legacyManual = Path.Combine(folder.FullName, "icarus-manual-20260101-130000-1234567.db");
        var unrelated = Path.Combine(folder.FullName, "icarus-other.db");
        var invalid = Path.Combine(folder.FullName, "icarus-manual-20260101-130001-1234567.db");
        SqliteIndex.BackupTo(legacy);
        File.Copy(legacy, legacyManual);
        File.Copy(legacy, unrelated);
        File.WriteAllText(invalid, "not a database");
        File.WriteAllText(Daily(2), "old");
        settings.HoldBackups = true;
        DatabaseBackup.RunDaily(settings);
        Check(!File.Exists(Daily(0)) && File.Exists(legacy), "hold skips daily database backup and compression");
        settings.HoldBackups = false;
        DatabaseBackup.RunDaily(settings);
        Check(File.Exists(Daily(0)) && File.Exists(Daily(1)) && !File.Exists(Daily(2)), "daily retention");
        db.Execute("INSERT INTO sample VALUES(43)");
        DatabaseBackup.RunDaily(settings);
        var manual = DatabaseBackup.Create(settings, manual: true);
        long Count(string file)
        {
            using var archive = ZipFile.OpenRead(file);
            var entry = archive.Entries.Single();
            if (entry.FullName != "icarus.db" || entry.CompressedLength >= entry.Length)
                throw new Exception("Expected one compressed icarus.db");
            var extracted = Path.Combine(settings.WatchFolder, "check.db");
            entry.ExtractToFile(extracted, overwrite: true);
            SqliteIndex.VerifyBackup(extracted);
            using var copy = new SqliteConnection($"Data Source={extracted};Mode=ReadOnly;Pooling=False");
            copy.Open();
            return copy.ExecuteScalar<long>("SELECT count(*) FROM sample");
        }
        Check(!File.Exists(legacy) && !File.Exists(legacyManual) &&
            Count(Daily(1)) == 1 && Count(legacyManual + ".zip") == 1, "existing daily and manual backups compressed");
        Check(File.Exists(unrelated) && File.Exists(invalid) && !File.Exists(invalid + ".zip"),
            "unrelated and unreadable databases left untouched");
        Check(Count(Daily(0)) == 1 && manual.EndsWith(".db.zip") && Count(manual) == 2,
            "independent, compressed daily and manual WAL snapshots");
        File.Copy(unrelated, legacy);
        SqliteIndex.BackupTo(legacyManual);
        DatabaseBackup.RunDaily(settings);
        Check(!File.Exists(legacy) && File.Exists(legacyManual) && Count(legacyManual + ".zip") == 1,
            "remove only identical legacy duplicates and keep conflicting copies");
        Check(new BackupService(settings).ListHistoryKeys().All(z => !z.Path.StartsWith(folder.FullName)),
            "database ZIPs stay out of game save history");
        var saved = folder.GetFiles().Length;
        db.Execute("PRAGMA application_id=0");
        try
        {
            DatabaseBackup.Create(settings, manual: true);
            throw new Exception("Published an invalid database");
        }
        catch (InvalidDataException) { }
        Check(folder.GetFiles().Length == saved && Count(manual) == 2, "failed verification leaves earlier copies intact");
    }

    private static void TestMigrationCollision(string dest, string sample)
    {
        var name = Path.GetFileName(sample);
        var first = Path.Combine(Directory.CreateDirectory(Path.Combine(dest, "A")).FullName, name);
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(dest, "B")).FullName, name);
        File.Copy(sample, first);
        File.Copy(sample, second);
        File.SetLastWriteTimeUtc(second, File.GetLastWriteTimeUtc(first).AddMinutes(-1));
        File.WriteAllText(first + ".note.txt", "flagged");
        File.WriteAllText(second + ".note.txt", "restored");
        File.WriteAllText(Path.Combine(dest, "pinned.json"), JsonSerializer.Serialize(new[] { Path.GetRelativePath(dest, first) }));
        File.WriteAllText(Path.Combine(dest, "restored.json"), JsonSerializer.Serialize(new[] { Path.GetRelativePath(dest, second) }));
        InventoryReader.ForZip(first);
        InventoryReader.ForZip(second);
        var settings = new AppSettings { BackupFolder = dest };
        new BackupService(settings).ConsolidateHistory();
        var snapshots = new BackupService(settings).ListHistory();
        Check(snapshots.Count == 2 && snapshots.Select(z => z.Name).Distinct().Count() == 2 &&
            snapshots.Single(z => z.Flagged).Note == "flagged" && snapshots.Single(z => z.Restored).Note == "restored",
            "same-name legacy ZIPs have distinct paths and retain their own notes and marks after restart");
        Check(snapshots.All(z => SqliteIndex.HasInventory(z.Path, SqliteIndex.Stamp(z.Path))),
            "SQLite inventory paths follow both migrated ZIPs");
    }
}
