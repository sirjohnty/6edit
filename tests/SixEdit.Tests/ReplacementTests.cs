using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ReplacementTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [TestMethod]
    public void InvalidStandaloneInputCannotBecomeAStoryPackage()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => PcStoryPackage.Open(new byte[400], default));
        var input = new byte[512];
        "ASAV"u8.CopyTo(input);
        Assert.ThrowsExactly<InvalidDataException>(() => PcStoryPackage.Open(input, default));
        Assert.ThrowsExactly<OperationCanceledException>(() => PcStoryPackage.Open(input, new(true)));
    }

    [TestMethod]
    public void QualificationFolderDoesNotIncludeLookalikeSiblings()
    {
        string store = Path.Combine(Path.GetTempPath(), "6edit-review", "win-x64", "Data");
        string saves = ReplacementWorkspace.Saves(store);
        Assert.IsTrue(ReplacementWorkspace.Contains(store, Path.Combine(saves, "profile")));
        Assert.IsFalse(ReplacementWorkspace.Contains(store, saves + "-old"));
        Assert.IsFalse(ReplacementWorkspace.Contains(store, Path.Combine(saves, "..", "storage")));
    }

    [TestMethod]
    [DataRow("data")]
    [DataRow("data/Store")]
    [DataRow("Data/Store")]
    [DataRow("6edit-data/Store")]
    public void QualificationFolderIsUnchangedByTheSupportFolderLayout(string layout)
    {
        string root = Path.Combine(Path.GetTempPath(), "6edit-review");
        string store = Path.Combine(root, "win-x64", layout.Replace('/', Path.DirectorySeparatorChar));
        Assert.AreEqual(Path.Combine(root, "replacement-test-data", "7952987A", "saves"), ReplacementWorkspace.Saves(store));
    }

    [TestMethod]
    public void ReplaceRealManualSlotPreservesOtherSlotsAndRejectsStaleOrCorruptInputs()
    {
        string? supplied = Environment.GetEnvironmentVariable("SIXEDIT_REPLACEMENT_INPUT");
        string? source = Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_FOLDER");
        if (string.IsNullOrWhiteSpace(supplied) || string.IsNullOrWhiteSpace(source))
            Assert.Inconclusive("Requires the authorised donor and two-slot example.");
        var temp = Directory.CreateTempSubdirectory("SixEdit-replace-");
        try
        {
            string app = Directory.CreateDirectory(Path.Combine(temp.FullName, "portable")).FullName;
            string appData = Path.Combine(app, "Data");
            string target = Path.Combine(temp.FullName, "profile", "saves");
            var sourceFiles = Directory.GetFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true,
                MaxRecursionDepth = 6, AttributesToSkip = FileAttributes.ReparsePoint });
            Assert.AreEqual(16, sourceFiles.Length);
            var originalFiles = new Dictionary<string, string>();
            foreach (string path in sourceFiles)
            {
                string copy = Path.Combine(target, Path.GetRelativePath(source, path));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(path, copy);
                originalFiles.Add(copy, Hash(File.ReadAllBytes(copy)));
            }
            string donor = Path.Combine(temp.FullName, "replacement");
            File.Copy(supplied, donor);
            var original = File.ReadAllBytes(donor);
            var reader = new PcSourceReader(appData);
            using var store = PortableStore.Open(app);
            var profile = reader.Discover(target, default).Single();
            var slot = profile.Slots[1];
            var review = store.Review(profile, slot, donor, default);
            Assert.AreEqual("Building a Life", review.Current!.Header.Title);
            Assert.AreEqual("Recalibration", review.Incoming.Header.Title);
            Assert.AreEqual(20.79f, review.Incoming.Header.CompletionPercent!.Value, .005f);
            Assert.IsTrue(store.CanReplace(profile, slot));
            Assert.IsFalse(Directory.Exists(Path.Combine(appData, "backups")));

            var broken = (byte[])original.Clone();
            broken[^1] ^= 1;
            File.WriteAllBytes(donor, broken);
            Assert.ThrowsExactly<IOException>(() => store.Commit(review, default));
            Assert.ThrowsExactly<InvalidDataException>(() => store.Review(profile, slot, donor, default));
            File.WriteAllBytes(donor, original);
            Assert.ThrowsExactly<InvalidDataException>(() => store.Review(profile, profile.Slots[0], donor, default));
            Assert.ThrowsExactly<OperationCanceledException>(() => store.Commit(review, new(true)));
            store.Commit(review, default);

            var fresh = reader.Discover(target, default).Single();
            string revision = fresh.Slots[1].RevisionPaths.Single();
            var data = File.ReadAllBytes(Path.Combine(revision, "0"));
            var header = File.ReadAllBytes(Path.Combine(revision, "1"));
            var reopened = PcStoryPackage.Open(data, default);
            Assert.AreEqual(0, reopened.Index);
            Assert.AreEqual(review.Incoming, reopened.Summary);
            Assert.AreEqual("Recalibration", fresh.Slots[1].Header?.Title);
            CollectionAssert.AreEqual(original[368..^32], data[368..^32]);
            CollectionAssert.AreEqual(header, reopened.Companion);
            CollectionAssert.AreEqual(original, reopened.ForDestination(3, default).Data);
            if (Environment.GetEnvironmentVariable("SIXEDIT_EXPECTED_REPLACEMENT_DATA") is { Length: > 0 } dataHash)
                Assert.AreEqual(dataHash, Hash(data));
            if (Environment.GetEnvironmentVariable("SIXEDIT_EXPECTED_REPLACEMENT_HEADER") is { Length: > 0 } headerHash)
                Assert.AreEqual(headerHash, Hash(header));
            Assert.AreEqual(profile.Slots[0].Fingerprint, fresh.Slots[0].Fingerprint);
            Assert.IsTrue(originalFiles.All(pair => Hash(File.ReadAllBytes(pair.Key)) == pair.Value));
            Assert.AreEqual(originalFiles.Count + 4, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
            Assert.ThrowsExactly<IOException>(() => store.Commit(review, default));
            string backup = Directory.GetDirectories(Path.Combine(appData, "backups")).Single();
            using var protection = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(backup, "protection.json")));
            foreach (var component in protection.RootElement.GetProperty("files").EnumerateArray())
            {
                string key = component.GetProperty("key").GetString()!;
                if (key == "revision") continue;
                Assert.AreEqual(originalFiles[Path.Combine(slot.RevisionPaths.Single(), key)],
                    Hash(File.ReadAllBytes(Path.Combine(backup, component.GetProperty("copy").GetString()!))));
            }
            var operation = Directory.GetDirectories(Path.Combine(appData, "operations")).Single();
            CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(operation, "original.asav")));
            File.Delete(Path.Combine(operation, "effect-verified.json")); // Simulate loss of acknowledgement after a complete rename.
            var pending = store.PendingOperations().Single();
            Assert.IsTrue(pending.IsReplacement);
            StringAssert.Contains(store.Check(pending.Id, fresh), "match the prepared output");
            Assert.AreEqual(0, store.PendingOperations().Count);
        }
        finally
        {
            if (temp.Name.StartsWith("SixEdit-replace-", StringComparison.Ordinal) &&
                temp.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temp.Delete(true);
        }
    }
}
