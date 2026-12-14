using System.Text;

namespace Gpui;

/// <summary>Native title-bar presentation selected when a window is opened.</summary>
public enum WindowTitleBarStyle : ushort
{
    /// <summary>Use platform-provided title-bar chrome.</summary>
    System,

    /// <summary>Extend managed content into the title bar and provide custom control regions.</summary>
    Custom,

    /// <summary>Remove title-bar chrome entirely.</summary>
    Hidden,
}

/// <summary>
/// Window size mode, used for <see cref="WindowOptions.InitialState"/>, saved placement and
/// <see cref="WindowPresentation.State"/>. Minimizing is not a separate state: a minimized
/// window keeps reporting the mode it restores to.
/// </summary>
public enum WindowState : ushort
{
    /// <summary>Restored bounds.</summary>
    Normal,

    /// <summary>Maximized, retaining the restore bounds.</summary>
    Maximized,

    /// <summary>Fullscreen, retaining the restore bounds.</summary>
    Fullscreen,
}

/// <summary>Native placement captured when a window closes. Dimensions are restore bounds.</summary>
public readonly record struct WindowPlacement(
    WindowPosition Position,
    WindowSize Size,
    WindowState State
);

public readonly record struct WindowSize(float Width, float Height);

public readonly record struct WindowPosition(float Left, float Top);

public enum WindowCloseBehavior
{
    Close,
    HideToTray,
}

/// <summary>Initial native window placement and presentation.</summary>
public sealed class WindowOptions
{
    public string Title { get; init; } = "GPUI.NET";
    public WindowSize Size { get; init; } = new(720, 480);
    public WindowPosition? Position { get; init; }
    public bool Activate { get; init; } = true;
    public WindowTitleBarStyle TitleBarStyle { get; init; } = WindowTitleBarStyle.System;
    public WindowState InitialState { get; init; } = WindowState.Normal;
    public WindowSize? MinimumSize { get; init; }
    public bool Resizable { get; init; } = true;

    /// <summary>
    /// Open hidden while an application tray is installed. Ignored when the host does not
    /// support a system tray (see <see cref="Interop.RuntimeCapabilities.SystemTray"/>).
    /// </summary>
    public bool StartHidden { get; init; }

    /// <summary>
    /// Behavior for a user close. <see cref="WindowCloseBehavior.HideToTray"/> needs a visible
    /// tray icon and otherwise closes. Explicit <see cref="Window.Close"/> always closes.
    /// </summary>
    public WindowCloseBehavior CloseBehavior { get; init; }

    internal GpuiWindowSnapshot ValidateAndSnapshot()
    {
        ValidateTitle(Title);
        if (!Enum.IsDefined(CloseBehavior))
            throw new ArgumentOutOfRangeException(nameof(CloseBehavior));
        var hideOnClose = CloseBehavior == WindowCloseBehavior.HideToTray;
        if (MinimumSize is { } minimum)
        {
            if (!Resizable)
                throw new ArgumentException("A non-resizable window cannot specify MinimumSize.");
            ValidateSize(minimum.Width, minimum.Height);
        }
        ValidateSize(Size.Width, Size.Height, MinimumSize?.Width, MinimumSize?.Height);
        if (!Enum.IsDefined(TitleBarStyle))
        {
            throw new ArgumentOutOfRangeException(nameof(TitleBarStyle));
        }
        if (!Enum.IsDefined(InitialState))
        {
            throw new ArgumentOutOfRangeException(nameof(InitialState));
        }
        if (
            Position is { } position
            && (!float.IsFinite(position.Left) || !float.IsFinite(position.Top))
        )
            throw new ArgumentOutOfRangeException(nameof(Position));
        return new GpuiWindowSnapshot(
            Title,
            Size.Width,
            Size.Height,
            Position?.Left,
            Position?.Top,
            Activate,
            TitleBarStyle,
            InitialState,
            MinimumSize?.Width,
            MinimumSize?.Height,
            !Resizable,
            StartHidden,
            hideOnClose
        );
    }

    internal static void ValidateTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (
            title.Contains('\0')
            || Encoding.UTF8.GetByteCount(title) > Interop.Internal.WindowOpenPayload.MaxTitleBytes
        )
            throw new ArgumentException(
                "Window titles must fit in 4096 UTF-8 bytes without NUL.",
                nameof(title)
            );
    }

    internal static void ValidateSize(
        float width,
        float height,
        float? minimumWidth = null,
        float? minimumHeight = null
    )
    {
        if (!float.IsFinite(width) || width <= 0 || width < minimumWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }
        if (!float.IsFinite(height) || height <= 0 || height < minimumHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }
    }
}
