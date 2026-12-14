namespace Gpui;

public enum WindowLifecycle
{
    Pending,
    Open,
    Closing,
    Closed,
    Failed,
}

/// <summary>
/// One consistent sample of a window's last observed presentation.
/// </summary>
/// <param name="State">Size mode. A minimized window reports the mode it restores to.</param>
/// <param name="IsActive">Whether the window has keyboard activation.</param>
/// <param name="IsVisible">
/// Whether GPUI can present frames. False while hidden to the tray, and on platforms that
/// report it, while minimized or fully obscured.
/// </param>
/// <param name="IsHiddenToTray">Whether the window is hidden behind the tray icon.</param>
public readonly record struct WindowPresentation(
    WindowState State,
    bool IsActive,
    bool IsVisible,
    bool IsHiddenToTray
)
{
    internal static WindowPresentation FromFlags(uint bits) =>
        new((WindowState)(bits & 3), (bits & 24) == 8, (bits & 20) == 4, (bits & 16) != 0);
}

/// <summary>A stable managed handle to one application-owned native window.</summary>
public sealed class Window
{
    private readonly Application _application;
    private readonly object _placementGate = new();
    private WindowPlacement? _finalPlacement;
    internal Application Application => _application;
    private int _opened;
    private int _closed;

    internal Window(
        Application application,
        ulong id,
        RootViewDeclaration rootView,
        GpuiWindowSnapshot snapshot
    )
    {
        _application = application;
        Id = id;
        _rootDeclaration = rootView;
        Snapshot = snapshot;
    }

    /// <summary>Stable for this window's full pending/open/closed lifetime.</summary>
    public ulong Id { get; }

    public WindowLifecycle Lifecycle =>
        Volatile.Read(ref _closed) switch
        {
            2 => WindowLifecycle.Failed,
            1 => WindowLifecycle.Closed,
            _ when CloseRequested => WindowLifecycle.Closing,
            _ when WasOpened => WindowLifecycle.Open,
            _ => WindowLifecycle.Pending,
        };

    /// <summary>Samples the native presentation. Pending and closed windows return the default.</summary>
    public WindowPresentation Presentation => IsOpen ? _application.Presentation(Id) : default;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>True after the native window opens and before it closes.</summary>
    public bool IsOpen => Volatile.Read(ref _opened) != 0 && !IsClosed;

    /// <summary>Raised on the GPUI application thread after native window creation.</summary>
    public event Action<Window>? Opened;

    /// <summary>Raised on the GPUI application thread after managed View teardown.</summary>
    public event Action<Window>? Closed;

    /// <summary>
    /// Final native placement after this window closes successfully. Save it in application
    /// storage and pass its bounds and state to a later <see cref="WindowOptions"/>.
    /// </summary>
    public WindowPlacement? FinalPlacement
    {
        get
        {
            lock (_placementGate)
                return _finalPlacement;
        }
    }

    internal void SetFinalPlacement(WindowPlacement placement)
    {
        lock (_placementGate)
            _finalPlacement = placement;
    }

    private RootViewDeclaration? _rootDeclaration;

    internal RootViewDeclaration TakeRootDeclaration() =>
        Interlocked.Exchange(ref _rootDeclaration, null)
        ?? throw new InvalidOperationException("The window root was already consumed or closed.");

    internal GpuiWindowSnapshot Snapshot { get; set; }
    internal volatile bool CloseRequested;

    // Commands issued before the host attaches. Guarded by the application model lock and
    // replayed in order right after this window's open request.
    internal List<Action<IGpuiApplicationHost>>? PendingCommands;

    // Window commands are accepted from creation until close and apply in call order after the
    // window opens. Show, SetTitle and Resize issued before Run change the open request itself.

    /// <summary>Closes the window. Before Run the window is discarded without opening.</summary>
    public void Close() => _application.CloseWindow(this);

    /// <summary>
    /// Shows and activates the window, restoring it from the tray. Before Run this cancels
    /// <see cref="WindowOptions.StartHidden"/> and makes it the activated initial window.
    /// </summary>
    public void Show() => _application.ActivateWindow(this);

    /// <summary>Minimizes the window. Before Run this applies once the window opens.</summary>
    public void Minimize() => _application.MinimizeWindow(this);

    /// <summary>Toggles between maximized and restored bounds.</summary>
    public void ToggleMaximize() => _application.ToggleMaximizeWindow(this);

    /// <summary>Toggles fullscreen.</summary>
    public void ToggleFullscreen() => _application.ToggleFullscreenWindow(this);

    /// <summary>Shows or replaces a window-owned notification.</summary>
    public void ShowToast(Toast toast) => _application.ShowWindowToast(this, toast);

    /// <summary>Dismisses a notification by its stable ID.</summary>
    public void DismissToast(string id) => _application.DismissWindowToast(this, id);

    /// <summary>Dismisses all notifications in this window.</summary>
    public void ClearToasts() => _application.ClearWindowToasts(this);

    public void SetTitle(string title) => _application.SetWindowTitle(this, title);

    /// <summary>Changes native window content size. Runtime repositioning is not exposed by GPUI.</summary>
    public void Resize(WindowSize size) => _application.ResizeWindow(this, size.Width, size.Height);

    internal void MarkClosed(bool failed = false)
    {
        Interlocked.Exchange(ref _rootDeclaration, null);
        PendingCommands = null;
        Volatile.Write(ref _closed, failed ? 2 : 1);
    }

    internal void MarkOpened() => Volatile.Write(ref _opened, 1);

    internal void RaiseOpened() => Opened?.Invoke(this);

    internal void RaiseClosed() => Closed?.Invoke(this);

    internal bool WasOpened => Volatile.Read(ref _opened) != 0;
}
