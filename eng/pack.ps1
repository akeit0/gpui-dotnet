param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    # A single-platform development feed omits both cross-platform aggregates.
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string] $Rid
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$libraries = [ordered]@{
    'win-x64' = 'gpui_dotnet.dll'
    'linux-x64' = 'libgpui_dotnet.so'
    'osx-arm64' = 'libgpui_dotnet.dylib'
}
$targets = if ($Rid) { @($Rid) } else { $libraries.Keys }
$packOutput = Join-Path $root 'artifacts/packages'
if ($Rid) { $packOutput = Join-Path $root "artifacts/packages-$Rid" }
$packages = @(
    @{ Project = 'src/Gpui.Core/Gpui.Core.csproj'; Id = 'GPUI.NET.Core' },
    @{ Project = 'src/Gpui/Gpui.csproj'; Id = 'GPUI.NET' }
)
$project = 'src/Gpui.Native/Gpui.Native.csproj'
foreach ($engine in 'Gpui', 'Fast') {
    $family = if ($engine -eq 'Fast') { 'GPUI.NET.Runtime.Fast' } else { 'GPUI.NET.Runtime' }
    foreach ($target in $targets) {
        $file = $libraries[$target]
        $source = Join-Path $root "artifacts/native/$target/$engine/$file"
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
            throw "Missing $source. Stage both engines with eng/stage-native.ps1."
        }
        $packages += @{
            Project = $project
            Id = "$family.$target"
            Source = $source
            Entry = "runtimes/$target/native/$file"
            Options = @("-p:RuntimeEngine=$engine", "-p:RuntimeRid=$target", "-p:RuntimeFile=$file")
        }
    }
    if (-not $Rid) {
        $packages += @{ Project = $project; Id = $family; Options = @("-p:RuntimeEngine=$engine") }
    }
}

New-Item -ItemType Directory -Force -Path $packOutput | Out-Null
Get-ChildItem -LiteralPath $packOutput -File -Filter 'GPUI.NET.*.nupkg' | Remove-Item -Force

foreach ($package in $packages) {
    $options = @()
    if ($package.Options) { $options = $package.Options }
    & dotnet pack (Join-Path $root $package.Project) `
        -c $Configuration `
        -p:BuildGpuiNative=false `
        -o $packOutput @options
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

[xml] $buildProps = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props')
$version = [string] $buildProps.Project.PropertyGroup.Version
$expectedFiles = @($packages | ForEach-Object { "$($_.Id).$version.nupkg" })
$actualFiles = @(Get-ChildItem -LiteralPath $packOutput -Filter '*.nupkg' -File | Select-Object -ExpandProperty Name)
$missingFiles = @($expectedFiles | Where-Object { $_ -notin $actualFiles })
$unexpectedFiles = @($actualFiles | Where-Object { $_ -notin $expectedFiles })

if ($missingFiles.Count -gt 0 -or $unexpectedFiles.Count -gt 0) {
    throw "Unexpected package set. Missing: $($missingFiles -join ', '). Unexpected: $($unexpectedFiles -join ', ')."
}

foreach ($package in $packages) {
    $id = $package.Id
    $archive = [System.IO.Compression.ZipFile]::OpenRead((Join-Path $packOutput "$id.$version.nupkg"))
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
        try { [xml] $spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $deps = @($spec.SelectNodes("//*[local-name()='dependency']"))
        $assets = @($archive.Entries | Where-Object { $_.FullName -like 'runtimes/*/native/*' })
        if ($package.Entry) {
            $asset = $archive.GetEntry($package.Entry)
            if ($assets.Count -ne 1 -or !$asset -or !$archive.GetEntry("buildTransitive/$id.props")) {
                throw "Invalid runtime package layout for $id."
            }
            $stream = $asset.Open()
            try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $package.Source).Hash) { throw "Wrong host in $id." }
        } elseif ($assets.Count) {
            throw "Unexpected native asset in $id."
        }
        if ($id -in 'GPUI.NET.Runtime', 'GPUI.NET.Runtime.Fast') {
            if ($deps.Count -ne $libraries.Count) { throw "Unexpected dependencies in $id." }
            foreach ($target in $libraries.Keys) {
                if (!($deps | Where-Object { $_.id -eq "$id.$target" -and $_.version -eq "[$version]" })) {
                    throw "Missing exact dependency on $id.$target in $id."
                }
            }
        } elseif ($deps | Where-Object { $_.id -match '^GPUI\.NET\.(Native|Runtime)' }) {
            throw "Unexpected runtime dependency in $id."
        }
    } finally {
        $archive.Dispose()
    }
}

$gpuiPackagePath = Join-Path $packOutput "GPUI.NET.$version.nupkg"
$gpuiBuildEntries = @(
    'buildTransitive/GPUI.NET.targets',
    'buildTransitive/GPUI.NET.Windows.manifest'
)

$archive = [System.IO.Compression.ZipFile]::OpenRead($gpuiPackagePath)
try {
    foreach ($entry in $gpuiBuildEntries) {
        if ($null -eq $archive.GetEntry($entry)) {
            throw "GPUI.NET does not contain $entry."
        }
    }
}
finally {
    $archive.Dispose()
}

Write-Host "Packed GPUI.NET $version ($($actualFiles.Count) packages) into $packOutput"
