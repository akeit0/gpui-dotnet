namespace Gpui;

public readonly record struct TrayItem(string Label, Action Callback)
{
    public static TrayItem Command(string label, Action callback) => new(label, callback);
}

/// <summary>A Windows notification icon. Left-click invokes the first item and right-click opens the menu.</summary>
public sealed class TrayOptions
{
    public required string Tooltip { get; init; }

    /// <summary>Optional .ico path. Windows supplies the default icon if loading fails.</summary>
    public string? IconPath { get; init; }
    public required IReadOnlyList<TrayItem> Items { get; init; }

    internal TrayOptions Snapshot()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Tooltip);
        ArgumentNullException.ThrowIfNull(Items);
        if (Tooltip.Length > 127 || Tooltip.Contains('\0'))
            throw new ArgumentException(
                "Tray tooltips must fit in 127 UTF-16 code units without NUL.",
                nameof(Tooltip)
            );
        if (IconPath?.Contains('\0') == true)
            throw new ArgumentException("Icon paths cannot contain NUL.", nameof(IconPath));
        var items = Items.ToArray();
        if (items.Length is < 1 or > 64)
            throw new ArgumentOutOfRangeException(
                nameof(Items),
                "A tray menu requires 1 to 64 items."
            );
        long size =
            24L
            + System.Text.Encoding.UTF8.GetByteCount(Tooltip)
            + System.Text.Encoding.UTF8.GetByteCount(IconPath ?? "");
        foreach (var (label, callback) in items)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(label);
            ArgumentNullException.ThrowIfNull(callback);
            if (label.Contains('\0'))
                throw new ArgumentException("Menu labels cannot contain NUL.", nameof(Items));
            size += 12L + System.Text.Encoding.UTF8.GetByteCount(label);
        }
        if (size > 1_048_576)
            throw new ArgumentException("Tray payload exceeds 1 MiB.", nameof(Items));
        return new TrayOptions
        {
            Tooltip = Tooltip,
            IconPath = IconPath,
            Items = items,
        };
    }
}
