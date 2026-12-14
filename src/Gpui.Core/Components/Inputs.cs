using System.Diagnostics;
using System.Text;
using Gpui.Interop;

namespace Gpui;

/// <summary>
/// Result of an opt-in conditional write. Revision describes native state at the decision,
/// not necessarily at delivery. RequestId is supplied by the caller; no input text is included.
/// </summary>
public readonly record struct InputWriteResult(
    ulong RequestId,
    InputWriteOutcome Outcome,
    ulong Revision
);

/// <summary>Initial configuration for a retained native single-line input.</summary>
public readonly struct InputOptions
{
    public InputOptions(
        string? initialValue = null,
        string? placeholder = null,
        bool disabled = false,
        bool readOnly = false,
        bool password = false
    )
    {
        InitialValue = initialValue ?? string.Empty;
        Placeholder = placeholder ?? string.Empty;
        Disabled = disabled;
        ReadOnly = readOnly;
        Password = password;
    }

    /// <summary>
    /// Value used only when the native resource is first created. Use <see cref="InputController.SetValue"/>
    /// for subsequent programmatic changes.
    /// </summary>
    public string? InitialValue { get; }

    public string? Placeholder { get; }
    public bool Disabled { get; }
    public bool ReadOnly { get; }
    public bool Password { get; }

    internal ReadOnlySpan<char> EffectiveInitialValue => InitialValue ?? string.Empty;
    internal ReadOnlySpan<char> EffectivePlaceholder => Placeholder ?? string.Empty;
}

/// <summary>
/// Allocation-free UTF-8 initial configuration for a retained native single-line input.
/// The supplied spans are copied directly into the current render arena.
/// </summary>
public readonly ref struct Utf8InputOptions
{
    public Utf8InputOptions(
        ReadOnlySpan<byte> initialValue = default,
        ReadOnlySpan<byte> placeholder = default,
        bool disabled = false,
        bool readOnly = false,
        bool password = false
    )
    {
        InitialValue = initialValue;
        Placeholder = placeholder;
        Disabled = disabled;
        ReadOnly = readOnly;
        Password = password;
    }

    public ReadOnlySpan<byte> InitialValue { get; }
    public ReadOnlySpan<byte> Placeholder { get; }
    public bool Disabled { get; }
    public bool ReadOnly { get; }
    public bool Password { get; }
}

/// <summary>
/// Snapshot of an input's native state when an opt-in event is emitted. The UTF-8 value is owned
/// by this event and remains valid across asynchronous handlers. UTF-16 decoding is lazy.
/// </summary>
public sealed class InputEvent
{
    private readonly byte[] _utf8Value;
    private string? _value;

    internal InputEvent(InputEventKind kind, byte[] utf8Value, bool isFocused, ulong revision)
    {
        Kind = kind;
        _utf8Value = utf8Value;
        IsFocused = isFocused;
        Revision = revision;
    }

    public InputEventKind Kind { get; }

    /// <summary>The native value without a UTF-8 to UTF-16 conversion.</summary>
    public ReadOnlyMemory<byte> Utf8Value => _utf8Value;

    /// <summary>The value decoded to UTF-16 on first access.</summary>
    public string Value => _value ??= Encoding.UTF8.GetString(_utf8Value);

    public bool IsFocused { get; }

    /// <summary>
    /// Nonzero native value/composition token for conditional replacement. Tokens change for
    /// controller writes and IME edits too, and are not reused when an input is recreated.
    /// Selection and focus alone do not change the token; treat it as opaque, not an edit count.
    /// </summary>
    public ulong Revision { get; }
}

