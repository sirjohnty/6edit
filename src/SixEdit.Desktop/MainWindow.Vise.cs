using Microsoft.UI.Xaml;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly ViseManager viseManager = new();
    private string? viseFolder;
    private ViseRelease? latestVise;
    private byte[]? latestViseZip;
    private bool visePresent;

    private void ClearViseSelection()
    {
        viseFolder = null;
        visePresent = false;
        viseChecked = viseInstalled = viseMenuInstalled = false;
        viseVersion = null;
        ViseStatus.Text = "Not checked";
        ViseFolderLabel.Text = "";
        ViseMenuOption.Visibility = Visibility.Collapsed;
    }
    private void UpdateViseControls()
    {
        bool idle = discovery is null;
        InstallViseButton.IsEnabled = ViseSettingsButton.IsEnabled = IncludeViseMenu.IsEnabled = idle && viseFolder is not null;
        UninstallViseButton.IsEnabled = idle && viseFolder is not null && visePresent;
    }
    private async Task ReadViseStatus(GameLaunchProfile profile, CancellationToken token)
    {
        viseFolder = await Task.Run(() => ViseManager.FindRunnerFolder(profile), token);
        if (viseFolder is null)
        {
            ViseStatus.Text = "Runtime folder not detected"; ViseFolderLabel.Text = "";
            ViseMenuOption.Visibility = Visibility.Collapsed; return;
        }
        await RefreshViseStatus(token);
    }
    private async Task RefreshViseStatus(CancellationToken token)
    {
        if (viseFolder is not { } folder) return;
        var installation = await Task.Run(() => ViseManager.Inspect(folder), token);
        visePresent = installation.Present || installation.MenuPresent;
        ViseFolderLabel.Text = folder;
        viseChecked = true;
        viseInstalled = installation.Present;
        viseVersion = installation.Version;
        viseMenuInstalled = installation.MenuPresent;
        viseBaseStatus = !installation.Present ? "Not installed" : (installation.Enabled ? "Installed" : "Disabled or incomplete") + (installation.Version is null ? "" : " (v" + installation.Version + ")");
        if (installation.MenuPresent) IncludeViseMenu.IsChecked = true;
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
        bool menu = IncludeViseMenu.IsChecked == true;
        await RunMods(async token =>
        {
            await GetLatestVise(token);
            var installed = await Task.Run(() => ViseManager.Inspect(folder), token);
            if (installed.Present && !FrameworkUpdateChecker.IsNewer(installed.Version, latestVise!.Tag))
            {
                await RefreshViseStatus(token);
                ModsNotice.Text = "No newer VISE release is available for this installation.";
                return;
            }
            var plan = await Task.Run(() => ViseManager.PrepareInstall(folder, latestViseZip!, latestVise!, menu), token);
            if (!await ConfirmModInstall(plan, token)) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Install(plan, token), token);
            await RefreshViseStatus(token);
            ModsNotice.Text = "VISE installed successfully. Existing settings and custom mods were kept. Restart the game to load it.";
        });
    }
    private async void OpenViseSettings(object sender, RoutedEventArgs args)
    {
        if (viseFolder is { } folder) await EditFrameworkSettings(folder, ["vise.ini", "plugins/vise-menu-settings.json", "plugins/vise-mnk.ini"], "VISE settings");
    }
}
