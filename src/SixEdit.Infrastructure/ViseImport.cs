using System.Text.Json;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

// Sorts a loose file or ZIP into the folders VISE reads: plugins/, scripts/ and mods/.
public static class ViseImport
{
    // vise-vfs streams these from mods/stream/. Its own documentation lists them.
    public static readonly string[] StreamExtensions = [".zft", ".zdr", ".ztd", ".zcd", ".zdd", ".zbn", ".zmap", ".ztyp", ".zmt", ".mrf", ".zfd", ".zmmd", ".awc", ".dat151"];
    public const string TextureExtension = ".dgtex";
    public static readonly string[] Mounts = ["common", "platform", "update", "g"];
    // VISE provides the hook and entry proxy, so copies bundled with a mod are left out.
    private static readonly string[] Supplied = ["ViceHook.dll", "xinput1_4.dll"];
    private static bool Has(string name, params string[] extensions) => extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    public static bool IsStreamAsset(string name) => Has(name, StreamExtensions);
    public static bool IsTexture(string name) => Has(name, TextureExtension);
    // VISE's own plugins are listed but only updated and removed with VISE.
    public static bool IsViseComponent(string name) => Regex.IsMatch(name, @"^vise-(?:menu|luau|vfs|mnk|textures|console)\.asi$", RegexOptions.IgnoreCase);
    private static bool Under(string name, params string[] folders) => folders.Any(f => name.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase));
    private static bool Document(string name) => !name.Contains('/') && (Has(name, ".md", ".url", ".pdf") ||
        Has(name, "", ".txt") && Regex.IsMatch(name, "^(?:readme|licen[cs]e|changelog|credits|install)", RegexOptions.IgnoreCase));

    private static Dictionary<string, byte[]> Unwrap(Dictionary<string, byte[]> files)
    {
        var known = Mounts.Concat(["plugins", "scripts", "mods", "stream", "packages", "patches"]);
        while (files.Count > 0 && files.Keys.All(k => k.Contains('/')))
        {
            string root = files.Keys.First().Split('/')[0];
            if (known.Contains(root, StringComparer.OrdinalIgnoreCase) || !files.Keys.All(k => Under(k, root))) break;
            files = files.ToDictionary(p => p.Key[(root.Length + 1)..], p => p.Value, StringComparer.OrdinalIgnoreCase);
        }
        return files;
    }

    public static ModInstallPlan Prepare(string runner, string file, ISet<string> shipped)
    {
        if (!ViseManager.Inspect(runner).Present) throw new InvalidDataException("Install VISE before adding mods to it.");
        ModManager.CheckPath(file);
        if (new FileInfo(file).Length > 256 * 1024 * 1024) throw new InvalidDataException("The mod exceeds 256 MB.");
        byte[] bytes = File.ReadAllBytes(file);
        var files = Has(file, ".zip") ? Unwrap(ModManager.ReadArchive(bytes, 128 * 1024 * 1024, 256 * 1024 * 1024)) :
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [Path.GetFileName(file)] = bytes };
        string title = VisePatches.IsPatch(file) ? Path.GetFileName(file)[..^VisePatches.Extension.Length] : Path.GetFileNameWithoutExtension(file);
        if (VisePackages.IsPackage(files.Keys)) throw new InvalidDataException("This is a VISE package and cannot be split into loose files.");
        var (final, notes) = Sort(runner, title, files, shipped);
        return ModManager.Prepare(runner, final, "mod " + title) with { Notes = notes };
    }

    // The launcher manifest VISE's packaging guide puts at the root of a mod ZIP. VISE does not load it.
    internal static bool IsModManifest(string name, byte[] bytes)
    {
        if (!name.Equals("mods.json", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var json = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.String && schema.GetString() == "vise.mod_package.v1";
        }
        catch (JsonException) { return false; }
    }
    internal static bool Ignored(string name, byte[] bytes) => Document(name) || IsModManifest(name, bytes);

    // Files by their path under the runtime folder, plus what the user should know about them.
    internal static (Dictionary<string, byte[]> Files, IReadOnlyList<string> Notes) Sort(string runner, string title, Dictionary<string, byte[]> files, ISet<string> shipped)
    {
        string pack = Regex.Replace(title, @"[^A-Za-z0-9._-]+", "-").Trim('.', '-');
        if (pack.Length == 0) pack = "mod";
        if (files.Keys.Any(k => Has(k, ".lua"))) throw new InvalidDataException("This is a Lua mod for another script extender. VISE runs Luau (.luau) scripts.");

        string pluginFolder = LauncherMods.ViseSubfolder(runner, "plugins_dir", "plugins"), scriptFolder = LauncherMods.ViseSubfolder(runner, "scripts_dir", "scripts");
        string Relative(string folder) => Path.GetRelativePath(runner, folder).Replace('\\', '/');
        string plugins = Relative(pluginFolder), scripts = Relative(scriptFolder);
        bool native = files.Keys.Any(k => Has(k, ".asi"));
        var patchFolders = files.Keys.Where(VisePatches.IsPatch).Select(k => k[..(k.LastIndexOf('/') + 1)]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool PatchFile(string name) => VisePatches.IsPatch(name) || VisePatches.IsPreset(name) && patchFolders.Contains(name[..(name.LastIndexOf('/') + 1)]);
        var targets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        foreach (var item in files)
        {
            string name = item.Key, leaf = Path.GetFileName(name);
            if (Supplied.Contains(leaf, StringComparer.OrdinalIgnoreCase)) { notes.Add(leaf + " was left out because VISE provides it."); continue; }
            if (Ignored(name, item.Value)) continue;
            if (Under(name, "mods/.vise_cache") || name.StartsWith("mods/.vise_presets.json", StringComparison.OrdinalIgnoreCase)) { notes.Add(name + " was left out because VISE writes it itself."); continue; }
            string target;
            if (Under(name, "plugins")) target = plugins + name[7..];
            else if (Under(name, "scripts")) target = scripts + name[7..];
            else if (Under(name, "mods/stream", "mods/textures") || Mounts.Any(m => Under(name, "mods/" + m))) target = name;
            else if (Under(name, "mods/patches") || PatchFile(name) && Regex.IsMatch(name, "^mods/[^/]+/patches/", RegexOptions.IgnoreCase)) target = name;
            else if (PatchFile(name) && !Under(name, "mods")) // Patches of one mod stay together, so two mods cannot overwrite each other.
                target = "mods/patches/" + (Under(name, "patches") && name.Split('/').Length > 2 ? name[8..] : pack + "/" + (Under(name, "patches") ? name[8..] : name));
            else if (Under(name, "mods")) target = Document(name[5..]) ? "" : plugins + name[4..]; // ViceHook-style ZIP; VISE loads those plugins from plugins/.
            else if (Under(name, "stream") && !native) target = "mods/" + name;
            else if (Has(name, StreamExtensions) && !native) target = "mods/stream/" + pack + "/" + name;
            else if (Has(name, TextureExtension) && !native) target = "mods/textures/" + pack + "/" + name;
            else if (Has(name, ".luau") && !name.Contains('/')) target = scripts + "/" + name;
            else if (native || Has(name, ".dll")) target = plugins + "/" + name;
            else throw new InvalidDataException("6edit does not know where VISE would load " + name + " from. Follow the mod author's instructions.");
            if (target.Length == 0) continue;
            ModManager.CheckPayload(name, item.Value);
            if (target.Equals("vise.ini", StringComparison.OrdinalIgnoreCase) || leaf.Equals("vise_core.dll", StringComparison.OrdinalIgnoreCase) ||
                IsViseComponent(leaf))
                throw new InvalidDataException("Mods cannot replace VISE's own files (" + leaf + ").");
            if (Under(target, "mods") && PatchFile(name) && VisePatches.Problem(name, item.Value) is { } problem) notes.Add("VISE will skip " + leaf + " because " + problem + ".");
            if (Under(target, "mods") && Path.Combine(runner, target).Length > 250) throw new InvalidDataException("VISE cannot load paths longer than 250 characters: " + target);
            if (target.StartsWith(plugins + "/", StringComparison.OrdinalIgnoreCase) && !target[(plugins.Length + 1)..].Contains('/') && Has(target, ".asi") && PluginKind(item.Value) is null)
                notes.Add(leaf + " does not look like a VISE, ViceHook or ScriptHook VI plugin, so VISE may not load it.");
            if (!targets.TryAdd(target, item.Value)) throw new InvalidDataException("The mod contains conflicting files: " + leaf);
        }
        void Needs(string plugin, string kind, Func<string, bool> wanted)
        {
            if (targets.Keys.Any(wanted) && !File.Exists(ModManager.At(pluginFolder, plugin))) notes.Add(kind + " need " + plugin + ", which is off or missing.");
        }
        Needs("vise-luau.asi", "Luau scripts", n => n.StartsWith(scripts + "/", StringComparison.OrdinalIgnoreCase) && Has(n, ".luau"));
        Needs("vise-textures.asi", "Texture mods", n => Under(n, "mods/textures"));
        Needs("vise-vfs.asi", "Tuning patches", VisePatches.IsPatch);
        Needs("vise-vfs.asi", "Asset mods", n => Under(n, "mods") && !Under(n, "mods/textures") && !PatchFile(n) && !Under(n, "mods/patches"));
        if (targets.Keys.Any(VisePatches.IsPatch) && !VisePatches.Supported(ViseManager.Inspect(runner).Version)) notes.Add("Tuning patches need VISE " + VisePatches.FirstVersion + " or newer. Update VISE to use them.");
        if (targets.Count == 0) throw new InvalidDataException("The mod has no files that VISE loads.");

        var owned = ViseMods.Installed(runner);
        var final = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in targets)
        {
            if (owned.FirstOrDefault(m => m.Files.ContainsKey(item.Key)) is { } mod) throw new IOException(item.Key + " belongs to the installed mod " + mod.Name + ".");
            // An update never silently re-enables a plugin or script that was switched off.
            string folder = item.Key[..(item.Key.LastIndexOf('/') + 1)], leaf = Path.GetFileName(item.Key);
            var live = new[] { item.Key, item.Key + ".disabled", item.Key + ".off", folder + ".disabled/" + leaf }.Where(n => File.Exists(ModManager.At(runner, n))).ToArray();
            if (live.Length > 1) throw new IOException("Both enabled and disabled copies of " + leaf + " exist. Resolve the duplicate first.");
            string name = live.Length == 1 ? live[0] : item.Key;
            if (live.Length == 1)
            {
                string hash = ModManager.Hash(File.ReadAllBytes(ModManager.At(runner, name)));
                if (hash != ModManager.Hash(item.Value) && shipped.Contains(ModManager.ShippedKey(name, hash))) throw new InvalidDataException("Mods cannot replace VISE's own files (" + item.Key + ").");
            }
            final.Add(name, item.Value);
        }
        return (final, notes.Distinct().ToArray());
    }

    // VISE loads its own plugins plus ViceHook and ScriptHook VI ones through its bridges.
    public static string? PluginKind(byte[] bytes)
    {
        try
        {
            if (ModCompatibility.HasExport(bytes, "vise_plugin_init")) return "VISE plugin";
            if (ModCompatibility.HasExport(bytes, "shvi_plugin_load")) return "ScriptHook VI plugin";
            return ModCompatibility.HasImport(bytes, "ViceHook.dll") ? "ViceHook plugin" : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or ArgumentException or OverflowException) { return null; }
    }
}
