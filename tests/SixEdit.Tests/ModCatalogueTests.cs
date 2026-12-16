using System.Buffers.Binary;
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
public class ModCatalogueTests
{
    private DirectoryInfo temporary = null!;
    private string Folder => Path.Combine(temporary.FullName, "mods");
    private GameLaunchProfile Launcher => new(Guid.NewGuid(), "larp", Path.Combine(temporary.FullName, "larp.exe"), temporary.FullName);
    private static readonly Uri Source = new("https://libertycity.net/files/gta-6/12345-example.html");
    private static CatalogueMod Mod => new("Example", "Author", Source, "Summary", "100 Bytes");
    [TestInitialize] public void Start()
    {
        temporary = Directory.CreateTempSubdirectory("SixEdit-catalogue-");
        File.WriteAllBytes(Launcher.Executable, []);
    }
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-catalogue-", StringComparison.Ordinal) && temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private static byte[] Zip(params (string Name, byte[] Bytes)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in files) { using var entry = zip.CreateEntry(file.Name).Open(); entry.Write(file.Bytes); }
        return memory.ToArray();
    }
    // A minimal x64 PE DLL with optional imports. It contains no executable code.
    internal static byte[] Native(string? dependency = null, string? function = null, int timestamp = 0, int? exportOrdinal = null, string? exportName = null)
    {
        var bytes = new byte[2048];
        void U16(int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), value);
        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
        U16(0, 0x5a4d); U32(0x3c, 128); U32(128, 0x4550);
        U16(132, 0x8664); U16(134, 1); U32(136, (uint)timestamp); U16(148, 240); U16(150, 0x2022);
        int optional = 152;
        U16(optional, 0x20b); U32(optional + 32, 4096); U32(optional + 36, 512);
        U32(optional + 56, 8192); U32(optional + 60, 512); U16(optional + 68, 3); U32(optional + 108, 16);
        int section = optional + 240;
        Encoding.ASCII.GetBytes(".rdata").CopyTo(bytes, section);
        U32(section + 8, 1536); U32(section + 12, 4096); U32(section + 16, 1536); U32(section + 20, 512); U32(section + 36, 0x40000040);
        if (dependency is not null)
        {
            U32(optional + 120, 4096); U32(optional + 124, 40);
            U32(512, 4192); U32(524, 4160); U32(528, 4192);
            Encoding.ASCII.GetBytes(dependency + "\0").CopyTo(bytes, 576);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(608), function?.StartsWith('#') == true ? 0x8000000000000000UL | ulong.Parse(function[1..]) : 4224);
            Encoding.ASCII.GetBytes((function ?? "NeededFunction") + "\0").CopyTo(bytes, 642);
        }
        if (exportOrdinal is not null || exportName is not null)
        {
            int ordinal = exportOrdinal ?? 1;
            U32(optional + 112, 4400); U32(optional + 116, 120);
            U32(816 + 16, (uint)ordinal); U32(816 + 20, 1); U32(816 + 28, 4496);
            U32(912, 4608); bytes[1024] = 0xc3;
            if (exportName is not null)
            {
                U32(816 + 24, 1); U32(816 + 32, 4504); U32(816 + 36, 4512);
                U32(920, 4530); U16(928, 0); Encoding.ASCII.GetBytes(exportName + "\0").CopyTo(bytes, 946);
            }
        }
        return bytes;
    }
    private static CatalogueDetails Details(byte[]? package, string notes = "A native plugin.")
    {
        var variant = new CatalogueVariant("Standard", "example.zip", new Uri("https://libertycity.net/index.php?do=files&op=showfile&v2=0&lid=12345"), package is null ? new string('A', 64) : ModManager.Hash(package), false);
        return new(Mod, notes, [variant], []);
    }

    [TestMethod]
    public void ListingUsesStructuredMetadataAndKeepsOnlyTheRequestedGameCategory()
    {
        string html = "<script type='application/ld+json'>" + JsonSerializer.Serialize(new
        {
            @type = "CollectionPage", hasPart = new[]
            {
                new { name = "Example &amp; test", author = new { name = "Author" }, category = "GTA 6 / Mods / Scripts", downloadUrl = Source.AbsoluteUri, description = "Some <b>text</b>", fileSize = "100 Bytes" },
                new { name = "Other game", author = new { name = "Author" }, category = "GTA 5 / Mods", downloadUrl = "https://libertycity.net/files/gta-5/678-other.html", description = "Other", fileSize = "100 Bytes" }
            }
        }).Replace("\"type\":", "\"@type\":") + "</script><a href='/files/gta-6/mods/page-2/#files'>Next</a>";
        var page = LibertyCityCatalogue.ParsePage(html, 1);
        Assert.IsTrue(page.HasNext); Assert.AreEqual(1, page.Mods.Count); Assert.AreEqual("Example & test", page.Mods[0].Name);
        Assert.AreEqual("Some text", page.Mods[0].Summary);
    }

    private static string DetailsHtml(string hash) => """
        <div class="file_story"><div id='file-id-12345' class="description_text"><div><p>Requires ViceHook 0.9.0.</p><ul><li>Install only one edition.</li></ul></div><a href="https://github.com/author/project?ref=libertycity.net">Source</a></div></div>
        <ul class="download_files_list"><li class="internal"><div class="filenote">Native edition</div><span class="filename">example.zip</span><div class="virustotal green"><a href="https://www.virustotal.com/gui/file/HASH">Report</a></div><a data-href="/index.php?do=files&amp;op=showfile&amp;v2=0&amp;lid=12345">Download</a></li></ul>
        """.Replace("HASH", hash);

    [TestMethod]
    public void DetailParsingRetainsNestedNotesVariantsHashesAndSourceRepository()
    {
        var details = LibertyCityCatalogue.ParseDetails(Mod, DetailsHtml(new string('a', 64)));
        StringAssert.Contains(details.Description, "Requires ViceHook 0.9.0.");
        StringAssert.Contains(details.Description, "Install only one edition.");
        Assert.AreEqual("Native edition", details.Variants.Single().Name);
        Assert.AreEqual(new string('A', 64), details.Variants.Single().Sha256);
        Assert.AreEqual("https://github.com/author/project", details.Repositories.Single().AbsoluteUri);
    }

    [TestMethod]
    public void ChangedOrBlockedPagesCannotMasqueradeAsAnEmptySuccessfulCatalogue()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => LibertyCityCatalogue.ParsePage("<html>Please verify</html>", 1));
        Assert.ThrowsExactly<InvalidDataException>(() => LibertyCityCatalogue.ParseDetails(Mod, "<html>Summary only</html>"));
    }

    [TestMethod]
    public void SafeNativePackageCanProduceAPlanWhileUnknownGameplayRemainsExplicit()
    {
        byte[] package = Zip(("Example.asi", Native())); var details = Details(package);
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsFalse(report.Blocked, string.Join("\n", report.Checks));
        Assert.IsTrue(report.HasUnknowns); Assert.IsNotNull(report.Plan);
        Assert.IsTrue(report.Checks.Any(c => c.Subject.Contains("architecture", StringComparison.Ordinal) && c.State == "Checked"));
        Assert.IsFalse(Directory.Exists(Folder));
    }

    [TestMethod]
    [DataRow("Requires VISE and a companion program.")]
    [DataRow("ReShade addon64 required.")]
    [DataRow("Requires Python and an API key.")]
    public void ExternalToolsAndCompanionServicesPreventAutomaticInstallation(string notes)
    {
        var details = Details(null, notes);
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0]).Blocked);
    }

    [TestMethod]
    public void DisabledAndMissingDependenciesAreNotCountedAsInstalled()
    {
        Directory.CreateDirectory(Folder); File.WriteAllBytes(Path.Combine(Folder, "ViceHook.dll.disabled"), Native());
        var package = Zip(("Example.asi", Native())); var details = Details(package, "Requires ViceHook 0.9.0.");
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsTrue(report.Blocked);
        Assert.IsTrue(report.Checks.Any(c => c.Subject == "ViceHook" && c.State == "Missing"));
    }

    [TestMethod]
    public void AFileNamedViceHookIsNotAcceptedWithoutTheExpectedNativeApi()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "ViceHook.dll"), Native());
        var details = Details(null, "Requires ViceHook.");
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0]);
        Assert.IsTrue(report.Blocked);
        Assert.IsTrue(report.Checks.Any(c => c.Subject == "ViceHook.dll binary" && c.State == "Incompatible"));
    }

    [TestMethod]
    public void MissingDllAndMissingImportedExportsAreReported()
    {
        var package = Zip(("Example.asi", Native("Needed.dll"))); var details = Details(package);
        var missing = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsTrue(missing.Checks.Any(c => c.Subject == "Needed.dll" && c.State == "Missing"));
        Directory.CreateDirectory(Folder); File.WriteAllBytes(Path.Combine(Folder, "Needed.dll"), Native());
        var wrongApi = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsTrue(wrongApi.Checks.Any(c => c.Subject == "Needed.dll API" && c.State == "Incompatible"));
    }

    [TestMethod]
    public void OrdinalExportsAndTransitiveNonSystemDependenciesAreChecked()
    {
        Directory.CreateDirectory(Folder);
        string dependency = Path.Combine(Folder, "Needed.dll");
        File.WriteAllBytes(dependency, Native(exportOrdinal: 41));
        byte[] package = Zip(("Example.asi", Native("Needed.dll", "#41"))); var details = Details(package);
        var valid = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsFalse(valid.Blocked, string.Join("\n", valid.Checks));
        Assert.IsTrue(valid.Checks.Any(c => c.Subject == "Needed.dll ordinals" && c.State == "Checked"));
        File.WriteAllBytes(dependency, Native(exportOrdinal: 42));
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package).Blocked);
        File.WriteAllBytes(dependency, Native("Child.dll", exportOrdinal: 41));
        var missingChild = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsTrue(missingChild.Checks.Any(c => c.Subject == "Child.dll" && c.State == "Missing"));
    }

    [TestMethod]
    public void LockedReplacementTargetsBlockTheInstallReviewWithoutWriting()
    {
        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, "Example.asi"); File.WriteAllBytes(file, Native(timestamp: 1));
        byte[] before = File.ReadAllBytes(file);
        byte[] package = Zip(("Example.asi", Native())); var details = Details(package);
        using (var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
            Assert.IsTrue(report.Blocked);
            Assert.IsTrue(report.Checks.Any(c => c.Subject == "Example.asi availability" && c.State == "Blocked"));
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(file));
    }

    [TestMethod]
    public void ManagedAndWrongArchitecturePluginsAreNotTreatedAsCompatibleNativeMods()
    {
        var managed = Zip(("Example.asi", File.ReadAllBytes(typeof(ModManager).Assembly.Location))); var managedDetails = Details(managed);
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, managedDetails, managedDetails.Variants[0], managed).Blocked);
        byte[] x86 = Native(); BinaryPrimitives.WriteUInt16LittleEndian(x86.AsSpan(132), 0x14c);
        var wrongArchitecture = Zip(("Example.asi", x86)); var wrongDetails = Details(wrongArchitecture);
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, wrongDetails, wrongDetails.Variants[0], wrongArchitecture).Blocked);
    }

    [TestMethod]
    public void GameBuildChecksUseTheSelectedImageInsteadOfTheLauncherName()
    {
        var details = Details(null, "Game build 1.0.2.1. Works under larp.");
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0]).Checks.Any(c => c.Subject == "Game build" && c.State == "Unknown"));
        string image = Path.Combine(temporary.FullName, "game_scarlett_master.exe"); File.WriteAllBytes(image, Native(timestamp: 1794606036));
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], gameImage: image).Checks.Any(c => c.Subject == "Game build" && c.State == "Checked"));
        File.WriteAllBytes(image, Native(timestamp: 1));
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], gameImage: image).Blocked);
    }

    [TestMethod]
    public void PackageInstructionsAndLuaManifestDependenciesAreInspected()
    {
        var package = Zip(("scripts/example/main.lua", "print('test')"u8.ToArray()), ("README.txt", "Requires Python 3 and an API key."u8.ToArray()),
            ("scripts/example/manifest.ini", "min_vicehook=999.0.0"u8.ToArray()));
        var details = Details(package);
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsTrue(report.Blocked);
        Assert.IsTrue(report.Checks.Any(c => c.Subject == "ViceMenu Lua support" && c.State == "Missing"));
        Assert.IsTrue(report.Checks.Any(c => c.Subject.StartsWith("Package instructions:", StringComparison.Ordinal)));
        Assert.IsTrue(report.Checks.Any(c => c.Subject == "Lua minimum ViceHook"));
    }

    [TestMethod]
    public void DeveloperUtilityMentionsRemainReviewableWithoutBecomingFalseRuntimeRequirements()
    {
        var package = Zip(("Example.asi", Native()), ("README.md", "Developer utilities include Python data sync scripts. Build instructions are optional."u8.ToArray()));
        var details = Details(package);
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsFalse(report.Blocked, string.Join("\n", report.Checks));
        Assert.IsTrue(report.HasUnknowns);
    }

    [TestMethod]
    public void ReferencesToThePublishedViceHookListingAreResolvedAsRequirements()
    {
        var details = Details(null, "Runs on [lcmod=249868] 0.7.0 or newer.");
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0]);
        Assert.IsTrue(report.Blocked);
        Assert.IsTrue(report.Checks.Any(c => c.Subject == "ViceHook" && c.State == "Missing"));
    }

    [TestMethod]
    public void RepeatedReadOnlyReviewsRemainStableWhenNoFilesChange()
    {
        var package = Zip(("Example.asi", Native())); var details = Details(package);
        var profile = Launcher;
        var before = ModCompatibility.Review(profile, Folder, details, details.Variants[0], package);
        var after = ModCompatibility.Review(profile, Folder, details, details.Variants[0], package);
        CollectionAssert.AreEqual(before.Checks.ToArray(), after.Checks.ToArray());
        CollectionAssert.AreEqual(before.Plan!.Expected.ToArray(), after.Plan!.Expected.ToArray());
    }

    [TestMethod]
    public void WrapperLayoutsDoNotInstallRootScriptsAndBundledHooksRemainBlocked()
    {
        var package = Zip(("mods/Example.asi", Native()), ("install.bat", "do not execute"u8.ToArray())); var details = Details(package);
        var report = ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], package);
        Assert.IsNotNull(report.Plan); Assert.AreEqual(1, report.Plan.Files.Count);
        Assert.IsTrue(report.Plan.Files.ContainsKey("Example.asi"));
        var bundled = Zip(("Example.asi", Native()), ("ViceHook.dll", Native())); var bundleDetails = Details(bundled);
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, bundleDetails, bundleDetails.Variants[0], bundled).Blocked);
    }

    [TestMethod]
    public void MismatchedHashesAndUnsafePathsCannotProduceAnInstallPlan()
    {
        var package = Zip(("Example.asi", Native())); var details = Details(package);
        var other = Zip(("Example.asi", Native(timestamp: 12)));
        Assert.IsNull(ModCompatibility.Review(Launcher, Folder, details, details.Variants[0], other).Plan);
        var malicious = Zip(("Example.asi", Native()), ("../bad.txt", "bad"u8.ToArray())); var maliciousDetails = Details(malicious);
        Assert.IsTrue(ModCompatibility.Review(Launcher, Folder, maliciousDetails, maliciousDetails.Variants[0], malicious).Blocked);
        Assert.IsFalse(Directory.Exists(Folder));
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    [TestMethod]
    public async Task DownloadUsesTheAuthorsAssetOnlyWhenItsDigestMatchesTheSelectedVariant()
    {
        byte[] zip = Zip(("Example.asi", Native())); var details = Details(zip) with { Repositories = [new Uri("https://github.com/author/project")] };
        string digest = "sha256:" + ModManager.Hash(zip);
        using var http = new HttpClient(new Reply(request => request.RequestUri!.Host == "api.github.com"
            ? new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new[] { new { assets = new[] { new { name = "example.zip", digest, browser_download_url = "https://github.com/author/project/releases/download/v1/example.zip" } } } })) }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        var package = await new LibertyCityCatalogue(http).DownloadAsync(details, details.Variants[0], default);
        CollectionAssert.AreEqual(zip, package.Bytes);
        Assert.IsFalse(Directory.Exists(Folder));
    }

    [TestMethod]
    public async Task BrowserVerificationAndUntrustedRedirectsAreNotBypassed()
    {
        var details = Details(null);
        using var http = new HttpClient(new Reply(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in to download</html>") }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new LibertyCityCatalogue(http).DownloadAsync(details, details.Variants[0], default));
        using var redirects = new HttpClient(new Reply(_ => { var reply = new HttpResponseMessage(HttpStatusCode.Redirect); reply.Headers.Location = new Uri("http://127.0.0.1/secret"); return reply; }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new LibertyCityCatalogue(redirects).PageAsync(1, default));
    }
}
