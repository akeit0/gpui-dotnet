using System.Runtime.ExceptionServices;
using Gpui.Interop;

namespace Gpui;

public sealed class ApplicationOptions
{
    public NativeRuntimeOptions? Runtime { get; init; }
    public Theme Theme { get; init; } = Theme.Default;
}

/// <summary>
/// Owns one native GPUI application event loop and any number of independent managed windows.
/// Configure at least one window before calling <see cref="Run()"/>.
/// </summary>
public sealed partial class Application
{
    internal Interop.Internal.ApplicationExecution Execution { get; } = new();

    private static long _nextWindowId;

    private readonly object _gate = new();

    // Orders model updates with native enqueueing without holding the model lock across FFI.
    private readonly object _ingressGate = new();
    private readonly Dictionary<ulong, Window> _windows = [];
    private readonly Lazy<NativeRuntime> _runtime;
    private Theme _theme;
    private IGpuiApplicationHost? _host;
    private ApplicationState _state;
    private bool _ready;

    /// <summary>True after native initialization and initial window creation until Run ends.</summary>
    public bool IsReady
    {
        get
        {
            lock (_gate)
                return _state == ApplicationState.Running && _ready;
        }
    }

    /// <summary>Raised on the GPUI application thread after native initialization and initial windows.</summary>
    public event Action<Application>? Ready;

    /// <summary>Raised on the Run execution thread after native return and managed cleanup.</summary>
    public event Action<Application>? Stopped;

    /// <summary>Raised after any application window opens natively.</summary>
    public event Action<Window>? WindowOpened;

    /// <summary>Raised after any opened window's managed View teardown.</summary>
    public event Action<Window>? WindowClosed;

    /// <summary>
    /// Creates an application using the package's default native host or an explicitly selected
    /// native host.
    /// </summary>
    public Application(ApplicationOptions? options = null)
    {
        var runtimeOptions = options?.Runtime;
        _runtime = new(() => NativeRuntime.Load(runtimeOptions));
        _theme = options?.Theme ?? Theme.Default;
        Tray = new(this);
        Images = new(this);
        Menus = new(this);
    }

    /// <summary>
    /// Features of the native host this application runs on. The first access loads and
    /// validates the host selected by <see cref="ApplicationOptions.Runtime"/>.
    /// </summary>
    public RuntimeCapabilities Capabilities => _runtime.Value.Capabilities;

    public ApplicationTray Tray { get; }
    public ApplicationImages Images { get; }
    public ApplicationMenus Menus { get; }

    internal (ulong MaxBytes, ulong MaxEntries)? ImageCacheBudgetSnapshot()
    {
        lock (_gate)
            return Images.Budget;
    }

    private int _pendingCommandCount;

    // Called under _gate before changing the pending model. Theme is always sent.
    // Reserve a tray slot even before we know whether the selected host supports it.
    internal void RequireStartupSlot(string operation, ulong targetId = 0)
    {
        var used =
            1
            + _windows.Count
            + _pendingCommandCount
            + (Images.Budget.HasValue ? 1 : 0)
            + (Menus.Current is null ? 0 : 1)
            + (Tray.Pending is null ? 0 : 1);
        if (used >= NativeConstants.ApplicationQueueCapacity)
            throw new GpuiException(
                NativeStatusDomain.ApplicationCommand,
                -43,
                operation,
                targetId
            );
    }

