using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private bool launchBusy;
    private readonly List<Button> launcherButtons = [];
    private Guid? selectedLauncherId;
    private Guid? bundledLagerId;
    private GameLaunchProfile? SelectedGameVersion => store.Settings.GameVersions.FirstOrDefault(p => p.Id == selectedLauncherId);

    private GameLaunchProfile? LauncherFrom(object sender)
    {
        if (sender is FrameworkElement { Tag: GameLaunchProfile profile })
        {
            selectedLauncherId = profile.Id;
            return store.Settings.GameVersions.FirstOrDefault(p => p.Id == profile.Id);
        }
        return SelectedGameVersion;
    }

    private void RegisterBundledLager()
    {
        try
        {
            var profile = SixEdit.Infrastructure.BundledLager.Find(ApplicationHome, store.Settings.GameVersions);
            if (profile is null) return;
            if (!store.Settings.GameVersions.Any(existing => existing.Id == profile.Id))
            {
                if (store.Settings.GameVersions.Length >= 32)
                {
                    LaunchNotice.Text = "Remove a launcher to add the bundled Lager installation (32 launcher limit).";
                    return;
                }
                store.Save(store.Settings with { GameVersions = store.Settings.GameVersions.Prepend(profile).ToArray() });
            }
            bundledLagerId = profile.Id;
        }
        catch (Exception ex) { LaunchNotice.Text = "Lager could not be added automatically. " + ex.Message; }
    }

    private void RefreshGameVersions(Guid? selected = null)
    {
        selected ??= SelectedGameVersion?.Id;
        selectedLauncherId = store.Settings.GameVersions.FirstOrDefault(p => p.Id == selected)?.Id
            ?? store.Settings.GameVersions.FirstOrDefault()?.Id;
        LauncherPanels.Children.Clear();
        launcherButtons.Clear();
        foreach (var profile in store.Settings.GameVersions.OrderByDescending(profile => profile.Id == bundledLagerId))
        {
            var content = new Grid { ColumnSpacing = 16 };
            content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var launch = new Button { Content = new SymbolIcon(Symbol.Play), Tag = profile, Style = (Style)LaunchPage.Resources["LauncherIconButtonStyle"] };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(launch, "Launch " + profile.Name);
            ToolTipService.SetToolTip(launch, "Launch " + profile.Name);
            // Compensate for the font's line spacing so the visible text aligns with the icon centers.
            var name = new TextBlock { Text = profile.Name, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 2) };
            Grid.SetColumn(name, 1);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var saves = CreateLauncherAction(profile, Symbol.Save, "Saves");
            var mods = CreateLauncherAction(profile, Symbol.AllApps, "Mods");
            var configure = CreateLauncherAction(profile, Symbol.Setting, "Configure");
            var remove = CreateLauncherAction(profile, Symbol.Delete, "Remove");
            actions.Children.Add(saves); actions.Children.Add(mods); actions.Children.Add(configure); actions.Children.Add(remove);
            Grid.SetColumn(actions, 2);
            launch.Click += LaunchConfiguredGame;
            saves.Click += OpenGameSaves;
            mods.Click += OpenGameMods;
            configure.Click += ConfigureGameVersion;
            remove.Click += RemoveLauncher;
            launcherButtons.AddRange([launch, saves, mods, configure, remove]);
            content.Children.Add(launch); content.Children.Add(name); content.Children.Add(actions);
            var card = new Border { Style = (Style)LaunchPage.Resources["LauncherCardStyle"], Child = content };
            LauncherPanels.Children.Add(card);
        }
        LauncherPanels.Visibility = LauncherPanels.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshModsLaunchers();
        UpdateLaunchControls();
    }

    private Button CreateLauncherAction(GameLaunchProfile profile, Symbol symbol, string action)
    {
        var button = new Button { Content = new SymbolIcon(symbol), Tag = profile, Style = (Style)LaunchPage.Resources["LauncherIconButtonStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, action + " for " + profile.Name);
        ToolTipService.SetToolTip(button, action);
        return button;
    }

    private void UpdateLaunchControls()
    {
        AddLauncherButton.IsEnabled = !launchBusy && discovery is null && store.Settings.GameVersions.Length < 32;
        foreach (var button in launcherButtons) button.IsEnabled = !launchBusy && discovery is null;
        var last = store.Settings.GameVersions.FirstOrDefault(profile => profile.Id == store.Settings.LastLauncherId);
        LastLauncherName.Text = last?.Name ?? "Run a launcher from Launchers to get started";
        QuickPlayButton.Tag = last;
        QuickPlayButton.IsEnabled = last is not null && !launchBusy && discovery is null;
        string label = last is null ? "Play last launcher" : "Play " + last.Name;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(QuickPlayButton, label);
        ToolTipService.SetToolTip(QuickPlayButton, label);
    }

    private async Task<string?> PickLaunchFile()
    {
        var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose a game executable, batch file or shortcut" };
        foreach (string extension in new[] { ".exe", ".bat", ".cmd", ".lnk" }) picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void AddLauncher(object sender, RoutedEventArgs args) => await ConfigureVersion(null);

    private async void OpenGameMods(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LauncherFrom(sender) is not { } profile) return;
        refreshingModsLaunchers = true;
        try { ModsLaunchers.SelectedItem = profile; }
        finally { refreshingModsLaunchers = false; }
        if (Equals(Shell.SelectedItem, ModsNav)) await LoadModsLauncher();
        else Shell.SelectedItem = ModsNav;
    }

    private async void OpenGameSaves(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LauncherFrom(sender) is not { } profile) return;
        using var current = new CancellationTokenSource();
        discovery = current;
        launchBusy = true;
        UpdateLaunchControls();
        ChangeButton.IsEnabled = ModsNav.IsEnabled = false;
        LaunchNotice.Text = "Looking for saves…";
        try
        {
            string? folder = SixEdit.Infrastructure.LauncherFolders.Saves(profile);
            if (folder is null)
            {
                var picker = new FolderPicker(AppWindow.Id) { Title = "Choose this launcher's save folder" };
                folder = (await picker.PickSingleFolderAsync())?.Path;
                if (folder is null) { LaunchNotice.Text = ""; return; }
            }
            if (!await LoadPcSaves(folder, current.Token)) { LaunchNotice.Text = ""; return; }
            LaunchNotice.Text = Notice.Text = "";
            Shell.SelectedItem = SavesNav;
        }
        catch (OperationCanceledException) { LaunchNotice.Text = "Save search cancelled."; }
        catch (Exception ex) { LaunchNotice.Text = "The launcher's saves could not be opened. " + ex.Message; }
        finally
        {
            discovery = null;
            launchBusy = false;
            ChangeButton.IsEnabled = ModsNav.IsEnabled = true;
            UpdateLaunchControls();
            UpdateXboxButton();
            UpdateReview();
        }
    }

    private async void ConfigureGameVersion(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LauncherFrom(sender) is not { } profile) return;
        if (profile.Id == bundledLagerId)
        {
            try
            {
                string folder = Path.Combine(ApplicationHome, "lager");
                var start = GameLaunch.Prepare(profile with
                {
                    Executable = Path.Combine(folder, "configure.exe"),
                    WorkingDirectory = folder,
                    Arguments = ""
                });
                using var process = System.Diagnostics.Process.Start(start);
                if (process is null) throw new IOException("Windows could not start Lager configuration.");
                LaunchNotice.Text = "";
            }
            catch (Exception ex) { LaunchNotice.Text = "Lager configuration could not be opened. " + ex.Message; }
            return;
        }
        await ConfigureVersion(profile);
    }

    private async Task ConfigureVersion(GameLaunchProfile? existing)
    {
        if (launchBusy || discovery is not null) return;
        launchBusy = true; UpdateLaunchControls(); LaunchNotice.Text = "";
        try
        {
            string? file = existing?.Executable ?? await PickLaunchFile();
            if (file is null) return;
            var name = new TextBox { Header = "Name", Text = existing?.Name ?? Path.GetFileNameWithoutExtension(file), MaxLength = 100 };
            var executable = new TextBox { Header = "File to run", Text = file, TextWrapping = TextWrapping.Wrap };
            var working = new TextBox { Header = "Folder", Text = existing?.WorkingDirectory ?? Path.GetDirectoryName(file)!, TextWrapping = TextWrapping.Wrap };
            var arguments = new TextBox { Header = "Arguments (optional)", Text = existing?.Arguments ?? "", MaxLength = 8192 };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var browseFile = new Button { Content = "Browse file" };
            var browseFolder = new Button { Content = "Browse folder" };
            browseFile.Click += async (_, _) =>
            {
                try
                {
                    string? path = await PickLaunchFile();
                    if (path is null) return;
                    if (working.Text == Path.GetDirectoryName(executable.Text)) working.Text = Path.GetDirectoryName(path)!;
                    executable.Text = path; error.Text = "";
                }
                catch (Exception ex) { error.Text = ex.Message; }
            };
            browseFolder.Click += async (_, _) =>
            {
                try
                {
                    var folder = await new FolderPicker(AppWindow.Id) { Title = "Choose the game's working folder" }.PickSingleFolderAsync();
                    if (folder is not null) { working.Text = folder.Path; error.Text = ""; }
                }
                catch (Exception ex) { error.Text = ex.Message; }
            };
            var panel = new StackPanel { Spacing = 12, MinWidth = 260 };
            foreach (var control in new UIElement[] { name, executable, browseFile, working, browseFolder, arguments, error }) panel.Children.Add(control);
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme,
                Title = existing is null ? "Add launcher" : "Configure game version",
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
            };
            Guid identity = existing?.Id ?? Guid.NewGuid();
            dialog.PrimaryButtonClick += (_, click) =>
            {
                try
                {
                    var profile = new GameLaunchProfile(identity, name.Text.Trim(), executable.Text.Trim(), working.Text.Trim(), arguments.Text, existing?.ModsDirectory ?? "", existing?.ViseDirectory ?? "");
                    var profiles = existing is null ? store.Settings.GameVersions.Append(profile).ToArray()
                        : store.Settings.GameVersions.Select(p => p.Id == identity ? profile : p).ToArray();
                    GameLaunch.Validate(profiles);
                    GameLaunch.Prepare(profile);
                    store.Save(store.Settings with { GameVersions = profiles });
                }
                catch (Exception ex) { click.Cancel = true; error.Text = ex.Message; }
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                RefreshGameVersions(identity);
                LaunchNotice.Text = "Game version saved.";
            }
        }
        catch (Exception ex) { LaunchNotice.Text = "The game version could not be configured. " + ex.Message; }
        finally { launchBusy = false; UpdateLaunchControls(); }
    }

    private async void RemoveLauncher(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LauncherFrom(sender) is not { } profile) return;
        launchBusy = true;
        UpdateLaunchControls();
        try { await RemoveGameVersion(profile); }
        finally { launchBusy = false; UpdateLaunchControls(); }
    }

    private async Task RemoveGameVersion(GameLaunchProfile profile)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = $"Remove {profile.Name}?",
                Content = "This will not delete any files",
                PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            store.Save(store.Settings with
            {
                GameVersions = store.Settings.GameVersions.Where(p => p.Id != profile.Id).ToArray(),
                LastLauncherId = store.Settings.LastLauncherId == profile.Id ? null : store.Settings.LastLauncherId
            });
            RefreshGameVersions(); LaunchNotice.Text = "";
        }
        catch (Exception ex) { LaunchNotice.Text = "The game version could not be removed. " + ex.Message; }
    }

    private async void LaunchConfiguredGame(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LauncherFrom(sender) is not { } profile) return;
        launchBusy = true;
        UpdateLaunchControls();
        try
        {

            var start = GameLaunch.Prepare(profile);
            SixEdit.Infrastructure.LaunchedGameSession? game = null;
            try { game = new(profile, SixEdit.Infrastructure.LaunchedGameSession.Snapshot()); }
            catch (Exception) { /* Optional presence must never prevent launching. */ }
            System.Diagnostics.Process? process;
            try { process = System.Diagnostics.Process.Start(start); }
            catch { game?.Dispose(); throw; }
            if (game is not null)
            {
                game.Attach(process);
                _ = TrackLaunchedGame(game);
            }
            else process?.Dispose();
            LaunchNotice.Text = PlayNotice.Text = "";
            try { store.Save(store.Settings with { LastLauncherId = profile.Id }); }
            catch (Exception ex) { LaunchNotice.Text = PlayNotice.Text = "Launcher opened, but the last launcher could not be remembered. " + ex.Message; }
        }
        catch (Exception ex) { LaunchNotice.Text = PlayNotice.Text = "The game could not be launched. " + ex.Message; }
        finally { launchBusy = false; UpdateLaunchControls(); }
    }
}
