$ErrorActionPreference = "Stop"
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

$dotnet = Find-DotNet
$csproj = Join-Path $Root "src\IcarusSaveBackup\IcarusSaveBackup.csproj"
$versionMatch = Select-String -Path $csproj -Pattern '<Version>([^<]+)</Version>' | Select-Object -First 1
$version = if ($versionMatch) { $versionMatch.Matches[0].Groups[1].Value } else { "1.1.0" }
$outDir = Join-Path $Root "artifacts\IcarusSaveBackup"
Remove-OutputDir -Path $outDir
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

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

$signingCert = Get-SigningCertificate
$certStore = [System.Security.Cryptography.X509Certificates.X509Store]::new("My", "CurrentUser")
$certStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
$certStore.Add($signingCert)
$certStore.Close()
$signTool = Find-SignTool
@(
    "IcarusSaveBackup.exe",
    "IcarusSaveBackup.dll"
) | ForEach-Object {
    Sign-BuildFile -Path (Join-Path $outDir $_) -Certificate $signingCert -SignTool $signTool
}

Write-Host ""
Write-Host "Published: $outDir\IcarusSaveBackup.exe"
Write-Host "Double-click that file. It stays in the tray and starts with Windows by default."
