using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private bool launchBusy;

    private void RefreshGameVersions(Guid? selected = null)
    {
        selected ??= (LaunchVersions.SelectedItem as GameLaunchProfile)?.Id;
        LaunchVersions.ItemsSource = store.Settings.GameVersions;
        LaunchVersions.SelectedItem = store.Settings.GameVersions.FirstOrDefault(p => p.Id == selected)
            ?? store.Settings.GameVersions.FirstOrDefault();
        LaunchEmpty.Visibility = store.Settings.GameVersions.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchVersions.Visibility = LaunchPath.Visibility = store.Settings.GameVersions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateLaunchControls();
    }

    private void UpdateLaunchControls()
    {
        bool selected = LaunchVersions.SelectedItem is GameLaunchProfile;
        LaunchVersions.IsEnabled = !launchBusy;
        LaunchGameButton.IsEnabled = ConfigureGameButton.IsEnabled = RemoveGameButton.IsEnabled = selected && !launchBusy;
        AddGameButton.IsEnabled = !launchBusy && store.Settings.GameVersions.Length < 32;
        LaunchPath.Text = (LaunchVersions.SelectedItem as GameLaunchProfile)?.Executable ?? "";
    }

    private void SelectGameVersion(object sender, SelectionChangedEventArgs args)
    {
        if (LaunchGameButton is null) return;
        LaunchNotice.Text = "";
        UpdateLaunchControls();
    }

    private async Task<string?> PickLaunchFile()
    {
        var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose a game executable, batch file or shortcut" };
        foreach (string extension in new[] { ".exe", ".bat", ".cmd", ".lnk" }) picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void AddGameVersion(object sender, RoutedEventArgs args) => await ConfigureVersion(null);
    private async void ConfigureGameVersion(object sender, RoutedEventArgs args)
    {
        if (LaunchVersions.SelectedItem is GameLaunchProfile profile) await ConfigureVersion(profile);
    }

    private async Task ConfigureVersion(GameLaunchProfile? existing)
    {
        if (launchBusy || discovery is not null) return;
        launchBusy = true; UpdateLaunchControls(); LaunchNotice.Text = "";
        try
        {
            string? file = existing?.Executable ?? await PickLaunchFile();
            if (file is null) return;
            var name = new TextBox { Header = "Version name", Text = existing?.Name ?? Path.GetFileNameWithoutExtension(file), MaxLength = 100 };
            var executable = new TextBox { Header = "Launch file", Text = file, TextWrapping = TextWrapping.Wrap };
            var working = new TextBox { Header = "Working folder", Text = existing?.WorkingDirectory ?? Path.GetDirectoryName(file)!, TextWrapping = TextWrapping.Wrap };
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
                Title = existing is null ? "Add game version" : "Configure game version",
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
            };
            Guid identity = existing?.Id ?? Guid.NewGuid();
            dialog.PrimaryButtonClick += (_, click) =>
            {
                try
                {
                    var profile = new GameLaunchProfile(identity, name.Text.Trim(), executable.Text.Trim(), working.Text.Trim(), arguments.Text);
                    var profiles = existing is null ? store.Settings.GameVersions.Append(profile).ToArray()
                        : store.Settings.GameVersions.Select(p => p.Id == identity ? profile : p).ToArray();
                    GameLaunch.Validate(profiles);
                    GameLaunch.Prepare(profile);
                    store.Save(store.Settings with { GameVersions = profiles });
                }
                catch (Exception ex) { click.Cancel = true; error.Text = ex.Message; }
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                RefreshGameVersions(identity);
                LaunchNotice.Text = "Game version saved.";
            }
        }
        catch (Exception ex) { LaunchNotice.Text = "The game version could not be configured. " + ex.Message; }
        finally { launchBusy = false; UpdateLaunchControls(); }
    }

    private async void RemoveGameVersion(object sender, RoutedEventArgs args)
    {
        if (launchBusy || LaunchVersions.SelectedItem is not GameLaunchProfile profile) return;
        launchBusy = true; UpdateLaunchControls();
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = $"Removing {profile.Name}",
                Content = "This will not deleted any game files.",
                PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            store.Save(store.Settings with { GameVersions = store.Settings.GameVersions.Where(p => p.Id != profile.Id).ToArray() });
            RefreshGameVersions(); LaunchNotice.Text = "";
        }
        catch (Exception ex) { LaunchNotice.Text = "The game version could not be removed. " + ex.Message; }
        finally { launchBusy = false; UpdateLaunchControls(); }
    }

    private void LaunchConfiguredGame(object sender, RoutedEventArgs args)
    {
        if (launchBusy || discovery is not null || LaunchVersions.SelectedItem is not GameLaunchProfile profile) return;
        try
        {
            using var process = System.Diagnostics.Process.Start(GameLaunch.Prepare(profile));
            LaunchNotice.Text = $"Launch requested for {profile.Name}.";
        }
        catch (Exception ex) { LaunchNotice.Text = "The game could not be launched. " + ex.Message; }
    }
}
