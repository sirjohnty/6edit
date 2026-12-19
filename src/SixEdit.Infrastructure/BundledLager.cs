using SixEdit.Application;

namespace SixEdit.Infrastructure;

public static class BundledLager
{
    public static GameLaunchProfile? Find(string home, IReadOnlyList<GameLaunchProfile> profiles)
    {
        string folder = Path.Combine(Path.GetFullPath(home), "lager");
        if (!Directory.Exists(folder)) return null;
        string[] candidates = ["lager-launcher.exe", "launcher-configure.exe", "lager.exe"];
        var paths = candidates.Select(name => Path.Combine(folder, name)).ToArray();
        var existing = profiles.FirstOrDefault(profile => paths.Contains(Path.GetFullPath(profile.Executable), StringComparer.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        string? executable = paths.FirstOrDefault(File.Exists);
        if (executable is null) return null;
        string name = "Lager";
        for (int suffix = 2; profiles.Any(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
            name = "Lager (" + suffix + ")";
        return new(Guid.NewGuid(), name, executable, folder);
    }
}
