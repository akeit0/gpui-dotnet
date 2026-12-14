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

    internal void MinimizeWindow(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            host.MinimizeWindow(window.Id);
        }
    }

    internal void ToggleMaximizeWindow(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            host.ToggleMaximizeWindow(window.Id);
        }
    }

    internal void ToggleFullscreenWindow(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            host.ToggleFullscreenWindow(window.Id);
        }
    }

    internal void ShowWindowToast(Window window, GpuiToast toast)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            host.ShowWindowToast(window.Id, Interop.Internal.WindowToastPayload.Encode(toast));
        }
    }

    internal void DismissWindowToast(Window window, string id)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            Interop.Internal.WindowToastPayload.ValidateId(id);
            host.DismissWindowToast(window.Id, id);
        }
    }

    internal void ClearWindowToasts(Window window)
    {
        lock (_ingressGate)
        {
            Interop.Internal.ApplicationExecution.AssertEffectsAllowed();
            IGpuiApplicationHost host;
            lock (_gate)
            {
                ValidateOpenWindow(window);
                host =
                    _host
                    ?? throw new InvalidOperationException("The native window has not opened yet.");
            }
            host.ClearWindowToasts(window.Id);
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
