param(
    [switch]$CreateDesktopShortcut = $true,
    [switch]$EnableStartup = $false,
    [switch]$NoPrompt
)

$ErrorActionPreference = "Stop"
$Version = "1.1.1"
$AppName = "KromNod"
$SourceDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not (Test-Path (Join-Path $SourceDir "KromNod.exe"))) {
    # Support running directly from repo installer/ folder against dist/
    $candidate = Join-Path (Split-Path -Parent $SourceDir) "dist"
    if (Test-Path (Join-Path $candidate "KromNod.exe")) {
        $SourceDir = $candidate
    } else {
        Write-Error "KromNod.exe not found next to this script or in dist\."
    }
}

$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\KromNod"

Write-Host ""
Write-Host "==========================================" -ForegroundColor DarkYellow
Write-Host "  KromNod v$Version  -  Windows Installer" -ForegroundColor White
Write-Host "  Non-commercial use only (see LICENSE)" -ForegroundColor Gray
Write-Host "==========================================" -ForegroundColor DarkYellow
Write-Host ""
Write-Host "Install folder: $InstallDir" -ForegroundColor Cyan

if (-not $NoPrompt) {
    $ans = Read-Host "Enable Windows startup (tray)? [y/N]"
    if ($ans -match '^(y|Y|e|E)$') { $EnableStartup = $true }
}

# Gracefully close existing instance if running
Get-Process -Name "KromNod" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

if (-not (Test-Path $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}

Write-Host "Copying files..." -ForegroundColor Gray
Copy-Item -Path (Join-Path $SourceDir "*") -Destination $InstallDir -Recurse -Force

$ExePath = Join-Path $InstallDir "KromNod.exe"
$IconPath = Join-Path $InstallDir "Assets\KromNod.ico"
if (-not (Test-Path $IconPath)) { $IconPath = $ExePath }

$WshShell = New-Object -ComObject WScript.Shell

# Start Menu shortcut
$StartMenuPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\KromNod.lnk"
$SmLink = $WshShell.CreateShortcut($StartMenuPath)
$SmLink.TargetPath = $ExePath
$SmLink.WorkingDirectory = $InstallDir
$SmLink.IconLocation = $IconPath
$SmLink.Description = "KromNod - Universal RGB Sync"
$SmLink.Save()

# Desktop shortcut
if ($CreateDesktopShortcut) {
    $DesktopPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "KromNod.lnk"
    $DtLink = $WshShell.CreateShortcut($DesktopPath)
    $DtLink.TargetPath = $ExePath
    $DtLink.WorkingDirectory = $InstallDir
    $DtLink.IconLocation = $IconPath
    $DtLink.Description = "KromNod - Universal RGB Sync"
    $DtLink.Save()
}

# Startup registration (HKCU Run)
$RunKey = "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
if ($EnableStartup) {
    Set-ItemProperty -Path $RunKey -Name "KromNod" -Value "`"$ExePath`" --minimized"
} else {
    Remove-ItemProperty -Path $RunKey -Name "KromNod" -ErrorAction SilentlyContinue
}

# Windows Apps & Features Uninstall entry
$UninstallScript = Join-Path $InstallDir "Uninstall-KromNod.ps1"
$UninstallKey = "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\KromNod"
if (-not (Test-Path $UninstallKey)) {
    New-Item -Path $UninstallKey -Force | Out-Null
}
$SizeKb = [int][math]::Round(((Get-ChildItem $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum / 1KB), 0)
Set-ItemProperty -Path $UninstallKey -Name "DisplayName" -Value $AppName
Set-ItemProperty -Path $UninstallKey -Name "DisplayVersion" -Value $Version
Set-ItemProperty -Path $UninstallKey -Name "Publisher" -Value "Warkrone34"
Set-ItemProperty -Path $UninstallKey -Name "DisplayIcon" -Value $ExePath
Set-ItemProperty -Path $UninstallKey -Name "InstallLocation" -Value $InstallDir
Set-ItemProperty -Path $UninstallKey -Name "EstimatedSize" -Value $SizeKb -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoModify" -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoRepair" -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$UninstallScript`""

Write-Host ""
Write-Host "KromNod installed successfully!" -ForegroundColor Green
Write-Host "Start Menu & Desktop shortcuts created." -ForegroundColor Gray

if (-not $NoPrompt) {
    $launch = Read-Host "Launch KromNod now? [Y/n]"
    if ($launch -notmatch '^(n|N|h|H)$') {
        Start-Process -FilePath $ExePath -WorkingDirectory $InstallDir
    }
}
