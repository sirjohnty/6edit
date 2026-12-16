using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class FrameworkUpdateTests
{
    private static readonly ViceHookRelease Hook = new("v0.10.0", "hook.zip", new Uri("https://example.com/hook.zip"), "hash");
    private static readonly ViseRelease Vise = new("v0.6.2", "vise.zip", new Uri("https://example.com/vise.zip"), "hash");

    [TestMethod]
    public void OnlyConfirmedNewerVersionsQualify()
    {
        Assert.IsTrue(FrameworkUpdateChecker.IsNewer("0.9.9.0", "v0.10.0"));
        Assert.IsTrue(FrameworkUpdateChecker.IsNewer("0.6.1", "v0.6.2"));
        Assert.IsFalse(FrameworkUpdateChecker.IsNewer("0.10.0.0", "v0.10.0"));
        Assert.IsFalse(FrameworkUpdateChecker.IsNewer("0.11.0", "v0.10.0"));
        Assert.IsFalse(FrameworkUpdateChecker.IsNewer(null, "v0.10.0"));
        Assert.IsFalse(FrameworkUpdateChecker.IsNewer("custom-build", "v0.10.0"));
        Assert.IsFalse(FrameworkUpdateChecker.IsNewer("0.10.0", null));
    }

    [TestMethod]
    public async Task ChecksOnlyInstalledFrameworksAndDeduplicatesRequests()
    {
        int hooks = 0, vises = 0;
        var pending = new TaskCompletionSource<ViceHookRelease>();
        var checker = new FrameworkUpdateChecker(_ => { hooks++; return pending.Task; }, _ => { vises++; return Task.FromResult(Vise); }, CancellationToken.None);
        await checker.CheckAsync(false, false);
        Assert.AreEqual(0, hooks + vises);
        var first = checker.CheckAsync(true, false);
        var second = checker.CheckAsync(true, false);
        Assert.AreEqual(1, hooks);
        Assert.AreEqual(0, vises);
        pending.SetResult(Hook);
        Assert.AreEqual(Hook, (await first).ViceHook);
        Assert.AreEqual(Hook, (await second).ViceHook);
        Assert.AreEqual(Vise, (await checker.CheckAsync(true, true)).Vise);
        await checker.CheckAsync(true, true);
        Assert.AreEqual(1, hooks);
        Assert.AreEqual(1, vises);
    }

    [TestMethod]
    public async Task FailedCheckDoesNotSuppressOtherFrameworkOrRetryOnNavigation()
    {
        int attempts = 0;
        var checker = new FrameworkUpdateChecker(_ => { attempts++; throw new HttpRequestException("Offline"); }, _ => Task.FromResult(Vise), CancellationToken.None);
        var result = await checker.CheckAsync(true, true);
        Assert.IsTrue(result.ViceHookFailed);
        Assert.IsNull(result.ViceHook);
        Assert.IsFalse(result.ViseFailed);
        Assert.AreEqual(Vise, result.Vise);
        await checker.CheckAsync(true, true);
        Assert.AreEqual(1, attempts);
        var nextOpening = new FrameworkUpdateChecker(_ => { attempts++; return Task.FromResult(Hook); }, _ => Task.FromResult(Vise), CancellationToken.None);
        Assert.AreEqual(Hook, (await nextOpening.CheckAsync(true, false)).ViceHook);
        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public async Task ClosingCancelsOutstandingChecks()
    {
        using var lifetime = new CancellationTokenSource();
        var checker = new FrameworkUpdateChecker(async token => { await Task.Delay(Timeout.Infinite, token); return Hook; }, _ => Task.FromResult(Vise), lifetime.Token);
        var pending = checker.CheckAsync(true, false);
        lifetime.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await pending);
    }

    [TestMethod]
    public void DiscoveryFindsDisabledHookAndExcludesViseBridgeWithoutChangingFiles()
    {
        var temporary = Directory.CreateTempSubdirectory("SixEdit-framework-check-");
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(temporary.FullName, "mods")).FullName;
            var profile = new GameLaunchProfile(Guid.NewGuid(), "Test", Path.Combine(temporary.FullName, "unknown.exe"), temporary.FullName, ModsDirectory: folder);
            Assert.IsFalse(FrameworkUpdateChecker.FindInstalled([profile], CancellationToken.None).ViceHook);
            string hook = Path.Combine(folder, "ViceHook.dll.disabled");
            File.Copy(typeof(ModManager).Assembly.Location, hook);
            Assert.IsNotNull(FrameworkUpdateChecker.ReadViceHook(folder).Version);
            Assert.IsTrue(FrameworkUpdateChecker.FindInstalled([profile with { ModsDirectory = "relative" }, profile], CancellationToken.None).ViceHook);
            byte[] bridge = ModCatalogueTests.Native(exportName: "vise_compat_vicehook_init");
            File.WriteAllBytes(hook, bridge);
            Assert.IsTrue(FrameworkUpdateChecker.ReadViceHook(folder).ViseBridge);
            Assert.IsFalse(FrameworkUpdateChecker.FindInstalled([profile], CancellationToken.None).ViceHook);
            CollectionAssert.AreEqual(bridge, File.ReadAllBytes(hook));
            Assert.AreEqual(1, Directory.GetFiles(folder).Length);
        }
        finally { temporary.Delete(true); }
    }
}
