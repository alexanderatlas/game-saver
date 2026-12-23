using Dapper;
using Microsoft.Data.Sqlite;

namespace IcarusSaveBackup;

// The database owns application history and inventories. ZIPs remain independent.
internal static class SqliteIndex
{
    private const int ApplicationId = 0x49434152; // ICAR
    private const int SchemaVersion = 2;
    private static volatile string? _connectionString;
    internal static bool Enabled => _connectionString != null;

    private const string Schema = """
        CREATE TABLE history_source (id INTEGER PRIMARY KEY CHECK(id = 1), stamp TEXT NOT NULL, state BLOB);
        CREATE TABLE changes (
            id INTEGER PRIMARY KEY, at_ticks INTEGER NOT NULL, from_ticks INTEGER,
            zip TEXT NOT NULL, prospect TEXT NOT NULL COLLATE ordinal_ignore_case,
            name TEXT NOT NULL, kind TEXT NOT NULL, action TEXT NOT NULL,
            delta INTEGER NOT NULL, before_count INTEGER NOT NULL, after_count INTEGER NOT NULL,
            from_place TEXT NOT NULL, to_place TEXT NOT NULL
        );
        CREATE INDEX changes_by_time ON changes(at_ticks);
        CREATE INDEX changes_by_prospect_time ON changes(prospect, at_ticks);
        """;

    private const string InventorySchema = """
        CREATE TABLE inventory (
            id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE ordinal_ignore_case,
            stamp TEXT NOT NULL, version INTEGER NOT NULL, prospect TEXT
        );
        CREATE TABLE inventory_stacks (
            inventory_id INTEGER NOT NULL REFERENCES inventory(id) ON DELETE CASCADE,
            position INTEGER NOT NULL, name TEXT NOT NULL, quantity INTEGER NOT NULL,
            source TEXT NOT NULL, kind TEXT NOT NULL, prospect TEXT NOT NULL,
            site_kind INTEGER, site_name TEXT,
            PRIMARY KEY (inventory_id, position)
        ) WITHOUT ROWID;
        """;

    private const string UpgradeInventory = """
        INSERT INTO inventory(path, stamp, version, prospect)
        SELECT path, CASE WHEN instr(stamp, '/') > 0 THEN substr(stamp, 1, instr(stamp, '/') - 1)
                          ELSE stamp END, version, prospect FROM inventory_v1;
        INSERT INTO inventory_stacks
        SELECT i.id, j.key, j.value ->> 'Name', j.value ->> 'Count', j.value ->> 'Source',
               j.value ->> 'Kind', j.value ->> 'Prospect', j.value ->> '$.Site.Kind', j.value ->> '$.Site.Name'
        FROM inventory_v1 old JOIN inventory i ON i.path=old.path, json_each(CAST(old.items AS TEXT)) j;
        DROP TABLE inventory_v1;
        """;

    private static void Upgrade(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        if (db.ExecuteScalar<int>("PRAGMA user_version", transaction: tx) == 1)
        {
            db.Execute("""
                ALTER TABLE history_source ADD COLUMN state BLOB;
                ALTER TABLE inventory RENAME TO inventory_v1;
                """, transaction: tx);
            db.Execute(InventorySchema, transaction: tx);
            db.Execute(UpgradeInventory, transaction: tx);
            db.Execute($"PRAGMA user_version={SchemaVersion}", transaction: tx);
        }
        tx.Commit();
    }

