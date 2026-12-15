namespace SixEdit.Launcher;

internal sealed record RuntimeProblem(string Name, string Detail, Uri? Download = null);

internal interface IRuntimeProbe
{
    RuntimeProblem? Check();
}

internal interface IRuntimePrompts
{
    bool OfferDownload(RuntimeProblem problem);
    void OpenDownload(Uri address);
    bool RetryAfterInstall(RuntimeProblem problem);
    void Error(string text);
}

internal static class RuntimePrerequisites
{
    internal static readonly Uri VisualCppDownload = new("https://aka.ms/vc14/vc_redist.x64.exe");
    internal static readonly Uri WindowsAppDownload = new("https://aka.ms/windowsappsdk/2.7/2.7.2/windowsappruntimeinstall-x64.exe");
    // These are the release and runtime constants from the pinned 2.7.2 package's
    // include/WindowsAppSDK-VersionInfo.h, not a guessed minimum package version.
    internal const uint WindowsAppRelease = 0x00020007;
    internal const ulong WindowsAppMinimum = 0x0002000700020000;

    internal static bool Ensure(IRuntimeProbe probe, IRuntimePrompts prompts)
    {
        while (probe.Check() is { } problem)
        {
            if (problem.Download is null)
            {
                prompts.Error(problem.Detail);
                return false;
            }
            if (!prompts.OfferDownload(problem)) return false;
            // Download destinations are authored constants, never values read
            // from a save, INI file or diagnostic response.
            if (problem.Download != VisualCppDownload && problem.Download != WindowsAppDownload)
                throw new InvalidOperationException("Unrecognised runtime download address.");
            try { prompts.OpenDownload(problem.Download); }
            catch (Exception ex)
            {
                prompts.Error("The download could not be opened.\n\n" + problem.Download.AbsoluteUri + "\n\n" + ex.Message);
                return false;
            }
            if (!prompts.RetryAfterInstall(problem)) return false;
        }
        return true;
    }
}
