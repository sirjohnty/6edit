using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record ManagedLauncherModFolders(string Root, string ViceHook, string Plugins, string Scripts);

// Central copies are authoritative after adoption. Runtime copies are deployed
// with hash conflict checks; the game never needs to follow a link outside its root.
public static class ManagedLauncherMods
{
    private const int MaxFiles = 4096, MaxFileBytes = 128 * 1024 * 1024;
    private const long MaxTotalBytes = 512L * 1024 * 1024;
    private const string Marker = ".6edit-mods.json";
    private static readonly ConcurrentDictionary<Guid, object> Gates = new();
    private sealed record State(Guid LauncherId, Dictionary<string, string> Roots, Dictionary<string, string> Hashes);
    private sealed record Change(string Target, byte[]? Before, byte[]? After);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static State ReadState(string path)
    {
        if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("Mod deployment records are too large.");
        var state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Invalid mod deployment records.");
        if (state.Roots is null || state.Hashes is null || state.Hashes.Count > MaxFiles)
            throw new InvalidDataException("Invalid mod deployment records.");
        return state;
    }

    public static ManagedLauncherModFolders Folders(string home, GameLaunchProfile profile)
    {
        ModManager.CheckPath(home);
        GameLaunch.Validate([profile]);
        string safe = Regex.Replace(profile.Name, @"[<>:""/\\|?*\x00-\x1f]", "_").TrimEnd('.', ' ');
        if (safe.Length == 0) safe = "launcher";
        string root = Path.Combine(home, "mods-" + safe);
        // A name change must keep the existing library attached to its identity.
        foreach (string folder in Directory.Exists(home) ? Directory.EnumerateDirectories(home, "mods-*") : [])
        {
            ModManager.CheckPath(folder);
            string marker = ModManager.At(folder, Marker);
            if (File.Exists(marker) && ReadState(marker).LauncherId == profile.Id) { root = folder; break; }
        }
        if (Directory.Exists(root) && (!File.Exists(ModManager.At(root, Marker)) || ReadState(ModManager.At(root, Marker)).LauncherId != profile.Id))
            root = Path.Combine(home, "mods-" + safe + "-" + profile.Id.ToString("N")[..8]);
        ModManager.CheckPath(root);
        if (Directory.Exists(root) && (!File.Exists(ModManager.At(root, Marker)) || ReadState(ModManager.At(root, Marker)).LauncherId != profile.Id))
            throw new IOException("The managed mod folder belongs to another launcher.");
        return new(root, ModManager.At(root, "ViceHook"), ModManager.At(root, "VISE/plugins"), ModManager.At(root, "VISE/scripts"));
    }

