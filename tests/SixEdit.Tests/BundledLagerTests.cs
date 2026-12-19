using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class BundledLagerTests
{
    [TestMethod]
    public void DetectsOnlyBundledExecutablesAndPrefersTheGui()
    {
        using var fixture = new Fixture();
        Assert.IsNull(BundledLager.Find(fixture.Home, []));
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Home, "lager")).FullName;
        Assert.IsNull(BundledLager.Find(fixture.Home, []));
        File.WriteAllText(Path.Combine(folder, "lager.exe"), "runtime fixture");
        File.WriteAllText(Path.Combine(folder, "launcher-configure.exe"), "GUI fixture");
        var found = BundledLager.Find(fixture.Home, [])!;
        Assert.AreEqual(Path.Combine(folder, "launcher-configure.exe"), found.Executable);
        Assert.AreEqual(folder, found.WorkingDirectory);
        Assert.AreEqual("Lager", found.Name);
        GameLaunch.Validate([found]);
        File.WriteAllText(Path.Combine(folder, "lager-launcher.exe"), "GUI fixture");
        Assert.AreEqual(Path.Combine(folder, "lager-launcher.exe"), BundledLager.Find(fixture.Home, [])!.Executable);
    }

    [TestMethod]
    public void PreservesExistingIdentityArgumentsAndNameWithoutDuplicatingIt()
    {
        using var fixture = new Fixture();
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Home, "lager")).FullName;
        File.WriteAllText(Path.Combine(folder, "lager.exe"), "runtime fixture");
        var configured = new GameLaunchProfile(Guid.NewGuid(), "My Lager", Path.Combine(folder, "lager.exe"), folder, "run custom.exe --execute");
        Assert.AreSame(configured, BundledLager.Find(fixture.Home, [configured]));
        var unrelated = configured with { Id = Guid.NewGuid(), Name = "Lager", Executable = Path.Combine(fixture.Home, "other.exe") };
        var found = BundledLager.Find(fixture.Home, [unrelated])!;
        Assert.AreEqual("Lager (2)", found.Name);
        GameLaunch.Validate([unrelated, found]);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("SixEdit-bundled-");
        public string Home => directory.FullName;
        public void Dispose()
        {
            if (!directory.Name.StartsWith("SixEdit-bundled-", StringComparison.Ordinal) ||
                !string.Equals(directory.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected fixture directory.");
            directory.Delete(true);
        }
    }
}
