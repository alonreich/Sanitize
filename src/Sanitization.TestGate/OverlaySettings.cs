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

    public const string FileName = "test-window.json";

    public static string PathFor(string root) => System.IO.Path.Combine(root, "developer_tools", FileName);

    public static OverlaySettings Load(string root)
    {
        try
        {
            var path = PathFor(root);
            if (!File.Exists(path)) path = System.IO.Path.Combine(Gate.Home, "overlay.json");
            if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), GateJson.Default.OverlaySettings) is { } s) return s.Clean();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new OverlaySettings();
    }

    public void Save(string root)
    {
        try
        {
            var path = PathFor(root);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(Clean(), GateJson.Default.OverlaySettings) + Environment.NewLine);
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
