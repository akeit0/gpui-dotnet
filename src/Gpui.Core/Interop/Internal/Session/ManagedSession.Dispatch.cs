using System.Text;
using Gpui;

namespace Gpui.Interop.Internal.Session;

internal sealed unsafe partial class ManagedSession
{
    internal void DispatchNativeExtensionCommand(
        uint ownerView,
        uint schemaVersion,
        ulong schemaHash,
        ReadOnlySpan<byte> extensionId,
        ReadOnlySpan<byte> componentKind,
        ReadOnlySpan<byte> utf8Key,
        ushort command,
        ushort flags,
        ulong expectedRevision,
        ReadOnlySpan<byte> payload
    )
    {
        if (!IsAcceptingWork || ownerView == 0)
        {
            throw new GpuiException(
                NativeStatusDomain.ExtensionCommand,
                -31,
                "Dispatch",
                _sessionId,
                "The session is no longer available."
            );
        }

        fixed (byte* extensionIdPointer = extensionId)
        fixed (byte* componentKindPointer = componentKind)
        fixed (byte* keyPointer = utf8Key)
        fixed (byte* payloadPointer = payload)
        {
            var native = new NativeExtensionCommand
            {
                owner_view = ownerView,
                command = command,
                flags = flags,
                schema_version = schemaVersion,
                reserved = 0,
                schema_hash = schemaHash,
                expected_revision = expectedRevision,
                extension_id = extensionIdPointer,
                extension_id_length = extensionId.Length,
                component_kind = componentKindPointer,
                component_kind_length = componentKind.Length,
                key = keyPointer,
                key_length = utf8Key.Length,
                payload = payloadPointer,
                payload_length = payload.Length,
            };
            var status = _runtime.Api->dispatch_extension_command(_sessionId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new GpuiException(
                    NativeStatusDomain.ExtensionCommand,
                    status,
                    command.ToString(),
                    _sessionId,
                    $"Native extension command {command} failed for session {_sessionId}, owner {ownerView}, "
                        + $"extension '{Encoding.UTF8.GetString(extensionId)}', component '{Encoding.UTF8.GetString(componentKind)}', "
                        + $"key '{Encoding.UTF8.GetString(utf8Key)}': {NativeStatus.Describe(NativeStatusDomain.ExtensionCommand, status)}."
                );
            }
        }
    }

    internal void DispatchResourceCommand(uint ownerView, ResourceCommand command)
    {
        if (!IsAcceptingWork || ownerView == 0)
        {
            throw new GpuiException(
                NativeStatusDomain.ResourceCommand,
                -31,
                "Dispatch",
                _sessionId,
                "The session is no longer available."
            );
        }
        if (command.Utf8Key is null && string.IsNullOrEmpty(command.Key))
        {
            throw new ArgumentException("A native resource key cannot be empty.", nameof(command));
        }

        var keyUtf8 = command.Utf8Key ?? Encoding.UTF8.GetBytes(command.Key!);
        var dataUtf8 = command.Data is null
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(command.Data);
        fixed (byte* key = keyUtf8)
        fixed (byte* data = dataUtf8)
        {
            var native = new NativeResourceCommand
            {
                owner_view = ownerView,
                resource_kind = (ushort)command.ResourceKind,
                command = (ushort)command.Command,
                key = key,
                key_length = keyUtf8.Length,
                data = data,
                data_length = dataUtf8.Length,
                reserved = 0,
                a = command.A,
                b = command.B,
            };
            var status = _runtime.Api->dispatch_command(_sessionId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new GpuiException(
                    NativeStatusDomain.ResourceCommand,
                    status,
                    command.Command.ToString(),
                    _sessionId,
                    $"Native {command.Command} failed for session {_sessionId}, owner {ownerView}, "
                        + $"resource {command.ResourceKind}, key '{Encoding.UTF8.GetString(keyUtf8)}': "
                        + $"{NativeStatus.Describe(NativeStatusDomain.ResourceCommand, status)}."
                );
            }
        }
    }

