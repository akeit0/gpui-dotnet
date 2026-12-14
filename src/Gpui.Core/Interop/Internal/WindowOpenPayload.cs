using System.Buffers.Binary;
using System.Text;

namespace Gpui.Interop.Internal;

internal static class WindowOpenPayload
{
    internal const int MaxTitleBytes = 4096;

    internal static byte[] Encode(GpuiWindowSnapshot window)
    {
        WindowOptions.ValidateTitle(window.Title);
        var bytes = new byte[24 + Encoding.UTF8.GetByteCount(window.Title)];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, window.Width);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4), window.Height);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(8), window.Left ?? 0);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(12), window.Top ?? 0);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(16), window.MinimumWidth ?? 0);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(20), window.MinimumHeight ?? 0);
        Encoding.UTF8.GetBytes(window.Title, bytes.AsSpan(24));
        return bytes;
    }
}
