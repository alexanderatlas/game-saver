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

## Find an item

Open **Lost items** in save management. Choose categories (or **All**) and places, enter part of the in-game name or save ID, then press Enter. Select **All prospects** to see matches across worlds.

- **Lost only** (default) shows quantities missing from the live prospect compared with the last snapshot containing the item. Moving items between player, mount and base does not by itself count as a loss.
- **Still owned** shows current locations, including items that have not been backed up yet.
- **All items** also shows **Unknown** when the live save is missing or unreadable. Location includes the container, pouch, mount and map grid when available.

**Include historical records (3 years)** also searches the item change log for sightings beyond retained ZIPs. The log records changes, not full inventories. History-only results cannot restore an item. Double-click a result with an available ZIP to locate it in Explorer. Only lost items from one prospect with available source ZIPs can be inserted; close Icarus first.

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
