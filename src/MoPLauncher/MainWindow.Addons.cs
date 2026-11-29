using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoPLauncher.Addons;

namespace MoPLauncher;

// The Add-ons window: the server's own add-ons (always there, ticked and
// locked) and the optional ones from their GitHub repositories, each with a
// tick box: ticked is installed. See Addons\AddonManager.cs.
public partial class MainWindow
{
    private IReadOnlyList<AddonEntry> _addons = AddonManager.BuiltIn;
    private IReadOnlyList<AddonStatus> _addonStatus = [];
    private bool _addonsBusy;

    private void OpenAddons_Click(object sender, RoutedEventArgs e)
    {
        MorePopup.IsOpen = false;
        if (!Directory.Exists(_config.ClientLocation))
        {
            SetStatus("No game folder yet", "choose it in Settings");
            return;
        }

        AddonsNote.Text = string.Empty;
        AddonsOverlay.Visibility = Visibility.Visible;
        BuildAddonRows();
        _ = RefreshAddonsAsync(announce: true);
    }

    private void HideAddons() => AddonsOverlay.Visibility = Visibility.Collapsed;

    private void AddonsClose_Click(object sender, RoutedEventArgs e) => HideAddons();

    private async void AddonsCheck_Click(object sender, RoutedEventArgs e) => await RefreshAddonsAsync(announce: true);

