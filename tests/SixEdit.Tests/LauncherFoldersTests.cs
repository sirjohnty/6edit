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
        File.WriteAllText(Path.Combine(fixture.Runtime, "larp.exe"), "runtime fixture");
        Assert.AreEqual(saves, LauncherFolders.Saves(fixture.Profile));
        Assert.AreEqual(Path.Combine(fixture.Runtime, "mods"), ModManager.FindFolder(fixture.Profile));
        Assert.AreEqual(fixture.Runtime, ViseManager.FindRunnerFolder(fixture.Profile));
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Runtime, "mods")));
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Root, "mods-Larp")));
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

    [TestMethod]
    public void TheRunnerNamedInTheLauncherConfigurationIsUsed()
    {
        using var fixture = new Fixture();
        string core = Directory.CreateDirectory(Path.Combine(fixture.Root, "core")).FullName, launcher = Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher")).FullName;
        var profile = fixture.Profile with { Executable = Path.Combine(launcher, "my-launcher.exe"), WorkingDirectory = launcher };
        string? Find(string exe)
        {
            File.WriteAllText(Path.Combine(launcher, "launcher-config.json"), JsonSerializer.Serialize(new { paths = new { larpExe = exe } }));
            return ViseManager.FindRunnerFolder(profile);
        }
        foreach (string name in new[] { "renamed.exe", "my-launcher.exe", "game_scarlett_master.exe" }) File.WriteAllBytes(Path.Combine(core, name), []);
        Assert.AreEqual(core, Find(Path.Combine(core, "renamed.exe"))); Assert.AreEqual(core, Find("../core/renamed.exe"));
        foreach (string wrong in new[] { "my-launcher.exe", "game_scarlett_master.exe", "missing.exe" }) Assert.IsNull(Find(Path.Combine(core, wrong)), wrong);
        // Spirit keeps its runner beside its launcher, and is found without a configuration too.
        File.WriteAllBytes(Path.Combine(launcher, "spirit.exe"), []); File.Delete(Path.Combine(launcher, "launcher-config.json"));
        Assert.AreEqual(launcher, ViseManager.FindRunnerFolder(profile));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("SixEdit-launcher-folders-");
        public string Root => directory.FullName;
        public string Runtime { get; }
        public GameLaunchProfile Profile => new(Guid.NewGuid(), "Larp", Path.Combine(Runtime, "launcher-configure.exe"), Runtime);
        public Fixture() => Runtime = Directory.CreateDirectory(Path.Combine(Root, "larp")).FullName;
        public void Dispose()
        {
            if (!directory.Name.StartsWith("SixEdit-launcher-folders-", StringComparison.Ordinal) ||
                !string.Equals(directory.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected fixture directory.");
            directory.Delete(true);
        }
    }
}
