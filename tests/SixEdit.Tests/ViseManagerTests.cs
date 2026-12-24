using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ViseManagerTests
{
    private DirectoryInfo temporary = null!;
    private string Runtime => Path.Combine(temporary.FullName, "runtime", "bin");
    private string Mods => Path.Combine(temporary.FullName, "runtime", "mods");
    private string Data => Path.Combine(temporary.FullName, "data");
    [TestInitialize] public void Start()
    {
        temporary = Directory.CreateTempSubdirectory("SixEdit-vise-");
        Directory.CreateDirectory(Runtime); File.WriteAllBytes(Path.Combine(Runtime, "larp.exe"), []);
    }
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-vise-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private static byte[] Proxy()
    {
        byte[] bytes = ModCatalogueTests.Native();
        Encoding.ASCII.GetBytes("vise_core.dll\0vise_core_bootstrap\0").CopyTo(bytes, 1200);
        return bytes;
    }
    internal static byte[] Zip(Dictionary<string, byte[]> files)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in files)
            { using var entry = archive.CreateEntry("VISE-Runner-Bundle-0.6.2-windows-x64/" + file.Key).Open(); entry.Write(file.Value); }
        return memory.ToArray();
    }
    internal static Dictionary<string, byte[]> Files()
    {
        var manifest = new
        {
            schema = "vise.bundle_manifest.v1", version = "0.6.2", platform = "windows-x64", target_build = "1.0.2.1", entry_proxy = "xinput1_4.dll", core_library = "vise_core.dll",
            bundled_plugins = new[] { "plugins/vise-menu.asi", "plugins/vise-luau.asi" },
            preserved_user_files = new[] { "vise.ini", "plugins/vise-menu-settings.json", "plugins/vise-mnk.ini", "plugins/locales/" }
        };
        var files = new Dictionary<string, byte[]>
        {
            ["vise-bundle.json"] = JsonSerializer.SerializeToUtf8Bytes(manifest),
            ["xinput1_4.dll"] = Proxy(), ["vise_core.dll"] = ModCatalogueTests.Native(),
            ["ViceHook.dll"] = ModCatalogueTests.Native(exportName: "vise_compat_vicehook_init"),
            ["profiles/1.0.2.1.json"] = "{}"u8.ToArray(), ["vise.ini"] = "[vise]\ntick_hz=60"u8.ToArray(),
            ["plugins/vise-menu.asi"] = ModCatalogueTests.Native(), ["plugins/vise-luau.asi"] = ModCatalogueTests.Native(),
            ["plugins/vise-menu-settings.json"] = "{}"u8.ToArray(), ["plugins/vise-mnk.ini"] = "default=1"u8.ToArray(),
            ["scripts/example.luau"] = "print('default')"u8.ToArray(), ["plugins/locales/README.txt"] = "default locale"u8.ToArray(),
            ["mods/user.txt"] = "not deployed"u8.ToArray(), ["Install-VISE.cmd"] = "do not execute"u8.ToArray()
        };
        AddChecksums(files); return files;
    }
    internal static void AddChecksums(Dictionary<string, byte[]> files)
    {
        files.Remove("SHA256SUMS.txt");
        files["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(string.Join("\n", files.Select(p => ModManager.Hash(p.Value) + "  " + p.Key)) + "\n");
    }
    internal static ViseRelease Release(byte[] zip) => new("v0.6.2", "VISE-Runner-Bundle-0.6.2-windows-x64.zip", new Uri("https://github.com/letilav0/VISE/releases/download/v0.6.2/VISE-Runner-Bundle-0.6.2-windows-x64.zip"), ModManager.Hash(zip));

    [TestMethod]
    public void RuntimeDiscoveryUsesTheRunnerDirectoryAndNeverTheRawGameFolder()
    {
        var launcher = new GameLaunchProfile(Guid.NewGuid(), "CNF", Path.Combine(temporary.FullName, "series-s.cmd"), Directory.GetParent(Runtime)!.FullName);
        Assert.AreEqual(Runtime, ViseManager.FindRunnerFolder(launcher));
        Assert.AreEqual(Runtime, ViseManager.FindRunnerFolder(launcher with { Executable = Path.Combine(Runtime, "larp.exe"), WorkingDirectory = temporary.FullName }));
        string game = Directory.CreateDirectory(Path.Combine(temporary.FullName, "game")).FullName;
        File.WriteAllBytes(Path.Combine(game, "game_scarlett_master.exe"), []);
        Assert.IsNull(ViseManager.FindRunnerFolder(launcher with { WorkingDirectory = game }));
    }

    [TestMethod]
    public void BundleInstallsRuntimeOnlyAndKeepsExistingConfigsAndCustomAssets()
    {
        Directory.CreateDirectory(Path.Combine(Runtime, "plugins", "locales"));
        Directory.CreateDirectory(Path.Combine(Runtime, "scripts")); Directory.CreateDirectory(Path.Combine(Runtime, "mods"));
        File.WriteAllText(Path.Combine(Runtime, "vise.ini"), "personal config");
        File.WriteAllText(Path.Combine(Runtime, "plugins", "vise-menu-settings.json"), "{\"custom\":true}");
        File.WriteAllText(Path.Combine(Runtime, "plugins", "locales", "README.txt"), "personal locale");
        File.WriteAllText(Path.Combine(Runtime, "scripts", "example.luau"), "personal script");
        File.WriteAllText(Path.Combine(Runtime, "mods", "user.txt"), "personal mod");
        var zip = Zip(Files()); var plan = ViseManager.PrepareInstall(Runtime, zip, Release(zip), true);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "vise_core.dll")));
        new ModManager(Data).Install(plan, default);
        Assert.AreEqual("personal config", File.ReadAllText(Path.Combine(Runtime, "vise.ini")));
        Assert.AreEqual("{\"custom\":true}", File.ReadAllText(Path.Combine(Runtime, "plugins", "vise-menu-settings.json")));
        Assert.AreEqual("personal locale", File.ReadAllText(Path.Combine(Runtime, "plugins", "locales", "README.txt")));
        Assert.AreEqual("personal script", File.ReadAllText(Path.Combine(Runtime, "scripts", "example.luau")));
        Assert.AreEqual("personal mod", File.ReadAllText(Path.Combine(Runtime, "mods", "user.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "Install-VISE.cmd")));
        Assert.IsTrue(ViseManager.Inspect(Runtime).Enabled);
        Assert.AreEqual("0.6.2", ViseManager.Inspect(Runtime).Version);
        Assert.AreEqual(0, ViseManager.PrepareInstall(Runtime, zip, Release(zip), true).Files.Count);
    }

    [TestMethod]
    public void UpdatesKeepTheProxyPluginsAndScriptsDisabled()
    {
        Directory.CreateDirectory(Path.Combine(Runtime, "plugins", ".disabled")); Directory.CreateDirectory(Path.Combine(Runtime, "scripts", ".disabled"));
        File.WriteAllText(Path.Combine(Runtime, "xinput1_4.dll.off"), "old proxy");
        File.WriteAllText(Path.Combine(Runtime, "plugins", ".disabled", "vise-menu.asi"), "old trainer");
        File.WriteAllText(Path.Combine(Runtime, "scripts", ".disabled", "example.luau"), "custom disabled script");
        var zip = Zip(Files());
        new ModManager(Data).Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "xinput1_4.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "plugins", "vise-menu.asi")));
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "scripts", "example.luau")));
        Assert.AreEqual("custom disabled script", File.ReadAllText(Path.Combine(Runtime, "scripts", ".disabled", "example.luau")));
        var installation = ViseManager.Inspect(Runtime);
        Assert.IsTrue(installation.Present); Assert.IsFalse(installation.Enabled); Assert.IsTrue(installation.MenuPresent);
    }

    [TestMethod]
    public void OptionalTrainerIsNotAddedWhenItIsNotRequested()
    {
        var zip = Zip(Files());
        new ModManager(Data).Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), false), default);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "plugins", "vise-menu.asi")));
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "plugins", "vise-luau.asi")));
    }

    [TestMethod]
    public void ReinstallingTheSameReleaseRestoresMissingFilesAndCanAddTheTrainer()
    {
        var zip = Zip(Files()); var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), false), default);
        File.Delete(Path.Combine(Runtime, "vise_core.dll")); File.Delete(Path.Combine(Runtime, "xinput1_4.dll"));
        File.WriteAllText(Path.Combine(Runtime, "vise.ini"), "personal config");
        File.WriteAllText(Path.Combine(Runtime, "scripts", "example.luau"), "personal script");
        Assert.IsFalse(ViseManager.Inspect(Runtime).Enabled);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, manager.ShippedViseFiles(Runtime)), default);
        var repaired = ViseManager.Inspect(Runtime);
        Assert.IsTrue(repaired.Enabled); Assert.IsTrue(repaired.MenuPresent);
        Assert.AreEqual("personal config", File.ReadAllText(Path.Combine(Runtime, "vise.ini")));
        Assert.AreEqual("personal script", File.ReadAllText(Path.Combine(Runtime, "scripts", "example.luau")));
    }

    [TestMethod]
    public void UpdatesReplaceShippedScriptsAndTranslationsButKeepEditedOnes()
    {
        var old = Files();
        old["scripts/lib/ui.luau"] = "old library"u8.ToArray(); old["plugins/locales/de.json"] = "{\"old\":1}"u8.ToArray(); old["plugins/locales/fr.json"] = "{\"old\":1}"u8.ToArray();
        AddChecksums(old); var zip = Zip(old); var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        File.WriteAllText(Path.Combine(Runtime, "scripts", "example.luau"), "edited script");
        File.WriteAllText(Path.Combine(Runtime, "plugins", "locales", "fr.json"), "{\"mine\":1}");
        var next = new Dictionary<string, byte[]>(old)
        {
            ["scripts/lib/ui.luau"] = "new library"u8.ToArray(), ["scripts/example.luau"] = "new example"u8.ToArray(),
            ["plugins/locales/de.json"] = "{\"new\":1}"u8.ToArray(), ["plugins/locales/fr.json"] = "{\"new\":1}"u8.ToArray()
        };
        AddChecksums(next); zip = Zip(next);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, manager.ShippedViseFiles(Runtime)), default);
        Assert.AreEqual("new library", File.ReadAllText(Path.Combine(Runtime, "scripts", "lib", "ui.luau")));
        Assert.AreEqual("{\"new\":1}", File.ReadAllText(Path.Combine(Runtime, "plugins", "locales", "de.json")));
        Assert.AreEqual("edited script", File.ReadAllText(Path.Combine(Runtime, "scripts", "example.luau")));
        Assert.AreEqual("{\"mine\":1}", File.ReadAllText(Path.Combine(Runtime, "plugins", "locales", "fr.json")));
    }

    [TestMethod]
    [DataRow(".vise-install-manifest.json", "{\"file_hashes\":{\"scripts/example.luau\":\"HASH\"}}")]
    [DataRow(".vise-manage-manifest.json", "{\"files\":[{\"path\":\"scripts/example.luau\",\"sha256\":\"HASH\"}]}")]
    public void VisesOwnInstallRecordsIdentifyShippedScripts(string name, string record)
    {
        string script = Path.Combine(Directory.CreateDirectory(Path.Combine(Runtime, "scripts")).FullName, "example.luau");
        File.WriteAllText(script, "shipped earlier");
        File.WriteAllText(Path.Combine(Runtime, name), record.Replace("HASH", ModManager.Hash("shipped earlier"u8.ToArray()).ToLowerInvariant()));
        var zip = Zip(Files()); var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, manager.ShippedViseFiles(Runtime)), default);
        Assert.AreEqual("print('default')", File.ReadAllText(script));
    }

    [TestMethod]
    public void DisablingInAViseFolderUsesItsConventionAndUpdatesNeverReenableEitherForm()
    {
        var zip = Zip(Files()); var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        var menu = LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Name == "vise-menu.asi");
        LauncherMods.SetEnabled(menu, false);
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "plugins", ".disabled", "vise-menu.asi")));
        // Files switched off by earlier 6edit versions have a suffix instead.
        File.Move(Path.Combine(Runtime, "plugins", "vise-luau.asi"), Path.Combine(Runtime, "plugins", "vise-luau.asi.disabled"));
        var next = Files(); next["plugins/vise-menu.asi"] = next["plugins/vise-luau.asi"] = ModCatalogueTests.Native(timestamp: 7); AddChecksums(next); zip = Zip(next);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "plugins", "vise-menu.asi")));
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "plugins", "vise-luau.asi")));
        CollectionAssert.AreEqual(next["plugins/vise-luau.asi"], File.ReadAllBytes(Path.Combine(Runtime, "plugins", "vise-luau.asi.disabled")));
        LauncherMods.SetEnabled(LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Name == "vise-menu.asi"), true);
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "plugins", "vise-menu.asi")));
    }

    private static byte[] Kerosene(byte[] plugin, string text)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in new Dictionary<string, byte[]>
            {
                ["mods/Kerosene.asi"] = plugin, ["mods/Kerosene/items.txt"] = Encoding.UTF8.GetBytes(text), ["mods/Kerosene/locations.txt"] = Encoding.UTF8.GetBytes(text),
                ["mods/Kerosene/locales/en-US.ini"] = Encoding.UTF8.GetBytes(text), ["mods/Kerosene/updater/run.bat"] = "no"u8.ToArray(), ["mods/ViceHook.dll"] = "no"u8.ToArray()
            })
            { using var entry = archive.CreateEntry(file.Key).Open(); entry.Write(file.Value); }
        return memory.ToArray();
    }
    private static byte[] KeroseneBundle(byte[] plugin, string text)
    {
        var files = Files(); files["optional/kerosene.zip"] = Kerosene(plugin, text); files["licenses/Kerosene.txt"] = "MIT"u8.ToArray();
        AddChecksums(files); return Zip(files);
    }
    private string Read(string name) => File.ReadAllText(Path.Combine(Runtime, name));

    [TestMethod]
    public void KeroseneIsOptionalAndIndependentOfViseMenu()
    {
        var zip = KeroseneBundle(ModCatalogueTests.Native(), "one"); var manager = new ModManager(Data);
        Assert.IsFalse(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true).Files.Keys.Any(n => n.Contains("Kerosene", StringComparison.OrdinalIgnoreCase)));
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), false, null, true), default);
        var installed = ViseManager.Inspect(Runtime);
        Assert.IsTrue(installed.KerosenePresent); Assert.IsFalse(installed.MenuPresent);
        Assert.AreEqual("one", Read("plugins/Kerosene/items.txt")); Assert.AreEqual("MIT", Read("licenses/Kerosene.txt"));
        StringAssert.Contains(Read("plugins/Kerosene/settings.ini"), "noclip_key=none"); StringAssert.Contains(Read("ViceHook.ini"), "reload_key=145");
        Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "plugins", "Kerosene", "updater"))); Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "optional")));
        CollectionAssert.AreEqual(Files()["ViceHook.dll"], File.ReadAllBytes(Path.Combine(Runtime, "ViceHook.dll")));
        Assert.AreEqual(1, LauncherMods.Scan(null, Runtime).Count(m => m.Mod.Name == "Kerosene.asi"));
        manager.Uninstall(manager.PrepareUninstall(Runtime), default);
        CollectionAssert.AreEqual(new[] { "settings.ini" }, Directory.GetFiles(Path.Combine(Runtime, "plugins", "Kerosene"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray());
        Assert.IsFalse(ViseManager.Inspect(Runtime).KerosenePresent);
    }

    [TestMethod]
    public void KeroseneUpdatesInPlaceAndKeepsEditedDataAndSettings()
    {
        var zip = KeroseneBundle(ModCatalogueTests.Native(), "one"); var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, null, true), default);
        File.WriteAllText(Path.Combine(Runtime, "plugins", "Kerosene", "locations.txt"), "mine"); File.WriteAllText(Path.Combine(Runtime, "plugins", "Kerosene", "settings.ini"), "menu_key=F7");
        LauncherMods.SetEnabled(LauncherMods.Scan(null, Runtime).Single(m => m.Mod.Name == "Kerosene.asi"), false);
        var plugin = ModCatalogueTests.Native(timestamp: 9); zip = KeroseneBundle(plugin, "two");
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, manager.ShippedViseFiles(Runtime), true), default);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "plugins", "Kerosene.asi")));
        CollectionAssert.AreEqual(plugin, File.ReadAllBytes(Path.Combine(Runtime, "plugins", ".disabled", "Kerosene.asi")));
        Assert.AreEqual("two", Read("plugins/Kerosene/items.txt")); Assert.AreEqual("two", Read("plugins/Kerosene/locales/en-US.ini"));
        Assert.AreEqual("mine", Read("plugins/Kerosene/locations.txt")); Assert.AreEqual("menu_key=F7", Read("plugins/Kerosene/settings.ini"));
    }

    [TestMethod]
    public void AnUnrecordedKeroseneCopyIsLeftAloneAndConflictsAreExplained()
    {
        Directory.CreateDirectory(Path.Combine(Runtime, "plugins")); Directory.CreateDirectory(Mods);
        File.WriteAllText(Path.Combine(Runtime, "plugins", "Kerosene.asi"), "own build");
        var zip = KeroseneBundle(ModCatalogueTests.Native(), "one");
        var plan = ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, new ModManager(Data).ShippedViseFiles(Runtime), true);
        Assert.IsFalse(plan.Files.Keys.Any(n => n.StartsWith("plugins/Kerosene", StringComparison.OrdinalIgnoreCase)));
        File.WriteAllText(Path.Combine(Mods, "Kerosene.asi"), "copy"); File.WriteAllText(Path.Combine(Runtime, "vise.ini"), "[vise]\nenable_overlay = false\n");
        Assert.AreEqual(2, ViseManager.CoexistenceWarnings(Runtime, Mods, true).Count);
        Assert.AreEqual(0, ViseManager.CoexistenceWarnings(Runtime, Mods).Count);
        zip = Zip(Files());
        Assert.ThrowsExactly<InvalidDataException>(() => ViseManager.PrepareInstall(Runtime, zip, Release(zip), true, null, true));
    }

    [TestMethod]
    [DataRow("sixmoon.exe", true)]
    [DataRow("larp-znver5.exe", true)]
    [DataRow("vodka-launcher.exe", false)]
    [DataRow("vodka-setup.exe", false)]
    [DataRow("game_scarlett_master.exe", false)]
    public void RunnerNamesFollowVisesListAndExcludeLaunchers(string name, bool runner) => Assert.AreEqual(runner, ViseManager.IsRunnerName(name));

    [TestMethod]
    public void ACurrentOfficialBundleInstallsAndUninstallsInADisposableFolder()
    {
        string? file = Environment.GetEnvironmentVariable("SIXEDIT_VISE_BUNDLE");
        if (string.IsNullOrEmpty(file)) Assert.Inconclusive("Requires a downloaded official VISE runner bundle.");
        byte[] zip = File.ReadAllBytes(file!);
        string name = Path.GetFileName(file!), tag = "v" + name.Split('-')[3];
        var manager = new ModManager(Data);
        manager.Install(ViseManager.PrepareInstall(Runtime, zip, new(tag, name, new Uri("https://github.com/letilav0/VISE"), ModManager.Hash(zip)), true, null, true), default);
        var installed = ViseManager.Inspect(Runtime);
        Assert.IsTrue(installed.Enabled); Assert.IsTrue(installed.MenuPresent); Assert.IsTrue(installed.Packages); Assert.IsTrue(installed.KerosenePresent);
        Assert.IsTrue(File.Exists(Path.Combine(Runtime, "plugins", "Kerosene", "locales", "en-US.ini")));
        Assert.AreEqual(tag, "v" + installed.Version);
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "Install-VISE.cmd"))); Assert.IsFalse(Directory.Exists(Path.Combine(Runtime, "optional")));
        var plan = manager.PrepareUninstall(Runtime);
        Assert.AreEqual(0, plan.Kept.Count); manager.Uninstall(plan, default);
        Assert.IsFalse(ViseManager.Inspect(Runtime).Present);
        Assert.AreEqual(0, Directory.GetFiles(Runtime, "*.asi", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    [DataRow("checksum")]
    [DataRow("unlisted")]
    [DataRow("manifest")]
    public void TamperedUnverifiedAndWrongPlatformBundlesAreRejectedBeforeWriting(string damage)
    {
        var files = Files();
        if (damage == "checksum") files["vise_core.dll"] = "tampered"u8.ToArray();
        if (damage == "unlisted") files["plugins/extra.asi"] = ModCatalogueTests.Native();
        if (damage == "manifest")
        {
            files["vise-bundle.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files["vise-bundle.json"]).Replace("windows-x64", "linux-x64"));
            AddChecksums(files);
        }
        byte[] zip = Zip(files);
        Assert.ThrowsExactly<InvalidDataException>(() => ViseManager.PrepareInstall(Runtime, zip, Release(zip), true));
        Assert.IsFalse(File.Exists(Path.Combine(Runtime, "vise_core.dll")));
    }

    [TestMethod]
    public void CoexistenceWarningsDoNotMisidentifyTheViseBridgeAsStandaloneViceHook()
    {
        Directory.CreateDirectory(Mods);
        File.WriteAllBytes(Path.Combine(Mods, "ViceHook.dll"), ModCatalogueTests.Native(exportName: "getHookVersion"));
        File.WriteAllBytes(Path.Combine(Mods, "ViceMenu.asi"), ModCatalogueTests.Native());
        Assert.IsTrue(ViseManager.CoexistenceWarnings(Runtime, Mods).Any(w => w.Contains("ViceHook and ViceMenu", StringComparison.Ordinal)));
        Assert.IsTrue(ViseManager.CoexistenceWarnings(Runtime, Mods, installing: "v0.9.9").Single().Contains("beside another ViceHook", StringComparison.Ordinal));
        var zip = Zip(Files()); new ModManager(Data).Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        string manifest = Path.Combine(Runtime, "vise-bundle.json");
        Assert.IsTrue(ViseHealth.Check(Runtime, Mods).Any(f => f.Problem && f.Text.Contains("two hooks can conflict", StringComparison.Ordinal)));
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("0.6.2", "0.9.9"));
        Assert.IsTrue(ViseHealth.Check(Runtime, Mods).Any(f => !f.Problem && f.Text.Contains("beside another ViceHook", StringComparison.Ordinal)));
        File.Move(Path.Combine(Mods, "ViceHook.dll"), Path.Combine(Mods, "ViceHook.dll.disabled"));
        File.Move(Path.Combine(Mods, "ViceMenu.asi"), Path.Combine(Mods, "ViceMenu.asi.disabled"));
        string empty = Directory.CreateDirectory(Path.Combine(temporary.FullName, "empty-mods")).FullName;
        Assert.AreEqual(0, ViseManager.CoexistenceWarnings(Runtime, empty).Count, "VISE's own bridge is not a second independent hook engine.");
    }

    [TestMethod]
    public void ReplacingAnotherXinputLoaderRequiresAWarningEvenWithViseCoreFilesPresent()
    {
        File.WriteAllBytes(Path.Combine(Runtime, "vise_core.dll"), ModCatalogueTests.Native());
        File.WriteAllBytes(Path.Combine(Runtime, "xinput1_4.dll"), ModCatalogueTests.Native());
        Assert.IsTrue(ViseManager.CoexistenceWarnings(Runtime, null).Any(w => w.Contains("Another xinput1_4.dll", StringComparison.Ordinal)));
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
    [TestMethod]
    public async Task ReleaseDownloadUsesTheOfficialRunnerBundleAndVerifiesItsHash()
    {
        var zip = Zip(Files()); var release = Release(zip);
        using var http = new HttpClient(new Reply(request => request.RequestUri!.Host == "api.github.com"
            ? new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                tag_name = release.Tag, draft = false, prerelease = false,
                assets = new[] { new { name = release.Name, digest = "sha256:" + release.Sha256, browser_download_url = release.Download.AbsoluteUri } }
            })) }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        var manager = new ViseManager(http);
        var current = await manager.LatestAsync(default);
        CollectionAssert.AreEqual(zip, await manager.DownloadAsync(current, default));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => manager.DownloadAsync(current with { Sha256 = new string('0', 64) }, default));
    }
}
