using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Launcher;

namespace SixEdit.Tests;

[TestClass]
public class RuntimePrerequisiteTests
{
    private static readonly RuntimeProblem Vc = new("Visual C++", "Missing VC runtime", RuntimePrerequisites.VisualCppDownload);
    private static readonly RuntimeProblem App = new("Windows App Runtime", "Missing Windows App Runtime", RuntimePrerequisites.WindowsAppDownload);

    private sealed class Probe(params RuntimeProblem?[] results) : IRuntimeProbe
    {
        internal int Calls;
        public RuntimeProblem? Check() => results[Calls++];
    }

    private sealed class Prompts : IRuntimePrompts
    {
        internal readonly List<Uri> Downloads = [];
        internal readonly List<string> Offered = [], Errors = [];
        internal Queue<bool> Accept = new([true, true]);
        internal bool Retry = true, BrowserFails;
        internal int RetryCalls;
        public bool OfferDownload(RuntimeProblem problem) { Offered.Add(problem.Name); return Accept.Dequeue(); }
        public void OpenDownload(Uri address)
        {
            if (BrowserFails) throw new IOException("Browser unavailable");
            Downloads.Add(address);
        }
        public bool RetryAfterInstall(RuntimeProblem problem) { RetryCalls++; return Retry; }
        public void Error(string text) => Errors.Add(text);
    }

    [TestMethod]
    public void ReadyMachineProceedsWithoutPromptingOrOpeningAWebsite()
    {
        var probe = new Probe([null]); var prompts = new Prompts();
        Assert.IsTrue(RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual(1, probe.Calls);
        Assert.AreEqual(0, prompts.Offered.Count);
        Assert.AreEqual(0, prompts.Downloads.Count);
    }

    [TestMethod]
    public void DecliningDownloadExitsWithoutOpeningAnythingOrRetrying()
    {
        var probe = new Probe(Vc); var prompts = new Prompts { Accept = new([false]) };
        Assert.IsFalse(RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual(0, prompts.Downloads.Count);
        Assert.AreEqual(0, prompts.RetryCalls);
        Assert.AreEqual(1, probe.Calls);
    }

    [TestMethod]
    public void RecheckFindsTheNextMissingDependencyThenAllowsStartupAfterBothAreInstalled()
    {
        var probe = new Probe(Vc, App, null); var prompts = new Prompts();
        Assert.IsTrue(RuntimePrerequisites.Ensure(probe, prompts));
        CollectionAssert.AreEqual(new[] { Vc.Name, App.Name }, prompts.Offered);
        CollectionAssert.AreEqual(new[] { RuntimePrerequisites.VisualCppDownload, RuntimePrerequisites.WindowsAppDownload }, prompts.Downloads);
        Assert.AreEqual(2, prompts.RetryCalls);
        Assert.AreEqual(3, probe.Calls);
    }

    [TestMethod]
    public void CancellingAfterDownloadExitsWithoutAssumingInstallationSucceeded()
    {
        var probe = new Probe(App); var prompts = new Prompts { Retry = false };
        Assert.IsFalse(RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual(RuntimePrerequisites.WindowsAppDownload, prompts.Downloads.Single());
        Assert.AreEqual(1, probe.Calls);
    }

    [TestMethod]
    public void AnUninstalledDownloadIsDetectedAgainOnRetry()
    {
        var probe = new Probe(Vc, Vc); var prompts = new Prompts { Accept = new([true, false]) };
        Assert.IsFalse(RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual(2, probe.Calls);
        Assert.AreEqual(1, prompts.Downloads.Count);
        Assert.AreEqual(2, prompts.Offered.Count);
    }

    [TestMethod]
    public void BrowserFailureReportsTheOfficialUrlWithoutContinuingStartup()
    {
        var probe = new Probe(App); var prompts = new Prompts { BrowserFails = true };
        Assert.IsFalse(RuntimePrerequisites.Ensure(probe, prompts));
        StringAssert.Contains(prompts.Errors.Single(), RuntimePrerequisites.WindowsAppDownload.AbsoluteUri);
        Assert.AreEqual(0, prompts.RetryCalls);
    }

    [TestMethod]
    public void IncompleteReleaseReportsItsFilesInsteadOfOfferingAnUnrelatedRuntime()
    {
        var probe = new Probe(new RuntimeProblem("Incomplete release", "Extract the entire release")); var prompts = new Prompts();
        Assert.IsFalse(RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual("Extract the entire release", prompts.Errors.Single());
        Assert.AreEqual(0, prompts.Downloads.Count);
        Assert.AreEqual(0, prompts.Offered.Count);
    }

    [TestMethod]
    public void OnlyTheTwoFixedMicrosoftDownloadDestinationsAreAllowed()
    {
        var probe = new Probe(App with { Download = new Uri("https://untrusted.example/installer.exe") }); var prompts = new Prompts();
        Assert.ThrowsExactly<InvalidOperationException>(() => RuntimePrerequisites.Ensure(probe, prompts));
        Assert.AreEqual(0, prompts.Downloads.Count);
    }

    [TestMethod]
    public void NativeProbeRejectsAnIncompleteReleaseWithoutLoadingItsBootstrapper()
    {
        var directory = Directory.CreateTempSubdirectory("SixEdit-prerequisites-");
        try
        {
            var problem = new WindowsRuntimeProbe(directory.FullName).Check();
            Assert.IsNotNull(problem);
            Assert.IsNull(problem.Download);
            StringAssert.Contains(problem.Detail, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) ? "Extract the entire release" : "Windows 11");
        }
        finally
        {
            if (directory.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\') && directory.Name.StartsWith("SixEdit-prerequisites-", StringComparison.Ordinal))
                directory.Delete();
        }
    }

    [TestMethod]
    public void NativeProbeCanResolveTheConfiguredMachinesInstalledRuntimeWithoutUi()
    {
        string? folder = Environment.GetEnvironmentVariable("SIXEDIT_RUNTIME_FOLDER");
        if (string.IsNullOrWhiteSpace(folder)) Assert.Inconclusive("Requires a built support folder and installed runtimes; does not install, launch UI or open downloads.");
        var problem = new WindowsRuntimeProbe(folder).Check();
        Assert.IsNull(problem, problem?.Detail);
    }
}
