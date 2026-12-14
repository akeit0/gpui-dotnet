namespace Gpui;

public sealed class ApplicationImages
{
    private readonly Application _app;

    internal ApplicationImages(Application app) => _app = app;

    /// <summary>
    /// Replaces the process-wide image-cache budget. Omitting this call keeps
    /// <see cref="ImageCacheBudget.Default"/>. Existing windows trim on their next render.
    /// </summary>
    public void SetBudget(ImageCacheBudget budget)
    {
        if (budget.MaxEntries == 0)
            throw new ArgumentOutOfRangeException(
                nameof(budget),
                "MaxEntries must be positive. Use null for no count limit or ImageCacheBudget.LiveOnly."
            );
        // Native encodes "no count limit" as zero entries.
        var maxBytes = budget.MaxBytes;
        var maxEntries = budget.MaxEntries ?? 0;
        _app.Publish(
            host => host?.SetImageCacheBudget(maxBytes, maxEntries),
            host =>
            {
                if (host is null && Budget is null)
                    _app.RequireStartupSlot("SetImageBudget");
                Budget = (maxBytes, maxEntries);
            }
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
