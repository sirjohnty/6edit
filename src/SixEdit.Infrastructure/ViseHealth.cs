using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

public sealed record ViseFinding(bool Problem, string Text);

// A read-only subset of "vise-manage doctor": what stops VISE or its mods loading.
public static class ViseHealth
{
    private static long Setting(string runner, string scripts, string key, long fallback, long minimum, long maximum)
    {
        string config = new[] { ModManager.At(runner, "vise.ini"), Path.Combine(scripts, "vise.ini") }.FirstOrDefault(File.Exists) ?? "";
        if (config.Length == 0 || new FileInfo(config).Length > 1024 * 1024) return fallback;
        bool active = true; long value = fallback;
        foreach (string raw in File.ReadLines(config))
        {
            string line = Regex.Replace(raw, "[;#].*$", "").Trim();
            if (line.StartsWith('[')) { active = line.ToLowerInvariant() is "[vise]" or "[luau]"; continue; }
            int equals = line.IndexOf('=');
            if (active && equals > 0 && line[..equals].Trim().Equals(key, StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(line[(equals + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)) value = Math.Clamp(parsed, minimum, maximum);
        }
        return value;
    }

    // VISE starts a new log on each launch, so the file only describes the last run.
    private static IEnumerable<string> LogProblems(string runner)
    {
        string log = ModManager.At(runner, "vise.log");
        if (!File.Exists(log)) return [];
        using var input = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool cut = input.Length > 1024 * 1024;
        if (cut) input.Seek(-1024 * 1024, SeekOrigin.End);
        using var reader = new StreamReader(input, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n').Skip(cut ? 1 : 0);
        return lines.Select(l => Regex.Match(l.Trim(), @"\[(WARN|ERROR)\]\s*(.+)$")).Where(m => m.Success)
            .OrderBy(m => m.Groups[1].Value == "ERROR" ? 0 : 1).Select(m => m.Groups[2].Value.Length > 240 ? m.Groups[2].Value[..240] + "…" : m.Groups[2].Value)
            .Distinct().ToArray();
    }

    public static IReadOnlyList<ViseFinding> Check(string runner, string? modsFolder)
    {
        var findings = new List<ViseFinding>();
        void Problem(string text) => findings.Add(new(true, text));
        void Note(string text) => findings.Add(new(false, text));
        void Try(Action check)
        {
            try { check(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { Problem(ex.Message); }
        }
        ModManager.CheckPath(runner);
        ViseInstallation? vise = null;
        Try(() => vise = ViseManager.Inspect(runner));
        if (vise is null) return findings;
        if (!vise.Present) { Problem("VISE is not installed for this launcher."); return findings; }

        if (vise.TurnedOff) Note("VISE is turned off for this launcher.");
        else if (!vise.Enabled) Problem("VISE will not start because vise_core.dll or its xinput1_4.dll is missing or was replaced. Choose Reinstall VISE.");
        if (!File.Exists(ModManager.At(runner, "profiles/1.0.2.1.json"))) Problem("The VISE game profile is missing. Choose Reinstall VISE.");
        string bridge = ModManager.At(runner, "ViceHook.dll");
        Try(() =>
        {
            if (!File.Exists(bridge)) Problem("VISE's ViceHook bridge is missing, so ViceHook plugins will not load.");
        });
        foreach (string warning in ViseManager.CoexistenceWarnings(runner, modsFolder)) findings.Add(new(!ViseManager.Shares(vise.Version), warning));
        if (File.Exists(ModManager.At(runner, "plugins/ViceHook.dll"))) Problem("plugins/ViceHook.dll can load in place of VISE's bridge. Remove it so ViceHook plugins use VISE.");
        foreach (string folder in new[] { ModManager.At(runner, "mods"), modsFolder }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            if (File.Exists(Path.Combine(folder, ".victory-launcher-bogdy-menu.txt"))) Problem("The launcher's own Bogdy Menu is turned on and brings its own ViceHook. Turn it off in the launcher's settings if VISE does not appear.");
        if (ViseManager.OverlayDisabled(runner)) Note("The VISE overlay is off (enable_overlay in vise.ini), so menus drawn by ViceHook plugins and Kerosene are hidden.");

        Try(() =>
        {
            string plugins = LauncherMods.ViseSubfolder(runner, "plugins_dir", "plugins");
            bool Active(string name) => File.Exists(Path.Combine(plugins, name));
            if (Directory.Exists(plugins))
                foreach (string file in Directory.EnumerateFiles(plugins, "*.asi").Take(512))
                    if (new FileInfo(file).Length <= 128 * 1024 * 1024 && ViseImport.PluginKind(File.ReadAllBytes(file)) is null)
                        Problem(Path.GetFileName(file) + " is not a VISE, ViceHook or ScriptHook VI plugin, so VISE may not load it.");
            string mods = ModManager.At(runner, "mods");
            bool Any(string folder, Func<string, bool> wanted) => Directory.Exists(Path.Combine(mods, folder)) &&
                Directory.EnumerateFiles(Path.Combine(mods, folder), "*", SearchOption.AllDirectories).Take(20000).Any(wanted);
            if (!Active("vise-vfs.asi") && (Any("stream", ViseImport.IsStreamAsset) || ViseImport.Mounts.Any(m => Any(m, _ => true)))) Problem("Asset mods are installed, but the vise-vfs plugin that loads them is off or missing.");
            var patches = VisePatches.Folders(runner).SelectMany(VisePatches.Files).ToArray();
            if (patches.Any(VisePatches.IsPatch))
            {
                if (!Active("vise-vfs.asi")) Problem("Tuning patches are installed, but the vise-vfs plugin that loads them is off or missing.");
                if (!VisePatches.Supported(vise.Version)) Problem("Tuning patches are installed, but they need VISE " + VisePatches.FirstVersion + " or newer. Choose Update VISE.");
                // VISE's guide says .disabled turns a patch off, but its loader does not skip that folder.
                if (vise.Version == "0.9.9" && Directory.Exists(ModManager.At(mods, "patches/.disabled")) && VisePatches.Files(ModManager.At(mods, "patches/.disabled")).Any(VisePatches.IsPatch))
                    Problem("VISE 0.9.9 still loads the patches in mods/patches/.disabled. Move them out of mods to turn them off.");
                foreach (string file in patches.Take(200))
                    if (VisePatches.Problem(file, new FileInfo(file).Length > 1024 * 1024 ? new byte[1024 * 1024 + 1] : File.ReadAllBytes(file)) is { } reason)
                        Problem("VISE skips " + Path.GetRelativePath(runner, file).Replace('\\', '/') + " because " + reason + ".");
            }
            if (!Active("vise-textures.asi") && Any("textures", ViseImport.IsTexture)) Problem("Texture mods are installed, but the vise-textures plugin that loads them is off or missing.");
            if (Active("vise-textures.asi") && new[] { plugins, runner, mods }.Any(f => File.Exists(Path.Combine(f, "texswap.asi")))) Problem("texswap.asi conflicts with VISE's own texture loader. Turn one of them off.");
            if (Directory.Exists(mods))
                foreach (string file in Directory.EnumerateFiles(mods).Where(f => ViseImport.IsStreamAsset(f) || ViseImport.IsTexture(f)).Take(10))
                    Problem("mods/" + Path.GetFileName(file) + " is ignored. Move it into mods/" + (ViseImport.IsTexture(file) ? "textures/" : "stream/") + ".");

            string scripts = LauncherMods.ViseSubfolder(runner, "scripts_dir", "scripts");
            var sources = Directory.Exists(scripts) ? Directory.EnumerateFiles(scripts, "*.luau").Take(2048).ToArray() : [];
            if (sources.Length > 0 && !Active("vise-luau.asi")) Problem("Luau scripts are installed, but the vise-luau plugin that runs them is off or missing.");
            long count = Setting(runner, scripts, "max_scripts", 64, 1, 256), size = Setting(runner, scripts, "max_source_bytes", 256 * 1024, 4096, 1024 * 1024);
            if (sources.Length > count) Problem($"{sources.Length} scripts are on, but VISE loads at most {count}. Turn some off or raise max_scripts in vise.ini (up to 256).");
            foreach (string file in sources.Where(f => new FileInfo(f).Length > size).Take(10)) Problem($"{Path.GetFileName(file)} is larger than VISE's {size / 1024} KB script limit. Raise max_source_bytes in vise.ini (up to 1 MB).");
        });
        Try(() => _ = ViseMods.Installed(runner));
        Try(() =>
        {
            string log = ModManager.At(runner, "vise.log");
            if (!File.Exists(log)) { if (vise.Enabled) Note("VISE has not written a log yet. Play once, then check again."); return; }
            var problems = LogProblems(runner).ToArray();
            string when = File.GetLastWriteTime(log).ToString("g", CultureInfo.CurrentCulture);
            foreach (string text in problems.Take(12)) Problem("Last run (" + when + "): " + text);
            if (problems.Length > 12) Note($"{problems.Length - 12} more warnings are in vise.log.");
        });
        return findings;
    }
}
