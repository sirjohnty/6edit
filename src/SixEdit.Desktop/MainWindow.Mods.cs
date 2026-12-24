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
        ClearViseSelection();
        ModRows.Children.Clear();
        ModsEmpty.Visibility = Visibility.Visible;
        ModsFolderLabel.Text = "";
        UpdateModsControls();
    }

    private void UpdateModsControls()
    {
        bool idle = discovery is null;
        bool selected = ModsLauncher is not null;
        VisePanel.Visibility = InstalledModsPanel.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        ModsLaunchers.IsEnabled = idle;
        AddModButton.IsEnabled = OpenModsFolderButton.IsEnabled = idle && (modsFolder is not null || viseFolder is not null);
        BrowseModsButton.IsEnabled = false;
        UpdateViseControls();
        RefreshModsButton.IsEnabled = ShowBuiltInMods.IsEnabled = idle && selected;
        ModRows.IsHitTestVisible = idle;
        RenderFrameworkUpdates();
    }

    private async Task RunMods(Func<CancellationToken, Task> action)
    {
        if (discovery is not null || launchBusy) return;
        using var task = new CancellationTokenSource();
        discovery = task;
        launchBusy = true;
        ChangeButton.IsEnabled = LaunchersNav.IsEnabled = false;
        UpdateModsControls(); UpdateLaunchControls();
        try { await action(task.Token); }
        catch (OperationCanceledException) { ModsNotice.Text = "Mod operation cancelled."; }
        catch (Exception ex) { ModsNotice.Text = ex.Message; }
        finally
        {
            discovery = null; launchBusy = false;
            ChangeButton.IsEnabled = LaunchersNav.IsEnabled = true;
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
            ClearViseSelection();
            ModRows.Children.Clear(); ModsEmpty.Visibility = Visibility.Visible;
            ModsFolderLabel.Text = "";
            if (ModsLauncher is not { } profile) { ModsNotice.Text = "Add a launcher on the Launchers screen first."; return; }
            await ReadViseStatus(profile, token);
            ModsNotice.Text = "Reading mods…";
            modsFolder = await Task.Run(() => ModManager.FindFolder(profile), token);
            if (modsFolder is null && viseFolder is null) { ModsNotice.Text = "Mods folder not detected. Check the selected launcher's folder configuration."; return; }
            await ReadModRows(token);
            ModsNotice.Text = "";
        });
    }

    private async Task ReadModRows(CancellationToken token)
    {
        if (ModsLauncher is not { } profile) return;
        if (viseFolder is null && ModsLauncher is { } selected) await ReadViseStatus(selected, token);

        var entries = (await Task.Run(() => LauncherMods.Scan(modsFolder, viseFolder, viseFolder is null ? null : modManager.ShippedViseFiles(viseFolder)), token))
            .Where(m => ShowBuiltInMods.IsChecked == true || !m.BuiltIn).ToList();
        token.ThrowIfCancellationRequested();
        ModsFolderLabel.Text = string.Join(Environment.NewLine, new[] { modsFolder, viseFolder }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase));
        ModRows.Children.Clear();
        ModsEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in entries.OrderBy(m => m.Mod.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mod = entry.Mod;
            var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(90) });
            row.Children.Add(new TextBlock { Text = mod.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var type = new TextBlock { Text = mod.Type, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(type, 1); row.Children.Add(type);
            var enabled = new CheckBox { IsChecked = mod.Enabled, IsEnabled = entry.CanToggle, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Left };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(enabled, "Enable " + mod.Name);
            FrameworkElement state = enabled;
            if (entry.SwitchedInGame)
            {
                state = new TextBlock { Text = "In game", VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(state, "Switch this on or off in game: VISE menu, Extensions & Custom Menus, VISE VFS.");
            }
            Grid.SetColumn(state, 2); row.Children.Add(state);
            if (entry.CanRemove)
            {
                var remove = new Button { Content = "Remove" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove " + mod.Name);
                remove.Click += async (_, _) => await RemoveMod(entry);
                Grid.SetColumn(remove, 3); row.Children.Add(remove);
            }
            async void Toggle(object sender, RoutedEventArgs args)
            {
                if (discovery is not null) { enabled.IsChecked = mod.Enabled; return; }
                bool desired = enabled.IsChecked == true;
                await RunMods(async cancel =>
                {
                    try
                    {
                        await Task.Run(() => LauncherMods.SetEnabled(entry, desired), cancel);

                        ModsNotice.Text = $"{mod.Name} {(desired ? "enabled" : "disabled")}. Restart the game to apply the change.";
                    }
                    finally { await ReadModRows(CancellationToken.None); }
                });
            }
            enabled.Checked += Toggle; enabled.Unchecked += Toggle;
            ModRows.Children.Add(row);
        }
        UpdateModsControls();
        RequestFrameworkChecks();
    }

    private async void RefreshModList(object sender, RoutedEventArgs args) => await RunMods(ReadModRows);

    private async void RefreshMods(object sender, RoutedEventArgs args) => await LoadModsLauncher();

    private async Task<bool> ConfirmModInstall(ModInstallPlan plan, CancellationToken token)
    {
        if (plan.Files.Count == 0 && plan.Obsolete.Count == 0) { ModsNotice.Text = "The selected files are already installed. Existing settings were kept."; return false; }
        var panel = new StackPanel { Spacing = 12 };
        bool installingVise = ViseManager.IsInstall(plan.Description);
        var native = installingVise ? [] : VisePackages.NativeFiles(plan);
        if (installingVise)
            foreach (string warning in ViseManager.CoexistenceWarnings(viseFolder, modsFolder, plan.Files.ContainsKey("plugins/Kerosene.asi"), plan.Description["VISE ".Length..]))
                panel.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap });
        var files = plan.Files.Keys.Where(n => n != ViseMods.RecordName).Concat(plan.Obsolete.Select(n => n + " (removed by this update)")).ToArray();
        foreach (string note in plan.Notes)
            panel.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        if (native.Count > 0)
            panel.Children.Add(new TextBlock { Text = "This mod runs native code. Install it only if you trust its author:\n" + string.Join("\n", native.Take(10)), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = string.Join("\n", files.Take(30)) + (files.Length > 30 ? "\n…" : ""), TextWrapping = TextWrapping.Wrap });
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

    private async Task<bool> ReviewModDocuments(string file, IReadOnlyList<ModDocument> documents, CancellationToken token)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Read the author's notes before installing. 6edit copies the mod's files but does not follow any other steps described here.", TextWrapping = TextWrapping.Wrap });
        foreach (var document in documents)
        {
            panel.Children.Add(new TextBlock { Text = document.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = document.Text ?? "6edit cannot show this type of file. Open it from the archive before continuing.", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Notes in " + file,
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 }, PrimaryButtonText = "Continue", CloseButtonText = "Cancel"
        };
        using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void AddMod(object sender, RoutedEventArgs args)
    {
        if (modsFolder is null && viseFolder is null) return;
        await RunMods(async token =>
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose a VISE mod, ZIP, plugin, Luau script or tuning patch" };
            foreach (string extension in new[] { ".vmod", ".zip", ".asi", ".dll", ".luau", ".json" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            token.ThrowIfCancellationRequested();
            string path = file.Path;
            string? runner = viseFolder, other = modsFolder;
            // Author notes come first, even when 6edit cannot install the file itself.
            var documents = await Task.Run(() => ModDocuments.Find(path), token);
            if (documents.Count > 0 && !await ReviewModDocuments(Path.GetFileName(path), documents, token)) { ModsNotice.Text = "Installation cancelled."; return; }
            var plan = await Task.Run(() =>
            {
                bool vise = runner is not null && ViseManager.Inspect(runner).Present;
                if (vise && ViseMods.IsMod(path)) return ViseMods.PrepareImport(runner!, path);
                bool package = VisePackages.IsPackageFile(path);
                if (vise) return package ? VisePackages.PrepareImport(runner!, path, modManager.ShippedViseFiles(runner!)) : ViseImport.Prepare(runner!, path, modManager.ShippedViseFiles(runner!));
                if (package || ViseMods.IsMod(path) || other is null || Path.GetExtension(path).ToLowerInvariant() is ".luau" or ".json")
                    throw new InvalidDataException("Install VISE for this launcher before adding this mod.");
                return ModManager.PrepareImport(other, path) with { Notes = ["VISE is not installed, so these files go into the launcher's own mods folder. 6edit does not support other script extenders and cannot tell whether this mod will load."] };
            }, token);
            if (documents.Count == 0)
                plan = plan with { Notes = ["Warning: no readme or install notes were found in " + Path.GetFileName(path) + ". The mod may need extra steps or other mods. Check the page you downloaded it from before installing.", .. plan.Notes] };
            if (!await ConfirmModInstall(plan, token)) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Install(plan, token), token);
            await ReadModRows(token);
            ModsNotice.Text = "Mod files installed successfully. Restart the game to load them.";
        });
    }

    private async void OpenModsFolder(object sender, RoutedEventArgs args)
    {
        string? folder = viseInstalled ? viseFolder : modsFolder ?? viseFolder;
        if (folder is null) return;
        await RunMods(_ =>
        {
            ModManager.CheckPath(folder);
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            return Task.CompletedTask;
        });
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
