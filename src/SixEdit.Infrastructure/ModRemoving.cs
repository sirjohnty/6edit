using System.Text.Json;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

// Removes one installed mod. Files 6edit recorded for it go with it unless they were
// edited; everything removed is first copied to mod-history, as for an uninstall.
public sealed partial class ModManager
{
    private const long MaxRemoval = 512L * 1024 * 1024;

    private static string CanonicalPath(string path)
    {
        path = Regex.Replace(Path.GetFullPath(path), @"\.(?:disabled|off)$", "", RegexOptions.IgnoreCase);
        return path.Replace(@"\.disabled\", @"\", StringComparison.OrdinalIgnoreCase);
    }
    private static IEnumerable<string> LivePaths(string canonical) => new[] { canonical, canonical + ".off", canonical + ".disabled",
        Path.Combine(Path.GetDirectoryName(canonical)!, ".disabled", Path.GetFileName(canonical)) }.Where(File.Exists);

    // Mod receipts only; VISE itself is uninstalled from its own card. Paths are canonical.
    private List<(string Key, Dictionary<string, string> Files)> ModReceipts()
    {
        var result = new List<(string, Dictionary<string, string>)>();
        string history = Path.Combine(dataFolder, "mod-history"); CheckPath(history);
        if (!Directory.Exists(history)) return result;
        foreach (string operation in Directory.EnumerateDirectories(history).Take(10000))
            try
            {
                string receipt = At(operation, "installed.json");
                if (!File.Exists(receipt) || !File.Exists(At(operation, "complete.txt")) || new FileInfo(receipt).Length > 8 * 1024 * 1024) continue;
                var data = JsonSerializer.Deserialize<ModInstallReceipt>(File.ReadAllBytes(receipt));
                if (data is not { Schema: 1, Installed: not null } || ViseManager.IsInstall(data.Description)) continue;
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in data.Installed) files[CanonicalPath(At(data.Folder, file.Key))] = file.Value;
                result.Add((data.Folder + "|" + data.Description, files));
            }
            // An unreadable record only means those files are not recognized.
            catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException) { }
        return result;
    }

    public ModUninstallPlan PrepareRemoval(LocatedMod entry, string? runner)
    {
        if (!entry.CanRemove) throw new InvalidDataException("VISE's own files are removed with VISE.");
        if (entry.Mod.Type == ViseMods.ModType) return ViseMods.PrepareRemoval(entry.Folder, entry.Id!);
        CheckPath(entry.Folder);
        string target = At(entry.Folder, entry.Mod.Entry);
        bool package = entry.Mod.Type == VisePackages.ModType, asset = entry.Mod.Type is LauncherMods.AssetType or VisePatches.ModType;
        if (!asset && (!File.Exists(target) || FileHash(target) != entry.Mod.Hash)) throw new IOException("The mod changed. Refresh the list before removing it.");
        if (package) target = Path.GetDirectoryName(target)!;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry.Folder));
        if (runner is not null)
        {
            string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runner));
            if (target.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) root = parent;
        }
        var shared = runner is null ? new HashSet<string>() : ViseMods.Installed(runner).SelectMany(m => m.Files.Keys).Select(n => CanonicalPath(At(runner, n))).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string canonical = CanonicalPath(target);
        bool folder = Directory.Exists(target);
        bool Inside(string path) => path.Equals(canonical, StringComparison.OrdinalIgnoreCase) || folder && path.StartsWith(canonical + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var receipts = ModReceipts();
        // A mount such as mods/common is shared by several mods, so only its own contents are listed.
        var keys = entry.SharedFolder ? [] : receipts.Where(r => r.Files.Keys.Any(Inside)).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recorded = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var receipt in receipts.Where(r => keys.Contains(r.Key)))
            foreach (var file in receipt.Files)
            {
                if (!recorded.TryGetValue(file.Key, out var hashes)) recorded.Add(file.Key, hashes = new(StringComparer.OrdinalIgnoreCase));
                hashes.Add(file.Value);
            }

        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (folder)
            foreach (string file in Directory.EnumerateFiles(target, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None }))
            {
                live.Add(file);
                if (live.Count > MaxFiles) throw new InvalidDataException("This mod has too many files to remove here. Use Open mods folder.");
            }
        else live.Add(target);
        foreach (string path in recorded.Keys) live.UnionWith(LivePaths(path));
        // Kerosene is installed with VISE, so its companion files are in VISE's records.
        if (runner is not null && canonical.Equals(CanonicalPath(At(runner, ViseKerosene.Plugin)), StringComparison.OrdinalIgnoreCase))
        {
            string assets = Path.Combine(Path.GetDirectoryName(canonical)!, "Kerosene");
            var shipped = ShippedViseFiles(runner);
            if (Directory.Exists(assets))
                foreach (string file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
                    if (shipped.Contains(ShippedKey(Path.GetRelativePath(runner, file).Replace('\\', '/'), FileHash(file)))) live.Add(file);
        }

        var files = new List<ModRemoval>(); var kept = new List<string>();
        long total = 0;
        foreach (string path in live.Order(StringComparer.OrdinalIgnoreCase))
        {
            string key = CanonicalPath(path);
            if (shared.Contains(key) || !Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetRelativePath(root, path).Replace('\\', '/');
            CheckPath(path);
            if ((total += new FileInfo(path).Length) > MaxRemoval) throw new InvalidDataException("This mod is too large to back up. Remove it with Open mods folder instead.");
            string hash = FileHash(path);
            bool known = recorded.TryGetValue(key, out var hashes);
            // The chosen entry always goes. Its other files go only while they are as installed.
            if (package && recorded.Count > 0 && !known) { kept.Add(name + " (not installed with the mod)"); continue; }
            if (known && !hashes!.Contains(hash) && !(File.Exists(target) && key.Equals(canonical, StringComparison.OrdinalIgnoreCase))) { kept.Add(name + " (edited)"); continue; }
            files.Add(new(name, hash, null));
        }
        return new(root, "mod " + entry.Mod.Name, files, kept);
    }
}
