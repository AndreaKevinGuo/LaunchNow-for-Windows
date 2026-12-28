# One-click build script for LaunchNow for Windows release packages:
# Produces BOTH:
#   1. Standalone Installer : Release\LaunchNow_Setup_<Version>_x64.exe
#   2. Portable ZIP         : Release\LaunchNow_Portable_<Version>_x64.zip
#      Clean portable layout (at ZIP root):
#        LaunchNow.exe   (lightweight top-level launcher with app icon)
#        app\            (all internal WinUI / .NET runtime files)
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$CsprojPath = Join-Path $ProjectRoot "LaunchNow.csproj"
$PublishDir = Join-Path $ProjectRoot "publish\win-x64"
$OutputDir = Join-Path $ProjectRoot "Release"

# Read version directly from LaunchNow.csproj so Setup & Portable filenames always stay in sync
[xml]$csproj = Get-Content $CsprojPath -Encoding UTF8
$AppVersion = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1).Trim()
if ([string]::IsNullOrWhiteSpace($AppVersion)) {
    throw "Could not read <Version> from $CsprojPath"
}

Write-Host "==> Publishing trimmed self-contained win-x64 build (v$AppVersion)..." -ForegroundColor Cyan
if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
dotnet publish $CsprojPath `
    -c $Configuration `
    -r win-x64 `
    -p:Platform=x64 `
    -p:SelfContained=true `
    -p:WindowsAppSDKSelfContained=true `
    -p:PublishTrimmed=true `
    -p:BuiltInComInteropSupport=true `
    -p:DebuggerSupport=false `
    -p:EnableUnsafeBinaryFormatterSerialization=false `
    -p:EnableUnsafeUTF7Encoding=false `
    -p:EventSourceSupport=false `
    -p:HttpActivityPropagationSupport=false `
    -p:MetadataUpdaterSupport=false `
    -p:UseSystemResourceKeys=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Copy WinUI 3 compiled XBF & PRI artifacts emitted to bin\...\win-x64 (dotnet publish -o omits them)
$BinWinX64 = Join-Path $ProjectRoot "bin\x64\$Configuration\net10.0-windows10.0.22621.0\win-x64"
Copy-Item (Join-Path $BinWinX64 "App.xbf") $PublishDir -Force
Copy-Item (Join-Path $BinWinX64 "LaunchNow.pri") $PublishDir -Force
Copy-Item (Join-Path $BinWinX64 "Views") $PublishDir -Recurse -Force

# Remove standalone crash-dump / symbol tools not needed at runtime
foreach ($pattern in @("createdump.exe", "mscordaccore*.dll", "mscordbi.dll", "Microsoft.DiaSymReader.Native.amd64.dll")) {
    Get-ChildItem $PublishDir -Filter $pattern -File -ErrorAction SilentlyContinue | Remove-Item -Force
}

# Keep only English & Chinese WinUI satellite locales (plus Views/Assets/WinUI resources) to keep packages compact
$keepDirs = @("Assets", "Views", "Microsoft.UI.Xaml", "en-us", "en-GB", "zh-CN", "zh-TW")
Get-ChildItem $PublishDir -Directory | Where-Object { $keepDirs -notcontains $_.Name } | Remove-Item -Recurse -Force

New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$unpackedFiles = Get-ChildItem $PublishDir -Recurse -File
$unpackedMB = [Math]::Round(($unpackedFiles | Measure-Object Length -Sum).Sum / 1MB, 2)
Write-Host "==> Published payload: $unpackedMB MB ($($unpackedFiles.Count) files)" -ForegroundColor DarkCyan

# 1. Build lightweight top-level Portable launcher stub (LaunchNow.exe -> app\LaunchNow.exe)
$cscPath = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $cscPath)) {
    throw "Built-in .NET Framework csc.exe not found at $cscPath"
}
$stubBuildDir = Join-Path $env:TEMP "LaunchNow_PortableStub"
if (Test-Path $stubBuildDir) { Remove-Item $stubBuildDir -Recurse -Force }
New-Item -ItemType Directory -Path $stubBuildDir -Force | Out-Null

$stubAsmInfo = Join-Path $stubBuildDir "AssemblyInfo.cs"
@"
using System.Reflection;
[assembly: AssemblyTitle("LaunchNow")]
[assembly: AssemblyDescription("LaunchNow for Windows Portable Launcher")]
[assembly: AssemblyProduct("LaunchNow")]
[assembly: AssemblyCompany("Kevin Guo")]
[assembly: AssemblyVersion("$AppVersion.0")]
[assembly: AssemblyFileVersion("$AppVersion.0")]
"@ | Set-Content -Path $stubAsmInfo -Encoding UTF8

$stubExe = Join-Path $stubBuildDir "LaunchNow.exe"
$stubSource = Join-Path $PSScriptRoot "PortableLauncher.cs"
$iconFile = Join-Path $ProjectRoot "Assets\LaunchNow.ico"
Write-Host "==> Compiling clean Portable top-level launcher stub..." -ForegroundColor Cyan
& $cscPath /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$iconFile" "/out:$stubExe" $stubSource $stubAsmInfo
if ($LASTEXITCODE -ne 0) { throw "csc.exe failed compiling PortableLauncher.cs with exit code $LASTEXITCODE" }

# 2. Package Portable ZIP (directly at ZIP root — no extra nested folder):
#    LaunchNow.exe  (single clean entry point at root!)
#    app/...        (all internal runtime & DLL files tucked cleanly inside)
$PortableZipName = "LaunchNow_Portable_${AppVersion}_x64.zip"
$PortableZipPath = Join-Path $OutputDir $PortableZipName
Write-Host "==> Creating Portable ZIP ($PortableZipName)..." -ForegroundColor Cyan
if (Test-Path $PortableZipPath) { Remove-Item $PortableZipPath -Force }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$publishRootFull = (Resolve-Path $PublishDir).Path
$zip = [System.IO.Compression.ZipFile]::Open($PortableZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $zip,
        $stubExe,
        "LaunchNow.exe",
        [System.IO.Compression.CompressionLevel]::Optimal
    ) | Out-Null

    foreach ($file in $unpackedFiles) {
        $rel = $file.FullName.Substring($publishRootFull.Length).TrimStart('\', '/')
        $entryName = ("app/" + ($rel -replace '\\', '/'))
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip,
            $file.FullName,
            $entryName,
            [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
}
finally {
    $zip.Dispose()
    if (Test-Path $stubBuildDir) { Remove-Item $stubBuildDir -Recurse -Force -ErrorAction SilentlyContinue }
}

# 3. Compile Standalone Installer with Inno Setup 6
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup"
}

Write-Host "==> Compiling Standalone Installer with Inno Setup 6..." -ForegroundColor Cyan
& $iscc "/DMyAppVersion=$AppVersion" "/DSourceDir=$PublishDir" "/DOutputDir=$OutputDir" (Join-Path $PSScriptRoot "LaunchNow.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

Write-Host "==> Release packages ready in $OutputDir" -ForegroundColor Green
Get-ChildItem $OutputDir -File | Where-Object { $_.Name -like "LaunchNow_*_${AppVersion}_x64.*" } |
    Select-Object Name, @{N='SizeMB';E={[Math]::Round($_.Length/1MB,2)}}, FullName |
    Format-Table -AutoSize
