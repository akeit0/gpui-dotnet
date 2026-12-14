namespace Gpui;

public sealed class ApplicationImages
{
    private readonly Application _app;

    internal ApplicationImages(Application app) => _app = app;

    /// <summary>
    /// Overrides the native image-cache spill budget: recently-visible images kept decoded
    /// past their live range. A zero <paramref name="maxBytes"/> disables the spill tier
    /// (pure live-set, minimal memory); a zero <paramref name="maxEntries"/> leaves the entry
    /// count uncapped. Omitting this call keeps the native defaults (100 MiB, 64 entries).
    /// Existing windows reconcile on their next render so a shrunken budget trims promptly.
    /// </summary>
    public void SetBudget(ulong maxBytes, ulong maxEntries)
    {
        _app.Publish(
            host => host?.SetImageCacheBudget(maxBytes, maxEntries),
            _ => Budget = (maxBytes, maxEntries)
        );
    }

    /// <summary>
    /// Drops one image path from every view's native image cache, releasing its decoded bytes
    /// and GPU texture. The next paint reloads the file from disk. Unknown paths are a silent
    /// no-op. Use this after overwriting a file whose path stays mounted; the cache keys by
    /// path and never revalidates content on its own. The path must match the value passed to
    /// the image element exactly.
    /// </summary>
    public void Evict(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _app.Publish(host => host?.EvictImage(path));
    }

    internal (ulong MaxBytes, ulong MaxEntries)? Budget { get; private set; }
}
