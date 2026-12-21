param([switch]$Restart)

$ErrorActionPreference = "Stop"
# Windows PowerShell can inherit PowerShell 7's module search path from the launcher.
# Load this host's signing and process cmdlets before prompting or replacing files.
foreach ($module in "Microsoft.PowerShell.Security", "CimCmdlets") {
    Import-Module "$PSHOME\Modules\$module\$module.psd1" -Scope Local
}

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root

function Find-DotNet {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"),
        (Join-Path $env:ProgramFiles "dotnet\dotnet.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            return $candidate
        }
    }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }
    throw "dotnet was not found. Install the .NET 8 SDK, then run pack.cmd again."
}

function Get-SigningCertificate {
    $pfx = Join-Path $Root "icarus-save-backup-test.pfx"
    if (-not (Test-Path $pfx)) {
        throw "Code signing certificate was not found: $pfx"
    }

    $attempts = 3
    for ($i = 1; $i -le $attempts; $i++) {
        if ($i -eq 1 -and $env:ICARUS_SAVE_BACKUP_PFX_PASSWORD) {
            $password = ConvertTo-SecureString $env:ICARUS_SAVE_BACKUP_PFX_PASSWORD -AsPlainText -Force
        } else {
            $password = Read-Host "PFX password" -AsSecureString
        }

        try {
            return [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
                $pfx,
                $password,
                [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet
            )
        } catch {
            $wrongPassword = $_.Exception -is [System.Security.Cryptography.CryptographicException] -or
                $_.Exception.InnerException -is [System.Security.Cryptography.CryptographicException] -or
                $_.Exception.Message -match "network password is not correct|password"
            if (-not $wrongPassword -or $i -eq $attempts) {
                throw
            }

            Write-Host "The PFX password is incorrect. Try again ($i of $attempts)."
        }
    }
}

function Find-SignTool {
    $kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path $kits) {
        $found = Get-ChildItem -Path $kits -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) {
            return $found.FullName
        }
    }

    $cmd = Get-Command signtool -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    throw "signtool.exe was not found. Install the Windows SDK signing tools, then run pack.cmd again."
}

function Sign-BuildFile {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,
        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [Parameter(Mandatory = $true)]
        [string]$SignTool
    )

    if (-not (Test-Path $Path)) {
        throw "File to sign was not found: $Path"
    }

    Write-Host "Signing $Path"
    & $SignTool sign /sha1 $Certificate.Thumbprint /d "Icarus Save Backup" /fd SHA256 /td SHA256 /tr "http://timestamp.digicert.com" $Path
    if ($LASTEXITCODE -ne 0) {
        throw "Signing failed for $Path"
    }
}

function Stop-PackedApp {
    param([string]$ExePath)

    $stopped = $false
    Get-CimInstance Win32_Process -Filter "Name = 'IcarusSaveBackup.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ExecutablePath -and
            [string]::Equals($_.ExecutablePath, $ExePath, [StringComparison]::OrdinalIgnoreCase)
        } |
        ForEach-Object {
            Write-Host "Stopping running $($_.ExecutablePath) (PID $($_.ProcessId)) so pack can replace it."
            Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
            $stopped = $true
        }

    if ($stopped) {
        Start-Sleep -Seconds 1
    }
}

function Remove-OutputDir {
    param([string]$Path)

    if (-not (Test-Path $Path)) {
        return
    }

    $exe = Join-Path $Path "IcarusSaveBackup.exe"
    Stop-PackedApp -ExePath $exe

    $last = $null
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        try {
            Remove-Item $Path -Recurse -Force -ErrorAction Stop
            return
        } catch {
            $last = $_
            Stop-PackedApp -ExePath $exe
            Start-Sleep -Milliseconds 400
        }
    }

    throw "Could not clear $Path. Close Icarus Save Backup (tray icon) and run pack.cmd again. $($last.Exception.Message)"
}

