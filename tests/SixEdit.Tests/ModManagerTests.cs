using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ModManagerTests
{
    private DirectoryInfo temporary = null!;
    private string Mods => Path.Combine(temporary.FullName, "mods");
    private string Data => Path.Combine(temporary.FullName, "data");
    private ModManager Manager => new(Data);
    private static byte[] Native => File.ReadAllBytes(typeof(ModManager).Assembly.Location);
    [TestInitialize] public void Start() => temporary = Directory.CreateTempSubdirectory("SixEdit-mod-manager-");
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-mod-manager-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private string Input(string name, byte[] bytes)
    {
        string directory = Directory.CreateDirectory(Path.Combine(temporary.FullName, "input")).FullName;
        string path = Path.Combine(directory, name); File.WriteAllBytes(path, bytes); return path;
    }
    private static byte[] Zip(params (string Name, byte[] Bytes)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in files) { using var entry = zip.CreateEntry(file.Name).Open(); entry.Write(file.Bytes); }
        return memory.ToArray();
    }

    [TestMethod]
    public void AModNamedAfterViseIsNotTakenForViseItself()
    {
        foreach (string name in new[] { "VISE Tweaks.zip", "VISE 2.0.zip" })
        {
            var plan = ModManager.PrepareImport(Mods, Input(name, Zip((name + ".asi", Native))));
            Assert.IsFalse(ViseManager.IsInstall(plan.Description));
            Assert.AreEqual(1, VisePackages.NativeFiles(plan).Count);
            Manager.Install(plan, default);
        }
        Assert.AreEqual(0, Manager.ShippedViseFiles(Mods).Count);
        Assert.IsTrue(ViseManager.IsInstall("VISE v0.9.8"));
    }

    [TestMethod]
    public void NativeImportPreviewDoesNotWriteAndCommitCanBeDisabledAndReenabled()
    {
        string plugin = Input("Sample.asi", Native);
        var plan = ModManager.PrepareImport(Mods, plugin);
        Assert.IsFalse(Directory.Exists(Mods));
        Manager.Install(plan, default);
        var mod = ModManager.Scan(Mods).Single();
        Assert.AreEqual("Sample.asi", mod.Name); Assert.IsTrue(mod.Enabled);
        ModManager.SetEnabled(Mods, mod, false);
        var disabled = ModManager.Scan(Mods).Single(); Assert.IsFalse(disabled.Enabled);
        Assert.IsFalse(File.Exists(Path.Combine(Mods, "Sample.asi")));
        CollectionAssert.AreEqual(Native, File.ReadAllBytes(Path.Combine(Mods, "Sample.asi.disabled")));
        ModManager.SetEnabled(Mods, disabled, true);
        Assert.IsTrue(ModManager.Scan(Mods).Single().Enabled);
        Assert.AreEqual(0, ModManager.PrepareImport(Mods, plugin).Files.Count);
        var current = ModManager.Scan(Mods).Single();
        File.WriteAllBytes(Path.Combine(Mods, "Sample.asi.off"), Native);
        Assert.ThrowsExactly<IOException>(() => ModManager.SetEnabled(Mods, current, false));
        Assert.IsTrue(File.Exists(Path.Combine(Mods, "Sample.asi")));
    }

    [TestMethod]
    public void LuaPackagePreservesItsSavedSettingsAndToggleKeepsItsResources()
    {
        Directory.CreateDirectory(Path.Combine(Mods, "scripts", "garage"));
        string config = Path.Combine(Mods, "scripts", "garage", "manifest.ini");
        File.WriteAllText(config, "name=My garage\n");
        string archive = Input("garage.zip", Zip(("scripts/garage/main.lua", "print('hello')"u8.ToArray()),
            ("scripts/garage/manifest.ini", "name=Default"u8.ToArray()), ("scripts/garage/car.json", "{}"u8.ToArray())));
        Manager.Install(ModManager.PrepareImport(Mods, archive), default);
        Assert.AreEqual("name=My garage\n", File.ReadAllText(config));
        var mod = ModManager.Scan(Mods).Single(); Assert.AreEqual("Lua script", mod.Type);
        ModManager.SetEnabled(Mods, mod, false);
        Assert.IsTrue(File.Exists(Path.Combine(Mods, "scripts", "garage", "car.json")));
        Assert.IsFalse(File.Exists(Path.Combine(Mods, "scripts", "garage", "main.lua")));
        Assert.AreEqual("name=My garage\n", File.ReadAllText(config));
        var next = ModManager.PrepareImport(Mods, Input("garage.zip", Zip(("scripts/garage/main.lua", "print('updated')"u8.ToArray()))));
        Manager.Install(next, default);
        Assert.IsFalse(ModManager.Scan(Mods).Single().Enabled, "Updating a disabled mod must not enable it.");
    }

    [TestMethod]
    [DataRow("single")]
    [DataRow("flat")]
    [DataRow("folder")]
    public void LuaImportRecognisesStandaloneAndDocumentedFolderLayouts(string layout)
    {
        byte[] script = "print('test')"u8.ToArray();
        string file = layout switch
        {
            "single" => Input("test.lua", script),
            "flat" => Input("test.zip", Zip(("main.lua", script))),
            _ => Input("test.zip", Zip(("test/main.lua", script)))
        };
        Manager.Install(ModManager.PrepareImport(Mods, file), default);
        Assert.AreEqual("scripts/test/main.lua", ModManager.Scan(Mods).Single().Entry);
    }

    [TestMethod]
    [DataRow("../escape.asi")]
    [DataRow("folder/../../escape.asi")]
    [DataRow("/absolute.asi")]
    [DataRow("C:/absolute.asi")]
    [DataRow("folder\\escape.asi")]
    [DataRow("ViceHook.dll")]
    [DataRow("run.cmd")]
    [DataRow(".6edit-private/secret.txt")]
    public void UnsafeZipPathsInstallersAndBundledLoadersAreRejectedBeforeWriting(string name)
    {
        string zip = Input("unsafe.zip", Zip(("Good.asi", Native), (name, Native)));
        Assert.ThrowsExactly<InvalidDataException>(() => ModManager.PrepareImport(Mods, zip));
        Assert.IsFalse(Directory.Exists(Mods));
    }

    [TestMethod]
    public void CaseInsensitiveDuplicatesAndNonNativePluginsAreRejected()
    {
        string duplicates = Input("duplicates.zip", Zip(("Good.asi", Native), ("good.asi", Native)));
        Assert.ThrowsExactly<InvalidDataException>(() => ModManager.PrepareImport(Mods, duplicates));
        Assert.Throws<Exception>(() => ModManager.PrepareImport(Mods, Input("bad.asi", "not a native mod"u8.ToArray())));
        Assert.IsFalse(Directory.Exists(Mods));
    }

    [TestMethod]
    public void StaleImportAndStaleToggleCannotOverwriteAnotherWriter()
    {
        Directory.CreateDirectory(Mods);
        string path = Path.Combine(Mods, "Sample.asi"); File.WriteAllBytes(path, Native);
        var mod = ModManager.Scan(Mods).Single();
        File.WriteAllBytes(path, "changed externally"u8.ToArray());
        Assert.ThrowsExactly<IOException>(() => ModManager.SetEnabled(Mods, mod, false));
        var plan = ModManager.PrepareImport(Mods, Input("Sample.asi", Native));
        File.WriteAllText(path, "changed again");
        Assert.ThrowsExactly<IOException>(() => Manager.Install(plan, default));
        Assert.AreEqual("changed again", File.ReadAllText(path));
    }

    [TestMethod]
    public void LockedTargetAndCancellationLeaveOtherPackageFilesUntouched()
    {
        Directory.CreateDirectory(Mods);
        string locked = Path.Combine(Mods, "Z.asi"); File.WriteAllText(locked, "original");
        var plan = ModManager.PrepareImport(Mods, Input("mods.zip", Zip(("A.asi", Native), ("Z.asi", Native))));
        using (var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => Manager.Install(plan, default));
        Assert.IsFalse(File.Exists(Path.Combine(Mods, "A.asi")));
        Assert.AreEqual("original", File.ReadAllText(locked));
        Assert.ThrowsExactly<OperationCanceledException>(() => Manager.Install(plan, new(true)));
        Assert.IsFalse(File.Exists(Path.Combine(Mods, "A.asi")));
    }

    [TestMethod]
    public void SettingsSaveChecksOriginalHashAndRetainsThePreviousConfig()
    {
        Directory.CreateDirectory(Mods);
        string config = Path.Combine(Mods, "vise.ini"); File.WriteAllText(config, "god=0\r\n");
        var settings = ModManager.ReadSettings(Mods, "vise.ini");
        var plan = ModManager.SettingsPlan(Mods, "vise.ini", "god=1\r\n", settings.Hash);
        Manager.Install(plan, default);
        Assert.AreEqual("god=1\r\n", File.ReadAllText(config));
        Assert.ThrowsExactly<IOException>(() => Manager.Install(plan, default));
        string old = Directory.GetFiles(Path.Combine(Data, "mod-history"), "vise.ini", SearchOption.AllDirectories).Single();
        Assert.AreEqual("god=0\r\n", File.ReadAllText(old));
        Assert.ThrowsExactly<InvalidDataException>(() => ModManager.ReadSettings(Mods, "../other.ini"));
    }

    [TestMethod]
    public void AnotherHookInTheLauncherFoldersNeverBlocksTheModsPage()
    {
        string runtime = Directory.CreateDirectory(Path.Combine(temporary.FullName, "runtime")).FullName;
        Directory.CreateDirectory(Path.Combine(runtime, "bin", "mods"));
        File.WriteAllBytes(Path.Combine(runtime, "bin", "larp.exe"), []);
        File.WriteAllBytes(Path.Combine(runtime, "bin", "mods", "ViceHook.dll"), Native);
        var profile = new GameLaunchProfile(Guid.NewGuid(), "Larp", Path.Combine(runtime, "series-s.cmd"), runtime);
        Assert.AreEqual(Path.Combine(runtime, "bin", "mods"), ModManager.FindFolder(profile));
        Directory.CreateDirectory(Path.Combine(runtime, "mods"));
        File.WriteAllBytes(Path.Combine(runtime, "mods", "ViceHook.dll"), Native);
        Assert.IsNotNull(ModManager.FindFolder(profile));
        Assert.AreEqual(Mods, ModManager.FindFolder(profile with { ModsDirectory = Mods }));
        Assert.IsNull(ModManager.FindFolder(profile with { WorkingDirectory = temporary.FullName }));
    }

    private sealed class FilesWithConcurrentWriter(IReadOnlyDictionary<string, byte[]> inner, Action beforeNext) : IReadOnlyDictionary<string, byte[]>
    {
        public byte[] this[string key] => inner[key];
        public IEnumerable<string> Keys => inner.Keys;
        public IEnumerable<byte[]> Values => inner.Values;
        public int Count => inner.Count;
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public bool TryGetValue(string key, out byte[] value) => inner.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, byte[]>> GetEnumerator()
        {
            foreach (var item in inner) { beforeNext(); yield return item; }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void AConcurrentFileAppearingMidInstallRollsBackPublishedFilesAndPreservesTheOtherWriter()
    {
        var plan = ModManager.PrepareImport(Mods, Input("mods.zip", Zip(("First.asi", Native), ("Second.asi", Native))));
        string first = Path.Combine(Mods, "First.asi"), second = Path.Combine(Mods, "Second.asi");
        bool interfered = false;
        var files = new FilesWithConcurrentWriter(plan.Files, () =>
        {
            if (File.Exists(first) && !interfered) { File.WriteAllText(second, "another writer"); interfered = true; }
        });
        Assert.ThrowsExactly<IOException>(() => Manager.Install(plan with { Files = files }, default));
        Assert.IsTrue(interfered);
        Assert.IsFalse(File.Exists(first));
        Assert.AreEqual("another writer", File.ReadAllText(second));
        Assert.AreEqual(0, Directory.GetFiles(Mods, ".6edit-*.tmp", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public void NativeLauncherExecutableDeterminesItsNearbyModsFolder()
    {
        string runtime = Directory.CreateDirectory(Path.Combine(temporary.FullName, "runtime", "bin")).FullName;
        string executable = Path.Combine(runtime, "larp.exe"); File.WriteAllBytes(executable, []);
        var profile = new GameLaunchProfile(Guid.NewGuid(), "Larp", executable, temporary.FullName);
        Assert.AreEqual(Path.Combine(Directory.GetParent(runtime)!.FullName, "mods"), ModManager.FindFolder(profile));
    }
}
