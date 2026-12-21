using System.Globalization;
using System.Text;
using System.Text.Json;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore
{
    private string IniPath => Path.Combine(home, "6edit.ini");
    private Dictionary<string, Dictionary<string, string>> iniSections = new(StringComparer.OrdinalIgnoreCase);

    private void LoadIni()
    {
        if (!File.Exists(IniPath))
        {
            SaveIni(Settings);
            return;
        }
        try { Settings = ReadIni(IniPath); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            string previous = At("settings.previous.ini");
            if (!File.Exists(previous)) throw;
            Settings = ReadIni(previous);
            Notice = "The previous INI settings were recovered. The damaged file has been retained.";
            recoveredIni = true;
        }
    }

    private bool recoveredIni;

    private Preferences ReadIni(string file)
    {
        RejectLinks(file);
        if (new FileInfo(file).Length is 0 or > Limit) throw new InvalidDataException("Invalid INI settings size.");
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
        {
            string text = line.Trim();
            if (text.Length == 0 || text.StartsWith(';') || text.StartsWith('#')) continue;
            if (text.StartsWith('[') && text.EndsWith(']'))
            {
                string name = text[1..^1].Trim();
                if (name.Length == 0 || !sections.TryAdd(name, new(StringComparer.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Repeated or empty INI section.");
                current = sections[name];
                continue;
            }
            int separator = text.IndexOf('=');
            if (current is null || separator <= 0 || !current.TryAdd(text[..separator].Trim(), text[(separator + 1)..].Trim()))
                throw new InvalidDataException("Invalid or repeated INI setting.");
        }
        if (!sections.TryGetValue("6edit", out var app)) throw new InvalidDataException("Missing 6edit INI section.");
        string? Value(Dictionary<string, string> group, string key)
        {
            if (!group.TryGetValue(key, out string? text) || text.Length == 0) return null;
            return text.StartsWith('"') ? JsonSerializer.Deserialize<string>(text) : text;
        }
        int Number(Dictionary<string, string> group, string key) =>
            int.TryParse(Value(group, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                ? n : throw new InvalidDataException("Invalid INI value for " + key);
        if (Number(app, "SchemaVersion") != 1) throw new InvalidDataException("Unsupported INI settings version.");
        WindowBounds? bounds = null;
        if (sections.TryGetValue("Window", out var window) && window.Count != 0)
        {
            if (!bool.TryParse(Value(window, "Maximised"), out bool maximised))
                throw new InvalidDataException("Invalid INI window state.");
            bounds = new(Number(window, "X"), Number(window, "Y"), Number(window, "Width"), Number(window, "Height"), maximised);
        }
        var value = Settings with
        {
            Theme = Value(app, "Theme") ?? "system",
            DiscordRichPresence = Value(app, "DiscordRichPresence") is { } enabled
                ? bool.TryParse(enabled, out bool presence) ? presence : throw new InvalidDataException("Invalid Discord Rich Presence setting.") : false,
            DiscordApplicationId = Value(app, "DiscordApplicationId") ?? Preferences.DefaultDiscordApplicationId,
            LastPcPickerFolder = Value(app, "LastPcPickerFolder"),
            LastExportFolder = Value(app, "LastExportFolder"),
            LastLauncherId = Value(app, "LastLauncherId") is { } lastLauncher
                ? Guid.TryParse(lastLauncher, out var launcherId) && launcherId != Guid.Empty
                    ? launcherId : throw new InvalidDataException("Invalid last launcher identity.") : null,
            WindowBounds = bounds,
            GameVersions = sections.TryGetValue("Launch", out var launch) && launch.TryGetValue("Versions", out string? versions)
                ? JsonSerializer.Deserialize<GameLaunchProfile[]>(versions) ?? throw new InvalidDataException("Invalid launch versions.") : []
        };
        Validate(value);
        iniSections = sections;
        return value;
    }

    private void SaveIni(Preferences value)
    {
        var sections = iniSections.ToDictionary(p => p.Key,
            p => new Dictionary<string, string>(p.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue("6edit", out var app)) sections["6edit"] = app = new(StringComparer.OrdinalIgnoreCase);
        string Encode(string? text) => text is null ? "" :
            text.Trim() != text || text.Contains('\n') || text.Contains('\r') || text.StartsWith('"')
                ? JsonSerializer.Serialize(text) : text;
        app["SchemaVersion"] = "1";
        app["Theme"] = value.Theme;
        app["DiscordRichPresence"] = value.DiscordRichPresence.ToString();
        app["DiscordApplicationId"] = Encode(value.DiscordApplicationId);
        app["LastPcPickerFolder"] = Encode(value.LastPcPickerFolder);
        app["LastExportFolder"] = Encode(value.LastExportFolder);
        app["LastLauncherId"] = value.LastLauncherId?.ToString("D") ?? "";
        if (!sections.TryGetValue("Launch", out var launch)) sections["Launch"] = launch = new(StringComparer.OrdinalIgnoreCase);
        launch["Versions"] = JsonSerializer.Serialize(value.GameVersions);
        if (!sections.TryGetValue("Window", out var window)) sections["Window"] = window = new(StringComparer.OrdinalIgnoreCase);
        foreach (string key in new[] { "X", "Y", "Width", "Height", "Maximised" }) window.Remove(key);
        if (value.WindowBounds is { } b)
        {
            window["X"] = b.X.ToString(CultureInfo.InvariantCulture);
            window["Y"] = b.Y.ToString(CultureInfo.InvariantCulture);
            window["Width"] = b.Width.ToString(CultureInfo.InvariantCulture);
            window["Height"] = b.Height.ToString(CultureInfo.InvariantCulture);
            window["Maximised"] = b.Maximised.ToString();
        }
        var text = new StringBuilder();
        foreach (var section in sections)
        {
            text.AppendLine("[" + section.Key + "]");
            foreach (var item in section.Value) text.AppendLine(item.Key + "=" + item.Value);
            text.AppendLine();
        }
        byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
        if (bytes.Length > Limit) throw new InvalidDataException("INI settings exceed the size limit.");
        string candidate = At("settings-" + Guid.NewGuid().ToString("N") + ".pending.ini");
        RejectLinks(IniPath);
        using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        var priorSettings = Settings;
        var priorSections = iniSections;
        try { _ = ReadIni(candidate); }
        finally { Settings = priorSettings; iniSections = priorSections; }
        string backup = recoveredIni ? At("settings.damaged-" + Guid.NewGuid().ToString("N") + ".ini") : At("settings.previous.ini");
        RejectLinks(backup);
        if (File.Exists(IniPath)) File.Replace(candidate, IniPath, backup);
        else File.Move(candidate, IniPath);
        iniSections = sections;
        recoveredIni = false;
    }
}
