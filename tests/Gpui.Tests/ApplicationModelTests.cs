using System.Runtime.InteropServices;
using Gpui;
using Gpui.Interop;

namespace Gpui.Tests;

public sealed class ApplicationModelTests
{
    [Fact]
    public void UsesExpectedProtocolVersions()
    {
        Assert.Equal(13u, NativeConstants.AbiVersion);
        Assert.Equal(1u, SemanticRegistry.SchemaVersion);
    }

    [Fact]
    public void FinalPlacementSurvivesWindowClose()
    {
        var application = new Application();
        var window = application.OpenWindow(ProbeView.Spec());
        Assert.Null(window.FinalPlacement);
        Assert.True(
            application.NativeWindowPlacement(
                window.Id,
                new WindowPlacement(new(40, 50), new(800, 600), WindowState.Maximized)
            )
        );
        application.NativeWindowClosed(window.Id);
        Assert.True(window.IsClosed);
        Assert.Equal(
            new WindowPlacement(new(40, 50), new(800, 600), WindowState.Maximized),
            window.FinalPlacement
        );
        Assert.False(
            application.NativeWindowPlacement(
                window.Id,
                new WindowPlacement(new(0, 0), new(1, 1), WindowState.Normal)
            )
        );
    }

    [Fact]
    public void NativeWindowLifecycleNotificationsFollowCreationAndTeardown()
    {
        var application = new Application();
        var window = application.OpenWindow(ProbeView.Spec());
        var events = new List<string>();
        window.Opened += opened =>
        {
            Assert.True(opened.IsOpen);
            events.Add("window-opened");
        };
        application.WindowOpened += _ => events.Add("application-opened");
        window.Closed += closed =>
        {
            Assert.True(closed.IsClosed);
            Assert.Equal(
                new WindowPlacement(new(20, 30), new(800, 600), WindowState.Normal),
                closed.FinalPlacement
            );
            events.Add("window-closed");
        };
        application.WindowClosed += _ => events.Add("application-closed");

        Assert.False(window.IsOpen);
        Assert.True(application.NativeWindowOpened(window.Id));
        Assert.True(window.IsOpen);
        Assert.False(application.NativeWindowOpened(window.Id));
        Assert.True(
            application.NativeWindowPlacement(
                window.Id,
                new WindowPlacement(new(20, 30), new(800, 600), WindowState.Normal)
            )
        );
        application.NativeWindowClosed(window.Id);
        Assert.False(window.IsOpen);
        Assert.True(window.IsClosed);
        application.NativeWindowClosed(window.Id);
        Assert.Equal(
            ["window-opened", "application-opened", "window-closed", "application-closed"],
            events
        );
    }

    [Fact]
    public void CanceledPendingWindowDoesNotRaiseNativeLifecycleNotifications()
    {
        var application = new Application();
        var window = application.OpenWindow(ProbeView.Spec());
        var raised = false;
        window.Opened += _ => raised = true;
        window.Closed += _ => raised = true;
        window.Close();
        Assert.True(window.IsClosed);
        Assert.False(raised);
    }

    [Fact]
    public unsafe void AcceptanceCallbackExtendsTheNativeCallbackTable()
    {
        Assert.Equal(16 * IntPtr.Size, sizeof(ManagedCallbacks));
        Assert.Equal(
            15 * IntPtr.Size,
            (int)Marshal.OffsetOf<ManagedCallbacks>(nameof(ManagedCallbacks.application_ready))
        );
        Assert.Equal(
            14 * IntPtr.Size,
            (int)Marshal.OffsetOf<ManagedCallbacks>(nameof(ManagedCallbacks.window_opened))
        );
        Assert.Equal(
            13 * IntPtr.Size,
            (int)Marshal.OffsetOf<ManagedCallbacks>(nameof(ManagedCallbacks.window_placement))
        );
        Assert.Equal(24, sizeof(NativeWindowPlacement));
        Assert.Equal(
            16,
            (int)Marshal.OffsetOf<NativeWindowPlacement>(nameof(NativeWindowPlacement.state))
        );
        Assert.Equal(
            12 * IntPtr.Size,
            (int)Marshal.OffsetOf<ManagedCallbacks>(nameof(ManagedCallbacks.menu_applied))
        );
        Assert.Equal(32, sizeof(NativeMenuCommand));
        Assert.Equal(
            24,
            (int)Marshal.OffsetOf<NativeMenuCommand>(nameof(NativeMenuCommand.generation))
        );
        Assert.Equal(
            11 * IntPtr.Size,
            (int)Marshal.OffsetOf<ManagedCallbacks>(nameof(ManagedCallbacks.accept_artifact))
        );
        Assert.Equal(16, sizeof(NativeArtifactKey));
        Assert.Equal(
            8,
            (int)Marshal.OffsetOf<NativeArtifactKey>(nameof(NativeArtifactKey.artifact))
        );
        Assert.Equal(
            16 + 8 * IntPtr.Size,
            (int)Marshal.OffsetOf<NativeApi>(nameof(NativeApi.invalidate_artifacts))
        );
        Assert.Equal(
            9 * IntPtr.Size,
            (int)
                System.Runtime.InteropServices.Marshal.OffsetOf<ManagedCallbacks>(
                    nameof(ManagedCallbacks.render_completed)
                )
        );
        Assert.Equal(
            10 * IntPtr.Size,
            (int)
                System.Runtime.InteropServices.Marshal.OffsetOf<ManagedCallbacks>(
                    nameof(ManagedCallbacks.release_artifact)
                )
        );
    }

