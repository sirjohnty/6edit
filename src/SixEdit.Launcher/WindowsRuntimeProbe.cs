using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SixEdit.Launcher;

internal sealed class WindowsRuntimeProbe(string folder) : IRuntimeProbe
{
    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr library);
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int BootstrapInitialize(uint release, [MarshalAs(UnmanagedType.LPWStr)] string tag, ulong minimum, uint options);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void BootstrapShutdown();

    public RuntimeProblem? Check()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            return new("Windows version", "This version of 6edit requires Windows 11 24H2 (build 26100) or newer.");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return new("Architecture", "Run the Windows x64 release of 6edit.");
        string bootstrap = Path.Combine(folder, "Microsoft.WindowsAppRuntime.Bootstrap.dll");
        if (!File.Exists(bootstrap) || !File.Exists(Path.Combine(folder, "6edit.exe")))
            return new("Incomplete release", "6edit's program files are missing. Extract the entire release ZIP and run the 6edit.exe beside 6edit.ini and 6edit-data.");

        // Loading from System32 checks the x64 runtime actually available to this
        // process, without assuming that a registry entry proves a usable install.
        foreach (string name in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" })
        {
            IntPtr library = LoadLibraryEx(name, IntPtr.Zero, 0x00000800); // LOAD_LIBRARY_SEARCH_SYSTEM32
            if (library == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                return new("Microsoft Visual C++ v14 Redistributable (x64)",
                    "The required Visual C++ runtime is missing or could not be loaded.\n\n" + new Win32Exception(error).Message,
                    RuntimePrerequisites.VisualCppDownload);
            }
            FreeLibrary(library);
        }

        // Use Microsoft's bootstrap resolver rather than a registry/package-name
        // guess. Suppress its own UI so our download/retry prompt owns this flow.
        IntPtr module = LoadLibraryEx(bootstrap, IntPtr.Zero, 0x00000100 | 0x00000800);
        if (module == IntPtr.Zero)
            return new("Windows App Runtime 2.7.2 (x64)",
                "The Windows App Runtime bootstrapper could not be loaded. Repair Visual C++ and re-extract 6edit if this persists.\n\n" + new Win32Exception(Marshal.GetLastWin32Error()).Message,
                RuntimePrerequisites.WindowsAppDownload);
        bool com = false, initialized = false;
        BootstrapShutdown? shutdown = null;
        try
        {
            int comResult = CoInitializeEx(IntPtr.Zero, 0x2); // COINIT_APARTMENTTHREADED
            // RPC_E_CHANGED_MODE means COM is already initialized in another
            // apartment. The resolver can still run; we must not uninitialize it.
            if (comResult < 0 && comResult != unchecked((int)0x80010106))
                return new("Startup check", $"Windows COM could not be initialized (0x{comResult:X8}). Close 6edit and try again.");
            com = comResult >= 0;
            var initialize = Marshal.GetDelegateForFunctionPointer<BootstrapInitialize>(NativeLibrary.GetExport(module, "MddBootstrapInitialize2"));
            shutdown = Marshal.GetDelegateForFunctionPointer<BootstrapShutdown>(NativeLibrary.GetExport(module, "MddBootstrapShutdown"));
            int result = initialize(RuntimePrerequisites.WindowsAppRelease, "", RuntimePrerequisites.WindowsAppMinimum, 0);
            initialized = result >= 0;
            return initialized ? null : new("Windows App Runtime 2.7.2 (x64)",
                $"A compatible Windows App Runtime is missing or could not be initialized (0x{result:X8}). Install or repair the x64 runtime, then try again.",
                RuntimePrerequisites.WindowsAppDownload);
        }
        catch (EntryPointNotFoundException)
        {
            return new("Incomplete release", "The bundled Windows App Runtime bootstrapper is incompatible. Re-extract the complete 6edit release.");
        }
        finally
        {
            if (initialized) shutdown!();
            if (com) CoUninitialize();
            FreeLibrary(module);
        }
    }
}
