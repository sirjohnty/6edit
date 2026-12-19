using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;
using SixEdit.Core;
using Windows.Graphics;

namespace SixEdit.Desktop;

public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    private const int MinimumWindowWidth = 400;
    private const int MinimumWindowHeight = 480;

    private void ApplyMinimumWindowSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        double scale = Math.Max(96, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))) / 96d;
        int width = (int)Math.Ceiling(MinimumWindowWidth * scale);
        int height = (int)Math.Ceiling(MinimumWindowHeight * scale);
        if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
    }

    public SavesViewModel Model { get; }
    private readonly IPreferencesStore store;
    private readonly IOperationReview operations;
    private CancellationTokenSource? discovery;
    private CancellationTokenSource? detailRead;
    private WindowBounds? normalBounds;
    private bool ready;

    public MainWindow(SavesViewModel model, IPreferencesStore store, IOperationReview operations, string? initialNotice, SixEdit.Infrastructure.ModManager modManager)
    {
        Model = model;
        this.store = store;
        this.operations = operations;
        this.modManager = modManager;
        frameworkUpdates = new(modManager.LatestAsync, viseManager.LatestAsync, frameworkCheckLifetime.Token);
        InitializeComponent();
        ApplyMinimumWindowSize();
        Shell.Loaded += (_, _) => StabilizeNavigationContent();
        void SizeLogo(bool expanded) => SidebarLogo.Width = SidebarLogo.Height = expanded ? 96 : 28;
        SizeLogo(Shell.IsPaneOpen);
        Shell.PaneOpening += (_, _) => SizeLogo(true);
        Shell.PaneClosing += (_, _) => SizeLogo(false);
        string home = store is SixEdit.Infrastructure.PortableStore portable ? portable.HomeFolder : AppContext.BaseDirectory;
        LagerNav.Visibility = Directory.Exists(Path.Combine(home, "lager")) ? Visibility.Visible : Visibility.Collapsed;
        var cancel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        cancel.Invoked += (_, e) => { if (discovery is not null) { discovery.Cancel(); e.Handled = true; } };
        Shell.KeyboardAccelerators.Add(cancel);
        Shell.SelectedItem = LaunchNav;
        DiscordPresenceToggle.IsOn = store.Settings.DiscordRichPresence;
        RestoreBounds();
        Notice.Text = initialNotice ?? "";
        RegisterBundledLager();
        RefreshGameVersions();
        UpdateReview();
        ready = true;
        RefreshDiscordPresence();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange) ApplyMinimumWindowSize();
            if ((args.DidPositionChange || args.DidSizeChange) && AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
                normalBounds = new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, false);
        };
        AppWindow.Closing += (_, args) =>
        {
            if (discovery is not null)
            {
                args.Cancel = true;
                discovery.Cancel();
                Notice.Text = "Finishing the current operation before closing.";
                return;
            }
            try
            {
                var b = normalBounds;
                if (b is not null) store.Save(store.Settings with { WindowBounds = b with { Maximised = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } } });
            }
            catch (Exception ex) { Notice.Text = "Window preferences could not be saved. " + ex.Message; }
        };
        Closed += (_, _) =>
        {
            detailRead?.Cancel();
            frameworkWindowClosed = true;
            frameworkCheckLifetime.Cancel();
            gameTrackingLifetime.Cancel();
            discordPresence?.Dispose();
        };
        DispatcherQueue.TryEnqueue(async () => await CheckFrameworksOnStartup());
    }

    private void RestoreBounds()
    {
        var bounds = store.Settings.WindowBounds;
        var area = bounds is null ? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) :
            DisplayArea.GetFromPoint(new PointInt32(bounds.X, bounds.Y), DisplayAreaFallback.Nearest);
        var available = area.WorkArea;
        double scale = Math.Max(96, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))) / 96d;
        int w = Math.Clamp(bounds?.Width ?? 1180, Math.Min((int)Math.Ceiling(MinimumWindowWidth * scale), available.Width), available.Width);
        int h = Math.Clamp(bounds?.Height ?? 780, Math.Min((int)Math.Ceiling(MinimumWindowHeight * scale), available.Height), available.Height);
        int x = Math.Clamp(bounds?.X ?? available.X + (available.Width - w) / 2, available.X, available.X + available.Width - w);
        int y = Math.Clamp(bounds?.Y ?? available.Y + (available.Height - h) / 2, available.Y, available.Y + available.Height - h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        normalBounds = new(x, y, w, h, false);
        if (bounds?.Maximised is true && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    private async void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (SavesPage is null || args.SelectedItem is not NavigationViewItem item) return;
        bool saves = Equals(item.Tag, "saves");
        bool launch = Equals(item.Tag, "launch");
        bool mods = Equals(item.Tag, "mods");
        SavesHeading.Text = saves ? "Saves" : launch ? "Play" : mods ? "Mods" : Equals(item.Tag, "about") ? "About" : "Settings";
        SavesPage.Visibility = saves ? Visibility.Visible : Visibility.Collapsed;
        LaunchPage.Visibility = launch ? Visibility.Visible : Visibility.Collapsed;
        ModsPage.Visibility = mods ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = Equals(item.Tag, "settings") ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = Equals(item.Tag, "about") ? Visibility.Visible : Visibility.Collapsed;
        if (mods && ready) await LoadModsLauncher();
    }

    private async void PickFolder(object sender, RoutedEventArgs args)
    {
        if (discovery is not null) return;
        using var current = new CancellationTokenSource();
        discovery = current;
        ChangeButton.IsEnabled = false;
        try
        {
            var picker = new FolderPicker(AppWindow.Id) { Title = "Choose a PC save folder" };
            if (store.Settings.LastPcPickerFolder is { } hint && Directory.Exists(hint)) picker.SuggestedStartFolder = hint;
            var result = await picker.PickSingleFolderAsync();
            if (result is null) return;
            Notice.Text = "Reading the selected folder…";
            if (!await LoadPcSaves(result.Path, current.Token)) { Notice.Text = ""; return; }
            Notice.Text = "";
            try { store.Save(store.Settings with { LastPcPickerFolder = result.Path }); }
            catch (Exception ex) { Notice.Text = "The folder hint could not be saved. " + ex.Message; }
        }
        catch (OperationCanceledException) { Notice.Text = "Folder reading cancelled."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally { discovery = null; ChangeButton.IsEnabled = true; UpdateXboxButton(); ChangeButton.Focus(FocusState.Programmatic); }
    }

    private async Task<bool> LoadPcSaves(string folder, CancellationToken token)
    {
        if (!await Model.ChangeSourceAsync(folder, ChooseProfile, token)) return false;
        SlotWidth.Width = MeasureColumn(Model.Rows.Select(r => r.Label).Append("Slot"));
        DateWidth.Width = MeasureColumn(Model.Rows.Select(r => r.DateSaved).Append("Date saved"));
        Workspace.Visibility = Visibility.Visible;
        Slots.SelectedIndex = 0;
        return true;
    }

    private async Task<SaveProfile?> ChooseProfile(IReadOnlyList<SaveProfile> profiles)
    {
        var list = new ListView { ItemsSource = profiles.Select(p => p.Folder).ToArray(), MaxHeight = 320 };
        AutomationProperties.SetName(list, "PC save profiles");
        var dialog = new ContentDialog { XamlRoot = Shell.XamlRoot, Title = "Choose a profile", Content = list,
            PrimaryButtonText = "Select", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false, RequestedTheme = Shell.ActualTheme };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? profiles[list.SelectedIndex] : null;
    }

    private void PrepareRow(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not ListViewItem row || args.Item is not SaveSlot slot) return;
        var flyout = new MenuFlyout();
        foreach (string label in new[] { "Replace", "Edit", "Export", "Delete" })
        {
            var command = new MenuFlyoutItem { Text = label, IsEnabled =
                label == "Replace" && Model.CanCommitReplacement(slot) ||
                label == "Edit" && slot.State == SlotState.Present ||
                label == "Export" && slot.State == SlotState.Present ||
                label == "Delete" && slot.State == SlotState.Present };
            if (label == "Export") command.Click += async (_, _) => await ExportRow(slot, row);
            if (label == "Replace") command.Click += async (_, _) => await ReplaceRow(slot, row);
            if (label == "Edit") command.Click += async (_, _) => await EditSave(slot);
            if (label == "Delete") command.Click += async (_, _) => await DeleteRow(slot, row);
            flyout.Items.Add(command);
        }
        flyout.Opening += (_, _) => Slots.SelectedItem = slot;
        row.ContextFlyout = flyout;
        AutomationProperties.SetAutomationId(row, $"SaveSlot{slot.Position}");
        AutomationProperties.SetName(row, $"{slot.Label}, {slot.Mission}, {slot.DateSaved}");
    }

    private async void SelectedRow(object sender, SelectionChangedEventArgs args)
    {
        detailRead?.Cancel();
        if (Details is null) return;
        var slot = Slots.SelectedItem as SaveSlot;
        Details.Visibility = slot is { State: not SlotState.Empty } ? Visibility.Visible : Visibility.Collapsed;
        if (slot?.State != SlotState.Present) { ShowDetails(new()); return; }

        using var request = new CancellationTokenSource();
        detailRead = request;
        ShowDetails(new(), "Reading…");
        try
        {
            var values = await Model.ReadDetailsAsync(slot, request.Token);
            if (!request.IsCancellationRequested) ShowDetails(values);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!request.IsCancellationRequested) ShowDetails(new());
        }
        finally { if (ReferenceEquals(detailRead, request)) detailRead = null; }
    }

    private void ShowDetails(StoryDetails details, string missing = "Not available")
    {
        BalanceValue.Text = FormatBalance(details.CheckingBalance, missing);
        PlaytimeValue.Text = FormatPlaytime(details.PlaytimeMilliseconds, missing);
        string Profile(CriminalProfile? profile) =>
            profile is null ? missing : profile.Label ?? $"Score {profile.Score:0.##}";
        JasonValue.Text = $"Jason Duval: {Profile(details.Jason)}";
        LuciaValue.Text = $"Lucia Caminos: {Profile(details.Lucia)}";
        RelationshipValue.Text = details.RelationshipStatus ?? missing;
    }

    private static GridLength MeasureColumn(IEnumerable<string> labels)
    {
        var text = new TextBlock();
        double width = 0;
        foreach (string label in labels.Distinct())
        {
            text.Text = label;
            text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Max(width, text.DesiredSize.Width);
        }
        return new GridLength(Math.Ceiling(width));
    }

    private void SizeColumns(object sender, RoutedEventArgs args)
    {
        var grid = (Grid)sender;
        grid.ColumnDefinitions[0].Width = SlotWidth.Width;
        grid.ColumnDefinitions[2].Width = DateWidth.Width;
    }

    private async Task ExportRow(SaveSlot slot, ListViewItem row)
    {
        if (discovery is not null) return;
        using var task = new CancellationTokenSource();
        discovery = task;
        ChangeButton.IsEnabled = false;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id)
            {
                Title = "Export original story data only",
                SuggestedFileName = $"SARC{(slot.Position == 0 ? 15 : slot.Position - 1):0000}",
                DefaultFileExtension = ".dat"
            };
            picker.FileTypeChoices.Add("*.dat", new List<string> { ".dat" });
            if (store.Settings.LastExportFolder is { } hint && Directory.Exists(hint)) picker.SuggestedStartFolder = hint;
            var result = await picker.PickSaveFileAsync();
            if (result is null) return;
            Notice.Text = "Preserving the original files and exporting story data…";
            await Model.ExportAsync(slot, result.Path, task.Token);
            Notice.Text = $"Exported original story data only to {result.Path}";
            try { store.Save(store.Settings with { LastExportFolder = Path.GetDirectoryName(result.Path) }); }
            catch (Exception ex) { Notice.Text += " The folder hint could not be saved. " + ex.Message; }
        }
        catch (OperationCanceledException) { Notice.Text = "Export cancelled."; }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally { discovery = null; ChangeButton.IsEnabled = true; UpdateReview(); row.Focus(FocusState.Programmatic); }
    }

    private void UpdateReview()
    {
        try { ReviewButton.Visibility = operations.PendingOperations().Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
        catch (Exception ex) { Notice.Text = "Could not read operation evidence. " + ex.Message; ReviewButton.Visibility = Visibility.Visible; }
    }

    private async void ReviewOperation(object sender, RoutedEventArgs args)
    {
        try
        {
            var pending = operations.PendingOperations().FirstOrDefault();
            if (pending is null) return;
            if (pending.IsXboxEdit)
            {
                Notice.Text = await Model.CheckXboxEdit(pending.Id);
                UpdateReview(); UpdateXboxButton();
                return;
            }
            if (pending.IsEdit)
            {
                var editPicker = new FileOpenPicker(AppWindow.Id) { Title = "Choose the save recorded for this edit" };
                var file = await editPicker.PickSingleFileAsync();
                if (file is not null) Notice.Text = await Model.CheckEdit(pending.Id, file.Path);
                UpdateReview();
                return;
            }
            var source = Model.SelectedFolder;
            var profile = Model.SelectedProfile;
            var review = new ContentDialog { XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Review operation",
                Content = pending.Target + "\n\n" + pending.Summary + (source is null ? "\n\nSelect the matching source before checking the operation." : ""),
                PrimaryButtonText = pending.IsReplacement || pending.IsDeletion ? "Check slot" : "Choose export folder", IsPrimaryButtonEnabled = source is not null, CloseButtonText = "Close" };
            if (await review.ShowAsync() != ContentDialogResult.Primary || source is null || profile is null) return;
            if (pending.IsDeletion)
            {
                Notice.Text = await Model.CheckDeletion(pending.Id);
                UpdateReview();
                return;
            }
            if (pending.IsReplacement)
            {
                Notice.Text = await Model.CheckReplacement(pending.Id);
                UpdateReview();
                return;
            }
            var picker = new FolderPicker(AppWindow.Id) { Title = "Choose the folder containing the reviewed export" };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                string file = Path.Combine(folder.Path, Path.GetFileName(pending.Target));
                Notice.Text = await Task.Run(() => operations.CheckExport(pending.Id, source, profile, file));
                UpdateReview();
            }
        }
        catch (Exception ex) { Notice.Text = "Review unavailable. " + ex.Message; }
    }

    private void LayoutDetails(object sender, SizeChangedEventArgs args)
    {
        bool narrow = args.NewSize.Width < 820;
        DetailWidth.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Details, narrow ? 0 : 1);
        Grid.SetRow(Details, narrow ? 1 : 0);
    }
}
