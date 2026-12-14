using System.Runtime.InteropServices;
using System.Text;
using Gpui;
using Gpui.Interop.Internal;

namespace Gpui.Interop;

/// <summary>Features advertised by the loaded host. Extension checks include the schema hash.</summary>
public readonly struct RuntimeCapabilities
{
    private readonly NativeRuntime _runtime;
    private readonly ulong _bits;

    internal RuntimeCapabilities(NativeRuntime runtime, ulong bits) =>
        (_runtime, _bits) = (runtime, bits);

    public bool SystemTray => (_bits & 1) != 0;
    public bool WindowVisibility => (_bits & 2) != 0;
    public bool NativeMenus => (_bits & 4) != 0;

    public bool Supports(NativeExtensionRequirement requirement) =>
        _runtime is not null && _runtime.Supports(requirement);
}

/// <summary>
/// Control-plane wrapper around the versioned native function table. Render operations remain
/// direct arena writes and event dispatch uses generated numeric tokens rather than delegates.
/// </summary>
public sealed unsafe class NativeRuntime
{
    private const string ApiExportName = "gpui_dotnet_get_api";

    private readonly NativeApi* _api;
    private readonly NativeLibraryHandle? _libraryHandle;

    private NativeRuntime(NativeApi* api, NativeLibraryHandle? libraryHandle)
    {
        _api = api;
        _libraryHandle = libraryHandle;
    }

    public RuntimeCapabilities Capabilities
    {
        get
        {
            var capabilities = new RuntimeCapabilities(this, _api->capabilities);
            GC.KeepAlive(this);
            return capabilities;
        }
    }

    internal bool Supports(NativeExtensionRequirement requirement)
    {
        requirement.Validate(nameof(requirement));
        var bytes = Encoding.UTF8.GetBytes(requirement.Id);
        fixed (byte* id = bytes)
        {
            var status = _api->supports_extension(
                id,
                bytes.Length,
                requirement.Version,
                requirement.SchemaHash
            );
            GC.KeepAlive(this);
            return status switch
            {
                0 => true,
                -81 or -82 => false,
                _ => throw new GpuiException(
                    NativeStatusDomain.ExtensionSupport,
                    status,
                    requirement.Id,
                    0
                ),
            };
        }
    }

    internal NativeApi* Api
    {
        get { return _api; }
    }

    /// <summary>Loads and validates the package's default native host.</summary>
    public static NativeRuntime Load() => Load(null);

    /// <summary>Loads and validates the default or explicitly selected native host.</summary>
    public static NativeRuntime Load(NativeRuntimeOptions? options)
    {
        if (options is null || options.LibraryPath is null)
        {
            return CreateValidated(
                NativeMethods.gpui_dotnet_get_api(NativeConstants.AbiVersion),
                requirements: options?.Extensions
            );
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(options.LibraryPath);

        NativeLibraryHandle? libraryHandle = null;
        try
        {
            libraryHandle = NativeLibraryHandle.Load(options.LibraryPath);
            var export = NativeLibrary.GetExport(libraryHandle.DangerousGetHandle(), ApiExportName);
            var getApi = (delegate* unmanaged[Cdecl]<uint, NativeApi*>)export;
            return CreateValidated(
                getApi(NativeConstants.AbiVersion),
                libraryHandle,
                options.Extensions
            );
        }
        catch
        {
            libraryHandle?.Dispose();
            throw;
        }
    }

    private static NativeRuntime CreateValidated(
        NativeApi* api,
        NativeLibraryHandle? libraryHandle = null,
        IReadOnlyList<NativeExtensionRequirement>? requirements = null
    )
    {
        if (api == null)
        {
            throw new InvalidOperationException(
                $"gpui-dotnet native ABI {NativeConstants.AbiVersion} is not supported."
            );
        }

        if (api->struct_size < (uint)sizeof(NativeApi))
        {
            throw new InvalidOperationException(
                $"Native API table is too small. Managed={sizeof(NativeApi)}, native={api->struct_size}."
            );
        }

        if (api->abi_version != NativeConstants.AbiVersion)
        {
            throw new InvalidOperationException(
                $"Native ABI mismatch. Managed={NativeConstants.AbiVersion}, native={api->abi_version}."
            );
        }

        if (api->schema_hash != NativeConstants.SchemaHash)
        {
            throw new InvalidOperationException(
                $"Binding schema mismatch. Managed=0x{NativeConstants.SchemaHash:X16}, native=0x{api->schema_hash:X16}."
            );
        }

        if (
            api->validate_render == null
            || api->run_application == null
            || api->notify_view == null
            || api->dispatch_command == null
            || api->dispatch_application_command == null
            || api->dispatch_application_menu == null
            || api->supports_extension == null
            || api->dispatch_extension_command == null
            || api->invalidate_artifacts == null
            || api->window_presentation == null
        )
        {
            throw new InvalidOperationException(
                "The native API table is missing required entries."
            );
        }

        ValidateExtensions(api, requirements);
        return new NativeRuntime(api, libraryHandle);
    }

    private static void ValidateExtensions(
        NativeApi* api,
        IReadOnlyList<NativeExtensionRequirement>? requirements
    )
    {
        if (requirements is null)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in requirements)
        {
            requirement.Validate(nameof(NativeRuntimeOptions.Extensions));
            if (!seen.Add(requirement.Id))
            {
                throw new InvalidOperationException(
                    $"Native extension '{requirement.Id}' was requested more than once."
                );
            }

            var id = Encoding.UTF8.GetBytes(requirement.Id);
            fixed (byte* idPointer = id)
            {
                var status = api->supports_extension(
                    idPointer,
                    id.Length,
                    requirement.Version,
                    requirement.SchemaHash
                );
                if (status == -81)
                {
                    throw new GpuiException(
                        NativeStatusDomain.ExtensionSupport,
                        status,
                        requirement.Id,
                        0,
                        $"Native host does not provide required extension '{requirement.Id}'."
                    );
                }
                if (status == -82)
                {
                    throw new GpuiException(
                        NativeStatusDomain.ExtensionSupport,
                        status,
                        requirement.Id,
                        0,
                        $"Native host extension '{requirement.Id}' has an incompatible version or schema hash."
                    );
                }
                if (status != 0)
                {
                    throw new GpuiException(
                        NativeStatusDomain.ExtensionSupport,
                        status,
                        "ExtensionSupport",
                        0,
                        $"Native host rejected extension '{requirement.Id}': {NativeStatus.Describe(NativeStatusDomain.ExtensionSupport, status)}."
                    );
                }
            }
        }
    }

