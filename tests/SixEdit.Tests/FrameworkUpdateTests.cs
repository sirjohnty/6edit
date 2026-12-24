using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class FrameworkUpdateTests
{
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
    public async Task ChecksAreSharedForTheSessionIncludingFailures()
    {
        int calls = 0;
        var pending = new TaskCompletionSource<ViseRelease>();
        var checker = new FrameworkUpdateChecker(_ => { calls++; return pending.Task; }, CancellationToken.None);
        var first = checker.CheckViseAsync(); var second = checker.CheckViseAsync();
        pending.SetResult(Vise);
        Assert.AreEqual(Vise, (await first).Release);
        Assert.AreEqual(Vise, (await second).Release);
        Assert.AreEqual(1, calls);
        var offline = new FrameworkUpdateChecker(_ => { calls++; throw new HttpRequestException("Offline"); }, CancellationToken.None);
        var result = await offline.CheckViseAsync(); await offline.CheckViseAsync();
        Assert.IsTrue(result.Failed); Assert.IsNull(result.Release);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task ClosingCancelsOutstandingChecks()
    {
        using var lifetime = new CancellationTokenSource();
        var checker = new FrameworkUpdateChecker(async token => { await Task.Delay(Timeout.Infinite, token); return Vise; }, lifetime.Token);
        var pending = checker.CheckViseAsync();
        lifetime.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await pending);
    }
}
