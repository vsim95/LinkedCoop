using System.Diagnostics;

namespace LinkedCoop.Launcher;

public enum GameState
{
    Ready,
    ModNotInstalled,
    ModUpdateAvailable,
    GameUpdated,
    GameNotInstalled
}

/// <summary>One line of the game list: what is known about a supported game on this PC and online.</summary>
public class GameRow
{
    public string Id = string.Empty;
    public string Name = string.Empty;
    public CoopGame? Mod;
    public CatalogEntry? Online;
    public SteamGame? Install;

    public bool HasNewerMod => Mod != null && Online != null && AppInfo.ParseVersion(Online.Version) > AppInfo.ParseVersion(Mod.Version);
    public bool NewerModNeedsNewerApp => Online != null &&
        (AppInfo.ParseVersion(Online.MinApp) > AppInfo.Version || !ModLoader.IsKnown(Online.Loader));

    /// <summary>True when Steam has updated the game past every version this mod is known to work with.</summary>
    public bool IsGameNewerThanMod
    {
        get
        {
            if (Mod == null || Install == null || Install.BuildId.Length == 0)
            {
                return false;
            }
            var tested = new List<string>(Mod.TestedBuilds);
            if (Online != null && AppInfo.ParseVersion(Online.Version) == AppInfo.ParseVersion(Mod.Version))
            {
                tested.AddRange(Online.TestedBuilds); // The same mod, confirmed online to work with a newer game version.
            }
            return tested.Count > 0 && !tested.Contains(Install.BuildId);
        }
    }

    public GameState State =>
        Install == null ? GameState.GameNotInstalled :
        Mod == null ? GameState.ModNotInstalled :
        HasNewerMod ? GameState.ModUpdateAvailable :
        IsGameNewerThanMod ? GameState.GameUpdated :
        GameState.Ready;

    public string StateText => State switch
    {
        GameState.Ready => "Ready",
        GameState.ModNotInstalled => "Mod not installed",
        GameState.ModUpdateAvailable => "Mod update available",
        GameState.GameUpdated => "Game was updated - mod update pending",
        _ => Mod == null ? "Game not installed in Steam" : "Mod installed, game not in Steam"
    };

    public string Details => State switch
    {
        GameState.Ready => Mod!.Shares,
        GameState.ModNotInstalled => (Online?.Shares ?? string.Empty) + " Press \"Install mod\" to download it.",
        GameState.ModUpdateAvailable => NewerModNeedsNewerApp
            ? $"A newer mod ({Online!.Version}) is out, but it needs a newer version of this app. Update the app first."
            : $"A newer mod is out ({Mod!.Version} -> {Online!.Version}). Press \"Update mod\" to get it.",
        GameState.GameUpdated => "Steam has updated this game since the mod was tested. An updated mod is pending; until then co-op may not work properly.",
        _ => "Install this game in Steam to play it in co-op."
    };

