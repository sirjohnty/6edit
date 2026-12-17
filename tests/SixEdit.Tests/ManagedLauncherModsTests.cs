using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ManagedLauncherModsTests
{
    private DirectoryInfo temp = null!;
    private string Home => Path.Combine(temp.FullName, "6edit");
    private string Runner => Path.Combine(temp.FullName, "game", "bin");
    private GameLaunchProfile Profile => new(Guid.Parse("77777777-7777-7777-7777-777777777777"), "Larp 1.3.1", Path.Combine(Runner, "larp.exe"), Path.GetDirectoryName(Runner)!);
    [TestInitialize] public void Start()
    {
        temp = Directory.CreateTempSubdirectory("SixEdit-managed-mods-");
        Directory.CreateDirectory(Home); Directory.CreateDirectory(Runner);
        File.WriteAllText(Path.Combine(Runner, "larp.exe"), "fixture, never executed");
    }
    [TestCleanup] public void Finish()
    {
        if (temp.Name.StartsWith("SixEdit-managed-mods-", StringComparison.Ordinal) && temp.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temp.Delete(true);
    }
    private static string Put(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path;
    }

    [TestMethod]
    public void ExistingModsAndViseScriptsAreAdoptedAndToggledWithTheirAssetsIntact()
    {
        string oldMods = Path.Combine(Path.GetDirectoryName(Runner)!, "mods");
        Put(oldMods, "Garage.asi", "native fixture");
        Put(oldMods, "scripts/garage/main.lua", "ViceMenu script");
        Put(Runner, "plugins/Trainer.asi", "native fixture");
        Put(Runner, "plugins/vise-luau.asi", "framework must remain outside library");
        Put(Runner, "scripts/hitmarker.luau", "entry");
        Put(Runner, "scripts/lib/core.luau", "helper");
        Put(Runner, "scripts/hitmarker/sound.wav", "sound");
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual("mods-Larp 1.3.1", Path.GetFileName(folders.Root));
        var rows = ManagedLauncherMods.Scan(folders);
        Assert.AreEqual(4, rows.Count, "Helper modules and framework plugins must not become mod rows.");
        var script = rows.Single(m => m.Mod.Name == "hitmarker.luau");
        ModManager.SetEnabled(script.Folder, script.Mod, false);
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.IsFalse(File.Exists(Path.Combine(Runner, "scripts", "hitmarker.luau")));
        Assert.IsTrue(File.Exists(Path.Combine(Runner, "scripts", "hitmarker.luau.disabled")));
        Assert.AreEqual("helper", File.ReadAllText(Path.Combine(folders.Scripts, "lib", "core.luau")));
        Assert.AreEqual("sound", File.ReadAllText(Path.Combine(Runner, "scripts", "hitmarker", "sound.wav")));
        var disabled = ManagedLauncherMods.Scan(folders).Single(m => m.Mod.Name == "hitmarker.luau");
        ModManager.SetEnabled(disabled.Folder, disabled.Mod, true);
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.IsTrue(File.Exists(Path.Combine(Runner, "scripts", "hitmarker.luau")));
        Assert.IsFalse(File.Exists(Path.Combine(Runner, "scripts", "hitmarker.luau.disabled")));
        Assert.AreEqual("framework must remain outside library", File.ReadAllText(Path.Combine(Runner, "plugins", "vise-luau.asi")));
    }

    [TestMethod]
    public void LaterManualInstallsAndExternalEditsAreAdoptedButConflictingEditsAreKept()
    {
        Put(Runner, "scripts/one.luau", "original");
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        Put(Runner, "scripts/two.luau", "new script");
        Put(Runner, "scripts/one.luau", "edited in game folder");
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual("edited in game folder", File.ReadAllText(Path.Combine(folders.Scripts, "one.luau")));
        Assert.AreEqual(2, ManagedLauncherMods.Scan(folders).Count);
        Put(folders.Scripts, "one.luau", "edited in library");
        Put(Runner, "scripts/one.luau", "second runtime edit");
        Assert.ThrowsExactly<IOException>(() => ManagedLauncherMods.Synchronize(Home, Profile));
        Assert.AreEqual("edited in library", File.ReadAllText(Path.Combine(folders.Scripts, "one.luau")));
        Assert.AreEqual("second runtime edit", File.ReadAllText(Path.Combine(Runner, "scripts", "one.luau")));
    }

    [TestMethod]
    public void NamesAreSafeLibrariesAreIsolatedAndRenamingKeepsTheLibrary()
    {
        var a = ManagedLauncherMods.Synchronize(Home, Profile with { Name = "Series:X" });
        Assert.AreEqual("mods-Series_X", Path.GetFileName(a.Root));
        var b = ManagedLauncherMods.Synchronize(Home, Profile with { Id = Guid.NewGuid(), Name = "Series?X" });
        Assert.AreNotEqual(a.Root, b.Root);
        var renamed = ManagedLauncherMods.Folders(Home, Profile with { Name = "New name" });
        Assert.AreEqual(a.Root, renamed.Root);
    }

    [TestMethod]
    public void ConfiguredScriptAndPluginFoldersAreUsedAndTraversalIsRejected()
    {
        Put(Runner, "vise.ini", "[vise]\nscripts_dir=custom/scripts\nplugins_dir=custom/plugins\n");
        Put(Runner, "custom/scripts/working.luau", "entry");
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual(1, ManagedLauncherMods.Scan(folders).Count);
        Put(folders.Scripts, "working.luau", "updated");
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual("updated", File.ReadAllText(Path.Combine(Runner, "custom", "scripts", "working.luau")));
        Put(Runner, "vise.ini", "[vise]\nscripts_dir=../outside\n");
        Assert.ThrowsExactly<InvalidDataException>(() => ManagedLauncherMods.Synchronize(Home, Profile));
    }

    [TestMethod]
    public void LockedDeploymentRollsBackAndLeavesCentralEditsAvailableForRetry()
    {
        string file = Put(Runner, "scripts/entry.luau", "old");
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        Put(folders.Scripts, "entry.luau", "new");
        using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Assert.ThrowsExactly<IOException>(() => ManagedLauncherMods.Synchronize(Home, Profile));
        Assert.AreEqual("old", File.ReadAllText(file));
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual("new", File.ReadAllText(file));
    }

    [TestMethod]
    public void ViseEntriesCanBeUpdatedWhileDisabledWithoutEnablingOrDisablingHelpers()
    {
        string scripts = Path.Combine(Runner, "scripts");
        Put(scripts, "entry.luau.disabled", "old");
        var manager = new ModManager(Path.Combine(temp.FullName, "history"));
        var plan = ModManager.PrepareImportFiles(scripts, new Dictionary<string, byte[]>
        {
            ["entry.luau"] = "new"u8.ToArray(), ["lib/helper.luau"] = "helper"u8.ToArray(), ["entry/sound.wav"] = "sound"u8.ToArray()
        }, "script package");
        manager.Install(plan, default);
        var rows = ModManager.Scan(scripts);
        Assert.AreEqual(1, rows.Count); Assert.IsFalse(rows[0].Enabled);
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(scripts, "entry.luau.disabled")));
        Assert.IsTrue(File.Exists(Path.Combine(scripts, "lib", "helper.luau")));
    }

    [TestMethod]
    public void ViseZipImportIsPreviewOnlyAndKeepsResourcePathsAndDisabledState()
    {
        foreach (var pair in ViseManagerTests.Files())
        {
            string path = Path.Combine(Runner, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, pair.Value);
        }
        string library = Path.Combine(Home, "script-import");
        Put(library, "hitmarker.luau.disabled", "old entry");
        string zipPath = Path.Combine(temp.FullName, "Hitmarker.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var pair in new Dictionary<string, byte[]>
            {
                ["README.md"] = "readme"u8.ToArray(), ["scripts/hitmarker.luau"] = "new entry"u8.ToArray(),
                ["scripts/lib/core.luau"] = "module"u8.ToArray(), ["scripts/hitmarker/sound.wav"] = "sound"u8.ToArray()
            }) { using var stream = zip.CreateEntry(pair.Key).Open(); stream.Write(pair.Value); }
        Assert.IsTrue(LauncherMods.IsViseScriptPackage(zipPath));
        var plan = LauncherMods.PrepareViseScriptImport(Runner, zipPath, library);
        Assert.AreEqual(library, plan.Folder);
        Assert.AreEqual("old entry", File.ReadAllText(Path.Combine(library, "hitmarker.luau.disabled")));
        Assert.IsFalse(File.Exists(Path.Combine(library, "lib", "core.luau")));
        new ModManager(Path.Combine(temp.FullName, "history")).Install(plan, default);
        Assert.AreEqual("new entry", File.ReadAllText(Path.Combine(library, "hitmarker.luau.disabled")));
        Assert.AreEqual("module", File.ReadAllText(Path.Combine(library, "lib", "core.luau")));
        Assert.AreEqual("sound", File.ReadAllText(Path.Combine(library, "hitmarker", "sound.wav")));
        Assert.AreEqual(1, ModManager.Scan(library).Count);
    }

    [TestMethod]
    public void ViseScriptImportRequiresTheRuntimeAndCannotDeployInsideItsOwnLibrary()
    {
        string file = Put(temp.FullName, "entry.luau", "entry");
        Assert.ThrowsExactly<InvalidDataException>(() => LauncherMods.PrepareViseScriptImport(Runner, file));
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.ThrowsExactly<IOException>(() => ManagedLauncherMods.Synchronize(Home, Profile with { ModsDirectory = folders.ViceHook }));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => ManagedLauncherMods.Synchronize(Home, Profile, cancelled.Token));
    }

    [TestMethod]
    public void ExistingDisabledFolderScriptsRemainDisabledOnMigrationAndUpdates()
    {
        Put(Runner, "scripts/.disabled/entry.luau", "disabled entry");
        var folders = ManagedLauncherMods.Synchronize(Home, Profile);
        var row = ManagedLauncherMods.Scan(folders).Single();
        Assert.IsFalse(row.Mod.Enabled);
        var plan = ModManager.PrepareImportFiles(folders.Scripts, new Dictionary<string, byte[]> { ["entry.luau"] = "update"u8.ToArray() }, "update");
        new ModManager(Path.Combine(temp.FullName, "history")).Install(plan, default);
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.IsFalse(File.Exists(Path.Combine(Runner, "scripts", "entry.luau")));
        Assert.AreEqual("update", File.ReadAllText(Path.Combine(Runner, "scripts", ".disabled", "entry.luau")));
        row = ManagedLauncherMods.Scan(folders).Single();
        ModManager.SetEnabled(row.Folder, row.Mod, true);
        ManagedLauncherMods.Synchronize(Home, Profile);
        Assert.AreEqual("update", File.ReadAllText(Path.Combine(Runner, "scripts", "entry.luau")));
        Assert.IsFalse(File.Exists(Path.Combine(Runner, "scripts", ".disabled", "entry.luau")));
    }
}
