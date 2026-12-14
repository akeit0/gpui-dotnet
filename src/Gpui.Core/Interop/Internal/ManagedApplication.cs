using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Gpui;
using Gpui.Interop.Internal.Session;

namespace Gpui.Interop.Internal;

/// <summary>
/// Manages the lifetime of native windows for a single <see cref="Application"/>.
/// </summary>
internal sealed class ManagedApplication : IGpuiApplicationHost
{
    private readonly NativeRuntime _runtime;
    private readonly ulong _applicationId;
    private readonly Application _application;

    // Tray requests are best-effort: hosts without a system tray ignore them.
    private readonly bool _supportsTray;
    private readonly ConcurrentDictionary<ulong, ManagedSession> _sessions = new();
    private readonly MenuGenerations _menuActions = new();
    private long _nextMenuActionId;
    private Exception? _failure;
    private int _stopped;

    internal ManagedApplication(NativeRuntime runtime, ulong applicationId, Application application)
    {
        _runtime = runtime;
        _applicationId = applicationId;
        _application = application;
        _supportsTray = runtime.Capabilities.SystemTray;
    }

    internal Exception? Failure => Volatile.Read(ref _failure);

    internal void RecordFailure(Exception exception) =>
        Interlocked.CompareExchange(ref _failure, exception, null);

    internal void ApplyManagedCodeUpdate()
    {
        if (Volatile.Read(ref _stopped) != 0)
        {
            return;
        }

        var sessions = _sessions.Values.ToArray();
        foreach (var session in sessions)
        {
            session.PrepareManagedCodeUpdate();
        }

        try
        {
            // Invalidation is queued before native schedules the frame. The render callback
            // consumes it on the application thread before using retained fragments.
            Dispatch(AppCommand.RefreshCode, 0);
        }
        catch
        {
            // Preserve a useful managed-only fallback if registration or shutdown races the
            // metadata callback. Native row caches still require a later successful update.
            foreach (var session in sessions)
            {
                session.InvalidateAllViews();
            }
            throw;
        }
    }

    internal void Start()
    {
        _application.Execution.BindThread();
        _application.AttachHost(this);
    }

    internal int Ready() => _application.NativeReady() ? 0 : -121;

    public void SetMenuBar(IReadOnlyList<Menu> menus)
    {
        ApplicationExecution.AssertEffectsAllowed();
        ArgumentNullException.ThrowIfNull(menus);
        Menu.Validate(menus, nameof(menus));

        var records = new List<NativeMenuRecord>();
        var titleBytes = new List<byte>();
        var titleOffsets = new List<int>();
        var actions = new Dictionary<ulong, Action>();

        foreach (var menu in menus)
        {
            AddMenu(menu, uint.MaxValue, records, titleBytes, titleOffsets, actions);
        }

        var titles = titleBytes.ToArray();
        var generation = _menuActions.Stage(actions);
        try
        {
            unsafe
            {
                fixed (NativeMenuRecord* nativeRecords = records.ToArray())
                fixed (byte* nativeTitles = titles)
                {
                    for (var index = 0; index < records.Count; index++)
                    {
                        nativeRecords[index].title = nativeTitles + titleOffsets[index];
                    }

                    var native = new NativeMenuCommand
                    {
                        items = nativeRecords,
                        item_length = records.Count,
                        reserved = 0,
                        reserved2 = 0,
                        generation = generation,
                    };
                    var status = _runtime.Api->dispatch_application_menu(_applicationId, &native);
                    GC.KeepAlive(_runtime);
                    if (status != 0)
                    {
                        throw new GpuiException(
                            NativeStatusDomain.ApplicationMenu,
                            status,
                            "ApplicationMenu",
                            _applicationId,
                            $"Native menu update failed for application {_applicationId}: {NativeStatus.Describe(NativeStatusDomain.ApplicationMenu, status)}."
                        );
                    }
                }
            }
        }
        catch
        {
            _menuActions.Reject(generation);
            throw;
        }
    }

    private readonly MenuGenerations _trayActions = new();

    internal void MenuApplied(ulong generation, ushort command = 0)
    {
        if (command == 0)
            _menuActions.Applied(generation);
        else if ((AppCommand)command is AppCommand.SetTray or AppCommand.RemoveTray)
            _trayActions.Applied(generation);
        else
            throw new InvalidOperationException("Unknown menu acknowledgement.");
    }

    public void SetTray(TrayOptions? tray)
    {
        if (!_supportsTray)
            return;
        var actions = new Dictionary<ulong, Action>();
        var payload = tray is null ? [] : EncodeTray(tray, actions);
        var generation = _trayActions.Stage(actions);
        try
        {
            Dispatch(
                tray is null ? AppCommand.RemoveTray : AppCommand.SetTray,
                0,
                payload,
                generation: generation
            );
        }
        catch
        {
            _trayActions.Reject(generation);
            throw;
        }
    }

