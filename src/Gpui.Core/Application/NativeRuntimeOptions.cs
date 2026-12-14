namespace Gpui;

/// <summary>
/// Selects the native library used by a <see cref="Application"/> instance.
/// </summary>
/// <remarks>
/// Leave <see cref="LibraryPath"/> unset to use the RID-native library supplied by the
/// <c>Gpui</c> package. An extension package may point this at its own Rust-built native host,
/// provided that host exposes the GPUI.NET C ABI contract.
/// </remarks>
public sealed class NativeRuntimeOptions
{
    /// <summary>
    /// Optional path to a native library exporting <c>gpui_dotnet_get_api</c>. The path may be
    /// absolute or relative to the process working directory.
    /// </summary>
    public string? LibraryPath { get; init; }

    /// <summary>
    /// Extension schemas that the selected host must implement. Compatibility is checked before
    /// the native application event loop starts.
    /// </summary>
    public IReadOnlyList<NativeExtensionRequirement> Extensions { get; init; } = [];
}
