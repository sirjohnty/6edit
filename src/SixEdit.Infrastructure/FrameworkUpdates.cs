using System.Diagnostics;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed record InstalledFrameworks(bool ViceHook, bool Vise);
public sealed record ViceHookVersion(bool Present, string? Version, bool ViseBridge = false);
public sealed record FrameworkReleaseChecks(ViceHookRelease? ViceHook, ViseRelease? Vise, bool ViceHookFailed, bool ViseFailed);

public sealed class FrameworkUpdateChecker(Func<CancellationToken, Task<ViceHookRelease>> fetchViceHook,
    Func<CancellationToken, Task<ViseRelease>> fetchVise, CancellationToken lifetime)
{
    private sealed record Lookup<T>(T? Release, bool Failed) where T : class;
    private readonly object gate = new();
    private Task<Lookup<ViceHookRelease>>? hookLookup;
    private Task<Lookup<ViseRelease>>? viseLookup;

    public async Task<FrameworkReleaseChecks> CheckAsync(bool viceHookInstalled, bool viseInstalled)
    {
        Task<Lookup<ViceHookRelease>> hook;
        Task<Lookup<ViseRelease>> vise;
        lock (gate)
        {
            hook = viceHookInstalled ? hookLookup ??= Fetch(fetchViceHook) : Task.FromResult(new Lookup<ViceHookRelease>(null, false));
            vise = viseInstalled ? viseLookup ??= Fetch(fetchVise) : Task.FromResult(new Lookup<ViseRelease>(null, false));
        }
        await Task.WhenAll(hook, vise);
        return new(hook.Result.Release, vise.Result.Release, hook.Result.Failed, vise.Result.Failed);
    }
    private async Task<Lookup<T>> Fetch<T>(Func<CancellationToken, Task<T>> fetch) where T : class
    {
        try { lifetime.ThrowIfCancellationRequested(); return new(await fetch(lifetime), false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (Exception) { return new(null, true); }
    }
    private static Version? VersionOf(string? value) => Version.TryParse(value?.Trim().TrimStart('v', 'V'), out var v)
        ? new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)) : null;
    public static bool IsNewer(string? installed, string? available) => VersionOf(installed) is { } current && VersionOf(available) is { } release && release > current;
    public static bool SameVersion(string? first, string? second) => VersionOf(first) is { } a && VersionOf(second) is { } b && a == b;

    public static ViceHookVersion ReadViceHook(string folder)
    {
        foreach (string name in new[] { "ViceHook.dll", "ViceHook.dll.disabled", "ViceHook.dll.off" })
        {
            string path = ModManager.At(folder, name);
            if (!File.Exists(path)) continue;
            if (new FileInfo(path).Length > 128 * 1024 * 1024) throw new InvalidDataException("The ViceHook binary is too large to inspect.");
            try
            {
                if (ModCompatibility.HasExport(File.ReadAllBytes(path), "vise_compat_vicehook_init")) return new(false, null, true);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException or ArgumentException or OverflowException) { }
            string? version = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return new(true, VersionOf(version) is not null ? version!.Trim() : null);
        }
        return new(false, null);
    }
    public static InstalledFrameworks FindInstalled(IReadOnlyList<GameLaunchProfile> launchers, CancellationToken token)
    {
        bool hook = false, vise = false;
        foreach (var launcher in launchers)
        {
            token.ThrowIfCancellationRequested();
            try { if (ModManager.FindFolder(launcher) is { } folder) hook |= ReadViceHook(folder).Present; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { }
            try { if (ViseManager.FindRunnerFolder(launcher) is { } folder) vise |= ViseManager.Inspect(folder).Present; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { }
        }
        return new(hook, vise);
    }
}
