using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Modified;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamInformation
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string file, int level, out StreamInformation info, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextStreamW(IntPtr search, out StreamInformation info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr search);

    private static void RequireOrdinaryFile(string path, SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new IOException("Cannot verify file identity.", new Win32Exception());
        if (info.Links != 1) throw new InvalidDataException("Choose a new file. The existing file has other hard links.");
        var search = FindFirstStreamW(path, 0, out var stream, 0);
        if (search == new IntPtr(-1)) throw new IOException("Cannot verify the file's data streams.", new Win32Exception());
        try
        {
            if (stream.Name != "::$DATA" || FindNextStreamW(search, out _) || Marshal.GetLastWin32Error() != 38 /* ERROR_HANDLE_EOF */)
                throw new InvalidDataException("Choose a new file. The existing file has additional or unreadable data streams.");
        }
        finally { FindClose(search); }
    }
}
