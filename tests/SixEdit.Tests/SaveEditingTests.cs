using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Infrastructure;
using SixEdit.Application;

namespace SixEdit.Tests;

[TestClass]
public class SaveEditingTests
{
    private DirectoryInfo temp = null!;
    private string donor = null!;
    private string app = null!;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RevealMapWritesEveryRegionAndVisitedFlagWithoutChangingUnrelatedData(bool combined)
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var before = Sections(PcStoryBody.Decode(original.Data, default));
        var request = combined ? new SaveEditRequest(Balance: 12000, MaxAmmo: true, MaxHealing: true, RevealMap: true) : new SaveEditRequest(RevealMap: true);
        var edited = original.ApplyEdits(request, default);
        var after = Sections(PcStoryBody.Decode(edited.Package.Data, default));
        AssertFullMap(edited.Package);
        Assert.IsTrue(edited.Changes.Any(c => c.Name == "Map regions revealed"));
        Assert.IsTrue(edited.Changes.Any(c => c.Name == "Map regions visited"));
        var allowed = combined ? new uint[] { 0x6ac593ca, 0x0635cbd9, 0xd3f59a5e, 0x9653b39d, 0x6296c122 } : [0x6ac593ca, 0x0635cbd9];
        foreach (var part in before) if (!allowed.Contains(part.Key)) CollectionAssert.AreEqual(part.Value, after[part.Key]);
        using var oldMap = JsonDocument.Parse(before[0x6ac593ca]);
        using var newMap = JsonDocument.Parse(after[0x6ac593ca]);
        var oldRegions = oldMap.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x6ac593ca").GetProperty("$0x31bfd061").EnumerateArray().ToArray();
        var newRegions = newMap.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x6ac593ca").GetProperty("$0x31bfd061").EnumerateArray().ToArray();
        for (int i = 0; i < oldRegions.Length; i++) Assert.IsTrue(JsonElement.DeepEquals(oldRegions[i], newRegions[i]), "Existing map entries and their order must be retained.");
        if (combined) { Assert.AreEqual(12000L, edited.Package.Summary.Details.CheckingBalance); AssertLoadout(after, true, true); }
        else Assert.AreEqual(original.Summary, edited.Package.Summary);
        var again = edited.Package.ApplyEdits(request, default);
        Assert.AreEqual(0, again.Changes.Count);
        CollectionAssert.AreEqual(edited.Package.Data, again.Package.Data);
        CollectionAssert.AreEqual(File.ReadAllBytes(donor), original.Data);
    }

    [TestMethod]
    public void MapPreviewCancellationBackupAndCommitUseTheProtectedEditorWorkflow()
    {
        using var store = PortableStore.Open(app);
        byte[] original = File.ReadAllBytes(donor);
        var preview = store.PreviewEdit(store.ReviewEdit(donor, default), new(RevealMap: true), default);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
        Assert.ThrowsExactly<OperationCanceledException>(() => store.CommitEdit(preview, new(true)));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview with { Changes = [] }, default));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
        store.CommitEdit(preview, default);
        AssertFullMap(PcStoryPackage.Open(File.ReadAllBytes(donor), default));
        string backup = Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Single();
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(backup, "0000.bin")));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview, default));
    }

    [TestMethod]
    [DataRow("version")]
    [DataRow("duplicate")]
    [DataRow("type")]
    [DataRow("shape")]
    [DataRow("negative")]
    public void UnsupportedMapLayoutsAreRejectedBeforeAnySaveWrite(string damage)
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var invalid = AlterSection(original, 0x6ac593ca, json =>
        {
            var root = json["$0x7a47cb05"]!["$0x6ac593ca"]!;
            var rows = root["$0x31bfd061"]!.AsArray();
            if (damage == "version") root["$0x3521b964"] = 10;
            if (damage == "duplicate") rows.Add(rows[0]!.DeepClone());
            if (damage == "type") rows[0]!["$0x9e96c714"] = 3;
            if (damage == "shape") rows[0]!["unexpected"] = true;
            if (damage == "negative") rows[0]!["$0xbf2c8a79"] = -1;
        });
        File.WriteAllBytes(donor, invalid.Data);
        using var store = PortableStore.Open(app);
        var review = store.ReviewEdit(donor, default);
        Assert.ThrowsExactly<InvalidDataException>(() => store.PreviewEdit(review, new(RevealMap: true), default));
        CollectionAssert.AreEqual(invalid.Data, File.ReadAllBytes(donor));
        Assert.IsFalse(Directory.Exists(Path.Combine(store.DataFolder, "backups")));
    }

    [TestMethod]
    public void UnknownMapRegionsArePreservedAndBrokenVisitedColumnsRejectTheEdit()
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var unknown = AlterSection(original, 0x6ac593ca, json =>
            json["$0x7a47cb05"]!["$0x6ac593ca"]!["$0x31bfd061"]!.AsArray().Add(new JsonObject { ["$0xbf2c8a79"] = 0, ["$0x9e96c714"] = 1 }));
        var edited = unknown.ApplyEdits(new(RevealMap: true), default).Package;
        using var map = JsonDocument.Parse(Sections(PcStoryBody.Decode(edited.Data, default))[0x6ac593ca]);
        Assert.AreEqual(890, map.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x6ac593ca").GetProperty("$0x31bfd061").GetArrayLength());
        var broken = AlterSection(original, 0x0635cbd9, json =>
        {
            var group = json["$0x7a47cb05"]!["$0x0635cbd9"]!["$0x77096582"]!;
            var values = group["$0x450ce2f0"]!;
            (values is JsonArray a ? a : values["$data"]!.AsArray()).RemoveAt(0);
        });
        Assert.ThrowsExactly<InvalidDataException>(() => broken.ApplyEdits(new(RevealMap: true), default));
    }

    internal static void AssertFullMap(PcStoryPackage package)
    {
        var parts = Sections(PcStoryBody.Decode(package.Data, default));
        using var fog = JsonDocument.Parse(parts[0x6ac593ca]);
        var entries = fog.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x6ac593ca").GetProperty("$0x31bfd061").EnumerateArray().ToArray();
        Assert.AreEqual(889, entries.Length);
        Assert.AreEqual(889, entries.Select(e => e.GetProperty("$0xbf2c8a79").GetUInt32()).Distinct().Count());
        Assert.AreEqual(52, entries.Count(e => e.GetProperty("$0x9e96c714").GetInt32() == 2));
        using var stats = JsonDocument.Parse(parts[0x0635cbd9]);
        var root = stats.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x0635cbd9");
        JsonElement[] Array(JsonElement node) => node.ValueKind == JsonValueKind.Array ? node.EnumerateArray().ToArray()
            : node.TryGetProperty("$data", out var data) ? data.EnumerateArray().ToArray() : [];
        uint Code(JsonElement node) => unchecked((uint)node.GetInt64());
        var bases = Array(root.GetProperty("$0x50983a95")); var owners = Array(root.GetProperty("$0xe93457ea"));
        int visited = 0;
        foreach (string group in new[] { "$0x77096582", "$0x21b27639" })
        {
            if (!root.TryGetProperty(group, out var g)) continue;
            var names = Array(g.GetProperty("$0x92f37a48")); var who = Array(g.GetProperty("$0x46be9d78")); var values = Array(g.GetProperty("$0x450ce2f0"));
            for (int i = 0; i < values.Length; i++)
                if (Code(bases[names[i].GetInt32()]) == 0x0f4a0603 && Code(owners[who[i].GetInt32()]) == 1532948478)
                { Assert.IsTrue(values[i].GetBoolean()); visited++; }
        }
        Assert.AreEqual(52, visited);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void LoadoutOptionsChangeActualInventoryAndAreIdempotent(bool ammo, bool healing)
    {
        var input = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var request = new SaveEditRequest(MaxAmmo: ammo, MaxHealing: healing);
        var result = input.ApplyEdits(request, default);
        Assert.IsTrue(result.Changes.Count > 0);
        Assert.AreEqual(input.Summary, result.Package.Summary);
        var before = Sections(PcStoryBody.Decode(input.Data, default));
        var after = Sections(PcStoryBody.Decode(result.Package.Data, default));
        foreach (var (tag, bytes) in before)
            if (tag != 0xd3f59a5e && (!ammo || tag != 0x9653b39d)) CollectionAssert.AreEqual(bytes, after[tag], $"Unrelated section {tag:x8}");
        AssertLoadout(after, ammo, healing);
        var again = result.Package.ApplyEdits(request, default);
        Assert.AreEqual(0, again.Changes.Count);
        CollectionAssert.AreEqual(result.Package.Data, again.Package.Data);
        CollectionAssert.AreEqual(File.ReadAllBytes(donor), input.Data);
    }

    [TestMethod]
    public void SaveDateUpdateRebuildsBothHeadersAndIntegrityWithoutChangingTheStory()
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var instant = new DateTimeOffset(2026, 12, 15, 18, 23, 45, TimeSpan.FromHours(2)).AddMilliseconds(987);
        var updated = original.WithSavedAt(instant, default);
        Assert.AreEqual(original.Summary with { Header = original.Summary.Header with { SavedAtUtc = DateTimeOffset.FromUnixTimeSeconds(instant.ToUnixTimeSeconds()) } }, updated.Summary);
        CollectionAssert.AreEqual(PcStoryBody.Decode(original.Data, default), PcStoryBody.Decode(updated.Data, default));
        Assert.AreEqual(instant.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64LittleEndian(updated.Companion.AsSpan(16, 8)));
        CollectionAssert.AreEqual(original.Data, File.ReadAllBytes(donor));
    }

    [TestMethod]
    public void CheckboxPreviewIsReadOnlyAndAllSelectedChangesCommitWithBackup()
    {
        using var store = PortableStore.Open(app);
        byte[] original = File.ReadAllBytes(donor);
        var review = store.ReviewEdit(donor, default);
        var preview = store.PreviewEdit(review, new(Balance: 12000, MaxAmmo: true, MaxHealing: true), default);
        Assert.IsTrue(preview.Changes.Any(c => c.Name == "Buckme Balance"));
        Assert.IsTrue(preview.Changes.Any(c => c.Name.Contains("Zombix", StringComparison.Ordinal)));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
        Assert.IsFalse(Directory.Exists(Path.Combine(store.DataFolder, "backups")));
        Assert.ThrowsExactly<OperationCanceledException>(() => store.CommitEdit(preview, new(true)));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview with { Changes = [] }, default));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
        long earliest = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        store.CommitEdit(preview, default);
        var edited = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        Assert.IsTrue(edited.Summary.Header.SavedAtUtc!.Value.ToUnixTimeSeconds() >= earliest);
        Assert.IsTrue(edited.Summary.Header.SavedAtUtc!.Value.ToUnixTimeSeconds() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.AreEqual(12000L, edited.Summary.Details.CheckingBalance);
        AssertLoadout(Sections(PcStoryBody.Decode(edited.Data, default)), true, true);
        string backup = Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Single();
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(backup, "0000.bin")));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview, default));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.PreviewEdit(store.ReviewEdit(donor, default), preview.Request, default));
    }

    [TestMethod]
    public void HealingRemainsEditableWhenTheSaveHasNoSupportedBankAccount()
    {
        var package = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var decoded = PcStoryBody.Decode(package.Data, default);
        int account = decoded.AsSpan().IndexOf("869874572"u8);
        Assert.IsTrue(account >= 0);
        "869874573"u8.CopyTo(decoded.AsSpan(account));
        File.WriteAllBytes(donor, PcStoryBody.Encode(package.Data, decoded, default));
        using var store = PortableStore.Open(app);
        var review = store.ReviewEdit(donor, default);
        Assert.IsNull(review.Current.Details.CheckingBalance);
        Assert.AreEqual(0L, review.MaximumBalance);
        var preview = store.PreviewEdit(review, new(MaxHealing: true), default);
        Assert.IsFalse(preview.Changes.Any(c => c.Name == "Buckme Balance"));
        store.CommitEdit(preview, default);
        var edited = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        Assert.IsNull(edited.Summary.Details.CheckingBalance);
        AssertLoadout(Sections(PcStoryBody.Decode(edited.Data, default)), false, true);
    }

    [TestMethod]
    public void MaxAmmoAddsAndEquipsArmourWhenNoVestIsOwned()
    {
        var package = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        package = AlterInventory(package, root =>
        {
            JsonArray A(JsonNode? n) => (n is JsonObject o ? o["$data"] : n)!.AsArray();
            var players = A(root["$0x7a47cb05"]?["$0xd3f59a5e"]?["$0x789bdd41"]);
            foreach (var player in players.Take(2))
            {
                var table = player!["$0x9098d12e"]!.AsObject();
                var slots = A(table["$0x12ae4287"]);
                var registered = A(player["$0xabb1e011"]);
                for (int row = slots.Count - 1; row >= 0; row--)
                {
                    if (slots[row]!.GetValue<long>() != 0x9fd13851) continue;
                    foreach (var column in table) A(column.Value).RemoveAt(row);
                    for (int i = registered.Count - 1; i >= 0; i--)
                    {
                        long entry = long.Parse(registered[i]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
                        if ((entry & 15) != 4) continue;
                        if ((entry >> 4) == row) registered.RemoveAt(i);
                        else if ((entry >> 4) > row) registered[i] = entry - 16;
                    }
                }
            }
        });
        var result = package.ApplyEdits(new(MaxAmmo: true), default);
        Assert.AreEqual(2, result.Changes.Count(c => c.Name.EndsWith("Body armour", StringComparison.Ordinal)));
        AssertLoadout(Sections(PcStoryBody.Decode(result.Package.Data, default)), true, false);
    }

    [TestMethod]
    public void InvalidSecondCharacterRejectsTheEntireCheckboxEditBeforeWriting()
    {
        var package = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        package = AlterInventory(package, root =>
        {
            var players = root["$0x7a47cb05"]?["$0xd3f59a5e"]?["$0x789bdd41"]!.AsArray();
            players![1]!["$0x3e226822"] = 0;
        });
        File.WriteAllBytes(donor, package.Data);
        using var store = PortableStore.Open(app);
        var review = store.ReviewEdit(donor, default);
        Assert.ThrowsExactly<InvalidDataException>(() => store.PreviewEdit(review, new(MaxAmmo: true, MaxHealing: true), default));
        CollectionAssert.AreEqual(package.Data, File.ReadAllBytes(donor));
        Assert.IsFalse(Directory.Exists(Path.Combine(store.DataFolder, "backups")));
    }

    private static PcStoryPackage AlterInventory(PcStoryPackage package, Action<JsonObject> edit)
        => AlterSection(package, 0xd3f59a5e, edit);

    internal static PcStoryPackage AlterSection(PcStoryPackage package, uint tag, Action<JsonObject> edit)
    {
        byte[] decoded = PcStoryBody.Decode(package.Data, default);
        int count = BinaryPrimitives.ReadInt32LittleEndian(decoded.AsSpan(8)) + BinaryPrimitives.ReadInt32LittleEndian(decoded.AsSpan(12));
        int entry = Enumerable.Range(0, count).Select(i => 16 + 20 * i).Single(e => BinaryPrimitives.ReadUInt32LittleEndian(decoded.AsSpan(e)) == tag);
        int offset = BinaryPrimitives.ReadInt32LittleEndian(decoded.AsSpan(entry + 12));
        int size = BinaryPrimitives.ReadInt32LittleEndian(decoded.AsSpan(entry + 16));
        var json = JsonNode.Parse(decoded.AsSpan(offset, size))!.AsObject();
        edit(json);
        byte[] replacement = JsonSerializer.SerializeToUtf8Bytes(json);
        int delta = replacement.Length - size;
        var next = new byte[decoded.Length + delta];
        decoded.AsSpan(0, offset).CopyTo(next);
        replacement.CopyTo(next, offset);
        decoded.AsSpan(offset + size).CopyTo(next.AsSpan(offset + replacement.Length));
        for (int i = 0; i < count; i++)
        {
            int e = 16 + 20 * i;
            int start = BinaryPrimitives.ReadInt32LittleEndian(next.AsSpan(e + 12));
            if (start >= offset + size) BinaryPrimitives.WriteInt32LittleEndian(next.AsSpan(e + 12), start + delta);
        }
        BinaryPrimitives.WriteInt32LittleEndian(next.AsSpan(entry + 16), replacement.Length);
        return PcStoryPackage.Open(PcStoryBody.Encode(package.Data, next, default), default);
    }

    private static uint ItemCode(string name)
    {
        uint h = 0;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(name)) { h += b; h += h << 10; h ^= h >> 6; }
        h += h << 3; h ^= h >> 11; return h + (h << 15);
    }
    private static void AssertLoadout(Dictionary<uint, byte[]> sections, bool ammo, bool healing)
    {
        using var json = JsonDocument.Parse(sections[0xd3f59a5e]);
        var inventories = json.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0xd3f59a5e").GetProperty("$0x789bdd41");
        JsonElement A(JsonElement p, string key) { var v = p.GetProperty(key); return v.ValueKind == JsonValueKind.Array ? v : v.GetProperty("$data"); }
        uint H(JsonElement v) => v.ValueKind == JsonValueKind.Object ? H(v.GetProperty("$data")) : v.ValueKind == JsonValueKind.String ?
            uint.Parse(v.GetString()!.AsSpan(2), System.Globalization.NumberStyles.HexNumber) : unchecked((uint)v.GetInt64());
        using var looks = ammo ? JsonDocument.Parse(sections[0x9653b39d]) : null;
        for (int n = 0; n < 2; n++)
        {
            var inv = inventories[n];
            var main = inv.GetProperty("$0xfc8f2620");
            var root = inv.GetProperty("$0x1085013f");
            var rootGuid = A(root, "$0xb4bfeab1")[0].GetInt64();
            var guids = A(main, "$0xb4bfeab1");
            var parents = A(inv, "$0xd558e4da");
            var registered = A(inv, "$0xabb1e011").EnumerateArray().Select(e => e.GetInt64()).ToHashSet();
            Assert.AreEqual(guids.GetArrayLength(), guids.EnumerateArray().Select(e => e.GetInt64()).Distinct().Count());
            foreach (string column in new[] { "$0xc5730137", "$0xbe8e255c", "$0x12ae4287", "$0xe3fead7a", "$0x63b44f39" })
                Assert.AreEqual(guids.GetArrayLength(), A(main, column).GetArrayLength());
            void Count(string item, string slot, int expected)
            {
                var matches = Enumerable.Range(0, guids.GetArrayLength()).Where(r =>
                    H(A(main, "$0xbe8e255c")[r]) == ItemCode(item) && H(A(main, "$0x12ae4287")[r]) == ItemCode(slot) &&
                    parents[A(main, "$0xc5730137")[r].GetInt32()].GetInt64() == rootGuid).ToArray();
                Assert.AreEqual(1, matches.Length, item);
                int row = matches[0];
                Assert.AreEqual((long)expected, A(main, "$0xe3fead7a")[row].GetInt64(), item);
                Assert.IsTrue(registered.Contains(((long)row << 4) | 1));
                Assert.IsFalse(A(main, "$0x63b44f39")[row].GetBoolean());
            }
            if (healing) { Count("consumable_pocket_pills_001", "slotid_pocket", 5); Count("consumable_pocket_bullshark_001", "slotid_pocket", 3); }
            if (!ammo) continue;
            Count("ammo_pistol", "slotid_ammo", 100); Count("ammo_rifle", "slotid_ammo", 300);
            Count("ammo_shotgun", "slotid_ammo", 100); Count("ammo_launched_rpg", "slotid_ammo", 5);
            var wardrobe = inv.GetProperty("$0x9098d12e");
            var wIds = A(wardrobe, "$0xbe8e255c");
            var armour = Enumerable.Range(0, wIds.GetArrayLength()).Where(r => H(A(wardrobe, "$0x12ae4287")[r]) == 0x9fd13851 && A(wardrobe, "$0x63b44f39")[r].GetBoolean()).ToArray();
            Assert.AreEqual(1, armour.Length);
            int vest = armour[0];
            Assert.IsTrue(registered.Contains(((long)vest << 4) | 4));
            var record = looks!.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x9653b39d").GetProperty("$0x32fe6867").EnumerateArray()
                .Single(o => H(o.GetProperty("$key")) == ItemCode(n == 0 ? "player_lucia" : "player_jason"));
            var part = record.GetProperty("$0x5e8a4ee1")[1];
            Assert.AreEqual(150d, part.GetProperty("$0x45b925e3").GetDouble());
            Assert.AreEqual(150d, part.GetProperty("$0x9f8e2fa0").GetDouble());
            Assert.IsTrue(record.GetProperty("$0x65be54f8").GetBoolean());
            var active = record.GetProperty("$0x05d6ce7c").EnumerateArray().Single(o => H(o.GetProperty("$key")) == H(record.GetProperty("$0x6a7e136d")));
            Assert.IsTrue(active.GetProperty("$0xfb5bb20d").EnumerateArray().Any(k => H(k.GetProperty("$0x65121749")) == H(wIds[vest])));
        }
    }

    [TestInitialize]
    public void Start()
    {
        string? input = Environment.GetEnvironmentVariable("SIXEDIT_REPLACEMENT_INPUT");
        if (string.IsNullOrWhiteSpace(input)) Assert.Inconclusive("Requires the authorised replacement example.");
        temp = Directory.CreateTempSubdirectory("SixEdit-edit-");
        donor = Path.Combine(temp.FullName, "save.dat");
        File.Copy(input, donor);
        app = Directory.CreateDirectory(Path.Combine(temp.FullName, "app")).FullName;
    }

    [TestCleanup]
    public void Finish()
    {
        if (temp is not null && temp.Name.StartsWith("SixEdit-edit-", StringComparison.Ordinal) &&
            temp.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temp.Delete(true);
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(12000L)]
    [DataRow(15000L)]
    public void EditedPackagesRetainEveryOtherJsonValueAndReopenWithVerifiedHeaders(long amount)
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        var edited = original.WithBalance(amount, default);
        Assert.AreEqual(original.Index, edited.Index);
        Assert.AreEqual(original.Summary with { Details = original.Summary.Details with { CheckingBalance = amount } }, edited.Summary);
        CollectionAssert.AreEqual(edited.Data, PcStoryPackage.Open(edited.Data, default).Data);
        CollectionAssert.AreEqual(edited.Data, edited.WithBalance(amount, default).Data);
        var before = Sections(PcStoryBody.Decode(original.Data, default));
        var after = Sections(PcStoryBody.Decode(edited.Data, default));
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), after.Keys.ToArray());
        var differences = new List<string>();
        foreach (var (key, bytes) in before)
        {
            if (key is not (0x0635cbd9 or 0x6296c122 or 0xd3f59a5e)) CollectionAssert.AreEqual(bytes, after[key]);
            else
            {
                using var a = JsonDocument.Parse(bytes);
                using var b = JsonDocument.Parse(after[key]);
                Compare(a.RootElement, b.RootElement, key.ToString("x8"), differences);
            }
        }
        Assert.IsTrue(differences.Any(p => p.StartsWith("d3f59a5e/", StringComparison.Ordinal)), "The spendable inventory must change.");
        Assert.IsTrue(differences.Count(p => p.StartsWith("0635cbd9/", StringComparison.Ordinal)) >= 2);
        Assert.IsTrue(differences.Where(p => p.StartsWith("d3f59a5e/", StringComparison.Ordinal)).All(p =>
            p.Contains("/$0xfc8f2620/$0xe3fead7a/", StringComparison.Ordinal)), "Only bank quantities may change in an existing inventory.");
        AssertInventoryAmount(after[0xd3f59a5e], amount);
        Assert.AreEqual(1, differences.Count(p => p.EndsWith("/$0x818f6f6d", StringComparison.Ordinal)));
        Assert.AreEqual(1, differences.Count(p => p.EndsWith("/$0xa662d8be", StringComparison.Ordinal)));
        using var aBank = JsonDocument.Parse(before[0x6296c122]);
        using var bBank = JsonDocument.Parse(after[0x6296c122]);
        var aRows = aBank.RootElement.GetProperty("$0x24d043f2").GetProperty("$0x6296c122").GetProperty("$0x45a134ec").GetProperty("$0x1e1e8a08");
        var bRows = bBank.RootElement.GetProperty("$0x24d043f2").GetProperty("$0x6296c122").GetProperty("$0x45a134ec").GetProperty("$0x1e1e8a08");
        int last = aRows.GetArrayLength() - 1;
        for (int i = 0; i < last; i++) Assert.AreEqual(aRows[i].GetRawText(), bRows[i].GetRawText());
        long beforeClosing = aRows[last].GetProperty("$0x818f6f6d").GetInt64();
        long beforeDelta = aRows[last].GetProperty("$0xa662d8be").GetInt64();
        Assert.AreEqual(beforeDelta + amount - beforeClosing, bRows[last].GetProperty("$0xa662d8be").GetInt64());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => original.WithBalance(-1, default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => original.WithBalance((long)int.MaxValue + 1, default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => original.WithBalance(original.CheckingMaximum(default) + 1, default));
    }

    [TestMethod]
    public void StandaloneReviewAndCancellationDoNotWriteAndCommitPreservesOriginalForRecovery()
    {
        byte[] original = File.ReadAllBytes(donor);
        Guid operation;
        using (var store = PortableStore.Open(app))
        {
            var review = store.ReviewEdit(donor, default);
            Assert.AreEqual(15000L, review.MaximumBalance);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
            Assert.IsFalse(Directory.Exists(Path.Combine(store.DataFolder, "backups")));
            Assert.ThrowsExactly<OperationCanceledException>(() => store.CommitEdit(review, 12000, new(true)));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => store.CommitEdit(review, -1, default));
            Assert.ThrowsExactly<InvalidOperationException>(() => store.CommitEdit(review, review.Current.Details.CheckingBalance!.Value, default));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(donor));
            store.CommitEdit(review, 12000, default);
            Assert.AreEqual(12000L, PcStoryPackage.Open(File.ReadAllBytes(donor), default).Summary.Details.CheckingBalance);
            string backup = Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Single();
            CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(backup, "0000.bin")));
            Assert.ThrowsExactly<IOException>(() => store.CommitEdit(review, 500, default));
            var folder = Directory.GetDirectories(Path.Combine(store.DataFolder, "operations")).Single();
            operation = Guid.ParseExact(Path.GetFileName(folder), "N");
            File.Delete(Path.Combine(folder, "effect-verified.json"));
        }
        using var reopened = PortableStore.Open(app);
        Assert.IsTrue(reopened.PendingOperations().Single().IsEdit);
        StringAssert.Contains(reopened.CheckEdit(operation, donor), "match the prepared output");
        Assert.AreEqual(0, reopened.PendingOperations().Count);
        reopened.CommitEdit(reopened.ReviewEdit(donor, default), 5, default);
        Assert.AreEqual(5L, PcStoryPackage.Open(File.ReadAllBytes(donor), default).Summary.Details.CheckingBalance);
    }

    [TestMethod]
    public void ChangedStandaloneInputIsRejectedAndProtectedStoreCopiesCannotBeEdited()
    {
        using var store = PortableStore.Open(app);
        var review = store.ReviewEdit(donor, default);
        var bytes = File.ReadAllBytes(donor);
        bytes[^1] ^= 1;
        File.WriteAllBytes(donor, bytes);
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(review, 777, default));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(donor));
        var path = Path.Combine(store.DataFolder, "internal-save.dat");
        File.Copy(donor, path);
        Assert.ThrowsExactly<InvalidDataException>(() => store.ReviewEdit(path, default));
    }

    [TestMethod]
    public void AStoryWithAnOrphanedCompanionCannotBeEditedAsAStandaloneFile()
    {
        var package = PcStoryPackage.Open(File.ReadAllBytes(donor), default);
        string revision = Directory.CreateDirectory(Path.Combine(temp.FullName, "broken", "SARC0000~01234589abcdef", "v1")).FullName;
        File.WriteAllBytes(Path.Combine(revision, "0"), package.Data);
        File.WriteAllBytes(Path.Combine(revision, "1"), package.Companion);
        using var store = PortableStore.Open(app);
        Assert.ThrowsExactly<InvalidDataException>(() => store.ReviewEdit(Path.Combine(revision, "0"), default));
        CollectionAssert.AreEqual(package.Data, File.ReadAllBytes(Path.Combine(revision, "0")));
        CollectionAssert.AreEqual(package.Companion, File.ReadAllBytes(Path.Combine(revision, "1")));
    }

    [TestMethod]
    public void ListAndPickerUseNewSlotGenerationsAndRejectStaleRevisions()
    {
        string? source = Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_FOLDER");
        if (string.IsNullOrWhiteSpace(source)) Assert.Inconclusive("Requires the authorised two-slot example.");
        string target = Path.Combine(temp.FullName, "profile");
        foreach (var path in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(target, Path.GetRelativePath(source, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }
        var originals = Directory.GetFiles(target, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Hash(File.ReadAllBytes(p)));
        using var store = PortableStore.Open(app);
        var reader = new PcSourceReader(store.DataFolder);
        var profile = reader.Discover(target, default).Single();
        var slot = profile.Slots[1];
        var review = store.ReviewEdit(profile, slot, default);
        var picked = store.ReviewEdit(review.InputPath, default);
        Assert.AreEqual(review.Current, picked.Current);
        Assert.AreEqual(review.InputHash, picked.InputHash);
        Assert.ThrowsExactly<InvalidDataException>(() => store.ReviewEdit(profile, profile.Slots[2], default));
        long editedAfter = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        store.CommitEdit(review, 12345, default);
        Assert.IsTrue(originals.All(p => Hash(File.ReadAllBytes(p.Key)) == p.Value));
        var fresh = reader.Discover(target, default).Single();
        Assert.AreEqual(profile.Slots[0].Fingerprint, fresh.Slots[0].Fingerprint);
        Assert.AreNotEqual(slot.Fingerprint, fresh.Slots[1].Fingerprint);
        var package = PcStoryPackage.Open(File.ReadAllBytes(Path.Combine(fresh.Slots[1].RevisionPaths.Single(), "0")), default);
        Assert.AreEqual(12345L, package.Summary.Details.CheckingBalance);
        Assert.IsTrue(package.Summary.Header.SavedAtUtc!.Value.ToUnixTimeSeconds() >= editedAfter);
        CollectionAssert.AreEqual(package.Companion, File.ReadAllBytes(Path.Combine(fresh.Slots[1].RevisionPaths.Single(), "1")));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(picked, 888, default));
        Assert.ThrowsExactly<InvalidDataException>(() => store.ReviewEdit(review.InputPath, default));
        var next = store.ReviewEdit(Path.Combine(fresh.Slots[1].RevisionPaths.Single(), "0"), default);
        store.CommitEdit(next, 0, default);
        fresh = reader.Discover(target, default).Single();
        Assert.AreEqual(0L, reader.ReadDetails(fresh.Slots[1], default).CheckingBalance);
        Assert.AreEqual(2, Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Length);
        var loadoutReview = store.ReviewEdit(profile: fresh, slot: fresh.Slots[1], token: default);
        var loadoutPreview = store.PreviewEdit(loadoutReview, new(MaxAmmo: true, MaxHealing: true), default);
        var priorFiles = Directory.GetFiles(target, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => Hash(File.ReadAllBytes(p)));
        store.CommitEdit(loadoutPreview, default);
        Assert.IsTrue(priorFiles.All(p => Hash(File.ReadAllBytes(p.Key)) == p.Value));
        fresh = reader.Discover(target, default).Single();
        var loadout = PcStoryPackage.Open(File.ReadAllBytes(Path.Combine(fresh.Slots[1].RevisionPaths.Single(), "0")), default);
        AssertLoadout(Sections(PcStoryBody.Decode(loadout.Data, default)), true, true);
        Assert.AreEqual(0L, loadout.Summary.Details.CheckingBalance);
        CollectionAssert.AreEqual(loadout.Companion, File.ReadAllBytes(Path.Combine(fresh.Slots[1].RevisionPaths.Single(), "1")));
        Assert.AreEqual(3, Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Length);
    }

    internal static Dictionary<uint, byte[]> Sections(byte[] data)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
        var result = new Dictionary<uint, byte[]>();
        for (int i = 0; i < count; i++)
        {
            int entry = 16 + 20 * i;
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry));
            int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 16));
            result.Add(tag, data.AsSpan(offset, size).ToArray());
        }
        return result;
    }

    private static void AssertInventoryAmount(byte[] section, long expected)
    {
        using var json = JsonDocument.Parse(section);
        var inventories = json.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0xd3f59a5e").GetProperty("$0x789bdd41");
        JsonElement Array(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e : e.GetProperty("$data");
        long actual = 0;
        foreach (var inventory in inventories.EnumerateArray().Take(2))
        {
            var main = inventory.GetProperty("$0xfc8f2620");
            var ids = Array(main.GetProperty("$0xbe8e255c"));
            var guids = Array(main.GetProperty("$0xb4bfeab1"));
            var parentIds = Array(inventory.GetProperty("$0xd558e4da"));
            var parentIndices = Array(main.GetProperty("$0xc5730137"));
            var quantities = Array(main.GetProperty("$0xe3fead7a"));
            var registered = Array(inventory.GetProperty("$0xabb1e011")).EnumerateArray().Select(e => e.GetInt64()).ToHashSet();
            for (int row = 0; row < ids.GetArrayLength(); row++)
            {
                if (ids[row].GetInt64() != 2084597891) continue;
                int p = parentIndices[row].GetInt32();
                if (p < 0 || p >= parentIds.GetArrayLength()) continue;
                var box = Enumerable.Range(0, ids.GetArrayLength()).SingleOrDefault(i => guids[i].GetRawText() == parentIds[p].GetRawText(), -1);
                if (box < 0) continue;
                int accountIndex = parentIndices[box].GetInt32();
                if (accountIndex < 0 || accountIndex >= parentIds.GetArrayLength()) continue;
                int account = Enumerable.Range(0, ids.GetArrayLength()).SingleOrDefault(i => guids[i].GetRawText() == parentIds[accountIndex].GetRawText(), -1);
                if (account < 0 || ids[account].GetInt64() != 869874572) continue;
                Assert.IsTrue(registered.Contains(((long)row << 4) | 1));
                actual += quantities[row].GetInt64();
            }
        }
        Assert.AreEqual(expected, actual, "Direct inventory quantity sum must equal the requested spendable balance.");
    }

    private static void Compare(JsonElement before, JsonElement after, string path, List<string> differences)
    {
        Assert.AreEqual(before.ValueKind, after.ValueKind, path);
        if (before.ValueKind == JsonValueKind.Object)
        {
            CollectionAssert.AreEqual(before.EnumerateObject().Select(p => p.Name).ToArray(), after.EnumerateObject().Select(p => p.Name).ToArray());
            foreach (var p in before.EnumerateObject()) Compare(p.Value, after.GetProperty(p.Name), path + "/" + p.Name, differences);
        }
        else if (before.ValueKind == JsonValueKind.Array)
        {
            Assert.AreEqual(before.GetArrayLength(), after.GetArrayLength());
            for (int i = 0; i < before.GetArrayLength(); i++) Compare(before[i], after[i], path + "/" + i, differences);
        }
        else if (before.GetRawText() != after.GetRawText()) differences.Add(path);
    }
}
