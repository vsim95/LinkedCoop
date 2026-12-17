using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace LinkedCoop.Launcher;

public record AppUpdate(Version Version, string Notes, string Url, string Sha256);

/// <summary>Asks GitHub for the newest release of the app and swaps it in.</summary>
public static class Updater
{
    private const string OldSuffix = ".old";

    /// <summary>Null when this is the newest version already.</summary>
    public static async Task<AppUpdate?> CheckAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AppInfo.LatestReleaseUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await AppInfo.Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using JsonDocument release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = release.RootElement;
        Version latest = AppInfo.ParseVersion(root.GetProperty("tag_name").GetString());
        if (latest <= AppInfo.Version)
        {
            return null;
        }
        foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AppInfo.AppPackage)
            {
                continue;
            }
            string url = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
            string digest = asset.TryGetProperty("digest", out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;
            string notes = root.TryGetProperty("body", out JsonElement body) ? body.GetString() ?? string.Empty : string.Empty;
            return new AppUpdate(latest, notes.Trim(), url, digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest[7..] : string.Empty);
        }
        return null;
    }

    /// <summary>
    /// Downloads the new version and puts its files in place of the running ones. Windows lets a running program's
    /// files be renamed, so the old ones are set aside as ".old" and cleaned up at the next start.
    /// </summary>
    public static async Task ApplyAsync(AppUpdate update, string appFolder)
    {
        if (!update.Url.StartsWith(AppInfo.DownloadPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The update points somewhere unexpected, so it was not downloaded.");
        }
        byte[] bytes = await AppInfo.Downloads.GetByteArrayAsync(update.Url);
        if (update.Sha256.Length == 64 &&
            !Convert.ToHexString(SHA256.HashData(bytes)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The downloaded update is damaged. Try again later.");
        }

        string incoming = Path.Combine(Path.GetTempPath(), "LinkedCoop-update-" + Guid.NewGuid().ToString("N"));
        var replaced = new List<(string Target, string Old)>();
        var added = new List<string>();
        try
        {
            using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            {
                archive.ExtractToDirectory(incoming);
            }
            if (!File.Exists(Path.Combine(incoming, "LinkedCoop.exe")))
            {
                throw new InvalidOperationException("The downloaded update is incomplete.");
            }
            foreach (string source in Directory.GetFiles(incoming, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(appFolder, Path.GetRelativePath(incoming, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    string old = target + OldSuffix;
                    File.Delete(old);
                    File.Move(target, old);
                    replaced.Add((target, old));
                }
                else
                {
                    added.Add(target);
                }
                File.Copy(source, target);
            }
        }
        catch
        {
            // Put everything back, so a failed update leaves the version that was working.
            foreach (string file in added)
            {
                TryDelete(file);
            }
            foreach ((string target, string old) in replaced)
            {
                TryDelete(target);
                if (File.Exists(old) && !File.Exists(target))
                {
                    File.Move(old, target);
                }
            }
            throw;
        }
        finally
        {
            if (Directory.Exists(incoming))
            {
                Directory.Delete(incoming, recursive: true);
            }
        }
    }

    public static void Restart(string appFolder)
    {
        Process.Start(new ProcessStartInfo(Path.Combine(appFolder, "LinkedCoop.exe")) { WorkingDirectory = appFolder, UseShellExecute = false });
        Application.Exit();
    }

    /// <summary>Removes what the last update set aside.</summary>
    public static void CleanUp(string appFolder)
    {
        try
        {
            foreach (string old in Directory.GetFiles(appFolder, "*" + OldSuffix, SearchOption.AllDirectories))
            {
                TryDelete(old);
            }
#pragma warning disable IL3000 // An empty location is exactly how a one-file app is recognised here.
            if (string.IsNullOrEmpty(typeof(Updater).Assembly.Location))
#pragma warning restore IL3000
            {
                // The app is one file now; these belonged to versions up to 1.0.1, which came as several.
                foreach (string legacy in new[] { "LinkedCoop.dll", "LinkedCoop.deps.json", "LinkedCoop.runtimeconfig.json" })
                {
                    TryDelete(Path.Combine(appFolder, legacy));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
