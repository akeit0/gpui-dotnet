param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string] $Rid,

    [ValidateSet('debug', 'release')]
    [string] $Configuration = 'release'
)

$ErrorActionPreference = 'Stop'
$Configuration = $Configuration.ToLowerInvariant()
$hostRid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
if ($Rid -ne $hostRid) { throw "Building $Rid requires a $Rid runner. Current host is $hostRid." }
$crate = Join-Path $PSScriptRoot '../crates/gpui-dotnet'
$file = switch ($Rid) {
    'win-x64' { 'gpui_dotnet.dll' }
    'linux-x64' { 'libgpui_dotnet.so' }
    'osx-arm64' { 'libgpui_dotnet.dylib' }
}
# Both builds write the same filename. Stage each result before building the next engine.
foreach ($engine in 'Fast', 'Gpui') {
    & "$PSScriptRoot/build-native.ps1" -ManifestPath "$crate/Cargo.toml" -Configuration $Configuration -Fast:($engine -eq 'Fast')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    & "$PSScriptRoot/stage-native.ps1" -Rid $Rid -Engine $engine -Library "$crate/target/$Configuration/$file"
}
