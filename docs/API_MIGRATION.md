# Upgrading to ABI 13

Rebuild the application and any custom native hosts together. ABI 13 changes the function table,
application command record and menu acknowledgement callback. Older hosts fail negotiation.
The [ABI reference](ABI.md) describes the wire format.

## NuGet runtime selection

Remove references to `GPUI.NET.Native` and its RID packages. Keep `GPUI.NET` in shared
libraries. In each executable, add either `GPUI.NET.Runtime` or `GPUI.NET.Runtime.Fast`
at the same version as the managed API. Both ship prebuilt binaries. See the
[RID package list](PACKAGING.md#package-graph) for single-platform deployments.
For a custom host, set `<GpuiCustomHost>true</GpuiCustomHost>` in the application project.

## Application setup

```csharp
using Gpui;

var app = new Application(new()
{
    Theme = Theme.CreateDefault(ThemeAppearance.Dark),
});
var window = app.OpenWindow(DocumentView.Spec(), new WindowOptions
{
    Title = "Document",
    Size = new(960, 640),
    MinimumSize = new(480, 320),
    Position = new(60, 80),
});
app.Run();
```

Pass a `NativeRuntimeOptions` instance in `ApplicationOptions.Runtime` for a custom host.
Use `app.SetTheme(theme)` to change an existing application. Types now use the shorter names
`Theme`, `ThemeAppearance`, `ThemeColors`, `ThemeTypography`, `Toast`, `Menu`, `MenuItem`,
`TitleBar` and `TitleBarOptions`. `GpuiException` and `GpuiErrorCode` keep the library prefix.
The static `Application.Run(root, options, applicationOptions)` takes `ApplicationOptions`.

| Previous API | Replacement |
| --- | --- |
| `GpuiApplication`, `GpuiWindow`, `GpuiWindowOptions` | `Application`, `Window`, `WindowOptions` |
| `Width`, `Height` | `Size = new(width, height)` |
| `Left`, `Top` | `Position = new(left, top)`, or omit both by leaving it null |
| `MinimumWidth`, `MinimumHeight` | `MinimumSize = new(width, height)` |
| `FixedSize = true` | `Resizable = false` without a minimum size |
| `CloseToTray = true` | `CloseBehavior = WindowCloseBehavior.HideToTray` |
| `WindowInitialState` | `WindowState` |
| `window.Resize(w, h)` | `window.Resize(new(w, h))` |
| `GpuiWindowPlacement` | `WindowPlacement` with nested `Position`, `Size` and `State`. Migrate saved JSON or reset it. |
| `app.SetMenuBar(...)` | `app.Menus.Set(...)` |
| `app.SetImageCacheBudget(bytes, entries)`, `app.EvictImage(path)` | `app.Images.SetBudget(new ImageCacheBudget(bytes, entries))`, `app.Images.Evict(path)`. Use null instead of zero for no entry limit. |
| `window.Activate()` | `window.Show()` |
| `window.IsActive`, `IsVisible`, `State` | `window.Presentation` |
| `app.SetTray(...)`, `GpuiTray` | `app.Tray.Set(new TrayOptions { ... })`, `app.Tray.Remove()` |
| `GpuiToast`, `GpuiMenu`, `GpuiMenuItem` | `Toast`, `Menu`, `MenuItem` |
| `GpuiTitleBar`, `GpuiTitleBarOptions` | `TitleBar`, `TitleBarOptions` |
| `NativeRuntime.Load(options).Capabilities` | `app.Capabilities` |

## Presentation and capabilities

`window.Lifecycle` tracks Pending, Open, Closing, Closed and Failed. Read `window.Presentation`
once for a consistent sample of state, activation, visibility and whether the window is hidden to
the tray. Visibility reflects GPUI's ability to present frames. A minimized window reports the
state it restores to, and a minimized or obscured window can remain open. A pending or closed
window returns the default presentation.

```csharp
app.Tray.Set(new TrayOptions
{
    Tooltip = "Documents",
    Items = [TrayItem.Command("Show", window.Show), TrayItem.Command("Close", window.Close)],
});
```

Tray requests and the `StartHidden` and `HideToTray` window options are best-effort. A host
without `app.Capabilities.SystemTray` ignores them, so the same code runs on every platform.
Configure the tray before `Run` for hidden startup. The first item handles a left click.
`Show` restores and activates the window. An explicit `Close` always closes it.
Removing the tray restores hidden windows. `app.Capabilities` loads the host selected by
`ApplicationOptions.Runtime`, which `Run` then uses. Check `NativeMenus` for system menu
integration and `Supports(requirement)` for an extension's ID, version and schema hash. On Windows the executable must activate
[Common Controls v6](PACKAGING.md#windows-application-manifest).

Commands issued before `Run` replay in order after their window opens. `Show`, `SetTitle`
and `Resize` change the open request itself. The application shares a [4096-command startup
limit](THREADING.md) across all windows and settings. When full, the call throws
`GpuiException` with `Code == GpuiErrorCode.QueueFull`. Previously accepted commands still run.

## Controller lifetime and failures

Replace `IsBound` with `!IsDefault` when checking whether a controller was initialized.
`IsAttached` means the owner is mounted. A resource may already have left its accepted
snapshot. Use `TryFocus()`, `TryScrollToItem(index)` or another available `Try` method when
a missing target is routine. They return false for unavailable targets. Invalid arguments
on attached controls, queue pressure and other failures still surface as exceptions.

A successful dispatch means the queue accepted the command. Observe window events for
native open and close completion. Rejected commands leave the previously accepted managed
state intact. Handle `GpuiException` using `Code`, and log `Domain`, `Status`, `Operation`
and `TargetId` for diagnosis. The same numeric status can mean different things in different
domains.
