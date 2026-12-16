using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly LibertyCityCatalogue catalogue = new();
    private readonly Dictionary<Guid, string> modGameImages = [];

    private async void BrowseMods(object sender, RoutedEventArgs args)
    {
        if (!BrowseModsButton.IsEnabled) return;
        if (modsFolder is not { } folder || ModsLauncher is not { } launcher) return;
        await RunMods(async token =>
        {
            int page = 1;
            while (!token.IsCancellationRequested)
            {
                ModsNotice.Text = "Loading LibertyCity mods…";
                var result = await catalogue.PageAsync(page, token);
                var list = new ListView { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
                var search = new TextBox { PlaceholderText = "Filter this page" };
                var panel = new StackPanel { Spacing = 12, MinWidth = 300 };
                panel.Children.Add(new TextBlock { Text = "LibertyCity · GTA 6 mods · Page " + page, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(search); panel.Children.Add(list);
                panel.Children.Add(new HyperlinkButton { Content = "Open catalogue website", NavigateUri = new Uri("https://libertycity.net/files/gta-6/mods/"), Padding = new Thickness(0) });
                var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var previous = new Button { Content = "Previous", IsEnabled = page > 1 };
                var next = new Button { Content = "Next", IsEnabled = result.HasNext };
                navigation.Children.Add(previous); navigation.Children.Add(next); panel.Children.Add(navigation);
                var dialog = new ContentDialog
                {
                    XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Browse mods",
                    Content = panel, PrimaryButtonText = "View mod", CloseButtonText = "Close", IsPrimaryButtonEnabled = false
                };
                CatalogueMod[] shown = [];
                void Filter()
                {
                    shown = result.Mods.Where(m => (m.Name + " " + m.Author).Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
                    list.ItemsSource = shown.Select(m => m.Name + "\n" + m.Author).ToArray();
                    dialog.IsPrimaryButtonEnabled = false;
                }
                Filter();
                search.TextChanged += (_, _) => Filter();
                list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
                int changePage = 0;
                previous.Click += (_, _) => { changePage = -1; dialog.Hide(); };
                next.Click += (_, _) => { changePage = 1; dialog.Hide(); };
                ContentDialogResult response;
                using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()))) response = await dialog.ShowAsync();
                token.ThrowIfCancellationRequested();
                if (changePage != 0) { page += changePage; continue; }
                if (response != ContentDialogResult.Primary || list.SelectedIndex < 0) break;
                await ReviewCatalogueMod(launcher, folder, shown[list.SelectedIndex], token);
            }
            if (!token.IsCancellationRequested) ModsNotice.Text = "";
        });
    }

    private async Task ReviewCatalogueMod(GameLaunchProfile launcher, string folder, CatalogueMod selected, CancellationToken token)
    {
        ModsNotice.Text = "Reading the author's requirements…";
        var details = await catalogue.DetailsAsync(selected, token);
        int variantIndex = 0;
        var packages = new Dictionary<int, CataloguePackage>();
        string? downloadError = null;
        bool requestDownload = false;
        bool requestFile = false;
        while (!token.IsCancellationRequested)
        {
            if (details.Variants.Count == 0)
            {
                await ShowCatalogueMessage(selected, "This listing has no supported direct archive variants. Open the source page for its author instructions.", token);
                return;
            }
            var variant = details.Variants[variantIndex];
            if (requestDownload || requestFile)
            {
                try
                {
                    if (requestFile)
                    {
                        var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose the downloaded archive for this exact mod variant" };
                        picker.FileTypeFilter.Add(".zip");
                        var file = await picker.PickSingleFileAsync();
                        if (file is not null)
                        {
                            ModManager.CheckPath(file.Path);
                            if (new FileInfo(file.Path).Length > 128 * 1024 * 1024) throw new InvalidDataException("The archive exceeds 128 MB.");
                            byte[] bytes = await File.ReadAllBytesAsync(file.Path, token);
                            if (variant.Sha256 is null) throw new InvalidDataException("This variant has no published checksum. Use Add mod for a manual import; it cannot be authenticated as this catalogue file.");
                            packages[variantIndex] = LibertyCityCatalogue.VerifyPackage(bytes, variant.FileName, variant.Sha256, selected.Page);
                        }
                    }
                    else
                    {
                        ModsNotice.Text = "Downloading the selected mod for compatibility checks…";
                        packages[variantIndex] = await catalogue.DownloadAsync(details, variant, token);
                    }
                    downloadError = null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { downloadError = ex.Message; }
                finally { requestDownload = requestFile = false; }
            }
            modGameImages.TryGetValue(launcher.Id, out string? gameImage);
            packages.TryGetValue(variantIndex, out var package);
            ModsNotice.Text = "Checking compatibility…";
            var report = await Task.Run(() => ModCompatibility.Review(launcher, folder, details, variant, package?.Bytes, gameImage), token);
            var panel = new StackPanel { Spacing = 12, MinWidth = 300 };
            panel.Children.Add(new TextBlock { Text = selected.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "By " + selected.Author, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new HyperlinkButton { Content = "Open source and author instructions", NavigateUri = selected.Page, Padding = new Thickness(0) });
            var variantChoice = new ComboBox { Header = "Archive variant", ItemsSource = details.Variants, SelectedIndex = variantIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
            panel.Children.Add(variantChoice);
            var notes = new Expander { Header = "Author notes", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = details.Description, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } };
            panel.Children.Add(notes);
            foreach (var check in report.Checks)
            {
                var entry = new StackPanel { Spacing = 3 };
                entry.Children.Add(new TextBlock { Text = check.Subject + " · " + check.State, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                entry.Children.Add(new TextBlock { Text = check.Detail, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(entry);
            }
            if (downloadError is not null) panel.Children.Add(new TextBlock { Text = downloadError, TextWrapping = TextWrapping.Wrap });
            var downloaded = new Button { Content = "Review downloaded file" };
            var chooseGame = new Button { Content = "Choose game executable to verify build" };
            panel.Children.Add(downloaded); panel.Children.Add(chooseGame);
            if (report.Plan is { } plan)
                panel.Children.Add(new TextBlock { Text = $"Files to install: {plan.Files.Count}\n" + string.Join("\n", plan.Files.Keys.Take(25)), TextWrapping = TextWrapping.Wrap });
            var acknowledge = new CheckBox { Content = new TextBlock { Text = "I have reviewed the unresolved requirements and author instructions.", TextWrapping = TextWrapping.Wrap }, Visibility = report.HasUnknowns && package is not null ? Visibility.Visible : Visibility.Collapsed };
            panel.Children.Add(acknowledge);
            var dialog = new ContentDialog
            {
                XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = "Mod compatibility",
                Content = new ScrollViewer { Content = panel, MaxHeight = 500 },
                PrimaryButtonText = package is null ? "Check package" : report.Plan?.Files.Count == 0 ? "Already installed" : "Install", SecondaryButtonText = "Back", CloseButtonText = "Cancel"
            };
            void Validate() => dialog.IsPrimaryButtonEnabled = !report.Blocked && (package is null || report.Plan is { Files.Count: > 0 } && (!report.HasUnknowns || acknowledge.IsChecked == true));
            acknowledge.Checked += (_, _) => Validate(); acknowledge.Unchecked += (_, _) => Validate(); Validate();
            bool chooseImage = false, manualFile = false;
            int nextVariant = variantIndex;
            variantChoice.SelectionChanged += (_, _) => { nextVariant = variantChoice.SelectedIndex; dialog.Hide(); };
            chooseGame.Click += (_, _) => { chooseImage = true; dialog.Hide(); };
            downloaded.Click += (_, _) => { manualFile = true; dialog.Hide(); };
            ContentDialogResult response;
            using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()))) response = await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            if (nextVariant != variantIndex) { variantIndex = nextVariant; packages.Clear(); downloadError = null; continue; }
            if (chooseImage)
            {
                var picker = new FileOpenPicker(AppWindow.Id) { Title = "Choose the GTA VI game_scarlett_master.exe used by this launcher" };
                picker.FileTypeFilter.Add(".exe");
                var file = await picker.PickSingleFileAsync();
                if (file is not null) modGameImages[launcher.Id] = file.Path;
                continue;
            }
            if (manualFile) { requestFile = true; continue; }
            if (response != ContentDialogResult.Primary) return;
            if (package is null) { requestDownload = true; continue; }
            // Repeat every local compatibility and install-target check after
            // the review, then let the protected installer recheck target hashes.
            var rechecked = await Task.Run(() => ModCompatibility.Review(launcher, folder, details, variant, package.Bytes, gameImage), token);
            if (rechecked.Blocked || rechecked.Plan is null || report.Plan is null ||
                !rechecked.Checks.SequenceEqual(report.Checks) || !rechecked.Plan.Expected.OrderBy(p => p.Key).SequenceEqual(report.Plan.Expected.OrderBy(p => p.Key)) ||
                !(rechecked.DependencyHashes ?? new Dictionary<string, string>()).OrderBy(p => p.Key).SequenceEqual((report.DependencyHashes ?? new Dictionary<string, string>()).OrderBy(p => p.Key)))
            { downloadError = "The compatibility or target files changed after review. Review the updated checks before installing."; continue; }
            await Task.Run(() => modManager.Install(rechecked.Plan, token), token);
            await ReadModRows(token);
            await ShowCatalogueMessage(selected, "Mod installed successfully. Restart the game to load it. Gameplay compatibility still needs an offline test.", token);
            return;
        }
    }

    private async Task ShowCatalogueMessage(CatalogueMod mod, string message, CancellationToken token)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new HyperlinkButton { Content = "Open mod page", NavigateUri = mod.Page, Padding = new Thickness(0) });
        var dialog = new ContentDialog { XamlRoot = Shell.XamlRoot, RequestedTheme = Shell.ActualTheme, Title = mod.Name, Content = panel, CloseButtonText = "Close" };
        using (token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()))) await dialog.ShowAsync();
    }
}
