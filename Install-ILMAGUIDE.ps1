param(
    [Parameter(Mandatory)][string]$Phoenix,
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'ILMAGUIDE'),
    [string]$NodeExe = (Get-Command node.exe -ErrorAction Stop).Source
)
$ErrorActionPreference = 'Stop'
$Phoenix = (Resolve-Path -LiteralPath $Phoenix).Path
$NodeExe = (Resolve-Path -LiteralPath $NodeExe).Path
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new destination.' }
$source = Join-Path $Phoenix 'data/live/mods/external/phoenix.shinra'
$assets = @{
    'Tera.Core.dll' = '9D30F6C4CD1376F597C7D999BC85FFBA4CB60ECA82622D84FC12872BEEB1D487'
    'Newtonsoft.Json.dll' = '72CF291D4BAB0EDD08A9B07C6173E1E7AD1ABB7AB727FD7044BF6305D7515661'
    'resources/data/opcodes/protocol.376012.map' = '47AC334A8B2496EB4FC6B1D81DE1D4C9BE9DAE7C063C2DA904C330F02EAD072B'
}
foreach ($asset in $assets.Keys) {
    $file = Join-Path $source $asset
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required Phoenix file is missing: $asset" }
    if ((Get-FileHash -LiteralPath $file).Hash -ne $assets[$asset]) { throw "Unsupported Phoenix file version: $asset" }
}
$work = Join-Path $env:TEMP ('ilmaguide-install-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $work 'app'
$guide = Join-Path $bundle 'guide'
New-Item -ItemType Directory -Path $bundle, $guide, "$guide/mods", "$guide/bin", "$guide/node_modules", "$bundle/catalog/world_map" -Force | Out-Null
function Get-PinnedSource([string]$Repository, [string]$Revision, [string]$Name) {
    $checkout = Join-Path $work $Name
    git init --quiet $checkout
    if ($LASTEXITCODE) { throw "Could not initialize $Repository" }
    git -C $checkout fetch --quiet --depth 1 "https://github.com/$Repository.git" $Revision
    if ($LASTEXITCODE) { throw "Could not download $Repository" }
    git -C $checkout checkout --quiet --detach FETCH_HEAD
    if ($LASTEXITCODE -or (git -C $checkout rev-parse HEAD) -ne $Revision) { throw "Unexpected revision for $Repository" }
    return $checkout
}
function Copy-SourceFiles($From, $To) {
    New-Item -ItemType Directory -Force $To | Out-Null
    Get-ChildItem -LiteralPath $From -Force | Where-Object Name -ne '.git' |
        Copy-Item -Destination $To -Recurse
}
$toolbox = Get-PinnedSource 'tera-toolbox/tera-toolbox' '82becf7d099331a221180c24181ad7c2eb7ea2bd' 'toolbox'
$hsdn = Get-PinnedSource 'hsdn/tera-guide' 'af7e8fc7fec8528e2bc9fbe499bd548f0148e23d' 'hsdn'
$core = Get-PinnedSource 'hsdn/tera-guide-core' 'ec5e34f72aaa741187e18630cab5a21d882a1440' 'core'
$library = Get-PinnedSource 'tera-toolbox-mods/library' '83c618b82d5ba74ce19fa61d1921b0daddb018d8' 'library'
$command = Get-PinnedSource 'tera-private-toolbox/command' '98145d05a28e0493fdc2a7d9babe48e08b7a7b53' 'command'
$gameState = Get-PinnedSource 'tera-private-toolbox/tera-game-state' '8f4fbd6c9815bee7c35ea04af2884aa7d870b67d' 'game-state'
Copy-SourceFiles $hsdn "$guide/mods/tera-guide"
Copy-SourceFiles $core "$guide/mods/tera-guide-core"
Copy-SourceFiles $library "$guide/mods/library"
Copy-SourceFiles $command "$guide/mods/command"
Copy-SourceFiles $gameState "$guide/mods/tera-game-state"
foreach ($name in 'binary-search','tera-data-parser','tera-mod-management','tera-network-proxy','tera-toolbox-mui','tera-vec3') {
    Copy-SourceFiles "$toolbox/node_modules/$name" "$guide/node_modules/$name"
}
foreach ($name in 'mod.js','mod-manager.js','mod-legacy-wrapper.js') {
    Copy-Item -LiteralPath "$toolbox/bin/$name" -Destination "$guide/bin"
}
Copy-SourceFiles "$toolbox/data" "$guide/data"
Copy-SourceFiles "$PSScriptRoot/GuideHost" $guide
Copy-Item -LiteralPath $NodeExe -Destination "$guide/node.exe"
foreach ($asset in $assets.Keys) { Copy-Item -LiteralPath (Join-Path $source $asset) -Destination $bundle }
Copy-Item -LiteralPath "$source/resources/data/default-dungeon-defs.tsv" -Destination "$bundle/catalog"
Copy-Item -LiteralPath "$source/resources/data/dungeons" -Destination "$bundle/catalog" -Recurse
Copy-Item -LiteralPath "$source/resources/data/world_map/world_map-EU-EN.xml" -Destination "$bundle/catalog/world_map"
& "$guide/node.exe" "$guide/prepare-data.cjs" "$guide/data/data.json" "$bundle/protocol.376012.map"
if ($LASTEXITCODE) { throw 'Could not prepare Phoenix protocol metadata' }
& "$guide/node.exe" "$guide/prepare-guide.cjs" $guide
if ($LASTEXITCODE) { throw 'Could not prepare Guide modules' }
& "$guide/node.exe" "$guide/rk9.test.cjs"
if ($LASTEXITCODE) { throw 'RK-9 HM guide check failed' }
foreach ($name in 'ILMAGUIDE','Consumer','Overlay') {
    dotnet publish "$PSScriptRoot/$name/$name.csproj" -c Release -r win-x64 --self-contained false -p:LocalDecoder=$bundle -o $bundle --nologo
    if ($LASTEXITCODE) { throw "Build failed: $name" }
}
$report = Join-Path $work 'smoke.json'
$process = Start-Process "$bundle/ILMAGUIDE.exe" -ArgumentList '--verify', ('"' + $report + '"') -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(60000)) { $process.Kill(); throw "Installation test timed out. Staging: $work" }
if ($process.ExitCode) {
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
    throw "Installation test failed. Staging: $work"
}
Get-Content -LiteralPath $report
Copy-Item -LiteralPath "$PSScriptRoot/README.md" -Destination $bundle
New-Item -ItemType Directory -Force (Split-Path $Destination -Parent) | Out-Null
Move-Item -LiteralPath $bundle -Destination $Destination
Write-Output "Installed: $Destination/ILMAGUIDE.exe"
