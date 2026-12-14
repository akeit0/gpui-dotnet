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
    foreach ($engine in 'gpui', 'gpui-fast') {
        $section = [regex]::Escape("[$engine]")
        if ($baseline -notmatch "(?m)^$section\r?\nsource = `"crates-io`"\r?\nversion = `"([0-9.]+)`"\r?$") {
            throw "Missing $engine version in native-baseline.toml."
        }
        $version = $Matches[1]
        $flags = @()
        $platform = 'gpui_platform'
        if ($engine -eq 'gpui-fast') {
            $flags = @('--no-default-features', '--features', 'gpui-fast')
            $platform = 'gpui-fast-platform'
        }
        $tree = cargo tree --color never --locked --workspace --manifest-path crates/gpui-dotnet/Cargo.toml --prefix none --format '{p}' @flags
        if ($LASTEXITCODE -ne 0) { throw "Cannot resolve the $engine dependency graph." }
        # Both packages export the same Rust crate names. Reject a mixed runtime even
        # when Cargo would resolve each individual package without ambiguity.
        $runtime = @($tree -match '^gpui(-fast|-pre|_platform|-fast-platform|-pre-platform)? v' |
            ForEach-Object { $_ -replace ' \(\*\)$', '' } | Sort-Object -Unique)
        if ($runtime.Count -ne 2 -or $runtime -notcontains "$engine v$version" -or $runtime -notcontains "$platform v$version") {
            throw "Expected only $engine and $platform v$version, found $runtime."
        }
        Write-Output "GPUI Kit $actual with $engine v$version"
    }
}
finally {
    Pop-Location
}
