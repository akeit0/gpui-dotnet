using Gpui.Interop.Internal;

namespace Gpui.Tests;

public sealed class NativeStatusTests
{
    [Theory]
    [InlineData(NativeStatusDomain.ResourceCommand, -32, GpuiErrorCode.NativeFailure)]
    [InlineData(NativeStatusDomain.ApplicationMenu, -42, GpuiErrorCode.NativeFailure)]
    [InlineData(NativeStatusDomain.ApplicationCommand, -43, GpuiErrorCode.QueueFull)]
    [InlineData(NativeStatusDomain.Snapshot, -43, GpuiErrorCode.InvalidPayload)]
    [InlineData(NativeStatusDomain.ApplicationRun, -40, GpuiErrorCode.NativeFailure)]
    [InlineData(NativeStatusDomain.ApplicationCommand, -40, GpuiErrorCode.TargetUnavailable)]
    [InlineData(NativeStatusDomain.ExtensionSupport, -80, GpuiErrorCode.InvalidPayload)]
    [InlineData(NativeStatusDomain.ExtensionSupport, -82, GpuiErrorCode.Unsupported)]
    [InlineData(NativeStatusDomain.ApplicationCommand, -69, GpuiErrorCode.Unknown)]
    [InlineData(NativeStatusDomain.ApplicationMenu, -69, GpuiErrorCode.InvalidPayload)]
    public void StructuredErrorsRespectTheStatusDomain(
        NativeStatusDomain domain,
        int status,
        GpuiErrorCode expected
    )
    {
        var error = new GpuiException(domain, status, "Test", 42);
        Assert.Equal(expected, error.Code);
        Assert.Equal(domain, error.Domain);
        Assert.Equal(status, error.Status);
    }

    [Fact]
    public void OverlappingStatusesKeepTheirOperationMeaning()
    {
        Assert.Contains(
            "SessionMissing",
            NativeStatus.Describe(NativeStatusDomain.ResourceCommand, -30)
        );
        Assert.Contains(
            "InvalidImageObjectFit",
            NativeStatus.Describe(NativeStatusDomain.Snapshot, -30)
        );
        Assert.Contains(
            "InvalidThemePayload",
            NativeStatus.Describe(NativeStatusDomain.ApplicationCommand, -64)
        );
        Assert.Contains(
            "InvalidMenuPointer",
            NativeStatus.Describe(NativeStatusDomain.ApplicationMenu, -64)
        );
    }

    [Theory]
    [InlineData(-12345)]
    [InlineData(1)]
    public void UnrecognizedStatusesRemainVisible(int status)
    {
        var message = NativeStatus.Describe(NativeStatusDomain.Notification, status);
        Assert.Contains("UnknownStatus", message);
        Assert.Contains($"status {status}", message);
    }

    [Fact]
    public void AmbiguousSnapshotStatusesDoNotInventAPreciseCause()
    {
        Assert.Contains(
            "EmptyOperationDataOrWrongItemCount",
            NativeStatus.Describe(NativeStatusDomain.Snapshot, -63)
        );
        Assert.Contains(
            "InvalidFontDataOrMissingArtifact",
            NativeStatus.Describe(NativeStatusDomain.Snapshot, -64)
        );
    }
}
