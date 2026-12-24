using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private async void UninstallVise(object sender, RoutedEventArgs args)
    {
        if (viseFolder is { } folder) await UninstallVise(folder);
    }
    private async Task RemoveMod(LocatedMod entry)
    {
        await RunMods(async token =>
        {
            string name = entry.Mod.Name;
            var plan = await Task.Run(() => modManager.PrepareRemoval(entry, viseFolder), token);
            if (plan.Files.Count == 0) { ModsNotice.Text = "No files of " + name + " can be removed."; return; }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = "Close the game first. A copy of each file is kept in 6edit's mod history.", TextWrapping = TextWrapping.Wrap });
            var files = plan.Files.Where(f => f.Name != ViseMods.RecordName).Select(f => f.Name).ToArray();
            panel.Children.Add(new TextBlock { Text = string.Join("\n", files.Take(40)) + (files.Length > 40 ? "\n…" : ""), TextWrapping = TextWrapping.Wrap });
            if (plan.Kept.Count > 0) panel.Children.Add(new TextBlock { Text = "Kept:\n" + string.Join("\n", plan.Kept.Take(20)), TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Removing " + name,
                Content = new ScrollViewer { Content = panel, MaxHeight = 420 }, PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            try { await Task.Run(() => modManager.Uninstall(plan, token), token); }
            finally { await RefreshViseStatus(CancellationToken.None); await ReadModRows(CancellationToken.None); }
            ModsNotice.Text = name + " removed. Restart the game to apply the change." + (plan.Kept.Count > 0 ? " Files you edited were kept." : "");
        });
    }
    private async Task UninstallVise(string folder)
    {
        await RunMods(async token =>
        {
            var plan = await Task.Run(() => modManager.PrepareUninstall(folder), token);
            if (plan.Files.Count == 0)
            {
                ModsNotice.Text = "No verified VISE files can be removed." + (plan.Kept.Count > 0 ? " Changed, shared or unrecognized files were kept." : "");
                return;
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = "Settings and unrelated mods will be kept. Close the game first.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "VISE plugins, Luau scripts and asset mods will stop loading.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = string.Join("\n", plan.Files.Take(40).Select(f => f.Name + (f.Restore is null ? "" : " (restore previous file)"))) + (plan.Files.Count > 40 ? "\n…" : ""), TextWrapping = TextWrapping.Wrap });
            if (plan.Kept.Count > 0) panel.Children.Add(new TextBlock { Text = "Kept:\n" + string.Join("\n", plan.Kept.Take(20)), TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Uninstalling VISE",
                Content = new ScrollViewer { Content = panel, MaxHeight = 420 }, PrimaryButtonText = "Uninstall", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => modManager.Uninstall(plan, token), token);
            if (viseFolder is not null) await RefreshViseStatus(token);
            await ReadModRows(token);
            ModsNotice.Text = "VISE uninstall completed. Settings and unrelated mods were kept." +
                (plan.Kept.Count > 0 ? " Changed, shared or unrecognized framework files were retained; see the remaining installation status." : "");
        });
    }
}
