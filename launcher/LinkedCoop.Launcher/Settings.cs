using System.Text.Json;

namespace LinkedCoop.Launcher;

/// <summary>The choices the app remembers between starts.</summary>
public class Settings
{
    public int Player1Screen { get; set; } = 1;
    public int Player2Screen { get; set; } = 2;
    /// <summary>"kbm", or "pad1" to "pad4".</summary>
    public string Player1Controls { get; set; } = "kbm";
    public string Player2Controls { get; set; } = string.Empty;
    public bool MutePlayer2Music { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>An app version the user chose not to be asked about again.</summary>
    public string SkippedVersion { get; set; } = string.Empty;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppInfo.SettingsFile))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppInfo.SettingsFile)) ?? new Settings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged settings file just means starting from the defaults.
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.Home);
            File.WriteAllText(AppInfo.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the choices must not stop a game from starting.
        }
    }
}
