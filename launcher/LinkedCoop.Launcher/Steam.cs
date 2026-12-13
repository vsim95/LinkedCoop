using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LinkedCoop.Launcher;

/// <param name="BuildId">Steam's number for the installed version of the game; it changes with every game update.</param>
public record SteamGame(int AppId, string Name, string InstallDir, string BuildId);

/// <summary>Finds Steam and the games installed in all of its library folders.</summary>
public static class Steam
{
    public static string? Folder =>
        (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\');

    public static string? Exe
    {
        get
        {
            string? folder = Folder;
            return folder == null ? null : Path.Combine(folder, "steam.exe");
        }
    }

    public static bool IsRunning => Process.GetProcessesByName("steam").Length > 0;

    public static List<SteamGame> FindGames()
    {
        var games = new List<SteamGame>();
        string? folder = Folder;
        if (folder == null)
        {
            return games;
        }
        var libraries = new List<string> { folder };
        string libraryFile = Path.Combine(folder, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraryFile))
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(libraryFile), "\"path\"\\s+\"(.+?)\""))
            {
                string path = match.Groups[1].Value.Replace(@"\\", @"\");
                if (!libraries.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    libraries.Add(path);
                }
            }
        }
        foreach (string library in libraries)
        {
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps))
            {
                continue;
            }
            foreach (string manifest in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(manifest);
                string id = Value(text, "appid");
                string name = Value(text, "name");
                string installDir = Value(text, "installdir");
                if (int.TryParse(id, out int appId) && name.Length > 0 && !name.StartsWith("Steamworks", StringComparison.Ordinal))
                {
                    games.Add(new SteamGame(appId, name, Path.Combine(apps, "common", installDir), Value(text, "buildid")));
                }
            }
        }
        games.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return games;
    }

    private static string Value(string text, string key)
    {
        Match match = Regex.Match(text, "\"" + key + "\"\\s+\"(.*?)\"");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }
}
