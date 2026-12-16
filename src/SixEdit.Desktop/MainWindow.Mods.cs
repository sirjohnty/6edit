using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly ModManager modManager;
    private string? modsFolder;
    private bool refreshingModsLaunchers;
    private ViceHookRelease? latestViceHook;
    private byte[]? latestViceHookZip;
    private bool viceHookPresent;
    private GameLaunchProfile? ModsLauncher => ModsLaunchers.SelectedItem as GameLaunchProfile;

    private void RefreshModsLaunchers()
    {
        if (ModsLaunchers is null) return;
        Guid? selected = ModsLauncher?.Id ?? SelectedGameVersion?.Id;
        refreshingModsLaunchers = true;
        try
        {
            ModsLaunchers.ItemsSource = store.Settings.GameVersions;
            ModsLaunchers.SelectedItem = store.Settings.GameVersions.FirstOrDefault(p => p.Id == selected) ?? store.Settings.GameVersions.FirstOrDefault();
        }
        finally { refreshingModsLaunchers = false; }
        modsFolder = null;
        viceHookPresent = false;
        viceHookChecked = viceHookInstalled = viceMenuInstalled = false;
        viceHookVersion = null;
        ClearViseSelection();
        ViceMenuOption.Visibility = Visibility.Collapsed;
        ModRows.Children.Clear();
        ModsEmpty.Visibility = Visibility.Visible;
        ModsFolderLabel.Text = "";
        ViceHookStatus.Text = "Not checked";
        UpdateModsControls();
    }

    private void UpdateModsControls()
    {
        bool idle = discovery is null;
        bool selected = ModsLauncher is not null;
        bool folder = modsFolder is not null;
        VisePanel.Visibility = ViceHookPanel.Visibility = InstalledModsPanel.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        ModsLaunchers.IsEnabled = idle;
        InstallViceHookButton.IsEnabled = AddModButton.IsEnabled = OpenModsFolderButton.IsEnabled = idle && folder;
        BrowseModsButton.IsEnabled = false;
        UninstallViceHookButton.IsEnabled = idle && folder && viceHookPresent;
        UpdateViseControls();
        ModSettingsButton.IsEnabled = IncludeViceMenu.IsEnabled = idle && folder;
        RefreshModsButton.IsEnabled = idle && selected;
        ModRows.IsHitTestVisible = idle;
        RenderFrameworkUpdates();
    }

    private async Task RunMods(Func<CancellationToken, Task> action)
    {
        if (discovery is not null || launchBusy) return;
        using var task = new CancellationTokenSource();
        discovery = task;
        launchBusy = true;
        ChangeButton.IsEnabled = LaunchNav.IsEnabled = false;
        UpdateModsControls(); UpdateLaunchControls();
        try { await action(task.Token); }
        catch (OperationCanceledException) { ModsNotice.Text = "Mod operation cancelled."; }
        catch (Exception ex) { ModsNotice.Text = ex.Message; }
        finally
        {
            discovery = null; launchBusy = false;
            ChangeButton.IsEnabled = LaunchNav.IsEnabled = true;
            UpdateModsControls(); UpdateLaunchControls(); UpdateXboxButton();
        }
    }

    private async void SelectModsLauncher(object sender, SelectionChangedEventArgs args)
    {
        if (!refreshingModsLaunchers && ready) await LoadModsLauncher();
    }

    private async Task LoadModsLauncher()
    {
        await RunMods(async token =>
        {
            modsFolder = null;
            viceHookPresent = false;
            viceHookChecked = viceHookInstalled = viceMenuInstalled = false;
            viceHookVersion = null;
            ClearViseSelection();
            ViceMenuOption.Visibility = Visibility.Collapsed;
            ModRows.Children.Clear(); ModsEmpty.Visibility = Visibility.Visible;
            ModsFolderLabel.Text = ""; ViceHookStatus.Text = "Not checked";
            if (ModsLauncher is not { } profile) { ModsNotice.Text = "Add a launcher on the Launcher screen first."; return; }
            await ReadViseStatus(profile, token);
            ModsNotice.Text = "Reading mods…";
            modsFolder = await Task.Run(() => ModManager.FindFolder(profile), token);
            if (modsFolder is null) { ModsNotice.Text = "Mods folder not detected. Check the selected launcher's folder configuration."; return; }
            await ReadModRows(token);
            ModsNotice.Text = "";
        });
    }

    private async Task ReadModRows(CancellationToken token)
    {
        if (modsFolder is null) return;
        if (viseFolder is null && ModsLauncher is { } selected) await ReadViseStatus(selected, token);
        string folder = modsFolder;
        var mods = await Task.Run(() => ModManager.Scan(folder), token);
        token.ThrowIfCancellationRequested();
        bool menuInstalled = mods.Any(m => m.Name.Equals("ViceMenu.asi", StringComparison.OrdinalIgnoreCase));
        viceHookPresent = menuInstalled || mods.Any(m => m.Name.Equals("ViceHook.dll", StringComparison.OrdinalIgnoreCase));
        var version = await Task.Run(() => FrameworkUpdateChecker.ReadViceHook(folder), token);
        viceHookChecked = true;
        viceHookInstalled = version.Present;
        viceHookVersion = version.Version;
        viceMenuInstalled = menuInstalled;
        if (menuInstalled) IncludeViceMenu.IsChecked = true;
        ModsFolderLabel.Text = folder;
        ModRows.Children.Clear();
        ModsEmpty.Visibility = mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var hook = mods.FirstOrDefault(m => m.Name.Equals("ViceHook.dll", StringComparison.OrdinalIgnoreCase));
        viceHookBaseStatus = version.ViseBridge ? "VISE compatibility bridge" : hook is null ? "Not installed" : (hook.Enabled ? "Installed" : "Disabled") + (version.Version is null ? "" : " (v" + version.Version + ")");
        foreach (var mod in mods)
        {
            var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(90) });
            row.Children.Add(new TextBlock { Text = mod.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var type = new TextBlock { Text = mod.Type, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(type, 1); row.Children.Add(type);
            var enabled = new CheckBox { IsChecked = mod.Enabled, HorizontalAlignment = HorizontalAlignment.Left };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(enabled, "Enable " + mod.Name);
            Grid.SetColumn(enabled, 2); row.Children.Add(enabled);
            async void Toggle(object sender, RoutedEventArgs args)
            {
                if (discovery is not null) { enabled.IsChecked = mod.Enabled; return; }
                bool desired = enabled.IsChecked == true;
                await RunMods(async cancel =>
                {
                    try
                    {
                        await Task.Run(() => ModManager.SetEnabled(folder, mod, desired), cancel);
                        ModsNotice.Text = $"{mod.Name} {(desired ? "enabled" : "disabled")}. Restart the game to apply the change.";
                    }
                    finally { await ReadModRows(CancellationToken.None); }
                });
            }
            enabled.Checked += Toggle; enabled.Unchecked += Toggle;
            ModRows.Children.Add(row);
        }
        RenderFrameworkUpdates();
        RequestFrameworkChecks();
    }

    private async void RefreshMods(object sender, RoutedEventArgs args) => await LoadModsLauncher();

    private async Task GetLatestViceHook(CancellationToken token)
    {
        ModsNotice.Text = "Checking the official ViceHook release…";
        var release = await modManager.LatestAsync(token);
        if (latestViceHook?.Sha256 != release.Sha256 || latestViceHookZip is null)
        {
            ModsNotice.Text = "Downloading and verifying ViceHook…";
            latestViceHookZip = await modManager.DownloadAsync(release, token);
        }
        latestViceHook = release;
        hookLookupComplete = true;
        hookLookupFailed = false;
    }

    private async Task<bool> ConfirmModInstall(ModInstallPlan plan, CancellationToken token)
    {
        if (plan.Files.Count == 0) { ModsNotice.Text = "The selected files are already installed. Existing settings were kept."; return false; }
        var panel = new StackPanel { Spacing = 12 };
        bool installingVise = plan.Description.StartsWith("VISE ", StringComparison.Ordinal);
        bool hookFiles = plan.Files.Keys.Any(p => Path.GetFileName(p).StartsWith("ViceHook.dll", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(p).StartsWith("ViceMenu.asi", StringComparison.OrdinalIgnoreCase));
        if (installingVise || hookFiles)
            foreach (string warning in ViseManager.CoexistenceWarnings(installingVise, viseFolder, modsFolder))
                panel.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap });
        if (!installingVise && plan.Expected.Any(p => p.Value is not null && p.Key.StartsWith("ViceHook.dll", StringComparison.OrdinalIgnoreCase)))
            panel.Children.Add(new TextBlock { Text = "The current ViceHook build will be replaced by the official release. Keep the existing build if another mod requires that specific fork.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = string.Join("\n", plan.Files.Keys.Take(30)) + (plan.Files.Count > 30 ? "\n…" : ""), TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = $"Installing {plan.Description}",
            Content = new ScrollViewer { Content = panel, MaxHeight = 400 }, PrimaryButtonText = "Install", CloseButtonText = "Cancel"
        };
        using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
        {
            bool confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary;
            if (!confirmed) ModsNotice.Text = "Installation cancelled.";
            return confirmed;
        }
    }

    private async void InstallViceHook(object sender, RoutedEventArgs args)
    {
        if (modsFolder is not { } folder) return;
        bool menu = IncludeViceMenu.IsChecked == true;
        await RunMods(async token =>
        {
            await GetLatestViceHook(token);
            var installed = await Task.Run(() => FrameworkUpdateChecker.ReadViceHook(folder), token);
            if (installed.Present && !FrameworkUpdateChecker.IsNewer(installed.Version, latestViceHook!.Tag))
            {
                await ReadModRows(token);
                ModsNotice.Text = "No newer ViceHook release is available for this installation.";
                return;
            }
            var plan = await Task.Run(() => ModManager.PrepareViceHook(folder, latestViceHookZip!, menu, "ViceHook " + latestViceHook!.Tag), token);
            if (!await ConfirmModInstall(plan, token)) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Install(plan, token), token);
            await ReadModRows(token);
            ModsNotice.Text = "ViceHook installed successfully. Existing mod settings were kept. Restart the game to load it.";
        });
    }

    private async void AddMod(object sender, RoutedEventArgs args)
    {
        if (modsFolder is not { } folder) return;
        await RunMods(async token =>
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose an ASI plugin, DLL, Lua script or ZIP mod" };
            foreach (string extension in new[] { ".asi", ".dll", ".lua", ".zip" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            token.ThrowIfCancellationRequested();
            var plan = await Task.Run(() => ModManager.PrepareImport(folder, file.Path), token);
            if (!await ConfirmModInstall(plan, token)) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Install(plan, token), token);
            await ReadModRows(token);
            ModsNotice.Text = "Mod files installed successfully. Restart the game to load them. Lua scripts require ViceMenu.";
        });
    }

    private async void OpenModsFolder(object sender, RoutedEventArgs args)
    {
        if (modsFolder is not { } folder) return;
        await RunMods(_ =>
        {
            ModManager.CheckPath(folder);
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            return Task.CompletedTask;
        });
    }

    private async void OpenModSettings(object sender, RoutedEventArgs args)
    {
        if (modsFolder is not { } folder) return;
        await EditFrameworkSettings(folder, ["ViceHook.ini", "ViceMenu.ini"], "Mod settings");
    }

    private async Task EditFrameworkSettings(string folder, string[] settingsFiles, string title)
    {
        await RunMods(async token =>
        {
            var choice = new ComboBox { Header = "Settings file", ItemsSource = settingsFiles, SelectedIndex = 0 };
            var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinWidth = 320, Height = 300, MaxLength = 1024 * 1024 };
            ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(text, ScrollBarVisibility.Auto);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            string? expected = null;
            string loadedName = settingsFiles[0];
            string loadedText = "";
            bool switching = false;
            void Load()
            {
                string name = (string)choice.SelectedItem;
                var settings = ModManager.ReadSettings(folder, name);
                loadedName = name;
                loadedText = text.Text = settings.Text;
                expected = settings.Hash;
                error.Text = settings.Hash is null ? "This file does not exist yet. Save to create it." : "";
            }
            Load();
            choice.SelectionChanged += (_, _) =>
            {
                if (switching) return;
                if (text.Text != loadedText)
                {
                    switching = true; choice.SelectedItem = loadedName; switching = false;
                    error.Text = "Save or cancel your changes before switching files."; return;
                }
                try { Load(); }
                catch (Exception ex)
                {
                    switching = true; choice.SelectedItem = loadedName; switching = false;
                    error.Text = ex.Message;
                }
            };
            var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(choice); panel.Children.Add(text); panel.Children.Add(error);
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = title, Content = panel,
                PrimaryButtonText = "Save", CloseButtonText = "Cancel"
            };
            dialog.PrimaryButtonClick += (_, click) =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (text.Text != loadedText) modManager.Install(ModManager.SettingsPlan(folder, loadedName, text.Text, expected), token);
                }
                catch (Exception ex) { error.Text = ex.Message; click.Cancel = true; }
            };
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) ModsNotice.Text = "Mod settings saved.";
        });
    }
}