    [Fact]
    public void ApplicationRequiresAnInitialWindow()
    {
        var application = new Application();

        Assert.Throws<InvalidOperationException>(application.Run);
    }

    [Fact]
    public void NativeRuntimeRejectsAnEmptyExplicitNativeLibraryPath()
    {
        Assert.Throws<ArgumentException>(() =>
            NativeRuntime.Load(new NativeRuntimeOptions { LibraryPath = " " })
        );
    }

    [Fact]
    public void RunFailureClosesPendingWindowsWithoutConstructingRoots()
    {
        var application = new Application(
            new() { Runtime = new NativeRuntimeOptions { LibraryPath = " " } }
        );
        var root = ProbeView.Spec();
        var window = application.OpenWindow(root);
        var stopped = false;
        application.Stopped += stoppedApplication =>
        {
            Assert.False(stoppedApplication.IsReady);
            Assert.True(window.IsClosed);
            stopped = true;
        };

        Assert.Throws<ArgumentException>(application.Run);

        Assert.True(window.IsClosed);
        Assert.Equal(WindowLifecycle.Failed, window.Lifecycle);
        Assert.True(stopped);
        Assert.Equal(0, ProbeView.Constructions);
    }

    [Fact]
    public void StoppedHandlerFailurePreservesStartupFailure()
    {
        var application = new Application(
            new() { Runtime = new NativeRuntimeOptions { LibraryPath = " " } }
        );
        application.OpenWindow(ProbeView.Spec());
        application.Stopped += _ => throw new InvalidOperationException("Stopped handler failed.");

        var failure = Assert.Throws<AggregateException>(application.Run);
        Assert.IsType<ArgumentException>(failure.InnerExceptions[0]);
        Assert.IsType<InvalidOperationException>(failure.InnerExceptions[1]);
    }

