using System.Security.Cryptography;

namespace LinkedCoop.Launcher;

/// <summary>One mod loader this app knows how to fetch and put into a linked game folder.</summary>
public class LoaderInfo
{
    public string Id = string.Empty;
    public string Name = string.Empty;
    public string FileName = string.Empty;
    public string Url = string.Empty;
    /// <summary>Only this exact file is accepted.</summary>
    public string Sha256 = string.Empty;
    /// <summary>A file, relative to the game folder, that is there once the loader is in place.</summary>
    public string Marker = string.Empty;
    /// <summary>A settings file written the first time, relative to the game folder; empty = none.</summary>
    public string ConfigFile = string.Empty;
    public string ConfigText = string.Empty;
    /// <summary>
    /// A game file whose change means the loader has to prepare itself again; empty = it never does. The app then starts
    /// one hidden copy with "--coop-prepare" first, which the co-op mod closes as soon as the loader is done.
    /// </summary>
    public string PreparesFor = string.Empty;
}

/// <summary>
/// A mod loader is what lets a game load mods. Each game's game.json names the one it needs in "loader".
/// Loaders are not shipped with this app: the first time one is needed it is downloaded from its own project's
/// release page and kept for later.
/// </summary>
public static class ModLoader
{
    /// <summary>What a game.json without a "loader" means, as every mod up to 1.1.0 was made for it.</summary>
    public const string Default = "bepinex5";
    /// <summary>For a game that loads its mods by itself: nothing is downloaded.</summary>
    public const string None = "none";

    private static readonly LoaderInfo[] Known =
    {
        // BepInEx 5: Unity games built with Mono.
        new LoaderInfo
        {
            Id = "bepinex5",
            Name = "BepInEx",
            FileName = "BepInEx_win_x64_5.4.23.6.zip",
            Url = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip",
            Sha256 = "6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755",
            Marker = "BepInEx/core/BepInEx.dll",
            ConfigFile = "BepInEx/config/BepInEx.cfg",
            ConfigText = "[Chainloader]\r\nHideManagerGameObject = true\r\n"
        },
        // BepInEx 6: Unity games built with IL2CPP. There is no finished release of it yet, so this is one exact build.
        new LoaderInfo
        {
            Id = "bepinex6-il2cpp",
            Name = "BepInEx 6",
            FileName = "BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793.zip",
            Url = "https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip",
            Sha256 = "5B63D7D0E92A2448CCD13B738FF95FF1CC1026C6D718555D4DF8E6C824953AC4",
            Marker = "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
            ConfigFile = "BepInEx/config/BepInEx.cfg",
            ConfigText = "[Logging.Console]\r\nEnabled = false\r\n",
            PreparesFor = "GameAssembly.dll"
        },
        // A newer build of BepInEx 6 with a newer Il2CppInterop, for IL2CPP games made with Unity 6.5 and later (metadata
        // version 107), which be.793 can't read. Neither project has released it yet, so it is kept on this project's own
        // release page; docs/GAME-JSON.md says how it was made.
        new LoaderInfo
        {
            Id = "bepinex6-il2cpp-v107",
            Name = "BepInEx 6",
            FileName = "BepInEx-Unity.IL2CPP-win-x64-dbc82f0-interop-1.6.0-ci.1191.zip",
            Url = AppInfo.DownloadPrefix + "mods/BepInEx-Unity.IL2CPP-win-x64-dbc82f0-interop-1.6.0-ci.1191.zip",
            Sha256 = "E0EC301001D8BEF8710475FA9710C731C99549148047B713B8ACF9FAF840CBF2",
            Marker = "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
            ConfigFile = "BepInEx/config/BepInEx.cfg",
            ConfigText = "[Logging.Console]\r\nEnabled = false\r\n",
            PreparesFor = "GameAssembly.dll"
        }
    };

    private static string Normalize(string? id) => string.IsNullOrWhiteSpace(id) ? Default : id.Trim().ToLowerInvariant();

    /// <summary>False for a loader that only a newer version of this app can set up.</summary>
    public static bool IsKnown(string? id)
    {
        string wanted = Normalize(id);
        return wanted == None || Known.Any(l => l.Id == wanted);
    }

    /// <summary>The loader a game asks for; null when it needs none.</summary>
    public static LoaderInfo? Find(string? id)
    {
        string wanted = Normalize(id);
        if (wanted == None)
        {
            return null;
        }
        return Known.FirstOrDefault(l => l.Id == wanted)
            ?? throw new InvalidOperationException($"This mod needs the mod loader \"{wanted}\", which this version of the app does not know. Update the app first.");
    }

    public static bool IsInstalled(LoaderInfo loader, string gameFolder) =>
        File.Exists(Path.Combine(gameFolder, loader.Marker));

    /// <summary>The loader's zip on this PC, downloaded first if it is not there yet.</summary>
    public static async Task<string> GetAsync(LoaderInfo loader)
    {
        string folder = Path.Combine(AppInfo.Home, "loaders");
        string file = Path.Combine(folder, loader.FileName);
        if (File.Exists(file) && IsGenuine(loader, await File.ReadAllBytesAsync(file)))
        {
            return file;
        }
        byte[] bytes;
        try
        {
            bytes = await AppInfo.Downloads.GetByteArrayAsync(loader.Url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"The {loader.Name} mod loader could not be downloaded. Check the internet connection and try again.");
        }
        if (!IsGenuine(loader, bytes))
        {
            throw new InvalidOperationException($"The downloaded {loader.Name} mod loader is not the expected file, so it was not used.");
        }
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(file, bytes);
        return file;
    }

    private static bool IsGenuine(LoaderInfo loader, byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(loader.Sha256, StringComparison.OrdinalIgnoreCase);
}
