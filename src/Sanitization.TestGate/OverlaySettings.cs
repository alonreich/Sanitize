using System.Text.Json;

namespace Sanitization.TestGate;

public sealed class OverlaySettings
{
    public const double DefaultWidth = 1035;
    public const int CurrentLayout = 2;
    public const double MinWidth = 360;
    public const double MinHeight = 220;
    public const int DefaultVolume = 50;

    public int? X { get; set; }
    public int? Y { get; set; }
    public double Width { get; set; } = DefaultWidth;
    public double? Height { get; set; }
    public int Volume { get; set; } = DefaultVolume;
    public bool Muted { get; set; }
    public int Layout { get; set; }

    public static string Path => System.IO.Path.Combine(Gate.Home, "overlay.json");

    public static OverlaySettings Load()
    {
        try
        {
            if (File.Exists(Path) && JsonSerializer.Deserialize(File.ReadAllText(Path), GateJson.Default.OverlaySettings) is { } s) return s.Clean();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new OverlaySettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Gate.Home);
            File.WriteAllText(Path, JsonSerializer.Serialize(Clean(), GateJson.Default.OverlaySettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public OverlaySettings Clean()
    {
        if (Layout < CurrentLayout)
        {
            Width = DefaultWidth;
            Height = null;
            Layout = CurrentLayout;
        }
        Width = double.IsFinite(Width) ? Math.Clamp(Width, MinWidth, 4000) : DefaultWidth;
        Height = Height is { } h && double.IsFinite(h) ? Math.Clamp(h, MinHeight, 3000) : null;
        Volume = Math.Clamp(Volume, 0, 100);
        return this;
    }
}