    [Fact]
    public void WindowOptionsValidatePositionSizeAndTitleBar()
    {
        var application = new Application();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { Position = new(10, float.NaN) }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { Size = new(float.NaN, 480) }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { TitleBarStyle = (WindowTitleBarStyle)99 }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { InitialState = (WindowState)99 }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { MinimumSize = new(400, 0) }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { MinimumSize = new(800, 300) }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            application.OpenWindow(
                ProbeView.Spec(),
                new WindowOptions { Title = new string('x', 4097), MinimumSize = new(400, 300) }
            )
        );
    }

    [Fact]
    public void NativeMenuBarDefinitionsCanBeConfiguredBeforeRun()
    {
        var application = new Application();
        var invoked = false;

        application.Menus.Set(
            new Menu(
                "File",
                MenuItem.Command("Open", () => invoked = true),
                MenuItem.Submenu(
                    new Menu("Recent", MenuItem.Command("Example", () => invoked = true))
                ),
                MenuItem.Separator()
            )
        );

        Assert.NotNull(application.MenuBarSnapshot());
        Assert.False(invoked);
    }

    [Fact]
    public void PendingWindowCanBeConfiguredAndClosed()
    {
        var application = new Application();
        var root = ProbeView.Spec();
        var window = application.OpenWindow(root);

        window.SetTitle("Updated");
        window.Resize(new(900, 600));

        Assert.Equal("Updated", window.Snapshot.Title);
        Assert.Equal(900, window.Snapshot.Width);
        Assert.Equal(600, window.Snapshot.Height);
        Assert.Equal(WindowTitleBarStyle.System, window.Snapshot.TitleBarStyle);
        Assert.Equal(WindowState.Normal, window.Snapshot.InitialState);
        Assert.Null(window.Snapshot.MinimumWidth);
        window.Minimize();
        window.ToggleMaximize();
        window.ToggleFullscreen();
        window.ShowToast(new Toast("id", "Title"));
        window.DismissToast("id");
        window.ClearToasts();
        Assert.Equal(6, window.PendingCommands?.Count);

        window.Close();

        Assert.True(window.IsClosed);
        Assert.Null(window.PendingCommands);
        Assert.Equal(0, ProbeView.Constructions);
        window.Close();
        Assert.Throws<InvalidOperationException>(application.Run);
    }

    [Fact]
    public void EachApplicationWindowHasIndependentIdentityAndRootOwnership()
    {
        var application = new Application();
        var firstRoot = ProbeView.Spec();
        var first = application.OpenWindow(firstRoot);
        var second = application.OpenWindow(
            ProbeView.Spec(),
            new WindowOptions
            {
                TitleBarStyle = WindowTitleBarStyle.Custom,
                InitialState = WindowState.Maximized,
                MinimumSize = new(480, 320),
            }
        );

        Assert.NotEqual(first.Id, second.Id);
        Assert.False(first.Snapshot.Activate);
        Assert.True(second.Snapshot.Activate);
        Assert.Equal(WindowTitleBarStyle.Custom, second.Snapshot.TitleBarStyle);
        Assert.Equal(WindowState.Maximized, second.Snapshot.InitialState);
        Assert.Equal(480, second.Snapshot.MinimumWidth);
        Assert.Equal(320, second.Snapshot.MinimumHeight);
        var third = application.OpenWindow(firstRoot);
        Assert.NotEqual(first.Id, third.Id);

        first.Close();
        Assert.False(application.OpenWindow(firstRoot).IsClosed);
        var reopened = application.OpenWindow(
            ProbeView.Spec(),
            new WindowOptions { Activate = false }
        );
        Assert.NotEqual(first.Id, reopened.Id);
    }

    [Fact]
    public unsafe void ImageCacheBudgetPayloadMatchesNativeLayout()
    {
        Assert.Equal(24, sizeof(NativeImageCacheBudget));
        Assert.Equal(
            0,
            (int)Marshal.OffsetOf<NativeImageCacheBudget>(nameof(NativeImageCacheBudget.Version))
        );
        Assert.Equal(
            4,
            (int)Marshal.OffsetOf<NativeImageCacheBudget>(nameof(NativeImageCacheBudget.Reserved))
        );
        Assert.Equal(
            8,
            (int)Marshal.OffsetOf<NativeImageCacheBudget>(nameof(NativeImageCacheBudget.MaxBytes))
        );
        Assert.Equal(
            16,
            (int)Marshal.OffsetOf<NativeImageCacheBudget>(nameof(NativeImageCacheBudget.MaxEntries))
        );
    }

    [Fact]
    public void ImageCacheBudgetIsStoredUntilHostAttaches()
    {
        var application = new Application();

        Assert.Null(application.ImageCacheBudgetSnapshot());

        application.Images.SetBudget(new(1024, 8));

        Assert.Equal((1024UL, 8UL), application.ImageCacheBudgetSnapshot());

        // Native encodes "no count limit" as zero entries.
        application.Images.SetBudget(new(2048));
        Assert.Equal((2048UL, 0UL), application.ImageCacheBudgetSnapshot());
        application.Images.SetBudget(ImageCacheBudget.LiveOnly);
        Assert.Equal((0UL, 0UL), application.ImageCacheBudgetSnapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            application.Images.SetBudget(new(1024, 0))
        );
        Assert.Equal((0UL, 0UL), application.ImageCacheBudgetSnapshot());
    }

    [Fact]
    public void EvictImageValidatesPathWithoutAHost()
    {
        var application = new Application();

        application.Images.Evict("C:/pictures/photo.png");

        Assert.Throws<ArgumentException>(() => application.Images.Evict(" "));
    }

    private sealed class ProbeView : View, IGeneratedViewFactory<ProbeView>
    {
        internal static int Constructions;

        public ProbeView(ViewConstruction construction)
            : base(construction) => Constructions++;

        public static ProbeView CreateGpuiView(ViewConstruction construction) => new(construction);

        internal static ViewSpec<ProbeView> Spec() => default;

        internal bool Unmounted => IsUnmounted;

        protected override Element Render(ref RenderContext ui) => ui.Div();
    }
}
