using Gpui;

var dark = args.Contains("--dark", StringComparer.Ordinal);
var application = new Application();
application.SetTheme(dark ? TaskBoardThemes.Dark : TaskBoardThemes.Light);
application.OpenWindow(
    TaskBoardShellView.Spec(),
    new WindowOptions
    {
        Title = "TaskBoard — Team Project Tracker",
        Size = new(1240, 780),
        TitleBarStyle = OperatingSystem.IsMacOS()
            ? WindowTitleBarStyle.System
            : WindowTitleBarStyle.Custom,
    }
);
application.Run();
