namespace Gpui;

internal readonly record struct GpuiWindowSnapshot(
    string Title,
    float Width,
    float Height,
    float? Left,
    float? Top,
    bool Activate,
    WindowTitleBarStyle TitleBarStyle,
    WindowState InitialState,
    float? MinimumWidth,
    float? MinimumHeight,
    bool FixedSize = false,
    bool StartHidden = false,
    bool CloseToTray = false
);

internal readonly record struct GpuiWindowOpenRequest(Window Window, GpuiWindowSnapshot Snapshot);

internal interface IGpuiApplicationHost
{
    WindowPresentation Presentation(ulong id) => default;
    void SetMenuBar(IReadOnlyList<GpuiMenu> menus);
    void SetTheme(Theme theme);
    void InvalidateTheme() { }
    void SetImageCacheBudget(ulong maxBytes, ulong maxEntries);
    void EvictImage(string path);
    void SetTray(TrayOptions? tray);
    void OpenWindow(Window window, GpuiWindowSnapshot snapshot);
    void CloseWindow(ulong windowId);
    void ActivateWindow(ulong windowId);
    void MinimizeWindow(ulong windowId);
    void ToggleMaximizeWindow(ulong windowId);
    void ToggleFullscreenWindow(ulong windowId);
    void ShowWindowToast(ulong windowId, byte[] payload);
    void DismissWindowToast(ulong windowId, string id);
    void ClearWindowToasts(ulong windowId);
    void SetWindowTitle(ulong windowId, string title);
    void ResizeWindow(ulong windowId, float width, float height);
}
