using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly ViseManager viseManager = new();
    private string? viseFolder;
    private ViseRelease? latestVise;
    private byte[]? latestViseZip;
    private bool visePresent, viseOn, viseOff;

    private void ClearViseSelection()
    {
        viseFolder = null;
        visePresent = viseOn = viseOff = false;
        viseChecked = viseInstalled = viseMenuInstalled = keroseneInstalled = false;
        viseVersion = null;
        ViseStatus.Text = "Not checked";
        ViseFolderLabel.Text = "";
        ViseTrainerOptions.Visibility = Visibility.Collapsed;
    }
    private void UpdateViseControls()
    {
        bool idle = discovery is null;
        InstallViseButton.IsEnabled = ViseSettingsButton.IsEnabled = IncludeViseMenu.IsEnabled = IncludeKerosene.IsEnabled = idle && viseFolder is not null;
        CheckViseButton.IsEnabled = idle && viseFolder is not null && viseInstalled;
        ToggleViseButton.IsEnabled = idle && viseFolder is not null;
        ToggleViseButton.Visibility = viseOn || viseOff ? Visibility.Visible : Visibility.Collapsed;
        ToggleViseButton.Content = viseOff ? "Turn on" : "Turn off";
        UninstallViseButton.IsEnabled = idle && viseFolder is not null && visePresent;
    }
    private async Task ReadViseStatus(GameLaunchProfile profile, CancellationToken token)
    {
        viseFolder = await Task.Run(() => ViseManager.FindRunnerFolder(profile), token);
        if (viseFolder is null)
        {
            ViseStatus.Text = "Runtime folder not detected"; ViseFolderLabel.Text = "";
            ViseTrainerOptions.Visibility = Visibility.Collapsed; return;
        }
        await RefreshViseStatus(token);
    }
    private async Task RefreshViseStatus(CancellationToken token)
    {
        if (viseFolder is not { } folder) return;
        var installation = await Task.Run(() => ViseManager.Inspect(folder), token);
        visePresent = installation.Present || installation.MenuPresent;
        viseOn = installation.Enabled; viseOff = installation.TurnedOff;
        ViseFolderLabel.Text = folder;
        viseChecked = true;
        viseInstalled = installation.Present;
        viseVersion = installation.Version;
        viseMenuInstalled = installation.MenuPresent;
        keroseneInstalled = installation.KerosenePresent;
        viseBaseStatus = !installation.Present ? "Not installed" : (installation.Enabled ? "Installed" : installation.TurnedOff ? "Turned off" : "Incomplete") + (installation.Version is null ? "" : " (v" + installation.Version + ")");
        // On by default for a new install. A trainer left out earlier is not added unasked.
        IncludeViseMenu.IsChecked = installation.MenuPresent || !installation.Present;
        // Opt-in for each launcher; an installed copy is updated with VISE.
        IncludeKerosene.IsChecked = installation.KerosenePresent;
        RenderFrameworkUpdates();
        RequestFrameworkChecks();
    }
    private async Task GetLatestVise(CancellationToken token)
    {
        ModsNotice.Text = "Checking the official VISE release…";
        var release = await viseManager.LatestAsync(token);
        if (latestVise?.Sha256 != release.Sha256 || latestViseZip is null)
        {
            ModsNotice.Text = "Downloading and verifying VISE…";
            latestViseZip = await viseManager.DownloadAsync(release, token);
        }
        latestVise = release;
        viseLookupComplete = true;
        viseLookupFailed = false;
    }
    private async void InstallVise(object sender, RoutedEventArgs args)
    {
        if (viseFolder is not { } folder) return;
        bool menu = IncludeViseMenu.IsChecked == true, kerosene = IncludeKerosene.IsChecked == true;
        await RunMods(async token =>
        {
            await GetLatestVise(token);
            var installed = await Task.Run(() => ViseManager.Inspect(folder), token);
            if (installed.Present && FrameworkUpdateChecker.IsNewer(latestVise!.Tag, installed.Version))
            {
                await RefreshViseStatus(token);
                ModsNotice.Text = "This VISE is newer than the official release, so 6edit left it alone.";
                return;
            }
            var plan = await Task.Run(() => ViseManager.PrepareInstall(folder, latestViseZip!, latestVise!, menu, modManager.ShippedViseFiles(folder), kerosene), token);
            if (!await ConfirmModInstall(plan, token)) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Install(plan, token), token);
            await RefreshViseStatus(token);
            await ReadModRows(token);
            ModsNotice.Text = "VISE installed successfully. Existing settings and custom mods were kept. Restart the game to load it.";
        });
    }
    private async void OpenViseSettings(object sender, RoutedEventArgs args)
    {
        if (viseFolder is { } folder) await EditFrameworkSettings(folder, ModManager.SettingsFiles.Where(name => keroseneInstalled || name != "plugins/Kerosene/settings.ini").ToArray(), "VISE settings");
    }
    private async void ToggleVise(object sender, RoutedEventArgs args)
    {
        if (viseFolder is not { } folder) return;
        bool enable = viseOff;
        await RunMods(async token =>
        {
            try { await Task.Run(() => ViseManager.SetEnabled(folder, enable), token); }
            finally { await RefreshViseStatus(CancellationToken.None); }
            ModsNotice.Text = enable ? "VISE turned on. Restart the game to load it." : "VISE turned off for this launcher. Its files, settings and mods were kept.";
        });
    }
    private async void CheckVise(object sender, RoutedEventArgs args)
    {
        if (viseFolder is not { } folder) return;
        await RunMods(async token =>
        {
            ModsNotice.Text = "Checking VISE…";
            var findings = await Task.Run(() => ViseHealth.Check(folder, modsFolder), token);
            ModsNotice.Text = "";
            var panel = new StackPanel { Spacing = 12 };
            if (!findings.Any(f => f.Problem)) panel.Children.Add(new TextBlock { Text = "No problems found.", TextWrapping = TextWrapping.Wrap });
            foreach (var finding in findings.OrderByDescending(f => f.Problem))
                panel.Children.Add(new TextBlock { Text = finding.Text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "VISE check",
                Content = new ScrollViewer { Content = panel, MaxHeight = 420 }, CloseButtonText = "Close", DefaultButton = ContentDialogButton.Close
            };
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()))) await dialog.ShowAsync();
        });
    }
}
