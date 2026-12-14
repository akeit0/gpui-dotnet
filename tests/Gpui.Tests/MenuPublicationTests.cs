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

    [Fact]
    public void TrayUpdatesAreIndependentOfMenuGenerationsAndRollBackOnRejection()
    {
        var api = new GpuiDotnetApiV3
        {
            dispatch_application_menu = &Dispatch,
            dispatch_application_command = &DispatchTray,
        };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(GpuiDotnetApiV3*)), null]);
        var app = new GpuiApplication();
        app.Execution.BindThread();
        var host = new ManagedApplication(runtime, 1, app);
        var calls = 0;
        var tray = new GpuiTray { Tooltip = "App", Items = [("Show", () => calls++)] };
        _status = 0;
        host.SetTray(tray);
        var first = _trayAction;
        for (int i = 0; i < 100; i++)
            host.SetTray(tray);
        var current = _trayAction;
        Assert.Equal(-64, host.MenuAction(first));
        host.SetMenuBar([new GpuiMenu("File", GpuiMenuItem.Command("Test", () => calls += 10))]);
        host.MenuApplied(_generation);
        Assert.Equal(0, host.MenuAction(current));
        _status = -62;
        Assert.Throws<InvalidOperationException>(() => host.SetTray(tray));
        Assert.Equal(-64, host.MenuAction(_trayAction));
        Assert.Equal(0, host.MenuAction(current));
        _status = 0;
        host.SetTray(null);
        Assert.Equal(-64, host.MenuAction(current));
        Assert.Equal(0, host.MenuAction(_action));
        Assert.Equal(12, calls);
        host.Stop();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DispatchTray(ulong applicationId, NativeApplicationCommand* command)
    {
        if (command->command == 21)
            return command->title_length == 0 ? _status : -62;
        if (command->command != 20 || command->title_length < 35)
            return -62;
        _trayAction = Unsafe.ReadUnaligned<ulong>(command->title + 27);
        return _status;
    }

    [Fact]
    public void NativeDispatchFailureDoesNotRevokeVisibleMenuCallbacks()
    {
        var api = new GpuiDotnetApiV3 { dispatch_application_menu = &Dispatch };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(GpuiDotnetApiV3*)), null]);
        var application = new GpuiApplication();
        application.Execution.BindThread();
        var host = new ManagedApplication(runtime, 1, application);
        var calls = 0;
        _status = 0;
        host.SetMenuBar([new GpuiMenu("File", GpuiMenuItem.Command("Old", () => calls++))]);
        var oldAction = _action;
        host.MenuApplied(_generation);
        _status = -65;
        Assert.Throws<InvalidOperationException>(() =>
            host.SetMenuBar([
                new GpuiMenu("File", GpuiMenuItem.Command("Rejected", () => calls += 10)),
            ])
        );
        Assert.Equal(0, host.MenuAction(oldAction));
        Assert.Equal(-64, host.MenuAction(_action));
        _status = 0;
        host.SetMenuBar([new GpuiMenu("File", GpuiMenuItem.Command("New", () => calls += 100))]);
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
