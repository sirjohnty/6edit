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
            var store = PortableStore.Open(AppContext.BaseDirectory);
            var reader = new PcSourceReader(Path.Combine(AppContext.BaseDirectory, "Data"));
            var session = new SaveSession(reader);
            window = new MainWindow(new SavesViewModel(session, new OriginalExport(reader, store), reader, store), store, store, store.Notice);
            window.Closed += (_, _) => store.Dispose();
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
