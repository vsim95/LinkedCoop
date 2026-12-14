using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LinkedCoop.Launcher;

/// <summary>One supported game in the online list.</summary>
public class CatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int SteamAppId { get; set; }
    public string Version { get; set; } = string.Empty;
    /// <summary>Steam build numbers of the game this mod version was tested with.</summary>
    public List<string> TestedBuilds { get; set; } = new();
    /// <summary>The oldest app version that can run this mod.</summary>
    public string MinApp { get; set; } = string.Empty;
    /// <summary>The mod loader this mod version needs; empty = BepInEx 5.</summary>
    public string Loader { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Shares { get; set; } = string.Empty;
}

public class Catalog
{
    public List<CatalogEntry> Games { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static async Task<Catalog> FetchAsync()
    {
        string text = await AppInfo.Http.GetStringAsync(AppInfo.CatalogUrl);
        return JsonSerializer.Deserialize<Catalog>(text, Options) ?? new Catalog();
    }
}

/// <summary>Downloads a game's mod into this PC's mods folder, and removes it again.</summary>
public static class ModStore
{
    public static async Task InstallAsync(CatalogEntry entry)
    {
        if (!Regex.IsMatch(entry.Id, "^[a-z0-9-]+$"))
        {
            throw new InvalidOperationException("The online list has an entry with an unusable name.");
        }
        if (!entry.Url.StartsWith(AppInfo.DownloadPrefix, StringComparison.OrdinalIgnoreCase) || entry.Sha256.Length != 64)
        {
            throw new InvalidOperationException("The online list points somewhere unexpected for this mod, so it was not downloaded.");
        }
        byte[] bytes = await AppInfo.Http.GetByteArrayAsync(entry.Url);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The downloaded mod does not match the online list, so it was not installed. Try again later.");
        }

        Directory.CreateDirectory(AppInfo.ModsFolder);
        string incoming = Path.Combine(AppInfo.ModsFolder, ".incoming-" + entry.Id);
        if (Directory.Exists(incoming))
        {
            Directory.Delete(incoming, recursive: true);
        }
        using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            archive.ExtractToDirectory(incoming);
        }
        if (!File.Exists(Path.Combine(incoming, "game.json")))
        {
            Directory.Delete(incoming, recursive: true);
            throw new InvalidOperationException("The downloaded mod is incomplete.");
        }
        string target = Path.Combine(AppInfo.ModsFolder, entry.Id);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
        Directory.Move(incoming, target);
    }

    /// <summary>Removes the mod only. The linked game folder with its co-op saves stays.</summary>
    public static void Remove(CoopGame game)
    {
        if (Directory.Exists(game.SourceFolder) &&
            Path.GetFullPath(game.SourceFolder).StartsWith(Path.GetFullPath(AppInfo.ModsFolder), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Delete(game.SourceFolder, recursive: true);
        }
    }
}
