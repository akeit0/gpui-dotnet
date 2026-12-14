namespace Gpui;

public sealed class ApplicationTray
{
    private readonly Application _app;

    internal ApplicationTray(Application app) => _app = app;

    /// <summary>
    /// Install or replace the notification icon, including before Run. Hosts without
    /// <see cref="Interop.RuntimeCapabilities.SystemTray"/> ignore it.
    /// </summary>
    public void Set(TrayOptions tray)
    {
        ArgumentNullException.ThrowIfNull(tray);
        UpdateTray(tray.Snapshot());
    }

    /// <summary>Remove the notification icon and restore any windows hidden there.</summary>
    public void Remove() => UpdateTray(null);

    private void UpdateTray(TrayOptions? tray)
    {
        _app.Publish(
            host => host?.SetTray(tray),
            host =>
            {
                if (host is null && Pending is null && tray is not null)
                    _app.RequireStartupSlot("SetTray");
                Pending = host is null ? tray : null;
            }
        );
    }

    internal TrayOptions? Pending { get; set; }
}
