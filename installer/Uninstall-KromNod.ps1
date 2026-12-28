param(
    [switch]$RemoveUserData = $false,
    [switch]$NoPrompt
)

$ErrorActionPreference = "SilentlyContinue"
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\KromNod"
$AppDataDir = Join-Path $env:APPDATA "KromNod"

if (-not $NoPrompt) {
    $confirm = Read-Host "Uninstall KromNod from $InstallDir? [Y/n]"
    if ($confirm -match '^(n|N|h|H)$') { exit 0 }
}

Get-Process -Name "KromNod" | Stop-Process -Force
Start-Sleep -Milliseconds 400

Remove-ItemProperty -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "KromNod"
schtasks.exe /delete /tn "KromNodAutoStart" /f 2>$null | Out-Null
Remove-Item -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\KromNod" -Recurse -Force
Remove-Item -Path (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\KromNod.lnk") -Force
Remove-Item -Path (Join-Path ([Environment]::GetFolderPath("Desktop")) "KromNod.lnk") -Force

if (-not $NoPrompt -and (Test-Path $AppDataDir)) {
    $wipe = Read-Host "Also delete saved presets & device list in %APPDATA%\KromNod? [y/N]"
    if ($wipe -match '^(y|Y|e|E)$') { $RemoveUserData = $true }
}

if ($RemoveUserData -and (Test-Path $AppDataDir)) {
    Remove-Item -Path $AppDataDir -Recurse -Force
}

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
}

Write-Host "KromNod has been uninstalled." -ForegroundColor Green
