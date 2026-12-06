# Builds the release files of DownScaler24K into release\DownScaler24K-v<version>:
#   DownScaler24K.exe            the app as one file (also what the self-update downloads)
#   DownScaler24K.exe.sha256     its checksum (the app refuses an update without it)
#   DownScaler24K-Setup-<v>.exe  the installer (needs Inno Setup 6: winget install JRSoftware.InnoSetup)
#   readme.md
# The version comes from Directory.Build.props. Usage:  .\tools\Build-Release.ps1 [-SkipTests]
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
$version = $props.Project.PropertyGroup.Version
$repo = $props.Project.PropertyGroup.UpdateRepo
$out = Join-Path $root "release\DownScaler24K-v$version"

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'tests\DownScaler24K.Core.Tests') -c Release -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed - no release built.' }
}

New-Item -ItemType Directory -Force $out | Out-Null
dotnet publish (Join-Path $root 'src\DownScaler24K.App') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:DebugSymbols=false -p:Version=$version -p:UpdateRepo=$repo -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$exe = Join-Path $out 'DownScaler24K.exe'
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
[IO.File]::WriteAllText("$exe.sha256", "$hash  DownScaler24K.exe", [Text.Encoding]::ASCII)
Copy-Item (Join-Path $root 'readme.md') $out -Force

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue).Source,
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it with: winget install JRSoftware.InnoSetup' }
& $iscc /Qp "/DAppVersion=$version" "/DSourceDir=$out" "/DOutputDir=$out" (Join-Path $root 'installer\DownScaler24K.iss')
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
"Version $version - checksum $hash"
