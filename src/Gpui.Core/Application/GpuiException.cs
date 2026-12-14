using Gpui.Interop.Internal;

namespace Gpui;

public enum NativeStatusDomain
{
    Snapshot,
    ResourceCommand,
    ExtensionCommand,
    ExtensionSupport,
    Notification,
    ArtifactInvalidation,
    ApplicationCommand,
    ApplicationMenu,
    ApplicationRun,
}

public enum GpuiErrorCode
{
    Unknown,
    QueueFull,
    TargetUnavailable,
    InvalidPayload,
    Unsupported,
    NativeFailure,
}

/// <summary>A native operation failed. Status is meaningful within Domain only.</summary>
public sealed class GpuiException : InvalidOperationException
{
    internal GpuiException(
        NativeStatusDomain domain,
        int status,
        string operation,
        ulong targetId,
        string? message = null,
        Exception? inner = null
    )
        : base(
            message
                ?? $"{operation} failed for target {targetId}. {NativeStatus.Describe(domain, status)}.",
            inner
        )
    {
        Domain = domain;
        Status = status;
        TargetId = targetId;
        Operation = operation;
        Code = NativeStatus.Classify(domain, status);
    }

    public NativeStatusDomain Domain { get; }
    public GpuiErrorCode Code { get; }
    public int Status { get; }
    public ulong TargetId { get; }
    public string Operation { get; }
}
