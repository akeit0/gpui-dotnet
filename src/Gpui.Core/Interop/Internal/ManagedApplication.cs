using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Gpui;
using Gpui.Interop.Internal.Session;

namespace Gpui.Interop.Internal;

/// <summary>
/// Manages the lifetime of native windows for a single <see cref="GpuiApplication"/>.
/// </summary>
internal sealed class ManagedApplication : IGpuiApplicationHost
{
    private readonly NativeRuntime _runtime;
    private readonly ulong _applicationId;
    private readonly GpuiApplication _application;
    private readonly ConcurrentDictionary<ulong, ManagedSession> _sessions = new();
    private readonly MenuGenerations _menuActions = new();
    private long _nextMenuActionId;
    private Exception? _failure;
    private int _stopped;

    internal ManagedApplication(
        NativeRuntime runtime,
        ulong applicationId,
        GpuiApplication application
    )
    {
        _runtime = runtime;
        _applicationId = applicationId;
        _application = application;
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
            Dispatch(9, 0);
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

    public void SetMenuBar(IReadOnlyList<GpuiMenu> menus)
    {
        ApplicationExecution.AssertEffectsAllowed();
        ArgumentNullException.ThrowIfNull(menus);
        GpuiMenu.Validate(menus, nameof(menus));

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
                        throw new InvalidOperationException(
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

    internal void MenuApplied(ulong generation) => _menuActions.Applied(generation);

    // 托盘动作 id 与菜单动作共用同一注册表;高位基址避免与菜单 id 冲突
    private const ulong TrayActionIdBase = 0x7472_0000_0000_0000UL;
    private ulong _nextTrayActionId = TrayActionIdBase;
    private ulong _trayGeneration;

    /// <summary>安装/更新 Windows 托盘图标(应用级命令,载荷经 title 缓冲区传递)。</summary>
    public void SetTray(
        string tooltip,
        string? iconPath,
        IReadOnlyList<(string Label, Action Callback)> items
    )
    {
        ApplicationExecution.AssertEffectsAllowed();
        ArgumentException.ThrowIfNullOrEmpty(tooltip);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0 || items.Count > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(items),
                "托盘需要 1–64 个菜单项。"
            );
        }

        var actions = new Dictionary<ulong, Action>();
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);

        var tooltipBytes = Encoding.UTF8.GetBytes(tooltip);
        var iconBytes = Encoding.UTF8.GetBytes(iconPath ?? string.Empty);
        writer.Write(1u);                                  // version
        writer.Write((uint)items.Count);                   // item_count
        writer.Write((uint)tooltipBytes.Length);           // tooltip_len
        writer.Write((uint)iconBytes.Length);              // icon_len
        writer.Write(0u);                                  // reserved0
        writer.Write(0u);                                  // reserved1
        writer.Write(tooltipBytes);
        writer.Write(iconBytes);
        foreach (var (label, callback) in items)
        {
            ArgumentException.ThrowIfNullOrEmpty(label);
            var actionId = ++_nextTrayActionId;
            actions.Add(actionId, callback);
            var labelBytes = Encoding.UTF8.GetBytes(label);
            writer.Write(actionId);
            writer.Write((uint)labelBytes.Length);
            writer.Write(labelBytes);
        }

        // 动作登记进独立代际且永不 Applied:常驻生命周期与托盘一致。
        // 若随后发生 SetMenuBar,其 Applied 会清掉更早的代际,因此菜单重设后需重设托盘。
        _trayGeneration = _menuActions.Stage(actions);

        DispatchTrayCommand(20, payload.ToArray());
    }

    /// <summary>移除托盘图标(幂等)。</summary>
    public void RemoveTray()
    {
        ApplicationExecution.AssertEffectsAllowed();
        DispatchTrayCommand(21, ReadOnlySpan<byte>.Empty);
    }

