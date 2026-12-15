# GPUI.NET

GPUI.NET is a semantic C# frontend for [GPUI](https://gpui.rs/), built for .NET 10 desktop
applications. Your application owns state and view logic in C# while the native Rust host handles
windows, layout, retained controls, and platform integration.

## Install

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

## Minimal application

```csharp
using Gpui;
using static Gpui.Units;

var application = new Application();
application.OpenWindow(
    MainView.Spec(),
    new WindowOptions { Title = "Hello GPUI.NET", Size = new(900, 600) }
);
application.Run();

[GpuiView]
internal sealed partial class MainView : View
{
    protected override Element Render(ref RenderContext ui) =>
        ui.VStack(
                ui.Text("Hello from GPUI.NET"),
                ui.Button("increment", "Increment")
            )
            .Gap(Px(12))
            .Padding(Px(20));
}
```

## Runtime requirements

- .NET SDK/runtime 10.
- A desktop environment supported by the selected runtime identifier.
- On Windows, `GPUI.NET` supplies a default Windows application manifest for executable projects.

The default manifest enables Common Controls v6 and Per-Monitor V2 DPI awareness. An explicitly
configured consumer `ApplicationManifest` is preserved, and `NoWin32Manifest=true` disables the
package-provided manifest. A custom manifest must include `Microsoft.Windows.Common-Controls`
version `6.0.0.0`; without it, Windows may fail to load the native host because the
common-control API set is not activated for the process.

## Links

- [Repository](https://github.com/akeit0/gpui-dotnet)
- [Interactive sample](https://github.com/akeit0/gpui-dotnet/tree/main/samples/Gpui.Sample)
- [Packaging and platform details](https://github.com/akeit0/gpui-dotnet/blob/main/docs/PACKAGING.md)
