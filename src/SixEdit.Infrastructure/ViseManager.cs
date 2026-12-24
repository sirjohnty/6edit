using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record ViseRelease(string Tag, string Name, Uri Download, string Sha256);
public sealed record ViseInstallation(string Folder, string? Version, bool Present, bool Enabled, bool MenuPresent, bool Packages = false, bool KerosenePresent = false, bool TurnedOff = false);

public sealed class ViseManager(HttpClient? client = null)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private HttpClient Client => client ?? Http;
    private static readonly string[] RunnerNames = ["larp.exe", "larpcity.exe", "vodka.exe", "victory.exe", "revictory.exe", "darner.exe", "foxhound.exe", "vesper.exe", "aura.exe", "jaxe.exe", "sousa.exe", "minixs.exe", "dilih.exe", "spirit.exe"];
    public static bool IsRunnerFolder(string folder)
    {
        ModManager.CheckPath(folder);
        return Directory.Exists(folder) && RunnerNames.Any(name => File.Exists(ModManager.At(folder, name)));
    }
    // Follows vise-manage's runner list, which excludes launchers, setup programs and updaters.
    private static readonly Regex KnownRunner = new(@"^(?:(?:larp|cnf-larp|aura|scarlett|thanos|kittygasm|dilih|jaxe|sousa|vodka|gimzzy|gimmzy|minixs|minivi|darner|victory|oceandrive|revictory|nvictory|flint-vi|pengvin).*|bandaid|clancy|ctavi|darlinglucia|fatality|justcity|kestrel-next|kovak|leila|leonida|palmline|port|ravana|revive-runtime|sixmoon|vivid|xcl|whiskey|vice-tay|vesper|foxhound|ditto|xmem|xmem-win|vice)\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NotRunner = new("setup|install|^unins|crash|updat|launcher|helper|^larpgpufixer", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool IsRunnerName(string name) => RunnerNames.Contains(name, StringComparer.OrdinalIgnoreCase) || KnownRunner.IsMatch(name) && !NotRunner.IsMatch(name);
    private static bool HasKnownRunner(string folder)
    {
        ModManager.CheckPath(folder);
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.exe").Any(file => IsRunnerName(Path.GetFileName(file)));
    }
    public static string? FindRunnerFolder(GameLaunchProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.ViseDirectory))
        {
            ModManager.CheckPath(profile.ViseDirectory);
            if (!Directory.Exists(profile.ViseDirectory)) throw new DirectoryNotFoundException("The configured VISE runtime folder is missing.");
            return profile.ViseDirectory;
        }
        if (IsRunnerName(Path.GetFileName(profile.Executable)) && File.Exists(profile.Executable))
        {
            string direct = Path.GetDirectoryName(profile.Executable)!; ModManager.CheckPath(direct); return direct;
        }
        // Launchers with a launcher-config.json name their own runner there, whatever it is called.
        if (LauncherFolders.Configured(profile, "larpExe") is { } runner && Path.GetExtension(runner).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(runner) &&
            !NotRunner.IsMatch(Path.GetFileName(runner)) && !Path.GetFileName(runner).StartsWith("game_", StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(runner);
        var candidates = new[] { "", "bin", "engine", "target/release", "target/diag" }.Select(p => Path.GetFullPath(Path.Combine(profile.WorkingDirectory, p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var exact = candidates.Where(IsRunnerFolder).ToArray();
        candidates = exact.Length > 0 ? exact : candidates.Where(HasKnownRunner).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }
    public static ViseInstallation Inspect(string folder)
    {
        ModManager.CheckPath(folder);
        bool core = File.Exists(ModManager.At(folder, "vise_core.dll"));
        bool proxy = File.Exists(ModManager.At(folder, "xinput1_4.dll"));
        bool off = File.Exists(ModManager.At(folder, "xinput1_4.dll.off")) || File.Exists(ModManager.At(folder, "xinput1_4.dll.disabled"));
        string manifest = ModManager.At(folder, "vise-bundle.json");
        string? version = null;
        bool packages = false;
        if (File.Exists(manifest))
        {
            if (new FileInfo(manifest).Length > 1024 * 1024) throw new InvalidDataException("The installed VISE manifest is too large.");
            using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
            if (json.RootElement.GetProperty("schema").GetString() != "vise.bundle_manifest.v1") throw new InvalidDataException("Unsupported installed VISE manifest.");
            version = json.RootElement.GetProperty("version").GetString();
            // Package support is advertised here; VISE says not to infer it from the version.
            packages = json.RootElement.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array &&
                features.EnumerateArray().Any(f => f.ValueKind == JsonValueKind.String && f.GetString() == "packages");
        }
        bool Plugin(string plugin) => ModManager.Aliases(plugin).Any(name => File.Exists(ModManager.At(folder, name)));
        bool menu = Plugin("plugins/vise-menu.asi"), kerosene = Plugin(ViseKerosene.Plugin);
        return new(folder, version, core || version is not null || off && File.Exists(manifest), core && proxy && !off && LooksLikeViseProxy(ModManager.At(folder, "xinput1_4.dll")), menu, packages, kerosene, core && off && !proxy);
    }

    private static bool LooksLikeViseProxy(string file)
    {
        if (!File.Exists(file) || new FileInfo(file).Length > 128 * 1024 * 1024) return false;
        byte[] bytes = File.ReadAllBytes(file);
        return IsViseProxy(bytes);
    }

    internal static bool IsViseProxy(byte[] bytes)
    {
        try { ModManager.NativeImage(bytes); } catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException) { return false; }
        string text = Encoding.ASCII.GetString(bytes);
        return (text.Contains("vise_core.dll", StringComparison.OrdinalIgnoreCase) || Encoding.Unicode.GetString(bytes).Contains("vise_core.dll", StringComparison.OrdinalIgnoreCase)) &&
            text.Contains("vise_core_bootstrap", StringComparison.Ordinal);
    }

    // VISE's documented switch: the entry proxy is renamed and everything else stays in place.
    public static void SetEnabled(string folder, bool enabled)
    {
        ModManager.CheckPath(folder);
        using var ownership = ModManager.Lock(folder);
        string active = ModManager.At(folder, "xinput1_4.dll");
        if (!File.Exists(ModManager.At(folder, "vise_core.dll"))) throw new IOException("VISE is incomplete. Choose Reinstall VISE first.");
        string[] off = new[] { active + ".off", active + ".disabled" }.Where(File.Exists).ToArray();
        if (off.Length > 1 || off.Length == 1 && File.Exists(active)) throw new IOException("Both enabled and disabled copies of xinput1_4.dll exist. Resolve the duplicate first.");
        if (enabled == File.Exists(active)) return;
        string from = enabled ? off.FirstOrDefault() ?? throw new IOException("VISE's xinput1_4.dll is missing. Choose Reinstall VISE first.") : active;
        if (!LooksLikeViseProxy(from)) throw new IOException("xinput1_4.dll belongs to another loader and was left alone.");
        using (new FileStream(from, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        File.Move(from, enabled ? active : active + ".off", overwrite: false);
    }

    internal static bool Enabled(string path) => File.Exists(path) && !File.Exists(path + ".off") && !File.Exists(path + ".disabled");
    public static IReadOnlyList<string> CoexistenceWarnings(string? runnerFolder, string? modsFolder, bool installingKerosene = false, string? installing = null)
    {
        var warnings = new List<string>();
        var folders = new List<string>();
        if (modsFolder is not null) folders.Add(modsFolder);
        if (runnerFolder is not null)
        {
            folders.Add(runnerFolder); folders.Add(Path.Combine(runnerFolder, "mods"));
            if (new DirectoryInfo(runnerFolder).Name.Equals("bin", StringComparison.OrdinalIgnoreCase)) folders.Add(Path.Combine(Directory.GetParent(runnerFolder)!.FullName, "mods"));
        }
        bool hook = false, menu = false, kerosene = false;
        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string hookPath = ModManager.At(folder, "ViceHook.dll");
            if (Enabled(hookPath))
            {
                bool bridge;
                try
                {
                    if (new FileInfo(hookPath).Length > 128 * 1024 * 1024) throw new InvalidDataException("The hook binary is too large.");
                    bridge = ModCompatibility.HasExport(File.ReadAllBytes(hookPath), "vise_compat_vicehook_init");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or ArgumentException or OverflowException) { bridge = false; }
                hook |= !bridge;
            }
            kerosene |= Enabled(ModManager.At(folder, "Kerosene.asi"));
            menu |= Enabled(ModManager.At(folder, "ViceMenu.asi")) || Enabled(ModManager.At(folder, "plugins/ViceMenu.asi"));
        }
        // From 0.9.9 VISE hands compatible plugins to a ViceHook that loaded first.
        bool shares = Shares(installing ?? (runnerFolder is null ? null : Inspect(runnerFolder).Version));
        if (hook || menu)
            warnings.Add("Standalone " + (hook && menu ? "ViceHook and ViceMenu are" : hook ? "ViceHook is" : "ViceMenu is") +
                " already in this launcher's folders. " + (shares ? "VISE can run beside another ViceHook, but some plugins may be skipped." : "VISE runs ViceHook plugins through its own bridge, and two hooks can conflict.") +
                " 6edit leaves the other one alone and does not support it, so turn it off if VISE or its menu does not appear.");
        if (installingKerosene && kerosene)
            warnings.Add("Kerosene is already in this launcher's mods folder. Two copies can conflict, so disable that one if you install the copy bundled with VISE.");
        if (installingKerosene && runnerFolder is not null && OverlayDisabled(runnerFolder))
            warnings.Add("The VISE overlay is turned off for this launcher, so Kerosene will not be visible. Set enable_overlay = true in vise.ini to use it.");
        if (runnerFolder is not null && File.Exists(ModManager.At(runnerFolder, "xinput1_4.dll")) && !LooksLikeViseProxy(ModManager.At(runnerFolder, "xinput1_4.dll")))
            warnings.Add(CanChain(runnerFolder)
                ? "Another xinput1_4.dll is already beside the runner. It will be kept as xinput1_4_orig.dll, which VISE loads after itself. A copy is also retained in 6edit's mod history."
                : "Another xinput1_4.dll is already beside the runner. VISE must replace that entry proxy, which can disable the existing loader. Its original bytes will be retained in 6edit's mod history. Cancel if you need that loader.");
        return warnings;
    }

    internal static bool Shares(string? version) => version is not null && !FrameworkUpdateChecker.IsNewer(version, "0.9.9");

    internal static bool OverlayDisabled(string folder)
    {
        string config = ModManager.At(folder, "vise.ini");
        return File.Exists(config) && new FileInfo(config).Length <= 1024 * 1024 &&
            Regex.IsMatch(File.ReadAllText(config), @"^[ \t]*(?:enable_overlay|overlay_enabled)[ \t]*=[ \t]*(?:false|0|no|off)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    }

    // VISE chains a proxy named xinput1_4_orig.dll, but refuses one that is VISE itself.
    private static bool CanChain(string folder)
    {
        string live = ModManager.At(folder, "xinput1_4.dll"), original = ModManager.At(folder, "xinput1_4_orig.dll");
        if (!File.Exists(live) || File.Exists(original) || Directory.Exists(original) || new FileInfo(live).Length > 64 * 1024 * 1024) return false;
        byte[] bytes = File.ReadAllBytes(live);
        try { ModManager.NativeImage(bytes); } catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException) { return false; }
        return !Encoding.ASCII.GetString(bytes).Contains("vise_", StringComparison.OrdinalIgnoreCase) &&
            !Encoding.Unicode.GetString(bytes).Contains("vise_core", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ViseRelease> LatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/letilav0/VISE/releases/latest");
        request.Headers.UserAgent.ParseAdd(AppVersion.UserAgent);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await ModManager.BoundedRead(response, 2 * 1024 * 1024, token));
        var root = json.RootElement;
        string tag = root.GetProperty("tag_name").GetString()!;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() || !Regex.IsMatch(tag, @"^v?\d+(?:\.\d+){1,3}$")) throw new InvalidDataException("No stable VISE release was found.");
        string name = "VISE-Runner-Bundle-" + tag.TrimStart('v') + "-windows-x64.zip";
        var asset = root.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("name").GetString() == name);
        var download = new Uri(asset.GetProperty("browser_download_url").GetString()!);
        string prefix = $"https://github.com/letilav0/VISE/releases/download/{tag}/";
        if (download.AbsoluteUri != prefix + name) throw new InvalidDataException("The VISE download is not from the official repository.");
        string? digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
        string hash;
        if (digest is not null && Regex.IsMatch(digest, @"^sha256:[a-fA-F0-9]{64}$")) hash = digest[7..];
        else
        {
            using var sumsResponse = await Client.GetAsync(prefix + "SHA256SUMS.txt", HttpCompletionOption.ResponseHeadersRead, token);
            sumsResponse.EnsureSuccessStatusCode();
            string sums = Encoding.UTF8.GetString(await ModManager.BoundedRead(sumsResponse, 65536, token));
            var match = Regex.Match(sums, @"(?m)^([a-fA-F0-9]{64})\s+\*?" + Regex.Escape(name) + @"\r?$", RegexOptions.None, TimeSpan.FromSeconds(2));
            if (!match.Success) throw new InvalidDataException("The VISE release checksum is unavailable.");
            hash = match.Groups[1].Value;
        }
        return new(tag, name, download, hash.ToUpperInvariant());
    }
    public async Task<byte[]> DownloadAsync(ViseRelease release, CancellationToken token)
    {
        if (release.Download.AbsoluteUri != $"https://github.com/letilav0/VISE/releases/download/{release.Tag}/{release.Name}") throw new InvalidDataException("Invalid VISE download address.");
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Download);
        request.Headers.UserAgent.ParseAdd(AppVersion.UserAgent);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await ModManager.BoundedRead(response, 64 * 1024 * 1024, token);
        if (!ModManager.Hash(bytes).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The VISE download failed SHA-256 verification. Nothing was installed.");
        return bytes;
    }

    public static ModInstallPlan PrepareInstall(string folder, byte[] zip, ViseRelease release, bool includeMenu, ISet<string>? shipped = null, bool includeKerosene = false)
    {
        ModManager.CheckPath(folder);
        if (!ModManager.Hash(zip).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The VISE archive does not match the verified release.");
        var archive = ModManager.ReadArchive(zip);
        string prefix = Path.GetFileNameWithoutExtension(release.Name) + "/";
        if (archive.Keys.Any(k => !k.StartsWith(prefix, StringComparison.Ordinal))) throw new InvalidDataException("The VISE archive wrapper does not match its release.");
        var payload = archive.ToDictionary(p => p.Key[prefix.Length..], p => p.Value, StringComparer.OrdinalIgnoreCase);
        if (!payload.TryGetValue("SHA256SUMS.txt", out var sumsBytes)) throw new InvalidDataException("The VISE bundle has no file checksums.");
        var sums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in Encoding.UTF8.GetString(sumsBytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line.TrimEnd('\r'), @"^([a-fA-F0-9]{64}) [ *](.+)$", RegexOptions.None, TimeSpan.FromSeconds(2));
            if (!match.Success || !sums.TryAdd(match.Groups[2].Value, match.Groups[1].Value)) throw new InvalidDataException("The VISE file checksums are invalid or duplicated.");
        }
        foreach (var item in sums)
            if (!payload.TryGetValue(item.Key, out var bytes) || !ModManager.Hash(bytes).Equals(item.Value, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A VISE bundle file failed verification: " + item.Key);
        if (payload.Keys.Any(k => k != "SHA256SUMS.txt" && !sums.ContainsKey(k))) throw new InvalidDataException("The VISE bundle contains unverified files.");
        if (!payload.TryGetValue("vise-bundle.json", out var metadata)) throw new InvalidDataException("The VISE bundle manifest is missing.");
        using var json = JsonDocument.Parse(metadata);
        var manifest = json.RootElement;
        if (manifest.GetProperty("schema").GetString() != "vise.bundle_manifest.v1" || manifest.GetProperty("platform").GetString() != "windows-x64" ||
            manifest.GetProperty("version").GetString() != release.Tag.TrimStart('v') || manifest.GetProperty("target_build").GetString() != "1.0.2.1" ||
            manifest.GetProperty("entry_proxy").GetString() != "xinput1_4.dll" || manifest.GetProperty("core_library").GetString() != "vise_core.dll")
            throw new InvalidDataException("The VISE manifest does not describe this Windows release.");
        foreach (string required in new[] { "xinput1_4.dll", "vise_core.dll", "ViceHook.dll", "profiles/1.0.2.1.json" })
            if (!payload.ContainsKey(required)) throw new InvalidDataException("The VISE bundle is missing " + required);
        foreach (var plugin in manifest.GetProperty("bundled_plugins").EnumerateArray())
            if (plugin.GetString() is not { } path || !payload.ContainsKey(path)) throw new InvalidDataException("A bundled VISE plugin is missing.");
        var preserved = new HashSet<string>(new[] { "vise.ini", "plugins/vise-menu-settings.json", "plugins/vise-mnk.ini" }, StringComparer.OrdinalIgnoreCase);
        foreach (var name in manifest.GetProperty("preserved_user_files").EnumerateArray())
        {
            string path = name.GetString()!;
            _ = ModManager.At(folder, path.TrimEnd('/'));
            preserved.Add(path);
        }
        // An update replaces a script or menu translation only while it is still the
        // copy an earlier VISE install wrote. Edited and unrecorded files stay.
        bool Unedited(string live) => shipped is not null && shipped.Contains(ModManager.ShippedKey(live, ModManager.Hash(File.ReadAllBytes(ModManager.At(folder, live)))));
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (CanChain(folder)) files.Add("xinput1_4_orig.dll", File.ReadAllBytes(ModManager.At(folder, "xinput1_4.dll")));
        foreach (var item in payload)
        {
            string name = item.Key;
            bool allowed = name is "xinput1_4.dll" or "vise_core.dll" or "ViceHook.dll" or "vise-bundle.json" or "vise.ini" ||
                name.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("licenses/", StringComparison.OrdinalIgnoreCase);
            if (!allowed || !includeKerosene && name.Equals(ViseKerosene.License, StringComparison.OrdinalIgnoreCase)) continue;
            if (!includeMenu && name.Equals("plugins/vise-menu.asi", StringComparison.OrdinalIgnoreCase)) continue;
            string target = name;
            if (name == "xinput1_4.dll")
                foreach (string suffix in new[] { ".off", ".disabled" })
                    if (File.Exists(ModManager.At(folder, name + suffix)))
                    {
                        if (File.Exists(ModManager.At(folder, name))) throw new IOException("Both enabled and disabled VISE proxies exist. Resolve the duplicate first.");
                        target += suffix; break;
                    }
            bool script = name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase);
            if (script || name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
            {
                // Update whichever enabled or disabled copy exists instead of adding a second one.
                var live = ModManager.Aliases(name).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => File.Exists(ModManager.At(folder, n))).ToArray();
                if (script && live.Length > 0 && (live.Length > 1 || !Unedited(live[0]))) continue;
                if (live.Length > 1) throw new IOException("Both enabled and disabled copies of " + ModManager.CanonicalEntry(name) + " exist.");
                if (live.Length == 1) target = live[0];
            }
            string path = ModManager.At(folder, target);
            if (File.Exists(path) && preserved.Any(p => p.EndsWith('/') ? name.StartsWith(p, StringComparison.OrdinalIgnoreCase) : name.Equals(p, StringComparison.OrdinalIgnoreCase)) &&
                !(name.StartsWith("plugins/locales/", StringComparison.OrdinalIgnoreCase) && Unedited(name))) continue;
            string extension = Path.GetExtension(target).ToLowerInvariant();
            if (extension is ".exe" or ".cmd" or ".bat" or ".ps1" or ".sh" or ".lnk") throw new InvalidDataException("The install payload contains an executable tool which will not be run or deployed automatically.");
            if (Path.GetExtension(name).ToLowerInvariant() is ".dll" or ".asi") ModManager.NativeImage(item.Value);
            files.Add(target, item.Value);
        }
        if (includeKerosene)
        {
            if (!payload.TryGetValue(ViseKerosene.Archive, out var nested)) throw new InvalidDataException("This VISE release does not include Kerosene. Clear its checkbox and try again.");
            var trainer = ViseKerosene.Read(nested);
            var live = ModManager.Aliases(ViseKerosene.Plugin).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => File.Exists(ModManager.At(folder, n))).ToArray();
            if (live.Length > 1) throw new IOException("Both enabled and disabled copies of Kerosene exist.");
            // A copy that VISE or 6edit did not install may be a different version; leave all of it alone.
            if (live.Length == 0 || Unedited(live[0]))
            {
                foreach (var item in trainer)
                    if (item.Key.Equals(ViseKerosene.Plugin, StringComparison.OrdinalIgnoreCase)) files.Add(live.Length == 1 ? live[0] : item.Key, item.Value);
                    else if (!File.Exists(ModManager.At(folder, item.Key)) || Unedited(item.Key)) files.Add(item.Key, item.Value);
                // Existing INI files are always kept.
                files.Add(ViseKerosene.Settings, ViseKerosene.DefaultSettings);
                files.TryAdd(ViseKerosene.HookSettings, ViseKerosene.DefaultHookSettings);
            }
        }
        // Publish the bundle identity after the verified runtime payload.
        files.Remove("vise-bundle.json"); files.Add("vise-bundle.json", metadata);
        foreach (var record in ViseRecords.Update(folder, files.Where(f => !f.Key.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || ViseKerosene.IsTranslation(f.Key))
            .Where(f => f.Key != "xinput1_4_orig.dll" && !preserved.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value))) files.Add(record.Key, record.Value);
        return ModManager.Prepare(folder, files, "VISE " + release.Tag, ViseKerosene.IsTranslation);
    }
    // Tells a VISE install apart from a mod whose file name merely starts with "VISE".
    public static bool IsInstall(string description) => Regex.IsMatch(description, @"\AVISE v?\d+(?:\.\d+){1,3}\z", RegexOptions.IgnoreCase);
}
