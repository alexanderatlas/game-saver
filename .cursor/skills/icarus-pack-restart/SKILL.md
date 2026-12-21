---
name: icarus-pack-restart
description: Packages, signs and restarts the Icarus Save Backup Windows tray app. Use when explicitly asked to rebuild and relaunch the local signed app with a fresh PFX password.
disable-model-invocation: true
---

# Pack and restart Icarus Save Backup

Run `/icarus-pack-restart` from this project's root on Windows. This targets the backup utility only. Do not restart the game, restore saves, commit, push or create a release.

1. Check that `pack.ps1` and `icarus-save-backup-test.pfx` exist (do not open the PFX). The packer needs the .NET 8 SDK and Windows SDK SignTool. Check for another pack in progress. Record the current `IcarusSaveBackup` process ID, path and start time if running.
2. Tell the user to finish any backup or restore, close the app's windows, and enter the PFX password **only at the masked prompt in the new PowerShell window**. The old tray process will be stopped after signing. Never request the password in chat or put it in a command, file, log or environment variable.
3. Execute this block from the repo root. Keep the shell job alive while the user enters the password. Wait for the packer process only; `Start-Process -Wait` can also wait for the new tray app.

```powershell
$pack = Start-Process powershell.exe -WorkingDirectory $PWD.Path -PassThru -ArgumentList @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command',
    'try { & ./pack.ps1 -Restart } catch { Write-Host $_ -ForegroundColor Red; [void](Read-Host ''Press Enter to close''); exit 1 }'
)
$pack.WaitForExit()
if ($pack.ExitCode -ne 0) { throw "Packaging stopped (exit $($pack.ExitCode))." }
```

4. Verify exactly one new `IcarusSaveBackup` process is running from `artifacts/IcarusSaveBackup/IcarusSaveBackup.exe`. Check `Get-AuthenticodeSignature` on that EXE and its sibling `IcarusSaveBackup.dll` for `Valid` and matching signer thumbprints. Report the version, PID and executable path.

On cancellation or failure, check whether the prior app is still running and report the result. Never retry with plain `pack.cmd`: it clears the live output before signing. If no interactive window is available, have the user run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./pack.ps1 -Restart` locally, then verify as above.
