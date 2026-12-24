using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ViseImportTests
{
    private DirectoryInfo temp = null!;
    private string Runner => Path.Combine(temp.FullName, "game", "bin");
    [TestInitialize] public void Start()
    {
        temp = Directory.CreateTempSubdirectory("SixEdit-vise-import-");
        Directory.CreateDirectory(Runner);
        File.WriteAllText(Path.Combine(Runner, "larp.exe"), "fixture, never executed");
    }
    [TestCleanup] public void Finish()
    {
        if (temp.Name.StartsWith("SixEdit-vise-import-", StringComparison.Ordinal) && temp.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temp.Delete(true);
    }
    private static string Put(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path;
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
        string library = Path.Combine(Runner, "scripts");
        Put(library, "hitmarker.luau.disabled", "old entry");
        string zipPath = Path.Combine(temp.FullName, "Hitmarker.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var pair in new Dictionary<string, byte[]>
            {
                ["README.md"] = "readme"u8.ToArray(), ["scripts/hitmarker.luau"] = "new entry"u8.ToArray(),
                ["scripts/lib/core.luau"] = "module"u8.ToArray(), ["scripts/hitmarker/sound.wav"] = "sound"u8.ToArray()
            }) { using var stream = zip.CreateEntry(pair.Key).Open(); stream.Write(pair.Value); }
        var plan = ViseImport.Prepare(Runner, zipPath, new HashSet<string>());
        Assert.AreEqual(Runner, plan.Folder);
        Assert.AreEqual("old entry", File.ReadAllText(Path.Combine(library, "hitmarker.luau.disabled")));
        Assert.IsFalse(File.Exists(Path.Combine(library, "lib", "core.luau")));
        new ModManager(Path.Combine(temp.FullName, "history")).Install(plan, default);
        Assert.AreEqual("new entry", File.ReadAllText(Path.Combine(library, "hitmarker.luau.disabled")));
        Assert.AreEqual("module", File.ReadAllText(Path.Combine(library, "lib", "core.luau")));
        Assert.AreEqual("sound", File.ReadAllText(Path.Combine(library, "hitmarker", "sound.wav")));
        Assert.AreEqual(2, ModManager.Scan(library).Count, "Only the runtime's own example and the imported entry are listed.");
    }
    [TestMethod]
    public void ViseImportRequiresTheRuntime()
    {
        string file = Put(temp.FullName, "entry.luau", "entry");
        Assert.ThrowsExactly<InvalidDataException>(() => ViseImport.Prepare(Runner, file, new HashSet<string>()));
    }

    [TestMethod]
    public void ScriptsInTheDisabledFolderStayDisabledOnUpdateAndCanBeTurnedOn()
    {
        string scripts = Path.Combine(Runner, "scripts");
        Put(scripts, ".disabled/entry.luau", "disabled entry");
        var plan = ModManager.PrepareImportFiles(scripts, new Dictionary<string, byte[]> { ["entry.luau"] = "update"u8.ToArray() }, "update");
        new ModManager(Path.Combine(temp.FullName, "history")).Install(plan, default);
        Assert.IsFalse(File.Exists(Path.Combine(scripts, "entry.luau")));
        var row = ModManager.Scan(scripts).Single();
        Assert.IsFalse(row.Enabled);
        ModManager.SetEnabled(scripts, row, true);
        Assert.AreEqual("update", File.ReadAllText(Path.Combine(scripts, "entry.luau")));
        Assert.IsFalse(File.Exists(Path.Combine(scripts, ".disabled", "entry.luau")));
    }

    [TestMethod]
    public void LargeZipsPassThePackageCheckAndImport()
    {
        foreach (var pair in ViseManagerTests.Files())
        {
            string path = Path.Combine(Runner, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, pair.Value);
        }
        string file = Path.Combine(temp.FullName, "Big textures.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            foreach (string name in new[] { "stream/a.ztd", "stream/b.ztd" })
            { using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open(); entry.Write(new byte[70 * 1024 * 1024]); }
        Assert.IsFalse(VisePackages.IsPackageFile(file));
        Assert.AreEqual(2, ViseImport.Prepare(Runner, file, new HashSet<string>()).Files.Count);
    }
}