    // Serialize producers without holding the model lock across native calls.
    internal IGpuiApplicationHost? Publish(
        Action<IGpuiApplicationHost?> send,
        Action<IGpuiApplicationHost?>? commit = null
    )
    {
        Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
        lock (_ingressGate)
        {
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                if (_state == ApplicationState.Stopped)
                    throw new InvalidOperationException(
                        "The GPUI application has already stopped."
                    );
                host = _host;
            }
            send(host);
            if (commit is not null)
                lock (_gate)
                    commit(host);
            return host;
        }
    }

    /// <summary>The theme used by every managed View rendered by this application.</summary>
    public Theme Theme
    {
        get
        {
            lock (_gate)
            {
                return _theme;
            }
        }
    }

    /// <summary>Publish a theme before invalidating retained views.</summary>
    public void SetTheme(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Publish(host => host?.SetTheme(theme), _ => _theme = theme)?.InvalidateTheme();
    }

    /// <summary>
    /// Adds a window. Before Run it is queued as an initial window; while Run is active it is
    /// opened through the same application event loop and may be called from any thread. The
    /// window owns <paramref name="root"/> until close; closing permanently unmounts it.
    /// </summary>
    public Window OpenWindow<TView>(ViewSpec<TView> root, WindowOptions? options = null)
        where TView : View, IGeneratedViewFactory<TView> =>
        OpenWindowCore(new RootViewDeclaration<TView>(root), options);

    public Window OpenWindow<TView, TProps>(
        ViewSpec<TView, TProps> root,
        WindowOptions? options = null
    )
        where TProps : IEquatable<TProps>
        where TView : View<TProps>, IGeneratedViewFactory<TView, TProps> =>
        OpenWindowCore(new RootViewDeclaration<TView, TProps>(root), options);

    private Window OpenWindowCore(RootViewDeclaration rootView, WindowOptions? options)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            var snapshot = (options ?? new WindowOptions()).ValidateAndSnapshot();
            var id = checked((ulong)Interlocked.Increment(ref _nextWindowId));
            var window = new Window(this, id, rootView, snapshot);
            IGpuiApplicationHost? host;

            lock (_gate)
            {
                if (_state == ApplicationState.Stopped)
                {
                    throw new InvalidOperationException(
                        "The GPUI application has already stopped."
                    );
                }
                if (_host is null)
                    RequireStartupSlot(nameof(AppCommand.Open), id);
                if (_host is null && snapshot.Activate)
                {
                    ClearPendingActivation();
                }
                _windows.Add(id, window);
                host = _host;
            }

            if (host is not null)
            {
                try
                {
                    host.OpenWindow(window, snapshot);
                }
                catch
                {
                    NativeWindowClosed(id, failed: true);
                    throw;
                }
            }
            return window;
        }
    }

    /// <summary>Runs until the last application-owned window closes.</summary>
    public void Run()
    {
        Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
        lock (_gate)
        {
            if (_state != ApplicationState.Created)
            {
                throw new InvalidOperationException("A Application instance can run only once.");
            }
            if (_windows.Count == 0)
            {
                throw new InvalidOperationException(
                    "Open at least one window before running the application."
                );
            }
            _state = ApplicationState.Running;
        }

        try
        {
            RunOnUiThread(() =>
            {
                Exception? runFailure = null;
                try
                {
                    _runtime.Value.Run(this);
                }
                catch (Exception exception)
                {
                    runFailure = exception;
                }

                try
                {
                    FinishRun(runFailure is not null);
                }
                catch (Exception exception)
                {
                    if (runFailure is not null)
                        throw new AggregateException(runFailure, exception);
                    throw;
                }

                if (runFailure is not null)
                    ExceptionDispatchInfo.Capture(runFailure).Throw();
            });
        }
        catch (Exception runFailure)
        {
            try
            {
                FinishRun(true);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(runFailure, cleanupFailure);
            }
            throw;
        }
    }

    private void FinishRun(bool failed)
    {
        lock (_ingressGate)
        {
            lock (_gate)
            {
                if (_state == ApplicationState.Stopped)
                    return;
                _state = ApplicationState.Stopped;
                _ready = false;
                _host = null;
                Tray.Pending = null;
                foreach (var window in _windows.Values)
                    window.MarkClosed(failed && !window.WasOpened);
                _windows.Clear();
                _pendingCommandCount = 0;
            }
        }
        Stopped?.Invoke(this);
    }

    internal bool NativeReady()
    {
        lock (_gate)
        {
            if (_state != ApplicationState.Running || _host is null || _ready)
                return false;
            _ready = true;
        }
        Ready?.Invoke(this);
        return true;
    }

    /// <summary>Opens one framework-owned root in a new application and runs it.</summary>
    public static void Run<TView>(
        ViewSpec<TView> root,
        WindowOptions? options = null,
        ApplicationOptions? applicationOptions = null
    )
        where TView : View, IGeneratedViewFactory<TView>
    {
        var application = new Application(applicationOptions);
        application.OpenWindow(root, options);
        application.Run();
    }

    /// <inheritdoc cref="Run{TView}(ViewSpec{TView}, WindowOptions?, ApplicationOptions?)"/>
    public static void Run<TView, TProps>(
        ViewSpec<TView, TProps> root,
        WindowOptions? options = null,
        ApplicationOptions? applicationOptions = null
    )
        where TProps : IEquatable<TProps>
        where TView : View<TProps>, IGeneratedViewFactory<TView, TProps>
    {
        var application = new Application(applicationOptions);
        application.OpenWindow(root, options);
        application.Run();
    }

    internal void AttachHost(IGpuiApplicationHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_ingressGate)
        {
            GpuiWindowOpenRequest[] requests;
            List<Action<IGpuiApplicationHost>>?[] pending;
            lock (_gate)
            {
                if (_state != ApplicationState.Running || _host is not null)
                {
                    throw new InvalidOperationException(
                        "The GPUI application runtime is already attached."
                    );
                }
                requests = _windows
                    .Values.Where(window => !window.IsClosed && !window.CloseRequested)
                    .Select(window => new GpuiWindowOpenRequest(window, window.Snapshot))
                    .ToArray();
                pending = new List<Action<IGpuiApplicationHost>>?[requests.Length];
                for (var index = 0; index < requests.Length; index++)
                {
                    pending[index] = requests[index].Window.PendingCommands;
                    requests[index].Window.PendingCommands = null;
                }
            }
            host.SetTheme(Theme);
            if (ImageCacheBudgetSnapshot() is { } budget)
                host.SetImageCacheBudget(budget.MaxBytes, budget.MaxEntries);
            if (MenuBarSnapshot() is { } menus)
                host.SetMenuBar(menus);
            if (Tray.Pending is { } tray)
            {
                host.SetTray(tray);
                Tray.Pending = null;
            }
            for (var index = 0; index < requests.Length; index++)
            {
                host.OpenWindow(requests[index].Window, requests[index].Snapshot);
                // Native applies commands in order after the open completes.
                foreach (var command in pending[index] ?? [])
                    command(host);
            }
            lock (_gate)
            {
                _pendingCommandCount = 0;
                _host = host;
            }
        }
    }

    internal Menu[]? MenuBarSnapshot()
    {
        lock (_gate)
        {
            return Menus.Current?.ToArray();
        }
    }

    internal WindowPresentation Presentation(ulong id)
    {
        IGpuiApplicationHost? host;
        lock (_gate)
            host = _host;
        return host?.Presentation(id) ?? default;
    }

    internal void NativeWindowClosed(ulong id, bool failed = false, bool stopping = false)
    {
        Window? closedWindow;
        bool wasOpened;
        lock (_gate)
        {
            if (!_windows.Remove(id, out closedWindow))
            {
                return;
            }
            wasOpened = closedWindow.WasOpened;
            closedWindow.MarkClosed(failed || (stopping && !wasOpened));
        }
        if (wasOpened)
        {
            closedWindow.RaiseClosed();
            WindowClosed?.Invoke(closedWindow);
        }
    }

    internal bool NativeWindowOpened(ulong id)
    {
        Window window;
        lock (_gate)
        {
            if (!_windows.TryGetValue(id, out window!) || window.IsClosed || window.WasOpened)
                return false;
            window.MarkOpened();
        }
        window.RaiseOpened();
        WindowOpened?.Invoke(window);
        return true;
    }

    internal bool NativeWindowPlacement(ulong id, WindowPlacement placement)
    {
        lock (_gate)
        {
            if (!_windows.TryGetValue(id, out var window) || window.IsClosed)
                return false;
            window.SetFinalPlacement(placement);
            return true;
        }
    }

    private static void RunOnUiThread(Action run)
    {
        if (
            !OperatingSystem.IsWindows()
            || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
        )
        {
            run();
            return;
        }

        Exception? failure = null;
        var uiThread = new Thread(() =>
        {
            try
            {
                run();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = false,
            Name = "GPUI UI",
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        uiThread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private enum ApplicationState
    {
        Created,
        Running,
        Stopped,
    }
}