    private unsafe void DispatchTrayCommand(ushort command, ReadOnlySpan<byte> payload)
    {
        var buffer = payload.ToArray();
        fixed (byte* payloadPointer = buffer)
        {
            var native = new NativeApplicationCommand
            {
                window_id = 0,
                command = command,
                flags = 0,
                reserved = 0,
                title = buffer.Length == 0 ? null : payloadPointer,
                title_length = buffer.Length,
                reserved2 = 0,
                left = 0,
                top = 0,
                width = 0,
                height = 0,
            };
            var status = _runtime.Api->dispatch_application_command(_applicationId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new InvalidOperationException(
                    $"Native tray command {command} failed for application {_applicationId}: {NativeStatus.Describe(NativeStatusDomain.ApplicationCommand, status)}."
                );
            }
        }

        GC.KeepAlive(_trayGeneration);
    }

    public void SetTheme(GpuiTheme theme)
    {
        ApplicationExecution.AssertEffectsAllowed();
        ArgumentNullException.ThrowIfNull(theme);
        var payload = NativeThemePayload.From(theme);
        unsafe
        {
            var payloadPointer = &payload;
            var native = new NativeApplicationCommand
            {
                window_id = 0,
                command = 8,
                flags = 0,
                reserved = 0,
                title = (byte*)payloadPointer,
                title_length = sizeof(NativeThemePayload),
                reserved2 = 0,
                left = 0,
                top = 0,
                width = 0,
                height = 0,
            };
            var status = _runtime.Api->dispatch_application_command(_applicationId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new InvalidOperationException(
                    $"Native theme update failed for application {_applicationId}: {NativeStatus.Describe(NativeStatusDomain.ApplicationCommand, status)}."
                );
            }
        }

        foreach (var session in _sessions.Values)
        {
            session.InvalidateAllViews();
        }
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
        unsafe
        {
            var payloadPointer = &payload;
            var native = new NativeApplicationCommand
            {
                window_id = 0,
                command = 10,
                flags = 0,
                reserved = 0,
                title = (byte*)payloadPointer,
                title_length = sizeof(NativeImageCacheBudget),
                reserved2 = 0,
                left = 0,
                top = 0,
                width = 0,
                height = 0,
            };
            var status = _runtime.Api->dispatch_application_command(_applicationId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new InvalidOperationException(
                    $"Native image cache budget update failed for application {_applicationId}: {NativeStatus.Describe(NativeStatusDomain.ApplicationCommand, status)}."
                );
            }
        }
    }

    internal int MenuAction(ulong actionId)
    {
        if (Failure is not null || Volatile.Read(ref _stopped) != 0)
        {
            return -65;
        }
        if (_menuActions.Find(actionId) is not { } callback)
        {
            return -64;
        }

        try
        {
            using var execution = _application.Execution.Enter(ExecutionPhase.Event);
            callback();
            return 0;
        }
        catch (Exception exception)
        {            RecordFailure(exception);
            return -65;
        }
    }

