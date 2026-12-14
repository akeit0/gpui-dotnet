using Gpui;

var dark = args.Contains("--dark", StringComparer.Ordinal);
var application = new Application();
application.SetTheme(dark ? WanderThemes.Dark : WanderThemes.Light);
application.OpenWindow(
    WanderShellView.Spec(),
    new WindowOptions
    {
        Title = "Wander — Travel Journal",
        Size = new(430, 800),
        TitleBarStyle = OperatingSystem.IsMacOS()
            ? WindowTitleBarStyle.System
            : WindowTitleBarStyle.Custom,
    }
);
application.Run();
