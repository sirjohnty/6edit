using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class IllegalOperationTests
{
    private const uint Enterprise = 0xdee848ca, Discovery = 0x940e954d, Stats = 0x0635cbd9, Cooldowns = 0x749dffa7;
    private DirectoryInfo temporary = null!;
    [TestInitialize] public void Start() => temporary = Directory.CreateTempSubdirectory("SixEdit-operations-");
    [TestCleanup] public void Finish()
    {
        if (temporary.Name.StartsWith("SixEdit-operations-", StringComparison.Ordinal) &&
            temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\')) temporary.Delete(true);
    }
    private static string Source(string kind)
    {
        string variable = kind switch { "before" => "SIXEDIT_OPERATIONS_BEFORE", "after" => "SIXEDIT_OPERATIONS_AFTER", _ => "SIXEDIT_REPLACEMENT_INPUT" };
        string? path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive("Requires the authorised read-only discovery save pair or standard donor.");
        return path;
    }
    private static uint H(string name)
    {
        uint n = 0; foreach (byte b in System.Text.Encoding.UTF8.GetBytes(name)) { n += b; n += n << 10; n ^= n >> 6; }
        n += n << 3; n ^= n >> 11; return n + (n << 15);
    }
    private static uint Hash(JsonNode? node)
    {
        if (node is JsonObject obj) return Hash(obj["$data"]);
        if (node is JsonValue value && value.TryGetValue<string>(out string? text)) return Convert.ToUInt32(text[2..], 16);
        return unchecked((uint)long.Parse(node!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture));
    }
    private static JsonArray A(JsonNode node) => node is JsonArray a ? a : node["$data"] as JsonArray ?? new JsonArray();
    private static JsonObject Root(PcStoryPackage package, uint tag) => JsonNode.Parse(SaveEditingTests.Sections(PcStoryBody.Decode(package.Data, default))[tag])!["$0x7a47cb05"]![$"$0x{tag:x8}"]!.AsObject();
    private static Dictionary<uint, JsonObject> Records(JsonObject root, string list, string id) =>
        A(root[list]!).OfType<JsonObject>().ToDictionary(r => Hash(r[id]), r => r);
    private static Dictionary<(uint Base, uint Qualifier, uint Owner), JsonNode?> StatRows(JsonObject root)
    {
        var bases = A(root["$0x50983a95"]!); var quals = A(root["$0x592f1d24"]!); var owners = A(root["$0xe93457ea"]!);
        var result = new Dictionary<(uint, uint, uint), JsonNode?>();
        foreach (var property in root)
        {
            if (property.Value is not JsonObject g || !g.ContainsKey("$0x450ce2f0")) continue;
            var values = A(g["$0x450ce2f0"]!); var names = A(g["$0x92f37a48"]!); var q = A(g["$0x4d20ff5b"]!); var o = A(g["$0x46be9d78"]!);
            for (int i = 0; i < values.Count; i++) result[(Hash(bases[names[i]!.GetValue<int>()]), Hash(quals[q[i]!.GetValue<int>()]), Hash(owners[o[i]!.GetValue<int>()]))] = values[i];
        }
        return result;
    }
    private static uint[] OperationIds()
    {
        using var stream = typeof(PcStoryPackage).Assembly.GetManifestResourceStream("SixEdit.Adapters.Pc.IllegalOperations.json")!;
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.GetProperty("operations").EnumerateArray().Select(e => e.GetProperty("owner").GetString()!)
            .Select(n => n.StartsWith("0x", StringComparison.Ordinal) ? Convert.ToUInt32(n[2..], 16) : H(n)).ToArray();
    }
    internal static void AssertAllOperationsDiscovered(PcStoryPackage package)
    {
        var stats = StatRows(Root(package, Stats));
        foreach (uint id in OperationIds())
        {
            Assert.IsTrue(stats[(H("ganglocationdiscovered"), 0, id)]!.GetValue<bool>());
            Assert.IsFalse(stats[(H("ganglocationcleared"), 0, id)]!.GetValue<bool>());
        }
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("after")]
    [DataRow("donor")]
    public void EveryOperationIncludingClearedLocationsIsResetWithoutChangingPossessionsOrUnrelatedSections(string kind)
    {
        string input = Source(kind); byte[] bytes = File.ReadAllBytes(input);
        var original = PcStoryPackage.Open(bytes, default);
        var result = original.ApplyEdits(new(ResetIllegalOperations: true), default);
        Assert.AreEqual(original.Summary.Details, result.Package.Summary.Details);
        Assert.AreEqual(original.Summary.Header with { CompletionPercent = result.Package.Summary.Header.CompletionPercent }, result.Package.Summary.Header);
        Assert.IsTrue(result.Changes.Count > 0);
        Assert.IsTrue(result.Changes.Any(c => c.Name.Contains("experimental", StringComparison.Ordinal)));
        var before = SaveEditingTests.Sections(PcStoryBody.Decode(original.Data, default));
        var after = SaveEditingTests.Sections(PcStoryBody.Decode(result.Package.Data, default));
        foreach (var part in before) if (part.Key is not (Enterprise or Discovery or Stats or Cooldowns)) CollectionAssert.AreEqual(part.Value, after[part.Key], $"Unrelated section {part.Key:x8}");
        var oldStats = StatRows(Root(original, Stats)); var newStats = StatRows(Root(result.Package, Stats));
        CollectionAssert.AreEquivalent(oldStats.Keys.ToArray(), newStats.Keys.ToArray());
        var resetBases = new[] { "ganglocationdiscovered", "ganglocationcleared", "ganglocationsdiscovered", "ganglocationscleared", "successfulhits", "uniquehits", "uniqueitemsfound", "valuestolen" }.Select(H).Concat(new uint[] { 0x0e3a164e, 0x6112a557 }).ToHashSet();
        var targets = OperationIds().Append(H("compoundpttyillegalgoodsstore")).ToHashSet();
        if (kind is "before" or "after") Assert.IsTrue(oldStats.Any(r => targets.Contains(r.Key.Owner) && r.Key.Base == H("ganglocationcleared") && r.Value!.GetValue<bool>()), "Fixture must exercise already cleared locations.");
        foreach (var row in oldStats)
            if (!(resetBases.Contains(row.Key.Base) && (targets.Contains(row.Key.Owner) || row.Key.Owner == H("story000"))) &&
                !(row.Key.Base == H("totalprogressmade") && row.Key.Owner == H("story000") && (row.Key.Qualifier == 0 || row.Key.Qualifier == H("allgangs"))))
                Assert.IsTrue(JsonNode.DeepEquals(row.Value, newStats[row.Key]), $"Unrelated statistic {row.Key}");
        foreach (var row in newStats.Where(r => targets.Contains(r.Key.Owner)))
        {
            if (row.Key.Base == 0x0e3a164e || row.Key.Base == H("ganglocationcleared")) Assert.IsFalse(row.Value!.GetValue<bool>());
            if (row.Key.Base == 0x6112a557) Assert.AreEqual(0u, Hash(row.Value));
        }
        foreach (var row in newStats.Where(r => r.Key.Owner == H("story000") && r.Key.Base == H("ganglocationscleared")))
            Assert.AreEqual(0u, Hash(row.Value), "Gang and overall completion counters must be reset together.");
        Assert.AreEqual(0f, newStats[(H("totalprogressmade"), H("allgangs"), H("story000"))]!.GetValue<float>());
        Assert.AreEqual(newStats[(H("totalprogressmade"), 0, H("story000"))]!.GetValue<float>(), result.Package.Summary.Header.CompletionPercent);
        var ids = OperationIds(); var oldRecords = Records(Root(original, Enterprise), "$0xb411fa7e", "$0xe30a73b2");
        var newRecords = Records(Root(result.Package, Enterprise), "$0xb411fa7e", "$0xe30a73b2");
        var oldFlags = Records(Root(original, Discovery), "$0xe7c7e525", "$0xacec22be");
        var newFlags = Records(Root(result.Package, Discovery), "$0xe7c7e525", "$0xacec22be");
        foreach (uint id in ids)
        {
            Assert.IsTrue(newStats[(H("ganglocationdiscovered"), 0, id)]!.GetValue<bool>());
            Assert.IsFalse(newStats[(H("ganglocationcleared"), 0, id)]!.GetValue<bool>());
            Assert.AreEqual(0u, Hash(newFlags[id]["$0x56df0684"]) & 0xd80);
            var record = newRecords[id];
            Assert.AreNotEqual(0u, Hash(record["$0x943db143"]) & 0x10);
            Assert.AreEqual(0u, Hash(record["$0x943db143"]) & 0xf8c);
            Assert.IsTrue(record["$0x7b0409ef"]!.GetValue<bool>());
            foreach (string timer in new[] { "$0x975bce26", "$0x61616409", "$0x7145cc56" }) Assert.IsTrue(record[timer]!.GetValue<long>() is >= -1 and <= 1);
            if (oldRecords.TryGetValue(id, out var previous))
            {
                var oldTasks = A(previous["$0xd17401d0"]!); var tasks = A(record["$0xd17401d0"]!);
                Assert.AreEqual(oldTasks.Count, tasks.Count);
                for (int i = 0; i < tasks.Count; i++)
                {
                    Assert.AreEqual(Hash(oldTasks[i]!["$0xe30a73b2"]), Hash(tasks[i]!["$0xe30a73b2"]));
                    Assert.AreEqual(0u, Hash(tasks[i]!["$0x928c3ffd"]));
                    Assert.IsFalse(tasks[i]!["$0x249b7b4d"]!.GetValue<bool>());
                }
            }
            else
            {
                Assert.AreEqual(0, A(record["$0xd17401d0"]!).Count);
                Assert.AreEqual(0u, Hash(record["$0x03ba57ab"]));
                Assert.AreEqual(0u, Hash(record["$0x943db143"]) & 0x80);
            }
        }
        foreach (var record in oldRecords.Where(r => !ids.Contains(r.Key) && r.Key != H("compoundpttyillegalgoodsstore")))
            Assert.IsTrue(JsonNode.DeepEquals(record.Value, newRecords[record.Key]), "Unrelated enterprises must be retained.");
        var again = result.Package.ApplyEdits(new(ResetIllegalOperations: true), default);
        Assert.AreEqual(0, again.Changes.Count);
        CollectionAssert.AreEqual(result.Package.Data, again.Package.Data);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(input));
    }

    [TestMethod]
    public void ManateeDiscoveryIsEnabledAndItsCooldownExpiresWithoutCopyingNovasTasks()
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(Source("after")), default);
        var oldRecords = Records(Root(original, Enterprise), "$0xb411fa7e", "$0xe30a73b2");
        Assert.AreEqual(0x53eu, Hash(oldRecords[0x0043448f]["$0x943db143"]));
        var edited = original.ApplyEdits(new(ResetIllegalOperations: true), default).Package;
        var records = Records(Root(edited, Enterprise), "$0xb411fa7e", "$0xe30a73b2");
        Assert.AreEqual(0x32u, Hash(records[0x0043448f]["$0x943db143"]));
        Assert.AreEqual(0, A(records[0x0043448f]["$0xd17401d0"]!).Count);
        CollectionAssert.AreEqual(A(oldRecords[0x8e304ce4]["$0xd17401d0"]!).Select(t => Hash(t!["$0xe30a73b2"])).ToArray(),
            A(records[0x8e304ce4]["$0xd17401d0"]!).Select(t => Hash(t!["$0xe30a73b2"])).ToArray());
        var before = Root(original, Cooldowns)["$0xc7328abf"]!; var after = Root(edited, Cooldowns)["$0xc7328abf"]!;
        var names = A(before["$0x98874c72"]!); var oldTimes = A(before["$0x3fe7456c"]!); var newTimes = A(after["$0x3fe7456c"]!);
        Assert.IsTrue(JsonNode.DeepEquals(before["$0x98874c72"], after["$0x98874c72"]));
        var ids = OperationIds().ToHashSet();
        for (int i = 0; i < names.Count; i++)
        {
            if (Hash(names[i]) == 0x0043448f) Assert.AreEqual(1u, Hash(newTimes[i]));
            if (!ids.Contains(Hash(names[i]))) Assert.IsTrue(JsonNode.DeepEquals(oldTimes[i], newTimes[i]), "Other cooldowns, including police-related groups, must be retained.");
        }
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("after")]
    public void PreviewIsReadOnlyAndCommitIsBackedUpAndRechecked(string kind)
    {
        string input = Path.Combine(temporary.FullName, "save.dat"); File.Copy(Source(kind), input);
        byte[] before = File.ReadAllBytes(input);
        using var store = PortableStore.Open(Path.Combine(temporary.FullName, "app"));
        var preview = store.PreviewEdit(store.ReviewEdit(input, default), new(ResetIllegalOperations: true), default);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(input));
        Assert.ThrowsExactly<OperationCanceledException>(() => store.CommitEdit(preview, new(true)));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview with { Changes = [] }, default));
        store.CommitEdit(preview, default);
        var package = PcStoryPackage.Open(File.ReadAllBytes(input), default);
        Assert.IsTrue(StatRows(Root(package, Stats))[(H("ganglocationdiscovered"), 0, 0x0043448f)]!.GetValue<bool>());
        string backup = Directory.GetDirectories(Path.Combine(store.DataFolder, "backups")).Single();
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(backup, "0000.bin")));
        Assert.ThrowsExactly<IOException>(() => store.CommitEdit(preview, default));
    }

    [TestMethod]
    [DataRow("enterprise")]
    [DataRow("cooldown")]
    public void AmbiguousOrMalformedStateIsRejectedBeforeAnyWrite(string damage)
    {
        var original = PcStoryPackage.Open(File.ReadAllBytes(Source("after")), default);
        var invalid = SaveEditingTests.AlterSection(original, damage == "enterprise" ? Enterprise : Cooldowns, json =>
        {
            if (damage == "enterprise")
            {
                var rows = A(json["$0x7a47cb05"]!["$0xdee848ca"]!["$0xb411fa7e"]!); rows.Add(rows[0]!.DeepClone());
            }
            else A(json["$0x7a47cb05"]!["$0x749dffa7"]!["$0xc7328abf"]!["$0x3fe7456c"]!).RemoveAt(0);
        });
        string input = Path.Combine(temporary.FullName, "save.dat"); File.WriteAllBytes(input, invalid.Data);
        using var store = PortableStore.Open(Path.Combine(temporary.FullName, "app"));
        Assert.ThrowsExactly<InvalidDataException>(() => store.PreviewEdit(store.ReviewEdit(input, default), new(ResetIllegalOperations: true), default));
        CollectionAssert.AreEqual(invalid.Data, File.ReadAllBytes(input));
        Assert.IsFalse(Directory.Exists(Path.Combine(store.DataFolder, "backups")));
    }
}
