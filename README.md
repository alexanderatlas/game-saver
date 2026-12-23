# Icarus Save Backup

Standalone Windows tray app that watches your **Icarus** save folder and writes a **zip** into a separate history folder every time the game saves.

Icarus only keeps a short rolling `.backup` chain. This app keeps a longer dated history you can restore after a crash, a bad patch, or a ruined prospect.

## What it watches

Default watch folder:

`%LOCALAPPDATA%\Icarus\Saved\PlayerData`

That is where live character and prospect files live (for this machine, `...\PlayerData\76561198008560000\`). It ignores logs, crash dumps, and config churn.

A save usually writes several files at once (`MyProspect.json`, `Characters.json`, `Profile.json`, and others). The app waits **10 seconds** after the last write, then zips the live files.

Default backup folder (your Windows Documents folder, including OneDrive):

`Documents\IcarusSaveHistory`

Each ZIP, such as `IcarusSave_20260921_012404.zip`, contains the shared user data and **all worlds present at the time**. Backups live directly in the history folder. A change to any included file can trigger a backup. Identical snapshots are skipped.

**Settings → Unprotected ZIPs to keep** applies to the whole history. The default is **80 unprotected backups in total**, plus flagged and automatically protected backups. Each new backup rotates the oldest unprotected snapshots.

### Upgrading from prospect folders

On first use, the app combines the old prospect folders into one newest-first list. The newest unprotected backups up to the configured limit and all protected backups move to the history folder. Older unprotected ZIPs go to `_LegacyArchive\<old folder>\` with their notes, inventory files and protection records. The ZIP contents stay intact. Older ZIPs can contain fewer worlds.

**Open archive** in Save Management opens the older backups in Explorer. They stay outside regular rotation, inventory searches and bulk deletion. The archive still uses disk space. To bring an archived snapshot back, copy the ZIP and any matching companion files into the history folder. For an older ZIP with an external `.sha256.json` record, also copy that record from the archive's `Hashes` folder into the history folder's `Hashes` folder. Avoid replacing existing files. Refresh the list and flag the backup if you want to keep it.

### SHA-256 verification

Every new game save ZIP contains `Hashes/manifest.sha256.json`. It stores a SHA-256 checksum for each prospect, a separate checksum for **User data**, and the path and checksum of every save file. The app excludes the `Hashes` folder from restore choices and never copies it into PlayerData. Keep the backup folder outside the live Icarus save folder.

**To transfer a new save**, copy just the ZIP into the other computer's history folder. Keep the `IcarusSave_*.zip` naming pattern so it appears in Save Management. The checksum record travels with the ZIP even if you rename it. Notes, flags and protection records remain separate.

The app hashes the temporary snapshot before compression and checks the finished ZIP against its embedded record before publishing it. Restoring checks the file list and verifies all selected groups before copying or replacing live files. Lost-item recovery checks the source prospect too. A missing or unreadable record, changed file list or mismatched checksum stops the operation. Recover the backup from a trusted copy if verification fails.

Right-click a dated backup or one of its children and choose **Verify SHA-256** to check it without restoring. The report shows the group checksums, the date they were recorded and the location of the record.

**Older ZIPs** keep their external records, such as `Hashes\IcarusSave_20260921_012404.zip.sha256.json`. Keep both files together when transferring these backups. On first use, the app records an `ExistingZip` baseline for readable legacy ZIPs without records, including the separate archive. These checksums detect changes since that date. New records use `BeforeBackup`. The app moves external records with their ZIPs during consolidation and removes them when their ZIPs are rotated or deleted.

## Run

From this folder:

```bat
run.cmd
```

Or publish a self-contained exe that does not need a separate .NET install:

```bat
pack.cmd
```

That writes `artifacts\IcarusSaveBackup\` (small `IcarusSaveBackup.exe` plus runtime files, same layout as the SSH client) and Authenticode-signs the exe and app DLL with `icarus-save-backup-test.pfx`. `pack.cmd` asks for the PFX password, or set `ICARUS_SAVE_BACKUP_PFX_PASSWORD`. Windows SDK signing tools (`signtool`) must be installed. Keep the other files next to the exe.

Double-click the exe. A tray icon appears. Right-click the file → Properties → Digital Signatures to confirm the sign.

## Tray menu

- **Hold backups** — fully stop watching and writing zips. The setting is saved and still on after restart. The tray icon shows a pause badge while hold is on. **Backup now** is disabled while hold is on. Turning hold off writes a catch-up zip if the live save changed.
- **Backup now** — write a ZIP immediately if the save has changed
- **Back up database now...** — create and verify a compressed ZIP of the SQLite database while the app is running. Available with SQLite active and backups off hold.
- **Icarus game saves management...** — one dated list of snapshots. Expand a snapshot to see **User data** and its prospects. Each save shows date, alive/dead, size, and zip name. Check a save to flag it so rotation and bulk delete skip it. The right pane shows character, prospect, workshop, and account-wide stats for the selected zip. Drag the center divider to give the tree more room. Restore is blocked while Icarus is running. Restore copies current live files into `PlayerData\_IcarusSaveBackup\` first.
- **Open backup folder** — history zips
- **Open Icarus saves** — the live PlayerData folder
- **Settings** — folders, wait time, how many zips to keep, hold from the start
- **Start with Windows** — current-user Run key (no admin)
- **Exit**

Double-click the tray icon to open the backup folder.

## Backup notes and shortcuts

Right-click a dated backup to flag it, add or edit a note, restore it, or delete just that backup. Restore and delete ask for confirmation. Unflag a backup before deleting it.

Click the yellow speech bubble to read the backup note or edit your own text. The editor displays four lines and accepts 500 characters. A blank entry removes your text. Personal notes live beside the backup in `IcarusSave_….zip.note.txt`. Editing a note leaves all protection settings intact.

### Automatic protection

**Settings → Automatic protection** lets you toggle each rule. The app compares consecutive snapshots before rotation. It checks shared character events across the whole history and compares each world with its own previous state.

- By default it preserves the **previous** save when a character dies, a mount count drops or total item quantity in any one prospect drops by at least **30%**. Moving stacks between containers leaves the total unchanged. Using supplies can also cause a drop. Mount counts are compared by type, including mounts with empty saddlebags.
- It also preserves the **first backup of a prospect** and the **last changed save of a game session** by default. The watcher checks for game exit every 15 seconds. Session boundaries depend on the watcher observing Icarus running and exiting. One-shot backups skip session detection.
- Optional rules preserve the first save of a session, the save reaching a higher level tracker value, or the save before a drop in estimated player building pieces. Building and inventory losses share the percentage threshold.

**★ Auto** marks a temporarily protected backup. Open its note to see all reasons, such as “Last save before character death”. The reasons are stored in `.zip.auto.json` beside the ZIP and take no space from your personal note. The default limits are **20 auto-preserved saves in total** and **30 days**. A new backup enforces the count limit. Expiry or **Remove automatic protection** makes the save eligible for normal rotation and deletion, while the reason remains visible. A manual flag keeps it permanently until you remove the flag. All sidecars are removed with the ZIP.

### Search and filter backups

In Save Management, **Search** matches notes, automatic reasons, prospects, characters and ZIP names. **Item** checks the saved inventory for part of a name or ID, such as `Iron_Ore`. Combine either field with **Alive** or **Dead**, inclusive **From** and **To** dates, and the **Filters** menu for flagged, auto-preserved, restored or annotated saves. All selected criteria must match. **Clear** restores the full tree. Bulk deletion is disabled during filtering.

## Tactical map

Open **Settings** from the tray menu and look for **Where to show the interactive map**:

- **Save management** — **Below the tabs** (default), **Above the tabs** or **To the right of the tabs**. Drag the divider to resize the map.
- **Lost items** — **To the right of the results** (default) or **Hide the map**. Hiding it gives the results and destinations the full window width.

Click **Save**, then open the window to use the new layout. Use the mouse wheel to zoom in, then **hold the left mouse button and drag** to pan without changing the selected sector. Click a sector or use the arrow keys to inspect its items and markers. **Expand** fills the current tab with the map. Use **Back** or **Esc** to return with the same map view. Press **Home** to reset the view.

Selecting an inventory row highlights its location in that backup. Item history uses the snapshot before a loss and the destination snapshot for other changes. Lost items shows the first selected result's last known location, or its live location for **Still owned**. If the backup is gone, only a recorded grid square can be shown. Selecting a prospect under a backup shows that world’s saved map and limits Inventory to that world.

The A1–P16 grid uses coordinates from the save. Triangles mark cave entrances. Biome colors are estimates based on nearby cave identifiers, not official terrain boundaries. Unsampled areas stay dark. The map has no water layer and does not modify saves.

### NPC and player bases

In **Inventory → Places & categories**, choose a base type or **All bases**. Search for a site name such as `Fisher` or combine it with a sector, for example `Fisher D4`. Selecting a stack highlights its sector and shows that stack first.

Use **Bases ▼** to show or hide each type and its inventory. Hover over a green house for the building and equipment counts. Click to inspect the sector. To see each player building separately on the map and in the sector list, enable **Bases → Show individual buildings** (off by default).

- **Orange house** — an NPC base such as the Farmer, Fisher or Hunter.
- **Purple house** — another prebuilt structure such as a mission outpost.
- **Green house** — an estimated player settlement. Buildings connected by gaps of 100 meters or less share one house at their average position at every zoom level. Grouping does not change individual inventory locations.
- **Small gray dot** — unclassified equipment, grouped within about 25 meters for display only. This does not confirm a base or its owner.
- **Blue figure** — the player position recorded in the selected save. The icon uses the character's male or female head skin when identifiable, otherwise a neutral silhouette. No figure appears without a usable position.

Named houses use saved structure coordinates when available, otherwise the center of linked equipment. Site labels use saved structure and object IDs, not proximity. These filters only affect Inventory and the map. They do not change item history, loss calculations or recovery destinations.

## Find an item

Save management has two tabs. **Backups** keeps the backup tree, **Statistics**, **Inventory** and **Item history** together. Switch to **Lost items** to search the selected prospect. Switching back keeps your selected backup, filters and detail tab.

In **Inventory** or **Item history**, select one row and click **Find lost items** to search for that item in its prospect. You can also enter part of an in-game name or save ID in **Lost items**, choose a prospect and status, then press Enter. Use **Categories** to choose item types or **Select all**. Select **All prospects** to see matches across worlds.

- **Lost only** (default) shows quantities missing from the live prospect compared with the last snapshot containing the item. Moving items between player, mount and base does not by itself count as a loss.
- **Still owned** shows current locations, including items that have not been backed up yet.
- **All items** also shows **Unknown** when the live save is missing or unreadable. Location includes the container, pouch, mount and map grid when available.

**Include 3-year history** also searches the item change log for sightings beyond retained ZIPs. The log records changes, not full inventories. History-only results cannot restore an item. Select one result and click **View backup** to jump to its source in **Backups**, or double-click to locate the ZIP in Explorer.

The first recoverable result is selected automatically. **Insert into** lists its live prospect's containers and free slots. Type a name such as `backpack` in **Filter destinations** to narrow the list. Ctrl+click to select multiple lost items from the same prospect.

Close Icarus and click **Insert selected** at the bottom of **Lost items** to review the items, source backups and destination. If the save layout has changed, read the warning before deciding whether to accept the risk. **Confirm insert** creates a safety copy and edits the live prospect. **Cancel**, **Esc** or switching tabs cancels a pending review without changing the save.

## Restore

1. Close Icarus.
2. Tray menu → **Icarus game saves management...**
3. Click a dated backup to expand it. Choose **Restore all...** on the dated row to start with everything selected. For one component, select **User data** or a specific prospect underneath and click **Restore...**. You can also double-click a component or press Enter.
4. Adjust the checkboxes to restore any combination. **Select all** includes every group in this ZIP. **Clear** resets the selection.
5. Check the file list, click **Review restore...** and confirm the selection.

Each prospect includes its world file and any matching game backup copies in the ZIP. To roll back one world, check only that prospect. **User data** covers the save files outside the Prospects folder, including characters, profile, workshop inventory, loadouts, map exploration and character associations. Restoring it can affect progress and character links across worlds. Files from different dates may disagree about a character's current prospect.

Restore is blocked while Icarus is running. Before restoring, the app copies your current saves to a timestamped safety folder under PlayerData.

`%LOCALAPPDATA%\Icarus\Saved\PlayerData\_IcarusSaveBackup\<timestamp>\`

The app keeps the last **10** safety copies. It replaces or creates only the files shown in the selection. Unchecked files and worlds missing from the ZIP stay untouched.

To undo a restore, close Icarus and copy the affected files from the timestamped safety folder back to their matching locations under PlayerData.

### Flag or delete backups

Check a dated backup to **flag** the entire ZIP. Flagged ZIPs are kept through rotation and bulk deletion until you uncheck them. **Delete** is available only on dated rows. Live Icarus files and archived ZIPs stay untouched.

- **Selected zip only** — remove any manual flag and automatic protection first
- **All unprotected history** — remove all unprotected snapshots from the shared list

## Headless / one-shot

```bat
IcarusSaveBackup.exe --backup-now
IcarusSaveBackup.exe --headless
```

`--headless` is the same watcher without a tray icon (Task Scheduler or a leftover console). `--backup-now` does nothing if hold is on.

## SQLite storage

**Settings → SQLite storage and backups** groups the storage mode, daily backup schedule and number of copies to keep. With **Use SQLite for item history and inventory** enabled (the default), `%LocalAppData%\IcarusSaveBackup\icarus.db` is the primary store for inventory stacks, base labels, item changes and the last inventory used for comparisons. If it is missing, the tray app offers to create it. Choose **No** for file mode this session. Headless and one-shot runs use an existing database but never prompt or create one.

The first run upgrades the old SQLite index, imports existing history and loads inventories for retained ZIPs in the background. Interrupted imports resume on startup. Existing `.items.json`, `item-history.jsonl` and `item-history-state.json` files are left in place during migration. New backups in SQLite mode do not generate those files. Inventory rows are removed when the app deletes a ZIP; item history retains its separate three-year limit.

History for rotated backups may exist only in SQLite. ZIP restoration and settings remain independent of the database. If SQLite is disabled or cannot open, the app uses file mode and database-only history is unavailable. Changes to the storage mode take effect after restart. When re-enabled, SQLite imports new file-mode records without replacing database-only history.

### Database backups

With SQLite enabled, the app saves one compressed database backup per local calendar day in `DatabaseBackups\icarus-YYYY-MM-DD.db.zip` under the configured backup folder. It checks after startup import, hourly while running, and after a one-shot backup. **Daily copies to keep** defaults to **7**. Hold pauses database backups too.

**Back up database now...** creates a separate timestamped `icarus-manual-*.db.zip` that daily retention leaves alone. Each ZIP contains a single `icarus.db`. The app uses SQLite's online backup API, checks the snapshot, then compares its SHA-256 hash with the decompressed contents before publishing the ZIP. It also compresses earlier daily and manual `.db` backups in this folder, removing the original only after verification. Failed conversions leave the original intact. Failures are logged in `backup.log`. These copies cover inventory and item history. Keep your game save ZIPs, any legacy hash records, notes and protection files as well.

To recover, extract `icarus.db` from the desired ZIP into a temporary folder. Close the tray app and any headless watcher. Move the current `%LocalAppData%\IcarusSaveBackup\icarus.db` and any matching `-wal`, `-shm` or `-journal` files together to a separate folder for safekeeping. Copy the extracted `icarus.db` into the original location and restart with SQLite enabled. Restoring an older snapshot can lose newer database-only changes.

## Settings file

`%AppData%\IcarusSaveBackup\settings.json`

`HoldBackups` is the permanent hold switch. Check **Hold backups from the start** in Settings to launch without watching or zipping.

Log: `%AppData%\IcarusSaveBackup\backup.log`
