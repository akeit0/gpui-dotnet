using Gpui;

var stressGrowth = args.Contains("--stress-growth", StringComparer.Ordinal);
var multiWindow = args.Contains("--multi-window", StringComparer.Ordinal);
var tray = OperatingSystem.IsWindows() && args.Contains("--tray", StringComparer.Ordinal);
var persistWindow = args.Contains("--persist-window", StringComparer.Ordinal);
var lifecycleLog = args.Contains("--lifecycle-log", StringComparer.Ordinal);
var savedPlacement = persistWindow ? WindowPlacementStore.Load() : null;
var application = new GpuiApplication();
if (lifecycleLog)
{
    application.Ready += _ => Console.WriteLine("Application ready");
    application.WindowOpened += window => Console.WriteLine($"Window {window.Id} opened");
    application.WindowClosed += window => Console.WriteLine($"Window {window.Id} closed");
    application.Stopped += _ => Console.WriteLine("Application stopped");
}
application.SetTheme(SampleThemes.Light);
var options = new GpuiWindowOptions
{
    Title = stressGrowth ? "GPUI.NET Arena Growth" : "GPUI.NET Components",
    Width = savedPlacement?.Width ?? 1040,
    Height = savedPlacement?.Height ?? 700,
    StartHidden = tray,
    CloseToTray = tray,
    Left = savedPlacement?.Left,
    Top = savedPlacement?.Top,
    InitialState = savedPlacement?.State ?? WindowInitialState.Normal,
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
    application.SetTray(
        new GpuiTray
        {
            Tooltip = "GPUI.NET Components",
            Items =
            [
                ("Show", primaryWindow.Show),
                ("Remove tray icon", application.RemoveTray),
                ("Close window", primaryWindow.Close),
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
        new GpuiWindowOptions
        {
            Title = "GPUI.NET Companion — Window 2",
            Width = 860,
            Height = 620,
            Left = 80,
            Top = 80,
        }
    );
}
application.Run();
