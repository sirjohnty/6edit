using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private async Task DeleteRow(SaveSlot slot, ListViewItem row)
    {
        if (discovery is not null) return;
        using var current = new CancellationTokenSource(); discovery = current;
        ChangeButton.IsEnabled = SendXboxButton.IsEnabled = EditNav.IsEnabled = false;
        try
        {
            var review = await Model.ReviewDeletion(slot, current.Token);
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme,
                Title = slot.Position == 0 ? "Delete Autosave?" : $"Delete slot {slot.Label}?",
                Content = new TextBlock
                {
                    Text = $"{review.Mission}\n\nThe previous save will be backed up." +
                        (Model.IsXbox ? " This removes it from the local save list. Choose Upload to apply the deletion to Xbox cloud storage." : " The slot will become empty."),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            using (current.Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            Notice.Text = "Backing up and deleting the save…";
            string? refresh = await Model.DeleteSave(review, current.Token);
            Slots.SelectedIndex = slot.Position;
            Notice.Text = "Save deleted successfully. Previous save has been backed up." +
                (Model.IsXbox ? " Choose Upload to apply the deletion to Xbox cloud storage." : "") +
                (refresh is null ? "" : " " + refresh);
        }
        catch (OperationCanceledException) { Notice.Text = "Deletion cancelled."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally
        {
            discovery = null; ChangeButton.IsEnabled = EditNav.IsEnabled = true;
            UpdateReview(); UpdateXboxButton();
            ((Slots.ContainerFromIndex(slot.Position) as ListViewItem) ?? row).Focus(FocusState.Programmatic);
        }
    }
}
