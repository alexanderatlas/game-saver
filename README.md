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

Example zip name: `My_Prospect_2\IcarusSave_20260921_012404.zip`

Unchanged saves are skipped using a **content hash per prospect** (other prospects’ world files are ignored). History zips **cycle per prospect**: each prospect keeps up to the limit (default **80**) of **unflagged** zips. Flagged saves are never rotated out. Only the **active** prospect’s unflagged zips rotate; other prospects keep their own history. Loose zips left in the history root are moved into prospect folders on startup.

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
- **Backup now** — write a zip immediately
- **Icarus game saves management...** — history grouped by prospect in a tree. Each save shows date, alive/dead, size, and zip name. Check a save to flag it so rotation and bulk delete skip it. The right pane shows character, prospect, workshop, and account-wide stats for the selected zip. Drag the center divider to give the tree more room. Restore is blocked while Icarus is running. Restore copies current live files into `PlayerData\_IcarusSaveBackup\` first.
- **Open backup folder** — history zips
- **Open Icarus saves** — the live PlayerData folder
- **Settings** — folders, wait time, how many zips to keep, hold from the start
- **Start with Windows** — current-user Run key (no admin)
- **Exit**

Double-click the tray icon to open the backup folder.

## Backup notes and shortcuts

Right-click a backup under a prospect to flag it, add or edit a note, restore it, or delete just that backup. Restore and delete ask for confirmation. Unflag a backup before deleting it.

Notes appear in the list; hover over a row to read the full note and path. Save a blank note to remove it. A note does not change the flag: flag the backup to protect it from rotation. Notes are stored beside their backups as `IcarusSave_….zip.note.txt`, outside the ZIP, and are removed when the app deletes the backup.

## Tactical map

Open **Settings** from the tray menu and look for **Where to show the interactive map**:

- **Save management** — **Below the tabs** (default), **Above the tabs** or **To the right of the tabs**. Drag the divider to resize the map.
- **Lost items** — **To the right of the results** (default) or **Hide the map**. Hiding it gives the results and destinations the full window width.

Click **Save**, then open the window to use the new layout. Click **Expand** for a larger map, or click a sector to inspect its items and markers. Use the mouse wheel to zoom, the arrow keys to move, and **Home** to reset the view.

Selecting an inventory row highlights its location in that backup. Item history uses the snapshot before a loss and the destination snapshot for other changes. Lost items shows the first selected result's last known location, or its live location for **Still owned**. If the backup is gone, only a recorded grid square can be shown. Selecting a prospect heading instead of a backup shows a live overview.

The A1–P16 grid uses coordinates from the save. Triangles mark cave entrances. Biome colors are estimates based on nearby cave identifiers, not official terrain boundaries. Unsampled areas stay dark. The map has no water layer and does not modify saves.

### NPC and player bases

In **Inventory → Places & categories**, choose a base type or **All bases**. Search for a site name such as `Fisher` or combine it with a sector, for example `Fisher D4`. Selecting a stack highlights its sector and shows that stack first.

Use **Bases ▼** on the map to show or hide each type and its inventory. **B** marks a base. Small letters next to it show which other types share the sector. Zoom in to see names like `NPC/Farmer` or `Pre-built/Mo Cave` when space permits. Hover or click for the full list at any zoom.

- **BN · NPC base** (orange N) — a named NPC site such as the Farmer, Fisher or Hunter.
- **BS · Prebuilt** (purple S) — another saved structure, such as a mission outpost.
- **B · Player base (est.)** (green) — equipment linked to a building piece outside the recorded prebuilt structures. This estimates the type of base, not who owns the item.
- **B? · Unclassified** (gray ?) — no reliable site link. Nearby NPCs do not determine ownership.

Site labels use saved structure and object IDs, not proximity. These filters only affect Inventory and the map. They do not change item history, loss calculations or recovery destinations.

## Find an item

Open **Lost items** in save management. Enter part of the in-game name or save ID, choose a prospect and status, then press Enter. Use **Categories** to choose item types or **Select all**. Select **All prospects** to see matches across worlds.

- **Lost only** (default) shows quantities missing from the live prospect compared with the last snapshot containing the item. Moving items between player, mount and base does not by itself count as a loss.
- **Still owned** shows current locations, including items that have not been backed up yet.
- **All items** also shows **Unknown** when the live save is missing or unreadable. Location includes the container, pouch, mount and map grid when available.

**Include 3-year history** also searches the item change log for sightings beyond retained ZIPs. The log records changes, not full inventories. History-only results cannot restore an item. Double-click a result with an available ZIP to locate it in Explorer.

The first recoverable result is selected automatically. **Insert into** lists its live prospect's containers and free slots. Type a name such as `backpack` in **Filter destinations** to narrow the list. Ctrl+click to select multiple lost items from the same prospect. Close Icarus, check the destination and click **Insert selected** to review the confirmation.

## Restore

1. Close Icarus.
2. Tray menu → **Icarus game saves management...**
3. Expand a prospect, select a save, and click **Restore**. Check a save to **flag** it; flagged zips are kept through rotation and bulk delete until you uncheck them. **Delete** opens a menu (live Icarus files are never touched):
   - **Selected zip only** — the highlighted zip (refused if it is flagged)
   - **All unflagged zips for this prospect** — that prospect’s history except flagged saves
   - **All unflagged history** — every prospect except flagged saves

Restore is refused while `Icarus` or `Icarus-Win64-Shipping` is running. The app copies your current live files into:

`%LOCALAPPDATA%\Icarus\Saved\PlayerData\_IcarusSaveBackup\<timestamp>\`

Those safety copies also cycle (last **10**). Then the chosen zip is extracted over the live Steam ID folder.

To undo a restore, copy the files from that `_IcarusSaveBackup` timestamp folder back over the live Steam ID folder.

## Headless / one-shot

```bat
IcarusSaveBackup.exe --backup-now
IcarusSaveBackup.exe --headless
```

`--headless` is the same watcher without a tray icon (Task Scheduler or a leftover console). `--backup-now` does nothing if hold is on.

## Settings file

`%AppData%\IcarusSaveBackup\settings.json`

`HoldBackups` is the permanent hold switch. Check **Hold backups from the start** in Settings to launch without watching or zipping.

Log: `%AppData%\IcarusSaveBackup\backup.log`
