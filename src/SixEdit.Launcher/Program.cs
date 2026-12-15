using System.Diagnostics;
using System.Runtime.InteropServices;
using SixEdit.Launcher;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint flags);

    [STAThread]
    private static int Main()
    {
        try
        {
            if (!RuntimePrerequisites.Ensure(new WindowsRuntimeProbe(AppContext.BaseDirectory), new RuntimePrompts())) return 1;
            string application = Path.Combine(AppContext.BaseDirectory, "6edit.exe");
            using var process = Process.Start(new ProcessStartInfo(application)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            });
            if (process is null) throw new IOException("Windows could not start the application.");
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox(IntPtr.Zero, "6edit could not start.\n\n" + ex.Message, "6edit", 0x10);
            return 1;
        }
    }

    private sealed class RuntimePrompts : IRuntimePrompts
    {
        public bool OfferDownload(RuntimeProblem problem) => MessageBox(IntPtr.Zero,
            problem.Name + " is required.\n\n" + problem.Detail +
            "\n\nOpen Microsoft's official download in your browser?\n\n" + problem.Download!.AbsoluteUri,
            "6edit - Required runtime", 0x4 | 0x30 | 0x100) == 6; // Yes/No, default No

        public void OpenDownload(Uri address)
        {
            using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        }

        public bool RetryAfterInstall(RuntimeProblem problem) => MessageBox(IntPtr.Zero,
            "Install or repair " + problem.Name + ".\n\nWhen installation is complete, choose Retry to check the dependencies again. Choose Cancel to exit 6edit.",
            "6edit - Check dependencies", 0x5 | 0x40 | 0x100) == 4; // Retry/Cancel, default Cancel

        public void Error(string text) => MessageBox(IntPtr.Zero, text, "6edit", 0x10);
    }
}
