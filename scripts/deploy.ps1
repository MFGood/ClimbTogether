param(
    [string]$Configuration = 'Release',
    [string]$ProfileDir = (Join-Path $env:APPDATA 'r2modmanPlus-local\WhiteKnuckle\profiles\game')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path $ProfileDir)) { throw "Profile not found: $ProfileDir" }

$running = Get-Process -Name 'White Knuckle' -ErrorAction SilentlyContinue
if ($running) { Write-Warning "White Knuckle is running ($($running.Count) instance(s)); the DLL copy may fail while it is loaded." }

& dotnet build (Join-Path $root 'ClimbTogether.csproj') -c $Configuration -p:IncludeDev=true
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$out = Join-Path $root "bin\$Configuration"
$dest = Join-Path $ProfileDir 'BepInEx\plugins\ClimbTogether'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $out 'ClimbTogether.dll'), (Join-Path $out 'ClimbTogether.pdb') $dest -Force
foreach ($model in Get-ChildItem (Join-Path $root 'models') -Directory -ErrorAction SilentlyContinue) {
    $json = Join-Path $model.FullName 'character.json'
    if (-not (Test-Path $json)) { continue }
    $bundle = (Get-Content $json -Raw | ConvertFrom-Json).bundle
    if (-not $bundle -or -not (Test-Path (Join-Path $model.FullName $bundle))) { Write-Warning "Character $($model.Name) has no bundle next to character.json, skipped"; continue }
    $target = Join-Path $dest "characters\$($model.Name)"
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item $json, (Join-Path $model.FullName $bundle) $target -Force
    Write-Host "Character $($model.Name) deployed"
}
foreach ($kind in @('perks', 'trinkets')) {
    $art = Join-Path $root "assets\$kind"
    if (-not (Get-ChildItem $art -Filter *.png -ErrorAction SilentlyContinue)) { continue }
    $target = Join-Path $dest "assets\$kind"
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Join-Path $art '*.png') $target -Force
}
Write-Host "ClimbTogether deployed to $dest"
