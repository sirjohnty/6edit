using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class XboxCloudTests
{
    private DirectoryInfo temp = null!;
    private PortableStore store = null!;
    private FakeXbox cloud = null!;
    private SaveSourceReader reader = null!;
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    [TestInitialize]
    public void Start()
    {
        string? source = Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_FOLDER");
        if (string.IsNullOrWhiteSpace(source)) Assert.Inconclusive("Requires the authorised frozen Xbox-format PC save pairs.");
        var pc = new PcSourceReader(Path.Combine(Path.GetTempPath(), "unused-6edit-store"));
        var profile = pc.Discover(source, default).Single();
        var manual = pc.Capture(profile, profile.Slots[1], default);
        var auto = pc.Capture(profile, profile.Slots[0], default);
        temp = Directory.CreateTempSubdirectory("SixEdit-xbox-");
        store = PortableStore.Open(Path.Combine(temp.FullName, "app"), compact: true);
        reader = new(new PcSourceReader(store.DataFolder), store);
        cloud = new FakeXbox();
        cloud.Add("SARC0015,savedGame", auto.Components[0].Bytes, auto.Components[1].Bytes, false);
        cloud.Add("Player,savedGame", [1, 2, 3], [4, 5], true);
        cloud.Add("SARC0000,savedGame", manual.Components[0].Bytes, manual.Components[1].Bytes, true);
    }
    [TestCleanup]
    public void Finish()
    {
        store?.Dispose();
        if (temp is not null && temp.Name.StartsWith("SixEdit-xbox-", StringComparison.Ordinal) &&
            temp.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temp.Delete(true);
    }
    private async Task<(string Folder, SaveProfile Profile)> Import()
    {
        string folder = await store.ImportXboxAsync(cloud, null, default);
        return (folder, reader.Discover(folder, default).Single());
    }

    [TestMethod]
    public async Task RevealMapUsesTheXboxLocalRevisionAndVerifiedUploadWorkflow()
    {
        var (folder, profile) = await Import();
        var original = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Sha(File.ReadAllBytes(p)));
        var preview = store.PreviewEdit(store.ReviewEdit(profile, profile.Slots[1], default), new(RevealMap: true), default);
        long editedAfter = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        store.CommitEdit(preview, default);
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        var fresh = reader.Discover(folder, default).Single();
        Assert.AreEqual(profile.Slots[0].Fingerprint, fresh.Slots[0].Fingerprint);
        Assert.AreNotEqual(profile.Slots[1].Fingerprint, fresh.Slots[1].Fingerprint);
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        SaveEditingTests.AssertFullMap(PcStoryPackage.Open(cloud.Get("SARC0000,savedGame", "Save Game Data"), default));
        var uploaded = PcStoryPackage.Open(cloud.Get("SARC0000,savedGame", "Save Game Data"), default);
        Assert.IsTrue(uploaded.Summary.Header.SavedAtUtc!.Value.ToUnixTimeSeconds() >= editedAfter);
        CollectionAssert.AreEqual(uploaded.Companion, cloud.Get("SARC0000,savedGame", "Save Game Header"));
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.IsFalse(cloud.Locked);
    }
    private void Edit(SaveProfile profile, int position, long amount)
    {
        var review = store.ReviewEdit(profile, profile.Slots[position], default);
        var preview = store.PreviewEdit(review, new(Balance: amount), default);
        store.CommitEdit(preview, default);
    }

    [TestMethod]
    public async Task ExperimentalOperationRevealUsesProtectedXboxEditsAndVerifiedUpload()
    {
        var (folder, profile) = await Import();
        var original = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Sha(File.ReadAllBytes(p)));
        var preview = store.PreviewEdit(store.ReviewEdit(profile, profile.Slots[1], default), new(ResetIllegalOperations: true), default);
        store.CommitEdit(preview, default);
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        IllegalOperationTests.AssertAllOperationsDiscovered(PcStoryPackage.Open(cloud.Get("SARC0000,savedGame", "Save Game Data"), default));
        Assert.IsFalse(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task ImportIsPristineEditsAreSeparateAndUploadPreservesOrderNamesAndUnknownFiles()
    {
        var (folder, profile) = await Import();
        StringAssert.Contains(folder, Path.Combine("6edit-data", "temp", "xbox-import"));
        Assert.IsTrue(store.XboxSourceName(folder).Contains("Test account", StringComparison.Ordinal));
        Assert.AreEqual(2, profile.Slots.Count(s => s.State == SlotState.Present));
        Assert.IsFalse(store.CanReplace(profile, profile.Slots[2]));
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
        Assert.IsFalse(store.HasXboxEdits(folder));
        var original = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Sha(File.ReadAllBytes(p)));
        // Edit in the reverse order: send must still follow the original cloud list.
        Edit(profile, 1, 12000);
        profile = reader.Discover(folder, default).Single();
        Edit(profile, 0, 13000);
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        Assert.AreEqual(0, cloud.UpdateOrder.Count, "Local edits must never write to the cloud.");
        var fresh = reader.Discover(folder, default).Single();
        StringAssert.Contains(fresh.Slots[1].RevisionPaths.Single(), Path.Combine("temp", "xbox-edited"));
        Assert.AreEqual(12000L, reader.ReadDetails(fresh.Slots[1], default).CheckingBalance);
        Assert.IsTrue(store.HasXboxEdits(folder));
        Assert.AreEqual(2, await store.SendXboxAsync(folder, cloud, null, default));
        CollectionAssert.AreEqual(new[] { "SARC0015,savedGame", "SARC0000,savedGame" }, cloud.UpdateOrder.ToArray());
        foreach (var update in cloud.SentNames) CollectionAssert.AreEqual(new[] { "Save Game Header", "Other Game Metadata", "Save Game Data" }, update);
        CollectionAssert.AreEqual(new byte[] { 17, 3, 99 }, cloud.Get("SARC0000,savedGame", "Other Game Metadata"));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, cloud.Get("Player,savedGame", "Save Game Data"));
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        Assert.AreEqual(12000L, PcStoryPackage.Open(cloud.Get("SARC0000,savedGame", "Save Game Data"), default).Summary.Details.CheckingBalance);
        Assert.AreEqual(13000L, PcStoryPackage.Open(cloud.Get("SARC0015,savedGame", "Save Game Data"), default).Summary.Details.CheckingBalance);
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.IsFalse(cloud.Locked);
        Assert.IsTrue(Directory.GetFiles(store.DataFolder, "snapshot.json", SearchOption.AllDirectories).Length >= 1, "A fresh pre-upload cloud backup is retained.");
    }

    [TestMethod]
    public async Task XboxDeletionIsLocalUntilUploadThenRemovesOnlyTheSelectedCloudContainer()
    {
        var (folder, profile) = await Import();
        var original = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Sha(File.ReadAllBytes(p)));
        var review = store.ReviewDeletion(profile, profile.Slots[1], default);
        Assert.ThrowsExactly<OperationCanceledException>(() => store.DeleteSave(review, new(true)));
        Assert.AreEqual(SlotState.Present, reader.Discover(folder, default).Single().Slots[1].State);
        store.DeleteSave(review, default);
        Assert.AreEqual(SlotState.Empty, reader.Discover(folder, default).Single().Slots[1].State);
        Assert.AreEqual(3, cloud.Containers.Count, "Deleting locally must never touch the cloud.");
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        Assert.IsTrue(store.HasXboxEdits(folder));
        string operation = Directory.GetDirectories(Path.Combine(store.DataFolder, "operations")).Single();
        Guid op = Guid.ParseExact(Path.GetFileName(operation), "N");
        File.Delete(Path.Combine(operation, "effect-verified.json"));
        StringAssert.Contains(store.CheckXboxEdit(op), "match the prepared output");
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        CollectionAssert.AreEqual(new[] { "SARC0000,savedGame" }, cloud.DeleteOrder.ToArray());
        Assert.AreEqual(2, cloud.Containers.Count);
        Assert.IsTrue(cloud.Containers.Any(c => c.Name == "Player,savedGame"));
        Assert.IsTrue(cloud.Containers.Any(c => c.Name == "SARC0015,savedGame"));
        Assert.IsFalse(cloud.Locked);
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.AreEqual(0, await store.SendXboxAsync(folder, cloud, null, default));
        Assert.IsTrue(original.All(p => Sha(File.ReadAllBytes(p.Key)) == p.Value));
        Assert.IsTrue(Directory.GetFiles(store.DataFolder, "protection.json", SearchOption.AllDirectories).Length >= 1);
        Assert.IsTrue(Directory.GetFiles(store.DataFolder, "snapshot.json", SearchOption.AllDirectories).Length >= 1);
    }

    [TestMethod]
    public async Task LostXboxDeleteAcknowledgementIsReconciledWithoutRepeatingTheDelete()
    {
        var (folder, profile) = await Import();
        store.DeleteSave(store.ReviewDeletion(profile, profile.Slots[0], default), default);
        cloud.LoseDeleteReply = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.DeleteOrder.Count);
        store.Dispose(); store = PortableStore.Open(Path.Combine(temp.FullName, "app"), compact: true);
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default))).Message, "previous Xbox upload has been checked");
        Assert.AreEqual(1, cloud.DeleteOrder.Count);
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.IsFalse(cloud.Locked);
    }

    [TestMethod]
    public async Task XboxDeletionRejectsStaleLocalAndCloudSavesAndKeepsOtherEditsWorking()
    {
        var (folder, profile) = await Import();
        var stale = store.ReviewDeletion(profile, profile.Slots[1], default);
        Edit(profile, 1, 12000);
        Assert.ThrowsExactly<IOException>(() => store.DeleteSave(stale, default));
        profile = reader.Discover(folder, default).Single();
        store.DeleteSave(store.ReviewDeletion(profile, profile.Slots[1], default), default);
        cloud.Containers.Single(c => c.Name == "SARC0000,savedGame").Version++;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.DeleteOrder.Count);
        Assert.AreEqual(3, cloud.Containers.Count);
        Assert.IsTrue(store.HasXboxEdits(folder));
        Assert.IsFalse(cloud.Locked);
    }

    [TestMethod]
    public async Task MixedDeletionAndEditUploadInOriginalOrderAndSubsequentEditsStillWork()
    {
        var (folder, profile) = await Import();
        store.DeleteSave(store.ReviewDeletion(profile, profile.Slots[1], default), default);
        profile = reader.Discover(folder, default).Single(); Edit(profile, 0, 13000);
        Assert.AreEqual(2, await store.SendXboxAsync(folder, cloud, null, default));
        CollectionAssert.AreEqual(new[] { "SARC0015,savedGame", "SARC0000,savedGame" }, cloud.ChangeOrder.ToArray());
        profile = reader.Discover(folder, default).Single(); Edit(profile, 0, 14000);
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(14000L, PcStoryPackage.Open(cloud.Get("SARC0015,savedGame", "Save Game Data"), default).Summary.Details.CheckingBalance);
        Assert.IsFalse(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task ASecondEditUsesTheLastVerifiedUploadAsItsBaseline()
    {
        var (folder, profile) = await Import();
        Edit(profile, 1, 12000);
        await store.SendXboxAsync(folder, cloud, null, default);
        profile = reader.Discover(folder, default).Single();
        Edit(profile, 1, 11000);
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(11000L, PcStoryPackage.Open(cloud.Get("SARC0000,savedGame", "Save Game Data"), default).Summary.Details.CheckingBalance);
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.AreEqual(2, cloud.UpdateOrder.Count);
    }

    [TestMethod]
    public async Task WrongAccountAndChangedCloudRefuseBeforeAnyUpload()
    {
        var (folder, profile) = await Import();
        Edit(profile, 1, 12000);
        cloud.Account = new("2222222222222222", "Another account");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.LockAttempts);
        cloud.Account = new("1111111111111111", "Test account");
        cloud.Containers[2].Version++;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
        Assert.AreEqual(0, cloud.Allocations);
        Assert.IsFalse(cloud.Locked);
        Assert.IsTrue(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task LostUpdateAcknowledgementIsCheckedWithoutReuploading()
    {
        var (folder, profile) = await Import();
        Edit(profile, 1, 12000);
        cloud.LoseUpdateReply = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        Assert.IsTrue(store.HasXboxEdits(folder));
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count, "Reconciliation must not replay the remote update.");
        Assert.IsFalse(store.HasXboxEdits(folder));
        Assert.IsFalse(cloud.Locked);
    }

    [TestMethod]
    public async Task ReadbackFailureStaysUnresolvedAndDoesNotBlindlyRetry()
    {
        var (folder, profile) = await Import();
        Edit(profile, 1, 12000);
        cloud.CorruptReadback = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        Assert.IsTrue(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task LockConflictsNeverReleaseAnotherClientsLock()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        cloud.Locked = true;
        await Assert.ThrowsExactlyAsync<XboxCloudException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.IsTrue(cloud.Locked);
        Assert.AreEqual(0, cloud.ReleaseAttempts);
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
    }

    [TestMethod]
    public async Task AtomUploadFailureDoesNotPublishAnyContainer()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        var original = cloud.Get("SARC0000,savedGame", "Save Game Data");
        cloud.FailBlock = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
        CollectionAssert.AreEqual(original, cloud.Get("SARC0000,savedGame", "Save Game Data"));
        Assert.IsFalse(cloud.Locked);
    }

    [TestMethod]
    public async Task LocalOriginalTamperingAndStaleEditorAreRejected()
    {
        var (folder, profile) = await Import();
        var old = store.ReviewEdit(profile, profile.Slots[1], default);
        Edit(profile, 1, 12000);
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(old, 11000, default));
        string original = Path.Combine(folder, "containers", "0002", "atoms", "0002.bin");
        byte[] damaged = File.ReadAllBytes(original); damaged[^1] ^= 1; File.WriteAllBytes(original, damaged);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.LockAttempts);
    }

    [TestMethod]
    public async Task XboxFilePickerAndReplacementRouteToEditedWorkspaceWithLocalRecovery()
    {
        var (folder, profile) = await Import();
        var source = store.ReviewEdit(profile, profile.Slots[1], default);
        var picked = store.ReviewEdit(source.InputPath, default);
        Assert.AreEqual(source.InputHash, picked.InputHash);
        var preview = store.PreviewEdit(picked, new(MaxHealing: true), default);
        store.CommitEdit(preview, default);
        string operation = Directory.GetDirectories(Path.Combine(store.DataFolder, "operations")).Single();
        File.Delete(Path.Combine(operation, "effect-verified.json"));
        Assert.IsTrue(store.PendingOperations().Single().IsXboxEdit);
        StringAssert.Contains(store.CheckXboxEdit(Guid.ParseExact(Path.GetFileName(operation), "N")), "match the prepared output");
        profile = reader.Discover(folder, default).Single();
        Assert.IsTrue(store.CanReplace(profile, profile.Slots[1]));
        string input = Environment.GetEnvironmentVariable("SIXEDIT_REPLACEMENT_INPUT")!;
        var review = store.Review(profile, profile.Slots[1], input, default);
        store.Commit(review, default);
        profile = reader.Discover(folder, default).Single();
        Assert.AreEqual("Recalibration", profile.Slots[1].Header!.Title);
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
    }

    [TestMethod]
    public async Task PaginationAndReturnedAtomOrderDoNotChangeUploadMapping()
    {
        cloud.PageSize = 1;
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        cloud.ReverseAtomResponses = true;
        // Response ordering is not an object identity and must not corrupt the
        // original name-to-blob mapping or the order sent to the service.
        await store.SendXboxAsync(folder, cloud, null, default);
        CollectionAssert.AreEqual(new[] { "Save Game Header", "Other Game Metadata", "Save Game Data" }, cloud.SentNames.Single());
    }

    [TestMethod]
    public async Task AFailedLockReleaseCanBeRetriedWithoutSendingTheSaveAgain()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        cloud.FailReleaseOnce = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        Assert.IsTrue(store.HasXboxEdits(folder), "The button must remain usable while a lock release is unresolved.");
        Assert.AreEqual(0, await store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        Assert.IsFalse(store.HasXboxEdits(folder)); Assert.IsFalse(cloud.Locked);
    }

    [TestMethod]
    public async Task PartialSendsAreCheckedBeforeOnlyTheRemainingSaveIsSent()
    {
        var (folder, profile) = await Import();
        Edit(profile, 0, 12000); profile = reader.Discover(folder, default).Single(); Edit(profile, 1, 13000);
        cloud.FailBeforeUpdateNumber = 2;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        await Assert.ThrowsExactlyAsync<IOException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(1, cloud.UpdateOrder.Count);
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        CollectionAssert.AreEqual(new[] { "SARC0015,savedGame", "SARC0000,savedGame" }, cloud.UpdateOrder.ToArray());
        Assert.IsFalse(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task CancellationBeforeTheIndexUpdateLeavesCloudSavesUntouched()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        using var cancellation = new CancellationTokenSource();
        cloud.OnAllocate = cancellation.Cancel;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => store.SendXboxAsync(folder, cloud, null, cancellation.Token));
        Assert.AreEqual(0, cloud.UpdateOrder.Count); Assert.IsFalse(cloud.Locked);
        Assert.IsTrue(store.HasXboxEdits(folder));
    }

    [TestMethod]
    public async Task UntrustedBlobAddressesAreRejectedBeforeAnySaveDataIsSent()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        cloud.UntrustedBlob = true;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.SendXboxAsync(folder, cloud, null, default));
        Assert.AreEqual(0, cloud.BlockWrites); Assert.AreEqual(0, cloud.UpdateOrder.Count);
    }

    [TestMethod]
    public async Task LargeAtomsUseOrderedBlocksAndCanBeReadBack()
    {
        byte[] bytes = new byte[9 * 1024 * 1024];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = unchecked((byte)i);
        var protocol = new XboxCloudProtocol(cloud);
        string atom = await protocol.UploadAsync(bytes, default);
        CollectionAssert.AreEqual(bytes, await protocol.DownloadAtomAsync(atom, default));
        Assert.AreEqual(3, cloud.BlockWrites);
    }

    [TestMethod]
    public async Task ExportFromXboxUsesTheVerifiedLocalSaveAndNeverWritesToCloud()
    {
        var (folder, profile) = await Import();
        var session = new SaveSession(reader);
        Assert.IsTrue(await session.ChangeSourceAsync(folder, profiles => Task.FromResult<SaveProfile?>(profiles.Single()), default));
        string file = Path.Combine(temp.FullName, "export.dat");
        await new OriginalExport(reader, store).RunAsync(session, session.Current!.Slots[1], file, default);
        CollectionAssert.AreEqual(cloud.Get("SARC0000,savedGame", "Save Game Data"), File.ReadAllBytes(file));
        Assert.AreEqual(0, cloud.UpdateOrder.Count);
    }

    [TestMethod]
    public async Task CloudContainerAliasesCannotProduceAnAmbiguousUploadTarget()
    {
        cloud.Containers[1].Name = "sarc0000,savedGame";
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => { await Import(); });
        Assert.AreEqual(0, cloud.LockAttempts);
    }

    [TestMethod]
    public async Task PendingEditsCanBeResumedAfterRestartOnlyByTheirOriginalAccount()
    {
        var (folder, profile) = await Import();
        Assert.IsNull(store.FindPendingXboxSource(cloud.Account));
        Edit(profile, 1, 12000);
        store.Dispose();
        store = PortableStore.Open(Path.Combine(temp.FullName, "app"), compact: true);
        reader = new(new PcSourceReader(store.DataFolder), store);
        Assert.AreEqual(folder, store.FindPendingXboxSource(cloud.Account));
        Assert.IsNull(store.FindPendingXboxSource(new("9999999999999999", "Different account")));
        profile = reader.Discover(folder, default).Single();
        Assert.AreEqual(12000L, reader.ReadDetails(profile.Slots[1], default).CheckingBalance);
        Assert.AreEqual(1, await store.SendXboxAsync(folder, cloud, null, default));
        Assert.IsNull(store.FindPendingXboxSource(cloud.Account));
    }

    [TestMethod]
    public async Task XboxEditRecoverySurvivesMovingTheClosedPortableFolder()
    {
        var (folder, profile) = await Import(); Edit(profile, 1, 12000);
        string operation = Directory.GetDirectories(Path.Combine(store.DataFolder, "operations")).Single();
        Guid op = Guid.ParseExact(Path.GetFileName(operation), "N");
        File.Delete(Path.Combine(operation, "effect-verified.json"));
        store.Dispose();
        string oldApp = Path.GetFullPath(Path.Combine(temp.FullName, "app"));
        string movedApp = Path.GetFullPath(Path.Combine(temp.FullName, "moved-app"));
        Assert.IsTrue(oldApp.StartsWith(temp.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(movedApp.StartsWith(temp.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Directory.Move(oldApp, movedApp);
        store = PortableStore.Open(movedApp, compact: true);
        StringAssert.Contains(store.CheckXboxEdit(op), "match the prepared output");
        Assert.IsNotNull(store.FindPendingXboxSource(cloud.Account));
    }

    [TestMethod]
    public void BlobUploadTrustBoundaryIsStrict()
    {
        Assert.IsTrue(XboxCloudProtocol.TrustedBlob(new Uri("https://saves.blob.core.windows.net/item?sig=short")));
        foreach (string url in new[] { "http://saves.blob.core.windows.net/item", "https://saves.blob.core.windows.net.evil.test/item", "https://user@saves.blob.core.windows.net/item", "https://saves.blob.core.windows.net:444/item" })
            Assert.IsFalse(XboxCloudProtocol.TrustedBlob(new Uri(url)));
    }

    internal sealed class FakeXbox : IXboxCloudConnection
    {
        internal sealed class Container(string name, bool array, string[] names, string[] ids)
        {
            internal string Name = name;
            internal bool Array = array;
            internal string[] Names = names;
            internal string[] Ids = ids;
            internal int Version = 1;
            internal string ETag => "\"version-" + Version + "\"";
        }
        internal readonly List<Container> Containers = [];
        private readonly Dictionary<string, byte[]> atoms = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SortedDictionary<int, byte[]>> blocks = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> UpdateOrder = [];
        internal readonly List<string> DeleteOrder = [], ChangeOrder = [];
        internal bool LoseDeleteReply;
        internal readonly List<string[]> SentNames = [];
        internal bool Locked, LoseUpdateReply, CorruptReadback, FailBlock, ReverseAtomResponses, FailReleaseOnce, UntrustedBlob;
        internal int LockAttempts, ReleaseAttempts, Allocations, BlockWrites, UpdateAttempts, FailBeforeUpdateNumber, PageSize = 100;
        internal Action? OnAllocate;
        public XboxAccount Account { get; set; } = new("1111111111111111", "Test account");
        internal void Add(string name, byte[] data, byte[] header, bool array)
        {
            string[] names = ["Save Game Header", "Other Game Metadata", "Save Game Data"];
            byte[][] values = [header, [17, 3, 99], data];
            string[] ids = values.Select(bytes => { string id = Guid.NewGuid().ToString("D").ToUpperInvariant(); atoms.Add(id, bytes.ToArray()); return id; }).ToArray();
            Containers.Add(new(name, array, names, ids));
        }
        internal byte[] Get(string container, string name)
        {
            var c = Containers.Single(c => c.Name == container);
            return atoms[c.Ids[Array.IndexOf(c.Names, name)]].ToArray();
        }
        private JsonNode Manifest(Container c)
        {
            int[] order = Enumerable.Range(0, c.Names.Length).ToArray();
            if (ReverseAtomResponses) Array.Reverse(order);
            if (c.Array)
            {
                var list = new JsonArray();
                foreach (int i in order) list.Add(new JsonObject { ["Name"] = c.Names[i], ["Atom"] = c.Ids[i] + ",binary", ["Size"] = atoms[c.Ids[i]].Length, ["unknownFileFlag"] = 7 });
                return new JsonObject { ["Atoms"] = list, ["unknownVersion"] = "keep" };
            }
            var map = new JsonObject(); foreach (int i in order) map[c.Names[i]] = c.Ids[i] + ",binary";
            return new JsonObject { ["atoms"] = map, ["unknownVersion"] = "keep" };
        }
        private static XboxReply Reply(int status, object? value = null, string? etag = null, byte[]? raw = null) => new(status,
            etag is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["etag"] = etag }, raw ?? (value is null ? [] : JsonSerializer.SerializeToUtf8Bytes(value)));
        public Task<XboxReply> RequestAsync(string method, string suffix, byte[]? body, IReadOnlyDictionary<string, string>? headers, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = new Uri("https://test.invalid" + suffix);
            string path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (method == "GET" && path == "/")
            {
                string? query = uri.Query.TrimStart('?').Split('&').FirstOrDefault(x => x.StartsWith("continuationToken=", StringComparison.Ordinal));
                int offset = query is null ? 0 : int.Parse(Uri.UnescapeDataString(query.Split('=')[1]), System.Globalization.CultureInfo.InvariantCulture);
                var batch = Containers.Skip(offset).Take(PageSize).Select(c => new { fileName = c.Name, displayName = c.Name.Split(',')[0], etag = c.ETag, clientFileTime = "2026-12-14T12:00:00Z" }).ToArray();
                string? next = offset + batch.Length < Containers.Count ? (offset + batch.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
                return Task.FromResult(Reply(200, new { blobs = batch, pagingInfo = new { continuationToken = next } }));
            }
            if (path == "/lock" && method == "PUT")
            {
                LockAttempts++; if (Locked) return Task.FromResult(Reply(409)); Locked = true; return Task.FromResult(Reply(200, new { locked = true }));
            }
            if (path == "/lock" && method == "DELETE")
            {
                ReleaseAttempts++;
                if (FailReleaseOnce) { FailReleaseOnce = false; throw new IOException("Simulated failed lock release."); }
                Locked = false; return Task.FromResult(Reply(204));
            }
            if (method == "GET")
            {
                string name = path.TrimStart('/');
                var c = Containers.SingleOrDefault(c => c.Name == name);
                if (c is not null) return Task.FromResult(Reply(200, Manifest(c), c.ETag));
                if (atoms.TryGetValue(name.Split(',')[0], out var raw))
                {
                    byte[] copy = raw.ToArray(); if (CorruptReadback && UpdateOrder.Count > 0 && copy.Length > 416) copy[^1] ^= 1;
                    return Task.FromResult(Reply(200, raw: copy));
                }
                return Task.FromResult(Reply(404));
            }
            if (method == "POST" && path.StartsWith("/atoms/", StringComparison.Ordinal))
            {
                string id = path[7..];
                if (uri.Query.Contains("commit=true", StringComparison.Ordinal))
                {
                    atoms[id] = blocks.TryGetValue(id, out var chunks) ? chunks.Values.SelectMany(b => b).ToArray() : [];
                    return Task.FromResult(Reply(204));
                }
                Allocations++; blocks[id] = [];
                OnAllocate?.Invoke();
                return Task.FromResult(Reply(201, new { blobUri = (UntrustedBlob ? "https://invalid.example/" : "https://test.blob.core.windows.net/") + id + "?sig=test-only" }));
            }
            if (method == "PUT" && path.StartsWith("/savedgames/", StringComparison.Ordinal))
            {
                Assert.IsTrue(Locked);
                UpdateAttempts++;
                if (FailBeforeUpdateNumber == UpdateAttempts) { FailBeforeUpdateNumber = 0; throw new IOException("Simulated update failure before the index was changed."); }
                var c = Containers.Single(c => c.Name == path[12..] + ",savedGame");
                if (headers!["If-Match"] != c.ETag) return Task.FromResult(Reply(412));
                using var json = JsonDocument.Parse(body!);
                var refs = json.RootElement.GetProperty("atoms").EnumerateArray().ToArray();
                string[] names = refs.Select(a => a.GetProperty("name").GetString()!).ToArray();
                CollectionAssert.AreEqual(c.Names, names);
                for (int i = 0; i < c.Names.Length; i++) c.Ids[i] = refs[i].GetProperty("atom").GetString()!;
                UpdateOrder.Add(c.Name); ChangeOrder.Add(c.Name); SentNames.Add(names); c.Version++;
                if (LoseUpdateReply) { LoseUpdateReply = false; throw new IOException("Simulated lost acknowledgement after update."); }
                return Task.FromResult(Reply(204));
            }
            if (method == "DELETE" && path.StartsWith("/savedgames/", StringComparison.Ordinal))
            {
                Assert.IsTrue(Locked);
                var c = Containers.Single(c => c.Name == path[12..] + ",savedGame");
                if (headers!["If-Match"] != c.ETag) return Task.FromResult(Reply(412));
                Containers.Remove(c); DeleteOrder.Add(c.Name); ChangeOrder.Add(c.Name);
                if (LoseDeleteReply) { LoseDeleteReply = false; throw new IOException("Simulated lost delete acknowledgement."); }
                return Task.FromResult(Reply(204));
            }
            throw new InvalidOperationException($"Unexpected fake request {method} {path}");
        }
        public Task UploadBlockAsync(Uri address, byte[] body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (FailBlock) throw new IOException("Simulated block failure.");
            BlockWrites++;
            string id = address.AbsolutePath.TrimStart('/');
            string encoded = address.Query.TrimStart('?').Split('&').Single(x => x.StartsWith("blockid=", StringComparison.Ordinal))[8..];
            int number = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(Convert.FromBase64String(Uri.UnescapeDataString(encoded)));
            blocks[id][number] = body.ToArray();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
