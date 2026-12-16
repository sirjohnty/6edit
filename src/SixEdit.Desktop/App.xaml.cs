using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? window;
    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var location = new DirectoryInfo(AppContext.BaseDirectory);
            string home = location.Name is "6edit-data" or "Data" ? location.Parent!.FullName :
                location.Name == "Application" && (location.Parent?.Name is "6edit-data" or "Data")
                    ? location.Parent.Parent!.FullName : location.FullName;
            var store = PortableStore.Open(home, compact: true);
            var reader = new SaveSourceReader(new PcSourceReader(store.DataFolder), store);
            var session = new SaveSession(reader);
            var model = new SavesViewModel(session, new OriginalExport(reader, store), reader, store, store, store,
                new NativeXboxConnectionFactory(Path.Combine(AppContext.BaseDirectory, "Xbox")), store);
            window = new MainWindow(model, store, store, store.Notice, new ModManager(store.DataFolder));
            window.Closed += async (_, _) => { await model.DisposeAsync(); store.Dispose(); };
        }
        catch (Exception ex)
        {
            window = new Window { Title = "6edit", Content = new TextBlock
            {
                Text = "6edit could not start.\n\n" + ex.Message,
                Margin = new Thickness(30), TextWrapping = TextWrapping.Wrap
            }};
        }
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico"));
        window.Activate();
    }
}
