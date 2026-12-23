using System.Text.Json;
using System.Text.Json.Serialization;

namespace NowPlaying10;

[JsonConverter(typeof(JsonStringEnumConverter<FlyoutPosition>))]
internal enum FlyoutPosition { TopLeft, TopCenter, TopRight, BottomCenter }

internal sealed class Settings
{
    public bool HandleVolumeKeys { get; set; } = true;
    public bool HandleMediaKeys { get; set; } = true;
    public bool ShowOnNewTrack { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public int VolumeStep { get; set; } = 2;
    public int HideAfterMs { get; set; } = 3000;
    public FlyoutPosition Position { get; set; } = FlyoutPosition.TopLeft;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NowPlaying10", "settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options) ?? new Settings();
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch { /* not fatal */ }
    }
}
