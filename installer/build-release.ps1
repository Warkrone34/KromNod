param(
    [string]$Version = "1.0.2",
    [switch]$RequireInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$Proj = Join-Path $RepoRoot "KromNod.csproj"
$Dist = Join-Path $RepoRoot "dist"
$Releases = Join-Path $RepoRoot "releases"

Write-Host "=== 1. Clean & Publish self-contained win-x64 ===" -ForegroundColor Cyan
if (Test-Path $Dist) { Remove-Item $Dist -Recurse -Force }
if (-not (Test-Path $Releases)) { New-Item -ItemType Directory -Path $Releases -Force | Out-Null }

dotnet publish $Proj -c Release -r win-x64 --self-contained true -p:Version=$Version -o $Dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Safety check: ensure zero kernel driver libraries leaked into package
$bad = Get-ChildItem -Path $Dist -Recurse | Where-Object { $_.Name -match 'LibreHardware|WinRing|HidSharp' }
if ($bad) { throw "Blocked: unexpected driver library found: $($bad.FullName -join ', ')" }

# Bundle 1-click installer/uninstaller & docs inside dist/
Copy-Item (Join-Path $RepoRoot "installer\Install.cmd") $Dist -Force
Copy-Item (Join-Path $RepoRoot "installer\Install-KromNod.ps1") $Dist -Force
Copy-Item (Join-Path $RepoRoot "installer\Uninstall-KromNod.ps1") $Dist -Force
Copy-Item (Join-Path $RepoRoot "LICENSE") $Dist -Force
Copy-Item (Join-Path $RepoRoot "THIRD_PARTY_NOTICES.txt") $Dist -Force
Copy-Item (Join-Path $RepoRoot "README.md") $Dist -Force
$distDocs = Join-Path $Dist "docs"
New-Item -ItemType Directory -Path $distDocs -Force | Out-Null
Copy-Item (Join-Path $RepoRoot "docs\GUIDE.md") $distDocs -Force

Write-Host "=== 2. Build Portable ZIP ===" -ForegroundColor Cyan
$ZipPath = Join-Path $Releases "KromNod-Portable-$Version-win-x64.zip"
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path (Join-Path $Dist "*") -DestinationPath $ZipPath -CompressionLevel Optimal
Write-Host "Created: $ZipPath" -ForegroundColor Green

Write-Host "=== 3. Build Inno Setup EXE (if ISCC.exe available) ===" -ForegroundColor Cyan
$IsccPaths = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
)
$Iscc = $IsccPaths | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $Iscc) {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { $Iscc = $cmd.Source }
}

if ($Iscc) {
    $Iss = Join-Path $RepoRoot "installer\KromNod.iss"
    & $Iscc "/DAppVersion=$Version" $Iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed." }
    Write-Host "Created Inno Setup installer in $Releases" -ForegroundColor Green
} else {
    if ($RequireInstaller) {
        throw "Inno Setup 6 (ISCC.exe) is required but was not found."
    }
    Write-Host "Note: Inno Setup 6 (ISCC.exe) not installed locally. Portable ZIP (with 1-click Install.cmd) is ready, and GitHub Actions (.github/workflows/release.yml) compiles KromNod-Setup-$Version.exe automatically on tag push." -ForegroundColor Yellow
}

Write-Host "=== 4. Generate SHA256SUMS.txt ===" -ForegroundColor Cyan
$SumFile = Join-Path $Releases "SHA256SUMS.txt"
$lines = Get-ChildItem -Path $Releases -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower()
    "$hash  $($_.Name)"
}
Set-Content -Path $SumFile -Value $lines -Encoding ASCII
Write-Host "Created: $SumFile" -ForegroundColor Green
Get-ChildItem -Path $Releases -File | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,1)}} | Format-Table -AutoSize
