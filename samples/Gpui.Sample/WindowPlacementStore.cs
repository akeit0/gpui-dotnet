using System.Text.Json;
using System.Text.Json.Serialization;
using Gpui;

[JsonSerializable(typeof(WindowPlacement))]
internal partial class WindowPlacementJsonContext : JsonSerializerContext { }

internal static class WindowPlacementStore
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Gpui.Sample",
        "window-placement.json"
    );

    internal static WindowPlacement? Load()
    {
        if (!File.Exists(PathName))
            return null;
        try
        {
            var placement = JsonSerializer.Deserialize<WindowPlacement>(
                File.ReadAllText(PathName),
                WindowPlacementJsonContext.Default.WindowPlacement
            );
            if (
                float.IsFinite(placement.Position.Left)
                && float.IsFinite(placement.Position.Top)
                && float.IsFinite(placement.Size.Width)
                && float.IsFinite(placement.Size.Height)
                && placement.Size.Width > 0
                && placement.Size.Height > 0
                && Enum.IsDefined(placement.State)
            )
                return placement;
            Console.Error.WriteLine($"Ignoring invalid window placement in {PathName}.");
        }
        catch (Exception exception)
            when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                $"Could not read window placement from {PathName}: {exception.Message}"
            );
        }
        return null;
    }

    internal static void Save(WindowPlacement placement)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        File.WriteAllText(
            PathName,
            JsonSerializer.Serialize(placement, WindowPlacementJsonContext.Default.WindowPlacement)
        );
    }
}
