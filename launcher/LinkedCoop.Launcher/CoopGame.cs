using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace LinkedCoop.Launcher;

/// <summary>A game whose co-op mod is installed on this PC: one folder under "mods" with a game.json and the mod.</summary>
public class CoopGame
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    /// <summary>Steam build numbers of the game this mod was tested with.</summary>
    public List<string> TestedBuilds { get; set; } = new();
    public int SteamAppId { get; set; }
    public string Exe { get; set; } = string.Empty;
    public string Plugin { get; set; } = string.Empty;
    public string LinkedFolder { get; set; } = string.Empty;
    public string Shares { get; set; } = string.Empty;
    /// <summary>Folder inside the Steam install that holds the exe, when it is not the install folder itself.</summary>
    public string GameSubfolder { get; set; } = string.Empty;
    /// <summary>What the players do once both copies are up.</summary>
    public string AfterStart { get; set; } = string.Empty;

    /// <summary>The folder the game's exe is in.</summary>
    public string GetGameFolder(SteamGame install) =>
        string.IsNullOrEmpty(GameSubfolder) ? install.InstallDir : Path.Combine(install.InstallDir, GameSubfolder);

    /// <summary>Where game.json and the mod live.</summary>
    public string SourceFolder { get; private set; } = string.Empty;

    /// <summary>The mod's folder name, which is also its name in the online list.</summary>
    public string Id => Path.GetFileName(SourceFolder);

    public static List<CoopGame> LoadAll(string gamesFolder)
    {
        var games = new List<CoopGame>();
        if (!Directory.Exists(gamesFolder))
        {
            return games;
        }
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (string file in Directory.GetFiles(gamesFolder, "game.json", SearchOption.AllDirectories))
        {
            CoopGame? game = JsonSerializer.Deserialize<CoopGame>(File.ReadAllText(file), options);
            if (game != null)
            {
                game.SourceFolder = Path.GetDirectoryName(file)!;
                games.Add(game);
            }
        }
        return games;
    }
}

public class LaunchOptions
{
    /// <summary>"kbm", or "pad1" to "pad4".</summary>
    public string Player1Controls = "kbm";
    public string Player2Controls = "pad1";
    public double Player2Music;
    public int Player1Monitor = 1;
    public int Player2Monitor = 2;
    public int Port = 47810;
}

/// <summary>Builds the linked game folder and starts the two copies.</summary>
public static class CoopLauncher
{
    public static string LinkedRoot => AppInfo.Home;

    public static bool IsRunning(CoopGame game) =>
        Process.GetProcessesByName(Path.GetFileNameWithoutExtension(game.Exe)).Length > 0;

