using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Gpui;
using Gpui.Interop;

namespace Gpui.Tests;

public sealed class ApplicationIngressTests
{
    [Fact]
    public void LifetimeAndPresentationAreIndependent()
    {
        var theme = Theme.CreateDefault(ThemeAppearance.Dark);
        var app = new Application(new() { Theme = theme });
        Assert.Same(theme, app.Theme);
        var window = app.OpenWindow(Probe.Spec());
        var failed = app.OpenWindow(Probe.Spec());
        Assert.Equal(WindowLifecycle.Pending, window.Lifecycle);
        MarkRunning(app);
        var host = new Host();
        app.AttachHost(host);
        app.NativeWindowClosed(failed.Id, failed: true);
        Assert.Equal(WindowLifecycle.Failed, failed.Lifecycle);
        Assert.True(app.NativeWindowOpened(window.Id));
        Assert.Equal(WindowLifecycle.Open, window.Lifecycle);
        host.Bits = 1 | 4 | 8;
        Assert.Equal(
            new WindowPresentation(WindowState.Maximized, true, true, false),
            window.Presentation
        );
        host.Bits |= 16;
        Assert.Equal(
            new WindowPresentation(WindowState.Maximized, false, false, true),
            window.Presentation
        );
        window.Close();
        Assert.Equal(WindowLifecycle.Closing, window.Lifecycle);
        app.NativeWindowClosed(window.Id);
        Assert.Equal(WindowLifecycle.Closed, window.Lifecycle);
        Assert.Equal(default, window.Presentation);
    }

    [Fact]
    public void PendingWindowMutationsEnforceOpenInvariants()
    {
        var app = new Application();
        var window = app.OpenWindow(Probe.Spec(), new() { MinimumSize = new(480, 320) });
        var before = window.Snapshot;
        Assert.Throws<ArgumentOutOfRangeException>(() => window.Resize(new(200, 150)));
        Assert.Throws<ArgumentException>(() => window.SetTitle(new string('é', 2049)));
        Assert.Equal(before, window.Snapshot);
        window.Resize(new(480, 320));
        window.SetTitle(new string('é', 2048));
    }

    [Fact]
    public void RejectedCommandsPreserveAcceptedState()
    {
        var app = new Application();
        var window = app.OpenWindow(Probe.Spec());
        var snapshot = window.Snapshot;
        var original = app.Theme;
        app.Images.SetBudget(new(10, 2));
        MarkRunning(app);
        var host = new Host();
        app.AttachHost(host);
        host.RejectCommands = true;
        Assert.Throws<InvalidOperationException>(() => app.OpenWindow(Probe.Spec()));
        Assert.Equal(snapshot, window.Snapshot);
        Assert.Throws<InvalidOperationException>(() =>
            app.SetTheme(Theme.CreateDefault(ThemeAppearance.Dark))
        );
        Assert.Throws<InvalidOperationException>(() => app.Images.SetBudget(new(20, 1)));
        Assert.Throws<InvalidOperationException>(() => window.Resize(new(800, 600)));
        Assert.Throws<InvalidOperationException>(() => window.SetTitle("Rejected"));
        Assert.Same(original, app.Theme);
        Assert.Equal((10UL, 2UL), app.ImageCacheBudgetSnapshot()!.Value);
        Assert.Equal(snapshot, window.Snapshot);
    }

    [Fact]
    public void TrayAndWindowOptionsRejectInvalidConfigurations()
    {
        var tray = new TrayOptions
        {
            Tooltip = new string('x', 128),
            Items = [TrayItem.Command("Show", () => { })],
        };
        Assert.Throws<ArgumentException>(() => tray.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TrayOptions { Tooltip = "App", Items = [] }.Snapshot()
        );
        Assert.Throws<ArgumentException>(() =>
            new TrayOptions
            {
                Tooltip = "App",
                Items = [TrayItem.Command("bad\0label", () => { })],
            }.Snapshot()
        );
        var fixedWindow = new WindowOptions { Resizable = false };
        Assert.True(fixedWindow.ValidateAndSnapshot().FixedSize);
        Assert.Throws<ArgumentException>(() =>
            new WindowOptions { Resizable = false, MinimumSize = new(10, 10) }.ValidateAndSnapshot()
        );
    }

