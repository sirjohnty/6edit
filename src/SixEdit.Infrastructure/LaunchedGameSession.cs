using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

// Track the launch tree rather than the short-lived cmd.exe used by batch launchers.
public sealed class LaunchedGameSession : IDisposable
{
    public sealed record ProcessNode(int Id, int ParentId, string Name);
    private readonly HashSet<int> baseline;
    private readonly HashSet<int> owned = [];
    private readonly Dictionary<int, Process> handles = [];
    private readonly GameLaunchProfile profile;
    private readonly DateTime launched = DateTime.UtcNow;
    private DateTime lastAlive = DateTime.UtcNow;
    public long StartedAt { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static readonly HashSet<string> Runners = new(StringComparer.OrdinalIgnoreCase)
    { "larp.exe", "larpcity.exe", "vodka.exe", "victory.exe", "revictory.exe", "darner.exe", "foxhound.exe", "vesper.exe", "aura.exe", "jaxe.exe", "sousa.exe", "minixs.exe", "dilih.exe", "gta6.exe", "game_scarlett_master.exe" };

    public LaunchedGameSession(GameLaunchProfile profile, IEnumerable<ProcessNode> before)
    {
        this.profile = profile;
        baseline = before.Select(p => p.Id).ToHashSet();
    }
    public void Attach(Process? root)
    {
        if (root is null) return;
        owned.Add(root.Id);
        handles[root.Id] = root;
    }
    public static HashSet<int> Descendants(IEnumerable<ProcessNode> snapshot, IReadOnlySet<int> roots, IReadOnlySet<int> baseline)
    {
        var nodes = snapshot.ToArray();
        var result = roots.ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach (var node in nodes)
                if (!baseline.Contains(node.Id) && result.Contains(node.ParentId)) changed |= result.Add(node.Id);
        } while (changed);
        return result;
    }
    public bool IsRunning()
    {
        var snapshot = Snapshot();
        var candidates = Descendants(snapshot, owned, baseline);
        bool handoff = DateTime.UtcNow - launched < TimeSpan.FromSeconds(10);
        foreach (var node in snapshot.Where(p => !baseline.Contains(p.Id) && (candidates.Contains(p.Id) || handoff && Runners.Contains(p.Name))))
        {
            if (handles.ContainsKey(node.Id)) continue;
            try
            {
                Process? process = Process.GetProcessById(node.Id);
                try
                {
                    bool accept = process.StartTime.ToUniversalTime() >= launched.AddSeconds(-1) &&
                        (candidates.Contains(node.Id) || IsLocalRunner(process.MainModule?.FileName));
                    if (accept) { owned.Add(node.Id); handles[node.Id] = process; process = null; }
                }
                finally { process?.Dispose(); }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        bool alive = false;
        foreach (var pair in handles.ToArray())
        {
            try { if (!pair.Value.HasExited) { alive = true; continue; } }
            catch (InvalidOperationException) { }
            pair.Value.Dispose(); handles.Remove(pair.Key); owned.Remove(pair.Key);
        }
        if (alive) lastAlive = DateTime.UtcNow;
        // Allow a short hand-off from a script/shortcut to the runtime executable.
        return alive || DateTime.UtcNow - lastAlive < TimeSpan.FromSeconds(10);
    }
    private bool IsLocalRunner(string? executable)
    {
        if (executable is null) return false;
        string work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.WorkingDirectory)) + Path.DirectorySeparatorChar;
        string launcher = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(profile.Executable)!) + Path.DirectorySeparatorChar;
        return executable.StartsWith(work, StringComparison.OrdinalIgnoreCase) || executable.StartsWith(launcher, StringComparison.OrdinalIgnoreCase);
    }
    public void Dispose() { foreach (var process in handles.Values) process.Dispose(); handles.Clear(); }

    public static IReadOnlyList<ProcessNode> Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Executable = "" };
        var result = new List<ProcessNode>();
        if (Process32First(snapshot, ref entry))
            do { result.Add(new((int)entry.Id, (int)entry.ParentId, entry.Executable)); } while (Process32Next(snapshot, ref entry));
        return result;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public UIntPtr DefaultHeap;
        public uint ModuleId, Threads, ParentId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}
