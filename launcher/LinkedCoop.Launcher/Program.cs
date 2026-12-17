namespace LinkedCoop.Launcher;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "--picture")
        {
            // A picture of the window without showing it, for checking the layout.
            ApplicationConfiguration.Initialize();
            using var form = new MainForm { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
            form.Show();
            Application.DoEvents();
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
            picture.Save(args[1]);
            return 0;
        }
        if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal))
        {
            return RunWithoutWindow(args).GetAwaiter().GetResult();
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }

    /// <summary>
    /// Checks that work without opening a window; what they find is written to the file named last.
    ///   --list file          what the game list would show
    ///   --install id file    download and install one game's mod
    ///   --prepare id file    get an installed game's linked folder ready without starting it
    ///   --update-app file    look for a newer app version and switch to it
    /// </summary>
    private static async Task<int> RunWithoutWindow(string[] args)
    {
        string output = args[^1];
        var lines = new List<string> { $"{AppInfo.Name} {AppInfo.VersionText}" };
        int result = 0;
        try
        {
            switch (args[0])
            {
                case "--list":
                    Catalog? catalog = null;
                    try
                    {
                        catalog = await Catalog.FetchAsync();
                    }
                    catch (HttpRequestException ex)
                    {
                        lines.Add("online list not reached: " + ex.Message);
                    }
                    lines.AddRange(GameRow.Find(catalog).Select(row =>
                        $"{row.StateText,-40} {row.Name}  mod {row.Mod?.Version ?? "-"}  online {row.Online?.Version ?? "-"}  game build {row.Install?.BuildId ?? "-"}"));
                    break;
                case "--install":
                    CatalogEntry entry = (await Catalog.FetchAsync()).Games.First(g => g.Id == args[1]);
                    await ModStore.InstallAsync(entry);
                    lines.Add($"installed {entry.Id} {entry.Version}");
                    break;
                case "--prepare":
                    CoopGame game = CoopGame.LoadAll(AppInfo.ModsFolder).First(g => g.Id == args[1]);
                    GameRow found = GameRow.Find(null).First(row => row.Mod?.Id == game.Id);
                    string folder = await CoopLauncher.PrepareAsync(game, game.GetGameFolder(found.Install!), PlayMode.Coop, lines.Add);
                    lines.Add($"ready in {folder}");
                    break;
                case "--update-app":
                    AppUpdate? update = await Updater.CheckAsync();
                    if (update == null)
                    {
                        lines.Add("already the newest version");
                        break;
                    }
                    await Updater.ApplyAsync(update, AppContext.BaseDirectory);
                    lines.Add($"updated to {update.Version.ToString(3)}");
                    break;
                default:
                    lines.Add("unknown option " + args[0]);
                    result = 2;
                    break;
            }
        }
        catch (Exception ex)
        {
            lines.Add("FAILED: " + ex.Message);
            result = 1;
        }
        File.WriteAllLines(output, lines);
        return result;
    }
}
