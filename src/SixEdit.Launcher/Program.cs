using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint flags);

    private static int Main()
    {
        try
        {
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
}