    internal void DispatchUtf8InputValue(
        uint ownerView,
        ReadOnlySpan<byte> utf8Key,
        ReadOnlySpan<byte> utf8Value,
        ResourceCommandKind command = ResourceCommandKind.InputSetValue,
        ulong expectedRevision = 0,
        ulong policies = 0
    )
    {
        if (!IsAcceptingWork || ownerView == 0)
        {
            throw new GpuiException(
                NativeStatusDomain.ResourceCommand,
                -31,
                "Dispatch",
                _sessionId,
                "The session is no longer available."
            );
        }
        if (utf8Key.IsEmpty)
        {
            throw new ArgumentException("A native resource key cannot be empty.", nameof(utf8Key));
        }

        fixed (byte* key = utf8Key)
        fixed (byte* data = utf8Value)
        {
            var native = new NativeResourceCommand
            {
                owner_view = ownerView,
                resource_kind = (ushort)ResourceKind.Input,
                command = (ushort)command,
                key = key,
                key_length = utf8Key.Length,
                data = data,
                data_length = utf8Value.Length,
                reserved = 0,
                a = expectedRevision,
                b = policies,
            };
            var status = _runtime.Api->dispatch_command(_sessionId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new GpuiException(
                    NativeStatusDomain.ResourceCommand,
                    status,
                    command.ToString(),
                    _sessionId,
                    $"Native {command} failed for session {_sessionId}, owner {ownerView}, "
                        + $"key '{Encoding.UTF8.GetString(utf8Key)}': {NativeStatus.Describe(NativeStatusDomain.ResourceCommand, status)}."
                );
            }
        }
    }

    internal void DispatchClick(ulong eventToken, ClickEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchClickCore(id, data)
        );

    internal void DispatchInput(ulong eventToken, InputEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchInputCore(id, data)
        );

    internal void DispatchInputWrite(ulong eventToken, InputWriteResult value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchInputWriteCore(id, data)
        );

    internal void DispatchListActivation(ulong eventToken, ListActivationEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchListActivationCore(id, data)
        );

    internal void DispatchListContextMenu(ulong eventToken, ListContextMenuEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchListContextMenuCore(id, data)
        );

    internal void DispatchListTooltip(ulong eventToken, ListTooltipEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchListTooltipCore(id, data)
        );

    internal void DispatchShortcut(ulong eventToken) =>
        DispatchEvent(
            eventToken,
            0,
            static (owner, id, _) => owner.Runtime.Events.DispatchShortcutCore(id)
        );

    internal void DispatchListSelection(ulong eventToken, ListSelectionEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchListSelectionCore(id, data)
        );

    internal void DispatchSlider(ulong eventToken, SliderEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchSliderCore(id, data)
        );

    internal void DispatchDock(ulong eventToken, DockEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchDockCore(id, data)
        );

    internal void DispatchKey(ulong eventToken, KeyEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchKeyCore(id, data)
        );

    internal void DispatchMouse(ulong eventToken, MouseEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchMouseCore(id, data)
        );

    internal void DispatchModifiers(ulong eventToken, ModifiersEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchModifiersCore(id, data)
        );

    internal void DispatchHover(ulong eventToken, HoverEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchHoverCore(id, data)
        );

    internal void DispatchMouseMove(ulong eventToken, MouseMoveEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchMouseMoveCore(id, data)
        );

    internal void DispatchScrollWheel(ulong eventToken, ScrollWheelEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchScrollWheelCore(id, data)
        );

    internal void DispatchFileDrop(ulong eventToken, FileDropEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchFileDropCore(id, data)
        );

    internal void DispatchNativeExtension(ulong eventToken, NativeExtensionEvent value) =>
        DispatchEvent(
            eventToken,
            value,
            static (owner, id, data) => owner.Runtime.Events.DispatchNativeExtensionCore(id, data)
        );

    private void DispatchEvent<TEvent>(
        ulong eventToken,
        TEvent value,
        Action<ViewBase, uint, TEvent> dispatch
    )
    {
        ThrowIfUnavailable();
        using var execution = Execution.Enter(ExecutionPhase.Event);
        RequireAcceptedRender();
        try
        {
            var viewHandle = (uint)(eventToken >> 32);
            var handlerId = (uint)eventToken;
            if (viewHandle == 0 || !ViewEventRegistry.IsWellFormedEventId(handlerId))
            {
                throw new InvalidOperationException("Malformed event token.");
            }
            if (!_viewsByHandle.TryGetValue(viewHandle, out var owner))
            {
                if (viewHandle <= _nextViewHandle)
                {
                    return;
                }
                throw new InvalidOperationException(
                    $"Event references unmounted or unknown view handle {viewHandle}."
                );
            }

            dispatch(owner, handlerId, value);
            ThrowIfUnavailable();
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
            throw;
        }
    }
}
