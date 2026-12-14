namespace Gpui;

/// <summary>
/// Limits for recently visible images that stay decoded after leaving the live set. Images
/// a snapshot still declares are always kept.
/// </summary>
/// <param name="MaxBytes">Decoded bytes kept for off-screen images. Zero keeps none.</param>
/// <param name="MaxEntries">Most off-screen images kept, or null for no count limit.</param>
public readonly record struct ImageCacheBudget(ulong MaxBytes, ulong? MaxEntries = null)
{
    /// <summary>The native default: 100 MiB and at most 64 off-screen images.</summary>
    public static ImageCacheBudget Default => new(100UL << 20, 64);

    /// <summary>Keep only images the current snapshots declare.</summary>
    public static ImageCacheBudget LiveOnly => new(0);
}
