using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ReplacementSlotTests
{
    private DirectoryInfo? temporary;
    private PortableStore? store;
    private PcSourceReader reader = null!;
    private string app = null!, profile = null!, donor = null!;
    private PortableStore Store => store!;
    private SaveProfile Profile => reader.Discover(profile, default).Single();

    [TestInitialize]
    public void Start()
    {
        string? source = Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_FOLDER");
        string? input = Environment.GetEnvironmentVariable("SIXEDIT_REPLACEMENT_INPUT");
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(input))
            Assert.Inconclusive("Requires the authorised read-only reference and replacement file.");
        temporary = Directory.CreateTempSubdirectory("SixEdit-slots-");
        app = Directory.CreateDirectory(Path.Combine(temporary.FullName, "application")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(temporary.FullName, "profile")).FullName;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6,
            AttributesToSkip = FileAttributes.ReparsePoint };
        var files = Directory.GetFiles(source, "*", options);
        Assert.AreEqual(16, files.Length);
        foreach (string path in files)
        {
            string copy = Path.Combine(target, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }
        donor = Path.Combine(temporary.FullName, "incoming");
        File.Copy(input, donor);
        reader = new(Path.Combine(app, "Data"));
        store = PortableStore.Open(app);
        profile = reader.Discover(target, default).Single().Folder;
    }

    [TestCleanup]
    public void End()
    {
        store?.Dispose();
        if (temporary is not null && temporary.Name.StartsWith("SixEdit-slots-", StringComparison.Ordinal) &&
            temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\'))
            temporary.Delete(true);
    }

    private Dictionary<string, string> Snapshot() => Directory.GetFiles(profile, "*", SearchOption.AllDirectories)
        .ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void DeleteArchivesAllGenerationsBacksUpEveryFileAndMakesTheSlotReusable(int position)
    {
        var selected = Profile;
        // Create an additional complete generation to guard against resurrecting history.
        var replace = Store.Review(selected, selected.Slots[position], position == 0
            ? Path.Combine(selected.Slots[0].RevisionPaths.Single(), "0") : donor, default);
        if (position == 1) Store.Commit(replace, default);
        selected = Profile;
        string container = Path.Combine(profile, PcSourceReader.FolderName(position));
        var before = Snapshot();
        var removed = before.Where(p => p.Key.StartsWith(container + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToArray();
        var review = Store.ReviewDeletion(selected, selected.Slots[position], default);
        Assert.ThrowsExactly<OperationCanceledException>(() => Store.DeleteSave(review, new(true)));
        Assert.IsTrue(Directory.Exists(container));
        Store.DeleteSave(review, default);
        Assert.AreEqual(SlotState.Empty, Profile.Slots[position].State);
        Assert.IsFalse(Directory.Exists(container));
        string archive = Directory.GetDirectories(profile, ".6edit-staging-deleted-*").Single();
        foreach (var file in removed)
            Assert.AreEqual(file.Value, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(archive, Path.GetRelativePath(container, file.Key))))));
        foreach (var file in before.Except(removed)) Assert.AreEqual(file.Value, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.Key))));
        string operation = Directory.GetDirectories(Path.Combine(app, "Data", "operations"))
            .Single(p => File.Exists(Path.Combine(p, "deletion.json")));
        Guid op = Guid.ParseExact(Path.GetFileName(operation), "N");
        string backup = Path.Combine(app, "Data", "backups", op.ToString("N"));
        using (var protection = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(backup, "protection.json"))))
        {
            var entries = protection.RootElement.GetProperty("files").EnumerateArray().ToArray();
            Assert.AreEqual(removed.Length, entries.Length);
            foreach (var entry in entries)
                Assert.AreEqual(entry.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(backup, entry.GetProperty("copy").GetString()!)))));
        }
        // Simulate a lost completion acknowledgement and reopen the store.
        File.Delete(Path.Combine(operation, "effect-verified.json"));
        store!.Dispose(); store = PortableStore.Open(app);
        Assert.IsTrue(Store.PendingOperations().Single().IsDeletion);
        StringAssert.Contains(Store.CheckDeletion(op, Profile), "match the prepared output");
        Assert.AreEqual(0, Store.PendingOperations().Count);
        var empty = Profile;
        string input = position == 0 ? Path.Combine(archive, Path.GetRelativePath(container, selected.Slots[0].RevisionPaths.Single()), "0") : donor;
        Store.Commit(Store.Review(empty, empty.Slots[position], input, default), default);
        Assert.AreEqual(SlotState.Present, Profile.Slots[position].State);
    }

    [TestMethod]
    public void DeleteRejectsEmptyAndStaleSlotsAndAnAlteredHistoricalFile()
    {
        var selected = Profile;
        Assert.ThrowsExactly<InvalidDataException>(() => Store.ReviewDeletion(selected, selected.Slots[2], default));
        var review = Store.ReviewDeletion(selected, selected.Slots[1], default);
        Store.Commit(Store.Review(selected, selected.Slots[1], donor, default), default);
        Assert.ThrowsExactly<IOException>(() => Store.DeleteSave(review, default));
        var updated = Profile;
        review = Store.ReviewDeletion(updated, updated.Slots[1], default);
        string historical = Path.Combine(selected.Slots[1].RevisionPaths.Single(), "0");
        byte[] bytes = File.ReadAllBytes(historical); bytes[^1] ^= 1; File.WriteAllBytes(historical, bytes);
        Assert.ThrowsExactly<IOException>(() => Store.DeleteSave(review, default));
        Assert.IsTrue(Directory.Exists(Path.Combine(profile, PcSourceReader.FolderName(1))));
        Assert.AreEqual(0, Directory.GetDirectories(profile, ".6edit-staging-deleted-*").Length);
    }

    [TestMethod]
    public void DeletingEveryStorySlotLeavesTheProfileDiscoverable()
    {
        foreach (int position in new[] { 0, 1 })
        {
            var selected = Profile;
            Store.DeleteSave(Store.ReviewDeletion(selected, selected.Slots[position], default), default);
        }
        Assert.IsTrue(Profile.Slots.All(s => s.State == SlotState.Empty));
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(15)]
    public void EmptyManualSlotCreatesItsOwnContainerAndRecoversAfterRestart(int position)
    {
        var before = Snapshot();
        var current = Profile;
        Assert.IsTrue(Store.CanReplace(current, current.Slots[position]));
        var review = Store.Review(current, current.Slots[position], donor, default);
        Assert.IsNull(review.Current);
        Assert.IsNull(review.Revision);
        Assert.IsTrue(review.Reviewed.All(c => c.Sha256 is null));
        Assert.ThrowsExactly<OperationCanceledException>(() => Store.Commit(review, new(true)));
        Assert.IsFalse(Directory.Exists(Path.Combine(profile, PcSourceReader.FolderName(position))));
        Store.Commit(review, default);
        var row = Profile.Slots[position];
        Assert.AreEqual(SlotState.Present, row.State);
        Assert.AreEqual("Recalibration", row.Header?.Title);
        Assert.IsTrue(before.All(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key))) == p.Value));
        string expectedLabel = $"SARC{position - 1:0000}";
        string revision = row.RevisionPaths.Single();
        Assert.AreEqual("v1", Path.GetFileName(revision));
        var data = File.ReadAllBytes(Path.Combine(revision, "0"));
        Assert.AreEqual(position - 1, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(348)));
        Assert.AreEqual(expectedLabel, Encoding.ASCII.GetString(data, 296, 8));
        CollectionAssert.AreEqual(new byte[] { 2, 0, 0, 0 }, File.ReadAllBytes(Path.Combine(revision, "blobs")));
        using (var manifest = new BinaryReader(File.OpenRead(Path.Combine(revision, "manifest"))))
        {
            foreach (string expected in new[] { expectedLabel, expectedLabel, "Save Game Data", "Save Game Header" })
                Assert.AreEqual(expected, Encoding.UTF8.GetString(manifest.ReadBytes(manifest.ReadInt32())));
            Assert.AreEqual(manifest.BaseStream.Length, manifest.BaseStream.Position);
        }
        CollectionAssert.AreEqual(File.ReadAllBytes(donor)[368..^32], data[368..^32]);
        var operation = Directory.GetDirectories(Path.Combine(app, "Data", "operations")).Single();
        string backup = Directory.GetDirectories(Path.Combine(app, "Data", "backups")).Single();
        using (var protection = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(backup, "protection.json"))))
            Assert.IsTrue(protection.RootElement.GetProperty("files").EnumerateArray()
                .All(p => p.GetProperty("sha256").ValueKind == JsonValueKind.Null));
        File.Delete(Path.Combine(operation, "effect-verified.json"));
        store!.Dispose();
        store = PortableStore.Open(app);
        var pending = Store.PendingOperations().Single();
        StringAssert.Contains(Store.Check(pending.Id, Profile), "match the prepared output");
        Assert.AreEqual(0, Store.PendingOperations().Count);
        Assert.ThrowsExactly<IOException>(() => Store.Commit(review, default));
    }

    [TestMethod]
    public void AnotherWriterFillingAnEmptySlotInvalidatesTheReview()
    {
        var current = Profile;
        var first = Store.Review(current, current.Slots[2], donor, default);
        var second = Store.Review(current, current.Slots[2], donor, default);
        Store.Commit(first, default);
        var before = Snapshot();
        Assert.ThrowsExactly<IOException>(() => Store.Commit(second, default));
        CollectionAssert.AreEquivalent(before.ToArray(), Snapshot().ToArray());
        Assert.AreEqual(1, Directory.GetDirectories(Path.Combine(app, "Data", "operations")).Length);
    }

    [TestMethod]
    public void ReplacingAnOccupiedSlotRepeatedlyUsesTheLatestGeneration()
    {
        var current = Profile;
        var original = current.Slots[1];
        string saved = Path.Combine(temporary!.FullName, "previous");
        File.Copy(Path.Combine(original.RevisionPaths.Single(), "0"), saved);
        Store.Commit(Store.Review(current, original, donor, default), default);
        var latest = Profile;
        Store.Commit(Store.Review(latest, latest.Slots[1], saved, default), default);
        Assert.AreEqual("Building a Life", Profile.Slots[1].Header?.Title);
        CollectionAssert.AreEqual(File.ReadAllBytes(saved),
            File.ReadAllBytes(Path.Combine(Profile.Slots[1].RevisionPaths.Single(), "0")));
        Assert.AreEqual(3, Directory.GetDirectories(Path.Combine(profile, PcSourceReader.FolderName(1))).Length);
    }

    [TestMethod]
    public void AReadOnlySaveFromTheSameProfileCanFillAnotherSlot()
    {
        var current = Profile;
        string incoming = Path.Combine(current.Slots[1].RevisionPaths.Single(), "0");
        var before = Snapshot();
        var review = Store.Review(current, current.Slots[2], incoming, default);
        Store.Commit(review, default);
        Assert.AreEqual("Building a Life", Profile.Slots[2].Header?.Title);
        Assert.IsTrue(before.All(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key))) == p.Value));
    }

    [TestMethod]
    public void EmptyAutosaveAcceptsAnAutosaveAndDamagedContainersStayUnavailable()
    {
        var current = Profile;
        string saved = Path.Combine(temporary!.FullName, "autosave");
        File.Copy(Path.Combine(current.Slots[0].RevisionPaths.Single(), "0"), saved);
        string container = Path.Combine(profile, PcSourceReader.FolderName(0));
        Assert.IsTrue(container.StartsWith(temporary.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(container, recursive: true);
        current = Profile;
        Assert.AreEqual(SlotState.Empty, current.Slots[0].State);
        Store.Commit(Store.Review(current, current.Slots[0], saved, default), default);
        CollectionAssert.AreEqual(File.ReadAllBytes(saved),
            File.ReadAllBytes(Path.Combine(Profile.Slots[0].RevisionPaths.Single(), "0")));
        Directory.CreateDirectory(Path.Combine(profile, PcSourceReader.FolderName(2)));
        var damaged = Profile;
        Assert.AreEqual(SlotState.MissingComponent, damaged.Slots[2].State);
        Assert.IsFalse(Store.CanReplace(damaged, damaged.Slots[2]));
        Assert.ThrowsExactly<InvalidDataException>(() => Store.Review(damaged, damaged.Slots[2], donor, default));
    }
}
