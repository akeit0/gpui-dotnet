using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Gpui;
using Gpui.Interop;
using Gpui.Interop.Internal;

namespace Gpui.Tests;

public sealed unsafe class MenuPublicationTests
{
    [ThreadStatic]
    private static int _status;

    [ThreadStatic]
    private static ulong _action;

    [ThreadStatic]
    private static ulong _generation;

    [ThreadStatic]
    private static ulong _trayAction;

    [ThreadStatic]
    private static ulong _trayGeneration;

    [Fact]
    public void TrayUpdatesAreIndependentOfMenuGenerationsAndRollBackOnRejection()
    {
        var api = new NativeApi
        {
            dispatch_application_menu = &Dispatch,
            dispatch_application_command = &DispatchTray,
            capabilities = 1,
        };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(NativeApi*)), null]);
        var app = new Application();
        app.Execution.BindThread();
        var host = new ManagedApplication(runtime, 1, app);
        var calls = 0;
        var tray = new TrayOptions
        {
            Tooltip = "App",
            Items = [TrayItem.Command("Show", () => calls++)],
        };
        _status = 0;
        host.SetTray(tray);
        var first = _trayAction;
        host.MenuApplied(_trayGeneration, 20);
        host.SetTray(tray);
        Assert.Equal(0, host.MenuAction(first));
        host.MenuApplied(_trayGeneration, 20);
        for (int i = 0; i < 100; i++)
        {
            host.SetTray(tray);
            host.MenuApplied(_trayGeneration, 20);
        }
        var current = _trayAction;
        Assert.Equal(-64, host.MenuAction(first));
        host.SetMenuBar([new Menu("File", MenuItem.Command("Test", () => calls += 10))]);
        host.MenuApplied(_generation);
        Assert.Equal(0, host.MenuAction(current));
        _status = -62;
        var rejection = Assert.Throws<GpuiException>(() => host.SetTray(tray));
        Assert.Equal(-62, rejection.Status);
        Assert.Equal("SetTray", rejection.Operation);
        Assert.Equal(-64, host.MenuAction(_trayAction));
        Assert.Equal(0, host.MenuAction(current));
        _status = 0;
        host.SetTray(null);
        Assert.Equal(0, host.MenuAction(current));
        host.MenuApplied(_trayGeneration, 21);
        Assert.Equal(-64, host.MenuAction(current));
        Assert.Equal(0, host.MenuAction(_action));
        Assert.Equal(14, calls);
        host.Stop();
    }

    [Fact]
    public void HostWithoutTrayCapabilityIgnoresTrayRequests()
    {
        var api = new NativeApi { dispatch_application_command = &DispatchTray };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(NativeApi*)), null]);
        var app = new Application();
        app.Execution.BindThread();
        var host = new ManagedApplication(runtime, 1, app);
        _status = -62;
        _trayGeneration = 0;
        host.SetTray(
            new TrayOptions { Tooltip = "App", Items = [TrayItem.Command("Show", () => { })] }
        );
        host.SetTray(null);
        Assert.Equal(0UL, _trayGeneration);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DispatchTray(ulong applicationId, NativeApplicationCommand* command)
    {
        _trayGeneration = command->generation;
        if (command->command == 21)
            return command->payload_length == 0 ? _status : -62;
        if (command->command != 20 || command->payload_length < 35)
            return -62;
        _trayAction = Unsafe.ReadUnaligned<ulong>(command->payload + 27);
        return _status;
    }

    [Fact]
    public void NativeDispatchFailureDoesNotRevokeVisibleMenuCallbacks()
    {
        var api = new NativeApi { dispatch_application_menu = &Dispatch };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(NativeApi*)), null]);
        var application = new Application();
        application.Execution.BindThread();
        var host = new ManagedApplication(runtime, 1, application);
        var calls = 0;
        _status = 0;
        host.SetMenuBar([new Menu("File", MenuItem.Command("Old", () => calls++))]);
        var oldAction = _action;
        host.MenuApplied(_generation);
        _status = -65;
        Assert.Throws<GpuiException>(() =>
            host.SetMenuBar([new Menu("File", MenuItem.Command("Rejected", () => calls += 10))])
        );
        Assert.Equal(0, host.MenuAction(oldAction));
        Assert.Equal(-64, host.MenuAction(_action));
        _status = 0;
        host.SetMenuBar([new Menu("File", MenuItem.Command("New", () => calls += 100))]);
        Assert.Equal(0, host.MenuAction(oldAction));
        host.MenuApplied(_generation);
        Assert.Equal(-64, host.MenuAction(oldAction));
        Assert.Equal(0, host.MenuAction(_action));
        Assert.Equal(102, calls);
        host.Stop();
        Assert.Equal(-65, host.MenuAction(_action));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Dispatch(ulong applicationId, NativeMenuCommand* command)
    {
        _generation = command->generation;
        _action = command->items[1].action_id;
        return _status;
    }
}
