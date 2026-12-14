using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Gpui.Interop;
using Gpui.Interop.Internal;

namespace Gpui.Tests;

public sealed class WindowOpenPayloadTests
{
    [Fact]
    public unsafe void CapabilityBitsAreIndependent()
    {
        // VSTest runs without the Windows Common Controls v6 application manifest.
        var api = new NativeApi { capabilities = 5, supports_extension = &Supports };
        var constructor = typeof(NativeRuntime)
            .GetConstructors(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            )
            .Single();
        var runtime = (NativeRuntime)
            constructor.Invoke([System.Reflection.Pointer.Box(&api, typeof(NativeApi*)), null]);
        var capabilities = runtime.Capabilities;
        Assert.True(capabilities.SystemTray);
        Assert.False(capabilities.WindowVisibility);
        Assert.True(capabilities.NativeMenus);
        api.capabilities = 2;
        Assert.True(runtime.Capabilities.WindowVisibility);
        Assert.False(runtime.Capabilities.NativeMenus);
        Assert.False(runtime.Capabilities.SystemTray);
        Assert.True(capabilities.Supports(new NativeExtensionRequirement("test.registered", 1, 1)));
        Assert.False(
            capabilities.Supports(new NativeExtensionRequirement("test.unregistered", 1, 1))
        );
        Assert.False(
            capabilities.Supports(new NativeExtensionRequirement("test.registered", 1, 2))
        );
        Assert.Throws<ArgumentException>(() => capabilities.Supports(default));
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(
        CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)]
    )]
    private static unsafe int Supports(byte* id, int length, uint version, ulong hash)
    {
        if (!new ReadOnlySpan<byte>(id, length).SequenceEqual("test.registered"u8))
            return -81;
        return version == 1 && hash == 1 ? 0 : -82;
    }

    [Fact]
    public void EncodesGeometryAndUtf8Title()
    {
        var options = new WindowOptions
        {
            Title = "東京",
            Size = new(800, 600),
            Position = new(-12, 34),
            MinimumSize = new(480, 320),
        };
        var payload = WindowOpenPayload.Encode(options.ValidateAndSnapshot());
        var expected = new float[] { 800, 600, -12, 34, 480, 320 };
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(
                expected[i],
                BinaryPrimitives.ReadSingleLittleEndian(payload.AsSpan(i * 4))
            );
        Assert.Equal("東京", Encoding.UTF8.GetString(payload.AsSpan(24)));
    }

    [Fact]
    public unsafe void CommandLayoutMatchesNative()
    {
        Assert.Equal(104, sizeof(NativeApi));
        Assert.Equal(88, (int)Marshal.OffsetOf<NativeApi>(nameof(NativeApi.capabilities)));
        Assert.Equal(96, (int)Marshal.OffsetOf<NativeApi>(nameof(NativeApi.window_presentation)));
        Assert.Equal(40, sizeof(NativeApplicationCommand));
        Assert.Equal(
            16,
            (int)
                Marshal.OffsetOf<NativeApplicationCommand>(nameof(NativeApplicationCommand.payload))
        );
        Assert.Equal(
            28,
            (int)
                Marshal.OffsetOf<NativeApplicationCommand>(nameof(NativeApplicationCommand.command))
        );
        Assert.Equal(
            32,
            (int)
                Marshal.OffsetOf<NativeApplicationCommand>(
                    nameof(NativeApplicationCommand.payload_version)
                )
        );
    }
}
