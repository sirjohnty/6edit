using System.Text.Json;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public static class LauncherFolders
{
    public static string? Configured(GameLaunchProfile profile, string key)
    {
        foreach (string folder in new[] { Path.GetDirectoryName(profile.Executable)!, profile.WorkingDirectory }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.Combine(folder, "launcher-config.json");
            if (!File.Exists(file)) continue;
            ModManager.CheckPath(file);
            if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("Launcher configuration is too large.");
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            if (!json.RootElement.TryGetProperty("paths", out var paths) || !paths.TryGetProperty(key, out var value) ||
                value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())) continue;
            string path = Path.GetFullPath(value.GetString()!, folder);
            ModManager.CheckPath(path);
            return path;
        }
        return null;
    }

    public static string? Saves(GameLaunchProfile profile)
    {
        string? configured = Configured(profile, "dataDir");
        IEnumerable<string> candidates = configured is not null ? [configured] :
            new[] { Path.GetDirectoryName(profile.Executable)!, profile.WorkingDirectory }
                .Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(folder => new[] { Path.Combine(folder, "data"), Path.Combine(folder, "saves") });
        foreach (string folder in candidates)
        {
            ModManager.CheckPath(folder);
            string saves = Path.Combine(folder, "7952987A", "saves");
            if (Directory.Exists(saves)) { ModManager.CheckPath(saves); return saves; }
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }
}