    public static async Task LaunchAsync(CoopGame game, SteamGame install, LaunchOptions options, string appFolder, Action<string> report)
    {
        string gameFolder = game.GetGameFolder(install);
        if (!File.Exists(Path.Combine(gameFolder, game.Exe)))
        {
            throw new InvalidOperationException($"{game.Exe} was not found in {gameFolder}.");
        }
        if (IsRunning(game))
        {
            throw new InvalidOperationException($"{game.Name} is already running. Close it first.");
        }

        if (!Steam.IsRunning)
        {
            string? steamExe = Steam.Exe;
            if (steamExe == null || !File.Exists(steamExe))
            {
                throw new InvalidOperationException("Steam was not found. Start Steam and try again.");
            }
            report("Starting Steam...");
            Process.Start(new ProcessStartInfo(steamExe, "-silent") { UseShellExecute = true });
            for (int i = 0; i < 60 && !Steam.IsRunning; i++)
            {
                await Task.Delay(1000);
            }
            await Task.Delay(8000); // Steam needs a moment before games can connect to it.
        }

        string linked = Path.Combine(LinkedRoot, game.LinkedFolder);
        string? loader = null;
        if (!File.Exists(Path.Combine(linked, "BepInEx", "core", "BepInEx.dll")))
        {
            report("Getting the BepInEx mod loader...");
            loader = await ModLoader.GetAsync();
        }
        report("Preparing the linked game folder...");
        await Task.Run(() => PrepareLinkedFolder(game, gameFolder, linked, loader));

        string logs = Path.Combine(linked, "coop-logs");
        Directory.CreateDirectory(logs);
        string music = options.Player2Music.ToString("0.##", CultureInfo.InvariantCulture);

        // The keyboard-and-mouse player's window opens last, so it is the one Windows gives the keyboard to.
        int first = options.Player1Controls == "kbm" ? 2 : 1;
        foreach (int player in new[] { first, 3 - first })
        {
            report($"Starting player {player}...");
            if (player == 1)
            {
                Start(linked, game.Exe, 1, options.Player1Controls, options.Player1Monitor, options.Port, logs, string.Empty);
            }
            else
            {
                Start(linked, game.Exe, 2, options.Player2Controls, options.Player2Monitor, options.Port, logs, $"--coop-music {music}");
            }
            if (player == first)
            {
                await Task.Delay(6000);
            }
        }
        report("Both copies are starting. " + (string.IsNullOrEmpty(game.AfterStart)
            ? "Player 1 starts or continues a run; player 2 joins it automatically."
            : game.AfterStart));
    }

    private static void Start(string linked, string exe, int player, string controls, int monitor, int port, string logs, string extra)
    {
        string input = controls == "kbm" ? "kbm" : $"pad --coop-pad {controls.Replace("pad", string.Empty)}";
        string arguments =
            $"--coop-player {player} --coop-port {port} --coop-input {input} --coop-monitor {monitor} " +
            $"-logFile \"{Path.Combine(logs, $"P{player}-unity.log")}\" {extra}";
        Process.Start(new ProcessStartInfo(Path.Combine(linked, exe), arguments)
        {
            WorkingDirectory = linked,
            UseShellExecute = false
        });
    }

    /// <summary>
    /// The linked folder holds copies of the game's few small top-level files, links to its big folders,
    /// the BepInEx mod loader and the co-op mod. The Steam install itself is never changed.
    /// </summary>
    private static void PrepareLinkedFolder(CoopGame game, string gameFolder, string linked, string? loader)
    {
        Directory.CreateDirectory(linked);
        foreach (string file in Directory.GetFiles(gameFolder))
        {
            var source = new FileInfo(file);
            var target = new FileInfo(Path.Combine(linked, source.Name));
            if (!target.Exists || target.Length != source.Length || target.LastWriteTimeUtc != source.LastWriteTimeUtc)
            {
                source.CopyTo(target.FullName, overwrite: true);
            }
        }
        foreach (string folder in Directory.GetDirectories(gameFolder))
        {
            string target = Path.Combine(linked, Path.GetFileName(folder));
            if (!Directory.Exists(target))
            {
                CreateJunction(target, folder);
            }
        }
        File.WriteAllText(Path.Combine(linked, "steam_appid.txt"), game.SteamAppId.ToString(CultureInfo.InvariantCulture));

        if (loader != null)
        {
            ZipFile.ExtractToDirectory(loader, linked, overwriteFiles: true);
        }
        string config = Path.Combine(linked, "BepInEx", "config", "BepInEx.cfg");
        if (!File.Exists(config))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, "[Chainloader]\r\nHideManagerGameObject = true\r\n");
        }

        string plugins = Path.Combine(linked, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        string plugin = Path.Combine(game.SourceFolder, game.Plugin);
        if (!File.Exists(plugin))
        {
            throw new InvalidOperationException($"The co-op mod {game.Plugin} is missing from {game.SourceFolder}.");
        }
        File.Copy(plugin, Path.Combine(plugins, game.Plugin), overwrite: true);
    }

    private static void CreateJunction(string link, string target)
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
        {
            throw new InvalidOperationException($"Could not link {target} into the linked game folder.");
        }
    }
}
