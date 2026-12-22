using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record ViseRelease(string Tag, string Name, Uri Download, string Sha256);
public sealed record ViseInstallation(string Folder, string? Version, bool Present, bool Enabled, bool MenuPresent);

public sealed class ViseManager(HttpClient? client = null)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    private HttpClient Client => client ?? Http;
    private static readonly string[] RunnerNames = ["lager.exe", "larp.exe", "larpcity.exe", "vodka.exe", "victory.exe", "revictory.exe", "darner.exe", "foxhound.exe", "vesper.exe", "aura.exe", "jaxe.exe", "sousa.exe", "minixs.exe", "dilih.exe"];
    public static bool IsRunnerFolder(string folder)
    {
        ModManager.CheckPath(folder);
        return Directory.Exists(folder) && RunnerNames.Any(name => File.Exists(ModManager.At(folder, name)));
    }
    public static string? FindRunnerFolder(GameLaunchProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.ViseDirectory))
        {
            ModManager.CheckPath(profile.ViseDirectory);
            if (!Directory.Exists(profile.ViseDirectory)) throw new DirectoryNotFoundException("The configured VISE runtime folder is missing.");
            return profile.ViseDirectory;
        }
        if (RunnerNames.Contains(Path.GetFileName(profile.Executable), StringComparer.OrdinalIgnoreCase) && File.Exists(profile.Executable))
        {
            string direct = Path.GetDirectoryName(profile.Executable)!; ModManager.CheckPath(direct); return direct;
        }
        var candidates = new[] { "", "bin", "engine", "target/release", "target/diag" }.Select(p => Path.GetFullPath(Path.Combine(profile.WorkingDirectory, p))).Where(IsRunnerFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
        if (File.Exists(manifest))
        {
            if (new FileInfo(manifest).Length > 1024 * 1024) throw new InvalidDataException("The installed VISE manifest is too large.");
            using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
            if (json.RootElement.GetProperty("schema").GetString() != "vise.bundle_manifest.v1") throw new InvalidDataException("Unsupported installed VISE manifest.");
            version = json.RootElement.GetProperty("version").GetString();
        }
        bool menu = new[] { "plugins/vise-menu.asi", "plugins/.disabled/vise-menu.asi", "plugins/vise-menu.asi.disabled", "plugins/vise-menu.asi.off" }.Any(name => File.Exists(ModManager.At(folder, name)));
        return new(folder, version, core || version is not null || off && File.Exists(manifest), core && proxy && !off && LooksLikeViseProxy(ModManager.At(folder, "xinput1_4.dll")), menu);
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

    private static bool Enabled(string path) => File.Exists(path) && !File.Exists(path + ".off") && !File.Exists(path + ".disabled");
    public static IReadOnlyList<string> CoexistenceWarnings(bool installingVise, string? runnerFolder, string? modsFolder)
    {
        var warnings = new List<string>();
        ViseInstallation? vise = runnerFolder is null ? null : Inspect(runnerFolder);
        var folders = new List<string>();
        if (modsFolder is not null) folders.Add(modsFolder);
        if (runnerFolder is not null)
        {
            folders.Add(runnerFolder); folders.Add(Path.Combine(runnerFolder, "mods"));
            if (new DirectoryInfo(runnerFolder).Name.Equals("bin", StringComparison.OrdinalIgnoreCase)) folders.Add(Path.Combine(Directory.GetParent(runnerFolder)!.FullName, "mods"));
        }
        bool hook = false, menu = false;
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
            menu |= Enabled(ModManager.At(folder, "ViceMenu.asi")) || Enabled(ModManager.At(folder, "plugins/ViceMenu.asi"));
        }
        if (installingVise && (hook || menu))
            warnings.Add("Standalone " + (hook && menu ? "ViceHook and ViceMenu are" : hook ? "ViceHook is" : "ViceMenu is") +
                " already installed for this launcher. VISE provides its own ViceHook compatibility bridge; this does not guarantee that two independent hook engines or this ViceMenu version work together. Duplicate hooks or overlays can conflict. Existing external mods will not be moved or disabled automatically.");
        if (!installingVise && vise is { Present: true })
            warnings.Add("VISE is already installed for this launcher" + (vise.Enabled ? "." : " (currently disabled or incomplete).") +
                " It provides its own ViceHook compatibility bridge. Installing standalone ViceHook/ViceMenu alongside it can introduce duplicate hooks, overlays or API-version differences. This combination has not been verified; installing here does not migrate plugins to VISE.");
        if (installingVise && runnerFolder is not null && File.Exists(ModManager.At(runnerFolder, "xinput1_4.dll")) && !LooksLikeViseProxy(ModManager.At(runnerFolder, "xinput1_4.dll")))
            warnings.Add("Another xinput1_4.dll is already beside the runner. VISE must replace that entry proxy, which can disable the existing loader. Its original bytes will be retained in 6edit's mod history. Cancel if you need that loader.");
        return warnings;
    }

    public async Task<ViseRelease> LatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/letilav0/VISE/releases/latest");
        request.Headers.UserAgent.ParseAdd("6edit/0.7.0");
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
        request.Headers.UserAgent.ParseAdd("6edit/0.7.0");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await ModManager.BoundedRead(response, 64 * 1024 * 1024, token);
        if (!ModManager.Hash(bytes).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The VISE download failed SHA-256 verification. Nothing was installed.");
        return bytes;
    }

    public static ModInstallPlan PrepareInstall(string folder, byte[] zip, ViseRelease release, bool includeMenu)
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
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in payload)
        {
            string name = item.Key;
            bool allowed = name is "xinput1_4.dll" or "vise_core.dll" or "ViceHook.dll" or "vise-bundle.json" or "vise.ini" ||
                name.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("licenses/", StringComparison.OrdinalIgnoreCase);
            if (!allowed) continue;
            if (!includeMenu && name.Equals("plugins/vise-menu.asi", StringComparison.OrdinalIgnoreCase)) continue;
            string target = name;
            if (name == "xinput1_4.dll")
                foreach (string suffix in new[] { ".off", ".disabled" })
                    if (File.Exists(ModManager.At(folder, name + suffix)))
                    {
                        if (File.Exists(ModManager.At(folder, name))) throw new IOException("Both enabled and disabled VISE proxies exist. Resolve the duplicate first.");
                        target += suffix; break;
                    }
            if (name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
            {
                string active = name.Replace("plugins/.disabled/", "plugins/", StringComparison.OrdinalIgnoreCase);
                string disabled = "plugins/.disabled/" + Path.GetFileName(active);
                bool activeExists = File.Exists(ModManager.At(folder, active)), disabledExists = File.Exists(ModManager.At(folder, disabled));
                if (activeExists && disabledExists) throw new IOException("Both enabled and disabled copies of " + active + " exist.");
                if (disabledExists) target = disabled; else if (activeExists) target = active;
            }
            string path = ModManager.At(folder, target);
            if (name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".luau", StringComparison.OrdinalIgnoreCase))
            {
                string active = name.Replace("scripts/.disabled/", "scripts/", StringComparison.OrdinalIgnoreCase);
                string disabled = "scripts/.disabled/" + active[8..];
                if (File.Exists(ModManager.At(folder, active)) || File.Exists(ModManager.At(folder, disabled))) continue;
            }
            if (File.Exists(path) && (preserved.Any(p => p.EndsWith('/') ? name.StartsWith(p, StringComparison.OrdinalIgnoreCase) : name.Equals(p, StringComparison.OrdinalIgnoreCase)) ||
                name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))) continue;
            string extension = Path.GetExtension(target).ToLowerInvariant();
            if (extension is ".exe" or ".cmd" or ".bat" or ".ps1" or ".sh" or ".lnk") throw new InvalidDataException("The install payload contains an executable tool which will not be run or deployed automatically.");
            if (extension is ".dll" or ".asi") ModManager.NativeImage(item.Value);
            files.Add(target, item.Value);
        }
        // Publish the bundle identity after the verified runtime payload.
        files.Remove("vise-bundle.json"); files.Add("vise-bundle.json", metadata);
        return ModManager.Prepare(folder, files, "VISE " + release.Tag);
    }
}
