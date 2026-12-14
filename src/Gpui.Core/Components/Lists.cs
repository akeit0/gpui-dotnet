using System.Text;
using Gpui.Interop;

namespace Gpui;

/// <summary>A delayed hover request for a stable List/Table item. Declare ItemTooltip in the owning View.</summary>
public readonly record struct ListTooltipEvent
{
    internal ListTooltipEvent(int index, ulong itemId, ulong? contentRevision, ulong anchorId)
    {
        Index = index;
        ItemId = itemId;
        ContentRevision = contentRevision;
        AnchorId = anchorId;
    }

    public int Index { get; }
    public ulong ItemId { get; }
    public ulong? ContentRevision { get; }
    internal ulong AnchorId { get; }
}

/// <summary>
/// A right-click request for a stable List/Table item. Pass this value to ItemContextMenu in
/// the owning View's render. Native positioning expires on dismissal or anchor loss.
/// </summary>
public readonly record struct ListContextMenuEvent
{
    internal ListContextMenuEvent(int index, ulong itemId, ulong? contentRevision, ulong anchorId)
    {
        Index = index;
        ItemId = itemId;
        ContentRevision = contentRevision;
        AnchorId = anchorId;
    }

    public int Index { get; }
    public ulong ItemId { get; }
    public ulong? ContentRevision { get; }
    internal ulong AnchorId { get; }
}

/// <summary>
/// A request to select one List/Table item. The application decides whether to accept it and owns
/// selection state and presentation. Identity describes the accepted datasource snapshot.
/// </summary>
public readonly record struct ListSelectionEvent(
    int Index,
    ulong? ItemId,
    ulong? ContentRevision,
    ListSelectionSource Source
);

/// <summary>
/// An explicit List/Table item activation. Index and optional ItemId identify the item in the
/// accepted datasource; ContentRevision is absent for declarations without a content revision.
/// Cursor movement and application selection do not emit this event.
/// </summary>
public readonly record struct ListActivationEvent(
    int Index,
    ulong? ItemId,
    ulong? ContentRevision,
    ListActivationSource Source
);

/// <summary>Logical list growth direction.</summary>
public enum ListAlignment : uint
{
    Top = 0,
    Bottom = 1,
}

/// <summary>Virtualized list orientation. Items flow top-to-bottom or left-to-right.</summary>
public enum ListOrientation : uint
{
    Vertical = 0,
    Horizontal = 1,
}

/// <summary>
/// Declares the current shape and content identity of a virtualized datasource. Keep
/// <see cref="ContentRevision"/> stable across unrelated View renders and change it whenever
/// cached item output may have changed.
/// </summary>
public readonly struct ListDataSource
{
    public ListDataSource(int count, ulong contentRevision)
        : this(count, contentRevision, null) { }

    public ListDataSource(int count, ulong contentRevision, ulong? projectionRevision)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        Count = count;
        ContentRevision = contentRevision;
        ProjectionRevision = projectionRevision;
    }

    public int Count { get; }
    public ulong ContentRevision { get; }

    /// <summary>
    /// Optional identity/order stamp. Changing it resets cursor, scrolling, measurements, and
    /// cached items when the declaration is accepted, overriding queued positional hints.
    /// Keep it stable for content-only edits and valid Splice sequences. Adding or removing
    /// the stamp also resets an existing resource; zero is a valid stamp.
    /// </summary>
    public ulong? ProjectionRevision { get; }
}

/// <summary>
/// Native virtualization options. List items may have different heights; GPUI measures visible
/// items and retains those measurements. Managed rendering is requested in coarse batches.
/// Options that equal their defaults are not written into the render arena at all; native
/// applies the same defaults when an option is absent.
/// </summary>
public readonly struct ListOptions
{
    private readonly bool _initialized;

    public ListOptions(
        int batchSize = 48,
        float overdraw = 240,
        ListAlignment alignment = ListAlignment.Top,
        float? estimatedItemExtent = null,
        bool smoothScrolling = true,
        bool showScrollbar = true,
        bool scrollbarGutter = false,
        float scrollbarWidth = 8,
        ListOrientation orientation = ListOrientation.Vertical
    )
    {
        if (batchSize is < 1 or > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be 1..512.");
        }
        if (!float.IsFinite(overdraw) || overdraw < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(overdraw));
        }
        if ((uint)alignment > (uint)ListAlignment.Bottom)
        {
            throw new ArgumentOutOfRangeException(nameof(alignment));
        }
        if (estimatedItemExtent is { } extent && (!float.IsFinite(extent) || extent <= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedItemExtent));
        }
        if ((uint)orientation > (uint)ListOrientation.Horizontal)
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }
        ScrollOptions.ValidateScrollbarWidth(scrollbarWidth);
        BatchSize = batchSize;
        Overdraw = overdraw;
        Alignment = alignment;
        EstimatedItemExtent = estimatedItemExtent;
        SmoothScrolling = smoothScrolling;
        ShowScrollbar = showScrollbar;
        ScrollbarGutter = scrollbarGutter;
        ScrollbarWidth = scrollbarWidth;
        Orientation = orientation;
        _initialized = true;
    }

    public int BatchSize { get; }
    public float Overdraw { get; }
    public ListAlignment Alignment { get; }

    /// <summary>
    /// The size hint for unmeasured items along the scroll axis: heights in a vertical
    /// list, widths in a horizontal one. Replaced by actual measurements as items render.
    /// Null omits the hint; native defaults to 40 px vertically and 160 px horizontally.
    /// </summary>
    public float? EstimatedItemExtent { get; }
    public bool SmoothScrolling { get; }
    public bool ShowScrollbar { get; }
    public bool ScrollbarGutter { get; }
    public float ScrollbarWidth { get; }

    /// <summary>
    /// The scroll axis of the virtualized list. Horizontal lists lay items out left-to-right
    /// with per-item measured widths; <see cref="Alignment"/> maps to start (Top) or end
    /// (Bottom) anchoring and <see cref="Overdraw"/> extends along the horizontal axis.
    /// </summary>
    public ListOrientation Orientation { get; }

    internal int EffectiveBatchSize => _initialized ? BatchSize : 48;
    internal float EffectiveOverdraw => _initialized ? Overdraw : 240;
    internal ListAlignment EffectiveAlignment => _initialized ? Alignment : ListAlignment.Top;
    internal float? EffectiveEstimatedItemExtent => _initialized ? EstimatedItemExtent : null;
    internal ListOrientation EffectiveOrientation =>
        _initialized ? Orientation : ListOrientation.Vertical;
    internal bool EffectiveSmoothScrolling => !_initialized || SmoothScrolling;
    internal bool EffectiveShowScrollbar => !_initialized || ShowScrollbar;
    internal bool EffectiveScrollbarGutter => _initialized && ScrollbarGutter;
    internal float EffectiveScrollbarWidth => _initialized ? ScrollbarWidth : 8;
}

