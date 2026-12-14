using Gpui.Interop;

namespace Gpui;

public sealed partial class Application
{
    internal void CloseWindow(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                ValidateOwnedWindow(window);
                if (window.IsClosed || window.CloseRequested)
                {
                    return;
                }
                host = _host;
                if (host is null)
                {
                    _pendingCommandCount -= window.PendingCommands?.Count ?? 0;
                    _windows.Remove(window.Id);
                    window.MarkClosed();
                }
                else
                {
                    window.CloseRequested = true;
                }
            }

            if (host is null)
                return;

            try
            {
                host!.CloseWindow(window.Id);
            }
            catch
            {
                lock (_gate)
                {
                    if (!window.IsClosed)
                    {
                        window.CloseRequested = false;
                    }
                }
                throw;
            }
        }
    }

    internal void ActivateWindow(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host = _host;
                if (host is null)
                {
                    ClearPendingActivation();
                    window.Snapshot = window.Snapshot with { Activate = true, StartHidden = false };
                    return;
                }
            }
            host.ActivateWindow(window.Id);
        }
    }

    internal void MinimizeWindow(Window window) =>
        SendToOpenWindow(
            window,
            nameof(AppCommand.Minimize),
            static (host, id) => host.MinimizeWindow(id)
        );

    internal void ToggleMaximizeWindow(Window window) =>
        SendToOpenWindow(
            window,
            nameof(AppCommand.ToggleMaximize),
            static (host, id) => host.ToggleMaximizeWindow(id)
        );

    internal void ToggleFullscreenWindow(Window window) =>
        SendToOpenWindow(
            window,
            nameof(AppCommand.ToggleFullscreen),
            static (host, id) => host.ToggleFullscreenWindow(id)
        );

    internal void ShowWindowToast(Window window, Toast toast) =>
        SendToOpenWindow(
            window,
            nameof(AppCommand.ShowToast),
            Interop.Internal.WindowToastPayload.Encode(toast),
            static (host, id, payload) => host.ShowWindowToast(id, payload)
        );

    internal void DismissWindowToast(Window window, string id)
    {
        Interop.Internal.WindowToastPayload.ValidateId(id);
        SendToOpenWindow(
            window,
            nameof(AppCommand.DismissToast),
            id,
            static (host, windowId, toastId) => host.DismissWindowToast(windowId, toastId)
        );
    }

    internal void ClearWindowToasts(Window window) =>
        SendToOpenWindow(
            window,
            nameof(AppCommand.ClearToasts),
            static (host, id) => host.ClearWindowToasts(id)
        );

    private void SendToOpenWindow(
        Window window,
        string operation,
        Action<IGpuiApplicationHost, ulong> send
    ) => SendToOpenWindow(window, operation, send, static (host, id, send) => send(host, id));

    /// <summary>
    /// Sends a window command, or queues it for replay after the window's open request when the
    /// host has not attached. The ingress gate orders it after earlier commands without holding
    /// the model lock across the native call.
    /// </summary>
    private void SendToOpenWindow<TState>(
        Window window,
        string operation,
        TState state,
        Action<IGpuiApplicationHost, ulong, TState> send
    )
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host = _host;
                if (host is null)
                {
                    var id = window.Id;
                    RequireStartupSlot(operation, id);
                    (window.PendingCommands ??= []).Add(pending => send(pending, id, state));
                    _pendingCommandCount++;
                    return;
                }
            }
            send(host, window.Id, state);
        }
    }

    internal void SetWindowTitle(Window window, string title)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            WindowOptions.ValidateTitle(title);
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host = _host;
            }
            host?.SetWindowTitle(window.Id, title);
            lock (_gate)
                window.Snapshot = window.Snapshot with { Title = title };
        }
    }

    internal void ResizeWindow(Window window, float width, float height)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost? host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                WindowOptions.ValidateSize(
                    width,
                    height,
                    window.Snapshot.MinimumWidth,
                    window.Snapshot.MinimumHeight
                );
                host = _host;
            }
            host?.ResizeWindow(window.Id, width, height);
            lock (_gate)
                window.Snapshot = window.Snapshot with { Width = width, Height = height };
        }
    }

    private void ValidateOwnedWindow(Window window)
    {
        if (!_windows.TryGetValue(window.Id, out var owned) || !ReferenceEquals(owned, window))
        {
            if (window.IsClosed)
            {
                return;
            }
            throw new InvalidOperationException("The window does not belong to this application.");
        }
    }

    private void ValidateOpenWindow(Window window)
    {
        ValidateOwnedWindow(window);
        if (window.IsClosed || window.CloseRequested)
        {
            throw new InvalidOperationException("The GPUI window is closed or closing.");
        }
    }

    private void ClearPendingActivation()
    {
        foreach (var existing in _windows.Values)
        {
            existing.Snapshot = existing.Snapshot with { Activate = false };
        }
    }
}