function Install-AndRestart {
    param([string]$Staging, [string]$Destination)

    $exe = Join-Path $Destination "IcarusSaveBackup.exe"
    $previous = "$Staging.previous"
    $running = @(Get-CimInstance Win32_Process -Filter "Name = 'IcarusSaveBackup.exe'")
    if ($running.Count -gt 1 -or ($running.Count -eq 1 -and (
        $running[0].ExecutablePath -ne $exe -or !$running[0].CommandLine -or
        $running[0].CommandLine -match '--(backup-now|headless)\b'
    ))) {
        throw "Another copy, backup job or headless watcher is running. Close it before restarting."
    }

    if ($running.Count) {
        $tray = Get-Process -Id $running[0].ProcessId
        if ($tray.Path -ne $exe -or $tray.MainWindowHandle -ne 0) {
            throw "Close the Icarus Save Backup windows and leave only the tray icon, then retry."
        }
        Stop-Process -InputObject $tray -Force
        if (!$tray.WaitForExit(10000)) { throw "The tray app did not stop." }
    }

    $installed = $false
    try {
        if (Test-Path -LiteralPath $Destination) {
            [IO.Directory]::Move($Destination, $previous)
        }
        [IO.Directory]::Move($Staging, $Destination)
        $installed = $true
        $app = Start-Process -FilePath $exe -WorkingDirectory $Destination -PassThru
        if ($app.WaitForExit(3000)) { throw "The new tray app exited during startup." }
    } catch {
        if ($installed) { [IO.Directory]::Move($Destination, $Staging) }
        if (Test-Path -LiteralPath $previous) { [IO.Directory]::Move($previous, $Destination) }
        if ($running.Count) { Start-Process -FilePath $exe -WorkingDirectory $Destination }
        throw
    }
    if (Test-Path -LiteralPath $previous) {
        Remove-Item -LiteralPath $previous -Recurse -Force -ErrorAction Continue
    }
    Write-Host "Started $exe (PID $($app.Id))."
}

$dotnet = Find-DotNet
$csproj = Join-Path $Root "src\IcarusSaveBackup\IcarusSaveBackup.csproj"
$versionMatch = Select-String -Path $csproj -Pattern '<Version>([^<]+)</Version>' | Select-Object -First 1
$version = if ($versionMatch) { $versionMatch.Matches[0].Groups[1].Value } else { "1.1.0" }
$destination = Join-Path $Root "artifacts\IcarusSaveBackup"
$outDir = $destination
if ($Restart) {
    # The skill runs in its own interactive process. Always prompt there, before publishing.
    $env:ICARUS_SAVE_BACKUP_PFX_PASSWORD = $null
    $signTool = Find-SignTool
    $signingCert = Get-SigningCertificate
    $outDir = "$destination.$([guid]::NewGuid())"
} else {
    Remove-OutputDir -Path $outDir
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

try {
    $built = Get-Date -Format "yyyy-MM-dd HH:mm"
    Write-Host "Publishing self-contained win-x64 build $version ($built)..."
    & $dotnet publish $csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:PublishReadyToRun=true `
        -p:InformationalVersion="$version built $built" `
        -o $outDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed."
    }

    Get-ChildItem $outDir -Recurse -File | Unblock-File -ErrorAction SilentlyContinue

    if (!$Restart) {
        $signingCert = Get-SigningCertificate
        $signTool = Find-SignTool
    }
    $certStore = [System.Security.Cryptography.X509Certificates.X509Store]::new("My", "CurrentUser")
    $certStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try { $certStore.Add($signingCert) } finally { $certStore.Close() }

    foreach ($name in "IcarusSaveBackup.exe", "IcarusSaveBackup.dll") {
        $path = Join-Path $outDir $name
        Sign-BuildFile -Path $path -Certificate $signingCert -SignTool $signTool
        if ($Restart) {
            $signature = Get-AuthenticodeSignature -LiteralPath $path
            if ($signature.Status -ne "Valid" -or $signature.SignerCertificate.Thumbprint -ne $signingCert.Thumbprint) {
                throw "Signature verification failed for $name ($($signature.Status))."
            }
        }
    }

    if ($Restart) {
        Install-AndRestart -Staging $outDir -Destination $destination
    } else {
        Write-Host "Published: $outDir\IcarusSaveBackup.exe"
        Write-Host "Double-click that file. It stays in the tray and starts with Windows by default."
    }
} finally {
    if ($signingCert) { $signingCert.Dispose() }
    if ($Restart -and (Test-Path -LiteralPath $outDir)) {
        Remove-Item -LiteralPath $outDir -Recurse -Force -ErrorAction Continue
    }
}
