using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace LinkedCoop.Launcher;

/// <summary>One file of a mod: where it is inside the mod's folder, and where it goes inside the game's folder.</summary>
public class ModFile
{
    public string From { get; set; } = string.Empty;
    /// <summary>Relative to the game folder, for example "BepInEx/plugins/Some.dll".</summary>
    public string To { get; set; } = string.Empty;
}

/// <summary>A mod that is not the co-op link itself, and can be played with or without it.</summary>
public class ExtraMod
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<ModFile> Files { get; set; } = new();
}

/// <summary>How a game is started.</summary>
public static class PlayMode
{
    /// <summary>Two linked copies with the co-op mod only.</summary>
    public const string Coop = "coop";
    /// <summary>Two linked copies with the co-op mod and the game's extra mods.</summary>
    public const string CoopWithMods = "coop-mods";
    /// <summary>One copy with the extra mods and no co-op link.</summary>
    public const string SoloWithMods = "solo-mods";

    public static bool IsSolo(string mode) => mode == SoloWithMods;
    public static bool UsesExtraMods(string mode) => mode is CoopWithMods or SoloWithMods;
}

/// <summary>A game whose co-op mod is installed on this PC: one folder under "mods" with a game.json and the mod.</summary>
public class CoopGame
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    /// <summary>Steam build numbers of the game this mod was tested with.</summary>
    public List<string> TestedBuilds { get; set; } = new();
    public int SteamAppId { get; set; }
    public string Exe { get; set; } = string.Empty;
    /// <summary>The co-op mod's file. Kept for app versions up to 1.1.0, which put it in BepInEx/plugins themselves.</summary>
    public string Plugin { get; set; } = string.Empty;
    /// <summary>Which mod loader the game needs; see <see cref="ModLoader"/>. Empty = BepInEx 5.</summary>
    public string Loader { get; set; } = string.Empty;
    /// <summary>The co-op mod's files and where each goes. Empty = just <see cref="Plugin"/>, in BepInEx/plugins.</summary>
    public List<ModFile> Files { get; set; } = new();
    /// <summary>Extra mods for this game, used by the "with mods" ways of playing.</summary>
    public List<ExtraMod> Mods { get; set; } = new();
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

    public bool HasExtraMods => Mods is { Count: > 0 };

    /// <summary>The co-op mod's files, whichever way game.json lists them.</summary>
    public List<ModFile> CoopFiles => Files is { Count: > 0 }
        ? Files
        : new List<ModFile> { new() { From = Plugin, To = "BepInEx/plugins/" + Plugin } };

    /// <summary>Every file the game folder should hold for one way of playing.</summary>
    public List<ModFile> FilesFor(string mode)
    {
        var files = new List<ModFile>();
        if (!PlayMode.IsSolo(mode))
        {
            files.AddRange(CoopFiles);
        }
        if (PlayMode.UsesExtraMods(mode))
        {
            files.AddRange((Mods ?? new List<ExtraMod>()).SelectMany(mod => mod.Files ?? new List<ModFile>()));
        }
        return files;
    }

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
    /// <summary>Most frames a second each copy draws; 0 = no cap.</summary>
    public int FrameRateCap;
    /// <summary>"game", "medium" or "low".</summary>
    public string Graphics = "game";
    /// <summary>One of <see cref="PlayMode"/>.</summary>
    public string Mode = PlayMode.Coop;
    public int Port = 47810;
}

