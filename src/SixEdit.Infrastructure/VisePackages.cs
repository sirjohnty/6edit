using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

public sealed record VisePackage(string Id, string Name, string Entry, IReadOnlyList<string> Plugins, string? Version = null);

// A VISE package is one packages/<id>/ folder with a vise.mod.json manifest. It is
// installed, disabled and enabled as a whole, never split into loose scripts.
public static class VisePackages
{
    public const string ModType = "VISE package";
    private const string ManifestName = "vise.mod.json";
    private const int MaxFiles = 256, MaxBytes = 32 * 1024 * 1024;

    // VISE looks beside its configured scripts folder.
    public static string Root(string runner) => ModManager.At(Path.GetDirectoryName(LauncherMods.ViseSubfolder(runner, "scripts_dir", "scripts"))!, "packages");

    private static bool ValidId(string id) => Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z") && !id.EndsWith('.') && !id.Contains("..", StringComparison.Ordinal) &&
        !new[] { "lib", "examples" }.Contains(id, StringComparer.OrdinalIgnoreCase) &&
        !Regex.IsMatch(id, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)", RegexOptions.IgnoreCase);

    public static VisePackage ReadManifest(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0));
            var root = json.RootElement;
            if (root.GetProperty("schema").GetString() != "vise.mod.v1") throw new InvalidDataException("The VISE package uses an unsupported manifest.");
            string id = root.GetProperty("id").GetString() ?? "", entry = root.GetProperty("entry").GetString() ?? "";
            if (!ValidId(id)) throw new InvalidDataException("The VISE package has an invalid ID.");
            if (!entry.EndsWith(".luau", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The VISE package has no Luau entry script.");
            string? name = root.TryGetProperty("name", out var label) ? label.GetString() : null;
            string[] plugins = root.TryGetProperty("plugins", out var list) ? list.EnumerateArray().Select(p => p.GetString() ?? "").ToArray() : [];
            string? version = root.TryGetProperty("version", out var number) && number.ValueKind == JsonValueKind.String ? number.GetString() : null;
            return new(id, string.IsNullOrWhiteSpace(name) ? id : name.Trim(), entry, plugins, version is { Length: > 0 and <= 32 } ? version : null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException("The VISE package manifest is invalid.", ex); }
    }

    public static IReadOnlyList<ManagedMod> Scan(string runner)
    {
        string root = Root(runner);
        var result = new List<ManagedMod>();
        foreach (string prefix in new[] { "", ".disabled/" })
        {
            string parent = prefix.Length == 0 ? root : ModManager.At(root, ".disabled");
            if (!Directory.Exists(parent)) continue;
            foreach (string directory in Directory.EnumerateDirectories(parent).Take(2048))
            {
                string id = Path.GetFileName(directory);
                // VISE skips broken and linked packages too; one must not hide the others.
                try
                {
                    if (!ValidId(id)) continue;
                    string entry = prefix + id + "/" + ManifestName, manifest = ModManager.At(root, entry);
                    if (!File.Exists(manifest) || new FileInfo(manifest).Length > 1024 * 1024) continue;
                    byte[] bytes = File.ReadAllBytes(manifest);
                    var package = ReadManifest(bytes);
                    if (package.Id == id) result.Add(new(package.Name + (package.Version is null ? "" : " (v" + package.Version.TrimStart('v') + ")"), ModType, entry, prefix.Length == 0, ModManager.Hash(bytes)));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
        }
        return result;
    }

    public static void SetEnabled(string root, ManagedMod mod, bool enabled)
    {
        string manifest = ModManager.At(root, mod.Entry);
        if (!File.Exists(manifest) || ModManager.Hash(File.ReadAllBytes(manifest)) != mod.Hash) throw new IOException("The mod changed. Refresh the list before changing it.");
        if (enabled == mod.Enabled) return;
        string id = Path.GetFileName(Path.GetDirectoryName(manifest)!);
        string from = ModManager.At(root, mod.Enabled ? id : ".disabled/" + id), to = ModManager.At(root, enabled ? id : ".disabled/" + id);
        if (Directory.Exists(to) || File.Exists(to)) throw new IOException("Both enabled and disabled copies exist. Resolve the duplicate before changing it.");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    public static bool IsPackage(IEnumerable<string> names) => names.Any(n => Path.GetFileName(n).Equals(ManifestName, StringComparison.OrdinalIgnoreCase));
    public static bool IsPackageFile(string file)
    {
        ModManager.CheckPath(file);
        if (!Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        // Only the names matter here. Each importer applies its own limits to the contents.
        using var archive = ZipFile.OpenRead(file);
        return IsPackage(archive.Entries.Select(e => e.FullName));
    }

    private static bool Native(string name) => Path.GetExtension(name).ToLowerInvariant() is ".asi" or ".dll" or ".so";
    public static IReadOnlyList<string> NativeFiles(ModInstallPlan plan) => plan.Files.Keys.Where(Native).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public static ModInstallPlan PrepareImport(string runner, string file, ISet<string>? shipped = null)
    {
        var installed = ViseManager.Inspect(runner);
        if (!installed.Present) throw new InvalidDataException("Install VISE before adding VISE packages.");
        if (!installed.Packages) throw new InvalidDataException("This VISE version does not support packages. Update VISE first.");
        ModManager.CheckPath(file);
        if (new FileInfo(file).Length > 128 * 1024 * 1024) throw new InvalidDataException("The package exceeds 128 MB.");
        var archive = ModManager.ReadArchive(File.ReadAllBytes(file));
        var manifests = archive.Keys.Where(n => Path.GetFileName(n).Equals(ManifestName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length != 1) throw new InvalidDataException("Choose a ZIP that contains one VISE package.");
        string prefix = manifests[0][..^ManifestName.Length];
        // VISE's guide also allows one ZIP laid out like the runtime folder: packages/<id>/ beside mods/ and others.
        var others = archive.Where(p => !p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        if (others.Count > 0)
        {
            var layout = Regex.Match(prefix, @"\A(.*?)packages/[^/]+/\z", RegexOptions.IgnoreCase);
            string parent = layout.Groups[1].Value;
            if (!layout.Success || parent.Length > 0 && !parent.EndsWith('/') || others.Keys.Any(n => !n.StartsWith(parent, StringComparison.OrdinalIgnoreCase) || n[parent.Length..].StartsWith("packages/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The ZIP contains files outside the VISE package folder.");
            others = others.Select(p => (Name: p.Key[parent.Length..], p.Value)).Where(p => !ViseImport.Ignored(p.Name, p.Value)).ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
        }
        var files = archive.Where(p => p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key[prefix.Length..], p => p.Value, StringComparer.OrdinalIgnoreCase);
        var package = ReadManifest(files[ManifestName]);
        if (files.Count > MaxFiles || files.Values.Sum(b => (long)b.Length) > MaxBytes) throw new InvalidDataException("VISE packages are limited to 256 files and 32 MB.");
        if (!files.ContainsKey(package.Entry)) throw new InvalidDataException("The VISE package is missing its entry script.");
        foreach (string plugin in package.Plugins)
            if (!files.ContainsKey(plugin) || !Path.GetExtension(plugin).Equals(".asi", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The VISE package is missing a declared Windows plugin.");
        foreach (var item in files)
        {
            string name = Path.GetFileName(item.Key), extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension is ".exe" or ".bat" or ".cmd" or ".ps1" or ".lnk" or ".msi" or ".com") throw new InvalidDataException("The package includes an installer or executable.");
            if (new[] { "ViceHook.dll", "xinput1_4.dll", "vise_core.dll", "vise-menu.asi", "vise-luau.asi", "vise-vfs.asi", "vise-mnk.asi", "vise-textures.asi", "vise-console.asi" }.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("VISE packages cannot replace VISE or loader files.");
            if (extension is ".dll" or ".asi") ModManager.NativeImage(item.Value);
        }
        string root = Root(runner);
        bool active = Directory.Exists(ModManager.At(root, package.Id)), disabled = Directory.Exists(ModManager.At(root, ".disabled/" + package.Id));
        if (active && disabled) throw new IOException("Both enabled and disabled copies exist. Resolve the duplicate first.");
        // An update never silently re-enables a disabled package.
        string target = (disabled ? ".disabled/" : "") + package.Id + "/";
        var payload = files.ToDictionary(p => target + p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        if (others.Count == 0) return ModManager.Prepare(root, payload, "mod " + package.Name);
        var (all, notes) = ViseImport.Sort(runner, package.Id, others, shipped ?? new HashSet<string>());
        string folder = Path.GetRelativePath(runner, root).Replace('\\', '/') + "/";
        foreach (var item in payload)
            if (!all.TryAdd(folder + item.Key, item.Value)) throw new InvalidDataException("The mod contains conflicting files: " + item.Key);
        return ModManager.Prepare(runner, all, "mod " + package.Name) with { Notes = notes };
    }
}
