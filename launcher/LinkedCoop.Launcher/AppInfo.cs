using System.Net.Http.Headers;

namespace LinkedCoop.Launcher;

/// <summary>Where this app lives on GitHub and on this PC.</summary>
public static class AppInfo
{
    public const string Name = "LinkedCoop";
    public const string Repo = "vsim95/LinkedCoop";
    public const string ProjectPage = "https://github.com/" + Repo;
    public const string CatalogUrl = "https://raw.githubusercontent.com/" + Repo + "/main/catalog.json";
    public const string LatestReleaseUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
    /// <summary>Downloads are only ever taken from the project's own GitHub pages.</summary>
    public const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    public const string AppPackage = "LinkedCoop-win-x64.zip";

    public static Version Version => Normalize(typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0));
    public static string VersionText => Version.ToString(3);

    /// <summary>Mods, settings and the linked game folders. LINKEDCOOP_HOME moves it, for testing a fresh setup.</summary>
    public static string Home
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("LINKEDCOOP_HOME");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "LinkedCoop")
                : custom;
        }
    }

    public static string ModsFolder => Path.Combine(Home, "mods");
    public static string SettingsFile => Path.Combine(Home, "settings.json");

    public static readonly HttpClient Http = CreateHttp(TimeSpan.FromSeconds(60));
    /// <summary>For the big files (a mod loader, the app itself), which a slow connection needs longer for.</summary>
    public static readonly HttpClient Downloads = CreateHttp(TimeSpan.FromMinutes(15));

    private static HttpClient CreateHttp(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(Name, "1.0"));
        return http;
    }

    public static Version ParseVersion(string? text)
    {
        return System.Version.TryParse((text ?? string.Empty).Trim().TrimStart('v', 'V'), out Version? version)
            ? Normalize(version)
            : new Version(0, 0, 0);
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
