using System.Security.Cryptography;

namespace LinkedCoop.Launcher;

/// <summary>
/// BepInEx is the open-source mod loader that lets a game load the co-op mod. It is not shipped with this app:
/// the first time it is needed it is downloaded from the BepInEx project's own release page and kept for later.
/// </summary>
public static class ModLoader
{
    private const string FileName = "BepInEx_win_x64_5.4.23.6.zip";
    private const string Url = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/" + FileName;
    /// <summary>Only this exact file is accepted.</summary>
    private const string Sha256 = "6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755";

    public static async Task<string> GetAsync()
    {
        string folder = Path.Combine(AppInfo.Home, "loaders");
        string file = Path.Combine(folder, FileName);
        if (File.Exists(file) && IsGenuine(await File.ReadAllBytesAsync(file)))
        {
            return file;
        }
        byte[] bytes;
        try
        {
            bytes = await AppInfo.Http.GetByteArrayAsync(Url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException("The BepInEx mod loader could not be downloaded. Check the internet connection and try again.");
        }
        if (!IsGenuine(bytes))
        {
            throw new InvalidOperationException("The downloaded BepInEx mod loader is not the expected file, so it was not used.");
        }
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(file, bytes);
        return file;
    }

    private static bool IsGenuine(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
}