    public static List<GameRow> Find(Catalog? catalog)
    {
        List<SteamGame> installed = Steam.FindGames();
        var rows = new List<GameRow>();
        foreach (CoopGame mod in CoopGame.LoadAll(AppInfo.ModsFolder))
        {
            rows.Add(new GameRow { Id = mod.Id, Name = mod.Name, Mod = mod, Install = installed.FirstOrDefault(g => g.AppId == mod.SteamAppId) });
        }
        foreach (CatalogEntry entry in catalog?.Games ?? new List<CatalogEntry>())
        {
            GameRow? row = rows.FirstOrDefault(r => r.Id == entry.Id);
            if (row == null)
            {
                row = new GameRow { Id = entry.Id, Name = entry.Name, Install = installed.FirstOrDefault(g => g.AppId == entry.SteamAppId) };
                rows.Add(row);
            }
            row.Online = entry;
        }
        // Games that can be played right now come first.
        return rows.OrderBy(r => r.Install == null).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public class MainForm : Form
{
    private static readonly Color Back = Look.Back;
    private static readonly Color Panel = Look.Surface;
    private static readonly Color TextColor = Look.Text;
    private static readonly Color Muted = Look.Muted;
    private static readonly Color Accent = Look.Accent;
    private static readonly Color Second = Look.Neutral;
    private static readonly Color Warning = Look.Warning;
    private static readonly Color Off = Look.Off;

    private static readonly string[] ControlValues = { "kbm", "pad1", "pad2", "pad3", "pad4" };
    private static readonly int[] FrameRateValues = { 0, 60, 30 };
    private static readonly string[] GraphicsValues = { "game", "medium", "low" };
    private static readonly string[] ModeValues = { PlayMode.Coop, PlayMode.CoopWithMods, PlayMode.SoloWithMods };

    private readonly GameList list = new();
    private readonly Label details = new();
    private readonly Tick muteMusic = new();
    private readonly DarkCombo monitor1 = new();
    private readonly DarkCombo monitor2 = new();
    private readonly DarkCombo controls1 = new();
    private readonly DarkCombo controls2 = new();
    private readonly DarkCombo frameRate = new();
    private readonly DarkCombo graphics = new();
    private readonly DarkCombo mode = new();
    private readonly RoundButton launch = new();
    private readonly RoundButton modButton = new();
    private readonly Label status = new();
    private readonly LinkLabel updateLink = new();
    private readonly LinkLabel removeLink = new();

    private readonly string appFolder = AppContext.BaseDirectory;
    private readonly Settings settings = Settings.Load();
    private readonly SearchField searchField = new();
    private TextBox search => searchField.Box;
    /// <summary>Every known game, and the ones the search box currently lets through.</summary>
    private List<GameRow> all = new();
    private List<GameRow> rows = new();
    private Catalog? catalog;
    private AppUpdate? update;
    private bool isBusy;

    public MainForm()
    {
        Text = AppInfo.Name;
        ClientSize = new Size(840, 724);
        MinimumSize = new Size(856, 660);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = TextColor;
        Font = Look.Font(10f);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
        }

        const int Edge = 24;
        const int Wide = 792;
        const AnchorStyles Top = AnchorStyles.Top, Bottom = AnchorStyles.Bottom, Left = AnchorStyles.Left, Right = AnchorStyles.Right;

        var title = new Label
        {
            Text = AppInfo.Name,
            Font = Look.Font(17f, strong: true, heading: true),
            AutoSize = true,
            Location = new Point(Edge - 3, 16)
        };
        var subtitle = new Label
        {
            Text = "Pick a game to play together on this PC",
            ForeColor = Muted,
            AutoSize = true,
            Location = new Point(Edge - 1, 52)
        };

        search.PlaceholderText = "Search games";
        search.Font = Font;
        searchField.Size = new Size(240, 36);
        searchField.Location = new Point(Edge + Wide - 240, 28);
        searchField.Anchor = Top | Right;
        search.TextChanged += (_, _) => ShowFiltered();

        var listCard = new Card
        {
            Location = new Point(Edge, 90),
            Size = new Size(Wide, 252),
            Anchor = Top | Bottom | Left | Right
        };
        list.ItemHeight = 46;
        list.Location = new Point(6, 6);
        list.Size = new Size(Wide - 12, 240);
        list.Anchor = Top | Bottom | Left | Right;
        list.SelectedIndexChanged += (_, _) =>
        {
            list.Invalidate();
            UpdateSelection();
        };
        list.DoubleClick += async (_, _) => await LaunchSelected();
        listCard.Controls.Add(list);

        details.Location = new Point(Edge + 2, 352);
        details.Size = new Size(Wide - 4, 42);
        details.ForeColor = Muted;
        details.Anchor = Bottom | Left | Right;

        var options = new Card
        {
            Location = new Point(Edge, 400),
            Size = new Size(Wide, 194),
            Anchor = Bottom | Left | Right
        };
        var screenHead = Heading("SCREEN", new Point(98, 18));
        var controlsHead = Heading("CONTROLS", new Point(294, 18));
        var bothHead = Heading("BOTH COPIES", new Point(586, 18));
        var p1 = new Label { Text = "Player 1", AutoSize = true, Location = new Point(18, 48) };
        var p2 = new Label { Text = "Player 2", AutoSize = true, Location = new Point(18, 88) };
        SetUpBox(monitor1, new Point(96, 42), 184);
        SetUpBox(monitor2, new Point(96, 82), 184);
        SetUpBox(controls1, new Point(292, 42), 280);
        SetUpBox(controls2, new Point(292, 82), 280);
        FillMonitors(monitor1, settings.Player1Screen);
        FillMonitors(monitor2, settings.Player2Screen);
        string second = settings.Player2Controls.Length > 0 ? settings.Player2Controls : "pad" + Math.Max(1, Pads.FirstConnected());
        FillControls(controls1, settings.Player1Controls);
        FillControls(controls2, second);
        controls1.DropDown += (_, _) => FillControls(controls1, ControlValues[Math.Max(0, controls1.SelectedIndex)]);
        controls2.DropDown += (_, _) => FillControls(controls2, ControlValues[Math.Max(0, controls2.SelectedIndex)]);
        SetUpBox(frameRate, new Point(584, 42), 190);
        SetUpBox(graphics, new Point(584, 82), 190);
        frameRate.Items.AddRange(new object[] { "No frame rate cap", "Cap at 60 fps", "Cap at 30 fps" });
        frameRate.SelectedIndex = Math.Max(0, Array.IndexOf(FrameRateValues, settings.FrameRateCap));
        graphics.Items.AddRange(new object[] { "Game's own graphics", "Medium graphics", "Low graphics" });
        graphics.SelectedIndex = Math.Max(0, Array.IndexOf(GraphicsValues, settings.Graphics));
        var divider = new Divider { Location = new Point(18, 130), Width = Wide - 36, Anchor = Top | Left | Right };
        var modeLabel = new Label { Text = "Play as", AutoSize = true, Location = new Point(18, 152) };
        SetUpBox(mode, new Point(96, 146), 184);
        mode.Items.AddRange(new object[] { "Co-op", "Co-op with mods", "Single player with mods" });
        mode.SelectedIndex = Math.Max(0, Array.IndexOf(ModeValues, settings.PlayMode));
        mode.SelectedIndexChanged += (_, _) => UpdateSelection();
        muteMusic.Text = "Mute music on player 2's copy (both play the same music)";
        muteMusic.AutoSize = true;
        muteMusic.Checked = settings.MutePlayer2Music;
        muteMusic.Location = new Point(294, 149);
        options.Controls.AddRange(new Control[] { screenHead, controlsHead, p1, p2, monitor1, monitor2, controls1, controls2, bothHead, frameRate, graphics, divider, muteMusic, modeLabel, mode });

        status.Location = new Point(Edge + 2, 606);
        status.Size = new Size(420, 58);
        status.ForeColor = Muted;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Anchor = Bottom | Left | Right;

        SetUpButton(modButton, "Install mod", Second, new Point(Edge + Wide - 180 - 12 - 150, 614), 150);
        modButton.Click += async (_, _) => await InstallSelected();
        SetUpButton(launch, "Start co-op", Accent, new Point(Edge + Wide - 180, 614), 180);
        launch.Ink = Look.AccentInk;
        launch.Click += async (_, _) => await LaunchSelected();

        var footFont = Look.Font(9f);
        var version = new Label
        {
            Text = $"{AppInfo.Name} {AppInfo.VersionText}",
            Font = footFont,
            AutoSize = true,
            ForeColor = Look.Faint,
            Location = new Point(Edge + 2, 688),
            Anchor = Bottom | Left
        };
        SetUpLink(updateLink, "Check for updates", new Point(Edge + 120, 688), Left);
        updateLink.Click += async (_, _) => await CheckForUpdate(isAsked: true);
        SetUpLink(removeLink, "Remove mod", new Point(Edge + Wide - 268, 688), Right);
        removeLink.Click += (_, _) => RemoveSelected();
        var logsLink = new LinkLabel();
        SetUpLink(logsLink, "Open logs", new Point(Edge + Wide - 166, 688), Right);
        logsLink.Click += (_, _) => OpenLogs();
        var projectLink = new LinkLabel();
        SetUpLink(projectLink, "Project page", new Point(Edge + Wide - 84, 688), Right);
        projectLink.Click += (_, _) => Process.Start(new ProcessStartInfo(AppInfo.ProjectPage) { UseShellExecute = true });
        foreach (LinkLabel link in new[] { updateLink, removeLink, logsLink, projectLink })
        {
            link.Font = footFont;
        }

        Controls.AddRange(new Control[] { title, subtitle, searchField, listCard, details, options, status, modButton, launch, version, updateLink, removeLink, logsLink, projectLink });
        ActiveControl = list;
        ShowGames();
        Shown += async (_, _) => await LoadOnline();
        FormClosing += (_, _) => SaveSettings();
    }

    // ---- Building blocks ----

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.DarkTitleBar(Handle);
    }