    private async void AddonsUpdateAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var status in _addonStatus.Where(s => s.UpdateAvailable).ToList())
            await InstallAddonAsync(status.Addon, updating: true);
    }

    // Reads the list and every add-on's versions. At start-up (announce
    // false) it only tells the status line when an installed add-on has an
    // update waiting.
    private async Task RefreshAddonsAsync(bool announce)
    {
        var folder = _config.ClientLocation;
        if (_addonsBusy || !Directory.Exists(folder))
            return;

        if (announce)
            AddonsNote.Text = "Checking for updates…";

        try
        {
            _addons = await AddonManager.GetCatalogueAsync();
            _addonStatus = await AddonManager.GetStatusAsync(folder, _addons);
        }
        catch (Exception ex)
        {
            if (announce)
                AddonsNote.Text = $"Couldn't check: {ex.Message}";
            return;
        }

        var updates = _addonStatus.Where(s => s.UpdateAvailable).Select(s => s.Addon.Name).ToList();
        if (announce)
        {
            AddonsNote.Text = _addonStatus.Any(s => s.Latest is null)
                ? "Some add-ons couldn't be checked; GitHub may be out of reach."
                : updates.Count > 0 ? $"Update available: {string.Join(", ", updates)}." : "Everything is up to date.";
        }
        else if (updates.Count > 0 && !_busy && StatusTitle.Text == "Ready")
        {
            SetStatus("Ready", $"add-on update available: {string.Join(", ", updates)} (open Add-ons)");
        }

        if (AddonsOverlay.Visibility == Visibility.Visible)
            BuildAddonRows();
    }

    private void BuildAddonRows()
    {
        AddonList.Children.Clear();

        // The server's own, installed with the launcher's "Install add-ons &
        // patches": listed so the player sees them, never unticked.
        foreach (var name in ClientFiles.AddOnNames)
        {
            var required = ClientFiles.RequiredAddOns.Any(r => r.TrimStart('!').Equals(name, StringComparison.OrdinalIgnoreCase));
            AddonList.Children.Add(AddonRow(name,
                !required ? "Comes with the launcher."
                : name.Equals("SoloQueue", StringComparison.OrdinalIgnoreCase)
                    ? "Required by the realm: queue for dungeons on your own."
                    : "Required by the realm: catches errors and sends your bug reports.",
                _clientFilesNeeded ? "Press Install on the main window" : required ? "Required · installed" : "Installed",
                isChecked: true, canToggle: false, onToggle: null, action: null, onAction: null));
        }

        foreach (var addon in _addons)
        {
            var status = _addonStatus.FirstOrDefault(s => s.Addon == addon)
                         ?? new AddonStatus(addon, AddonManager.InstalledVersion(_config.ClientLocation, addon), null);
            var text = !status.IsInstalled
                ? status.Latest is null ? "Not installed" : $"Not installed · version {status.Latest}"
                : status.UpdateAvailable
                    ? $"Installed {status.Installed} · {status.Latest} available"
                    : $"Installed · version {status.Installed}";

            AddonList.Children.Add(AddonRow(addon.Name, addon.Description, text,
                isChecked: status.IsInstalled, canToggle: !_addonsBusy,
                onToggle: ticked => _ = ticked ? InstallAddonAsync(addon, updating: false) : RemoveAddonAsync(addon),
                action: status.UpdateAvailable ? "Update" : null,
                onAction: () => _ = InstallAddonAsync(addon, updating: true)));
        }

        AddonsUpdateAll.Visibility = _addonStatus.Count(s => s.UpdateAvailable) > 1 ? Visibility.Visible : Visibility.Collapsed;
        AddonsUpdateAll.IsEnabled = !_addonsBusy;
    }

    private UIElement AddonRow(string name, string description, string status, bool isChecked, bool canToggle,
        Action<bool>? onToggle, string? action, Action? onAction)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new CheckBox
        {
            IsChecked = isChecked,
            IsEnabled = canToggle,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 12, 0),
            ToolTip = canToggle ? (isChecked ? "Untick to remove it" : "Tick to install it") : null
        };
        if (onToggle is not null)
            box.Click += (_, _) => onToggle(box.IsChecked == true);
        grid.Children.Add(box);

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold });
        if (description.Length > 0)
            text.Children.Add(new TextBlock { Text = description, Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 2, 0, 0) });
        text.Children.Add(new TextBlock
        {
            Text = status,
            FontSize = 12.5,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = (Brush)FindResource(action is not null ? "GoldBrush" : "JadeBrush")
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (action is not null && onAction is not null)
        {
            var button = new Button
            {
                Content = action,
                Style = (Style)FindResource("GhostButton"),
                Height = 34,
                Width = 92,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsEnabled = !_addonsBusy
            };
            button.Click += (_, _) => onAction();
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }

        return grid;
    }

    private async Task InstallAddonAsync(AddonEntry addon, bool updating)
    {
        if (_addonsBusy)
            return;

        var folder = _config.ClientLocation;
        _addonsBusy = true;
        BuildAddonRows();
        AddonsNote.Text = $"Downloading {addon.Name}…";

        try
        {
            var progress = new Progress<double>(value => AddonsNote.Text = $"Downloading {addon.Name}…  {value:P0}");
            await AddonManager.InstallAsync(folder, addon, progress);
            var version = AddonManager.InstalledVersion(folder, addon);
            AddonsNote.Text = $"{addon.Name} {version} {(updating ? "updated" : "installed")}." + (_gameProcessId is not null
                ? (updating ? " Type /reload in the game to use it." : " Restart the game to use it.")
                : string.Empty);
            if (StatusDetail.Text.StartsWith("add-on update available", StringComparison.Ordinal))
                StatusDetail.Text = string.Empty;
        }
        catch (Exception ex)
        {
            AddonsNote.Text = $"{addon.Name} couldn't be {(updating ? "updated" : "installed")}: {ex.Message}";
        }

        _addonsBusy = false;
        await RefreshAddonsAsync(announce: false);
        BuildAddonRows();
    }

    private async Task RemoveAddonAsync(AddonEntry addon)
    {
        if (_addonsBusy)
            return;

        var folders = AddonManager.InstalledFolders(_config.ClientLocation, addon);
        var answer = folders.Count == 0 ? MessageBoxResult.Cancel : MessageBox.Show(this,
            $"Remove {addon.Name} from your game folder?\n\nIts folder goes to the Recycle Bin. Its saved settings are kept, " +
            "so it is as you left it if you install it again.",
            $"Remove {addon.Name}", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (answer == MessageBoxResult.OK)
        {
            try
            {
                await Task.Run(() => RecycleBin.Send(folders));
                AddonsNote.Text = $"{addon.Name} removed." + (_gameProcessId is not null ? " The game drops it at its next start." : string.Empty);
            }
            catch (Exception ex)
            {
                AddonsNote.Text = $"{addon.Name} couldn't be removed: {ex.Message}";
            }
        }

        await RefreshAddonsAsync(announce: false);
        BuildAddonRows();
    }
}