    private static bool IsFramework(string slot, string relative)
    {
        string active = Regex.Replace(relative, @"\.(disabled|off)$", "", RegexOptions.IgnoreCase);
        if (active.StartsWith(".disabled/", StringComparison.OrdinalIgnoreCase)) active = active[10..];
        if (slot == "ViceHook") return new[] { "ViceHook.dll", "ViceHook.ini", "ViceMenu.asi", "ViceMenu.ini" }.Contains(active, StringComparer.OrdinalIgnoreCase);
        if (slot == "VISE/plugins") return !active.Contains('/') && active.StartsWith("vise-", StringComparison.OrdinalIgnoreCase) ||
            active.Equals("locales", StringComparison.OrdinalIgnoreCase) || active.StartsWith("locales/", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static Dictionary<string, byte[]> Files(string folder, string slot, CancellationToken token)
    {
        ModManager.CheckPath(folder);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return files;
        var pending = new Stack<string>(); pending.Push(folder);
        int visited = 0; long total = 0;
        while (pending.TryPop(out string? directory))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++visited > MaxFiles) throw new InvalidDataException("The launcher's mod folders contain too many entries.");
                string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
                if (relative.Split('/').Any(p => p.StartsWith(".6edit", StringComparison.OrdinalIgnoreCase)) || IsFramework(slot, relative)) continue;
                ModManager.CheckPath(path);
                if (Directory.Exists(path)) { pending.Push(path); continue; }
                long size = new FileInfo(path).Length;
                if (size > MaxFileBytes || (total += size) > MaxTotalBytes) throw new InvalidDataException("The launcher's mod files exceed the management size limit.");
                files.Add(relative, File.ReadAllBytes(path));
            }
        }
        return files;
    }

    private static void Write(string path, byte[]? bytes)
    {
        ModManager.CheckPath(path);
        if (bytes is null) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".6edit-" + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, overwrite: true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static ManagedLauncherModFolders Synchronize(string home, GameLaunchProfile profile, CancellationToken token = default)
    {
        lock (Gates.GetOrAdd(profile.Id, _ => new()))
            return SynchronizeCore(home, profile, token);
    }

    private static ManagedLauncherModFolders SynchronizeCore(string home, GameLaunchProfile profile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var folders = Folders(home, profile);
        Directory.CreateDirectory(folders.Root);
        using var ownership = new FileStream(ModManager.At(folders.Root, ".6edit-management.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        string marker = ModManager.At(folders.Root, Marker);
        var old = File.Exists(marker) ? ReadState(marker) : new(profile.Id, new(), new());
        if (old.LauncherId != profile.Id) throw new IOException("This mod folder belongs to another launcher.");
        if (!File.Exists(marker)) Write(marker, JsonSerializer.SerializeToUtf8Bytes(old));
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ModManager.FindFolder(profile) is { } vice) roots.Add("ViceHook", vice);
        if (ViseManager.FindRunnerFolder(profile) is { } runner)
        {
            roots.Add("VISE/plugins", LauncherMods.ViseSubfolder(runner, "plugins_dir", "plugins"));
            roots.Add("VISE/scripts", LauncherMods.ViseSubfolder(runner, "scripts_dir", "scripts"));
        }
        // Never deploy into our own library, nor overlap two runtime destinations.
        foreach (string target in roots.Values)
        {
            ModManager.CheckPath(target);
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            if (full.Equals(folders.Root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(folders.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                folders.Root.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The managed library and runtime mod folders must be separate.");
        }
        var nextHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<Change>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (slot, target) in roots)
        {
            string source = ModManager.At(folders.Root, slot);
            Directory.CreateDirectory(source);
            var runtime = Files(target, slot, token);
            var central = Files(source, slot, token);
            bool sameRoot = old.Roots.TryGetValue(slot, out string? previousRoot) && Path.GetFullPath(previousRoot).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
            // Adopt newly discovered runtime files and edits made outside 6edit.
            foreach (var (relative, bytes) in runtime)
            {
                string key = slot + "/" + relative, hash = Hash(bytes);
                string? previous = sameRoot && old.Hashes.TryGetValue(key, out string? last) ? last : null;
                bool present = central.TryGetValue(relative, out byte[]? managed);
                if (previous == hash) continue; // Includes an intentionally disabled/deleted central entry.
                if (present && Hash(managed!) != hash && (previous is null || Hash(managed!) != previous) || !present && previous is not null)
                    throw new IOException("Mod conflict: " + relative + " changed outside 6edit. Both copies were kept; resolve them before launching.");
                Write(ModManager.At(source, relative), bytes);
                central[relative] = bytes;
            }
            foreach (string relative in central.Keys.Union(runtime.Keys, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                string key = slot + "/" + relative;
                central.TryGetValue(relative, out byte[]? desired); runtime.TryGetValue(relative, out byte[]? current);
                string path = ModManager.At(target, relative);
                if (!destinations.Add(path)) throw new IOException("The launcher has overlapping mod deployment locations.");
                if (desired is not null) nextHashes.Add(key, Hash(desired));
                if (desired is null && current is not null && !(sameRoot && old.Hashes.ContainsKey(key)))
                    throw new IOException("An untracked runtime mod cannot be removed: " + relative);
                if ((desired is null) != (current is null) || desired is not null && current is not null && Hash(desired) != Hash(current))
                    changes.Add(new(path, current, desired));
            }
        }
        // Preflight all paths before any deployed file changes. Roll back an
        // interrupted/locked-file deployment rather than leaving half a toggle.
        foreach (var change in changes)
        {
            ModManager.CheckPath(change.Target);
            if (File.Exists(change.Target))
            {
                using var check = new FileStream(change.Target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                if (change.Before is null || Convert.ToHexString(SHA256.HashData(check)) != Hash(change.Before))
                    throw new IOException("A runtime mod changed during deployment. Refresh and try again.");
            }
            else if (change.Before is not null) throw new IOException("A runtime mod disappeared during deployment.");
        }
        var applied = new List<Change>();
        if (nextHashes.Count > MaxFiles) throw new InvalidDataException("The launcher has too many managed mod files.");
        try
        {
            foreach (var change in changes) { token.ThrowIfCancellationRequested(); Write(change.Target, change.After); applied.Add(change); }
            Write(marker, JsonSerializer.SerializeToUtf8Bytes(new State(profile.Id, roots, nextHashes)));
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var change in applied.AsEnumerable().Reverse())
                try { Write(change.Target, change.Before); } catch (Exception rollback) { errors.Add(rollback); }
            if (errors.Count > 1) throw new AggregateException("Mod deployment failed and some runtime copies could not be restored. The central library was kept.", errors);
            throw;
        }
        return folders;
    }

    public static IReadOnlyList<LocatedMod> Scan(ManagedLauncherModFolders folders)
    {
        var result = new List<LocatedMod>();
        foreach (string folder in new[] { folders.ViceHook, folders.Plugins, folders.Scripts })
            result.AddRange(ModManager.Scan(folder).Where(m => folder == folders.Scripts ? m.Type == "VISE script" : m.Type != "VISE script")
                .Select(m => new LocatedMod(folder, folder == folders.Plugins ? m with { Type = "VISE plugin" } : m)));
        return result.OrderBy(m => m.Mod.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
