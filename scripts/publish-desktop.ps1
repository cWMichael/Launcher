# cyber-Wear Tools Launcher 2.0 - Release-Publish + Desktop-Verknuepfungen
# Voraussetzung: .NET 8 SDK (dotnet --version)

$ErrorActionPreference = 'Stop'

$ProjectRoot = Split-Path -Parent $PSScriptRoot
$PublishDir = Join-Path $ProjectRoot 'publish\win-x64'
$ExeName = 'CyberWearLauncher.exe'
$ExePath = Join-Path $PublishDir $ExeName
$DesktopDir = [Environment]::GetFolderPath('Desktop')
$PrimaryLink = Join-Path $DesktopDir 'cyber-Wear Launcher 2.0.lnk'
$LegacyLink = Join-Path $DesktopDir 'cyberFlow.lnk'

Set-Location $ProjectRoot

Write-Host '=== cyber-Wear Tools Launcher 2.0 - Release Publish ===' -ForegroundColor Cyan

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw 'dotnet.exe nicht im PATH. .NET 8 SDK installieren.'
}

Write-Host 'Beende laufende Launcher-Instanzen...' -ForegroundColor DarkGray
Get-Process -Name 'CyberWearLauncher' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

if (Test-Path $ExePath) {
    try {
        Remove-Item -LiteralPath $ExePath -Force -ErrorAction Stop
    }
    catch {
        Write-Host 'WARN: Alte EXE noch gesperrt - bitte alle Launcher-Fenster schliessen und Skript erneut starten.' -ForegroundColor Yellow
        throw
    }
}

dotnet publish CyberWearLauncher.csproj `
    -c Release `
    -r win-x64 `
    --self-contained false `
    /p:PublishSingleFile=true `
    -o $PublishDir

if (-not (Test-Path $ExePath)) {
    throw "Publish fehlgeschlagen: $ExePath nicht gefunden."
}

$version = (Get-Item $ExePath).VersionInfo.ProductVersion
Write-Host "OK: $ExePath (Version $version)" -ForegroundColor Green

function Set-LauncherShortcut {
    param([string]$LinkPath, [string]$TargetExe)
    $wsh = New-Object -ComObject WScript.Shell
    $shortcut = $wsh.CreateShortcut($LinkPath)
    $shortcut.TargetPath = $TargetExe
    $shortcut.WorkingDirectory = $PublishDir
    $shortcut.Description = 'cyber-Wear Tools Launcher 2.0'
    $shortcut.IconLocation = "$TargetExe,0"
    $shortcut.Save()
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) | Out-Null
}

Set-LauncherShortcut -LinkPath $PrimaryLink -TargetExe $ExePath
Set-LauncherShortcut -LinkPath $LegacyLink -TargetExe $ExePath

Write-Host "OK: $PrimaryLink" -ForegroundColor Green
Write-Host "OK: $LegacyLink (Legacy auf 2.0)" -ForegroundColor Green
Write-Host ''
Write-Host 'Start: Desktop-Verknuepfung cyber-Wear Launcher 2.0' -ForegroundColor Yellow
Write-Host ''
