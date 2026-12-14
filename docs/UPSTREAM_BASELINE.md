# Native upstream baseline

GPUI.NET consumes [Longbridge GPUI Kit](https://github.com/longbridge/gpui-kit)
directly through the `external/gpui-kit` submodule. There are no downstream patches.
The default host uses `gpui-base`. Only the optional component host links
`gpui-component` and the editor provider.

The submodule gitlink and `crates/gpui-dotnet/Cargo.lock` pin the native inputs.
[The baseline manifest](../crates/native-baseline.toml) records the corresponding
kit revision and both supported engine versions. Workspace dependencies keep the hosts,
providers and tests on the same GPUI types. The kit may also pull a snapshot
macro crate, which does not provide a second GPUI runtime.

## Selecting an engine

Use the default `official` feature for official GPUI. For drawing-heavy applications we
recommend trying GPUI Fast. Use the same engine across the host, runtime, and providers.
The two engines export the same crate names and cannot be enabled together.

```sh
cargo build --locked --manifest-path crates/gpui-dotnet/Cargo.toml --no-default-features --features gpui-fast
cargo build --locked --manifest-path crates/gpui-dotnet/Cargo.toml -p gpui-dotnet-components-host --no-default-features --features gpui-fast
cargo test --locked --manifest-path crates/gpui-dotnet/Cargo.toml --workspace --no-default-features --features gpui-fast
```

For .NET source builds, use `-p:GpuiFast=true` on the build, run, or publish command.
The native build scripts also accept `-Fast` after the configuration. Both engines produce
the same native library names. Finish one build before switching. A prebuilt host already
has an engine, so `GpuiNativePrebuilt=true` skips selection.

The Kit feature named `gpui-pre` selects official GPUI in this pinned revision.
The Fast configuration disables Kit defaults and forwards `gpui-fast` through every
enabled layer. The graph check resolves both configurations independently.

## Updating the baseline

1. Fetch the desired Longbridge revision and check it out detached in the submodule.
2. Match the kit's `gpui` and `gpui_platform` versions in the native workspace.
   Pin compatible `gpui-fast` and `gpui-fast-platform` versions together.
   Preserve the Linux window backends and macOS runtime shaders.
3. Resolve the workspace with Cargo and update the baseline manifest. Review the lockfile
   for unexpected dependency changes.
4. Run `pwsh -File eng/check-native-baseline.ps1` and the
   [verification suites](CONTRIBUTING.md), including the optional hosts.
5. Include the submodule gitlink, manifest and lockfile together.

Keep managed schemas and ABI adaptations in this repository. Propose reusable native
capabilities upstream. The [content-color proposal](proposals/GPUI_CONTENT_COLORS.md)
describes the limitations of a single inherited foreground.
