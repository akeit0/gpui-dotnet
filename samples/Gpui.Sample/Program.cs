using Gpui;

var stressGrowth = args.Contains("--stress-growth", StringComparer.Ordinal);
var multiWindow = args.Contains("--multi-window", StringComparer.Ordinal);
var tray = OperatingSystem.IsWindows() && args.Contains("--tray", StringComparer.Ordinal);
var persistWindow = args.Contains("--persist-window", StringComparer.Ordinal);
var lifecycleLog = args.Contains("--lifecycle-log", StringComparer.Ordinal);
var savedPlacement = persistWindow ? WindowPlacementStore.Load() : null;
var application = new Application(new() { Theme = SampleThemes.Light });
if (lifecycleLog)
{
    var capabilities = Gpui.Interop.NativeRuntime.Load().Capabilities;
    Console.WriteLine(
        $"Tray={capabilities.SystemTray} Visibility={capabilities.WindowVisibility} NativeMenus={capabilities.NativeMenus}"
    );
    application.Ready += _ => Console.WriteLine("Application ready");
    application.WindowOpened += window =>
        Console.WriteLine(
            $"Window {window.Id} opened, hidden to tray={window.Presentation.IsHiddenToTray}"
        );
    application.WindowClosed += window => Console.WriteLine($"Window {window.Id} closed");
    application.Stopped += _ => Console.WriteLine("Application stopped");
}
var options = new WindowOptions
{
    Title = stressGrowth ? "GPUI.NET Arena Growth" : "GPUI.NET Components",
    Size = savedPlacement?.Size ?? new(1040, 700),
    StartHidden = tray,
    CloseBehavior = tray ? WindowCloseBehavior.HideToTray : WindowCloseBehavior.Close,
    Position = savedPlacement?.Position,
    InitialState = savedPlacement?.State ?? WindowState.Normal,
    TitleBarStyle =
        tray || stressGrowth || OperatingSystem.IsMacOS()
            ? WindowTitleBarStyle.System
            : WindowTitleBarStyle.Custom,
};
var primaryWindow = stressGrowth
    ? application.OpenWindow(ArenaGrowthView.Spec(), options)
    : application.OpenWindow(SampleShellView.Spec(), options);
if (tray)
{
    application.Tray.Set(
        new TrayOptions
        {
            Tooltip = "GPUI.NET Components",
            Items =
            [
                TrayItem.Command("Show", primaryWindow.Show),
                TrayItem.Command("Remove tray icon", application.Tray.Remove),
                TrayItem.Command("Close window", primaryWindow.Close),
            ],
        }
    );
}
if (persistWindow)
{
    primaryWindow.Closed += window =>
    {
        if (window.FinalPlacement is { } placement)
            WindowPlacementStore.Save(placement);
    };
}
if (multiWindow)
{
    application.OpenWindow(
        CompanionWindowView.Spec("Started with --multi-window"),
        new WindowOptions
        {
            Title = "GPUI.NET Companion — Window 2",
            Size = new(860, 620),
            Position = new(80, 80),
        }
    );
}
application.Run();