/// <summary>
/// Optional imperative handle for a virtualized list declared by the same View with ui.List().
/// Use Splice when item identity/order changes so native measurements can be retained precisely.
/// A default controller is assigned a stable key when passed by reference to ui.List() or ui.Table().
/// </summary>
public readonly struct ListController
{
    private readonly ViewBase? _owner;
    private readonly byte[]? _utf8Key;

    internal ListController(ViewBase owner, string key)
    {
        _owner = owner;
        _utf8Key = Encoding.UTF8.GetBytes(key);
    }

    internal ListController(ViewBase owner, ReadOnlySpan<byte> utf8Key)
    {
        _owner = owner;
        _utf8Key = utf8Key.ToArray();
    }

    public bool IsDefault => _owner is null;

    /// <summary>The owning view is mounted. A command can still find its resource absent.</summary>
    public bool IsAttached => _owner?.Runtime.IsMounted == true;

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TryScrollToItem(int index) =>
        ControllerCommand.Try(
            _owner,
            this,
            index,
            static (target, arg) => target.ScrollToItem(arg)
        );

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TryRefresh(int start, int count) =>
        ControllerCommand.Try(
            _owner,
            this,
            (start, count),
            static (target, arg) => target.Refresh(arg.start, arg.count)
        );

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TryReset(int itemCount) =>
        ControllerCommand.Try(_owner, this, itemCount, static (target, arg) => target.Reset(arg));

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TrySplice(int start, int removedCount, int insertedCount) =>
        ControllerCommand.Try(
            _owner,
            this,
            (start, removedCount, insertedCount),
            static (target, arg) => target.Splice(arg.start, arg.removedCount, arg.insertedCount)
        );

    internal ReadOnlySpan<byte> Utf8KeySpan => _utf8Key;

    public void ScrollToItem(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.List,
                ResourceCommandKind.ListScrollToItem,
                null,
                checked((uint)index),
                0,
                Utf8Key: Utf8KeyArray
            )
        );
    }

    public void Splice(int start, int removedCount, int insertedCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(removedCount);
        ArgumentOutOfRangeException.ThrowIfNegative(insertedCount);
        var packed = ((ulong)checked((uint)removedCount) << 32) | checked((uint)insertedCount);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.List,
                ResourceCommandKind.ListSplice,
                null,
                checked((uint)start),
                packed,
                Utf8Key: Utf8KeyArray
            )
        );
        Owner.Runtime.InvalidateFromController();
    }

    /// <summary>
    /// Invalidates a stable item range without changing item count. Use this when item content or
    /// height changes and GPUI must discard measurements for the affected items.
    /// </summary>
    public void Refresh(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        DispatchRefresh(start, count);
        Owner.Runtime.InvalidateFromController();
    }

    /// <summary>
    /// Invalidates multiple stable item ranges with one managed update. Each range is queued as
    /// a standard Refresh command; native commits the whole queued sequence in one pass, so
    /// cached batches and measurements are discarded only where the ranges intersect. Ranges use
    /// the item indices of the snapshot that carries them, exactly like <see cref="Refresh"/>.
    /// </summary>
    public void RefreshRanges(params ReadOnlySpan<(int Start, int Count)> ranges)
    {
        if (ranges.Length == 0)
        {
            throw new ArgumentException("At least one refresh range is required.", nameof(ranges));
        }
        foreach (var (start, count) in ranges)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
        }
        foreach (var (start, count) in ranges)
        {
            DispatchRefresh(start, count);
        }
        Owner.Runtime.InvalidateFromController();
    }

    private void DispatchRefresh(int start, int count) =>
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.List,
                ResourceCommandKind.ListRefresh,
                null,
                checked((uint)start),
                checked((uint)count),
                Utf8Key: Utf8KeyArray
            )
        );

    public void Reset(int itemCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(itemCount);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.List,
                ResourceCommandKind.ListReset,
                null,
                checked((uint)itemCount),
                0,
                Utf8Key: Utf8KeyArray
            )
        );
        Owner.Runtime.InvalidateFromController();
    }

    private ViewBase Owner =>
        _owner ?? throw new InvalidOperationException("Default ListController cannot be used.");
    private byte[] Utf8KeyArray =>
        _utf8Key ?? throw new InvalidOperationException("Default ListController cannot be used.");
}
