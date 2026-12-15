using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private static string FormatBalance(long? amount, string missing = "Not available") =>
        amount is long balance ? $"${balance:N0}" : missing;

    private static string FormatPlaytime(long? time, string missing = "Not available") =>
        time is long ms ? $"{ms / 3_600_000}h {ms / 60_000 % 60:00}m {ms / 1_000 % 60:00}s" : missing;

    private static StackPanel ComparisonCard(string heading, SaveSummary? summary)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = heading, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (summary is null)
        {
            panel.Children.Add(new TextBlock { Text = "Empty slot" });
            return panel;
        }
        var fields = new[] { ("Mission name", summary.Header.Title ?? "Not available"),
            ("Completion percentage", summary.Header.CompletionPercent is float p ? $"{p:0.##}%" : "Not available"),
            ("Buckme Balance", FormatBalance(summary.Details.CheckingBalance)), ("Playtime", FormatPlaytime(summary.Details.PlaytimeMilliseconds)) };
        foreach (var (field, value) in fields)
        {
            panel.Children.Add(new TextBlock { Text = field, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        }
        return panel;
    }

    private async Task ReplaceRow(SaveSlot slot, ListViewItem row)
    {
        if (discovery is not null) return;
        using var task = new CancellationTokenSource();
        discovery = task;
        ChangeButton.IsEnabled = false;
        SendXboxButton.IsEnabled = false;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose a replacement save" };
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var review = await Model.ReviewReplacement(slot, file.Path, task.Token);
            var cards = new Grid { ColumnSpacing = 24, RowSpacing = 12 };
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var current = ComparisonCard("Current save", review.Current);
            var incoming = ComparisonCard("New save", review.Incoming);
            Grid.SetColumn(incoming, 1);
            cards.Children.Add(current);
            cards.Children.Add(incoming);
            cards.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 320;
                Grid.SetColumnSpan(current, narrow ? 2 : 1);
                Grid.SetRow(incoming, narrow ? 1 : 0);
                Grid.SetColumn(incoming, narrow ? 0 : 1);
                Grid.SetColumnSpan(incoming, narrow ? 2 : 1);
            };
            bool available = Model.CanCommitReplacement(slot);
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(cards);
            var dialog = new ContentDialog { XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme,
                Title = slot.Position == 0 ? "Replace Autosave" : $"Replace slot {slot.Label}",
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Replace", IsPrimaryButtonEnabled = available, CloseButtonText = "Cancel" };
            using (task.Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide())))
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            task.Token.ThrowIfCancellationRequested();
            Notice.Text = review.Current is null ? "Adding the save…" : "Backing up the current slot and applying the replacement…";
            string? refreshNotice = await Model.CommitReplacement(review, task.Token);
            Slots.SelectedIndex = slot.Position;
            DateWidth.Width = MeasureColumn(Model.Rows.Select(r => r.DateSaved).Append("Date saved"));
            Notice.Text = $"{slot.Label} now contains {review.Incoming.Header.Title}." +
                (review.Current is null ? "" : " Previous save backed up.") +
                (refreshNotice is null ? "" : " " + refreshNotice);
        }
        catch (OperationCanceledException) { Notice.Text = "Replacement cancelled."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally
        {
            discovery = null;
            ChangeButton.IsEnabled = true;
            UpdateReview();
            UpdateXboxButton();
            ((Slots.ContainerFromIndex(slot.Position) as ListViewItem) ?? row).Focus(FocusState.Programmatic);
        }
    }
}
