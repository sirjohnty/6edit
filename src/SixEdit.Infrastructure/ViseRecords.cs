using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

// Install-VISE.cmd and vise-manage each leave a hash record beside the runner.
// 6edit reads both and keeps them current, so any of the tools can update or
// uninstall VISE afterwards without mistaking new files for edited ones.
internal static class ViseRecords
{
    public static readonly string[] Names = [".vise-install-manifest.json", ".vise-manage-manifest.json"];
    // The only kinds of path VISE's own tools accept in these records.
    private static readonly Regex Recordable = new(@"^(?:vise_core\.dll|xinput1_4\.dll|ViceHook\.dll|vise-bundle\.json|profiles/[^/]+\.json|plugins/[^/]+\.asi|scripts/.+\.luau)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static JsonObject? Read(string folder, string name)
    {
        string path = ModManager.At(folder, name);
        if (!File.Exists(path) || new FileInfo(path).Length > 8 * 1024 * 1024) return null;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            var root = JsonNode.Parse(bytes.AsSpan(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0)) as JsonObject;
            return root is not null && (root["file_hashes"] is JsonObject || root["files"] is JsonArray) ? root : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    private static IEnumerable<(string Name, string Hash)> Files(JsonObject root)
    {
        var files = root["file_hashes"] is JsonObject hashes ? hashes.Select(p => (Name: (string?)p.Key, Hash: Text(p.Value))) :
            root["files"]!.AsArray().OfType<JsonObject>().Select(f => (Name: Text(f["path"]), Hash: Text(f["sha256"])));
        foreach (var file in files)
            if (file.Name is not null && file.Hash is not null) yield return (file.Name.Replace('\\', '/'), file.Hash.ToUpperInvariant());
    }

    // The newer record supplies the hash where both list a file.
    public static Dictionary<string, string> Hashes(string folder)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Names.Where(n => File.Exists(ModManager.At(folder, n))).OrderBy(n => File.GetLastWriteTimeUtc(ModManager.At(folder, n))))
            if (Read(folder, name) is { } root)
                foreach (var file in Files(root)) result[file.Name] = file.Hash;
        return result;
    }
    public static string? PreservedProxy(string folder) => Names.Select(n => Read(folder, n)?["preserved_xinput_orig"] as JsonObject)
        .Where(r => Text(r?["path"]) == "xinput1_4_orig.dll").Select(r => Text(r!["sha256"])?.ToUpperInvariant()).FirstOrDefault(h => h is not null);

    public static Dictionary<string, byte[]> Update(string folder, IReadOnlyDictionary<string, byte[]> installed)
    {
        var updated = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Names)
        {
            if (Read(folder, name) is not { } root) continue;
            foreach (var file in installed)
            {
                string path = ModManager.CanonicalEntry(file.Key), hash = ModManager.Hash(file.Value).ToLowerInvariant();
                if (root["file_hashes"] is JsonObject hashes)
                {
                    string? key = hashes.Select(p => p.Key).FirstOrDefault(k => k.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase));
                    if (key is null && !Recordable.IsMatch(path)) continue;
                    hashes[key ?? path] = hash;
                    if (key is null && root["installed_files"] is JsonArray list && !list.Any(i => path.Equals(Text(i), StringComparison.OrdinalIgnoreCase))) list.Add(path);
                }
                else
                {
                    var files = root["files"]!.AsArray();
                    var row = files.OfType<JsonObject>().FirstOrDefault(f => path.Equals(Text(f["path"]), StringComparison.OrdinalIgnoreCase));
                    if (row is not null) row["sha256"] = hash;
                    else if (Recordable.IsMatch(path)) files.Add(new JsonObject { ["path"] = path, ["sha256"] = hash });
                }
            }
            updated.Add(name, System.Text.Encoding.UTF8.GetBytes(root.ToJsonString(new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n"));
        }
        return updated;
    }

    // <name>.pre-vise.bak, then .pre-vise.bak-2 and so on; the highest number is newest.
    public static string? Backup(string folder, string name)
    {
        string path = ModManager.At(folder, name), parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent)) return null;
        string prefix = Path.GetFileName(path) + ".pre-vise.bak";
        return Directory.EnumerateFiles(parent, prefix + "*").Select(f => (File: Path.GetFileName(f), Match: Regex.Match(Path.GetFileName(f)[prefix.Length..], @"^(?:-(\d{1,6}))?$")))
            .Where(f => f.Match.Success).OrderByDescending(f => f.Match.Groups[1].Success ? int.Parse(f.Match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1)
            .Select(f => name[..(name.LastIndexOf('/') + 1)] + f.File).FirstOrDefault();
    }
}
