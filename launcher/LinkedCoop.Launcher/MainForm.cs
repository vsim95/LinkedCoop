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
    public bool NewerModNeedsNewerApp => Online != null && AppInfo.ParseVersion(Online.MinApp) > AppInfo.Version;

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
    private static readonly Color Back = Color.FromArgb(24, 26, 31);
    private static readonly Color Panel = Color.FromArgb(34, 37, 44);
    private static readonly Color TextColor = Color.FromArgb(232, 234, 238);
    private static readonly Color Muted = Color.FromArgb(140, 146, 158);
    private static readonly Color Accent = Color.FromArgb(76, 175, 110);
    private static readonly Color Second = Color.FromArgb(66, 120, 200);
    private static readonly Color Warning = Color.FromArgb(230, 170, 70);
    private static readonly Color Off = Color.FromArgb(60, 64, 72);

    private static readonly string[] ControlValues = { "kbm", "pad1", "pad2", "pad3", "pad4" };

    private readonly ListView list = new();
    private readonly Label details = new();
    private readonly CheckBox muteMusic = new();
    private readonly ComboBox monitor1 = new();
    private readonly ComboBox monitor2 = new();
    private readonly ComboBox controls1 = new();
    private readonly ComboBox controls2 = new();
    private readonly Button launch = new();
    private readonly Button modButton = new();
    private readonly Label status = new();
    private readonly LinkLabel updateLink = new();
    private readonly LinkLabel removeLink = new();

    private readonly string appFolder = AppContext.BaseDirectory;
    private readonly Settings settings = Settings.Load();
    private readonly TextBox search = new();
    /// <summary>Every known game, and the ones the search box currently lets through.</summary>
    private List<GameRow> all = new();
    private List<GameRow> rows = new();
    private Catalog? catalog;
    private AppUpdate? update;
    private bool isBusy;

    public MainForm()
    {
        Text = AppInfo.Name;
        ClientSize = new Size(780, 640);
        MinimumSize = new Size(700, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10f);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
        }

        var title = new Label
        {
            Text = "Pick a game to play together on this PC",
            Font = new Font("Segoe UI Semibold", 14f),
            AutoSize = true,
            Location = new Point(18, 14)
        };

        search.PlaceholderText = "Search games";
        search.BorderStyle = BorderStyle.FixedSingle;
        search.BackColor = Panel;
        search.ForeColor = TextColor;
        search.Size = new Size(220, 26);
        search.Location = new Point(542, 16);
        search.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        search.TextChanged += (_, _) => ShowFiltered();

        list.View = View.Details;
        list.FullRowSelect = true;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.BorderStyle = BorderStyle.None;
        list.BackColor = Panel;
        list.ForeColor = TextColor;
        list.Location = new Point(18, 52);
        list.Size = new Size(744, 250);
        list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        list.Columns.Add("Game", 400);
        list.Columns.Add("Status", 330);
        list.SelectedIndexChanged += (_, _) => UpdateSelection();
        list.DoubleClick += async (_, _) => await LaunchSelected();

        details.Location = new Point(18, 310);
        details.Size = new Size(744, 46);
        details.ForeColor = Muted;
        details.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        var options = new Panel
        {
            Location = new Point(18, 362),
            Size = new Size(744, 136),
            BackColor = Panel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        var screenHead = new Label { Text = "Screen", AutoSize = true, ForeColor = Muted, Location = new Point(96, 8) };
        var controlsHead = new Label { Text = "Controls", AutoSize = true, ForeColor = Muted, Location = new Point(296, 8) };
        var p1 = new Label { Text = "Player 1", AutoSize = true, Location = new Point(14, 36) };
        var p2 = new Label { Text = "Player 2", AutoSize = true, Location = new Point(14, 72) };
        SetUpBox(monitor1, new Point(96, 32), 180);
        SetUpBox(monitor2, new Point(96, 68), 180);
        SetUpBox(controls1, new Point(296, 32), 250);
        SetUpBox(controls2, new Point(296, 68), 250);
        FillMonitors(monitor1, settings.Player1Screen);
        FillMonitors(monitor2, settings.Player2Screen);
        string second = settings.Player2Controls.Length > 0 ? settings.Player2Controls : "pad" + Math.Max(1, Pads.FirstConnected());
        FillControls(controls1, settings.Player1Controls);
        FillControls(controls2, second);
        controls1.DropDown += (_, _) => FillControls(controls1, ControlValues[Math.Max(0, controls1.SelectedIndex)]);
        controls2.DropDown += (_, _) => FillControls(controls2, ControlValues[Math.Max(0, controls2.SelectedIndex)]);
        muteMusic.Text = "Mute music on player 2's copy (both play the same music)";
        muteMusic.AutoSize = true;
        muteMusic.Checked = settings.MutePlayer2Music;
        muteMusic.Location = new Point(14, 104);
        options.Controls.AddRange(new Control[] { screenHead, controlsHead, p1, p2, monitor1, monitor2, controls1, controls2, muteMusic });

        status.Location = new Point(18, 510);
        status.Size = new Size(400, 62);
        status.ForeColor = Muted;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        SetUpButton(modButton, "Install mod", Second, new Point(430, 518), 150);
        modButton.Click += async (_, _) => await InstallSelected();
        SetUpButton(launch, "Start co-op", Accent, new Point(592, 518), 170);
        launch.Click += async (_, _) => await LaunchSelected();

        var version = new Label
        {
            Text = $"{AppInfo.Name} {AppInfo.VersionText}",
            AutoSize = true,
            ForeColor = Muted,
            Location = new Point(18, 606),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };
        SetUpLink(updateLink, "Check for updates", new Point(150, 606), AnchorStyles.Left);
        updateLink.Click += async (_, _) => await CheckForUpdate(isAsked: true);
        SetUpLink(removeLink, "Remove mod", new Point(430, 606), AnchorStyles.Right);
        removeLink.Click += (_, _) => RemoveSelected();
        var logsLink = new LinkLabel();
        SetUpLink(logsLink, "Open logs", new Point(540, 606), AnchorStyles.Right);
        logsLink.Click += (_, _) => OpenLogs();
        var projectLink = new LinkLabel();
        SetUpLink(projectLink, "Project page", new Point(630, 606), AnchorStyles.Right);
        projectLink.Click += (_, _) => Process.Start(new ProcessStartInfo(AppInfo.ProjectPage) { UseShellExecute = true });

        Controls.AddRange(new Control[] { title, search, list, details, options, status, modButton, launch, version, updateLink, removeLink, logsLink, projectLink });
        ActiveControl = list;
        ShowGames();
        Shown += async (_, _) => await LoadOnline();
        FormClosing += (_, _) => SaveSettings();
    }

    // ---- Building blocks ----

    private void SetUpBox(ComboBox box, Point location, int width)
    {
        box.DropDownStyle = ComboBoxStyle.DropDownList;
        box.FlatStyle = FlatStyle.Flat;
        box.BackColor = Back;
        box.ForeColor = TextColor;
        box.Location = location;
        box.Width = width;
    }

    private static void SetUpButton(Button button, string text, Color color, Point location, int width)
    {
        button.Text = text;
        button.Font = new Font("Segoe UI Semibold", 11f);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = color;
        button.ForeColor = Color.White;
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

    private static void FillMonitors(ComboBox box, int wanted)
    {
        // Same order the game mod uses: the main screen first, then left to right.
        var screens = Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ToList();
        for (int i = 0; i < screens.Count; i++)
        {
            box.Items.Add($"{i + 1}: {screens[i].Bounds.Width}x{screens[i].Bounds.Height}{(screens[i].Primary ? " (main)" : "")}");
        }
        box.SelectedIndex = Math.Clamp(wanted - 1, 0, box.Items.Count - 1);
    }

    private static void FillControls(ComboBox box, string wanted)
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
                GameState.Ready => TextColor,
                GameState.GameUpdated or GameState.ModUpdateAvailable => Warning,
                _ => Muted
            };
            list.Items.Add(new ListViewItem(new[] { row.Name, row.StateText }) { ForeColor = color });
        }
        if (list.Items.Count > 0)
        {
            int index = Math.Max(0, rows.FindIndex(r => r.Id == selectedId));
            list.Items[index].Selected = true;
        }
        UpdateSelection();
    }

    private GameRow? Selected => list.SelectedIndices.Count == 0 ? null : rows[list.SelectedIndices[0]];

    private void UpdateSelection()
    {
        GameRow? row = Selected;
        bool canStart = !isBusy && row is { Mod: not null, Install: not null };
        launch.Enabled = canStart;
        launch.BackColor = canStart ? Accent : Off;

        bool canInstall = !isBusy && row?.Online != null && (row.Mod == null || row.HasNewerMod) && !row.NewerModNeedsNewerApp;
        modButton.Text = row?.Mod == null ? "Install mod" : "Update mod";
        modButton.Visible = row != null && (row.Mod == null || row.HasNewerMod);
        modButton.Enabled = canInstall;
        modButton.BackColor = canInstall ? Second : Off;
        removeLink.Visible = row?.Mod != null;

        details.Text = row?.Details ?? (all.Count == 0 ? "No games are listed yet. The list of supported games comes from the internet." : rows.Count == 0 ? "No supported game matches that search." : string.Empty);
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
        if (monitor1.SelectedIndex == monitor2.SelectedIndex && monitor1.Items.Count > 1)
        {
            status.Text = "Pick a different screen for each player.";
            return;
        }
        string first = ControlValues[Math.Max(0, controls1.SelectedIndex)];
        string second = ControlValues[Math.Max(0, controls2.SelectedIndex)];
        if (first == second)
        {
            status.Text = first == "kbm"
                ? "Only one player can use the keyboard and mouse. Give the other player a controller."
                : "Both players are set to the same controller. Give each player their own.";
            return;
        }
        foreach (string choice in new[] { first, second })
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
                $"Steam has updated {row.Name} since this mod was tested, and an updated mod is pending.\n\nCo-op may not work properly until then. Start anyway?",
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
            Player2Monitor = monitor2.SelectedIndex + 1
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