/// <summary>
/// Imperative handle for a retained native input declared by the same View with ui.Input().
/// Native user edits do not require controller calls.
/// A default controller is assigned a stable key when passed by reference to ui.Input().
/// </summary>
[DebuggerDisplay("{DebuggerView,nq}")]
public readonly struct InputController
{
    private readonly ViewBase? _owner;
    private readonly byte[]? _utf8Key;

    internal InputController(ViewBase owner, string key)
    {
        _owner = owner;
        _utf8Key = Encoding.UTF8.GetBytes(key);
    }

    internal InputController(ViewBase owner, ReadOnlySpan<byte> utf8Key)
    {
        _owner = owner;
        _utf8Key = utf8Key.ToArray();
    }

    /// <summary>Internal constructor that takes ownership of an already-encoded key array.</summary>
    internal InputController(ViewBase owner, byte[] utf8Key)
    {
        _owner = owner;
        _utf8Key = utf8Key;
    }

    public bool IsDefault => _owner is null;

    /// <summary>The owning view is mounted. A command can still find its resource absent.</summary>
    public bool IsAttached => _owner?.Runtime.IsMounted == true;

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TryFocus() =>
        ControllerCommand.Try(_owner, this, 0, static (target, _) => target.Focus());

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TryBlur() =>
        ControllerCommand.Try(_owner, this, 0, static (target, _) => target.Blur());

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TrySelectAll() =>
        ControllerCommand.Try(_owner, this, 0, static (target, _) => target.SelectAll());

    /// <summary>Returns false if the owner or target is unavailable. Other errors propagate.</summary>
    public bool TrySetValue(ReadOnlySpan<byte> value) =>
        ControllerCommand.Try(_owner, this, value, static (target, arg) => target.SetValue(arg));

    public bool TrySetValue(string value) =>
        ControllerCommand.Try(_owner, this, value, static (target, arg) => target.SetValue(arg));

    internal ReadOnlySpan<byte> Utf8KeySpan => _utf8Key;

    private string DebuggerView
    {
        get
        {
            if (_utf8Key is null)
            {
                return "unbound";
            }
            return ResourceKeys.TryDecodeAutoKey(_utf8Key, out var id) ? $"auto:{id}" : "explicit";
        }
    }

    public void Focus() => Dispatch(ResourceCommandKind.InputFocus);

    public void Blur() => Dispatch(ResourceCommandKind.InputBlur);

    public void SelectAll() => Dispatch(ResourceCommandKind.InputSelectAll);

    /// <summary>
    /// Replaces a changed native value and moves the caret to its end. An identical value
    /// after single-line normalization preserves selection, composition, and scrolling.
    /// </summary>
    public void SetValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.Input,
                ResourceCommandKind.InputSetValue,
                null,
                0,
                0,
                value,
                Utf8KeyArray
            )
        );
    }

    /// <summary>
    /// Replaces a changed native value from UTF-8 and moves the caret to its end. An identical
    /// normalized value preserves selection, composition, and scrolling. The bytes are
    /// trusted: they must contain valid UTF-8 with no interior NUL, and are copied so the
    /// command remains safe after this call returns.
    /// </summary>
    public void SetValue(ReadOnlySpan<byte> utf8Value)
    {
        Owner.Runtime.DispatchUtf8InputValue(Utf8KeyArray, utf8Value);
    }

    /// <summary>
    /// Queues a replacement using an <see cref="InputEvent.Revision"/>. Native delivery silently
    /// ignores stale revisions and, by default, active IME composition. Preserve keeps current
    /// UTF-16 selection offsets and direction, clamped forward to grapheme boundaries in the new
    /// value. MoveToEnd moves the caret to the end. CancelComposition permits replacement during
    /// composition. Identical normalized values preserve all editing state regardless of policy.
    /// Successful changes advance the revision without emitting events.
    /// </summary>
    public void SetValueIfCurrent(
        string value,
        ulong expectedRevision,
        InputSelectionPolicy selection = InputSelectionPolicy.Preserve,
        InputCompositionPolicy composition = InputCompositionPolicy.RejectWhileComposing
    )
    {
        ArgumentNullException.ThrowIfNull(value);
        var policies = ValidateReplacement(expectedRevision, selection, composition);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.Input,
                ResourceCommandKind.InputSetValueIfCurrent,
                null,
                expectedRevision,
                policies,
                value,
                Utf8KeyArray
            )
        );
    }

    /// <summary>
    /// UTF-8 form of conditional replacement with the same revision, selection, and composition
    /// policies. Bytes must contain valid UTF-8 with no interior NUL and are copied before return.
    /// </summary>
    public void SetValueIfCurrent(
        ReadOnlySpan<byte> utf8Value,
        ulong expectedRevision,
        InputSelectionPolicy selection = InputSelectionPolicy.Preserve,
        InputCompositionPolicy composition = InputCompositionPolicy.RejectWhileComposing
    )
    {
        var policies = ValidateReplacement(expectedRevision, selection, composition);
        Owner.Runtime.DispatchUtf8InputValue(
            Utf8KeyArray,
            utf8Value,
            ResourceCommandKind.InputSetValueIfCurrent,
            expectedRevision,
            policies
        );
    }

    private static ulong ValidateReplacement(
        ulong expectedRevision,
        InputSelectionPolicy selection,
        InputCompositionPolicy composition
    )
    {
        ArgumentOutOfRangeException.ThrowIfZero(expectedRevision);
        if (selection is not (InputSelectionPolicy.Preserve or InputSelectionPolicy.MoveToEnd))
        {
            throw new ArgumentOutOfRangeException(nameof(selection));
        }
        if (
            composition
            is not (
                InputCompositionPolicy.RejectWhileComposing
                or InputCompositionPolicy.CancelComposition
            )
        )
        {
            throw new ArgumentOutOfRangeException(nameof(composition));
        }
        return (ulong)selection | ((ulong)composition << 1);
    }

    /// <summary>
    /// Queues a conditional write and reports its decision through the input's OnWriteCompleted
    /// binding. Request IDs must be 1..2^62-1; use distinct IDs for outstanding writes. Delivery
    /// is not guaranteed after resource removal, event rebinding, or owner retirement.
    /// </summary>
    public void SetValueIfCurrentWithResult(
        string value,
        ulong expectedRevision,
        ulong requestId,
        InputSelectionPolicy selection = InputSelectionPolicy.Preserve,
        InputCompositionPolicy composition = InputCompositionPolicy.RejectWhileComposing
    )
    {
        ArgumentNullException.ThrowIfNull(value);
        var packed = PackWriteRequest(expectedRevision, requestId, selection, composition);
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(
                ResourceKind.Input,
                ResourceCommandKind.InputSetValueIfCurrentWithResult,
                null,
                expectedRevision,
                packed,
                value,
                Utf8KeyArray
            )
        );
    }

    /// <summary>UTF-8 form of the opt-in conditional write. Bytes are copied before return.</summary>
    public void SetValueIfCurrentWithResult(
        ReadOnlySpan<byte> utf8Value,
        ulong expectedRevision,
        ulong requestId,
        InputSelectionPolicy selection = InputSelectionPolicy.Preserve,
        InputCompositionPolicy composition = InputCompositionPolicy.RejectWhileComposing
    )
    {
        var packed = PackWriteRequest(expectedRevision, requestId, selection, composition);
        Owner.Runtime.DispatchUtf8InputValue(
            Utf8KeyArray,
            utf8Value,
            ResourceCommandKind.InputSetValueIfCurrentWithResult,
            expectedRevision,
            packed
        );
    }

    private static ulong PackWriteRequest(
        ulong revision,
        ulong requestId,
        InputSelectionPolicy selection,
        InputCompositionPolicy composition
    )
    {
        ArgumentOutOfRangeException.ThrowIfZero(requestId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(requestId, ulong.MaxValue >> 2);
        return (requestId << 2) | ValidateReplacement(revision, selection, composition);
    }

    private void Dispatch(ResourceCommandKind command) =>
        Owner.Runtime.DispatchResourceCommand(
            new ResourceCommand(ResourceKind.Input, command, null, 0, 0, null, Utf8KeyArray)
        );

    private ViewBase Owner =>
        _owner ?? throw new InvalidOperationException("Default InputController cannot be used.");
    private byte[] Utf8KeyArray =>
        _utf8Key ?? throw new InvalidOperationException("Default InputController cannot be used.");
}
