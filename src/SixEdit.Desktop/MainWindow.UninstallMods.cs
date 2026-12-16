using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private async void UninstallViceHook(object sender, RoutedEventArgs args)
    {
        if (modsFolder is { } folder) await UninstallFramework(folder, "ViceHook");
    }
    private async void UninstallVise(object sender, RoutedEventArgs args)
    {
        if (viseFolder is { } folder) await UninstallFramework(folder, "VISE");
    }
    private async Task UninstallFramework(string folder, string framework)
    {
        await RunMods(async token =>
        {
            var plan = await Task.Run(() => modManager.PrepareUninstall(folder, framework), token);
            if (plan.Files.Count == 0)
            {
                ModsNotice.Text = "No verified " + framework + " files can be removed." + (plan.Kept.Count > 0 ? " Changed, shared or unrecognized files were kept." : "");
                return;
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = "Settings and unrelated mods will be kept. Close the game first.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = framework == "ViceHook" ? "ViceMenu will also be removed. Mods that depend on ViceHook will stop loading." : "VISE plugins and Luau scripts will stop loading.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = string.Join("\n", plan.Files.Take(40).Select(f => f.Name + (f.Restore is null ? "" : " (restore previous file)"))) + (plan.Files.Count > 40 ? "\n…" : ""), TextWrapping = TextWrapping.Wrap });
            if (plan.Kept.Count > 0) panel.Children.Add(new TextBlock { Text = "Kept:\n" + string.Join("\n", plan.Kept.Take(20)), TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Uninstalling " + framework,
                Content = new ScrollViewer { Content = panel, MaxHeight = 420 }, PrimaryButtonText = "Uninstall", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Uninstall(plan, token), token);
            if (viseFolder is not null) await RefreshViseStatus(token);
            if (modsFolder is not null) await ReadModRows(token);
            ModsNotice.Text = framework + " uninstall completed. Settings and unrelated mods were kept." +
                (plan.Kept.Count > 0 ? " Changed, shared or unrecognized framework files were retained; see the remaining installation status." : "");
        });
    }
}
