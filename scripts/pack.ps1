param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$pkg = Join-Path $root 'package'
$manifestPath = Join-Path $pkg 'manifest.json'
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$version = $manifest.version_number
$name = $manifest.name

$csproj = Get-Content (Join-Path $root 'ClimbTogether.csproj') -Raw
if ($csproj -notmatch '<Version>([^<]+)</Version>') { throw "ClimbTogether.csproj has no <Version>" }
if ($Matches[1] -ne $version) { throw "csproj Version $($Matches[1]) != manifest version $version" }
if ($manifest.description.Length -gt 250) { throw "manifest description is $($manifest.description.Length) chars (max 250)" }

if (-not $SkipBuild) {
    Write-Host "Building Release..."
    & dotnet build (Join-Path $root 'ClimbTogether.csproj') -c Release -p:IncludeDev=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
}

$dll = Join-Path $root 'bin\Release\ClimbTogether.dll'
if (-not (Test-Path $dll)) { throw "Missing $dll" }
if ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll)).Contains("ClimbTogether.Dev`0")) { throw "$dll was built with src/Dev (IncludeDev=true); rebuild without -SkipBuild" }

$icon = Join-Path $pkg 'icon.png'
if (-not (Test-Path $icon)) {
    Write-Host "icon.png missing, generating..."
    & (Join-Path $PSScriptRoot 'make-icon.ps1') -Out $icon
}

$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$plugins = Join-Path $stage 'plugins'
New-Item -ItemType Directory -Force -Path $plugins | Out-Null
Copy-Item $dll $plugins
foreach ($f in @('manifest.json', 'README.md', 'CHANGELOG.md', 'icon.png')) {
    $src = Join-Path $pkg $f
    if (-not (Test-Path $src)) { throw "Missing package file $src" }
    Copy-Item $src $stage
}

$models = Join-Path $root 'models'
foreach ($model in Get-ChildItem $models -Directory -ErrorAction SilentlyContinue) {
    $json = Join-Path $model.FullName 'character.json'
    if (-not (Test-Path $json)) { continue }
    $bundle = (Get-Content $json -Raw | ConvertFrom-Json).bundle
    if (-not $bundle -or -not (Test-Path (Join-Path $model.FullName $bundle))) { throw "Character $($model.Name) has no bundle next to character.json" }
    $target = Join-Path $plugins "characters\$($model.Name)"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item $json, (Join-Path $model.FullName $bundle) $target
    Write-Host "Character $($model.Name) packed"
}

foreach ($kind in @('perks', 'trinkets')) {
    $art = Join-Path $root "assets\$kind"
    if (-not (Get-ChildItem $art -Filter *.png -ErrorAction SilentlyContinue)) { continue }
    $target = Join-Path $plugins "assets\$kind"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item (Join-Path $art '*.png') $target
    Write-Host "Art $kind packed"
}

$zip = Join-Path $dist "$name-$version.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem $stage -Recurse -File) {
        $entry = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }
Remove-Item -Recurse -Force $stage
Write-Host "Packed $zip"
