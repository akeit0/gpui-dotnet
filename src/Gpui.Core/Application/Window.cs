namespace Gpui;

public enum WindowLifecycle
{
    Pending,
    Open,
    Closing,
    Closed,
    Failed,
}

/// <summary>Last observed presentation. Visibility indicates whether GPUI can present frames.</summary>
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

    public WindowPresentation Presentation => IsOpen ? _application.Presentation(Id) : default;
    public bool IsActive => Presentation.IsActive;
    public bool IsVisible => Presentation.IsVisible;
    public WindowState State => Presentation.State;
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

    public void Close() => _application.CloseWindow(this);

    /// <summary>Restore a window hidden in the tray and activate it.</summary>
    public void Show() => Activate();

    public void Activate() => _application.ActivateWindow(this);

    /// <summary>Minimizes an already-open native window.</summary>
    public void Minimize() => _application.MinimizeWindow(this);

    /// <summary>Toggles an already-open native window between maximized and restored bounds.</summary>
    public void ToggleMaximize() => _application.ToggleMaximizeWindow(this);

    /// <summary>Toggles fullscreen for an already-open native window.</summary>
    public void ToggleFullscreen() => _application.ToggleFullscreenWindow(this);

    /// <summary>Shows or replaces a window-owned notification.</summary>
    public void ShowToast(GpuiToast toast) => _application.ShowWindowToast(this, toast);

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
        Volatile.Write(ref _closed, failed ? 2 : 1);
    }

    internal void MarkOpened() => Volatile.Write(ref _opened, 1);

    internal void RaiseOpened() => Opened?.Invoke(this);

    internal void RaiseClosed() => Closed?.Invoke(this);

    internal bool WasOpened => Volatile.Read(ref _opened) != 0;
}