/// <summary>Builds the linked game folder and starts the game: two linked copies, or one copy for single player.</summary>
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

        string linked = await PrepareAsync(game, gameFolder, options.Mode, report);

        string logs = Path.Combine(linked, "coop-logs");
        Directory.CreateDirectory(logs);
        if (PlayMode.IsSolo(options.Mode))
        {
            // One plain copy: no co-op mod and none of its start options, so the game uses its normal saves and settings.
            report("Starting the game...");
            Process.Start(new ProcessStartInfo(Path.Combine(linked, game.Exe), $"-logFile \"{Path.Combine(logs, "solo-unity.log")}\"")
            {
                WorkingDirectory = linked,
                UseShellExecute = false
            });
            report("The game is starting with its extra mods. Co-op is off, and it uses your normal saves.");
            return;
        }
        string music = options.Player2Music.ToString("0.##", CultureInfo.InvariantCulture);
        // Both copies get the same frame rate cap and graphics level; a mod that does not know these ignores them.
        string lighter = (options.FrameRateCap > 0 ? $"--coop-fps {options.FrameRateCap} " : string.Empty) +
                         (options.Graphics is "medium" or "low" ? $"--coop-graphics {options.Graphics} " : string.Empty);

        // The keyboard-and-mouse player's window opens last, so it is the one Windows gives the keyboard to.
        int first = options.Player1Controls == "kbm" ? 2 : 1;
        foreach (int player in new[] { first, 3 - first })
        {
            report($"Starting player {player}...");
            if (player == 1)
            {
                Start(linked, game.Exe, 1, options.Player1Controls, options.Player1Monitor, options.Port, logs, lighter);
            }
            else
            {
                Start(linked, game.Exe, 2, options.Player2Controls, options.Player2Monitor, options.Port, logs, $"{lighter}--coop-music {music}");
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

    /// <summary>Gets the linked game folder ready to start from, and returns it.</summary>
    public static async Task<string> PrepareAsync(CoopGame game, string gameFolder, string mode, Action<string> report)
    {
        string linked = Path.Combine(LinkedRoot, game.LinkedFolder);
        LoaderInfo? loader = ModLoader.Find(game.Loader);
        string? loaderZip = null;
        if (loader != null && !ModLoader.IsInstalled(loader, linked))
        {
            report($"Getting the {loader.Name} mod loader...");
            loaderZip = await ModLoader.GetAsync(loader);
        }
        report("Preparing the linked game folder...");
        await Task.Run(() => PrepareLinkedFolder(game, gameFolder, linked, loader, loaderZip, mode));
        if (loader != null && loader.PreparesFor.Length > 0 && !PlayMode.IsSolo(mode))
        {
            await PrepareLoaderAsync(game, linked, loader, report);
        }
        return linked;
    }

    /// <summary>
    /// Lets a loader do its one-time work for this version of the game in one hidden copy. Both copies would otherwise
    /// do it at the same moment in the same folder. The result is remembered until the game or the loader changes.
    /// </summary>
    private static async Task PrepareLoaderAsync(CoopGame game, string linked, LoaderInfo loader, Action<string> report)
    {
        var gameFile = new FileInfo(Path.Combine(linked, loader.PreparesFor));
        string stamp = gameFile.Exists ? $"{loader.FileName} {gameFile.Length} {gameFile.LastWriteTimeUtc.Ticks}" : loader.FileName;
        string stampFile = Path.Combine(linked, "linkedcoop-prepared.txt");
        if (File.Exists(stampFile) && File.ReadAllText(stampFile).Trim() == stamp)
        {
            return;
        }
        report("Setting up the mod loader for this game. This can take a few minutes, but only the first time and after game updates...");
        string logs = Path.Combine(linked, "coop-logs");
        Directory.CreateDirectory(logs);
        string done = Path.Combine(logs, "prepared.txt");
        File.Delete(done);
        using Process process = Process.Start(new ProcessStartInfo(Path.Combine(linked, game.Exe),
            $"-batchmode -nographics --coop-prepare -logFile \"{Path.Combine(logs, "prepare-unity.log")}\"")
        {
            WorkingDirectory = linked,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
        }
        if (!File.Exists(done))
        {
            throw new InvalidOperationException($"The {loader.Name} mod loader could not be set up for {game.Name}. It needs the internet the first time; check the connection and try again.");
        }
        File.Delete(done);
        File.WriteAllText(stampFile, stamp);
    }

    private static void Start(string linked, string exe, int player, string controls, int monitor, int port, string logs, string extra)
    {
        string input = controls == "kbm" ? "kbm" : $"pad --coop-pad {controls.Replace("pad", string.Empty)}";
        // "-monitor" is the game engine's own option: the window opens on that screen straight away instead of
        // on the one the game last used (which both copies share). The mod still checks the screen afterwards.
        string arguments =
            $"--coop-player {player} --coop-port {port} --coop-input {input} --coop-monitor {monitor} -monitor {monitor} " +
            $"-logFile \"{Path.Combine(logs, $"P{player}-unity.log")}\" {extra}";
        Process.Start(new ProcessStartInfo(Path.Combine(linked, exe), arguments)
        {
            WorkingDirectory = linked,
            UseShellExecute = false
        });
    }

    /// <summary>
    /// The linked folder holds copies of the game's few small top-level files, links to its big folders,
    /// the mod loader and the mods for this way of playing. The Steam install itself is never changed.
    /// </summary>
    private static void PrepareLinkedFolder(CoopGame game, string gameFolder, string linked, LoaderInfo? loader, string? loaderZip, string mode)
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

        if (loader != null && loaderZip != null)
        {
            ZipFile.ExtractToDirectory(loaderZip, linked, overwriteFiles: true);
        }
        if (loader != null && loader.ConfigFile.Length > 0)
        {
            string config = Path.Combine(linked, loader.ConfigFile);
            if (!File.Exists(config))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(config)!);
                File.WriteAllText(config, loader.ConfigText);
            }
        }
        InstallModFiles(game, linked, mode);
    }

    /// <summary>The list, kept in the linked game folder, of the mod files this app put there.</summary>
    private const string PlacedFilesList = "linkedcoop-files.txt";

    /// <summary>
    /// Puts the mod files for this way of playing where game.json says they go, and takes away the ones the app
    /// placed earlier that are not wanted now (another way of playing, or a file an updated mod no longer has).
    /// </summary>
    private static void InstallModFiles(CoopGame game, string linked, string mode)
    {
        var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModFile file in game.FilesFor(mode))
        {
            string source = ResolveInside(game.SourceFolder, file.From, isGameFolder: false);
            if (!File.Exists(source))
            {
                throw new InvalidOperationException($"The mod file {file.From} is missing from {game.SourceFolder}.");
            }
            string target = ResolveInside(linked, file.To, isGameFolder: true);
            wanted[Path.GetRelativePath(linked, target)] = source;
        }

        string listFile = Path.Combine(linked, PlacedFilesList);
        // A folder set up by app versions up to 1.1.0 has no list yet; what those placed was the co-op mod.
        IEnumerable<string> placed = File.Exists(listFile)
            ? File.ReadAllLines(listFile)
            : game.CoopFiles.Select(file => file.To);
        foreach (string old in placed.Where(line => line.Trim().Length > 0))
        {
            try
            {
                string target = ResolveInside(linked, old.Trim(), isGameFolder: true);
                if (!wanted.ContainsKey(Path.GetRelativePath(linked, target)) && File.Exists(target))
                {
                    File.Delete(target);
                }
            }
            catch (InvalidOperationException)
            {
                // A line that points outside the folder is not one this app wrote; leave it alone.
            }
        }

        foreach (KeyValuePair<string, string> file in wanted)
        {
            string target = Path.Combine(linked, file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file.Value, target, overwrite: true);
        }
        File.WriteAllLines(listFile, wanted.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The full path of a file named in game.json, which must stay inside <paramref name="root"/>. In the linked game
    /// folder it also must not pass through one of the links to the game's own folders, as writing there would
    /// change the Steam install.
    /// </summary>
    private static string ResolveInside(string root, string relative, bool isGameFolder)
    {
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException($"The mod lists a file with an unusable path (\"{relative}\").");
        }
        string full = Path.GetFullPath(Path.Combine(rootFull, relative));
        if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The mod lists a file outside its folder (\"{relative}\"), so it was not used.");
        }
        if (isGameFolder)
        {
            for (string? folder = Path.GetDirectoryName(full); folder != null && folder.Length > rootFull.Length; folder = Path.GetDirectoryName(folder))
            {
                if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException($"The mod wants to put \"{relative}\" inside the game's own files, which this app never changes.");
                }
            }
        }
        return full;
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