    [Fact]
    public void PendingQueueIsSharedAndRejectionDoesNotPoisonStartup()
    {
        var app = new Application();
        var first = app.OpenWindow(Probe.Spec());
        var second = app.OpenWindow(Probe.Spec());
        second.ToggleFullscreen();
        // Theme, two opens and the fullscreen command already occupy four slots.
        for (int i = 4; i < NativeConstants.ApplicationQueueCapacity; i++)
            first.ClearToasts();

        var rejected = Assert.Throws<GpuiException>(second.ClearToasts);
        Assert.Equal(GpuiErrorCode.QueueFull, rejected.Code);
        Assert.Equal(second.Id, rejected.TargetId);
        Assert.Equal("ClearToasts", rejected.Operation);
        Assert.Throws<GpuiException>(() => app.OpenWindow(Probe.Spec()));
        Assert.True(second.Snapshot.Activate);
        Assert.Throws<GpuiException>(() => app.Images.SetBudget(ImageCacheBudget.LiveOnly));
        Assert.Throws<GpuiException>(() => app.Menus.Set(new Menu("App")));
        var tray = new TrayOptions
        {
            Tooltip = "App",
            Items = [TrayItem.Command("Show", first.Show)],
        };
        Assert.Throws<GpuiException>(() => app.Tray.Set(tray));
        second.Close(); // Releases the open and the queued fullscreen command.
        app.Images.SetBudget(ImageCacheBudget.LiveOnly);
        app.Images.SetBudget(ImageCacheBudget.Default);
        app.Tray.Set(tray);
        app.Tray.Set(tray);
        app.Tray.Remove();
        first.ClearToasts();
        Assert.Throws<GpuiException>(first.Minimize);

        var host = new Host();
        MarkRunning(app);
        app.AttachHost(host);
        Assert.Equal(NativeConstants.ApplicationQueueCapacity, host.Commands.Count);
    }

