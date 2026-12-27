# One-click build script for LaunchNow for Windows v1.0.1 standalone installer
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$PublishDir = Join-Path $ProjectRoot "publish\win-x64"
$OutputDir = Join-Path $ProjectRoot "Release"

Write-Host "==> Publishing self-contained win-x64 build..." -ForegroundColor Cyan
if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
dotnet publish (Join-Path $ProjectRoot "LaunchNow.csproj") `
    -c $Configuration `
    -r win-x64 `
    -p:Platform=x64 `
    -p:SelfContained=true `
    -p:WindowsAppSDKSelfContained=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PublishDir

# Copy WinUI 3 compiled XBF & PRI artifacts emitted to bin\...\win-x64 (dotnet publish -o omits them)
$BinWinX64 = Join-Path $ProjectRoot "bin\x64\$Configuration\net10.0-windows10.0.22621.0\win-x64"
Copy-Item (Join-Path $BinWinX64 "App.xbf") $PublishDir -Force
Copy-Item (Join-Path $BinWinX64 "LaunchNow.pri") $PublishDir -Force
Copy-Item (Join-Path $BinWinX64 "Views") $PublishDir -Recurse -Force

# Keep only English & Chinese WinUI satellite locales to keep installer compact
$keepDirs = @("Assets", "Microsoft.UI.Xaml", "en-us", "en-GB", "zh-CN", "zh-TW")
Get-ChildItem $PublishDir -Directory | Where-Object { $keepDirs -notcontains $_.Name } | Remove-Item -Recurse -Force

$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup"
}

Write-Host "==> Compiling installer with Inno Setup 6..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
& $iscc "/DSourceDir=$PublishDir" "/DOutputDir=$OutputDir" (Join-Path $PSScriptRoot "LaunchNow.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Host "==> Installer ready in $OutputDir" -ForegroundColor Green
Get-ChildItem $OutputDir -Filter "LaunchNow_Setup_*.exe" | Select-Object Name, @{N='SizeMB';E={[Math]::Round($_.Length/1MB,2)}}, FullName