    public void Validate(RenderArenaOwner owner, Element root)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ObjectDisposedException.ThrowIf(owner.NativeArena == null, owner);
        // Without this check, a root element from another arena could validate an unrelated
        // node index in the owner's arena.
        if (root.Arena != owner.NativeArena || root.Generation != owner.NativeArena->Generation)
        {
            throw new InvalidOperationException(
                "Root does not belong to the owner's active render generation."
            );
        }
        int status;
        try
        {
            status = _api->validate_render(owner.NativeArena, root.Node);
        }
        finally
        {
            GC.KeepAlive(owner);
            GC.KeepAlive(this);
        }
        if (status != 0)
        {
            throw new GpuiException(
                NativeStatusDomain.Snapshot,
                status,
                "Snapshot",
                0,
                $"Native render validation failed: {NativeStatus.Describe(NativeStatusDomain.Snapshot, status)}."
            );
        }
    }

    internal void Run(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var id = checked((ulong)Interlocked.Increment(ref NativeRegistry.NextApplicationId));
        var managedApplication = new ManagedApplication(this, id, application);
        if (!NativeRegistry.Applications.TryAdd(id, managedApplication))
        {
            throw new InvalidOperationException("Failed to register the managed GPUI application.");
        }

        var status = 0;
        try
        {
            var callbacks = new ManagedCallbacks
            {
                struct_size = (uint)sizeof(ManagedCallbacks),
                render = &NativeCallbacks.Render,
                render_completed = &NativeCallbacks.RenderCompleted,
                release_artifact = &NativeCallbacks.ReleaseArtifact,
                accept_artifact = &NativeCallbacks.AcceptArtifact,
                click = &NativeCallbacks.Click,
                list_render_range = &NativeCallbacks.ListRenderRange,
                dynamic_frame = &NativeCallbacks.DynamicFrame,
                control_event = &NativeCallbacks.ControlEvent,
                application_started = &NativeCallbacks.ApplicationStarted,
                application_ready = &NativeCallbacks.ApplicationReady,
                window_closed = &NativeCallbacks.WindowClosed,
                window_placement = &NativeCallbacks.WindowPlacement,
                window_opened = &NativeCallbacks.WindowOpened,
                menu_action = &NativeCallbacks.MenuAction,
                menu_applied = &NativeCallbacks.MenuApplied,
            };
            status = _api->run_application(id, &callbacks);
        }
        finally
        {
            try
            {
                managedApplication.Stop();
            }
            finally
            {
                NativeRegistry.Applications.TryRemove(id, out _);
            }
        }

        // ApplicationStarted returns a callback sentinel. Preserve the original
        // rejection, including its command, target and status domain.
        if (status == -122 && managedApplication.Failure is GpuiException rejection)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(rejection).Throw();

        if (status != 0)
        {
            throw new GpuiException(
                NativeStatusDomain.ApplicationRun,
                status,
                "Run",
                id,
                $"The native GPUI application stopped with status {status}.",
                managedApplication.Failure
            );
        }

        if (managedApplication.Failure is not null)
        {
            throw new InvalidOperationException(
                "The managed GPUI application observed a window event, render, or lifecycle failure.",
                managedApplication.Failure
            );
        }
    }

    internal void NotifyView(ulong sessionId)
    {
        int status;
        try
        {
            status = _api->notify_view(sessionId);
        }
        finally
        {
            GC.KeepAlive(this);
        }
        if (status is -30 or -31)
        {
            // A late continuation may race normal native teardown.
            return;
        }
        if (status != 0)
        {
            throw new GpuiException(
                NativeStatusDomain.Notification,
                status,
                "Notification",
                sessionId,
                $"Native view notification failed for session {sessionId}: {NativeStatus.Describe(NativeStatusDomain.Notification, status)}."
            );
        }
    }

    private sealed class NativeLibraryHandle : SafeHandle
    {
        private NativeLibraryHandle(nint handle)
            : base(handle, ownsHandle: true) { }

        public override bool IsInvalid => handle is 0 or -1;

        public static NativeLibraryHandle Load(string path) => new(NativeLibrary.Load(path));

        protected override bool ReleaseHandle()
        {
            NativeLibrary.Free(handle);
            return true;
        }
    }
}