    private byte[] EncodeTray(TrayOptions tray, Dictionary<ulong, Action> actions)
    {
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        var tooltip = Encoding.UTF8.GetBytes(tray.Tooltip);
        var icon = Encoding.UTF8.GetBytes(tray.IconPath ?? "");
        writer.Write(1u);
        writer.Write(tray.Items.Count);
        writer.Write(tooltip.Length);
        writer.Write(icon.Length);
        writer.Write(0UL);
        writer.Write(tooltip);
        writer.Write(icon);
        foreach (var (label, callback) in tray.Items)
        {
            var id = checked((ulong)Interlocked.Increment(ref _nextMenuActionId));
            actions.Add(id, callback);
            var bytes = Encoding.UTF8.GetBytes(label);
            writer.Write(id);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        return payload.ToArray();
    }

    public void SetTheme(Theme theme)
    {
        ApplicationExecution.AssertEffectsAllowed();
        ArgumentNullException.ThrowIfNull(theme);
        var payload = NativeThemePayload.From(theme);
        Dispatch(
            AppCommand.SetTheme,
            0,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref payload, 1))
        );
    }

    public void InvalidateTheme()
    {
        foreach (var session in _sessions.Values)
            session.InvalidateAllViews();
    }

    public void SetImageCacheBudget(ulong maxBytes, ulong maxEntries)
    {
        ApplicationExecution.AssertEffectsAllowed();
        var payload = new NativeImageCacheBudget
        {
            Version = NativeImageCacheBudget.CurrentVersion,
            Reserved = 0,
            MaxBytes = maxBytes,
            MaxEntries = maxEntries,
        };
        Dispatch(
            AppCommand.SetImageBudget,
            0,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref payload, 1))
        );
    }

    internal int MenuAction(ulong actionId)
    {
        if (Failure is not null || Volatile.Read(ref _stopped) != 0)
        {
            return -65;
        }
        var callback = _menuActions.Find(actionId) ?? _trayActions.Find(actionId);
        if (callback is null)
            return -64;

        try
        {
            using var execution = _application.Execution.Enter(ExecutionPhase.Event);
            callback();
            return 0;
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
            return -65;
        }
    }

    private void AddMenu(
        Menu menu,
        uint parent,
        List<NativeMenuRecord> records,
        List<byte> titleBytes,
        List<int> titleOffsets,
        Dictionary<ulong, Action> actions
    )
    {
        var menuIndex = checked((uint)records.Count);
        AddRecord(1, parent, 0, menu.Title, records, titleBytes, titleOffsets);
        foreach (var item in menu.Items)
        {
            if (item.IsSeparator)
            {
                AddRecord(3, menuIndex, 0, string.Empty, records, titleBytes, titleOffsets);
            }
            else if (item.NestedMenu is not null)
            {
                AddMenu(item.NestedMenu, menuIndex, records, titleBytes, titleOffsets, actions);
            }
            else
            {
                var actionId = checked((ulong)Interlocked.Increment(ref _nextMenuActionId));
                actions[actionId] = item.Callback!;
                AddRecord(2, menuIndex, actionId, item.Title, records, titleBytes, titleOffsets);
            }
        }
    }

    private static void AddRecord(
        ushort kind,
        uint parent,
        ulong actionId,
        string title,
        List<NativeMenuRecord> records,
        List<byte> titleBytes,
        List<int> titleOffsets
    )
    {
        var bytes = Encoding.UTF8.GetBytes(title);
        titleOffsets.Add(titleBytes.Count);
        titleBytes.AddRange(bytes);
        records.Add(
            new NativeMenuRecord
            {
                parent = parent,
                kind = kind,
                flags = 0,
                action_id = actionId,
                title = null,
                title_length = bytes.Length,
                reserved = 0,
            }
        );
    }

    public void OpenWindow(Window window, GpuiWindowSnapshot snapshot)
    {
        ApplicationExecution.AssertEffectsAllowed();
        if (Volatile.Read(ref _stopped) != 0)
        {
            throw new InvalidOperationException("The GPUI application is stopping.");
        }

        var session = new ManagedSession(
            _runtime,
            _application,
            window.Id,
            window.TakeRootDeclaration(),
            window
        );
        if (!_sessions.TryAdd(window.Id, session))
        {
            throw new InvalidOperationException("Failed to register the managed window session.");
        }
        if (!NativeRegistry.Sessions.TryAdd(window.Id, session))
        {
            _sessions.TryRemove(window.Id, out _);
            throw new InvalidOperationException("Failed to register the managed window session.");
        }

        try
        {
            var flags = (ushort)(
                (snapshot.Left.HasValue ? 1 : 0)
                | (snapshot.Activate ? 2 : 0)
                | ((ushort)snapshot.TitleBarStyle << 2)
                | ((ushort)snapshot.InitialState << 4)
                | (_supportsTray && snapshot.StartHidden ? 64 : 0)
                | (_supportsTray && snapshot.CloseToTray ? 128 : 0)
                | (snapshot.FixedSize ? 256 : 0)
            );
            Dispatch(AppCommand.Open, window.Id, WindowOpenPayload.Encode(snapshot), flags);
        }
        catch
        {
            _sessions.TryRemove(window.Id, out _);
            NativeRegistry.Sessions.TryRemove(window.Id, out _);
            StopSession(session);
            throw;
        }
    }

    public void CloseWindow(ulong id) => Dispatch(AppCommand.Close, id);

    public void ActivateWindow(ulong id) => Dispatch(AppCommand.Activate, id);

    public void MinimizeWindow(ulong id) => Dispatch(AppCommand.Minimize, id);

    public void ToggleMaximizeWindow(ulong id) => Dispatch(AppCommand.ToggleMaximize, id);

    public void ToggleFullscreenWindow(ulong id) => Dispatch(AppCommand.ToggleFullscreen, id);

    public void ShowWindowToast(ulong id, byte[] payload) =>
        Dispatch(AppCommand.ShowToast, id, payload);

    public void DismissWindowToast(ulong id, string toastId) =>
        Dispatch(AppCommand.DismissToast, id, Encoding.UTF8.GetBytes(toastId));

    public void ClearWindowToasts(ulong id) => Dispatch(AppCommand.ClearToasts, id);

    public void SetWindowTitle(ulong id, string title) =>
        Dispatch(AppCommand.SetTitle, id, Encoding.UTF8.GetBytes(title));

    public void EvictImage(string path) =>
        Dispatch(AppCommand.EvictImage, 0, Encoding.UTF8.GetBytes(path));

    public void ResizeWindow(ulong id, float width, float height)
    {
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(size, width);
        BinaryPrimitives.WriteSingleLittleEndian(size[4..], height);
        Dispatch(AppCommand.Resize, id, size);
    }

    public unsafe WindowPresentation Presentation(ulong id)
    {
        var flags = _runtime.Api->window_presentation(id);
        GC.KeepAlive(_runtime);
        return WindowPresentation.FromFlags(flags);
    }

    internal int WindowClosed(ulong windowId, int nativeStatus)
    {
        var failed = nativeStatus != 0;
        if (failed)
        {
            RecordFailure(
                new GpuiException(
                    NativeStatusDomain.ApplicationRun,
                    nativeStatus,
                    "WindowClosed",
                    windowId,
                    $"Native window {windowId} closed with status {nativeStatus}."
                )
            );
        }

        if (_sessions.TryRemove(windowId, out var session))
        {
            NativeRegistry.Sessions.TryRemove(windowId, out _);
            StopSession(session);
            if (session.Failure is { } failure)
            {
                RecordFailure(failure);
                failed = true;
            }
        }
        _application.NativeWindowClosed(windowId, failed);
        return failed ? -121 : 0;
    }

    internal int WindowOpened(ulong windowId)
    {
        if (!_sessions.TryGetValue(windowId, out var session))
            return -121;
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(session.SynchronizationContext);
        try
        {
            return _application.NativeWindowOpened(windowId) ? 0 : -121;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    internal int WindowPlacement(ulong windowId, NativeWindowPlacement placement)
    {
        if (
            placement.reserved != 0
            || placement.state > 2
            || !float.IsFinite(placement.left)
            || !float.IsFinite(placement.top)
            || !float.IsFinite(placement.width)
            || !float.IsFinite(placement.height)
            || placement.width <= 0
            || placement.height <= 0
        )
            return -121;
        return _application.NativeWindowPlacement(
            windowId,
            new WindowPlacement(
                new(placement.left, placement.top),
                new(placement.width, placement.height),
                (WindowState)placement.state
            )
        )
            ? 0
            : -121;
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        _menuActions.Clear();
        _trayActions.Clear();

        foreach (var (windowId, session) in _sessions.ToArray())
        {
            if (!_sessions.TryRemove(windowId, out _))
            {
                continue;
            }
            NativeRegistry.Sessions.TryRemove(windowId, out _);
            StopSession(session);
            if (session.Failure is { } failure)
            {
                RecordFailure(failure);
            }
            try
            {
                _application.NativeWindowClosed(
                    windowId,
                    failed: session.Failure is not null,
                    stopping: true
                );
            }
            catch (Exception exception)
            {
                RecordFailure(exception);
            }
        }
    }

    private void StopSession(ManagedSession session)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(session.SynchronizationContext);
        try
        {
            session.Stop();
        }
        catch (Exception exception)
        {
            session.RecordFailure(exception);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private unsafe void Dispatch(
        AppCommand command,
        ulong windowId,
        ReadOnlySpan<byte> payload = default,
        ushort flags = 0,
        ulong generation = 0
    )
    {
        ApplicationExecution.AssertEffectsAllowed();
        if (Volatile.Read(ref _stopped) != 0)
            throw new InvalidOperationException("The GPUI application is stopping.");
        fixed (byte* pointer = payload)
        {
            var native = new NativeApplicationCommand
            {
                window_id = windowId,
                generation = generation,
                command = (ushort)command,
                flags = flags,
                payload = pointer,
                payload_length = payload.Length,
                payload_version = command.Version(),
            };
            var status = _runtime.Api->dispatch_application_command(_applicationId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
                throw new GpuiException(
                    NativeStatusDomain.ApplicationCommand,
                    status,
                    command.ToString(),
                    windowId == 0 ? _applicationId : windowId
                );
        }
    }
}