    private void AddMenu(
        GpuiMenu menu,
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

    public void OpenWindow(GpuiWindow window, GpuiWindowSnapshot snapshot)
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
                | (snapshot.StartHidden ? 64 : 0)
            );
            if (snapshot.FixedSize)
            {
                // 固定大小:minimum = 初始大小,原生侧据此禁用缩放
                DispatchBytes(
                    16,
                    window.Id,
                    WindowOpenPayload.Encode(
                        snapshot.Title,
                        snapshot.Width,
                        snapshot.Height,
                        fixedSize: true
                    ),
                    snapshot.Left ?? 0,
                    snapshot.Top ?? 0,
                    snapshot.Width,
                    snapshot.Height,
                    flags
                );
            }
            else if (snapshot.MinimumWidth is { } minimumWidth)
            {
                DispatchBytes(
                    16,
                    window.Id,
                    WindowOpenPayload.Encode(
                        snapshot.Title,
                        minimumWidth,
                        snapshot.MinimumHeight!.Value
                    ),
                    snapshot.Left ?? 0,
                    snapshot.Top ?? 0,
                    snapshot.Width,
                    snapshot.Height,
                    flags
                );
            }
            else
            {
                Dispatch(
                    1,
                    window.Id,
                    snapshot.Title,
                    snapshot.Left ?? 0,
                    snapshot.Top ?? 0,
                    snapshot.Width,
                    snapshot.Height,
                    flags
                );
            }
        }
        catch
        {
            _sessions.TryRemove(window.Id, out _);
            NativeRegistry.Sessions.TryRemove(window.Id, out _);
            StopSession(session);
            throw;
        }
    }

    public void CloseWindow(ulong windowId) => Dispatch(2, windowId);

    public void ActivateWindow(ulong windowId) => Dispatch(3, windowId);

    public void ShowWindow(ulong windowId) => Dispatch(22, windowId);

    /// <summary>原生 X 关闭询问回调:返回 1 表示否决关闭(托盘常驻,由原生侧隐藏窗口)。</summary>
    internal int WindowCloseRequest(ulong windowId)
    {
        if (Failure is not null || Volatile.Read(ref _stopped) != 0)
        {
            return 0;
        }

        try
        {
            return _application.ShouldHideInsteadOfClose(windowId) ? 1 : 0;
        }
        catch
        {
            return 0; // 状态查询失败时保守放行关闭
        }
    }

    public void MinimizeWindow(ulong windowId) => Dispatch(6, windowId);

    public void ToggleMaximizeWindow(ulong windowId) => Dispatch(7, windowId);

    public void ToggleFullscreenWindow(ulong windowId) => Dispatch(12, windowId);

    public void ShowWindowToast(ulong windowId, byte[] payload) =>
        DispatchBytes(13, windowId, payload);

    public void DismissWindowToast(ulong windowId, string id) => Dispatch(14, windowId, id);

    public void ClearWindowToasts(ulong windowId) => Dispatch(15, windowId);

    public void SetWindowTitle(ulong windowId, string title) => Dispatch(4, windowId, title);

    public void EvictImage(string path) => Dispatch(11, 0, path);

    public void ResizeWindow(ulong windowId, float width, float height) =>
        Dispatch(5, windowId, width: width, height: height);

    internal int WindowClosed(ulong windowId, int nativeStatus)
    {
        var failed = nativeStatus != 0;
        if (failed)
        {
            RecordFailure(
                new InvalidOperationException(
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
        _application.NativeWindowClosed(windowId);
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
            new GpuiWindowPlacement(
                placement.left,
                placement.top,
                placement.width,
                placement.height,
                (WindowInitialState)placement.state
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
                _application.NativeWindowClosed(windowId);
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
        ushort command,
        ulong windowId,
        string? title = null,
        float left = 0,
        float top = 0,
        float width = 0,
        float height = 0,
        ushort flags = 0
    )
    {
        ApplicationExecution.AssertEffectsAllowed();
        if (Volatile.Read(ref _stopped) != 0)
        {
            throw new InvalidOperationException("The GPUI application is stopping.");
        }

        DispatchBytes(
            command,
            windowId,
            title is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(title),
            left,
            top,
            width,
            height,
            flags
        );
    }

    private unsafe void DispatchBytes(
        ushort command,
        ulong windowId,
        byte[] payload,
        float left = 0,
        float top = 0,
        float width = 0,
        float height = 0,
        ushort flags = 0
    )
    {
        ApplicationExecution.AssertEffectsAllowed();
        if (Volatile.Read(ref _stopped) != 0)
            throw new InvalidOperationException("The GPUI application is stopping.");
        fixed (byte* payloadPointer = payload)
        {
            var native = new NativeApplicationCommand
            {
                window_id = windowId,
                command = command,
                flags = flags,
                reserved = 0,
                title = payloadPointer,
                title_length = payload.Length,
                reserved2 = 0,
                left = left,
                top = top,
                width = width,
                height = height,
            };
            var status = _runtime.Api->dispatch_application_command(_applicationId, &native);
            GC.KeepAlive(_runtime);
            if (status != 0)
            {
                throw new InvalidOperationException(
                    $"Native application command {command} failed for application {_applicationId}, window {windowId}: {NativeStatus.Describe(NativeStatusDomain.ApplicationCommand, status)}."
                );
            }
        }
    }
}
