using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ModUninstallTests
{
    private DirectoryInfo temporary = null!;
    private string Folder => Path.Combine(temporary.FullName, "runtime");
    private string Data => Path.Combine(temporary.FullName, "data");
    private ModManager Manager => new(Data);
    [TestInitialize] public void Start()
    {
        temporary = Directory.CreateTempSubdirectory("SixEdit-mod-uninstall-");
        Directory.CreateDirectory(Folder);
    }
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-mod-uninstall-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private void InstallViceHook()
    {
        Manager.Install(ModManager.PrepareImportFiles(Folder, new Dictionary<string, byte[]>
        {
            ["ViceMenu.asi"] = ModCatalogueTests.Native()
        }, "ViceHook v0.10.0"), default);
        // Official framework install plans can install the dedicated hook binary.
        byte[] zip;
        using (var memory = new MemoryStream())
        {
            using (var archive = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                using var output = archive.CreateEntry("bin/ViceHook.dll").Open();
                output.Write(ModCatalogueTests.Native(exportName: "getHookVersion"));
            }
            zip = memory.ToArray();
        }
        Manager.Install(ModManager.PrepareViceHook(Folder, zip, false, "ViceHook v0.10.0"), default);
    }
    private void InstallVise(Dictionary<string, byte[]>? files = null)
    {
        byte[] zip = ViseManagerTests.Zip(files ?? ViseManagerTests.Files());
        Manager.Install(ViseManager.PrepareInstall(Folder, zip, ViseManagerTests.Release(zip), true), default);
    }
    private Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(Folder, "*", SearchOption.AllDirectories)
        .ToDictionary(p => Path.GetRelativePath(Folder, p), File.ReadAllBytes);
    private void SameSnapshot(Dictionary<string, byte[]> expected)
    {
        var actual = Snapshot(); CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var file in expected) CollectionAssert.AreEqual(file.Value, actual[file.Key]);
    }

    [TestMethod]
    public void ViceHookPreviewIsReadOnlyAndUninstallKeepsSettingsAndOtherMods()
    {
        InstallViceHook();
        File.WriteAllText(Path.Combine(Folder, "ViceHook.ini"), "personal hook settings");
        File.WriteAllText(Path.Combine(Folder, "ViceMenu.ini"), "personal menu settings");
        File.WriteAllText(Path.Combine(Folder, "Other.asi"), "another mod");
        var before = Snapshot();
        var plan = Manager.PrepareUninstall(Folder, "ViceHook");
        Assert.AreEqual(2, plan.Files.Count); SameSnapshot(before);
        Assert.ThrowsExactly<OperationCanceledException>(() => Manager.Uninstall(plan, new(true))); SameSnapshot(before);
        Manager.Uninstall(plan, default);
        Assert.IsFalse(File.Exists(Path.Combine(Folder, "ViceHook.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(Folder, "ViceMenu.asi")));
        Assert.AreEqual("personal hook settings", File.ReadAllText(Path.Combine(Folder, "ViceHook.ini")));
        Assert.AreEqual("personal menu settings", File.ReadAllText(Path.Combine(Folder, "ViceMenu.ini")));
        Assert.AreEqual("another mod", File.ReadAllText(Path.Combine(Folder, "Other.asi")));
        Assert.AreEqual(0, Manager.PrepareUninstall(Folder, "ViceHook").Files.Count);
    }

    [TestMethod]
    public void ViseUninstallRestoresTheOriginalLoaderAcrossUpdatesAndKeepsUserContent()
    {
        byte[] foreign = "previous xinput loader"u8.ToArray();
        File.WriteAllBytes(Path.Combine(Folder, "xinput1_4.dll"), foreign);
        InstallVise();
        var update = ViseManagerTests.Files(); update["vise_core.dll"] = ModCatalogueTests.Native(timestamp: 12); ViseManagerTests.AddChecksums(update); InstallVise(update);
        File.WriteAllText(Path.Combine(Folder, "vise.ini"), "my config");
        File.WriteAllText(Path.Combine(Folder, "plugins", "vise-menu-settings.json"), "{\"personal\":true}");
        File.WriteAllText(Path.Combine(Folder, "plugins", "Other.asi"), "my plugin");
        File.WriteAllText(Path.Combine(Folder, "scripts", "personal.luau"), "my script");
        var plan = Manager.PrepareUninstall(Folder, "VISE");
        Assert.IsTrue(plan.Files.Any(f => f.Name == "xinput1_4.dll" && f.Restore is not null));
        Manager.Uninstall(plan, default);
        CollectionAssert.AreEqual(foreign, File.ReadAllBytes(Path.Combine(Folder, "xinput1_4.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(Folder, "vise_core.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(Folder, "vise-bundle.json")));
        Assert.IsFalse(File.Exists(Path.Combine(Folder, "plugins", "vise-menu.asi")));
        Assert.AreEqual("my config", File.ReadAllText(Path.Combine(Folder, "vise.ini")));
        Assert.AreEqual("{\"personal\":true}", File.ReadAllText(Path.Combine(Folder, "plugins", "vise-menu-settings.json")));
        Assert.AreEqual("my plugin", File.ReadAllText(Path.Combine(Folder, "plugins", "Other.asi")));
        Assert.AreEqual("my script", File.ReadAllText(Path.Combine(Folder, "scripts", "personal.luau")));
    }

    [TestMethod]
    public void ModifiedOwnedFilesAndTheSharedViseBridgeAreKept()
    {
        InstallVise();
        var viceHook = Manager.PrepareUninstall(Folder, "ViceHook");
        Assert.IsFalse(viceHook.Files.Any(f => f.Name == "ViceHook.dll"));
        Assert.IsTrue(viceHook.Kept.Any(k => k.Contains("VISE compatibility bridge", StringComparison.Ordinal)));
        string core = Path.Combine(Folder, "vise_core.dll"); File.WriteAllText(core, "locally modified core");
        var plan = Manager.PrepareUninstall(Folder, "VISE");
        Assert.IsFalse(plan.Files.Any(f => f.Name == "vise_core.dll"));
        Assert.IsTrue(plan.Kept.Any(k => k.StartsWith("vise_core.dll", StringComparison.Ordinal)));
        Manager.Uninstall(plan, default);
        Assert.AreEqual("locally modified core", File.ReadAllText(core));
    }

    [TestMethod]
    public void DisabledFilesCanBeUninstalledWithoutTouchingTheirSettings()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "plugins", ".disabled"));
        File.WriteAllText(Path.Combine(Folder, "xinput1_4.dll.off"), "previous loader disabled");
        InstallVise();
        var plan = Manager.PrepareUninstall(Folder, "VISE");
        Assert.IsTrue(plan.Files.Any(f => f.Name == "xinput1_4.dll.off"));
        Manager.Uninstall(plan, default);
        Assert.AreEqual("previous loader disabled", File.ReadAllText(Path.Combine(Folder, "xinput1_4.dll.off")));
        Assert.IsTrue(File.Exists(Path.Combine(Folder, "vise.ini")));
    }

    [TestMethod]
    public void RenamedDisabledEntriesRetainTheirInstallHistoryAndPreviousLoader()
    {
        File.WriteAllText(Path.Combine(Folder, "xinput1_4.dll"), "foreign loader"); InstallVise();
        File.Move(Path.Combine(Folder, "xinput1_4.dll"), Path.Combine(Folder, "xinput1_4.dll.off"));
        File.Move(Path.Combine(Folder, "plugins", "vise-menu-settings.json"), Path.Combine(Folder, "plugins", "vise-menu-settings.json.off"));
        var plan = Manager.PrepareUninstall(Folder, "VISE");
        Assert.IsTrue(plan.Files.Any(f => f.Name == "xinput1_4.dll.off" && f.Restore is not null));
        Assert.IsFalse(plan.Files.Any(f => f.Name.Contains("vise-menu-settings", StringComparison.OrdinalIgnoreCase)));
        Manager.Uninstall(plan, default);
        Assert.AreEqual("foreign loader", File.ReadAllText(Path.Combine(Folder, "xinput1_4.dll.off")));
        Assert.IsTrue(File.Exists(Path.Combine(Folder, "plugins", "vise-menu-settings.json.off")));
    }

    [TestMethod]
    public void StaleAndLockedUninstallPlansCannotPartiallyRemoveTheFramework()
    {
        InstallViceHook(); var plan = Manager.PrepareUninstall(Folder, "ViceHook");
        var before = Snapshot();
        using (var locked = new FileStream(Path.Combine(Folder, "ViceMenu.asi"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsExactly<IOException>(() => Manager.Uninstall(plan, default));
        SameSnapshot(before);
        File.WriteAllText(Path.Combine(Folder, "ViceMenu.asi"), "another writer");
        Assert.ThrowsExactly<IOException>(() => Manager.Uninstall(plan, default));
        Assert.IsTrue(File.Exists(Path.Combine(Folder, "ViceHook.dll")));
        Assert.AreEqual("another writer", File.ReadAllText(Path.Combine(Folder, "ViceMenu.asi")));
    }

    [TestMethod]
    public void EarlierInstallRecordsCanRestoreThePreviousXinputLoader()
    {
        File.WriteAllText(Path.Combine(Folder, "xinput1_4.dll"), "older foreign loader");
        InstallVise();
        foreach (string receipt in Directory.GetFiles(Path.Combine(Data, "mod-history"), "installed.json", SearchOption.AllDirectories)) File.Delete(receipt);
        var plan = Manager.PrepareUninstall(Folder, "VISE");
        Assert.IsTrue(plan.Files.Any(f => f.Name == "xinput1_4.dll" && f.Restore is not null));
        Manager.Uninstall(plan, default);
        Assert.AreEqual("older foreign loader", File.ReadAllText(Path.Combine(Folder, "xinput1_4.dll")));
    }

    [TestMethod]
    public void CorruptRecoveryCopiesBlockUninstallBeforeAnyRemoval()
    {
        File.WriteAllText(Path.Combine(Folder, "xinput1_4.dll"), "original loader"); InstallVise();
        string backup = Directory.GetFiles(Path.Combine(Data, "mod-history"), "xinput1_4.dll", SearchOption.AllDirectories).Single();
        File.WriteAllText(backup, "damaged backup"); var before = Snapshot();
        Assert.ThrowsExactly<IOException>(() => Manager.PrepareUninstall(Folder, "VISE")); SameSnapshot(before);
    }
}
