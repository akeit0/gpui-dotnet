namespace Gpui;

public sealed class ApplicationTray
{
    private readonly Application _app;

    internal ApplicationTray(Application app) => _app = app;

    /// <summary>Install or replace the Windows notification icon, including before Run.</summary>
    public void Set(TrayOptions tray)
    {
        ArgumentNullException.ThrowIfNull(tray);
        UpdateTray(tray.Snapshot());
    }

    /// <summary>Remove the Windows notification icon and restore any windows hidden there.</summary>
    public void Remove() => UpdateTray(null);

    private void UpdateTray(TrayOptions? tray)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("System tray support requires Windows.");
        _app.Publish(host => host?.SetTray(tray), host => Pending = host is null ? tray : null);
    }

    internal TrayOptions? Pending { get; set; }
}
