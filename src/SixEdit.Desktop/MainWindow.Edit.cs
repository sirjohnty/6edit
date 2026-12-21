using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private async Task EditSave(SaveSlot? slot)
    {
        if (discovery is not null) return;
        using var task = new CancellationTokenSource();
        discovery = task;
        ChangeButton.IsEnabled = ModsNav.IsEnabled = LaunchersNav.IsEnabled = ReviewButton.IsEnabled = false;
        SendXboxButton.IsEnabled = false;
        int selection = Slots.SelectedIndex;
        try
        {
            string? input = null;
            if (slot is null)
            {
                var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose a save to edit" };
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                input = file.Path;
            }
            Notice.Text = "Opening the save editor…";
            var review = slot is null ? await Model.ReviewEdit(input!, task.Token) : await Model.ReviewEdit(slot, task.Token);
            task.Token.ThrowIfCancellationRequested();
            long? current = review.Current.Details.CheckingBalance;
            var amount = new TextBox
            {
                Header = "Buckme Balance ($)", Text = current?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "Not available",
                IsEnabled = current.HasValue && review.MaximumBalance > 0
            };
            var validation = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var content = new StackPanel { Spacing = 16, MinWidth = 260 };
            content.Children.Add(amount);
            if (amount.IsEnabled) content.Children.Add(new TextBlock { Text = $"Account limit: {FormatBalance(review.MaximumBalance)}", TextWrapping = TextWrapping.Wrap });
            CheckBox Option(string name, string description, bool enabled = true)
            {
                var option = new CheckBox { Content = name, IsEnabled = enabled };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(option, description);
                var wrapper = new Border { Child = option, HorizontalAlignment = HorizontalAlignment.Left };
                ToolTipService.SetToolTip(wrapper, new ToolTip { Content = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } });
                content.Children.Add(wrapper);
                return option;
            }
            var maxAmmo = Option("Max Ammo", "Maxes out ammo for all guns and equips an undamaged body armour");
            var maxHealing = Option("Max Healing", "Gives the player 5 Zombix and 3 Adrenaline");
            var revealMap = Option("Reveal Map", "Reveals the entire map and marks its regions as visited");
            var operations = Option("Reset all illegal operations", "Experimental: resets every illegal operation, including cleared locations, for another raid. Resets key valuables, visit history and operation completion while keeping map markers visible. Previously collected items and money are kept.");
            Option("Remove Heat", "Remove any areas of heat currently on the map", enabled: false);
            content.Children.Add(validation);
            var editor = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Edit save",
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Review changes", IsPrimaryButtonEnabled = false, CloseButtonText = "Cancel"
            };
            void Validate()
            {
                bool valid = !amount.IsEnabled || long.TryParse(amount.Text, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.CurrentCulture, out long value) && value >= 0 && value <= review.MaximumBalance;
                bool balanceChanged = amount.IsEnabled && long.TryParse(amount.Text, out long entered) && entered != current;
                bool changed = balanceChanged || maxAmmo.IsChecked == true || maxHealing.IsChecked == true || revealMap.IsChecked == true || operations.IsChecked == true;
                editor.IsPrimaryButtonEnabled = valid && changed;
                validation.Text = !valid ? $"Enter a whole-dollar balance from $0 to {FormatBalance(review.MaximumBalance)}." : !changed ? "No values changed." : "";
            }
            amount.TextChanged += (_, _) => Validate();
            maxAmmo.Checked += (_, _) => Validate(); maxAmmo.Unchecked += (_, _) => Validate();
            maxHealing.Checked += (_, _) => Validate(); maxHealing.Unchecked += (_, _) => Validate();
            revealMap.Checked += (_, _) => Validate(); revealMap.Unchecked += (_, _) => Validate();
            operations.Checked += (_, _) => Validate(); operations.Unchecked += (_, _) => Validate();
            editor.PrimaryButtonClick += (_, e) =>
            {
                Validate();
                e.Cancel = !editor.IsPrimaryButtonEnabled;
            };
            Validate();
            Notice.Text = "";
            using (task.Token.Register(() => DispatcherQueue.TryEnqueue(() => editor.Hide())))
                if (await editor.ShowAsync() != ContentDialogResult.Primary) return;
            task.Token.ThrowIfCancellationRequested();
            long? next = amount.IsEnabled ? long.Parse(amount.Text, System.Globalization.CultureInfo.CurrentCulture) : null;
            Notice.Text = "Preparing the changes for review…";
            var preview = await Model.PreviewEdit(review, new(next != current ? next : null, maxAmmo.IsChecked == true, maxHealing.IsChecked == true, revealMap.IsChecked == true, operations.IsChecked == true), task.Token);
            Notice.Text = "";

            var comparison = new StackPanel { Spacing = 8 };
            foreach (var change in preview.Changes)
            {
                comparison.Children.Add(new TextBlock { Text = change.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                comparison.Children.Add(new TextBlock { Text = $"{change.Before} → {change.After}", TextWrapping = TextWrapping.Wrap });
            }
            var confirm = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Review Changes",
                Content = new ScrollViewer { Content = comparison, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save", CloseButtonText = "Cancel"
            };
            using (task.Token.Register(() => DispatcherQueue.TryEnqueue(() => confirm.Hide())))
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            task.Token.ThrowIfCancellationRequested();
            detailRead?.Cancel();
            Notice.Text = "Backing up the save and applying changes…";
            string? refresh = await Model.CommitEdit(preview, task.Token);
            Slots.SelectedIndex = selection;
            DateWidth.Width = MeasureColumn(Model.Rows.Select(r => r.DateSaved).Append("Date saved"));
            Notice.Text = "Changes applied successfully. Previous save has been backed up." + (refresh is null ? "" : " " + refresh);
        }
        catch (OperationCanceledException) { Notice.Text = "Editing cancelled."; }
        catch (Exception ex) { Notice.Text = "The save could not be edited. " + ex.Message; }
        finally
        {
            discovery = null;
            ChangeButton.IsEnabled = ModsNav.IsEnabled = LaunchersNav.IsEnabled = ReviewButton.IsEnabled = true;
            UpdateReview();
            UpdateXboxButton();
            Slots.Focus(FocusState.Programmatic);
        }
    }
}
