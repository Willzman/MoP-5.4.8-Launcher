using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MoPLauncher.Addons;
using MoPLauncher.Config;
using MoPLauncher.Feedback;
using MoPLauncher.Music;
using MoPLauncher.Patching;
using MoPLauncher.Update;

namespace MoPLauncher;

public partial class MainWindow : Window
{
    private readonly ConfigStore _store = new();
    private LauncherConfig _config;

    // Set while a newer release is waiting: Play becomes Update.
    private ReleaseInfo? _update;

    // Notes of the release this launcher is, shown when there's nothing to do
    // and the realm news can't be read.
    private string? _currentNotes;

    // The newest entries of the realm news (Markdown), or null until read.
    private string? _realmNews;

    private bool _busy;

    // True when the game folder is missing the server's add-ons and patches
    // (or has older ones): Play becomes Install. _skipClientFiles is "Play
    // without installing", for this run of the launcher only.
    private bool _clientFilesNeeded;
    private bool _skipClientFiles;

    // Plays the login music found in the client. _musicFor is the game folder
    // the current track came from, so a folder change looks again.
    private readonly MediaPlayer _music = new();
    private string? _musicFor;
    private bool _musicLoaded;

    // False until the saved settings are in the controls, so the slider's
    // first events don't overwrite them.
    private bool _ready;

    // Sends bug report screenshots, crash logs and Lua errors to the realm.
    private readonly FeedbackService _feedback = new();

    // The game this launcher is watching, like Steam does: Play says
    // "Running" while it runs, then "Stopped" for a few seconds once it closes.
    private int? _gameProcessId;
    private DateTime _gameStartedAt;
    private bool _gameJustStopped;

    public MainWindow()
    {
        InitializeComponent();

        _config = _store.Load();
        VersionText.Text = $"Version {UpdateService.CurrentVersion}";
        Refresh();
        SetStatus(IsConfigured ? "Ready" : "Setup needed", IsConfigured ? string.Empty : "choose your game folder to start");

        var volume = Math.Clamp(_config.MusicVolume, 0, 1);
        _music.Volume = volume;
        VolumeSlider.Value = Math.Round(volume * 100);
        VolumeText.Text = $"{VolumeSlider.Value:0}%";
        _ready = true;

        _music.MediaEnded += (_, _) =>
        {
            _music.Position = TimeSpan.Zero;
            _music.Play();
        };
        _music.MediaFailed += (_, _) => _musicLoaded = false;
        Closed += (_, _) => _music.Close();

        // The game saves its settings when it closes; pick that up when the
        // player comes back to the launcher.
        Activated += (_, _) =>
        {
            RefreshLastPlayed();
            // And send what a session the launcher wasn't watching left.
            _feedback.WindowActivated(_config);
        };

        // Says what feedback went out, without taking over a busy status.
        _feedback.Sent += what => Dispatcher.BeginInvoke(() =>
        {
            if (!_busy && StatusTitle.Text is "Ready" or "Game started" or "Game closed")
                StatusDetail.Text = $"sent {what} to the realm's developers";
        });

        Loaded += async (_, _) =>
        {
            UpdateService.CleanUpAfterUpdate();
            _ = UpdateMusicAsync(announce: false);
            _ = LoadRealmNewsAsync();
            // A game already running (the launcher was closed and opened
            // again): show it as running and watch it as if it had started it.
            if (FeedbackService.FindRunningGame() is { } runningGame)
            {
                SetStatus("Game started", "it was already running when the launcher opened", 1);
                _feedback.WatchSession(_config, runningGame);
                _ = WatchGameAsync(runningGame, DateTime.Now);
            }
            // Whatever the last session left while the launcher was closed.
            _ = _feedback.RunAsync(_config, sessionOver: _gameProcessId is null, "launcher start");
            await CheckForUpdatesAsync(announce: false);
        };
    }

    private bool IsConfigured =>
        _config.FindClientExecutable() is not null && ServerEndpoint.TryParse(_config.ServerAddress, out _, out _);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Dark title bar to match the rest of the window (Windows 10 20H1+).
        var handle = new WindowInteropHelper(this).Handle;
        var enabled = 1;
        _ = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // ---- What the window shows -------------------------------------------

