using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

public sealed record ViseMod(string Id, string Name, string Version, string Author, string MinimumVise,
    IReadOnlyList<string> Depends, IReadOnlyDictionary<string, string> Files);

// VISE's .vmod format. The install record is shared with "vise-manage mod", so
// either tool can list, update or remove a mod the other one installed.
public static class ViseMods
{
    public const string ModType = "VISE mod", Extension = ".vmod", RecordName = ".vise-mods-manifest.json";
    private const string MetadataName = "vmod.json";
    private static readonly string[] Keys = ["id", "name", "version", "author", "min_vise_version", "depends", "files"];

    public static bool IsMod(string file) => Path.GetExtension(file).Equals(Extension, StringComparison.OrdinalIgnoreCase);
    private static bool ValidId(string? id) => id is { Length: <= 64 } && Regex.IsMatch(id, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z");

    private static bool AllowedPayload(string name)
    {
        string[] parts = name.Split('/');
        if (!name.All(char.IsAscii) || name.Length > 250 || parts.Any(p => p.StartsWith('.')) || parts[^1].EndsWith(".data", StringComparison.OrdinalIgnoreCase) ||
            new[] { "xinput1_4.dll", "ViceHook.dll", "vise_core.dll" }.Contains(parts[^1], StringComparer.OrdinalIgnoreCase)) return false;
        return parts[0] == "scripts" && parts.Length >= 2 || parts[0] == "plugins" && (parts.Length == 2 || parts.Length >= 3 && parts[1] == "locales") ||
            parts[0] == "mods" && parts.Length >= 3 && parts[1] == "stream";
    }

    private static ViseMod Parse(JsonElement root, bool record)
    {
        string Text(string key, int limit = 120)
        {
            string value = root.GetProperty(key).GetString() ?? "";
            if (value.Length is 0 || value.Length > limit || value.Trim() != value || value.Any(char.IsControl)) throw new InvalidDataException("The VISE mod has an invalid " + key + ".");
            return value;
        }
        string Number(string key)
        {
            string value = Text(key);
            return Regex.IsMatch(value, @"\A[0-9]{1,8}(?:\.[0-9]{1,8}){1,3}\z") ? value : throw new InvalidDataException("The VISE mod has an invalid " + key + ".");
        }
        try
        {
            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Except(record ? Keys : [.. Keys, "schema"]).Any() || names.Distinct().Count() != names.Length) throw new InvalidDataException("The VISE mod uses an unsupported format.");
            if (!record && root.GetProperty("schema").GetString() != "vise.vmod.v1") throw new InvalidDataException("The VISE mod uses an unsupported format.");
            string id = Text("id");
            if (!ValidId(id)) throw new InvalidDataException("The VISE mod has an invalid ID.");
            string[] depends = root.TryGetProperty("depends", out var list) ? list.EnumerateArray().Select(d => d.GetString() ?? "").ToArray() : [];
            if (depends.Length > 32 || depends.Any(d => !ValidId(d) || d == id) || depends.Distinct().Count() != depends.Length) throw new InvalidDataException("The VISE mod has invalid dependencies.");
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in root.GetProperty("files").EnumerateObject())
            {
                _ = ModManager.At(Path.GetTempPath(), file.Name);
                string hash = file.Value.GetString() ?? "";
                if (!AllowedPayload(file.Name) || !Regex.IsMatch(hash, @"\A[a-fA-F0-9]{64}\z") || !files.TryAdd(file.Name, hash.ToLowerInvariant()))
                    throw new InvalidDataException("The VISE mod lists an unsupported file: " + file.Name);
            }
            if (files.Count == 0) throw new InvalidDataException("The VISE mod has no files.");
            return new(id, Text("name"), Number("version"), Text("author"), Number("min_vise_version"), depends, files);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException("The VISE mod information is invalid.", ex); }
    }

    public static IReadOnlyList<ViseMod> Installed(string runner)
    {
        string path = ModManager.At(runner, RecordName);
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("The installed VISE mod list is too large.");
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            if (json.RootElement.GetProperty("schema").GetString() != "vise.mods-manifest.v1") throw new InvalidDataException("The installed VISE mod list is unsupported.");
            var mods = json.RootElement.GetProperty("mods").EnumerateArray().Select(m => Parse(m, record: true)).ToArray();
            if (mods.Select(m => m.Id).Distinct().Count() != mods.Length ||
                mods.SelectMany(m => m.Files.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mods.Sum(m => m.Files.Count))
                throw new InvalidDataException("The installed VISE mod list contains duplicates.");
            return mods;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException("The installed VISE mod list is invalid.", ex); }
    }

    private static byte[] Record(IEnumerable<ViseMod> mods) => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        ["mods"] = mods.OrderBy(m => m.Id, StringComparer.Ordinal).Select(m => new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["id"] = m.Id, ["name"] = m.Name, ["version"] = m.Version, ["author"] = m.Author, ["min_vise_version"] = m.MinimumVise, ["depends"] = m.Depends,
            ["files"] = new SortedDictionary<string, string>(m.Files.ToDictionary(f => f.Key, f => f.Value), StringComparer.Ordinal)
        }).ToArray(),
        ["schema"] = "vise.mods-manifest.v1"
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // A switched-off plugin or script lives in .disabled/ but keeps its recorded name.
    private static string? Locate(string runner, string name)
    {
        var live = ModManager.Aliases(name).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => File.Exists(ModManager.At(runner, n))).ToArray();
        return live.Length > 1 ? throw new IOException("Both enabled and disabled copies of " + name + " exist. Resolve the duplicate first.") : live.FirstOrDefault();
    }

    public static ModInstallPlan PrepareImport(string runner, string file)
    {
        var vise = ViseManager.Inspect(runner);
        if (!vise.Present) throw new InvalidDataException("Install VISE before adding VISE mods.");
        foreach (var (key, folder) in new[] { ("plugins_dir", "plugins"), ("scripts_dir", "scripts") })
            if (!LauncherMods.ViseSubfolder(runner, key, folder).Equals(ModManager.At(runner, folder), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("VISE mods need the default plugins and scripts folders. This launcher's vise.ini changes " + key + ".");
        ModManager.CheckPath(file);
        if (new FileInfo(file).Length > 256 * 1024 * 1024) throw new InvalidDataException("The VISE mod exceeds 256 MB.");
        var payload = ModManager.ReadArchive(File.ReadAllBytes(file), 128 * 1024 * 1024, 256 * 1024 * 1024);
        if (payload.Count > 512) throw new InvalidDataException("The VISE mod contains too many files.");
        if (!payload.Remove(MetadataName, out var metadata) || metadata.Length > 1024 * 1024) throw new InvalidDataException("The VISE mod has no vmod.json.");
        ViseMod mod;
        try { using var json = JsonDocument.Parse(metadata); mod = Parse(json.RootElement, record: false); }
        catch (JsonException ex) { throw new InvalidDataException("The VISE mod information is invalid.", ex); }
        if (payload.Count != mod.Files.Count || payload.Any(p => !mod.Files.TryGetValue(p.Key, out string? hash) || !ModManager.Hash(p.Value).Equals(hash, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The VISE mod's files do not match its vmod.json. Download it again.");
        if (FrameworkUpdateChecker.IsNewer(vise.Version, mod.MinimumVise)) throw new InvalidDataException(mod.Name + " needs VISE " + mod.MinimumVise + " or newer. Update VISE first.");
        var installed = Installed(runner);
        foreach (string id in mod.Depends)
            if (!installed.Any(m => m.Id == id)) throw new InvalidDataException(mod.Name + " needs the VISE mod \"" + id + "\". Install that first.");
        var old = installed.FirstOrDefault(m => m.Id == mod.Id);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        // Edited files are never replaced or removed by an update.
        string? Unedited(string name, string recorded)
        {
            string? live = Locate(runner, name);
            if (live is not null && !ModManager.Hash(File.ReadAllBytes(ModManager.At(runner, live))).Equals(recorded, StringComparison.OrdinalIgnoreCase))
                throw new IOException(name + " was edited after " + mod.Name + " was installed. Remove the mod or restore that file first.");
            return live;
        }
        bool active = old is null || Enabled(runner, old) != false;
        foreach (var item in payload)
        {
            if (installed.FirstOrDefault(m => m.Id != mod.Id && m.Files.ContainsKey(item.Key)) is { } owner) throw new IOException(item.Key + " belongs to the installed mod " + owner.Name + ".");
            ModManager.CheckPayload(item.Key, item.Value);
            string? live;
            if (old is not null && old.Files.TryGetValue(item.Key, out string? recorded)) live = Unedited(item.Key, recorded);
            else if (Locate(runner, item.Key) is not null) throw new IOException(item.Key + " already exists and does not belong to this mod.");
            else live = null;
            files.Add(live ?? (active ? item.Key : Disabled(item.Key)), item.Value);
        }
        var obsolete = (old?.Files ?? new Dictionary<string, string>()).Where(f => !payload.ContainsKey(f.Key)).Select(f => Unedited(f.Key, f.Value)).OfType<string>().ToArray();
        files.Add(RecordName, Record(installed.Where(m => m.Id != mod.Id).Append(mod)));
        return ModManager.Prepare(runner, files, "mod " + mod.Name + " " + mod.Version, _ => true, obsolete);
    }

    private static bool Switchable(string name) => name.Count(c => c == '/') == 1 &&
        (name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".luau", StringComparison.OrdinalIgnoreCase));
    private static string Disabled(string name) => Switchable(name) ? name.Insert(name.IndexOf('/') + 1, ".disabled/") : name;
    // Null when the mod only has assets or libraries, which VISE cannot switch off.
    public static bool? Enabled(string runner, ViseMod mod)
    {
        var entries = mod.Files.Keys.Where(Switchable).ToArray();
        return entries.Length == 0 ? null : entries.Any(e => File.Exists(ModManager.At(runner, e)));
    }

    public static void SetEnabled(string runner, string id, bool enabled)
    {
        var mod = Installed(runner).FirstOrDefault(m => m.Id == id) ?? throw new IOException("The mod changed. Refresh the list before changing it.");
        using var ownership = ModManager.Lock(runner);
        var moves = new List<(string From, string To)>();
        foreach (string name in mod.Files.Keys.Where(Switchable))
            if (Locate(runner, name) is { } live)
            {
                string from = ModManager.At(runner, live), to = ModManager.At(runner, enabled ? name : Disabled(name));
                if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) continue;
                using (new FileStream(from, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                moves.Add((from, to));
            }
        var moved = new Stack<(string From, string To)>();
        try
        {
            foreach (var move in moves) { Directory.CreateDirectory(Path.GetDirectoryName(move.To)!); File.Move(move.From, move.To, overwrite: false); moved.Push(move); }
        }
        catch { foreach (var move in moved) File.Move(move.To, move.From, overwrite: false); throw; }
    }

    public static ModUninstallPlan PrepareRemoval(string runner, string id)
    {
        var installed = Installed(runner);
        var mod = installed.FirstOrDefault(m => m.Id == id) ?? throw new IOException("The mod changed. Refresh the list before removing it.");
        if (installed.FirstOrDefault(m => m.Depends.Contains(id)) is { } dependent) throw new InvalidDataException(dependent.Name + " needs " + mod.Name + ". Remove that mod first.");
        var files = new List<ModRemoval>(); var kept = new List<string>();
        foreach (var file in mod.Files)
        {
            if (Locate(runner, file.Key) is not { } live) continue;
            string hash = ModManager.Hash(File.ReadAllBytes(ModManager.At(runner, live)));
            if (hash.Equals(file.Value, StringComparison.OrdinalIgnoreCase)) files.Add(new(live, hash, null)); else kept.Add(live + " (edited)");
        }
        var others = installed.Where(m => m.Id != id).ToArray();
        files.Add(new(RecordName, ModManager.Hash(File.ReadAllBytes(ModManager.At(runner, RecordName))), others.Length == 0 ? null : Record(others)));
        return new(Path.GetFullPath(runner), "mod " + mod.Name, files, kept);
    }
}
