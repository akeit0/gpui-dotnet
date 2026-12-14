$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $baseline = Get-Content -Raw -LiteralPath 'crates/native-baseline.toml'
    if ($baseline -notmatch '(?m)^rev = "([a-f0-9]{40})"\r?$') {
        throw 'Missing GPUI Kit revision in native-baseline.toml.'
    }
    $expected = $Matches[1]
    $actual = git -C external/gpui-kit rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $actual -ne $expected) {
        throw "Expected GPUI Kit $expected, found $actual. Check the submodule checkout."
    }
    if ($baseline -notmatch '(?m)^version = "([0-9.]+)"\r?$') {
        throw 'Missing GPUI version in native-baseline.toml.'
    }
    $version = $Matches[1]
    # An unqualified package name makes Cargo reject ambiguous versions.
    $runtime = cargo tree --locked --workspace --manifest-path crates/gpui-dotnet/Cargo.toml --invert gpui --depth 0 --prefix none
    if ($LASTEXITCODE -ne 0 -or "$runtime" -ne "gpui v$version") {
        throw "Expected a single gpui v$version, found $runtime."
    }
    Write-Output "GPUI Kit $actual with $runtime"
}
finally {
    Pop-Location
}
