using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record LocatedMod(string Folder, ManagedMod Mod, bool ViseFolder = false)
{
    public string? Id { get; init; }
    // Asset mods and libraries have no documented off state in VISE.
    public bool CanToggle { get; init; } = true;
    public bool CanRemove { get; init; } = true;
    public bool SharedFolder { get; init; }
    // VISE's in-game menu switches it, so the list shows no on/off state.
    public bool SwitchedInGame { get; init; }
    // Ships with VISE rather than being chosen by the user. Hidden from the list by default.
    public bool BuiltIn { get; init; }
}

// The UI combines loader locations without moving files or exposing required
// modules as separately runnable mods. VISE watches only top-level .luau files.
public static class LauncherMods
{
    public const string AssetType = "Asset mod", ComponentType = "VISE component";

    public static string ViseSubfolder(string runner, string key, string fallback)
    {
        ModManager.CheckPath(runner);
        string config = ModManager.At(runner, "vise.ini");
        string value = fallback, section = "vise"; // VISE reads keys above the first section as its own.
        if (File.Exists(config))
        {
            if (new FileInfo(config).Length > 1024 * 1024) throw new InvalidDataException("VISE settings are too large.");
            foreach (string raw in File.ReadLines(config))
            {
                int comment = raw.IndexOfAny([';', '#']);
                string line = (comment < 0 ? raw : raw[..comment]).Trim();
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

    public static IReadOnlyList<LocatedMod> Scan(string? modsFolder, string? runner, ISet<string>? shipped = null)
    {
        var result = new List<LocatedMod>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string folder, Func<ManagedMod, bool>? include = null, bool vise = false)
        {
            foreach (var mod in ModManager.Scan(folder))
                if ((include is null || include(mod)) && seen.Add(Path.GetFullPath(Path.Combine(folder, mod.Entry))))
                    result.Add(new(folder, mod, vise));
        }
        if (modsFolder is not null) Add(modsFolder, m => m.Type != "VISE script");
        if (runner is not null)
        {
            // An unreadable list must not hide everything else; Check VISE reports it.
            IReadOnlyList<ViseMod> vmods;
            try { vmods = ViseMods.Installed(runner); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { vmods = []; }
            var owned = vmods.SelectMany(m => m.Files.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in vmods)
                result.Add(new(runner, new(mod.Name + " (v" + mod.Version + ")", ViseMods.ModType, ViseMods.RecordName, ViseMods.Enabled(runner, mod) != false, ""), true)
                    { Id = mod.Id, CanToggle = ViseMods.Enabled(runner, mod) is not null });
            bool Loose(string folder, ManagedMod m) => !owned.Contains(ModManager.CanonicalEntry(Path.GetRelativePath(runner, Path.Combine(folder, m.Entry)).Replace('\\', '/')));
            string plugins = ViseSubfolder(runner, "plugins_dir", "plugins"), scripts = ViseSubfolder(runner, "scripts_dir", "scripts");
            Add(plugins, m => m.Type is "ASI plugin" or "DLL" && Loose(plugins, m), vise: true);
            Add(scripts, m => m.Type == "VISE script" && Loose(scripts, m), vise: true);
            // Kerosene comes with VISE too, but only when the user asks for it.
            bool BuiltIn(LocatedMod row)
            {
                string name = ModManager.CanonicalEntry(Path.GetRelativePath(runner, Path.Combine(row.Folder, row.Mod.Entry)).Replace('\\', '/'));
                return !name.Equals(ViseKerosene.Plugin, StringComparison.OrdinalIgnoreCase) && (shipped?.Contains(ModManager.ShippedKey(name, row.Mod.Hash)) == true ||
                    row.Mod is { Type: "VISE plugin" } && row.Mod.Name.Equals("hello.asi", StringComparison.OrdinalIgnoreCase));
            }
            for (int i = 0; i < result.Count; i++)
                if (result[i] is { ViseFolder: true, Mod.Type: "ASI plugin" or "DLL" } row)
                    result[i] = ViseImport.IsViseComponent(row.Mod.Name) ? row with { Mod = row.Mod with { Type = ComponentType }, CanRemove = false, BuiltIn = true } :
                        row with { Mod = row.Mod with { Type = ViseImport.PluginKind(File.ReadAllBytes(ModManager.At(row.Folder, row.Mod.Entry))) ?? row.Mod.Type } };
            for (int i = 0; i < result.Count; i++)
                if (result[i] is { ViseFolder: true, Id: null, BuiltIn: false } row && BuiltIn(row)) result[i] = row with { BuiltIn = true };
            result.AddRange(VisePackages.Scan(runner).Select(m => new LocatedMod(VisePackages.Root(runner), m, true)));
            result.AddRange(Assets(runner, owned));
        }
        return result.OrderBy(m => m.Mod.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // One row for each pack in mods/stream and mods/textures, and one for each overridden game mount.
    private static IEnumerable<LocatedMod> Assets(string runner, HashSet<string> owned)
    {
        string mods = ModManager.At(runner, "mods");
        if (!Directory.Exists(mods)) yield break;
        static bool Readme(string file) => Path.GetExtension(file).ToLowerInvariant() is ".txt" or ".md" or ".ini" || Path.GetFileName(file).Equals("readme", StringComparison.OrdinalIgnoreCase);
        bool Holds(string path) => (Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories) : [path])
            .Any(f => !owned.Contains(Path.GetRelativePath(runner, f).Replace('\\', '/')));
        foreach (string kind in new[] { "stream", "textures" })
        {
            string folder = ModManager.At(mods, kind);
            if (!Directory.Exists(folder)) continue;
            foreach (string path in Directory.EnumerateFileSystemEntries(folder).Take(2048))
                if ((Directory.Exists(path) || !Readme(path)) && Holds(path))
                    yield return new(runner, new(Path.GetFileName(path), AssetType, "mods/" + kind + "/" + Path.GetFileName(path), true, ""), true) { CanToggle = false };
        }
        foreach (string folder in VisePatches.Folders(runner))
        {
            string relative = Path.GetRelativePath(runner, folder).Replace('\\', '/');
            // mods/patches/ holds one folder for each mod; mods/<mod>/patches/ belongs to that mod.
            bool main = relative.Equals("mods/patches", StringComparison.OrdinalIgnoreCase);
            foreach (string path in main ? Directory.EnumerateFileSystemEntries(folder).Take(2048) : [folder])
            {
                string leaf = Path.GetFileName(path);
                string[] patches = Directory.Exists(path) ? VisePatches.Files(path).ToArray() : VisePatches.IsPatch(path) ? [path] : [];
                if (leaf.StartsWith('.') || !patches.Any(VisePatches.IsPatch) || !Holds(path)) continue;
                yield return new(runner, new(main ? leaf : Path.GetFileName(Path.GetDirectoryName(folder)!), VisePatches.ModType, relative + (main ? "/" + leaf : ""), true, ""), true)
                    { CanToggle = false, SwitchedInGame = patches.Any(VisePatches.SwitchedInGame) };
            }
        }
        foreach (string mount in ViseImport.Mounts)
            if (Directory.Exists(ModManager.At(mods, mount)) && Holds(ModManager.At(mods, mount)))
                yield return new(runner, new("Game file overrides (" + mount + ")", AssetType, "mods/" + mount, true, ""), true) { CanToggle = false, SharedFolder = true };
    }

    public static void SetEnabled(LocatedMod entry, bool enabled)
    {
        if (!entry.CanToggle) throw new InvalidDataException("VISE has no off switch for this mod. Remove it instead.");
        if (entry.Mod.Type == ViseMods.ModType) ViseMods.SetEnabled(entry.Folder, entry.Id!, enabled);
        else if (entry.Mod.Type == VisePackages.ModType) VisePackages.SetEnabled(entry.Folder, entry.Mod, enabled);
        else ModManager.SetEnabled(entry.Folder, entry.Mod, enabled, entry.ViseFolder);
    }
}
