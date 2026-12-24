using System.IO.Compression;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class VisePackagesTests
{
    private DirectoryInfo temporary = null!;
    private string Runtime => Path.Combine(temporary.FullName, "runtime");
    private ModManager Manager => new(Path.Combine(temporary.FullName, "data"));
    private const string Manifest = "{\"schema\":\"vise.mod.v1\",\"id\":\"sample\",\"name\":\"Sample Mod\",\"entry\":\"scripts/main.luau\",\"plugins\":[\"plugins/sample.asi\"]}";
    [TestInitialize] public void Start()
    {
        temporary = Directory.CreateTempSubdirectory("SixEdit-packages-");
        Install(true);
    }
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-packages-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private void Install(bool packages)
    {
        var files = ViseManagerTests.Files();
        if (packages) files["vise-bundle.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files["vise-bundle.json"]).Replace("{\"schema\"", "{\"features\":[\"future\",\"packages\"],\"schema\""));
        ViseManagerTests.AddChecksums(files); var zip = ViseManagerTests.Zip(files);
        Directory.CreateDirectory(Runtime);
        Manager.Install(ViseManager.PrepareInstall(Runtime, zip, ViseManagerTests.Release(zip), true), default);
    }
    private string Package(string prefix = "sample/", string manifest = Manifest, string script = "print('one')", params (string Name, byte[] Bytes)[] extra)
    {
        string file = Path.Combine(temporary.FullName, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var item in new[] { (prefix + "vise.mod.json", Encoding.UTF8.GetBytes(manifest)), (prefix + "scripts/main.luau", Encoding.UTF8.GetBytes(script)),
            (prefix + "plugins/sample.asi", ModCatalogueTests.Native()) }.Concat(extra))
        { using var output = archive.CreateEntry(item.Item1).Open(); output.Write(item.Item2); }
        return file;
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("sample/")]
    [DataRow("packages/sample/")]
    public void PackagesInstallAsOneFolderAndStayDisabledThroughUpdates(string prefix)
    {
        string file = Package(prefix);
        Assert.IsTrue(VisePackages.IsPackageFile(file));
        var plan = VisePackages.PrepareImport(Runtime, file);
        CollectionAssert.AreEqual(new[] { "sample/plugins/sample.asi" }, VisePackages.NativeFiles(plan).ToArray());
        Manager.Install(plan, default);
        var row = LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Type == VisePackages.ModType);
        Assert.AreEqual("Sample Mod", row.Mod.Name); Assert.IsTrue(row.Mod.Enabled);
        LauncherMods.SetEnabled(row, false);
        string disabled = Path.Combine(Runtime, "packages", ".disabled", "sample", "scripts", "main.luau");
        Assert.IsTrue(File.Exists(disabled)); Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "packages", "sample")));
        Manager.Install(VisePackages.PrepareImport(Runtime, Package(prefix, script: "print('two')")), default);
        Assert.AreEqual("print('two')", File.ReadAllText(disabled)); Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "packages", "sample")));
        LauncherMods.SetEnabled(LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Type == VisePackages.ModType), true);
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "packages", "sample", "vise.mod.json")));
        Manager.Uninstall(Manager.PrepareUninstall(Runtime), default);
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "packages", "sample", "scripts", "main.luau")), "Removing VISE keeps user packages.");
    }

    [TestMethod]
    public void UnsafeIncompleteOrMixedPackagesAreRejectedBeforeWriting()
    {
        foreach (string file in new[]
        {
            Package(manifest: Manifest.Replace("\"sample\"", "\"lib\"")), Package(manifest: Manifest.Replace("\"sample\"", "\"../sample\"")),
            Package(manifest: Manifest.Replace("main.luau", "other.luau")), Package(manifest: Manifest.Replace("vise.mod.v1", "vise.mod.v9")), Package(manifest: "{"),
            Package(extra: ("loose.luau", [1])), Package(extra: ("sample/run.exe", [1])), Package(extra: ("sample/plugins/xinput1_4.dll", ModCatalogueTests.Native()))
        }) Assert.ThrowsExactly<InvalidDataException>(() => VisePackages.PrepareImport(Runtime, file));
        Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "packages")));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Wrapper/")]
    public void APackageCanComeWithPatchesInTheRuntimeLayout(string wrapper)
    {
        byte[] patch = "{\"schema\":\"vise.xml_patch.v1\",\"id\":\"quiet\",\"target\":\"common:/data/tune/wanted.meta\",\"ops\":[]}"u8.ToArray();
        string file = Package(wrapper + "packages/sample/", extra: [(wrapper + "mods.json", "{\"schema\":\"vise.mod_package.v1\"}"u8.ToArray()), (wrapper + "README.md", [1]), (wrapper + "mods/patches/quiet/a.vpatch.json", patch)]);
        var plan = VisePackages.PrepareImport(Runtime, file);
        CollectionAssert.AreEquivalent(new[] { "packages/sample/vise.mod.json", "packages/sample/scripts/main.luau", "packages/sample/plugins/sample.asi", "mods/patches/quiet/a.vpatch.json" }, plan.Files.Keys.ToArray());
        Manager.Install(plan, default);
        var row = LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Type == VisePackages.ModType);
        Manager.Uninstall(Manager.PrepareRemoval(row, Runtime), default);
        Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "packages", "sample"))); Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "mods", "patches")));
    }

    [TestMethod]
    public void PackagesAreNeverSplitIntoLooseScriptsAndNeedAdvertisedSupport()
    {
        string file = Package("");
        Assert.ThrowsExactly<InvalidDataException>(() => ViseImport.Prepare(Runtime, file, new HashSet<string>()));
        Install(false);
        Assert.IsFalse(ViseManager.Inspect(Runtime).Packages);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => VisePackages.PrepareImport(Runtime, file)).Message, "Update VISE");
    }

    [TestMethod]
    public void BrokenPackagesDoNotHideOthersAndDuplicatesBlockToggling()
    {
        Manager.Install(VisePackages.PrepareImport(Runtime, Package()), default);
        string broken = Directory.CreateDirectory(Path.Combine(Runtime, "packages", "broken")).FullName; File.WriteAllText(Path.Combine(broken, "vise.mod.json"), "{");
        Directory.CreateDirectory(Path.Combine(Runtime, "packages", ".disabled", "sample"));
        var row = LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Type == VisePackages.ModType);
        Assert.ThrowsExactly<IOException>(() => LauncherMods.SetEnabled(row, false));
        Assert.ThrowsExactly<IOException>(() => VisePackages.PrepareImport(Runtime, Package()));
    }
}
