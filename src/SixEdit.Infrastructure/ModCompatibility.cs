using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record CompatibilityCheck(string Subject, string State, string Detail)
{
    public override string ToString() => $"{Subject}: {State}\n{Detail}";
}
public sealed record ModCompatibilityReport(IReadOnlyList<CompatibilityCheck> Checks, ModInstallPlan? Plan, IReadOnlyDictionary<string, string>? DependencyHashes = null)
{
    public bool Blocked => Checks.Any(c => c.State is "Missing" or "Incompatible" or "Unsupported" or "Blocked");
    public bool HasUnknowns => Checks.Any(c => c.State == "Unknown");
}

public static class ModCompatibility
{
    internal static bool HasExport(byte[] bytes, string name) => Inspect(bytes).Exports.Contains(name);
    internal static bool HasImport(byte[] bytes, string library) => Inspect(bytes).Imports.Any(i => i.Library.Equals(library, StringComparison.OrdinalIgnoreCase));
    private sealed record Import(string Library, IReadOnlyList<string> Functions);
    private sealed record NativeInfo(IReadOnlyList<Import> Imports, IReadOnlySet<string> Exports, bool Managed);

    // Inspect PE headers, imports and exports as bytes. Never load a mod DLL.
    private static NativeInfo Inspect(byte[] bytes)
    {
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        var header = pe.PEHeaders.PEHeader;
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || header?.Magic != PEMagic.PE32Plus)
            throw new InvalidDataException("This binary is not a Windows x64 module.");
        int Offset(uint address, int size = 1)
        {
            foreach (var section in pe.PEHeaders.SectionHeaders)
            {
                long offset = address - (long)section.VirtualAddress + section.PointerToRawData;
                if (address >= section.VirtualAddress && address - (long)section.VirtualAddress + size <= section.SizeOfRawData && offset >= 0 && offset + size <= bytes.Length)
                    return (int)offset;
            }
            throw new InvalidDataException("A native import/export address is invalid.");
        }
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at, 4));
        string Text(uint address)
        {
            int offset = Offset(address), end = Array.IndexOf(bytes, (byte)0, offset, Math.Min(1024, bytes.Length - offset));
            if (end < 0) throw new InvalidDataException("A native dependency name is invalid.");
            return Encoding.ASCII.GetString(bytes, offset, end - offset);
        }
        var imports = new List<Import>();
        void Table(DirectoryEntry directory, bool delayed)
        {
            if (directory.Size == 0 || directory.RelativeVirtualAddress == 0) return;
            int size = delayed ? 32 : 20;
            for (int i = 0; i < Math.Min(4096, directory.Size / size); i++)
            {
                int at = Offset((uint)(directory.RelativeVirtualAddress + i * size), size);
                if (bytes.AsSpan(at, size).IndexOfAnyExcept((byte)0) < 0) break;
                if (delayed && (U32(at) & 1) == 0) throw new InvalidDataException("A legacy delay-load table cannot be verified.");
                uint name = U32(at + (delayed ? 4 : 12));
                uint thunk = U32(at + (delayed ? 16 : 0));
                if (thunk == 0) thunk = U32(at + (delayed ? 12 : 16));
                var functions = new List<string>();
                for (int n = 0; n < 65536; n++)
                {
                    ulong value = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(Offset(thunk + (uint)n * 8, 8), 8));
                    if (value == 0) break;
                    functions.Add((value & 0x8000000000000000) != 0 ? "#" + (value & 0xffff) : Text(checked((uint)value + 2)));
                }
                imports.Add(new(Text(name), functions));
            }
        }
        Table(header.ImportTableDirectory, false);
        Table(header.DelayImportTableDirectory, true);
        var exports = new HashSet<string>(StringComparer.Ordinal);
        var exportDirectory = header.ExportTableDirectory;
        if (exportDirectory.RelativeVirtualAddress != 0 && exportDirectory.Size >= 40)
        {
            int at = Offset((uint)exportDirectory.RelativeVirtualAddress, 40);
            uint count = U32(at + 24), names = U32(at + 32);
            uint ordinalBase = U32(at + 16), functions = U32(at + 20), table = U32(at + 28);
            if (count > 65536 || functions > 65536) throw new InvalidDataException("Too many exported functions.");
            for (uint n = 0; n < functions; n++)
                if (U32(Offset(table + n * 4, 4)) != 0) exports.Add("#" + (ordinalBase + n));
            for (uint n = 0; n < count; n++) exports.Add(Text(U32(Offset(names + n * 4, 4))));
        }
        return new(imports, exports, pe.PEHeaders.CorHeader is not null);
    }

    private static Version? FileVersion(string file)
    {
        ModManager.CheckPath(file);
        if (!File.Exists(file)) return null;
        return Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion, out var version) ? NormalVersion(version) : null;
    }
    private static Version NormalVersion(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
    private static string? EnabledFile(string folder, string name)
    {
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        string file = Path.Combine(folder, name);
        ModManager.CheckPath(file);
        if (!File.Exists(file) || File.Exists(file + ".disabled") || File.Exists(file + ".off")) return null;
        return file;
    }
    private static bool Contains(string text, string expression) => Regex.IsMatch(text, expression, RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    public static string? FindGameImage(GameLaunchProfile launcher)
    {
        string[] bases = [launcher.WorkingDirectory, Path.Combine(launcher.WorkingDirectory, "game"),
            Path.Combine(launcher.WorkingDirectory, "..", "game"), Path.GetDirectoryName(launcher.Executable)!];
        return bases.Select(b => Path.GetFullPath(Path.Combine(b, "game_scarlett_master.exe"))).Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(File.Exists);
    }

    public static ModCompatibilityReport Review(GameLaunchProfile launcher, string folder, CatalogueDetails details, CatalogueVariant variant,
        byte[]? package = null, string? gameImage = null)
    {
        ModManager.CheckPath(folder);
        var checks = new List<CompatibilityCheck>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string subject, string state, string detail) => checks.Add(new(subject, state, detail));
        string siteNotes = details.Mod.Name + "\n" + details.Description;
        foreach (var reference in new[] { ("249868", "ViceHook"), ("249494", "VISE"), ("249734", "ScriptHook VI") })
            siteNotes = siteNotes.Replace("[lcmod=" + reference.Item1 + "]", reference.Item2, StringComparison.OrdinalIgnoreCase);
        string notes = siteNotes;
        Dictionary<string, byte[]>? rawPackage = null;
        if (package is not null)
        {
            if (variant.Sha256 is not null && !ModManager.Hash(package).Equals(variant.Sha256, StringComparison.OrdinalIgnoreCase))
            { Add("Archive checksum", "Blocked", "This package does not match the selected variant."); return new(checks, null); }
            try
            {
                rawPackage = ModManager.ReadArchive(package);
                foreach (var readme in rawPackage.Where(p => p.Value.Length <= 256 * 1024 &&
                    Contains(Path.GetFileName(p.Key), @"^(readme|install|requirements|manifest)[^/]*\.(txt|md|ini)$")).Take(20))
                {
                    string text = Encoding.UTF8.GetString(readme.Value);
                    notes += "\n" + text;
                    Add("Package instructions: " + readme.Key, "Unknown", text.Length > 2000 ? text[..2000] + "\n… See the archive for the complete instructions." : text);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            { Add("Package checks", "Unsupported", ex.Message); return new(checks, null); }
        }
        var installed = ModManager.Scan(folder);
        var hook = EnabledFile(folder, "ViceHook.dll");
        var menu = EnabledFile(folder, "ViceMenu.asi");
        Version? hookVersion = hook is null ? null : FileVersion(hook);
        Version? menuVersion = menu is null ? null : FileVersion(menu);
        foreach (string? installedDependency in new[] { hook, menu })
            if (installedDependency is not null)
            {
                byte[] bytes = File.ReadAllBytes(installedDependency);
                hashes[installedDependency] = ModManager.Hash(bytes);
                try
                {
                    var native = Inspect(bytes);
                    bool valid = !native.Managed && (installedDependency != hook || native.Exports.Contains("getHookVersion"));
                    Add(Path.GetFileName(installedDependency) + " binary", valid ? "Checked" : "Incompatible",
                        valid ? "Enabled x64 native framework binary validated." : "This file is managed or does not expose the expected ViceHook API.");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or ArgumentException or OverflowException)
                { Add(Path.GetFileName(installedDependency) + " binary", "Incompatible", ex.Message); }
            }
        Add("Selected launcher", Directory.Exists(launcher.WorkingDirectory) && File.Exists(launcher.Executable) ? "Checked" : "Missing", launcher.Name);
        if (variant.Flagged) Add("Source security status", "Blocked", "LibertyCity flags this archive. Automatic installation is disabled.");
        Add("Published checksum", variant.Sha256 is null ? "Unknown" : "Checked", variant.Sha256 is null ? "No SHA-256 was published for this variant." : "The downloaded or selected file must match the selected variant's SHA-256.");
        Add("Archive format", variant.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "Checked" : "Unsupported", "The installer accepts ZIP packages; other archive formats require manual extraction.");

        bool vise = Contains(siteNotes, @"\bVISE\b") && !Contains(siteNotes, @"\bViceHook\b");
        foreach (var tool in new[] { ("VISE", vise), ("ScriptHook VI", Contains(notes, @"\bScriptHook\s*VI\b") && !Contains(notes, @"\bViceHook\b")),
            ("ReShade", Contains(notes, @"\bReShade\b|\.addon64\b")), ("Archive replacement tools", Contains(notes, @"\bvicerpf\b|\bOpenIV\b|replace[^.\n]{0,100}\.rpf\b")),
            ("Companion application or service", Contains(siteNotes, @"\bcompanion (program|app|application)\b|\bAPI key\b|\bOllama\b|\bPython\s*[23]?\b|\bNode\.js\b|\b\.NET\b")) })
            if (tool.Item2) Add(tool.Item1, "Unsupported", "This mod describes additional tooling or a different installation system. Review its author instructions; 6edit cannot configure or verify that tool automatically.");

        bool needsHook = Contains(notes, @"\bViceHook\b");
        if (needsHook) Add("ViceHook", hook is null ? "Missing" : "Checked", hook is null ? "Install and enable ViceHook before installing this mod." : "Enabled" + (hookVersion is null ? " (version unavailable)." : " v" + hookVersion));
        foreach (Match requirement in Regex.Matches(notes, @"ViceHook\s*(?:version\s*)?(\d+\.\d+(?:\.\d+)?)(?:\s*(?:to|[-–])\s*(\d+\.\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)))
        {
            var minimum = NormalVersion(Version.Parse(requirement.Groups[1].Value));
            var maximum = requirement.Groups[2].Success ? NormalVersion(Version.Parse(requirement.Groups[2].Value)) : null;
            Add("ViceHook version", hookVersion is null ? "Unknown" : hookVersion < minimum || maximum is not null && hookVersion > maximum ? "Incompatible" : "Checked",
                $"Author lists {minimum}" + (maximum is null ? " or newer; verify any exact-version/fork restrictions in the notes." : " to " + maximum) + $"; installed: {hookVersion?.ToString() ?? "unknown"}.");
        }
        // Explicit game-version declarations can be tested when a local image is
        // available. The PE timestamp below is the documented Xbox 1.0.2.1 build.
        if (Contains(notes, @"\b1\.0\.2\.1\b|1794606036"))
        {
            string? image = gameImage ?? FindGameImage(launcher);
            if (image is null) Add("Game build", "Unknown", "The author targets Xbox build 1.0.2.1. Choose game_scarlett_master.exe to verify its build; launcher version alone is not proof.");
            else
            {
                try
                {
                    ModManager.CheckPath(image);
                    using var input = File.OpenRead(image); using var pe = new PEReader(input);
                    bool matches = pe.PEHeaders.CoffHeader.TimeDateStamp == 1794606036 && pe.PEHeaders.CoffHeader.Machine == Machine.Amd64;
                    Add("Game build", matches ? "Checked" : "Incompatible", matches ? "Xbox 1.0.2.1 PE timestamp matches." : "The selected game executable does not match the author's documented build.");
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException) { Add("Game build", "Unknown", ex.Message); }
            }
        }
        else Add("Game build", "Unknown", "No reliably verifiable game-build requirement was identified in the author notes.");
        if (Contains(notes, @"\b(VODKA|larp|LarpCity|VIctory|darner)\b"))
        {
            string runtime = Path.GetFileNameWithoutExtension(launcher.Executable) + " " + launcher.Name;
            foreach (var pair in new[] { ("VODKA", "vodka.exe"), ("larp", "larp.exe"), ("darner", "darner.exe"), ("VIctory", "victory.exe") })
                if (File.Exists(Path.Combine(launcher.WorkingDirectory, pair.Item2)) || File.Exists(Path.Combine(launcher.WorkingDirectory, "bin", pair.Item2))) runtime += " " + pair.Item1;
            bool overlap = new[] { "vodka", "larp", "victory", "darner" }.Any(t => notes.Contains(t, StringComparison.OrdinalIgnoreCase) && runtime.Contains(t, StringComparison.OrdinalIgnoreCase));
            Add("Runtime", overlap ? "Checked" : "Unknown", overlap ? "The selected launcher's name or files match a runtime mentioned by the author. Runtime settings and patched forks still need review." : "The selected runtime could not be matched to the author's supported runtimes.");
        }
        var namedDependencies = Regex.Matches(details.Description, @"\[lcmod=(\d+)\]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)).Select(m => m.Groups[1].Value).Distinct().ToArray();
        if (namedDependencies.Length > 0) Add("Referenced tools/mods", "Unknown", "Review referenced LibertyCity files " + string.Join(", ", namedDependencies) + ". A reference alone does not establish that a dependency is installed.");
        if (Contains(notes, @"conflict|incompatib|install only one|requires? (?:a )?specific|fork"))
            Add("Author restrictions", "Unknown", "The author mentions conflicts, variants or a required fork. Review the complete source notes before installing.");
        foreach (var cpu in new[] { ("AVX2", System.Runtime.Intrinsics.X86.Avx2.IsSupported), ("AVX", System.Runtime.Intrinsics.X86.Avx.IsSupported), ("SSE4.2", System.Runtime.Intrinsics.X86.Sse42.IsSupported) })
            if (Contains(notes, @"\b" + Regex.Escape(cpu.Item1) + @"\b")) Add(cpu.Item1, cpu.Item2 ? "Checked" : "Incompatible", cpu.Item2 ? "Supported by this PC." : "Not supported by this PC.");
        if (Contains(notes, @"requires?\s+Windows\s*11")) Add("Windows 11", OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Checked" : "Incompatible", "The author requires Windows 11.");
        if (package is null) return new(checks, null);
        if (variant.Sha256 is not null && !ModManager.Hash(package).Equals(variant.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Add("Archive checksum", "Blocked", "This package does not match the selected variant."); return new(checks, null);
        }
        Add("Archive checksum", variant.Sha256 is null ? "Unknown" : "Checked", variant.Sha256 is null ? "Only a local SHA-256 is available; it does not authenticate the download." : "The archive matches the hash published for this exact variant.");
        ModInstallPlan? plan = null;
        try
        {
            var raw = rawPackage!;
            var files = raw;
            if (raw.Keys.Any(k => k.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)))
            {
                var outside = raw.Keys.Where(k => !k.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (outside.Any(k => k.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)))
                    Add("Runtime loader files", "Unsupported", "This package installs native files outside mods/. Those runtime loader changes need manual installation.");
                files = raw.Where(p => p.Key.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key[5..], p => p.Value, StringComparer.OrdinalIgnoreCase);
                if (outside.Length > 0) Add("Other package files", "Checked", $"{outside.Length} file(s) outside mods/ will be left out. No installer or script will run.");
            }
            if (!files.Keys.Any(k => !k.Contains('/') && (k.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))
            {
                string[] prefixes = files.Keys.Select(k => k.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (prefixes.Length == 1 && prefixes[0] != "scripts" && files.Keys.Any(k => k.StartsWith(prefixes[0] + "/", StringComparison.OrdinalIgnoreCase) &&
                    !k[(prefixes[0].Length + 1)..].Contains('/') && (k.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))))
                {
                    files = files.ToDictionary(p => p.Key[(prefixes[0].Length + 1)..], p => p.Value, StringComparer.OrdinalIgnoreCase);
                    Add("Package wrapper", "Checked", "The common " + prefixes[0] + "/ archive wrapper will be removed before installing into mods/.");
                }
            }
            var plugins = files.Where(p => !p.Key.Contains('/') && (p.Key.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || p.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))).ToArray();
            bool lua = files.Keys.Any(k => k.Equals("main.lua", StringComparison.OrdinalIgnoreCase) || k.EndsWith("/main.lua", StringComparison.OrdinalIgnoreCase));
            if (lua)
            {
                Add("ViceMenu Lua support", hook is null || menu is null ? "Missing" : menuVersion is null ? "Unknown" : menuVersion < new Version(0, 9, 0) ? "Incompatible" : "Checked",
                    $"Lua mods require enabled ViceHook and ViceMenu 0.9.0 or newer; ViceMenu: {menuVersion?.ToString() ?? (menu is null ? "not enabled" : "unknown version")}.");
                foreach (var ini in files.Where(p => p.Key.EndsWith("manifest.ini", StringComparison.OrdinalIgnoreCase)))
                {
                    string text = Encoding.UTF8.GetString(ini.Value);
                    var required = Regex.Match(text, @"(?im)^\s*min_vicehook\s*=\s*(\d+\.\d+(?:\.\d+)?)", RegexOptions.None, TimeSpan.FromSeconds(2));
                    if (required.Success)
                    {
                        var minimum = NormalVersion(Version.Parse(required.Groups[1].Value));
                        Add("Lua minimum ViceHook", hookVersion is null ? "Unknown" : hookVersion < minimum ? "Incompatible" : "Checked", "Required: " + minimum + "; installed: " + (hookVersion?.ToString() ?? "unknown"));
                    }
                    if (Contains(text, @"(?m)^\s*(dependencies|requires|min_game|min_vicemenu)\s*=")) Add("Lua manifest requirements", "Unknown", "The manifest declares additional requirements; review " + ini.Key + " in the package.");
                }
            }
            var inspected = new Dictionary<string, NativeInfo?>(StringComparer.OrdinalIgnoreCase);
            var systemLibraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            NativeInfo? Dependency(string library)
            {
                if (inspected.TryGetValue(library, out var cached)) return cached;
                byte[]? bytes = files.FirstOrDefault(p => !p.Key.Contains('/') && p.Key.Equals(library, StringComparison.OrdinalIgnoreCase)).Value;
                if (bytes is null)
                {
                    string? path = EnabledFile(folder, library);
                    foreach (string basis in new[] { launcher.WorkingDirectory, Path.Combine(launcher.WorkingDirectory, "bin"), Environment.GetFolderPath(Environment.SpecialFolder.System) })
                        path ??= EnabledFile(basis, library);
                    if (path is not null && new FileInfo(path).Length <= 128 * 1024 * 1024)
                    {
                        bytes = File.ReadAllBytes(path);
                        hashes[path] = ModManager.Hash(bytes);
                        if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.System) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) systemLibraries.Add(library);
                    }
                }
                return inspected[library] = bytes is null ? null : Inspect(bytes);
            }
            var pending = new Queue<(string Name, NativeInfo Info)>();
            foreach (var plugin in plugins)
            {
                var native = Inspect(plugin.Value);
                Add(plugin.Key + " architecture", native.Managed ? "Unsupported" : "Checked", native.Managed ? "Managed .NET plugins require a separate host which this installer does not configure." : "Windows x64 PE validated.");
                pending.Enqueue((plugin.Key, native));
            }
            var walked = new HashSet<string>(plugins.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
            while (pending.TryDequeue(out var plugin))
            {
                foreach (var import in plugin.Info.Imports)
                {
                    if (Contains(import.Library, @"^(api-ms-win-|ext-ms-win-)")) { Add(import.Library, "Checked", "Windows API-set dependency."); continue; }
                    var dependency = Dependency(import.Library);
                    if (dependency is null) { Add(import.Library, "Missing", "Required by " + plugin.Name + ". Install the required tool/runtime or enabled dependency first."); continue; }
                    var missing = import.Functions.Where(n => !n.StartsWith('#') && !dependency.Exports.Contains(n)).ToArray();
                    var ordinalMissing = import.Functions.Where(n => n.StartsWith('#') && !dependency.Exports.Contains(n)).ToArray();
                    Add(import.Library + " API", missing.Length > 0 ? "Incompatible" : "Checked", missing.Length > 0 ? "Missing exported functions: " + string.Join(", ", missing.Take(12)) : "Required named exports are present for " + plugin.Name + ".");
                    if (import.Functions.Any(n => n.StartsWith('#'))) Add(import.Library + " ordinals", ordinalMissing.Length == 0 ? "Checked" : "Incompatible",
                        ordinalMissing.Length == 0 ? "Required ordinal exports are present." : "Missing ordinal exports: " + string.Join(", ", ordinalMissing));
                    if (!systemLibraries.Contains(import.Library) && walked.Add(import.Library))
                    {
                        if (walked.Count > 128) Add("Dependency graph", "Unknown", "The non-system dependency graph exceeds the automatic inspection limit.");
                        else pending.Enqueue((import.Library, dependency));
                    }
                }
            }
            foreach (var existing in installed.Where(m => m.Enabled))
                if (plugins.Any(p => Path.GetFileName(p.Key).Equals(existing.Name, StringComparison.OrdinalIgnoreCase)))
                    Add("Existing " + existing.Name, "Checked", "This file will be compared and, if different, replaced only after review. The previous bytes will be retained.");
            if (Contains(notes, @"install only one"))
            {
                var alternatives = Regex.Matches(notes, @"\b([A-Za-z_][A-Za-z0-9_.-]*\.asi)\b", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string alternative in alternatives)
                    if (!plugins.Any(p => p.Key.Equals(alternative, StringComparison.OrdinalIgnoreCase)) && installed.Any(m => m.Enabled && m.Name.Equals(alternative, StringComparison.OrdinalIgnoreCase)))
                        Add("Exclusive variant", "Incompatible", alternative + " is enabled, but the author says to install only one edition. Disable that alternative first.");
            }
            // Keep the shared install validator authoritative for paths, ZIP
            // layout, architecture, executables, and bundled replacement hooks.
            plan = ModManager.PrepareImportFiles(folder, files, variant.FileName) with { Description = details.Mod.Name };
            foreach (var target in plan.Expected.Where(p => p.Value is not null))
            {
                string path = Path.Combine(folder, target.Key.Replace('/', Path.DirectorySeparatorChar));
                try { using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Add(target.Key + " availability", "Blocked", "The target is locked or not writable. Close the game and check permissions. " + ex.Message); }
            }
            long requiredBytes = plan.Files.Values.Sum(b => (long)b.Length) * 2;
            long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
            Add("Target disk space", free < requiredBytes ? "Blocked" : "Checked", $"Estimated staging/install space: {requiredBytes:N0} bytes. " + (free < requiredBytes ? "Not enough free space." : "Available space is sufficient."));
            Add("Install layout and file checks", "Checked", "Supported mod-folder layout; archive paths, duplicate entries, binaries and replacement targets validated.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or ArgumentException or OverflowException)
        { Add("Package checks", "Unsupported", ex.Message); }
        Add("Dynamic dependencies and gameplay", "Unknown", "Static checks cannot prove dynamically loaded dependencies, exact fork behaviour, key conflicts or in-game stability. Review the author notes and test offline.");
        return new(checks.Distinct().ToArray(), plan, hashes);
    }
}