    [Fact]
    public unsafe void NativeStartupRejectionPreservesTheCommandFailure()
    {
        var api = new NativeApi
        {
            run_application = &Start,
            dispatch_application_command = &Reject,
        };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([Pointer.Box(&api, typeof(NativeApi*)), null]);
        var app = new Application();
        app.OpenWindow(Probe.Spec());
        MarkRunning(app);
        var error = Assert.Throws<GpuiException>(() => runtime.Run(app));
        Assert.Equal(GpuiErrorCode.QueueFull, error.Code);
        Assert.Equal(NativeStatusDomain.ApplicationCommand, error.Domain);
        Assert.Equal(-43, error.Status);
        Assert.Equal("SetTheme", error.Operation);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int Start(ulong id, ManagedCallbacks* callbacks) =>
        callbacks->application_started(id);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int Reject(ulong id, NativeApplicationCommand* command) => -43;

    [Fact]
    public void CommandsBeforeRunReplayInOrderAfterTheirWindowOpens()
    {
        var app = new Application();
        var first = app.OpenWindow(Probe.Spec());
        var second = app.OpenWindow(Probe.Spec());
        second.ToggleFullscreen();
        first.ShowToast(new Toast("save", "Saved"));
        first.DismissToast("save");
        second.ClearToasts();
        var host = new Host();
        MarkRunning(app);
        app.AttachHost(host);
        Assert.Null(first.PendingCommands);
        Assert.Null(second.PendingCommands);
        Assert.Equal(
            new[]
            {
                "theme",
                $"open:{first.Id}",
                $"toast:{first.Id}",
                $"dismiss-toast:{first.Id}:save",
                $"open:{second.Id}",
                $"fullscreen:{second.Id}",
                $"clear-toasts:{second.Id}",
            },
            host.Commands
        );
    }

    [Fact]
    public void TraySnapshotPrecedesInitialWindowsAndShowActivates()
    {
        var app = new Application();
        var items = new TrayItem[] { TrayItem.Command("Show", () => { }) };
        var tray = new TrayOptions { Tooltip = "App", Items = items };
        var options = new WindowOptions
        {
            StartHidden = true,
            CloseBehavior = WindowCloseBehavior.HideToTray,
        };
        var window = app.OpenWindow(Probe.Spec(), options);
        app.Tray.Set(tray);
        items[0] = TrayItem.Command("Changed", () => { });
        var host = new Host();
        MarkRunning(app);
        app.AttachHost(host);
        window.Show();
        app.Tray.Remove();
        Assert.Equal(
            new[]
            {
                "theme",
                "tray:App:Show",
                $"open:{window.Id}",
                $"activate:{window.Id}",
                "tray:remove",
            },
            host.Commands
        );
    }

    [Fact]
    public async Task StartupOrdersAllInitialWindowsBeforeConcurrentCommands()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var application = new Application();
        var first = application.OpenWindow(Probe.Spec());
        var second = application.OpenWindow(Probe.Spec());
        application.Images.SetBudget(new(100, 4));
        var host = new Host();
        using var opening = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var producing = new ManualResetEventSlim();
        host.Opening = window =>
        {
            if (window != first)
                return;
            opening.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), cancellationToken));
        };
        MarkRunning(application);
        var startup = Task.Run(() => application.AttachHost(host), cancellationToken);
        Task? producer = null;
        try
        {
            Assert.True(opening.Wait(TimeSpan.FromSeconds(10), cancellationToken));
            // Model reads remain available while native ingress is paused.
            Assert.NotNull(
                await Task.Run(() => application.Theme, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
            );
            producer = Task.Run(
                () =>
                {
                    producing.Set();
                    second.SetTitle("Updated");
                    second.Resize(new(900, 600));
                    second.Show();
                    second.ToggleFullscreen();
                    second.ShowToast(new Toast("save", "Saved"));
                    second.DismissToast("save");
                    second.ClearToasts();
                    application.Images.SetBudget(new(200, 8));
                    application.SetTheme(Theme.Default);
                    second.Close();
                },
                cancellationToken
            );
            Assert.True(producing.Wait(TimeSpan.FromSeconds(10), cancellationToken));
        }
        finally
        {
            release.Set();
        }
        await startup.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await producer!.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        Assert.Equal(
            new[]
            {
                "theme",
                "budget:100:4",
                $"open:{first.Id}",
                $"open:{second.Id}",
                $"title:{second.Id}:Updated",
                $"size:{second.Id}",
                $"activate:{second.Id}",
                $"fullscreen:{second.Id}",
                $"toast:{second.Id}",
                $"dismiss-toast:{second.Id}:save",
                $"clear-toasts:{second.Id}",
                "budget:200:8",
                "theme",
                $"close:{second.Id}",
            },
            host.Commands.ToArray()
        );
        Assert.True(second.CloseRequested);
        application.NativeWindowClosed(second.Id);
        Assert.True(second.IsClosed);
    }

    [Fact]
    public void PendingCloseAndLatestSettingsAreFoldedIntoStartup()
    {
        var application = new Application();
        var cancelled = application.OpenWindow(Probe.Spec());
        var remaining = application.OpenWindow(Probe.Spec());
        cancelled.Close();
        remaining.SetTitle("Latest");
        application.Images.SetBudget(new(123, 5));
        MarkRunning(application);
        var host = new Host();
        application.AttachHost(host);
        Assert.True(cancelled.IsClosed);
        Assert.Equal(
            new[] { "theme", "budget:123:5", $"open:{remaining.Id}" },
            host.Commands.ToArray()
        );
        Assert.Equal("Latest", host.OpenedTitle);
    }

    [Fact]
    public void NativeMenuRejectionPreservesAcceptedSnapshot()
    {
        var application = new Application();
        var accepted = new Menu("Accepted");
        application.Menus.Set(accepted);
        MarkRunning(application);
        var host = new Host();
        application.AttachHost(host);
        host.RejectMenu = true;
        Assert.Throws<InvalidOperationException>(() => application.Menus.Set(new Menu("Rejected")));
        Assert.Same(accepted, Assert.Single(application.MenuBarSnapshot()!));
    }

    [Fact]
    public void ReadyFollowsHostAttachmentAndRunsOnce()
    {
        var application = new Application();
        application.OpenWindow(Probe.Spec());
        MarkRunning(application);
        Assert.False(application.NativeReady());
        application.AttachHost(new Host());
        var readyCount = 0;
        application.Ready += readyApplication =>
        {
            Assert.True(readyApplication.IsReady);
            readyCount++;
        };
        Assert.True(application.NativeReady());
        Assert.False(application.NativeReady());
        Assert.Equal(1, readyCount);
    }

    private static void MarkRunning(Application application)
    {
        // Exercise attachment without starting a native event loop or constructing Views.
        var state = typeof(Application).GetField(
            "_state",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        state.SetValue(application, Enum.Parse(state.FieldType, "Running"));
    }

    private sealed class Host : IGpuiApplicationHost
    {
        internal readonly ConcurrentQueue<string> Commands = new();
        internal Action<Window>? Opening;
        internal string? OpenedTitle;
        internal bool RejectMenu;
        internal bool RejectCommands;

        private void Accept(string command)
        {
            if (RejectCommands)
                throw new InvalidOperationException("Injected native rejection.");
            Commands.Enqueue(command);
        }

        public void SetTheme(Theme theme) => Accept("theme");

        public void SetImageCacheBudget(ulong maxBytes, ulong maxEntries) =>
            Accept($"budget:{maxBytes}:{maxEntries}");

        public void SetMenuBar(IReadOnlyList<Menu> menus)
        {
            if (RejectMenu)
                throw new InvalidOperationException("Injected native rejection.");
        }

        public void OpenWindow(Window window, GpuiWindowSnapshot snapshot)
        {
            Accept($"open:{window.Id}");
            OpenedTitle = snapshot.Title;
            Opening?.Invoke(window);
        }

        internal uint Bits;

        public WindowPresentation Presentation(ulong id) => WindowPresentation.FromFlags(Bits);

        public void CloseWindow(ulong id) => Commands.Enqueue($"close:{id}");

        public void ActivateWindow(ulong id) => Commands.Enqueue($"activate:{id}");

        public void SetWindowTitle(ulong id, string title) => Accept($"title:{id}:{title}");

        public void ResizeWindow(ulong id, float width, float height) => Accept($"size:{id}");

        public void EvictImage(string path) { }

        public void MinimizeWindow(ulong id) { }

        public void ToggleMaximizeWindow(ulong id) { }

        public void ToggleFullscreenWindow(ulong id) => Commands.Enqueue($"fullscreen:{id}");

        public void ShowWindowToast(ulong id, byte[] payload) => Commands.Enqueue($"toast:{id}");

        public void DismissWindowToast(ulong id, string toastId) =>
            Commands.Enqueue($"dismiss-toast:{id}:{toastId}");

        public void ClearWindowToasts(ulong id) => Commands.Enqueue($"clear-toasts:{id}");

        public void SetTray(TrayOptions? tray) =>
            Commands.Enqueue(
                tray is null ? "tray:remove" : $"tray:{tray.Tooltip}:{tray.Items[0].Label}"
            );
    }

    private sealed class Probe(ViewConstruction construction)
        : View(construction),
            IGeneratedViewFactory<Probe>
    {
        public static Probe CreateGpuiView(ViewConstruction construction) => new(construction);

        internal static ViewSpec<Probe> Spec() => default;

        protected override Element Render(ref RenderContext ui) => ui.Div();
    }
}
