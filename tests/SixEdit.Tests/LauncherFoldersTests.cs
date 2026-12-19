using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class LauncherFoldersTests
{
    [TestMethod]
    public void UsesLauncherSaveAndModFoldersWithoutCreatingACentralLibrary()
    {
        using var fixture = new Fixture();
        Assert.IsNull(LauncherFolders.Saves(fixture.Profile));
        string saves = Directory.CreateDirectory(Path.Combine(fixture.Runtime, "data", "7952987A", "saves")).FullName;
        File.WriteAllText(Path.Combine(fixture.Runtime, "lager.exe"), "runtime fixture");
        Assert.AreEqual(saves, LauncherFolders.Saves(fixture.Profile));
        Assert.AreEqual(Path.Combine(fixture.Runtime, "mods"), ModManager.FindFolder(fixture.Profile));
        Assert.AreEqual(fixture.Runtime, ViseManager.FindRunnerFolder(fixture.Profile));
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Runtime, "mods")));
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Root, "mods-Lager")));
    }

    [TestMethod]
    public void HonorsLauncherConfigurationAndExplicitModsOverride()
    {
        using var fixture = new Fixture();
        string data = Directory.CreateDirectory(Path.Combine(fixture.Root, "custom-data")).FullName;
        string mods = Path.Combine(fixture.Root, "custom-mods");
        File.WriteAllText(Path.Combine(fixture.Runtime, "launcher-config.json"), JsonSerializer.Serialize(new { paths = new { dataDir = data, modsDir = mods } }));
        Assert.AreEqual(data, LauncherFolders.Saves(fixture.Profile));
        Assert.AreEqual(mods, ModManager.FindFolder(fixture.Profile));
        string manual = Path.Combine(fixture.Runtime, "manual-mods");
        Assert.AreEqual(manual, ModManager.FindFolder(fixture.Profile with { ModsDirectory = manual }));
    }

    [TestMethod]
    public void ResolvesRelativeConfigurationAgainstItsLauncher()
    {
        using var fixture = new Fixture();
        string data = Directory.CreateDirectory(Path.Combine(fixture.Runtime, "my-saves")).FullName;
        File.WriteAllText(Path.Combine(fixture.Runtime, "launcher-config.json"), "{\"paths\":{\"dataDir\":\"my-saves\",\"modsDir\":\"my-mods\"}}");
        Assert.AreEqual(data, LauncherFolders.Saves(fixture.Profile));
        Assert.AreEqual(Path.Combine(fixture.Runtime, "my-mods"), ModManager.FindFolder(fixture.Profile));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("SixEdit-launcher-folders-");
        public string Root => directory.FullName;
        public string Runtime { get; }
        public GameLaunchProfile Profile => new(Guid.NewGuid(), "Lager", Path.Combine(Runtime, "launcher-configure.exe"), Runtime);
        public Fixture() => Runtime = Directory.CreateDirectory(Path.Combine(Root, "lager")).FullName;
        public void Dispose()
        {
            if (!directory.Name.StartsWith("SixEdit-launcher-folders-", StringComparison.Ordinal) ||
                !string.Equals(directory.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected fixture directory.");
            directory.Delete(true);
        }
    }
}
