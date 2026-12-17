using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record LocatedMod(string Folder, ManagedMod Mod);

// The UI combines loader locations without moving files or exposing required
// modules as separately runnable mods. VISE watches only top-level .luau files.
public static class LauncherMods
{
    public static string ViseSubfolder(string runner, string key, string fallback)
    {
        ModManager.CheckPath(runner);
        string config = ModManager.At(runner, "vise.ini");
        string value = fallback, section = "";
        if (File.Exists(config))
        {
            if (new FileInfo(config).Length > 1024 * 1024) throw new InvalidDataException("VISE settings are too large.");
            foreach (string raw in File.ReadLines(config))
            {
                string line = raw.Trim();
                if (line.StartsWith(';') || line.StartsWith('#')) continue;
                if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
                int equals = line.IndexOf('=');
                if (!section.Equals("vise", StringComparison.OrdinalIgnoreCase) || equals < 0 ||
                    !line[..equals].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                string candidate = line[(equals + 1)..].Trim().Replace('\\', '/');
                // Match the loader's safe relative-subdirectory requirement.
                if (candidate.Length == 0 || Path.IsPathRooted(candidate) ||
                    candidate.Split('/').Any(p => p is "" or "." or ".."))
                    throw new InvalidDataException("VISE's " + key + " must be a relative subfolder of the runtime.");
                value = candidate;
            }
        }
        return ModManager.At(runner, value);
    }

    public static IReadOnlyList<LocatedMod> Scan(string? modsFolder, string? runner)
    {
        var result = new List<LocatedMod>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string folder, Func<ManagedMod, bool>? include = null)
        {
            foreach (var mod in ModManager.Scan(folder))
                if ((include is null || include(mod)) && seen.Add(Path.GetFullPath(Path.Combine(folder, mod.Entry))))
                    result.Add(new(folder, mod));
        }
        if (modsFolder is not null) Add(modsFolder, m => m.Type != "VISE script");
        if (runner is not null)
        {
            Add(ViseSubfolder(runner, "plugins_dir", "plugins"), m => m.Type is "ASI plugin" or "DLL");
            Add(ViseSubfolder(runner, "scripts_dir", "scripts"), m => m.Type == "VISE script");
        }
        return result.OrderBy(m => m.Mod.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsViseScriptPackage(string file)
    {
        ModManager.CheckPath(file);
        if (Path.GetExtension(file).Equals(".luau", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        if (new FileInfo(file).Length > 128 * 1024 * 1024) throw new InvalidDataException("The package exceeds 128 MB.");
        return ModManager.ReadArchive(File.ReadAllBytes(file)).Keys.Any(IsScriptEntry);
    }

    private static bool IsScriptEntry(string name) => name.EndsWith(".luau", StringComparison.OrdinalIgnoreCase) &&
        (!name.Contains('/') || name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) && name.Count(c => c == '/') == 1);

    public static ModInstallPlan PrepareViseScriptImport(string runner, string file, string? destination = null)
    {
        ModManager.CheckPath(file);
        var installed = ViseManager.Inspect(runner);
        string plugins = ViseSubfolder(runner, "plugins_dir", "plugins");
        if (!installed.Enabled || !File.Exists(ModManager.At(plugins, "vise-luau.asi")))
            throw new InvalidDataException("Install and enable VISE with its Luau plugin before adding VISE scripts.");
        if (new FileInfo(file).Length > 128 * 1024 * 1024) throw new InvalidDataException("The package exceeds 128 MB.");
        Dictionary<string, byte[]> files;
        string extension = Path.GetExtension(file);
        if (extension.Equals(".luau", StringComparison.OrdinalIgnoreCase))
            files = new(StringComparer.OrdinalIgnoreCase) { [Path.GetFileName(file)] = File.ReadAllBytes(file) };
        else if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            files = ModManager.ReadArchive(File.ReadAllBytes(file));
        else throw new InvalidDataException("Choose a .luau script or a VISE script ZIP package.");
        var normalized = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in files)
        {
            string name = pair.Key.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ? pair.Key[8..] : pair.Key;
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Import native plugins separately from VISE script packages.");
            if (!normalized.TryAdd(name, pair.Value)) throw new InvalidDataException("The script package contains conflicting paths.");
        }
        if (!normalized.Keys.Any(p => !p.Contains('/') && p.EndsWith(".luau", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("VISE script packages need a top-level .luau entry or scripts/<name>.luau.");
        return ModManager.PrepareImportFiles(destination ?? ViseSubfolder(runner, "scripts_dir", "scripts"), normalized, Path.GetFileName(file));
    }
}
