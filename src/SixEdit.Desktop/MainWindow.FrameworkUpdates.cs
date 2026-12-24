using Microsoft.UI.Xaml;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource frameworkCheckLifetime = new();
    private readonly FrameworkUpdateChecker frameworkUpdates;
    private bool frameworkWindowClosed;
    private bool viseLookupStarted, viseLookupComplete, viseLookupFailed;
    private bool viseChecked, viseInstalled, viseMenuInstalled, keroseneInstalled;
    private string? viseVersion;
    private string viseBaseStatus = "Not checked";

    private async Task CheckFrameworksOnStartup()
    {
        try
        {
            var profiles = store.Settings.GameVersions.ToArray();
            if (await Task.Run(() => FrameworkUpdateChecker.AnyViseInstalled(profiles, frameworkCheckLifetime.Token), frameworkCheckLifetime.Token)) await CheckViseMetadata();
        }
        catch (OperationCanceledException) when (frameworkCheckLifetime.IsCancellationRequested) { }
        catch (Exception) { /* A bad launcher must not prevent the window opening. */ }
    }
    private void RequestFrameworkChecks()
    {
        if (frameworkWindowClosed) return;
        if (viseInstalled) _ = CheckViseMetadata();
    }
    private async Task CheckViseMetadata()
    {
        if (frameworkWindowClosed) return;
        viseLookupStarted = true;
        RenderFrameworkUpdates();
        try
        {
            var result = await frameworkUpdates.CheckViseAsync();
            if (frameworkWindowClosed) return;
            viseLookupComplete = true; viseLookupFailed = result.Failed && latestVise is null;
            if (result.Release is { } release && (latestVise is null || !FrameworkUpdateChecker.IsNewer(release.Tag, latestVise.Tag)))
            {
                if (latestVise?.Sha256 != release.Sha256) latestViseZip = null;
                latestVise = release;
            }
            RenderFrameworkUpdates();
        }
        catch (OperationCanceledException) when (frameworkCheckLifetime.IsCancellationRequested) { }
    }
    private void RenderFrameworkUpdates()
    {
        if (frameworkWindowClosed || InstallViseButton is null) return;
        bool update = viseInstalled && FrameworkUpdateChecker.IsNewer(viseVersion, latestVise?.Tag);
        // Reinstalling repairs missing files and can add a trainer left out earlier.
        bool installable = viseFolder is not null && viseChecked;
        InstallViseButton.Visibility = installable ? Visibility.Visible : Visibility.Collapsed;
        InstallViseButton.Content = !viseInstalled ? "Install VISE" : update ? "Update VISE" : "Reinstall VISE";
        string suffix = !viseInstalled ? "" : update ? " · Update available" : viseLookupStarted && !viseLookupComplete ? " · Checking for updates…" :
            viseLookupFailed ? " · Update check unavailable" : viseVersion is null ? " · Version unknown" : "";
        if (viseChecked) ViseStatus.Text = viseBaseStatus + suffix;
        ViseMenuOption.Visibility = viseMenuInstalled ? Visibility.Collapsed : Visibility.Visible;
        KeroseneOption.Visibility = keroseneInstalled ? Visibility.Collapsed : Visibility.Visible;
        ViseTrainerOptions.Visibility = installable && !(viseMenuInstalled && keroseneInstalled) ? Visibility.Visible : Visibility.Collapsed;
    }
}
