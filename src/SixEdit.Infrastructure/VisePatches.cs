using System.Text.Json;

namespace SixEdit.Infrastructure;

// VISE 0.9.9 tuning patches: .vpatch.json edits in mods/patches/ or mods/<mod>/patches/,
// optionally grouped by a preset.json that the player switches in VISE's in-game menu.
public static class VisePatches
{
    public const string ModType = "Tuning patch", Extension = ".vpatch.json", PresetName = "preset.json", FirstVersion = "0.9.9";

    public static bool IsPatch(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    public static bool IsPreset(string name) => Path.GetFileName(name).Equals(PresetName, StringComparison.Ordinal);
    public static bool Supported(string? viseVersion) => viseVersion is null || !FrameworkUpdateChecker.IsNewer(viseVersion, FirstVersion);

    // Every folder VISE reads patches from.
    public static IEnumerable<string> Folders(string runner)
    {
        string mods = ModManager.At(runner, "mods");
        if (!Directory.Exists(mods)) yield break;
        string main = ModManager.At(mods, "patches");
        if (Directory.Exists(main)) yield return main;
        foreach (string folder in Directory.EnumerateDirectories(mods).Take(2048))
        {
            string name = Path.GetFileName(folder), patches = Path.Combine(folder, "patches");
            if (name.ToLowerInvariant() is not ("patches" or "stream" or ".vise_cache") && Directory.Exists(patches)) yield return patches;
        }
    }
    public static IEnumerable<string> Files(string folder) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Where(f => IsPatch(f) || IsPreset(f)).Take(2048);

    private static JsonDocument Parse(byte[] bytes) => JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0));

    // Why VISE would skip this file, or null when its format is one VISE reads.
    public static string? Problem(string name, byte[] bytes)
    {
        bool preset = IsPreset(name);
        if (bytes.Length > (preset ? 64 * 1024 : 1024 * 1024)) return "it is too large";
        try
        {
            using var json = Parse(bytes);
            var root = json.RootElement;
            bool Text(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Length > 0;
            bool List(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array;
            if (root.ValueKind != JsonValueKind.Object || !Text("schema") || root.GetProperty("schema").GetString() != (preset ? "vise.xml_preset.v1" : "vise.xml_patch.v1")) return "it is not in VISE's format";
            return Text("id") && (preset ? Text("title") && List("patches") : Text("target") && List("ops")) ? null : "required details are missing";
        }
        catch (JsonException) { return "it is not valid JSON"; }
    }

    // Presets are switched in game, so 6edit does not claim to know whether one is on.
    public static bool SwitchedInGame(string file)
    {
        if (IsPreset(file)) return true;
        try
        {
            if (new FileInfo(file).Length > 1024 * 1024) return false;
            using var json = Parse(File.ReadAllBytes(file));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("preset", out _);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }
}
