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
    public void CoexistenceWarningsAreSymmetricButDoNotMisidentifyTheViseBridgeAsStandaloneViceHook()
    {
        Directory.CreateDirectory(Mods);
        File.WriteAllBytes(Path.Combine(Mods, "ViceHook.dll"), ModCatalogueTests.Native(exportName: "getHookVersion"));
        File.WriteAllBytes(Path.Combine(Mods, "ViceMenu.asi"), ModCatalogueTests.Native());
        Assert.IsTrue(ViseManager.CoexistenceWarnings(true, Runtime, Mods).Any(w => w.Contains("ViceHook and ViceMenu", StringComparison.Ordinal)));
        var zip = Zip(Files()); new ModManager(Data).Install(ViseManager.PrepareInstall(Runtime, zip, Release(zip), true), default);
        Assert.IsTrue(ViseManager.CoexistenceWarnings(false, Runtime, Mods).Any(w => w.Contains("VISE is already installed", StringComparison.Ordinal)));
        File.Move(Path.Combine(Mods, "ViceHook.dll"), Path.Combine(Mods, "ViceHook.dll.disabled"));
        File.Move(Path.Combine(Mods, "ViceMenu.asi"), Path.Combine(Mods, "ViceMenu.asi.disabled"));
        string empty = Directory.CreateDirectory(Path.Combine(temporary.FullName, "empty-mods")).FullName;
        Assert.AreEqual(0, ViseManager.CoexistenceWarnings(true, Runtime, empty).Count, "VISE's own bridge is not a second independent hook engine.");
    }

    [TestMethod]
    public void ReplacingAnotherXinputLoaderRequiresAWarningEvenWithViseCoreFilesPresent()
    {
        File.WriteAllBytes(Path.Combine(Runtime, "vise_core.dll"), ModCatalogueTests.Native());
        File.WriteAllBytes(Path.Combine(Runtime, "xinput1_4.dll"), ModCatalogueTests.Native());
        Assert.IsTrue(ViseManager.CoexistenceWarnings(true, Runtime, null).Any(w => w.Contains("Another xinput1_4.dll", StringComparison.Ordinal)));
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
