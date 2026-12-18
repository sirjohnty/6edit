using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class FoundationTests
{
    private string root = null!;
    private string source = null!;
    private string app = null!;
    private PcSourceReader reader = null!;
    [TestInitialize]
    public void Start()
    {
        root = Directory.CreateTempSubdirectory("SixEdit-test-").FullName;
        source = Directory.CreateDirectory(Path.Combine(root, "selection")).FullName;
        app = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
        reader = new(Path.Combine(app, "Data"));
    }

    [TestCleanup]
    public void End()
    {
        var actual = new DirectoryInfo(Path.GetFullPath(root));
        if (!actual.Name.StartsWith("SixEdit-test-", StringComparison.Ordinal) ||
            !string.Equals(actual.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected disposable test root.");
        actual.Delete(true);
    }

    // Expected literals from the documented four-string layout; all save content is invented.
    internal static string Example(string profile, bool auto = false, string revision = "v4")
    {
        string label = auto ? "SARC0015" : "SARC0000";
        string container = auto ? "SARC0015~f3ad35e1a05a7da0" : "SARC0000~f3a9b4e1a0576c96";
        string path = Directory.CreateDirectory(Path.Combine(profile, container, revision)).FullName;
        File.WriteAllBytes(Path.Combine(path, "0"), [65,83,65,86,2,0,0,0,42]);
        var header = new byte[296];
        header[0] = 6;
        header[4] = 9;
        File.WriteAllBytes(Path.Combine(path, "1"), header);
        File.WriteAllBytes(Path.Combine(path, "blobs"), [2,0,0,0]);
        File.WriteAllBytes(Path.Combine(path, "manifest"), Encoding.ASCII.GetBytes(
            "\b\0\0\0" + label + "\b\0\0\0" + label + "\u000e\0\0\0Save Game Data\u0010\0\0\0Save Game Header"));
        return path;
    }

    [TestMethod]
    public void FreshSessionAndCancelledPickerNeverDiscover()
    {
        var session = new SaveSession(new UnexpectedReader());
        Assert.IsNull(session.Current);
        Assert.IsFalse(session.ChangeSourceAsync(null, _ => throw new AssertFailedException(), default).GetAwaiter().GetResult());
    }

    private sealed class UnexpectedReader : IPcSourceReader
    {
        public IReadOnlyList<SaveProfile> Discover(string folder, CancellationToken token) => throw new AssertFailedException("Unexpected external read");
    }

    [TestMethod]
    public void NestedTwoOccupiedAndFourteenBlanks()
    {
        string profile = Path.Combine(source, "saves", "local", "namespace");
        Example(profile);
        Example(profile, true);
        var result = reader.Discover(source, default).Single();
        Assert.AreEqual(profile, result.Folder);
        Assert.AreEqual(16, result.Slots.Count);
        Assert.AreEqual("Autosave", result.Slots[0].Label);
        Assert.AreEqual("01", result.Slots[1].Label);
        Assert.AreEqual("15", result.Slots[15].Label);
        Assert.AreEqual(2, result.Slots.Count(s => s.State == SlotState.Present));
        Assert.AreEqual(14, result.Slots.Count(s => s.State == SlotState.Empty));
        Assert.AreEqual("Not available", result.Slots[0].DateSaved);
    }

    [TestMethod]
    public void HighestCommittedRevisionIsSelectedAndMissingCompanionStaysOccupied()
    {
        Example(source, true);
        Example(source, true, "v999");
        var manual = Example(source);
        // Keep one positive profile witness independent of damaged story rows.
        var player = Directory.CreateDirectory(Path.Combine(source, "Player~333dc56ddffd8ea0", "v1")).FullName;
        foreach (var file in Directory.GetFiles(manual)) File.Copy(file, Path.Combine(player, Path.GetFileName(file)));
        File.WriteAllBytes(Path.Combine(player, "manifest"), Encoding.ASCII.GetBytes(
            "\u0006\0\0\0Player\u0006\0\0\0Player\u000e\0\0\0Save Game Data\u0010\0\0\0Save Game Header"));
        File.Delete(Path.Combine(manual, "1"));
        var slots = reader.Discover(source, default).Single().Slots;
        Assert.AreEqual(SlotState.Present, slots[0].State);
        StringAssert.EndsWith(slots[0].RevisionPaths.Single(), "v999");
        Assert.AreEqual(SlotState.MissingComponent, slots[1].State);
    }

    [TestMethod]
    public void InvalidManifestCannotProvideGameMetadata()
    {
        Example(source, true);
        var manual = Example(source);
        File.WriteAllBytes(Path.Combine(manual, "manifest"), [255,255,255,255]);
        var row = reader.Discover(source, default).Single().Slots[1];
        Assert.AreEqual(SlotState.Unsupported, row.State);
        Assert.AreEqual("Not available", row.DateSaved);
    }

    [TestMethod]
    public void AnIncompleteNewerGenerationDoesNotHideTheLastCompleteSave()
    {
        string original = Example(source);
        string incomplete = Path.Combine(Directory.GetParent(original)!.FullName, "v999");
        Directory.CreateDirectory(incomplete);
        var row = reader.Discover(source, default).Single().Slots[1];
        Assert.AreEqual(SlotState.Present, row.State);
        Assert.AreEqual(original, row.RevisionPaths.Single());
        Assert.IsTrue(Directory.Exists(incomplete));
    }

    [TestMethod]
    [DataRow("matching", true, true, 16.83f, " (17%)")]
    [DataRow("matching", true, true, 70.29f, " (70%)")]
    [DataRow("different title", false, true, 0f, "")]
    [DataRow("different date", true, false, 0f, " (0%)")]
    [DataRow("invalid date", true, false, 100f, " (100%)")]
    [DataRow("invalid unicode", false, true, 17f, "")]
    [DataRow("unterminated title", false, true, 17f, "")]
    [DataRow("wrong internal slot", false, false, 17f, "")]
    [DataRow("unknown header", false, false, 17f, "")]
    [DataRow("unknown mode", true, true, 17f, "")]
    [DataRow("matching", true, true, float.NaN, "")]
    [DataRow("matching", true, true, float.PositiveInfinity, "")]
    [DataRow("matching", true, true, -1f, "")]
    [DataRow("matching", true, true, 101f, "")]
    public void StoryRowsUseOnlyRecognisedHeaderFields(string variant, bool hasTitle, bool hasDate,
        float percent, string suffix)
    {
        const string title = "Café 海 🌙";
        var revision = Example(source);
        byte[] data = new byte[416], header = new byte[296];
        "ASAV"u8.CopyTo(data);
        data[4] = 2;
        data[8] = 1;
        data[12] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 368);
        "SARC0000"u8.CopyTo(data.AsSpan(296));
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(344), percent);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(360), data.Length);
        header[0] = 6;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), data.Length);
        long seconds = variant == "invalid date" ? long.MaxValue : 1704067200;
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(32), seconds);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16), variant == "different date" ? seconds + 1 : seconds);
        var name = Encoding.Unicode.GetBytes(title);
        name.CopyTo(data, 40);
        name.CopyTo(header, 36);
        switch (variant)
        {
            case "different title": header[36] = (byte)'B'; break;
            case "invalid unicode": data[41] = header[37] = 0xDC; break;
            case "unterminated title": data.AsSpan(40, 256).Fill(42); header.AsSpan(36, 256).Fill(42); break;
            case "wrong internal slot": data[303] = (byte)'5'; break;
            case "unknown header": data[20] = 0; break;
            case "unknown mode": data[12] = 4; break;
        }
        File.WriteAllBytes(Path.Combine(revision, "0"), data);
        File.WriteAllBytes(Path.Combine(revision, "1"), header);
        File.SetLastWriteTimeUtc(Path.Combine(revision, "0"), new DateTime(2012, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        var profile = reader.Discover(source, default).Single();
        var row = profile.Slots[1];
        Assert.AreEqual(SlotState.Present, row.State);
        Assert.AreEqual(hasTitle ? title + suffix : "Not available", row.Mission);
        var expected = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.AreEqual(hasDate ? expected : (DateTimeOffset?)null, row.Header?.SavedAtUtc);
        Assert.AreEqual(hasDate ? expected.ToLocalTime().ToString("g") : "Not available", row.DateSaved);
        CollectionAssert.AreEqual(data, reader.Capture(profile, row, default).Components.Single(c => c.Name == "0").Bytes);
    }

    [TestMethod]
    public void OversizedComponentAndLockedInputAreDistinctFromBlank()
    {
        Example(source, true);
        var manual = Example(source);
        string data = Path.Combine(manual, "0");
        using (var busy = File.Open(data, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(SlotState.Unreadable, reader.Discover(source, default).Single().Slots[1].State);
        using (var file = File.OpenWrite(data)) file.SetLength(16 * 1024 * 1024 + 1);
        Assert.AreEqual(SlotState.Unsupported, reader.Discover(source, default).Single().Slots[1].State);
    }

    [TestMethod]
    public void TraversalLimitCannotPublishAPartialSource()
    {
        Example(source);
        var path = source;
        for (int depth = 0; depth < 24; depth++) path = Path.Combine(path, "d");
        Directory.CreateDirectory(path);
        Assert.ThrowsExactly<InvalidDataException>(() => reader.Discover(source, default));
    }

    [TestMethod]
    public void RuntimeSelectionFindsSavesWithoutTraversingGeneratedCacheOrGameFiles()
    {
        var runtime = Path.Combine(source, "runtime");
        Directory.CreateDirectory(Path.Combine(runtime, "bin"));
        File.WriteAllBytes(Path.Combine(runtime, "bin", "larp.exe"), []);
        var saves = Path.Combine(runtime, "data", "7952987A", "saves");
        Example(saves);
        var cache = Path.Combine(runtime, "cache");
        var game = Path.Combine(source, "game");
        Directory.CreateDirectory(game);
        File.WriteAllBytes(Path.Combine(game, "game_scarlett_master.exe"), []);
        for (int depth = 0; depth < 25; depth++)
        {
            cache = Path.Combine(cache, "derived");
            game = Path.Combine(game, "assets");
        }
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(game);
        Assert.AreEqual(SlotState.Present, reader.Discover(runtime, default).Single().Slots[1].State);
        Assert.AreEqual(SlotState.Present, reader.Discover(source, default).Single().Slots[1].State);
    }

    [TestMethod]
    public async Task CancelledChangeRetainsPreviouslySelectedProfile()
    {
        Example(source);
        var session = new SaveSession(reader);
        Assert.IsTrue(await session.ChangeSourceAsync(source, _ => throw new AssertFailedException(), default));
        var previous = session.Current;
        Example(Path.Combine(source, "other"));
        Assert.IsFalse(await session.ChangeSourceAsync(source, _ => Task.FromResult<SaveProfile?>(null), default));
        Assert.AreSame(previous, session.Current);
        await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangeSourceAsync(source, _ => throw new AssertFailedException(), new(true)));
        Assert.AreSame(previous, session.Current);
    }

    [TestMethod]
    public void ProtectedTreesAreExcludedEvenWhenSelectedDirectly()
    {
        string preserved = Path.Combine(source, "backups", "copy");
        Example(preserved);
        Assert.AreEqual(0, reader.Discover(source, default).Count);
        Assert.ThrowsExactly<InvalidDataException>(() => reader.Discover(preserved, default));
        string otherStore = Directory.CreateDirectory(Path.Combine(source, "another", "Data")).FullName;
        File.WriteAllText(Path.Combine(otherStore, "store.json"), "{}");
        Example(otherStore);
        Assert.AreEqual(0, reader.Discover(source, default).Count);
    }

    [TestMethod]
    [DataRow("data")]
    [DataRow("Data")]
    [DataRow("6edit-data")]
    public void ApplicationSupportFoldersAreExcludedBeforeAStoreIsCreated(string name)
    {
        File.WriteAllText(Path.Combine(source, "6edit.exe"), "application fixture");
        string support = Path.Combine(source, name);
        Example(support);
        Assert.ThrowsExactly<InvalidDataException>(() => reader.Discover(support, default));
        Assert.AreEqual(0, reader.Discover(source, default).Count);
    }

    [TestMethod]
    public void StoreReopensWithSameIdentityAndEnforcesExclusiveOwnership()
    {
        Guid id;
        using (var store = PortableStore.Open(app))
        {
            id = store.Settings.StoreId;
            Assert.Throws<IOException>(() => PortableStore.Open(app));
            store.Save(store.Settings with { Theme = "dark", LastPcPickerFolder = source });
        }
        using var reopened = PortableStore.Open(app);
        Assert.AreEqual(id, reopened.Settings.StoreId);
        Assert.AreEqual("dark", reopened.Settings.Theme);
        Assert.AreEqual(source, reopened.Settings.LastPcPickerFolder);
        using var db = new SqliteConnection($"Data Source={Path.Combine(app,"Data","catalogue.sqlite")};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        Console.WriteLine("Loaded SQLite " + command.ExecuteScalar());
        command.CommandText = "SELECT store_id FROM schema_meta";
        Assert.AreEqual(id.ToString("D"), command.ExecuteScalar());
    }

    [TestMethod]
    public void PartialStoreIsPreserved()
    {
        var data = Directory.CreateDirectory(Path.Combine(app, "Data"));
        var survivor = Path.Combine(data.FullName, "catalogue.sqlite");
        File.WriteAllBytes(survivor, [17, 18, 19]);
        Assert.ThrowsExactly<InvalidDataException>(() => PortableStore.Open(app));
        CollectionAssert.AreEqual(new byte[]{17,18,19}, File.ReadAllBytes(survivor));
        Assert.IsFalse(File.Exists(Path.Combine(data.FullName, "store.json")));
    }

    [TestMethod]
    public void BoundedFallbackRetainsDamagedPreferences()
    {
        string data = Path.Combine(app, "Data");
        using (var store = PortableStore.Open(app)) store.Save(store.Settings with { Theme = "dark" });
        File.Delete(Path.Combine(app, "6edit.ini")); // Exercise migration from damaged legacy JSON settings.
        using (var file = File.Create(Path.Combine(data, "settings.json"))) file.SetLength(1024 * 1024 + 1);
        using var recovered = PortableStore.Open(app);
        Assert.IsNotNull(recovered.Notice);
        Assert.AreEqual("system", recovered.Settings.Theme);
        recovered.Save(recovered.Settings with { Theme = "light" });
        Assert.AreEqual(1024 * 1024 + 1, new FileInfo(Directory.GetFiles(data, "settings.damaged-*.json").Single()).Length);
    }

    [TestMethod]
    public void PreparedBootstrapResumesWithExactIdAndRejectsLaterMissingMarker()
    {
        Guid id;
        using (var store = PortableStore.Open(app)) id = store.Settings.StoreId;
        string data = Path.Combine(app, "Data");
        using var recipe = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(data, "prepared-store.json")));
        string staged = Directory.CreateDirectory(Path.Combine(data, "initial-stage-" +
            recipe.RootElement.GetProperty("stageId").GetGuid().ToString("N"))).FullName;
        File.Move(Path.Combine(data, "initialisation-complete.json"), Path.Combine(data, "initialising.json"));
        File.Delete(Path.Combine(data, "store.json"));
        File.Move(Path.Combine(data, "catalogue.sqlite"), Path.Combine(staged, "catalogue.sqlite"));
        using (var recovered = PortableStore.Open(app)) Assert.AreEqual(id, recovered.Settings.StoreId);
        File.Delete(Path.Combine(data, "store.json"));
        Assert.ThrowsExactly<InvalidDataException>(() => PortableStore.Open(app));
        Assert.IsTrue(File.Exists(Path.Combine(data, "catalogue.sqlite")));
    }

    [TestMethod]
    public void ClosedMoveRetainsIdentityAndPreferences()
    {
        Guid id;
        using (var store = PortableStore.Open(app))
        {
            id = store.Settings.StoreId;
            store.Save(store.Settings with { Theme = "light", LastPcPickerFolder = source });
        }
        string moved = Path.Combine(root, "moved");
        Directory.Move(app, moved);
        using var reopened = PortableStore.Open(moved);
        Assert.AreEqual(id, reopened.Settings.StoreId);
        Assert.AreEqual("light", reopened.Settings.Theme);
        Assert.AreEqual(source, reopened.Settings.LastPcPickerFolder);
        Assert.IsNull(new SaveSession(reader).Current);
    }
}
