using System.IO;
using System.Text.Json;
using GtaviControl.Core;

namespace GtaviControl.App;

public sealed class AppSettings
{
    /// <summary>
    /// Executáveis considerados "o jogo". O nome do executável do GTA VI de PC ainda não é conhecido,
    /// então a lista traz palpites + GTA V (para testar). Edite na aba Opções.
    /// </summary>
    public List<string> ProcessNames { get; set; } =
    [
        "GTA6.exe", "GTAVI.exe", "GTA6_Enhanced.exe", "GTAVI_Enhanced.exe", "PlayGTA6.exe",
        "GTA5.exe", "GTA5_Enhanced.exe",
    ];

    public bool AlwaysActive { get; set; }
    public bool ClipCursor { get; set; } = true;
    public bool SuppressKeys { get; set; }
    public bool ShowOverlay { get; set; } = true;
    public bool StartMinimized { get; set; }
    public string ProfileFile { get; set; } = "gtavi-default.json";
    /// <summary>Byte da memória do jogo que indica a pé / veículo (aba Detecção). null = desligada.</summary>
    public DetectionConfig? Detection { get; set; }

    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GtaviControl");

    public static string ProfilesDir => Path.Combine(DataDir, "profiles");
    private static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string LogPath => Path.Combine(DataDir, "log.txt");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), ProfileSerializer.Options) ?? new();
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao ler settings.json: " + ex.Message);
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, ProfileSerializer.Options));
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, ProfileSerializer.Options), ProfileSerializer.Options)!;
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                File.AppendAllText(AppSettings.LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
