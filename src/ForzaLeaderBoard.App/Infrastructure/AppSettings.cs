using System.IO;
using System.Text.Json;

namespace ForzaLeaderBoard.App.Infrastructure;

public sealed class AppSettings
{
    public int ListenPort { get; set; } = 5300;
    public bool ForwardEnabled { get; set; }
    public string ForwardHost { get; set; } = "127.0.0.1";
    public int ForwardPort { get; set; } = 5301;
    /// <summary>Started from Steam (--launch): quit when the game exits, or stay open.</summary>
    public bool CloseWithGame { get; set; } = true;
    /// <summary>Laps kept per car and track (the fastest always stays, the oldest others go). 0 = all.</summary>
    public int LapsToKeep { get; set; }
    /// <summary>Charts shown in the lap compare window (TelemetryChannel keys, plus "delta").</summary>
    public List<string> CompareChannels { get; set; } = ["delta", "speed", "throttle", "brake", "gear", "steer"];
    public string ImportFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ForzaLogs");

    /// <summary>%LOCALAPPDATA%\ForzaLeaderBoard, or the folder given with --data &lt;folder&gt;.</summary>
    public static string DataFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForzaLeaderBoard");

    private static string FilePath => Path.Combine(DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception) { /* corrupt settings: fall back to defaults */ }
        return new AppSettings();
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public void Save()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
