using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record ViseReleaseCheck(ViseRelease? Release, bool Failed);

public sealed class FrameworkUpdateChecker(Func<CancellationToken, Task<ViseRelease>> fetchVise, CancellationToken lifetime)
{
    private readonly object gate = new();
    private Task<ViseReleaseCheck>? viseLookup;

    public Task<ViseReleaseCheck> CheckViseAsync() { lock (gate) return viseLookup ??= Fetch(); }
    private async Task<ViseReleaseCheck> Fetch()
    {
        try { lifetime.ThrowIfCancellationRequested(); return new(await fetchVise(lifetime), false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (Exception) { return new(null, true); }
    }
    private static Version? VersionOf(string? value) => Version.TryParse(value?.Trim().TrimStart('v', 'V'), out var v)
        ? new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)) : null;
    public static bool IsNewer(string? installed, string? available) => VersionOf(installed) is { } current && VersionOf(available) is { } release && release > current;

    public static bool AnyViseInstalled(IReadOnlyList<GameLaunchProfile> launchers, CancellationToken token)
    {
        foreach (var launcher in launchers)
        {
            token.ThrowIfCancellationRequested();
            try { if (ViseManager.FindRunnerFolder(launcher) is { } folder && ViseManager.Inspect(folder).Present) return true; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { }
        }
        return false;
    }
}
