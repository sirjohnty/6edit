using Microsoft.UI.Xaml;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource frameworkCheckLifetime = new();
    private readonly FrameworkUpdateChecker frameworkUpdates;
    private bool frameworkWindowClosed;
    private bool hookLookupStarted, hookLookupComplete, hookLookupFailed;
    private bool viseLookupStarted, viseLookupComplete, viseLookupFailed;
    private bool viceHookChecked, viceHookInstalled, viceMenuInstalled;
    private string? viceHookVersion;
    private string viceHookBaseStatus = "Not checked";
    private bool viseChecked, viseInstalled, viseMenuInstalled;
    private string? viseVersion;
    private string viseBaseStatus = "Not checked";

    private async Task CheckFrameworksOnStartup()
    {
        try
        {
            var profiles = store.Settings.GameVersions.ToArray();
            var installed = await Task.Run(() => FrameworkUpdateChecker.FindInstalled(profiles, frameworkCheckLifetime.Token), frameworkCheckLifetime.Token);
            await CheckFrameworkMetadata(installed.ViceHook, installed.Vise);
        }
        catch (OperationCanceledException) when (frameworkCheckLifetime.IsCancellationRequested) { }
        catch (Exception) { /* A bad launcher must not prevent the window opening. */ }
    }
    private void RequestFrameworkChecks()
    {
        if (frameworkWindowClosed) return;
        _ = CheckFrameworkMetadata(viceHookInstalled, viseInstalled);
    }
    private async Task CheckFrameworkMetadata(bool hook, bool vise)
    {
        if (frameworkWindowClosed || !hook && !vise) return;
        hookLookupStarted |= hook; viseLookupStarted |= vise;
        RenderFrameworkUpdates();
        try
        {
            var result = await frameworkUpdates.CheckAsync(hook, vise);
            if (frameworkWindowClosed) return;
            if (hook)
            {
                hookLookupComplete = true; hookLookupFailed = result.ViceHookFailed && latestViceHook is null;
                if (result.ViceHook is { } release && (latestViceHook is null || !FrameworkUpdateChecker.IsNewer(release.Tag, latestViceHook.Tag)))
                {
                    if (latestViceHook?.Sha256 != release.Sha256) latestViceHookZip = null;
                    latestViceHook = release;
                }
            }
            if (vise)
            {
                viseLookupComplete = true; viseLookupFailed = result.ViseFailed && latestVise is null;
                if (result.Vise is { } release && (latestVise is null || !FrameworkUpdateChecker.IsNewer(release.Tag, latestVise.Tag)))
                {
                    if (latestVise?.Sha256 != release.Sha256) latestViseZip = null;
                    latestVise = release;
                }
            }
            RenderFrameworkUpdates();
        }
        catch (OperationCanceledException) when (frameworkCheckLifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (frameworkWindowClosed) return;
            if (hook) { hookLookupComplete = true; hookLookupFailed = latestViceHook is null; }
            if (vise) { viseLookupComplete = true; viseLookupFailed = latestVise is null; }
            RenderFrameworkUpdates();
        }
    }
    private void RenderFrameworkUpdates()
    {
        if (frameworkWindowClosed || InstallViceHookButton is null || InstallViseButton is null) return;
        bool hookUpdate = viceHookInstalled && FrameworkUpdateChecker.IsNewer(viceHookVersion, latestViceHook?.Tag);
        bool viseUpdate = viseInstalled && FrameworkUpdateChecker.IsNewer(viseVersion, latestVise?.Tag);
        InstallViceHookButton.Visibility = modsFolder is not null && viceHookChecked && (!viceHookInstalled || hookUpdate) ? Visibility.Visible : Visibility.Collapsed;
        InstallViseButton.Visibility = viseFolder is not null && viseChecked && (!viseInstalled || viseUpdate) ? Visibility.Visible : Visibility.Collapsed;
        InstallViceHookButton.Content = viceHookInstalled ? "Update ViceHook" : "Install ViceHook";
        InstallViseButton.Content = viseInstalled ? "Update VISE" : "Install VISE";
        string Suffix(bool installed, bool update, bool started, bool complete, bool failed, string? version)
        {
            if (!installed) return "";
            if (update) return " · Update available";
            if (started && !complete) return " · Checking for updates…";
            if (failed) return " · Update check unavailable";
            return version is null ? " · Version unknown" : "";
        }
        if (viceHookChecked) ViceHookStatus.Text = viceHookBaseStatus + Suffix(viceHookInstalled, hookUpdate, hookLookupStarted, hookLookupComplete, hookLookupFailed, viceHookVersion);
        if (viseChecked) ViseStatus.Text = viseBaseStatus + Suffix(viseInstalled, viseUpdate, viseLookupStarted, viseLookupComplete, viseLookupFailed, viseVersion);
        ViceMenuOption.Visibility = modsFolder is not null && viceHookChecked && !viceMenuInstalled && (!viceHookInstalled || hookUpdate) ? Visibility.Visible : Visibility.Collapsed;
        ViseMenuOption.Visibility = viseFolder is not null && viseChecked && !viseMenuInstalled && (!viseInstalled || viseUpdate) ? Visibility.Visible : Visibility.Collapsed;
    }
}
