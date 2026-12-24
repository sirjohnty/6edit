using System.IO.Compression;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record ManagedMod(string Name, string Type, string Entry, bool Enabled, string Hash);
public sealed record ModInstallPlan(string Folder, IReadOnlyDictionary<string, byte[]> Files,
    IReadOnlyDictionary<string, string?> Expected, string Description)
{
    // Files an update no longer contains, and remarks for the install review.
    public IReadOnlyList<string> Obsolete { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
}

// Reads binaries as data only. No mod, installer or downloaded script is executed.
public sealed partial class ModManager(string dataFolder)
{
    private const int MaxBytes = 128 * 1024 * 1024, MaxFiles = 2048;
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string FileHash(string file) { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }

    public static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Choose a full local folder path.");
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new InvalidDataException("Use a local mods folder.");
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Mod management cannot follow linked files or folders.");
                if (!part.Equals(full, StringComparison.OrdinalIgnoreCase) && File.Exists(part))
                    throw new IOException("A mod folder path conflicts with an existing file.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static string At(string folder, string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(p => p is "" or "." or ".." || p.EndsWith(' ') || p.EndsWith('.') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(p, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("The mod package contains an unsafe file path.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A mod file escapes its folder.");
        CheckPath(path);
        return path;
    }

    public static string? FindFolder(GameLaunchProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.ModsDirectory)) { CheckPath(profile.ModsDirectory); return profile.ModsDirectory; }
        if (LauncherFolders.Configured(profile, "modsDir") is { } configured) return configured;
        string work = Path.GetFullPath(profile.WorkingDirectory);
        CheckPath(work);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string executable = Path.GetFileNameWithoutExtension(profile.Executable).ToLowerInvariant();
        var candidates = new List<string>();
        bool larp = executable == "larp" || File.Exists(Path.Combine(work, "bin", "larp.exe")) || File.Exists(Path.Combine(work, "larp.exe"));
        bool vodka = executable == "vodka" || File.Exists(Path.Combine(work, "vodka.exe"));
        if (larp || vodka)
        {
            string loader = executable is "larp" or "vodka" ? Path.GetDirectoryName(profile.Executable)! : work;
            if (new DirectoryInfo(loader).Name.Equals("bin", StringComparison.OrdinalIgnoreCase)) candidates.Add(Path.Combine(Directory.GetParent(loader)!.FullName, "mods"));
            candidates.Add(Path.Combine(loader, "mods"));
            if (larp && loader == work) candidates.Add(Path.Combine(work, "bin", "mods"));
            candidates.Add(Path.Combine(local, vodka ? "VODKA" : "larp", "mods"));
            if (Environment.GetEnvironmentVariable("LARP_MODS_DIR") is { Length: > 0 } custom && Path.IsPathFullyQualified(custom)) candidates.Add(custom);
        }
        else if (executable.Contains("victory") || executable == "foxhound") candidates.Add(Path.Combine(local, "victory", "mods"));
        else if (executable.Contains("darner")) candidates.Add(Path.Combine(Environment.GetEnvironmentVariable("DARNER_HOME") ?? Path.Combine(local, "darner"), "mods"));
        else
        {
            string existing = Path.Combine(work, "mods");
            if (Directory.Exists(existing)) candidates.Add(existing);
        }
        foreach (string candidate in candidates) CheckPath(candidate);
        var registered = candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(p => File.Exists(Path.Combine(p, "ViceHook.dll")) ||
            File.Exists(Path.Combine(p, "ViceHook.dll.disabled")) || File.Exists(Path.Combine(p, "ViceMenu.ini"))).ToArray();
        return registered.FirstOrDefault() ?? candidates.FirstOrDefault();
    }

    public static IReadOnlyList<ManagedMod> Scan(string folder)
    {
        CheckPath(folder);
        if (!Directory.Exists(folder)) return [];
        var result = new List<ManagedMod>();
        void Add(string file, string type, string name, bool disabledFolder = false)
        {
            CheckPath(file);
            if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("A mod entry is too large to inspect.");
            string entry = Path.GetRelativePath(folder, file).Replace('\\', '/');
            bool enabled = !disabledFolder && !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
            result.Add(new(name, type, entry, enabled, FileHash(file)));
        }
        int visited = 0;
        foreach (string file in Directory.EnumerateFiles(folder))
        {
            if (++visited > MaxFiles) throw new InvalidDataException("The mods folder contains too many entries.");
            string name = Path.GetFileName(file);
            string active = Regex.Replace(name, @"\.(disabled|off)$", "", RegexOptions.IgnoreCase);
            string ext = Path.GetExtension(active);
            if (ext.Equals(".asi", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                Add(file, ext.Equals(".asi", StringComparison.OrdinalIgnoreCase) ? "ASI plugin" : "DLL", active);
            else if (ext.Equals(".luau", StringComparison.OrdinalIgnoreCase))
                Add(file, "VISE script", active);
        }
        string disabled = At(folder, ".disabled");
        if (Directory.Exists(disabled))
            foreach (string file in Directory.EnumerateFiles(disabled))
            {
                if (++visited > MaxFiles) throw new InvalidDataException("The mods folder contains too many entries.");
                string name = Path.GetFileName(file);
                string extension = Path.GetExtension(name).ToLowerInvariant();
                if (extension is ".asi" or ".dll" or ".luau")
                    Add(file, extension == ".luau" ? "VISE script" : extension == ".asi" ? "ASI plugin" : "DLL", name, disabledFolder: true);
            }
        string scripts = At(folder, "scripts");
        if (Directory.Exists(scripts))
        {
            foreach (string directory in Directory.EnumerateDirectories(scripts))
            {
                CheckPath(directory);
                if (++visited > MaxFiles) throw new InvalidDataException("The mods folder contains too many entries.");
                foreach (string name in new[] { "main.lua", "main.lua.disabled", "main.lua.off" })
                {
                    string entry = Path.Combine(directory, name);
                    if (File.Exists(entry)) Add(entry, "Lua script", Path.GetFileName(directory));
                }
            }
        }
        return result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // VISE keeps switched-off files in a .disabled subfolder; other loaders use a suffix.
    public static void SetEnabled(string folder, ManagedMod mod, bool enabled, bool disabledFolder = false)
    {
        CheckPath(folder);
        using var ownership = new FileStream(At(folder, ".6edit-mods.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        string from = At(folder, mod.Entry);
        if (!File.Exists(from) || FileHash(from) != mod.Hash) throw new IOException("The mod changed. Refresh the list before changing it.");
        if (enabled == mod.Enabled) return;
        string active = Regex.Replace(mod.Entry, @"\.(disabled|off)$", "", RegexOptions.IgnoreCase);
        if (active.StartsWith(".disabled/", StringComparison.OrdinalIgnoreCase)) active = active[10..];
        if (!(active.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || active.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) ||
            !active.Contains('/') && active.EndsWith(".luau", StringComparison.OrdinalIgnoreCase) ||
            active.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) && active.EndsWith("/main.lua", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This file is not a managed mod entry.");
        string to = At(folder, enabled ? active : disabledFolder && !active.Contains('/') ? ".disabled/" + active : active + ".disabled");
        if (new[] { active, active + ".disabled", active + ".off", ".disabled/" + active }.Select(name => At(folder, name))
            .Any(path => !path.Equals(from, StringComparison.OrdinalIgnoreCase) && (File.Exists(path) || Directory.Exists(path))))
            throw new IOException("Both enabled and disabled copies exist. Resolve the duplicate before changing it.");
        using (new FileStream(from, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: false);
    }

    internal static FileStream Lock(string folder) => new(At(folder, ".6edit-mods.lock"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    internal static void CheckPayload(string name, byte[] bytes)
    {
        if (name.Split('/').Any(p => p.StartsWith(".6edit", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("The mod package contains an unsafe file path.");
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is ".exe" or ".bat" or ".cmd" or ".ps1" or ".sh" or ".lnk" or ".msi" or ".com")
            throw new InvalidDataException("The package includes an installer or executable. Choose the mod's files instead.");
        if (extension is ".dll" or ".asi") NativeImage(bytes);
    }

    internal static void NativeImage(byte[] bytes)
    {
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus ||
            !pe.PEHeaders.CoffHeader.Characteristics.HasFlag(Characteristics.Dll)) throw new InvalidDataException("Native mods must be 64-bit Windows DLLs or ASI plugins.");
    }

    public static Dictionary<string, byte[]> ReadArchive(byte[] bytes, int maxEntry = 64 * 1024 * 1024, long maxTotal = MaxBytes)
    {
        if (bytes.Length > maxTotal) throw new InvalidDataException("The package exceeds its size limit.");
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxFiles) throw new InvalidDataException("The package contains too many files.");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            _ = At(Path.GetTempPath(), entry.FullName);
            if ((entry.ExternalAttributes >> 16 & 0xf000) == 0xa000) throw new InvalidDataException("Mod packages cannot contain symbolic links.");
            total += entry.Length;
            if (entry.Length > maxEntry || total > maxTotal) throw new InvalidDataException("The expanded package exceeds its size limit.");
            using var input = entry.Open();
            var content = new byte[(int)entry.Length];
            input.ReadExactly(content);
            if (input.ReadByte() != -1 || !files.TryAdd(entry.FullName, content)) throw new InvalidDataException("The package contains duplicate or invalid files.");
        }
        return files;
    }

    public static ModInstallPlan PrepareImport(string folder, string file)
    {
        CheckPath(folder); CheckPath(file);
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("The package exceeds 128 MB.");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension == ".zip") files = ReadArchive(File.ReadAllBytes(file));
        else if (extension == ".lua")
        {
            string id = Path.GetFileNameWithoutExtension(file);
            files.Add($"scripts/{id}/main.lua", File.ReadAllBytes(file));
        }
        else if (extension is ".asi" or ".dll") files.Add(Path.GetFileName(file), File.ReadAllBytes(file));
        else throw new InvalidDataException("Choose an ASI plugin, DLL, Lua script or ZIP package.");
        return PrepareImportFiles(folder, files, Path.GetFileName(file));
    }

    public static ModInstallPlan PrepareImportFiles(string folder, IReadOnlyDictionary<string, byte[]> package, string description)
    {
        CheckPath(folder);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (package.Count > MaxFiles || package.Values.Sum(b => (long)b.Length) > MaxBytes) throw new InvalidDataException("The mod package exceeds its limits.");
        foreach (var entry in package)
        {
            _ = At(folder, entry.Key);
            if (!files.TryAdd(entry.Key, entry.Value)) throw new InvalidDataException("The mod package contains duplicate paths.");
        }
        bool luauPackage = files.Keys.Any(p => !p.Contains('/') && p.EndsWith(".luau", StringComparison.OrdinalIgnoreCase));
        if (!luauPackage && files.ContainsKey("main.lua"))
        {
            string id = Path.GetFileNameWithoutExtension(description);
            files = files.ToDictionary(p => $"scripts/{id}/{p.Key}", p => p.Value, StringComparer.OrdinalIgnoreCase);
        }
        else if (!luauPackage && !files.Keys.Any(p => !p.Contains('/') && (p.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) &&
            !files.Keys.Any(p => p.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) && p.EndsWith("/main.lua", StringComparison.OrdinalIgnoreCase)))
        {
            // A single Lua folder can be packaged without the scripts/ prefix.
            var roots = files.Keys.Select(p => p.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (roots.Length != 1 || !files.ContainsKey(roots[0] + "/main.lua"))
                throw new InvalidDataException("ZIP packages need root ASI/DLL files or scripts/<mod>/main.lua. Extract unfamiliar packages and choose their plugin directly.");
            files = files.ToDictionary(p => "scripts/" + p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        }
        foreach (var entry in files)
        {
            string name = entry.Key;
            _ = At(folder, name);
            if (name.Split('/').Any(p => p.StartsWith(".6edit", StringComparison.OrdinalIgnoreCase)) ||
                Path.GetFileName(name).Equals("ViceHook.dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Bundled replacement loaders are not imported. Choose a package without ViceHook.dll.");
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is ".exe" or ".bat" or ".cmd" or ".ps1" or ".lnk" or ".msi" or ".com")
                throw new InvalidDataException("The package includes an installer or executable. Choose the mod's files instead.");
            if (ext is ".dll" or ".asi") NativeImage(entry.Value);
        }
        // An update never silently re-enables a previously disabled entry.
        foreach (string key in files.Keys.ToArray())
            if (key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || key.EndsWith("/main.lua", StringComparison.OrdinalIgnoreCase) ||
                !key.Contains('/') && key.EndsWith(".luau", StringComparison.OrdinalIgnoreCase))
                foreach (string disabledName in new[] { key + ".disabled", key + ".off", ".disabled/" + key })
                    if (File.Exists(At(folder, disabledName)))
                    {
                        if (File.Exists(At(folder, key))) throw new IOException("Both enabled and disabled copies exist. Resolve the duplicate first.");
                        files.Add(disabledName, files[key]); files.Remove(key); break;
                    }
        return Prepare(folder, files, description);
    }

    internal static ModInstallPlan Prepare(string folder, Dictionary<string, byte[]> files, string description, Func<string, bool>? replaceIni = null, IReadOnlyList<string>? obsolete = null)
    {
        var expected = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in files.Keys.ToArray())
        {
            string target = At(folder, name);
            if (Directory.Exists(target)) throw new IOException("A mod file conflicts with an existing folder.");
            if (File.Exists(target) && Path.GetExtension(name).Equals(".ini", StringComparison.OrdinalIgnoreCase) && replaceIni?.Invoke(name) != true) { files.Remove(name); continue; }
            expected[name] = File.Exists(target) ? FileHash(target) : null;
            if (expected[name] == Hash(files[name])) { expected.Remove(name); files.Remove(name); }
        }
        foreach (string name in obsolete ?? []) expected[name] = FileHash(At(folder, name));
        return new(folder, files, expected, description) { Obsolete = obsolete ?? [] };
    }

    public static readonly IReadOnlyList<string> SettingsFiles = ["vise.ini", "plugins/vise-menu-settings.json", "plugins/vise-mnk.ini", "vise-vfs.ini", ViseKerosene.HookSettings, ViseKerosene.Settings];

    public static (string Text, string? Hash) ReadSettings(string folder, string name)
    {
        if (!SettingsFiles.Contains(name))
            throw new InvalidDataException("Choose a supported VISE settings file.");
        string path = At(folder, name);
        if (!File.Exists(path)) return ("", null);
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The settings file is too large to edit.");
        byte[] bytes = File.ReadAllBytes(path);
        string text = new System.Text.UTF8Encoding(false, true).GetString(bytes).TrimStart('\ufeff');
        return (text, Hash(bytes));
    }

    public static ModInstallPlan SettingsPlan(string folder, string name, string text, string? expectedHash)
    {
        _ = ReadSettings(folder, name);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) { using var json = JsonDocument.Parse(text); }
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException("The settings file is too large.");
        return new(folder, new Dictionary<string, byte[]> { [name] = bytes }, new Dictionary<string, string?> { [name] = expectedHash }, name);
    }

    internal static async Task<byte[]> BoundedRead(HttpResponseMessage response, int limit, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("The download exceeds its size limit.");
        using var input = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("The download exceeds its size limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        return output.ToArray();
    }

    public void Install(ModInstallPlan plan, CancellationToken token)
    {
        CheckPath(plan.Folder);
        if (plan.Files.Count == 0 && plan.Obsolete.Count == 0) return;
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(plan.Folder);
        using var ownership = new FileStream(At(plan.Folder, ".6edit-mods.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        void Verify()
        {
            foreach (string name in plan.Files.Keys.Concat(plan.Obsolete))
            {
                token.ThrowIfCancellationRequested();
                string target = At(plan.Folder, name);
                if (!plan.Expected.TryGetValue(name, out string? expected) ||
                    (File.Exists(target) ? FileHash(target) : null) != expected || Directory.Exists(target))
                    throw new IOException("The mods folder changed after review. Refresh and try again.");
            }
        }
        Verify();
        string operation = Path.Combine(dataFolder, "mod-history", Guid.NewGuid().ToString("N"));
        CheckPath(operation);
        Directory.CreateDirectory(operation);
        var originals = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in plan.Files.Keys.Concat(plan.Obsolete))
        {
            string path = At(plan.Folder, name);
            if (File.Exists(path))
            {
                using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                using var bytes = new MemoryStream(); locked.CopyTo(bytes);
                originals[name] = bytes.ToArray();
                string backup = At(operation, name);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.WriteAllBytes(backup, originals[name]!);
            }
            else originals[name] = null;
        }
        File.WriteAllText(Path.Combine(operation, "operation.json"), JsonSerializer.Serialize(new { plan.Folder, plan.Description, plan.Expected }));
        Verify();
        var written = new List<(string Name, string? Hash)>();
        try
        {
            foreach (var item in plan.Files)
            {
                token.ThrowIfCancellationRequested();
                string path = At(plan.Folder, item.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string stage = Path.Combine(Path.GetDirectoryName(path)!, ".6edit-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(item.Value); output.Flush(true); }
                    string hash = Hash(item.Value);
                    if (FileHash(stage) != hash) throw new IOException("A staged mod file failed verification.");
                    // Recheck immediately before atomic publication; never replace an
                    // unreviewed file that appeared while another file was written.
                    if ((File.Exists(path) ? FileHash(path) : null) != plan.Expected[item.Key]) throw new IOException("A mod file changed during installation.");
                    if (File.Exists(path)) File.Replace(stage, path, null); else File.Move(stage, path, overwrite: false);
                    written.Add((item.Key, hash));
                    if (FileHash(path) != hash) throw new IOException("An installed mod file failed verification.");
                }
                finally { if (File.Exists(stage)) File.Delete(stage); }
            }
            foreach (string name in plan.Obsolete)
            {
                string path = At(plan.Folder, name);
                if (FileHash(path) != plan.Expected[name]) throw new IOException("A mod file changed during installation.");
                File.Delete(path); written.Add((name, null));
            }
            File.WriteAllText(Path.Combine(operation, "installed.json"), JsonSerializer.Serialize(new ModInstallReceipt(1, Path.GetFullPath(plan.Folder), plan.Description,
                DateTimeOffset.UtcNow, plan.Files.ToDictionary(p => p.Key, p => Hash(p.Value)), plan.Expected)));
            File.WriteAllText(Path.Combine(operation, "complete.txt"), DateTimeOffset.UtcNow.ToString("O"));
        }
        catch
        {
            foreach (var item in written.AsEnumerable().Reverse())
            {
                string path = At(plan.Folder, item.Name);
                if ((File.Exists(path) ? FileHash(path) : null) != item.Hash) throw new IOException("Installation stopped after another program changed a file. Previous files are retained in " + Path.Combine(dataFolder, "mod-history") + ".");
                byte[]? original = originals[item.Name];
                if (original is null) File.Delete(path); else File.WriteAllBytes(path, original);
            }
            throw;
        }
    }
}
