using System.Diagnostics;

namespace SixEdit.Application;

public sealed record GameLaunchProfile(Guid Id, string Name, string Executable, string WorkingDirectory, string Arguments = "", string ModsDirectory = "", string ViseDirectory = "");

public static class GameLaunch
{
    public static void Validate(IReadOnlyList<GameLaunchProfile>? profiles)
    {
        if (profiles is null || profiles.Count > 32 || profiles.Any(p => p is null))
            throw new InvalidDataException("You can configure up to 32 game versions.");
        if (profiles.Select(p => p.Id).Distinct().Count() != profiles.Count ||
            profiles.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Count)
            throw new InvalidDataException("Each game version needs a unique name and identity.");
        foreach (var profile in profiles)
        {
            if (profile.Id == Guid.Empty || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 100 ||
                profile.Name != profile.Name.Trim() || profile.Name.Any(char.IsControl))
                throw new InvalidDataException("Enter a game version name of up to 100 characters.");
            if (!ValidPath(profile.Executable) || !ValidPath(profile.WorkingDirectory) ||
                !new[] { ".exe", ".bat", ".cmd", ".lnk" }.Contains(Path.GetExtension(profile.Executable), StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose an executable, batch file or shortcut and a full working folder path.");
            if (profile.Arguments is null || profile.Arguments.Length > 8192 || profile.Arguments.Any(char.IsControl))
                throw new InvalidDataException("Launch arguments must be a single line of up to 8,192 characters.");
            if (profile.ModsDirectory is null || profile.ModsDirectory.Length > 0 && !ValidPath(profile.ModsDirectory))
                throw new InvalidDataException("Choose a full mods folder path.");
            if (profile.ViseDirectory is null || profile.ViseDirectory.Length > 0 && !ValidPath(profile.ViseDirectory))
                throw new InvalidDataException("Choose a full VISE runtime folder path.");
        }
    }

    private static bool ValidPath(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 32760 &&
        !path.Any(char.IsControl) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(path);

    public static ProcessStartInfo Prepare(GameLaunchProfile profile)
    {
        Validate([profile]);
        if (!File.Exists(profile.Executable)) throw new FileNotFoundException("The game launch file could not be found. Configure this version to choose its new location.");
        if (!Directory.Exists(profile.WorkingDirectory)) throw new DirectoryNotFoundException("The game's working folder could not be found. Configure this version to choose its new location.");
        return new(profile.Executable)
        {
            WorkingDirectory = profile.WorkingDirectory,
            Arguments = profile.Arguments,
            UseShellExecute = true
        };
    }
}