    private static Label Heading(string text, Point location)
    {
        return new Label { Text = text, Font = Look.Font(8f, strong: true), ForeColor = Look.Faint, AutoSize = true, Location = location };
    }

    private static void SetUpBox(DarkCombo box, Point location, int width)
    {
        box.ItemHeight = 26;
        box.Location = location;
        box.Width = width;
    }

    private static void SetUpButton(RoundButton button, string text, Color color, Point location, int width)
    {
        button.Text = text;
        button.Font = Look.Font(10.5f, strong: true);
        button.BackColor = color;
        button.Size = new Size(width, 44);
        button.Location = location;
        button.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
    }

    private static void SetUpLink(LinkLabel link, string text, Point location, AnchorStyles side)
    {
        link.Text = text;
        link.AutoSize = true;
        link.LinkColor = Muted;
        link.ActiveLinkColor = TextColor;
        link.VisitedLinkColor = Muted;
        link.LinkBehavior = LinkBehavior.HoverUnderline;
        link.Location = location;
        link.Anchor = AnchorStyles.Bottom | side;
    }

    private static void FillMonitors(DarkCombo box, int wanted)
    {
        // Same order the game mod uses: the main screen first, then left to right.
        var screens = Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ToList();
        for (int i = 0; i < screens.Count; i++)
        {
            box.Items.Add($"{i + 1}: {screens[i].Bounds.Width}x{screens[i].Bounds.Height}{(screens[i].Primary ? " (main)" : "")}");
        }
        box.SelectedIndex = Math.Clamp(wanted - 1, 0, box.Items.Count - 1);
    }

