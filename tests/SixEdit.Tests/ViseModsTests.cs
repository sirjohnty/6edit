using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ViseModsTests
{
    private DirectoryInfo temporary = null!;
    private string Runtime => Path.Combine(temporary.FullName, "runtime");
    private ModManager Manager => new(Path.Combine(temporary.FullName, "data"));
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
    private static byte[] Plugin(int stamp = 0) => ModCatalogueTests.Native(exportName: "vise_plugin_init", timestamp: stamp);
    private string At(string name) => Path.Combine(Runtime, name.Replace('/', Path.DirectorySeparatorChar));
    [TestInitialize] public void Start()
    {
        temporary = Directory.CreateTempSubdirectory("SixEdit-vise-mods-");
        Directory.CreateDirectory(Runtime); InstallVise();
    }
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-vise-mods-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private void InstallVise(Dictionary<string, byte[]>? files = null)
    {
        byte[] zip = ViseManagerTests.Zip(files ?? ViseManagerTests.Files());
        Manager.Install(ViseManager.PrepareInstall(Runtime, zip, ViseManagerTests.Release(zip), true, Manager.ShippedViseFiles(Runtime)), default);
    }
    private string Archive(string name, params (string Name, byte[] Bytes)[] files)
    {
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(temporary.FullName, Guid.NewGuid().ToString("N"))).FullName, name);
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var item in files) { using var output = archive.CreateEntry(item.Name).Open(); output.Write(item.Bytes); }
        return file;
    }
    private string Vmod(string id = "sample", string version = "1.0.0", string minimum = "0.6.0", string[]? depends = null, string? extraKey = null, params (string Name, byte[] Bytes)[] files)
    {
        var metadata = new Dictionary<string, object>
        {
            ["schema"] = "vise.vmod.v1", ["id"] = id, ["name"] = "Sample " + id, ["version"] = version, ["author"] = "Tester", ["min_vise_version"] = minimum,
            ["depends"] = depends ?? [], ["files"] = files.ToDictionary(f => f.Name, f => ModManager.Hash(f.Bytes).ToLowerInvariant())
        };
        if (extraKey is not null) metadata[extraKey] = 1;
        return Archive(id + ".vmod", [("vmod.json", JsonSerializer.SerializeToUtf8Bytes(metadata)), .. files]);
    }
    private void Add(string vmod) => Manager.Install(ViseMods.PrepareImport(Runtime, vmod), default);
    private void Import(string file) => Manager.Install(ViseImport.Prepare(Runtime, file, Manager.ShippedViseFiles(Runtime)), default);
    private LocatedMod Row(string name) => LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Name.StartsWith(name, StringComparison.Ordinal));

    [TestMethod]
    public void VmodsInstallUpdateSwitchOffAndRemoveWithTheSharedRecord()
    {
        Add(Vmod(files: [("scripts/sample.luau", Text("one")), ("plugins/sample.asi", Plugin()), ("mods/stream/sample/car.zft", Text("old asset"))]));
        using (var record = JsonDocument.Parse(File.ReadAllBytes(At(".vise-mods-manifest.json"))))
        {
            Assert.AreEqual("vise.mods-manifest.v1", record.RootElement.GetProperty("schema").GetString());
            var mod = record.RootElement.GetProperty("mods")[0];
            CollectionAssert.AreEquivalent(new[] { "id", "name", "version", "author", "min_vise_version", "depends", "files" }, mod.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.AreEqual(ModManager.Hash(Text("one")).ToLowerInvariant(), mod.GetProperty("files").GetProperty("scripts/sample.luau").GetString());
        }
        // One row for the whole mod, not one for each of its files.
        var row = LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Name.Contains("ample", StringComparison.Ordinal) && !m.Mod.Name.StartsWith("example", StringComparison.Ordinal));
        Assert.AreEqual(ViseMods.ModType, row.Mod.Type); Assert.IsTrue(row.Mod.Enabled);
        LauncherMods.SetEnabled(row, false);
        Assert.IsTrue(File.Exists(At("plugins/.disabled/sample.asi"))); Assert.IsTrue(File.Exists(At("scripts/.disabled/sample.luau")));
        Assert.IsFalse(Row("Sample sample").Mod.Enabled);

        Add(Vmod(version: "1.1.0", files: [("scripts/sample.luau", Text("two")), ("plugins/sample.asi", Plugin(5))]));
        Assert.AreEqual("two", File.ReadAllText(At("scripts/.disabled/sample.luau")), "An update must stay switched off.");
        Assert.IsFalse(File.Exists(At("scripts/sample.luau"))); Assert.IsFalse(File.Exists(At("mods/stream/sample/car.zft")), "Files dropped by the update are removed.");
        StringAssert.Contains(Row("Sample sample").Mod.Name, "1.1.0");

        LauncherMods.SetEnabled(Row("Sample sample"), true);
        File.WriteAllText(At("scripts/sample.luau"), "my edit");
        Assert.ThrowsExactly<IOException>(() => ViseMods.PrepareImport(Runtime, Vmod(version: "1.2.0", files: [("scripts/sample.luau", Text("three"))])));
        var plan = Manager.PrepareRemoval(Row("Sample sample"), Runtime);
        Assert.AreEqual(1, plan.Kept.Count); Manager.Uninstall(plan, default);
        Assert.AreEqual("my edit", File.ReadAllText(At("scripts/sample.luau")));
        Assert.IsFalse(File.Exists(At("plugins/sample.asi"))); Assert.IsFalse(File.Exists(At(".vise-mods-manifest.json")));
        Assert.IsTrue(File.Exists(At("vise_core.dll")));
    }

    [TestMethod]
    public void VmodDependenciesConflictsAndVersionsAreEnforced()
    {
        var script = ("scripts/addon.luau", Text("addon"));
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => ViseMods.PrepareImport(Runtime, Vmod("addon", depends: ["base"], files: [script]))).Message, "base");
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => ViseMods.PrepareImport(Runtime, Vmod(minimum: "9.0.0", files: [script]))).Message, "Update VISE");
        Add(Vmod("base", files: [("scripts/base.luau", Text("base"))])); Add(Vmod("addon", depends: ["base"], files: [script]));
        Assert.ThrowsExactly<InvalidDataException>(() => Manager.PrepareRemoval(Row("Sample base"), Runtime));
        Assert.ThrowsExactly<IOException>(() => ViseMods.PrepareImport(Runtime, Vmod("other", files: [script])));
        Assert.ThrowsExactly<IOException>(() => ViseImport.Prepare(Runtime, Archive("loose.zip", script), new HashSet<string>()));
        File.WriteAllText(At("scripts/mine.luau"), "mine");
        Assert.ThrowsExactly<IOException>(() => ViseMods.PrepareImport(Runtime, Vmod("mine", files: [("scripts/mine.luau", Text("theirs"))])));
        Manager.Uninstall(Manager.PrepareRemoval(Row("Sample addon"), Runtime), default);
        Assert.AreEqual("base", ViseMods.Installed(Runtime).Single().Id);
    }

    [TestMethod]
    public void UnsafeOrTamperedVmodsAreRejected()
    {
        var script = ("scripts/a.luau", Text("a"));
        string tampered = Vmod(files: [script]);
        using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update)) { zip.GetEntry("scripts/a.luau")!.Delete(); using var output = zip.CreateEntry("scripts/a.luau").Open(); output.Write(Text("changed")); }
        foreach (string file in new[]
        {
            tampered, Vmod("Bad_Id", files: [script]), Vmod(version: "1", files: [script]), Vmod(extraKey: "unknown", files: [script]), Vmod(files: []),
            Vmod(files: [("vise_core.dll", Plugin())]), Vmod(files: [("plugins/ViceHook.dll", Plugin())]), Vmod(files: [("scripts/.hidden/a.luau", Text("a"))]),
            Vmod(files: [("mods/common/data/a.meta", Text("a"))]), Vmod(files: [("plugins/deep/a.asi", Plugin())]), Vmod(files: [("scripts/run.exe", Text("a"))]), Vmod(depends: ["sample"], files: [script]),
            Archive("none.vmod", script)
        }) Assert.ThrowsExactly<InvalidDataException>(() => ViseMods.PrepareImport(Runtime, file), file);
        Assert.IsFalse(File.Exists(At(".vise-mods-manifest.json")));
    }

    [TestMethod]
    public void RunnerLayoutZipsGoToTheFoldersViseReadsAndAreRemovedAsOne()
    {
        string pack = Archive("Car Pack.zip", ("Car Pack/README.md", Text("read")), ("Car Pack/plugins/car.asi", Plugin()), ("Car Pack/plugins/car.ini", Text("speed=1")), ("Car Pack/scripts/car.luau", Text("car")),
            ("Car Pack/mods/stream/car/car.zft", Text("model")), ("Car Pack/mods/common/data/handling.meta", Text("meta")), ("Car Pack/ViceHook.dll", Plugin()));
        var plan = ViseImport.Prepare(Runtime, pack, Manager.ShippedViseFiles(Runtime));
        CollectionAssert.AreEquivalent(new[] { "plugins/car.asi", "plugins/car.ini", "scripts/car.luau", "mods/stream/car/car.zft", "mods/common/data/handling.meta" }, plan.Files.Keys.ToArray());
        Assert.IsTrue(plan.Notes.Any(n => n.Contains("ViceHook.dll", StringComparison.Ordinal)));
        Manager.Install(plan, default);
        var rows = LauncherMods.Scan(null, Runtime);
        Assert.AreEqual("VISE plugin", rows.Single(r => r.Mod.Name == "car.asi").Mod.Type);
        Assert.AreEqual(LauncherMods.AssetType, rows.Single(r => r.Mod.Name == "car").Mod.Type);
        Assert.IsTrue(rows.Any(r => r.SharedFolder && r.Mod.Name.Contains("common", StringComparison.Ordinal)));
        Assert.IsFalse(rows.Single(r => r.Mod.Name == "vise-menu.asi").CanRemove);
        Assert.ThrowsExactly<InvalidDataException>(() => LauncherMods.SetEnabled(rows.Single(r => r.Mod.Name == "car"), false));

        File.WriteAllText(At("plugins/car.ini"), "speed=9");
        LauncherMods.SetEnabled(rows.Single(r => r.Mod.Name == "car.asi"), false);
        var removal = Manager.PrepareRemoval(Row("car.asi"), Runtime);
        Assert.AreEqual(4, removal.Files.Count); Assert.IsTrue(removal.Kept.Single().StartsWith("plugins/car.ini", StringComparison.Ordinal));
        Manager.Uninstall(removal, default);
        Assert.AreEqual("speed=9", File.ReadAllText(At("plugins/car.ini")));
        Assert.IsFalse(File.Exists(At("scripts/car.luau"))); Assert.IsFalse(Directory.Exists(At("mods/stream/car")));
        Assert.IsTrue(ViseManager.Inspect(Runtime).Enabled);
    }

    [TestMethod]
    public void LooseFilesAreSortedAndUnsupportedOnesAreRefused()
    {
        string[] Targets(string file) => ViseImport.Prepare(Runtime, file, Manager.ShippedViseFiles(Runtime)).Files.Keys.Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "mods/stream/My-Car/car.zft", "mods/stream/My-Car/sub/car.ztd" }, Targets(Archive("My Car.zip", ("car.zft", [1]), ("sub/car.ztd", [2]))));
        CollectionAssert.AreEqual(new[] { "mods/textures/Skins/a.dgtex" }, Targets(Archive("Skins.zip", ("a.dgtex", [1]))));
        CollectionAssert.AreEqual(new[] { "plugins/Trainer.asi", "plugins/Trainer/data.bin" }, Targets(Archive("t.zip", ("mods/Trainer.asi", Plugin()), ("mods/Trainer/data.bin", [1]))));
        CollectionAssert.AreEqual(new[] { "scripts/lib/x.luau", "scripts/x.luau" }, Targets(Archive("x.zip", ("scripts/x.luau", [1]), ("scripts/lib/x.luau", [2]))));
        foreach (string file in new[]
        {
            Archive("lua.zip", ("scripts/mod/main.lua", [1])), Archive("odd.zip", ("something.xyz", [1])), Archive("exe.zip", ("plugins/setup.exe", [1])), Archive("core.zip", ("plugins/vise-menu.asi", Plugin())),
            Archive("shipped.zip", ("scripts/example.luau", Text("replace shipped"))), Archive("only.zip", ("README.md", [1]))
        }) Assert.ThrowsExactly<InvalidDataException>(() => ViseImport.Prepare(Runtime, file, Manager.ShippedViseFiles(Runtime)), file);
    }

    private static readonly byte[] Patch = Text("""{"schema":"vise.xml_patch.v1","id":"drift","target":"common:/data/handling.meta","ops":[]}""");
    private static readonly byte[] Preset = Text("""{"schema":"vise.xml_preset.v1","id":"drift","title":"Drift","patches":["a.vpatch.json"]}""");

    [TestMethod]
    public void TuningPatchesGoWhereViseReadsThem()
    {
        string[] Targets(string file) => ViseImport.Prepare(Runtime, file, Manager.ShippedViseFiles(Runtime)).Files.Keys.Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "mods/patches/My-Drift/a.vpatch.json", "mods/patches/My-Drift/preset.json" }, Targets(Archive("My Drift.zip", ("drift/a.vpatch.json", Patch), ("drift/preset.json", Preset))));
        CollectionAssert.AreEqual(new[] { "mods/patches/drift/a.vpatch.json", "mods/patches/drift/preset.json" }, Targets(Archive("x.zip", ("mods.json", Text("""{"schema":"vise.mod_package.v1"}""")), ("mods/patches/drift/a.vpatch.json", Patch), ("mods/patches/drift/preset.json", Preset))));
        CollectionAssert.AreEqual(new[] { "mods/patches/drift/a.vpatch.json", "mods/patches/x/b.vpatch.json" }, Targets(Archive("x.zip", ("patches/drift/a.vpatch.json", Patch), ("patches/b.vpatch.json", Patch))));
        CollectionAssert.AreEqual(new[] { "mods/drift/patches/a.vpatch.json" }, Targets(Archive("x.zip", ("mods/drift/patches/a.vpatch.json", Patch), ("mods/.vise_presets.json", Text("{}")), ("mods/.vise_cache/a.meta", Text("a")))));
        string loose = Path.Combine(temporary.FullName, "Quiet.vpatch.json"); File.WriteAllBytes(loose, Patch);
        CollectionAssert.AreEqual(new[] { "mods/patches/Quiet/Quiet.vpatch.json" }, Targets(loose));
        Assert.ThrowsExactly<InvalidDataException>(() => Targets(Archive("odd.zip", ("preset.json", Preset))));
        var notes = ViseImport.Prepare(Runtime, Archive("bad.zip", ("a.vpatch.json", Text("{"))), new HashSet<string>()).Notes;
        foreach (string expected in new[] { "not valid JSON", "vise-vfs.asi", "VISE 0.9.9 or newer" }) Assert.IsTrue(notes.Any(n => n.Contains(expected, StringComparison.Ordinal)), expected);
    }

    [TestMethod]
    public void TuningPatchesAreListedCheckedAndRemoved()
    {
        Import(Archive("drift.zip", ("a.vpatch.json", Patch), ("preset.json", Preset)));
        Import(Archive("plain.zip", ("mods/plain/patches/a.vpatch.json", Patch)));
        File.WriteAllText(At("mods/.vise_presets.json"), "{}");
        var rows = LauncherMods.Scan(null, Runtime).Where(r => r.Mod.Type == VisePatches.ModType).ToArray();
        CollectionAssert.AreEqual(new[] { "drift", "plain" }, rows.Select(r => r.Mod.Name).ToArray());
        Assert.IsTrue(rows[0].SwitchedInGame); Assert.IsFalse(rows[1].SwitchedInGame); Assert.IsFalse(rows.Any(r => r.CanToggle));
        File.WriteAllText(At("mods/patches/drift/b.vpatch.json"), "{}");
        string[] Problems() => ViseHealth.Check(Runtime, null).Where(f => f.Problem).Select(f => f.Text).ToArray();
        foreach (string expected in new[] { "vise-vfs plugin", "need VISE 0.9.9", "mods/patches/drift/b.vpatch.json" }) Assert.IsTrue(Problems().Any(p => p.Contains(expected, StringComparison.Ordinal)), expected);
        File.WriteAllText(At("vise-bundle.json"), File.ReadAllText(At("vise-bundle.json")).Replace("0.6.2", "0.9.9"));
        Directory.CreateDirectory(At("mods/patches/.disabled/old")); File.WriteAllBytes(At("mods/patches/.disabled/old/a.vpatch.json"), Patch);
        Assert.IsFalse(Problems().Any(p => p.Contains("need VISE", StringComparison.Ordinal))); Assert.IsTrue(Problems().Any(p => p.Contains(".disabled", StringComparison.Ordinal)));
        foreach (var row in rows) Manager.Uninstall(Manager.PrepareRemoval(row, Runtime), default);
        Assert.IsFalse(Directory.Exists(At("mods/patches/drift"))); Assert.IsFalse(Directory.Exists(At("mods/plain"))); Assert.IsTrue(File.Exists(At("mods/.vise_presets.json")));
    }

    [TestMethod]
    public void ViseFoldersAreReadWithCommentsAndWithoutASection()
    {
        File.WriteAllText(At("vise.ini"), "plugins_dir = mine ; moved\n[luau]\nplugins_dir = wrong\n[vise]\nscripts_dir = lua # moved\n");
        Assert.AreEqual(At("mine"), LauncherMods.ViseSubfolder(Runtime, "plugins_dir", "plugins")); Assert.AreEqual(At("lua"), LauncherMods.ViseSubfolder(Runtime, "scripts_dir", "scripts"));
    }

    [TestMethod]
    public void FilesThatShipWithViseAreMarkedButUserModsAndEditsAreNot()
    {
        File.WriteAllBytes(At("plugins/hello.asi"), Plugin()); File.WriteAllBytes(At("plugins/mine.asi"), Plugin()); File.WriteAllText(At("scripts/mine.luau"), "mine");
        string[] BuiltIn() => LauncherMods.Scan(null, Runtime, Manager.ShippedViseFiles(Runtime)).Where(m => m.BuiltIn).Select(m => m.Mod.Name).Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "example.luau", "hello.asi", "vise-luau.asi", "vise-menu.asi" }, BuiltIn());
        LauncherMods.SetEnabled(Row("example.luau"), false); LauncherMods.SetEnabled(Row("hello.asi"), false);
        Assert.AreEqual(4, BuiltIn().Length, "Switching one off must not make it look like a user mod.");
        File.WriteAllText(At("scripts/.disabled/example.luau"), "edited by the user");
        CollectionAssert.DoesNotContain(BuiltIn(), "example.luau");
    }

    [TestMethod]
    public void AuthorNotesAreFoundBeforeInstallingAndLegalFilesDoNotCount()
    {
        var found = ModDocuments.Find(Archive("notes.zip", ("Pack/LICENSE.txt", Text("legal")), ("Pack/README.md", Text("about\u202e\r\nmore")), ("Pack/docs/How to install.txt", [0x63, 0x61, 0x66, 0xe9]),
            ("Pack/Guide.pdf", [1]), ("Pack/keys.txt", Text("F5")), ("Pack/scripts/data/words.txt", Text("data")), ("Pack/scripts/setup.luau", Text("code")), ("Pack/empty readme.txt", [])));
        CollectionAssert.AreEqual(new[] { "Pack/docs/How to install.txt", "Pack/Guide.pdf", "Pack/README.md", "Pack/keys.txt" }, found.Select(d => d.Name).ToArray());
        Assert.AreEqual("café", found[0].Text); Assert.IsNull(found[1].Text); Assert.AreEqual("about\nmore", found[2].Text);
        Assert.AreEqual(0, ModDocuments.Find(Archive("none.zip", ("LICENSE", Text("legal")), ("plugins/a.asi", Plugin()))).Count);
        string big = ModDocuments.Find(Archive("big.zip", ("readme.txt", Text(new string('a', 300000))))).Single().Text!;
        Assert.IsTrue(big.Length < 140000 && big.EndsWith("archive.", StringComparison.Ordinal));
        File.WriteAllBytes(At("loose.asi"), Plugin()); Assert.AreEqual(0, ModDocuments.Find(At("loose.asi")).Count);
    }

    [TestMethod]
    public void TurningViseOffRenamesOnlyItsOwnProxy()
    {
        ViseManager.SetEnabled(Runtime, false);
        Assert.IsTrue(File.Exists(At("xinput1_4.dll.off"))); Assert.IsTrue(ViseManager.Inspect(Runtime) is { TurnedOff: true, Enabled: false, Present: true });
        ViseManager.SetEnabled(Runtime, true); Assert.IsTrue(ViseManager.Inspect(Runtime).Enabled);
        File.WriteAllBytes(At("xinput1_4.dll"), ModCatalogueTests.Native());
        Assert.ThrowsExactly<IOException>(() => ViseManager.SetEnabled(Runtime, false));
        Assert.IsTrue(File.Exists(At("xinput1_4.dll")));
    }

    [TestMethod]
    public void HealthCheckReportsWhatStopsModsLoading()
    {
        Assert.IsFalse(ViseHealth.Check(Runtime, null).Any(f => f.Problem && f.Text.Contains("log", StringComparison.OrdinalIgnoreCase)));
        Directory.CreateDirectory(At("mods/stream/pack")); File.WriteAllText(At("mods/stream/pack/a.zft"), "a"); File.WriteAllText(At("mods/loose.zft"), "a");
        File.WriteAllBytes(At("plugins/strange.asi"), ModCatalogueTests.Native()); File.WriteAllBytes(At("plugins/ViceHook.dll"), Plugin());
        File.WriteAllText(At("vise.ini"), "[vise]\nenable_overlay=false\nmax_scripts=1\n"); File.WriteAllText(At("scripts/second.luau"), "x");
        File.WriteAllText(At("vise.log"), "10:00 [INFO] fine\n10:01 [WARN] careful\n10:02 [ERROR] plugin failed\n10:03 [ERROR] plugin failed\n");
        var findings = ViseHealth.Check(Runtime, null); var problems = findings.Where(f => f.Problem).Select(f => f.Text).ToArray();
        foreach (string expected in new[] { "vise-vfs", "mods/loose.zft", "strange.asi", "plugins/ViceHook.dll", "at most 1", "careful" })
            Assert.IsTrue(problems.Any(p => p.Contains(expected, StringComparison.Ordinal)), expected + " | " + string.Join(" | ", problems));
        Assert.AreEqual(1, problems.Count(p => p.Contains("plugin failed", StringComparison.Ordinal)));
        Assert.IsTrue(findings.Any(f => !f.Problem && f.Text.Contains("overlay", StringComparison.Ordinal)));
        Assert.IsFalse(problems.Any(p => p.Contains("fine", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void OfficialInstallRecordsStayCurrentAndDriveUninstall()
    {
        string Sum(string name) => ModManager.Hash(File.ReadAllBytes(At(name))).ToLowerInvariant();
        string[] names = ["vise_core.dll", "xinput1_4.dll", "ViceHook.dll", "profiles/1.0.2.1.json", "plugins/vise-menu.asi", "scripts/example.luau", "vise.ini"];
        // As if VISE's own installer had put it there, keeping an earlier loader aside.
        Directory.Delete(Path.Combine(temporary.FullName, "data"), true);
        File.WriteAllText(At(".vise-install-manifest.json"), JsonSerializer.Serialize(new { schema = "vise.installer_manifest.v1", trainer_menu = "vise", installed_files = names, file_hashes = names.ToDictionary(n => n, Sum) }));
        File.WriteAllText(At("xinput1_4.dll.pre-vise.bak"), "older"); File.WriteAllText(At("xinput1_4.dll.pre-vise.bak-2"), "newest loader");
        var update = ViseManagerTests.Files(); update["vise_core.dll"] = ModCatalogueTests.Native(timestamp: 7); update["scripts/new.luau"] = Text("new"); update["scripts/example.luau"] = Text("newer example");
        ViseManagerTests.AddChecksums(update); InstallVise(update);
        Assert.AreEqual("newer example", File.ReadAllText(At("scripts/example.luau")));
        using (var record = JsonDocument.Parse(File.ReadAllBytes(At(".vise-install-manifest.json"))))
        {
            Assert.AreEqual("vise", record.RootElement.GetProperty("trainer_menu").GetString());
            var hashes = record.RootElement.GetProperty("file_hashes");
            Assert.AreEqual(Sum("vise_core.dll"), hashes.GetProperty("vise_core.dll").GetString()); Assert.AreEqual(Sum("scripts/new.luau"), hashes.GetProperty("scripts/new.luau").GetString());
        }
        Manager.Uninstall(Manager.PrepareUninstall(Runtime), default);
        Assert.AreEqual("newest loader", File.ReadAllText(At("xinput1_4.dll")));
        Assert.IsFalse(File.Exists(At(".vise-install-manifest.json"))); Assert.IsFalse(File.Exists(At("profiles/1.0.2.1.json"))); Assert.IsFalse(File.Exists(At("scripts/new.luau")));
        Assert.IsTrue(File.Exists(At("vise.ini")));
    }
}