    internal static bool Start(string path, bool create)
    {
        _connectionString = null;
        try
        {
            if (create)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Only publish a complete database. Never overwrite another file, even on a race.
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var db = Connect(ConnectionString(temp, SqliteOpenMode.ReadWriteCreate)))
                    using (var transaction = db.BeginTransaction())
                    {
                        db.Execute(Schema, transaction: transaction);
                        db.Execute(InventorySchema, transaction: transaction);
                        db.Execute($"PRAGMA application_id={ApplicationId}; PRAGMA user_version={SchemaVersion};",
                            transaction: transaction);
                        transaction.Commit();
                    }
                    File.Move(temp, path);
                }
                finally
                {
                    File.Delete(temp);
                }
            }

            var connectionString = ConnectionString(path, SqliteOpenMode.ReadWrite);
            using var connection = Connect(connectionString);
            var version = connection.ExecuteScalar<int>("PRAGMA user_version");
            if (connection.ExecuteScalar<int>("PRAGMA application_id") != ApplicationId ||
                version is not (1 or SchemaVersion))
            {
                throw new InvalidDataException("Unrecognized database or unsupported schema version.");
            }
            if (version == 1)
            {
                Upgrade(connection);
            }
            connection.Execute("SELECT stamp, state FROM history_source LIMIT 0; SELECT id FROM changes LIMIT 0; " +
                               "SELECT path FROM inventory LIMIT 0; SELECT inventory_id FROM inventory_stacks LIMIT 0;");
            _connectionString = connectionString;
            AppLog.Info($"SQLite storage ready (schema {SchemaVersion}): {path}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open SQLite storage {path}: {ex.Message}");
            return false;
        }
    }

    private static string ConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 5
        }.ToString();

    private static SqliteConnection Connect(string connectionString)
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            db.CreateCollation("ordinal_ignore_case", StringComparer.OrdinalIgnoreCase.Compare);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal static void BackupTo(string path)
    {
        var source = _connectionString ?? throw new InvalidOperationException("SQLite is not active.");
        using (var db = Connect(source))
        using (var copy = Connect(ConnectionString(path, SqliteOpenMode.ReadWriteCreate)))
        {
            db.BackupDatabase(copy);
            copy.Execute("PRAGMA journal_mode=DELETE");
        }
        VerifyBackup(path);
    }

    internal static void VerifyBackup(string path)
    {
        using var check = Connect(ConnectionString(path, SqliteOpenMode.ReadOnly));
        if (check.ExecuteScalar<int>("PRAGMA application_id") != ApplicationId ||
            check.ExecuteScalar<int>("PRAGMA user_version") != SchemaVersion ||
            check.ExecuteScalar<string>("PRAGMA quick_check") != "ok")
            throw new InvalidDataException("SQLite backup verification failed.");
    }

    private static bool TryUse(Action<SqliteConnection> work)
    {
        var connectionString = _connectionString;
        if (connectionString == null)
        {
            return false;
        }

        try
        {
            using var db = Connect(connectionString);
            work(db);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"SQLite operation failed: {ex.Message}");
            return false;
        }
    }

    internal static void UseFiles()
    {
        _connectionString = null;
        AppLog.Warn("SQLite history unavailable. Using file storage for the rest of this session.");
    }

    internal static string Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "";
    }

    // Only import file-mode changes when the legacy files have changed. In particular,
    // a missing or older legacy log must never replace database-only history.
    internal static byte[]? LoadHistory(Func<IEnumerable<ItemChange>> readLegacy, Func<byte[]?, byte[]> mergeState)
    {
        static string SourceStamp() => $"{Stamp(AppPaths.ItemHistoryFile)}/{Stamp(AppPaths.ItemHistoryStateFile)}";
        byte[]? state = null;
        var ok = TryUse(db =>
        {
            using var tx = db.BeginTransaction();
            var stamp = SourceStamp();
            var source = db.QuerySingleOrDefault<(string Stamp, byte[]? State)>(
                "SELECT stamp, state FROM history_source WHERE id=1", transaction: tx);
            state = source.State;
            if (state != null && stamp == source.Stamp)
            {
                return;
            }

            // A single ZIP/prospect batch may contain multiple identical item changes.
            var existing = db.Query<(long, string, string)>(
                "SELECT DISTINCT at_ticks, zip, prospect FROM changes", transaction: tx).ToHashSet();
            InsertChanges(db, tx, readLegacy().Where(row =>
                !existing.Contains((row.At.Ticks, row.Zip, row.Prospect))));
            state = mergeState(state);
            if (stamp != SourceStamp())
            {
                throw new IOException("Legacy item history changed during import.");
            }
            db.Execute("INSERT OR REPLACE INTO history_source(id, stamp, state) VALUES (1, @stamp, @state)",
                new { stamp, state }, tx);
            tx.Commit();
            AppLog.Info("SQLite history import complete.");
        });
        return ok ? state : null;
    }

    private static void InsertChanges(SqliteConnection db, SqliteTransaction tx, IEnumerable<ItemChange> rows)
    {
        db.Execute("""
            INSERT INTO changes (at_ticks, from_ticks, zip, prospect, name, kind, action, delta,
                                 before_count, after_count, from_place, to_place)
            VALUES (@AtTicks, @FromTicks, @Zip, @Prospect, @Name, @Kind, @Action, @Delta,
                    @Before, @After, @FromPlace, @ToPlace)
            """, rows.Select(row => new
            {
                AtTicks = row.At.Ticks, FromTicks = row.From?.Ticks, row.Zip, row.Prospect,
                row.Name, row.Kind, row.Action, row.Delta, row.Before, row.After, row.FromPlace, row.ToPlace
            }), tx);
    }

    internal static bool SaveHistory(byte[] state, IReadOnlyList<ItemChange> rows)
    {
        return TryUse(db =>
        {
            using var tx = db.BeginTransaction();
            InsertChanges(db, tx, rows);
            db.Execute("DELETE FROM changes WHERE at_ticks < @cutoff", new { cutoff = ItemHistory.MinAt.Ticks }, tx);
            if (db.Execute("UPDATE history_source SET state=@state WHERE id=1", new { state }, tx) != 1)
            {
                throw new InvalidDataException("Missing SQLite history state.");
            }
            tx.Commit();
        });
    }

    internal static bool VisitHistory(DateTime from, DateTime to, string? prospect, Action<ItemChange> visit)
    {
        return TryUse(db =>
        {
            const string sql = """
                SELECT at_ticks, from_ticks, zip, prospect, name, kind, action, delta,
                       before_count, after_count, from_place, to_place
                FROM changes WHERE at_ticks BETWEEN @start AND @end
                """;
            var filter = string.IsNullOrWhiteSpace(prospect) ? "" : " AND prospect = @prospect";
            using var reader = db.ExecuteReader(sql + filter + " ORDER BY id",
                new { start = from.Ticks, end = to.Ticks, prospect });
            while (reader.Read())
            {
                visit(new ItemChange(
                    new DateTime(reader.GetInt64(0), DateTimeKind.Local),
                    reader.IsDBNull(1) ? null : new DateTime(reader.GetInt64(1), DateTimeKind.Local),
                    reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9),
                    reader.GetString(10), reader.GetString(11)));
            }
        });
    }

    internal static string? Prospect(string path, string stamp)
    {
        string? result = null;
        TryUse(db => result = db.QuerySingleOrDefault<string>(
            "SELECT prospect FROM inventory WHERE path=@path AND stamp=@stamp", new { path, stamp }));
        return result;
    }

    internal static List<InventoryItem>? Inventory(string path, string stamp, int version, int compatibleVersion)
    {
        List<InventoryItem>? result = null;
        TryUse(db =>
        {
            using var reader = db.ExecuteReader("""
                SELECT s.name, s.quantity, s.source, s.kind, s.prospect, s.site_kind, s.site_name
                FROM inventory i LEFT JOIN inventory_stacks s ON s.inventory_id=i.id
                WHERE i.path=@path AND i.stamp=@stamp AND i.version IN (@version, @compatibleVersion)
                ORDER BY s.position
                """, new { path, stamp, version, compatibleVersion });
            var stacks = new List<InventoryItem>();
            if (!reader.Read())
            {
                return;
            }
            do
            {
                if (reader.IsDBNull(0)) break; // A valid but empty inventory.
                stacks.Add(new InventoryItem(reader.GetString(0), reader.GetInt32(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4))
                {
                    Site = reader.IsDBNull(5) ? null : new BaseSite((BaseKind)reader.GetInt32(5), reader.GetString(6))
                });
            } while (reader.Read());
            result = stacks;
        });
        return result;
    }

    internal static bool StoreInventory(string path, string stamp, int version, IReadOnlyList<InventoryItem> stacks) =>
        TryUse(db =>
        {
            using var tx = db.BeginTransaction();
            if (Stamp(path) != stamp) return;
            var prospect = stacks.Select(item => item.Prospect).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
            var id = db.QuerySingleOrDefault<long?>("""
                INSERT INTO inventory(path, stamp, version, prospect) VALUES (@path, @stamp, @version, @prospect)
                ON CONFLICT(path) DO UPDATE SET stamp=@stamp, version=@version, prospect=@prospect
                WHERE inventory.stamp<>@stamp OR inventory.version<=@version
                RETURNING id
                """, new { path, stamp, version, prospect }, tx);
            if (id == null) return;
            db.Execute("DELETE FROM inventory_stacks WHERE inventory_id=@id", new { id }, tx);
            db.Execute("""
                INSERT INTO inventory_stacks(inventory_id, position, name, quantity, source, kind, prospect, site_kind, site_name)
                VALUES (@id, @position, @Name, @Count, @Source, @Kind, @Prospect, @siteKind, @siteName)
                """, stacks.Select((item, position) => new
            {
                id, position, item.Name, item.Count, item.Source, item.Kind, item.Prospect,
                siteKind = (int?)item.Site?.Kind, siteName = item.Site?.Name
            }), tx);
            tx.Commit();
        });

    // A null result means the caller needs to read this ZIP using the usual fallback.
    internal static bool? ContainsItem(string path, string stamp, int version, string item)
    {
        bool? result = null;
        TryUse(db => result = db.QuerySingleOrDefault<int?>("""
            SELECT EXISTS(SELECT 1 FROM inventory_stacks s WHERE s.inventory_id=i.id
                          AND instr(lower(s.name),lower(@item)) > 0)
            FROM inventory i WHERE i.path=@path AND i.stamp=@stamp AND i.version=@version
            """, new { path, stamp, version, item }) is int value ? value == 1 : null);
        return result;
    }

    internal static bool HasInventory(string path, string stamp)
    {
        var found = false;
        TryUse(db => found = db.ExecuteScalar<bool>(
            "SELECT EXISTS(SELECT 1 FROM inventory WHERE path=@path AND stamp=@stamp)", new { path, stamp }));
        return found;
    }

    internal static void MoveInventory(string from, string to) =>
        TryUse(db => db.Execute("UPDATE OR REPLACE inventory SET path=@to WHERE path=@from", new { from, to }));

    internal static void ForgetInventory(string path) =>
        TryUse(db => db.Execute("DELETE FROM inventory WHERE path=@path", new { path }));
}