    private void Refresh()
    {
        RealmText.Text = !string.IsNullOrWhiteSpace(ServerDefaults.RealmName)
            ? $"Patch 5.4.8  ·  {ServerDefaults.RealmName}"
            : string.IsNullOrWhiteSpace(_config.ServerAddress)
                ? "Patch 5.4.8"
                : $"Patch 5.4.8  ·  {_config.ServerAddress.Trim()}";

        SetupList.Children.Clear();
        SkipUpdateRow.Visibility = _update is not null && IsConfigured ? Visibility.Visible : Visibility.Collapsed;

        try
        {
            _clientFilesNeeded = IsConfigured && !_skipClientFiles && ClientFiles.NeedsInstall(_config.ClientLocation);
        }
        catch (Exception)
        {
            _clientFilesNeeded = false;
        }
        SkipClientFilesRow.Visibility = _update is null && _clientFilesNeeded ? Visibility.Visible : Visibility.Collapsed;

        if (_update is not null)
        {
            PanelKicker.Text = "UPDATE AVAILABLE";
            PanelTitle.Text = $"Launcher {_update.Version}";
            PanelBody.Text = NotesToText(_update.Notes, "A new version of the launcher is ready to install.");
            PlayButton.Content = "Update";
        }
        else if (!IsConfigured)
        {
            PanelKicker.Text = "FIRST-TIME SETUP";
            PanelTitle.Text = "Two things before you play";
            PanelBody.Text = "The launcher starts your own Mists of Pandaria 5.4.8 client and points it at the " +
                             "server while it runs. Your game files are never changed.";

            var hasFolder = _config.FindClientExecutable() is not null;
            var hasAddress = ServerEndpoint.TryParse(_config.ServerAddress, out _, out _);
            AddSetupStep("Choose your game folder", hasFolder, current: !hasFolder);
            AddSetupStep("Enter the server address", hasAddress, current: hasFolder && !hasAddress);
            AddSetupStep("Press Play", false, current: false);
            PlayButton.Content = "Set up";
        }
        else if (_clientFilesNeeded)
        {
            var addOns = ClientFiles.AddOnNames.Count > 0 ? string.Join(", ", ClientFiles.AddOnNames) : "the server's files";
            PanelKicker.Text = "ADD-ONS & PATCHES";
            PanelTitle.Text = "The server's add-ons and patches";
            PanelBody.Text = $"Your game folder is missing the add-ons and patches this server uses, or has older ones: {addOns}. " +
                             "Install puts them in the game folder; your own add-ons are not touched. " +
                             "To take them out again, use ··· → Remove server add-ons and patches.";
            // Two lines: the whole phrase doesn't fit the button at its size.
            PlayButton.Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Install", HorizontalAlignment = HorizontalAlignment.Center, LineHeight = 22 },
                    new TextBlock
                    {
                        Text = "add-ons & patches",
                        FontSize = 10.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, -2, 0, 0)
                    }
                }
            };
        }
        else if (_realmNews is not null)
        {
            PanelKicker.Text = "WHAT'S NEW";
            PanelTitle.Text = "Development Realm News";
            PanelBody.Text = NotesToText(_realmNews, string.Empty);
            var allNews = new Button
            {
                Style = (Style)FindResource("LinkButton"),
                Content = "All realm news",
                HorizontalAlignment = HorizontalAlignment.Left
            };
            allNews.Click += (_, _) => OpenWithShell(NewsPageUrl);
            SetupList.Children.Add(allNews);
            PlayButton.Content = "Play";
        }
        else
        {
            PanelKicker.Text = "WHAT'S NEW";
            PanelTitle.Text = $"Launcher {UpdateService.CurrentVersion}";
            PanelBody.Text = NotesToText(_currentNotes,
                "You're on the latest version. When a new one comes out, Play turns into Update and the " +
                "launcher replaces itself. There's nothing to reinstall.");
            PlayButton.Content = "Play";
        }

        // The game's state wins over all of the above while it lasts.
        if (_gameProcessId is not null)
            PlayButton.Content = "Running";
        else if (_gameJustStopped)
            PlayButton.Content = "Stopped";

        PlayButton.IsEnabled = CanPress;
        RefreshLastPlayed();
    }

    // Nothing to press while something runs, or while the game is open.
    private bool CanPress => !_busy && _gameProcessId is null;

    // "Last played: ACCOUNT - REALM" under Play. What was last played comes
    // from what the game itself remembers in Config.wtf, so it is also right
    // after a login typed in the game. Every account and realm seen there is
    // remembered, and once there is more than one of either, that part of
    // the line becomes a drop-down for choosing what Play starts next.
    private void RefreshLastPlayed()
    {
        var folder = _config.ClientLocation;
        var playedAccount = ConfigWtf.Get(folder, "accountName")?.Trim() ?? string.Empty;
        var playedRealm = ConfigWtf.Get(folder, "realmName")?.Trim() ?? string.Empty;

        var learned = _config.FindAccount(playedAccount) is null && _config.RememberAccount(playedAccount) is not null;
        learned |= _config.RememberRealm(playedRealm);
        if (learned)
            SaveQuietly();

        var account = _config.AccountName.Trim().Length > 0 ? _config.AccountName.Trim() : playedAccount;
        if (account.Length == 0)
        {
            LastPlayedRow.Visibility = Visibility.Collapsed;
            return;
        }

        var realm = _config.Realm.Trim().Length > 0 ? _config.Realm.Trim() : playedRealm;
        var same = string.Equals(account, playedAccount, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(realm, playedRealm, StringComparison.OrdinalIgnoreCase);

        // No realm known yet: show the server instead, as plain text.
        if (realm.Length == 0)
            realm = !string.IsNullOrWhiteSpace(ServerDefaults.RealmName)
                ? ServerDefaults.RealmName
                : _config.ServerAddress.Trim();

        LastPlayedLabel.Text = same ? "Last played:" : "Play as:";
        SetPick(AccountPick, account, _config.Accounts.Count > 1, "Choose the account to play");
        SetPick(RealmPick, realm, _config.Realms.Count > 1, "Choose the realm to enter");
        PickSeparator.Visibility = RealmPick.Visibility;
        LastPlayedRow.Visibility = Visibility.Visible;
    }

    private static void SetPick(Button button, string text, bool hasChoice, string toolTip)
    {
        button.Content = hasChoice ? $"{text} ▾" : text;
        button.IsHitTestVisible = hasChoice;
        button.Focusable = hasChoice;
        button.ToolTip = hasChoice ? toolTip : null;
        button.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AccountPick_Click(object sender, RoutedEventArgs e)
    {
        var current = _config.AccountName.Trim().Length > 0
            ? _config.AccountName.Trim()
            : ConfigWtf.Get(_config.ClientLocation, "accountName")?.Trim() ?? string.Empty;

        ShowPicks(AccountPick, _config.Accounts.Select(a => a.Name), current, name => _config.AccountName = name);
    }

    private void RealmPick_Click(object sender, RoutedEventArgs e)
    {
        var current = _config.Realm.Trim().Length > 0
            ? _config.Realm.Trim()
            : ConfigWtf.Get(_config.ClientLocation, "realmName")?.Trim() ?? string.Empty;

        ShowPicks(RealmPick, _config.Realms, current, name => _config.Realm = name);
    }

    private void ShowPicks(Button anchor, IEnumerable<string> names, string current, Action<string> choose)
    {
        PickList.Children.Clear();
        foreach (var name in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var row = new Button { Style = (Style)FindResource("MenuRow"), Content = name };
            if (string.Equals(name, current, StringComparison.OrdinalIgnoreCase))
                row.Foreground = (Brush)FindResource("GoldBrush");

            row.Click += (_, _) =>
            {
                PickPopup.IsOpen = false;
                choose(name);
                SaveQuietly();
                RefreshLastPlayed();
            };
            PickList.Children.Add(row);
        }

        PickPopup.PlacementTarget = anchor;
        PickPopup.IsOpen = true;
    }

    // For choices that aren't worth an error if they can't be remembered.
    private void SaveQuietly()
    {
        try
        {
            _store.Save(_config);
        }
        catch (Exception)
        {
        }
    }

    private void AddSetupStep(string text, bool done, bool current)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
        var brush = done || current ? (Brush)FindResource("TextBrush") : (Brush)FindResource("MutedBrush");

        row.Children.Add(new TextBlock
        {
            Text = done ? "✓" : current ? "▸" : "·",
            Width = 22,
            Foreground = done ? (Brush)FindResource("JadeBrush") : brush
        });
        row.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal
        });
        SetupList.Children.Add(row);
    }

    // Release notes are Markdown; show them as plain text with bullets.
    private static string NotesToText(string? notes, string fallback)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return fallback;

        var text = new StringBuilder();
        foreach (var raw in notes.Replace("\r", string.Empty).Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith('#'))
                line = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                line = "•  " + trimmed[2..];

            text.AppendLine(line.Replace("**", string.Empty).Replace("`", string.Empty));
        }

        return text.ToString().Trim();
    }

    private void SetStatus(string title, string detail = "", double progress = 0)
    {
        StatusTitle.Text = title;
        StatusDetail.Text = detail;
        Progress.Value = progress;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        PlayButton.IsEnabled = CanPress;
    }

    // ---- Play / Update -----------------------------------------------------

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPress)
            return;

        if (_update is not null)
            await InstallUpdateAsync(_update);
        else if (!IsConfigured)
            ShowSettings();
        else if (_clientFilesNeeded)
            await InstallClientFilesAsync();
        else
            await LaunchAsync();
    }

    private async Task InstallClientFilesAsync()
    {
        SetBusy(true);
        SetStatus("Installing add-ons and patches");
        var folder = _config.ClientLocation;
        try
        {
            var changed = await Task.Run(() => ClientFiles.Install(folder));
            SetStatus("Add-ons and patches installed", changed == 1 ? "1 file updated" : $"{changed} files updated", 1);
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't install the add-ons and patches", ex.Message);
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private void SkipClientFiles_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        _skipClientFiles = true;
        Refresh();
        SetStatus("Ready", "the add-ons and patches will be offered again next time");
    }

    private async Task LaunchAsync()
    {
        var exePath = _config.FindClientExecutable();
        if (exePath is null)
        {
            ShowSettings();
            return;
        }

        SetBusy(true);
        PlayButton.Content = "Starting…";
        SetStatus("Starting the game", "finding the server");

        try
        {
            var endpoint = await ServerEndpoint.ResolveAsync(_config.ServerAddress);
            var folder = _config.ClientLocation;
            var clearCache = _config.ClearCacheOnLaunch;
            var redirect = _config.RedirectAllConnections;
            var wideMenus = _config.WideMenus;
            var nameplateYards = _config.NameplateDistance;
            var account = _config.AccountName.Trim();
            var realm = _config.Realm.Trim();
            var password = _config.AutoLogin && account.Length > 0
                ? SavedPassword.Unprotect(_config.FindAccount(account)?.ProtectedPassword)
                : null;

            SetStatus("Starting the game", "patching the client in memory", 0.5);

            var processId = await Task.Run(() =>
            {
                if (clearCache)
                    ClearCache(folder);

                ConfigWtf.Set(folder, "realmlist", endpoint.Realmlist);
                // Keeps the client off the Battle.net login path.
                ConfigWtf.Remove(folder, "realmListbn");
                // The login screen opens with the name filled in and the
                // cursor in the password box, which auto-login relies on.
                if (account.Length > 0)
                    ConfigWtf.Set(folder, "accountName", account);
                // The game enters the realm it remembers by this name.
                if (realm.Length > 0)
                    ConfigWtf.Set(folder, "realmName", realm);

                return ClientLauncher.Launch(exePath, folder, endpoint.Address, endpoint.Port, redirect, wideMenus, nameplateYards);
            });

            // The game has its own music from here on.
            _music.Pause();

            // Bug report screenshots while it runs; crash logs and Lua errors after.
            _feedback.WatchSession(_config, processId);
            _ = WatchGameAsync(processId, DateTime.Now);

            if (password is not null)
            {
                SetStatus("Game started", $"logging in as {account} when the login screen is up", 1);
                _ = AutoLoginAsync(processId, account, password, endpoint.Port);
            }
            else if (_config.AutoLogin)
            {
                SetStatus("Game started", account.Length == 0
                    ? "no account is chosen, so log in from the game"
                    : $"no password is saved for {account}; add it in Settings, or log in from the game", 1);
            }
            else
            {
                SetStatus("Game started", $"connected to {endpoint.Realmlist}", 1);
            }
        }
        catch (Exception ex)
        {
            SetStatus("The game couldn't be started", ex.Message);
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    // Play says "Running" until the game closes, then "Stopped" for a few
    // seconds, and the status line says how long it ran.
    private async Task WatchGameAsync(int processId, DateTime startedAt)
    {
        _gameProcessId = processId;
        _gameStartedAt = startedAt;
        _gameJustStopped = false;
        Refresh();

        while (FeedbackService.IsRunning(processId))
            await Task.Delay(TimeSpan.FromSeconds(2));

        // Another session may have taken over meanwhile.
        if (_gameProcessId != processId)
            return;

        _gameProcessId = null;
        _gameJustStopped = true;
        if (!_busy)
            SetStatus("Game closed", $"played for {Duration(DateTime.Now - _gameStartedAt)}");
        Refresh();

        await Task.Delay(TimeSpan.FromSeconds(4));
        if (_gameJustStopped && _gameProcessId is null)
        {
            _gameJustStopped = false;
            Refresh();
        }
    }

    private static string Duration(TimeSpan time) =>
        time.TotalMinutes < 1 ? "under a minute"
        : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min"
        : $"{(int)time.TotalHours} h {time.Minutes} min";

    // Runs alongside the game; the launcher stays usable meanwhile.
    private async Task AutoLoginAsync(int processId, string account, string password, int loginPort)
    {
        bool loggedIn;
        try
        {
            loggedIn = await AutoLogin.RunAsync(processId, password, loginPort);
        }
        catch (Exception)
        {
            loggedIn = false;
        }

        // Leave the status alone if something else has taken it over since.
        if (_busy || StatusTitle.Text != "Game started")
            return;

        SetStatus("Game started",
            loggedIn ? $"logging in as {account}" : "couldn't log in for you; log in from the game", 1);
    }

    private static void ClearCache(string clientLocation)
    {
        var cachePath = Path.Combine(clientLocation, "Cache");
        if (Directory.Exists(cachePath))
            Directory.Delete(cachePath, recursive: true);
    }

    // ---- Music -------------------------------------------------------------

    // Starts, stops or re-finds the login music to match the settings.
    private async Task UpdateMusicAsync(bool announce)
    {
        MusicButton.Opacity = _config.MusicEnabled ? 1 : 0.45;
        MusicButton.ToolTip = _config.MusicEnabled ? "Music" : "Music (off)";
        MusicToggleRow.Content = _config.MusicEnabled ? "Turn music off" : "Turn music on";

        if (!_config.MusicEnabled)
        {
            _music.Pause();
            return;
        }

        var folder = _config.ClientLocation;
        if (_config.FindClientExecutable() is null)
            return;

        if (!_musicLoaded || !string.Equals(_musicFor, folder, StringComparison.OrdinalIgnoreCase))
        {
            // Reading the game's archives can take a few seconds the first
            // time; after that the track is cached.
            var track = await Task.Run(() => ClientMusic.FindLoginMusic(folder));

            if (!_config.MusicEnabled || !string.Equals(folder, _config.ClientLocation, StringComparison.OrdinalIgnoreCase))
                return; // settings changed while looking

            if (track is null)
            {
                _musicLoaded = false;
                MusicButton.ToolTip = "The login music wasn't found in this game folder";
                if (announce)
                    SetStatus("No login music found", "this game folder's sound archives don't have it");
                return;
            }

            _music.Open(new Uri(track));
            _musicFor = folder;
            _musicLoaded = true;
        }

        _music.Play();
    }

    private void MusicButton_Click(object sender, RoutedEventArgs e) => MusicPopup.IsOpen = !MusicPopup.IsOpen;

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready)
            return;

        _config.MusicVolume = e.NewValue / 100;
        _music.Volume = _config.MusicVolume;
        VolumeText.Text = $"{e.NewValue:0}%";
    }

    private void NameplateSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (NameplateText != null)
            ShowNameplateDistance();
    }

    private void ShowNameplateDistance()
    {
        var yards = (int)Math.Round(NameplateSlider.Value);
        NameplateText.Text = yards == NameplateDistance.DefaultYards ? $"{yards} yards (the game's own)" : $"{yards} yards";
    }

    private async void MusicToggle_Click(object sender, RoutedEventArgs e)
    {
        _config.MusicEnabled = !_config.MusicEnabled;
        await UpdateMusicAsync(announce: true);
    }

    // The volume and on/off choice are saved once, when the popup closes.
    private void MusicPopup_Closed(object? sender, EventArgs e)
    {
        try
        {
            _store.Save(_config);
        }
        catch (Exception)
        {
            // Not being able to remember the choice shouldn't matter here.
        }
    }

    // ---- Realm news --------------------------------------------------------

    private string NewsUrl => string.IsNullOrWhiteSpace(_config.NewsUrl) ? RealmNews.DefaultUrl : _config.NewsUrl.Trim();

    // The page to open for the whole file: GitHub's page for the default
    // file, otherwise the configured address itself.
    private string NewsPageUrl => string.IsNullOrWhiteSpace(_config.NewsUrl) ? RealmNews.DefaultPageUrl : _config.NewsUrl.Trim();

    private async Task LoadRealmNewsAsync()
    {
        try
        {
            var text = await RealmNews.GetAsync(NewsUrl);
            _realmNews = text is null ? null : RealmNews.Newest(text);
        }
        catch (Exception)
        {
            // Offline is fine: the panel keeps the launcher's own notes.
            _realmNews = null;
        }

        if (!_busy && SettingsOverlay.Visibility != Visibility.Visible)
            Refresh();
    }

    // ---- Updates -----------------------------------------------------------

    private async Task CheckForUpdatesAsync(bool announce)
    {
        if (_busy)
            return;

        if (announce)
            SetStatus("Checking for updates");

        try
        {
            var latest = await UpdateService.GetLatestReleaseAsync();

            if (latest is not null && latest.Version > UpdateService.CurrentVersion && latest.DownloadUrl is not null)
            {
                _update = latest;
                SetStatus("Update available", $"version {latest.Version} is ready to install");
            }
            else
            {
                _update = null;
                if (latest is not null && latest.Version == UpdateService.CurrentVersion)
                    _currentNotes = latest.Notes;
                if (announce)
                    SetStatus("You're up to date", $"version {UpdateService.CurrentVersion}");
            }
        }
        catch (Exception ex)
        {
            // Offline is fine: the game doesn't need GitHub.
            if (announce)
                SetStatus("Couldn't check for updates", ex.Message);
        }

        Refresh();
    }

    private async Task InstallUpdateAsync(ReleaseInfo release)
    {
        SetBusy(true);
        PlayButton.Content = "Updating…";
        SetStatus("Downloading the update", $"version {release.Version}");

        try
        {
            var progress = new Progress<double>(value =>
                SetStatus("Downloading the update", $"version {release.Version}  ·  {value:P0}", value));

            await UpdateService.DownloadAndApplyAsync(release, progress);

            SetStatus("Restarting", "the new version is starting", 1);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            SetStatus("The update couldn't be installed", ex.Message);
            SetBusy(false);
            Refresh();
        }
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(announce: true);

    private void SkipUpdate_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        _update = null;
        Refresh();
        SetStatus("Ready", "the update will be offered again next time");
    }

    // ---- Menu and links ------------------------------------------------------

    private void MoreButton_Click(object sender, RoutedEventArgs e) => MorePopup.IsOpen = !MorePopup.IsOpen;

    private void OpenGameFolder_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        OpenFolder(_config.ClientLocation);
    }

    private void OpenAddOnsFolder_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        if (!Directory.Exists(_config.ClientLocation))
        {
            OpenFolder(_config.ClientLocation);
            return;
        }

        var addons = Path.Combine(_config.ClientLocation, "Interface", "AddOns");
        try
        {
            Directory.CreateDirectory(addons);
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't open the AddOns folder", ex.Message);
            return;
        }

        OpenFolder(addons);
    }

    private void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            SetStatus("No game folder yet", "choose it in Settings");
            return;
        }

        OpenWithShell(path);
    }

    private void RemoveClientFiles_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        if (!Directory.Exists(_config.ClientLocation))
        {
            SetStatus("No game folder yet", "choose it in Settings");
            return;
        }

        var answer = MessageBox.Show(this,
            "Remove the add-ons and patches the launcher installed in your game folder?\n\n" +
            "Your own add-ons are not touched. Play then offers to install them again; " +
            "··· → Play without installing starts the game without them.",
            "Remove server add-ons and patches", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;

        try
        {
            var removed = ClientFiles.Uninstall(_config.ClientLocation);
            Refresh();
            SetStatus("Server add-ons and patches removed",
                removed == 1 ? "1 file removed" : $"{removed} files removed");
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't remove them", ex.Message);
        }
    }

    // Moves the game's screenshots to the Recycle Bin, after asking. Not while
    // the game runs, and not the ones still waiting to go with a bug report.
    private void ClearScreenshots_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        var folder = Path.Combine(_config.ClientLocation, "Screenshots");
        if (!Directory.Exists(_config.ClientLocation))
        {
            SetStatus("No game folder yet", "choose it in Settings");
            return;
        }
        if (FeedbackService.IsGameRunning())
        {
            SetStatus("The game is running", "close it first, then clear the screenshots");
            return;
        }

        string[] extensions = [".jpg", ".jpeg", ".png", ".tga"];
        var waiting = _feedback.WaitingScreenshots(_config).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && !waiting.Contains(f.FullName))
                .ToList()
            : [];
        if (files.Count == 0)
        {
            SetStatus("No screenshots to clear", waiting.Count > 0 ? "only ones waiting to go with a bug report" : string.Empty);
            return;
        }

        var megabytes = files.Sum(f => f.Length) / (1024.0 * 1024.0);
        var answer = MessageBox.Show(this,
            $"Move {files.Count} screenshot{(files.Count == 1 ? string.Empty : "s")} ({megabytes:0.#} MB) from the game's Screenshots folder to the Recycle Bin?\n\n" +
            "You can get them back from the Recycle Bin until it's emptied." +
            (waiting.Count > 0 ? $" {waiting.Count} still waiting to go with a bug report {(waiting.Count == 1 ? "is" : "are")} kept." : string.Empty),
            "Clear screenshots", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;

        try
        {
            RecycleBin.Send(files.Select(f => f.FullName));
            SetStatus("Screenshots cleared", $"{files.Count} moved to the Recycle Bin");
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't clear the screenshots", ex.Message);
        }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        if (!Directory.Exists(_config.ClientLocation))
        {
            SetStatus("No game folder yet", "choose it in Settings");
            return;
        }

        try
        {
            ClearCache(_config.ClientLocation);
            SetStatus("Game cache cleared");
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't clear the cache", ex.Message);
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        OpenWithShell(UpdateService.RepositoryUrl);
    }

    private void OpenWithShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't open that", ex.Message);
        }
    }

    // ---- Settings ----------------------------------------------------------

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        ShowSettings();
    }

    private void ShowSettings()
    {
        FolderBox.Text = _config.ClientLocation;
        AddressBox.Text = _config.ServerAddress;
        ArchAuto.IsChecked = _config.Architecture == ClientArchitecture.Auto;
        Arch64.IsChecked = _config.Architecture == ClientArchitecture.X64;
        Arch32.IsChecked = _config.Architecture == ClientArchitecture.X86;
        ClearCacheBox.IsChecked = _config.ClearCacheOnLaunch;
        RedirectBox.IsChecked = _config.RedirectAllConnections;
        WideMenusBox.IsChecked = _config.WideMenus;
        NameplateSlider.Value = Math.Clamp(_config.NameplateDistance, NameplateDistance.MinYards, NameplateDistance.MaxYards);
        ShowNameplateDistance();
        AccountBox.Text = _config.AccountName;
        AutoLoginBox.IsChecked = _config.AutoLogin;
        FeedbackBox.IsChecked = _config.FeedbackUploads;
        FeedbackDumpsBox.IsChecked = _config.FeedbackUploadDumps;
        // The saved password is never put back in the box; blank keeps it.
        AccountPasswordBox.Clear();
        SettingsError.Visibility = Visibility.Collapsed;

        SettingsOverlay.Visibility = Visibility.Visible;
        (string.IsNullOrWhiteSpace(FolderBox.Text) ? FolderBox : AddressBox).Focus();
    }

    private void HideSettings() => SettingsOverlay.Visibility = Visibility.Collapsed;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose your Mists of Pandaria 5.4.8 folder" };
        if (Directory.Exists(FolderBox.Text))
            dialog.InitialDirectory = FolderBox.Text;

        if (dialog.ShowDialog(this) == true)
            FolderBox.Text = dialog.FolderName;
    }

    private void SettingsCancel_Click(object sender, RoutedEventArgs e) => HideSettings();

    private void SettingsSave_Click(object sender, RoutedEventArgs e)
    {
        var candidate = new LauncherConfig
        {
            ClientLocation = FolderBox.Text.Trim().Trim('"'),
            ServerAddress = AddressBox.Text.Trim(),
            Architecture = Arch64.IsChecked == true ? ClientArchitecture.X64
                : Arch32.IsChecked == true ? ClientArchitecture.X86
                : ClientArchitecture.Auto,
            ClearCacheOnLaunch = ClearCacheBox.IsChecked == true,
            RedirectAllConnections = RedirectBox.IsChecked == true,
            WideMenus = WideMenusBox.IsChecked == true,
            NameplateDistance = (int)Math.Round(NameplateSlider.Value),
            AccountName = AccountBox.Text.Trim(),
            AutoLogin = AutoLoginBox.IsChecked == true,
            MusicEnabled = _config.MusicEnabled,
            MusicVolume = _config.MusicVolume,
            FeedbackUploads = FeedbackBox.IsChecked == true,
            FeedbackUploadDumps = FeedbackDumpsBox.IsChecked == true,
            FeedbackUrl = _config.FeedbackUrl,
            FeedbackCertificate = _config.FeedbackCertificate,
            // Copies, so a cancelled or refused save changes nothing.
            Accounts = _config.Accounts
                .Select(a => new SavedAccount { Name = a.Name, ProtectedPassword = a.ProtectedPassword }).ToList(),
            Realm = _config.Realm,
            Realms = [.. _config.Realms]
        };

        // The account in the box is added to the saved ones (or updated) and
        // becomes the one to play. A blank password box keeps what is saved.
        var typedPassword = AccountPasswordBox.Password;
        var chosen = candidate.RememberAccount(candidate.AccountName);
        if (chosen is not null && typedPassword.Length > 0)
            chosen.ProtectedPassword = SavedPassword.Protect(typedPassword);

        // Passwords are only kept while auto-login is on.
        if (!candidate.AutoLogin)
            candidate.Accounts.ForEach(a => a.ProtectedPassword = string.Empty);

        // Realm names belong to the server they were seen on.
        if (!string.Equals(candidate.ServerAddress, _config.ServerAddress, StringComparison.OrdinalIgnoreCase))
        {
            candidate.Realm = string.Empty;
            candidate.Realms.Clear();
        }

        string? problem = null;
        if (!Directory.Exists(candidate.ClientLocation))
            problem = "That game folder doesn't exist.";
        else if (candidate.FindClientExecutable() is null)
            problem = candidate.Architecture switch
            {
                ClientArchitecture.X64 => "There's no Wow-64.exe in that folder. Pick another folder, or choose Automatic.",
                ClientArchitecture.X86 => "There's no Wow.exe in that folder. Pick another folder, or choose Automatic.",
                _ => "There's no Wow.exe or Wow-64.exe in that folder. Pick the folder the game itself is in."
            };
        else if (!ServerEndpoint.TryParse(candidate.ServerAddress, out _, out _))
            problem = "Enter the server's IP or hostname, like 192.168.1.50.";
        else if (candidate.AccountName.Contains('"'))
            problem = "The account name can't contain a quote mark.";
        else if (candidate.AutoLogin && candidate.AccountName.Length == 0)
            problem = "Enter your account name to log in automatically.";
        else if (candidate.AutoLogin && SavedPassword.Unprotect(chosen?.ProtectedPassword) is null)
            problem = "Enter your password to log in automatically.";

        if (problem is null)
        {
            try
            {
                _store.Save(candidate);
            }
            catch (Exception ex)
            {
                problem = $"The settings couldn't be saved: {ex.Message}";
            }
        }

        if (problem is not null)
        {
            SettingsError.Text = problem;
            SettingsError.Visibility = Visibility.Visible;
            return;
        }

        _config = candidate;
        HideSettings();
        Refresh();
        if (_update is null)
            SetStatus("Ready");
        _ = UpdateMusicAsync(announce: false);
    }

    // Removes the account named in the box, and its password, straight away.
    private void ForgetAccount_Click(object sender, RoutedEventArgs e)
    {
        var name = AccountBox.Text.Trim();
        var saved = _config.FindAccount(name);
        if (name.Length == 0 || saved is null)
        {
            SettingsError.Text = name.Length == 0
                ? "Type the name of the account to forget."
                : $"There's no saved account called {name}.";
            SettingsError.Visibility = Visibility.Visible;
            return;
        }

        _config.Accounts.Remove(saved);
        if (string.Equals(_config.AccountName.Trim(), name, StringComparison.OrdinalIgnoreCase))
            _config.AccountName = string.Empty;

        try
        {
            // Otherwise the game's own memory of it would bring it straight back.
            var folder = _config.ClientLocation;
            if (string.Equals(ConfigWtf.Get(folder, "accountName")?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                ConfigWtf.Remove(folder, "accountName");

            _store.Save(_config);
        }
        catch (Exception ex)
        {
            SettingsError.Text = $"The account couldn't be forgotten: {ex.Message}";
            SettingsError.Visibility = Visibility.Visible;
            return;
        }

        AccountBox.Text = _config.AccountName;
        AccountPasswordBox.Clear();
        SettingsError.Visibility = Visibility.Collapsed;
        RefreshLastPlayed();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsOverlay.Visibility == Visibility.Visible)
        {
            HideSettings();
            e.Handled = true;
        }
    }
}
