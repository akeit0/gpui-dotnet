param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string] $Rid,

    [Parameter(Mandatory = $true)]
    [string] $Library,

    [Parameter(Mandatory = $true)]
    [ValidateSet('Gpui', 'Fast')]
    [string] $Engine
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $root "artifacts/native/$Rid/$Engine"
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath $Library -Destination $destination -Force
Write-Host "Staged $Engine $Rid native asset in $destination"