    private static void FillControls(DarkCombo box, string wanted)
    {
        box.Items.Clear();
        box.Items.Add("Keyboard and mouse");
        for (int number = 1; number <= 4; number++)
        {
            box.Items.Add($"Controller {number}{(Pads.IsConnected(number) ? " (connected)" : " (not connected)")}");
        }
        box.SelectedIndex = Math.Max(0, Array.IndexOf(ControlValues, wanted));
    }

    private void SaveSettings()
    {
        settings.Player1Screen = monitor1.SelectedIndex + 1;
        settings.Player2Screen = monitor2.SelectedIndex + 1;
        settings.Player1Controls = ControlValues[Math.Max(0, controls1.SelectedIndex)];
        settings.Player2Controls = ControlValues[Math.Max(0, controls2.SelectedIndex)];
        settings.MutePlayer2Music = muteMusic.Checked;
        settings.FrameRateCap = FrameRateValues[Math.Max(0, frameRate.SelectedIndex)];
        settings.Graphics = GraphicsValues[Math.Max(0, graphics.SelectedIndex)];
        settings.PlayMode = CurrentMode;
        settings.Save();
    }

    // ---- The game list ----

    private void ShowGames()
    {
        all = GameRow.Find(catalog);
        ShowFiltered();
    }

    private void ShowFiltered()
    {
        string? selectedId = Selected?.Id;
        string wanted = search.Text.Trim();
        rows = all.Where(r => wanted.Length == 0 || r.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Items.Clear();
        foreach (GameRow row in rows)
        {
            Color color = row.State switch
            {
                GameState.Ready => Accent,
                GameState.GameUpdated or GameState.ModUpdateAvailable => Warning,
                _ => Muted
            };
            list.Items.Add(new GameLine(row.Name, row.StateText, color));
        }
        if (list.Items.Count > 0)
        {
            list.SelectedIndex = Math.Max(0, rows.FindIndex(r => r.Id == selectedId));
        }
        UpdateSelection();
    }

    private GameRow? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < rows.Count ? rows[list.SelectedIndex] : null;

    private string CurrentMode => ModeValues[Math.Max(0, mode.SelectedIndex)];

    private void UpdateSelection()
    {
        GameRow? row = Selected;
        string playMode = CurrentMode;
        bool isSolo = PlayMode.IsSolo(playMode);
        // The "with mods" ways of playing need the game to have extra mods besides the co-op one.
        bool lacksMods = PlayMode.UsesExtraMods(playMode) && row?.Mod is { HasExtraMods: false };
        bool canStart = !isBusy && row is { Mod: not null, Install: not null } && !lacksMods;
        launch.Text = isSolo ? "Start game" : "Start co-op";
        launch.Enabled = canStart;
        launch.BackColor = canStart ? Accent : Off;
        // Screens, controls and the lighter-copy choices are carried out by the co-op mod, which single player leaves out.
        foreach (Control box in new Control[] { monitor1, monitor2, controls1, controls2, frameRate, graphics, muteMusic })
        {
            box.Enabled = !isSolo;
        }

        bool canInstall = !isBusy && row?.Online != null && (row.Mod == null || row.HasNewerMod) && !row.NewerModNeedsNewerApp;
        modButton.Text = row?.Mod == null ? "Install mod" : "Update mod";
        modButton.Visible = row != null && (row.Mod == null || row.HasNewerMod);
        modButton.Enabled = canInstall;
        modButton.BackColor = canInstall ? Second : Off;
        removeLink.Visible = row?.Mod != null;

        details.Text = lacksMods && row!.Install != null
            ? $"There are no extra mods for {row.Name} yet, so it can only be started as plain co-op. Set \"Play as\" to \"Co-op\"."
            : row?.Details ?? (all.Count == 0 ? "No games are listed yet. The list of supported games comes from the internet." : rows.Count == 0 ? "No supported game matches that search." : string.Empty);
    }

    private void SetBusy(bool busy)
    {
        isBusy = busy;
        UpdateSelection();
    }

    // ---- Online: the list of supported games, and app updates ----

    private async Task LoadOnline()
    {
        Updater.CleanUp(appFolder);
        try
        {
            catalog = await Catalog.FetchAsync();
            ShowGames();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            status.Text = "The online list of supported games could not be reached. Showing the mods already on this PC.";
        }
        if (settings.CheckForUpdates)
        {
            await CheckForUpdate(isAsked: false);
        }
    }

    private async Task CheckForUpdate(bool isAsked)
    {
        if (isBusy)
        {
            return;
        }
        try
        {
            update ??= await Updater.CheckAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            if (isAsked)
            {
                status.Text = "Could not check for updates right now.";
            }
            return;
        }
        if (update == null)
        {
            if (isAsked)
            {
                status.Text = "This is the newest version.";
            }
            return;
        }
        string newVersion = update.Version.ToString(3);
        updateLink.Text = $"Update to {newVersion}";
        updateLink.LinkColor = Warning;
        if (!isAsked && settings.SkippedVersion == newVersion)
        {
            return;
        }
        string notes = update.Notes.Length > 600 ? update.Notes[..600] + "..." : update.Notes;
        DialogResult answer = MessageBox.Show(this,
            $"{AppInfo.Name} {newVersion} is available (you have {AppInfo.VersionText}).\n\n{notes}\n\nUpdate now? The app restarts by itself.",
            "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer != DialogResult.Yes)
        {
            settings.SkippedVersion = newVersion; // Not asked again at start for this version; the link stays.
            return;
        }
        SetBusy(true);
        status.Text = "Downloading the update...";
        try
        {
            await Updater.ApplyAsync(update, appFolder);
            SaveSettings();
            Updater.Restart(appFolder);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            status.Text = "The update did not work: " + ex.Message;
            SetBusy(false);
        }
    }

    private async Task InstallSelected()
    {
        GameRow? row = Selected;
        if (row?.Online == null || isBusy)
        {
            return;
        }
        if (row.Mod != null && CoopLauncher.IsRunning(row.Mod))
        {
            status.Text = $"Close {row.Name} before updating its mod.";
            return;
        }
        SetBusy(true);
        status.Text = $"Downloading the mod for {row.Name}...";
        try
        {
            await ModStore.InstallAsync(row.Online);
            status.Text = $"The mod for {row.Name} is installed.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            status.Text = ex.Message;
        }
        isBusy = false;
        ShowGames();
    }

    private void RemoveSelected()
    {
        GameRow? row = Selected;
        if (row?.Mod == null || isBusy)
        {
            return;
        }
        DialogResult answer = MessageBox.Show(this,
            $"Remove the co-op mod for {row.Name}?\n\nYour co-op saves are kept, and the game itself is not touched.",
            "Remove mod", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
        {
            return;
        }
        try
        {
            ModStore.Remove(row.Mod);
            status.Text = $"The mod for {row.Name} was removed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = ex.Message;
        }
        ShowGames();
    }

    private void OpenLogs()
    {
        GameRow? row = Selected;
        string logs = row?.Mod == null ? AppInfo.Home : Path.Combine(AppInfo.Home, row.Mod.LinkedFolder, "coop-logs");
        if (!Directory.Exists(logs))
        {
            logs = AppInfo.Home;
        }
        Directory.CreateDirectory(logs);
        Process.Start(new ProcessStartInfo(logs) { UseShellExecute = true });
    }

    // ---- Starting a game ----

    private async Task LaunchSelected()
    {
        GameRow? row = Selected;
        if (row?.Mod == null || row.Install == null || !launch.Enabled)
        {
            return;
        }
        string playMode = CurrentMode;
        bool isSolo = PlayMode.IsSolo(playMode);
        if (!isSolo && monitor1.SelectedIndex == monitor2.SelectedIndex && monitor1.Items.Count > 1)
        {
            status.Text = "Pick a different screen for each player.";
            return;
        }
        string first = ControlValues[Math.Max(0, controls1.SelectedIndex)];
        string second = ControlValues[Math.Max(0, controls2.SelectedIndex)];
        if (!isSolo && first == second)
        {
            status.Text = first == "kbm"
                ? "Only one player can use the keyboard and mouse. Give the other player a controller."
                : "Both players are set to the same controller. Give each player their own.";
            return;
        }
        foreach (string choice in isSolo ? Array.Empty<string>() : new[] { first, second })
        {
            if (choice != "kbm" && !Pads.IsConnected(int.Parse(choice[3..])))
            {
                status.Text = $"Controller {choice[3..]} is not connected. Plug it in, or pick another one.";
                return;
            }
        }
        if (row.State == GameState.GameUpdated)
        {
            DialogResult answer = MessageBox.Show(this,
                $"Steam has updated {row.Name} since this mod was tested, and an updated mod is pending.\n\nIt may not work properly until then. Start anyway?",
                "Game was updated", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
            {
                return;
            }
        }
        var options = new LaunchOptions
        {
            Player1Controls = first,
            Player2Controls = second,
            Player2Music = muteMusic.Checked ? 0 : 1,
            Player1Monitor = monitor1.SelectedIndex + 1,
            Player2Monitor = monitor2.SelectedIndex + 1,
            FrameRateCap = FrameRateValues[Math.Max(0, frameRate.SelectedIndex)],
            Graphics = GraphicsValues[Math.Max(0, graphics.SelectedIndex)],
            Mode = playMode
        };
        SaveSettings();
        SetBusy(true);
        try
        {
            await CoopLauncher.LaunchAsync(row.Mod, row.Install, options, appFolder, text => status.Text = text);
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }
}
