# Native upstream baseline

GPUI.NET consumes [Longbridge GPUI Kit](https://github.com/longbridge/gpui-kit)
directly through the `external/gpui-kit` submodule. There are no downstream patches.
The default host uses `gpui-base`. Only the optional component host links
`gpui-component` and the editor provider.

The submodule gitlink and `crates/gpui-dotnet/Cargo.lock` pin the native inputs.
[The baseline manifest](../crates/native-baseline.toml) records the corresponding
kit revision and crates.io GPUI version. Workspace dependencies keep the hosts,
providers and tests on the same GPUI types. The kit may also pull a snapshot
macro crate, which does not provide a second GPUI runtime.

## Updating the baseline

1. Fetch the desired Longbridge revision and check it out detached in the submodule.
2. Match the kit's exact `gpui` and `gpui_platform` versions in the native workspace.
   Preserve the Linux window backends and macOS runtime shaders.
3. Resolve the workspace with Cargo and update the baseline manifest. Review the lockfile
   for unexpected dependency changes.
4. Run `pwsh -File eng/check-native-baseline.ps1` and the
   [verification suites](CONTRIBUTING.md), including the optional hosts.
5. Include the submodule gitlink, manifest and lockfile together.

Keep managed schemas and ABI adaptations in this repository. Propose reusable native
capabilities upstream. The [content-color proposal](proposals/GPUI_CONTENT_COLORS.md)
describes the limitations of a single inherited foreground.
