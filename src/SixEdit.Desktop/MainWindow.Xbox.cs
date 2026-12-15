using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private void UpdateXboxButton()
    {
        SendXboxButton.Visibility = Model.IsXbox ? Visibility.Visible : Visibility.Collapsed;
        try { SendXboxButton.IsEnabled = discovery is null && Model.CanSendXbox; }
        catch (Exception ex) { SendXboxButton.IsEnabled = false; Notice.Text = ex.Message; }
    }
    private async void PickXbox(object sender, RoutedEventArgs args)
    {
        if (discovery is not null) return;
        using var current = new CancellationTokenSource(); discovery = current;
        ChangeButton.IsEnabled = SendXboxButton.IsEnabled = false;
        try
        {
            Notice.Text = "Checking the Xbox app account…";
            var account = await Model.ConnectXbox(current.Token);
            string? pending = await Model.PendingXboxSource(account, current.Token);
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Connection Successful",
                Content = new TextBlock { Text = $"Account: {account.Gamertag}\n\nEnsure GTA VI is closed and has had time to sync your save files. Console support is experimental. Always create backups.", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Import", SecondaryButtonText = pending is null ? "" : "Resume local edits", CloseButtonText = "Cancel"
            };
            ContentDialogResult choice;
            using (current.Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None) { Notice.Text = ""; return; }
            if (choice == ContentDialogResult.Secondary && pending is not null) await Model.ResumeXbox(pending, current.Token);
            else await Model.ImportXbox(new Progress<string>(text => Notice.Text = text), current.Token);
            SlotWidth.Width = MeasureColumn(Model.Rows.Select(r => r.Label).Append("Slot"));
            DateWidth.Width = MeasureColumn(Model.Rows.Select(r => r.DateSaved).Append("Date saved"));
            Workspace.Visibility = Visibility.Visible;
            Slots.SelectedIndex = Model.Rows.ToList().FindIndex(r => r.State == SixEdit.Core.SlotState.Present);
            Notice.Text = choice == ContentDialogResult.Secondary ? "Local Xbox edits reopened. Sending will check the cloud before uploading." : "Xbox saves successfully imported";
        }
        catch (OperationCanceledException) { Notice.Text = "Xbox download cancelled. Any partial download was retained."; }
        catch (Exception ex) { Notice.Text = "Xbox source could not be selected. " + ex.Message; }
        finally
        {
            await Model.DisposeAsync(); discovery = null; ChangeButton.IsEnabled = true;
            UpdateXboxButton(); ChangeButton.Focus(FocusState.Programmatic);
        }
    }
    private async void SendXbox(object sender, RoutedEventArgs args)
    {
        if (discovery is not null || !Model.IsXbox) return;
        using var current = new CancellationTokenSource(); discovery = current;
        ChangeButton.IsEnabled = SendXboxButton.IsEnabled = EditNav.IsEnabled = false;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Upload",
                Content = new TextBlock { Text = $"Account: {Model.XboxAccountName}\n\nSend the entire save list back to Xbox cloud storage.", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Upload", CloseButtonText = "Cancel"
            };
            using (current.Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            int count = await Model.SendXbox(new Progress<string>(text => Notice.Text = text), current.Token);
            Notice.Text = count == 0 ? "The Xbox cloud lock was released. There are no pending edits." : $"{count} edited save(s) uploaded and read back successfully. Start GTA VI on the console and allow it to sync.";
        }
        catch (OperationCanceledException) { Notice.Text = "Xbox upload cancelled. Its backup and transfer status were retained; an upload already started may need checking."; }
        catch (Exception ex) { Notice.Text = "Xbox upload stopped. " + ex.Message; }
        finally
        {
            discovery = null; ChangeButton.IsEnabled = EditNav.IsEnabled = true;
            UpdateXboxButton(); UpdateReview();
        }
    }
}
