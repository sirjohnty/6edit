using System.Text;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

// VISE bundles the third-party Kerosene trainer as a nested ZIP. This follows the
// file mapping and first-install hotkey defaults of VISE's own installer.
internal static class ViseKerosene
{
    public const string Archive = "optional/kerosene.zip", License = "licenses/Kerosene.txt", Plugin = "plugins/Kerosene.asi";
    public const string Settings = "plugins/Kerosene/settings.ini", HookSettings = "ViceHook.ini";
    private const string Assets = "plugins/Kerosene/";
    private static readonly string[] ExtraHotkeys = ["clean_key", "ghost_key", "noclip_key", "first_person_key", "waypoint_key",
        "undo_teleport_key", "auto_drive_key", "vehicle_jump_key", "restore_character_key", "spooner_key"];

    // Kerosene keeps F4, so ViceHook's reload moves to Scroll Lock. The other keys
    // would collide with launcher keys. Updates come with VISE, not Kerosene itself.
    public static byte[] DefaultHookSettings => "[keys]\r\nreload_key=145\r\n"u8.ToArray();
    public static byte[] DefaultSettings => Encoding.ASCII.GetBytes("menu_key=auto\r\nupdate_check=0\r\n" + string.Concat(ExtraHotkeys.Select(k => k + "=none\r\n")));

    // Translations are shipped content even though they use the .ini extension.
    public static bool IsTranslation(string name) => name.StartsWith(Assets + "locales/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase);

    public static Dictionary<string, byte[]> Read(byte[] zip)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ModManager.ReadArchive(zip))
        {
            string name = item.Key;
            if (Regex.IsMatch(name, @"^(?:[^/]+/)?licenses/Kerosene-LICENSE\.txt$", RegexOptions.IgnoreCase)) { files[Assets + "licenses/Kerosene-LICENSE.txt"] = item.Value; continue; }
            if (!name.Equals("mods/Kerosene.asi", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("mods/Kerosene/", StringComparison.OrdinalIgnoreCase)) continue;
            string target = "plugins/" + name["mods/".Length..];
            // VISE supplies the hook and proxy; Kerosene's updater and state are not deployed.
            if (new[] { "ViceHook.dll", "xinput1_4.dll", "SDL3.dll" }.Contains(Path.GetFileName(target), StringComparer.OrdinalIgnoreCase) ||
                target.Equals(Settings, StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(target[Assets[..^1].Length..], @"/(?:\.data|updater)/|/update\.(?:bat|sh)$", RegexOptions.IgnoreCase)) continue;
            string extension = Path.GetExtension(target).ToLowerInvariant();
            if (extension is ".exe" or ".cmd" or ".bat" or ".ps1" or ".sh" or ".lnk" or ".msi" or ".com") throw new InvalidDataException("The bundled Kerosene archive contains an executable tool.");
            if (extension is ".dll" or ".asi") ModManager.NativeImage(item.Value);
            files.Add(target, item.Value);
        }
        if (!files.ContainsKey(Plugin)) throw new InvalidDataException("The bundled Kerosene archive has no plugin.");
        return files;
    }
}
