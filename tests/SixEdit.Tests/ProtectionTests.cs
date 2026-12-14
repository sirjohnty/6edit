using System.Security.Cryptography;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ProtectionTests
{
    private DirectoryInfo temp = null!;
    private PortableStore store = null!;
    private FixtureAdapter adapter = null!;
    private string App => Path.Combine(temp.FullName, "portable");
    private string Area(string name) => Path.Combine(App, "Data", name);
    private static readonly ExpectedComponent[] Before = [new("data", Hash(1)), new("header", Hash(2))];
    private static readonly ExpectedComponent[] After = [new("data", Hash(3)), new("header", Hash(4))];
    private static string Hash(byte b) => Convert.ToHexString(SHA256.HashData(new byte[]{b}));

    private sealed class FixtureAdapter(string target) : IProtectedTarget
    {
        public string Identity => target;
        public int Observations { get; private set; }
        public Action<int>? BeforeObservation { get; set; }
        public Action? BetweenEffects { get; set; }
        public IReadOnlyList<TargetComponent> ReadScope()
        {
            Observations++;
            BeforeObservation?.Invoke(Observations);
            return [new("data", File.ReadAllBytes(Path.Combine(target, "data"))),
                new("header", File.ReadAllBytes(Path.Combine(target, "header")))];
        }
        public void ApplyPrepared()
        {
            File.WriteAllBytes(Path.Combine(target, "data"), [3]);
            BetweenEffects?.Invoke();
            File.WriteAllBytes(Path.Combine(target, "header"), [4]);
        }
    }

    [TestInitialize]
    public void Start()
    {
        if (Environment.GetEnvironmentVariable("SIXEDIT_DISPOSABLE_CHILD") is { } supplied)
        {
            temp = new DirectoryInfo(Path.GetFullPath(supplied));
            if (!temp.Name.StartsWith("SixEdit-protect-", StringComparison.Ordinal) ||
                !string.Equals(temp.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected child fixture path.");
            adapter = new(Path.Combine(temp.FullName, "target"));
            store = PortableStore.Open(App);
            return;
        }
        temp = Directory.CreateTempSubdirectory("SixEdit-protect-");
        string target = Directory.CreateDirectory(Path.Combine(temp.FullName, "target")).FullName;
        File.WriteAllBytes(Path.Combine(target, "data"), [1]);
        File.WriteAllBytes(Path.Combine(target, "header"), [2]);
        adapter = new(target);
        store = PortableStore.Open(App);
    }
    [TestCleanup]
    public void End()
    {
        store.Dispose();
        if (Environment.GetEnvironmentVariable("SIXEDIT_DISPOSABLE_CHILD") is not null) return;
        if (temp.Name.StartsWith("SixEdit-protect-") && string.Equals(temp.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            temp.Delete(true);
    }
    [TestMethod]
    public void PartialEffectsSurviveRestartAndCannotReplay()
    {
        Guid op = Guid.NewGuid();
        adapter.BetweenEffects = () => throw new IOException("disposable interruption");
        Assert.ThrowsExactly<IOException>(() => store.CommitProtected(op, adapter, Before, After, default));
        CollectionAssert.AreEqual(new byte[]{1}, File.ReadAllBytes(Path.Combine(Area("backups"), op.ToString("N"), "0000.bin")));
        CollectionAssert.AreEqual(new byte[]{2}, File.ReadAllBytes(Path.Combine(Area("backups"), op.ToString("N"), "0001.bin")));
        store.Dispose();
        store = PortableStore.Open(App);
        Assert.AreEqual(1, store.PendingOperations().Count);
        var wrong = new FixtureAdapter(Path.Combine(temp.FullName, "other"));
        Assert.ThrowsExactly<InvalidDataException>(() => store.Reconcile(op, wrong));
        Assert.AreEqual(0, wrong.Observations);
        Assert.ThrowsExactly<IOException>(() => store.CommitProtected(op, adapter, Before, After, default));
        StringAssert.Contains(store.Reconcile(op, adapter), "differ");
        Assert.AreEqual(1, store.PendingOperations().Count);
        CollectionAssert.AreEqual(new byte[]{3}, File.ReadAllBytes(Path.Combine(adapter.Identity, "data")));
        CollectionAssert.AreEqual(new byte[]{2}, File.ReadAllBytes(Path.Combine(adapter.Identity, "header")));
        File.WriteAllBytes(Path.Combine(adapter.Identity, "header"), [4]); // independent repair of this disposable fixture
        StringAssert.Contains(store.Reconcile(op, adapter), "match the prepared");
        Assert.AreEqual(0, store.PendingOperations().Count);
    }

    [TestMethod]
    public void RecheckDetectsIndependentUnreviewedChange()
    {
        var op = Guid.NewGuid();
        adapter.BeforeObservation = i => { if (i == 2) File.WriteAllBytes(Path.Combine(adapter.Identity, "header"), [77]); };
        Assert.ThrowsExactly<IOException>(() => store.CommitProtected(op, adapter, Before, After, default));
        Assert.IsFalse(File.Exists(Path.Combine(Area("operations"), op.ToString("N"), "commit-intent.json")));
        CollectionAssert.AreEqual(new byte[]{1}, File.ReadAllBytes(Path.Combine(adapter.Identity, "data")));
        CollectionAssert.AreEqual(new byte[]{77}, File.ReadAllBytes(Path.Combine(adapter.Identity, "header")));
    }

    [TestMethod]
    public void CancelAndProtectionFailureHappenBeforeEffects()
    {
        var op = Guid.NewGuid();
        Assert.Throws<OperationCanceledException>(() => store.CommitProtected(op, adapter, Before, After, new(true)));
        Assert.IsFalse(Directory.Exists(Area("backups")));
        Directory.CreateDirectory(Area("backups"));
        File.WriteAllText(Path.Combine(Area("backups"), op.ToString("N")), "disposable blocked path");
        Assert.Throws<IOException>(() => store.CommitProtected(op, adapter, Before, After, default));
        Assert.IsFalse(File.Exists(Path.Combine(Area("operations"), op.ToString("N"), "commit-intent.json")));
        CollectionAssert.AreEqual(new byte[]{1}, File.ReadAllBytes(Path.Combine(adapter.Identity, "data")));
    }

    [TestMethod]
    public void FailureDuringRecoveryPreservesUnresolvedEvidence()
    {
        var op = Guid.NewGuid();
        adapter.BetweenEffects = () => throw new IOException("fixture interruption");
        Assert.ThrowsExactly<IOException>(() => store.CommitProtected(op, adapter, Before, After, default));
        adapter.BeforeObservation = i => { if (i > 2) throw new IOException("target removed"); };
        Assert.ThrowsExactly<IOException>(() => store.Reconcile(op, adapter));
        Assert.AreEqual(1, store.PendingOperations().Count);
        Assert.IsTrue(File.Exists(Path.Combine(Area("backups"), op.ToString("N"), "protection.json")));
    }

    [TestMethod]
    public async Task DifferentStoresCannotCommitOverlappingEffectsTogether()
    {
        using var other = PortableStore.Open(Path.Combine(temp.FullName, "other-app"));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        adapter.BetweenEffects = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); };
        var active = Task.Run(() => store.CommitProtected(Guid.NewGuid(), adapter, Before, After, default));
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.ThrowsExactly<IOException>(() => other.CommitProtected(Guid.NewGuid(), new FixtureAdapter(adapter.Identity), Before, After, default));
        }
        finally { release.Set(); await active; }
        CollectionAssert.AreEqual(new byte[]{4}, File.ReadAllBytes(Path.Combine(adapter.Identity,"header")));
    }

    [TestMethod]
    public void ProcessExitBetweenComponentsLeavesIntentAndCompleteProtection()
    {
        if (Environment.GetEnvironmentVariable("SIXEDIT_DISPOSABLE_CHILD") is not null)
        {
            adapter.BetweenEffects = () => Environment.Exit(89);
            store.CommitProtected(Guid.NewGuid(), adapter, Before, After, default);
            Assert.Fail("Child continued past the fault.");
        }
        store.Dispose();
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SixEdit.Tests.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = temp.FullName
        };
        start.ArgumentList.Add("--filter");
        start.ArgumentList.Add("FullyQualifiedName=SixEdit.Tests.ProtectionTests.ProcessExitBetweenComponentsLeavesIntentAndCompleteProtection");
        start.ArgumentList.Add("--results-directory");
        start.ArgumentList.Add(Path.Combine(temp.FullName, "child-results"));
        start.Environment["SIXEDIT_DISPOSABLE_CHILD"] = temp.FullName;
        using var child = Process.Start(start) ?? throw new IOException("Disposable fault process failed to start.");
        try { Assert.IsTrue(child.WaitForExit(20000)); }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
        Assert.AreEqual(89, child.ExitCode);
        store = PortableStore.Open(App);
        var pending = store.PendingOperations().Single();
        string protection = Path.Combine(Area("backups"), pending.Id.ToString("N"));
        CollectionAssert.AreEqual(new byte[]{1}, File.ReadAllBytes(Path.Combine(protection, "0000.bin")));
        CollectionAssert.AreEqual(new byte[]{2}, File.ReadAllBytes(Path.Combine(protection, "0001.bin")));
        CollectionAssert.AreEqual(new byte[]{3}, File.ReadAllBytes(Path.Combine(adapter.Identity, "data")));
        CollectionAssert.AreEqual(new byte[]{2}, File.ReadAllBytes(Path.Combine(adapter.Identity, "header")));
    }
}
