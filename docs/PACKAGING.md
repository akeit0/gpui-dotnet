# Packaging

Normal NuGet consumers should not need Cargo or a Rust toolchain. Development builds compile the
current-platform host from source; release packaging consumes native assets built on each target
platform.

## Package graph

Install the managed API and **one** prebuilt runtime at the same version. No Rust toolchain,
Cargo or source checkout is needed for NuGet applications.

```sh
dotnet add package GPUI.NET
dotnet add package GPUI.NET.Runtime
```

For GPUI Fast, use `GPUI.NET.Runtime.Fast` as the second package. We recommend trying Fast
for drawing-heavy applications. Both engines expose the same C# API.

| Target | Standard GPUI | GPUI Fast |
| --- | --- | --- |
| All supported platforms | `GPUI.NET.Runtime` | `GPUI.NET.Runtime.Fast` |
| Windows x64 | `GPUI.NET.Runtime.win-x64` | `GPUI.NET.Runtime.Fast.win-x64` |
| Linux x64 | `GPUI.NET.Runtime.linux-x64` | `GPUI.NET.Runtime.Fast.linux-x64` |
| Apple Silicon | `GPUI.NET.Runtime.osx-arm64` | `GPUI.NET.Runtime.Fast.osx-arm64` |

An aggregate restores all three platforms for the chosen engine. To download only one binary,
choose the matching RID-specific package in place of the aggregate. Reusable libraries should
reference only `GPUI.NET` so the executable can select the engine. Remove any old
`GPUI.NET.Native` references when upgrading.

`GPUI.NET` depends on `GPUI.NET.Core` and includes the Roslyn generator, analyzer and Windows
manifest targets. Each runtime aggregate depends on exactly three matching RID packages at
its exact version. Each RID package contains one host in `runtimes/<rid>/native/` and a
transitive MSBuild marker. Both engines use the same filename on each platform, either
`gpui_dotnet.dll`, `libgpui_dotnet.so` or `libgpui_dotnet.dylib`.

An executable missing a runtime fails with `GPUIRT001`. Mixed engines fail with `GPUIRT002`,
including transitive references. An explicit supported target RID without a matching package
fails with `GPUIRT003`. To supply your own compatible native host, set
`<GpuiCustomHost>true</GpuiCustomHost>` in your executable project and configure
`ApplicationOptions.Runtime`. The property bypasses the missing-runtime and RID checks.
The standard and Fast runtime packages both ship the base host. Optional extension providers
require a host built with those providers.

The package boundary follows ownership. Core carries View lifetime, semantic rendering, and
window commands because they share one managed session and native event loop. Optional component
schema packages such as `GPUI.NET.Components.Schema` and `GPUI.NET.Editor.Schema` depend on Core;
their providers are linked only by a host that selects them. Application file, process, and network
services use the .NET libraries directly and do not require native host packages. Toast hosting
uses a coarse window API and native retained state instead of joining the component schema.

The default native host is also a dependency boundary. It must not link optional provider families
merely because their managed schema packages are separate. Its Cargo dependencies and features
should select only the implementations required by the base semantic surface. A custom host owns
the additional component crates, parsers, grammars, and assets selected by its extension set.
Release packaging should record native artifact sizes and inspect the resolved dependency or link
graph so accidental provider leakage is visible. The current Dock-related size work and reference
measurements are tracked in
[GPUI_BASE_MIGRATION.md](GPUI_BASE_MIGRATION.md#default-native-host-size-and-dependency-boundary).

## Development builds

`dotnet build` uses the `BuildGpuiNative` targets in `GPUI.NET.Core` to run Cargo for the current
machine and copy the resulting host beside managed outputs. Use the project property
`BuildGpuiNative=false` only when a compatible native binary is already being supplied.

Native-only builds are available through:

```sh
./eng/build-native.sh crates/gpui-dotnet/Cargo.toml debug
./eng/build-native.sh crates/gpui-dotnet/Cargo.toml release
```

The PowerShell equivalent is `eng/build-native.ps1`. Windows release builds locate `fxc.exe` from
the Windows SDK unless `GPUI_FXC_PATH` is set explicitly.

## Release asset staging

Build each RID on its own platform. For example, on Windows:

```powershell
./eng/build-runtimes.ps1 -Rid win-x64
```

The script stages Fast and standard GPUI separately in `artifacts/native/<rid>/Fast/` and
`artifacts/native/<rid>/Gpui/`. Both builds write the same Cargo output filename, so the first
binary must be staged before the second build. Use `eng/stage-native.ps1 -Engine Fast` or
`-Engine Gpui` with `-Rid` and `-Library` for an existing build.

After collecting all six assets, run:

```powershell
./eng/pack.ps1 -Configuration Release
./eng/test-packages.ps1 -Rid win-x64
```

Packing uses `BuildGpuiNative=false`. It validates the ten packages in `artifacts/packages`,
including native hashes, exact aggregate dependencies and runtime markers. Use
`./eng/pack.ps1 -Rid win-x64` followed by `./eng/test-packages.ps1 -Rid win-x64 -RidOnly`
for a four-package development feed under `artifacts/packages-win-x64`. This mode needs
only the two Windows binaries and omits the aggregates.

Every package embeds the standalone repository-root `NUGET_README.md` as its NuGet readme. The
repository `README.md` remains the project overview and is not copied into packages.

## Versioning

`Directory.Build.props` (`/Project/PropertyGroup/Version`) is the single source of truth for the
package version. All NuGet projects inherit it through MSBuild, and `eng/pack.ps1` plus the
`Release` workflow read it back to name and verify the `.nupkg` files.

Rust crates are not published, so their versions exist only to keep diagnostics consistent. They
share one Cargo workspace version instead of repeating it per crate:

- `crates/gpui-dotnet/Cargo.toml` defines `[workspace.package] version`.
- the root, `hosts/default`, `extensions/editor-provider`, and `extensions/components-host`
  packages all use
  `version.workspace = true`.
- `crates/gpui-dotnet/Cargo.lock` is generated; refresh it with Cargo after every bump.

`README.md` carries no version literals: the NuGet badge tracks the latest release and the
install snippet restores it without `--version`. `eng/check-version.sh` verifies the props,
workspace, member inheritance, and lock entries all agree, and fails if a pinned version
literal is reintroduced into `README.md`. The PowerShell equivalent is
`eng/check-version.ps1`.

Bump the version with:

```sh
./eng/bump-version.sh <version>
```

The PowerShell equivalent is `./eng/bump-version.ps1 -Version <version>`. The script
updates `Directory.Build.props`, the Cargo workspace version, and `Cargo.lock`,
then runs the consistency check. Verify bindings and tests before
committing, then tag the release commit as described below.

## NuGet release

The `Release` workflow runs when a version tag is pushed. Tag the version recorded in
`Directory.Build.props` (with an optional leading `v`) and push it:

```sh
version=$(sed -n 's/.*<Version>\([^<]*\)<\/Version>.*/\1/p' Directory.Build.props)
git tag "v$version"
git push origin "v$version"
```

The PowerShell equivalent is `$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version`.

It builds and validates the package family, publishes the validated packages to NuGet.org, and
then creates the GitHub Release with generated notes and package assets. Package versions
containing `-` are marked as prereleases. The workflow can also be dispatched manually from any
ref with `validate_only` enabled for validation without publishing.

For future pull requests, apply the labels configured in `.github/release.yml`: `bug` or `fix` for
fixes, `enhancement` or `feature` for features, `documentation` or `docs` for documentation,
`breaking-change` for breaking changes, and `dependencies`, `chore`, or `ci` for maintenance.
Commit or pull-request prefixes such as `fix:` are not interpreted by GitHub's native generator
unless a separate label automation is added.

The `Release` GitHub Actions workflow builds and tests all three native RIDs on their platform
runners, assembles the package family, and verifies clean local restores and runtime loading on
Linux, macOS, and Windows, including a file-based `#:package` consumer on Windows. The package version comes from
`Directory.Build.props`; a release tag must match that version, with an optional leading `v`.

Configure a NuGet.org trusted publishing policy with:

- repository owner: `akeit0`
- repository: `gpui-dotnet`
- workflow file: `release.yml`
- environment: `nuget`

Create a GitHub environment named `nuget`, allow the `main` branch and the release tag pattern used
by the repository (for example, `v*`), and add the NuGet.org profile name—not an email address—as
its `NUGET_USER` secret. No API-key secret is needed; the publish job exchanges GitHub's OIDC token
for a short-lived key.

Pushing a version tag automatically publishes the validated packages to NuGet.org and attaches the
`.nupkg` files to the GitHub Release. An existing package version is skipped so a partial release
can be retried after the workflow is rerun.

## Consumer verification

A release pipeline should verify:

- semantic bindings are current;
- managed and native tests pass on each build host;
- every native library exports `gpui_dotnet_get_api` and reports the expected ABI/schema;
- a clean consumer project restores and launches using only NuGet packages;
- NativeAOT publishing succeeds for supported RIDs;
- no package attempts to compile Rust on the consumer machine.

## Windows application manifest

`GPUI.NET` ships a default Windows application manifest through `buildTransitive`:

```text
buildTransitive/GPUI.NET.targets
buildTransitive/GPUI.NET.Windows.manifest
```

The target applies only to Windows executable projects (`Exe`/`WinExe`). When the consumer has
not already set `ApplicationManifest` and has not set `NoWin32Manifest=true`, the package sets
`ApplicationManifest` to its bundled `GPUI.NET.Windows.manifest`. The default enables Common
Controls v6 (`Microsoft.Windows.Common-Controls` version `6.0.0.0`) and Per-Monitor V2 DPI
awareness.

Custom-manifest ownership is preserved: an explicitly configured consumer `ApplicationManifest`
is never overwritten, and `NoWin32Manifest=true` opts out of the package-provided manifest. A
custom manifest must include `Microsoft.Windows.Common-Controls` version `6.0.0.0`; without it,
Windows may fail to load the native host because the common-control API set is not activated
for the process. The sample keeps its explicit `app.manifest` because it consumes `Gpui.csproj`
through `ProjectReference`, which does not apply NuGet `buildTransitive` assets.

Windows clean-consumer validation restores a `net10.0` / `win-x64` project with no
`ApplicationManifest` from the packed `GPUI.NET` package, verifies the MSBuild
`ApplicationManifest` property points at the package-provided manifest, then builds and runs the
consumer so `NativeRuntime.Load()` proves the Common Controls v6 dependency resolves. A second
file-based `#:package GPUI.NET@<version>` consumer (`dotnet run --file app.cs`) covers the
file-based reproduction path.

## Extensions

An extension schema references `GPUI.NET.Core` but carries no native assets. Its runtime is a
custom host built with one or more Rust providers and shipped under a unique file name with its own
RID packages. Select it through `NativeRuntimeOptions.LibraryPath` and declare required extension
ID/version/hash tuples through `NativeRuntimeOptions.Extensions`. See
[EXTENSIONS.md](EXTENSIONS.md).
