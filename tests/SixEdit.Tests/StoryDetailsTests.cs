using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Core;

namespace SixEdit.Tests;

[TestClass]
public class StoryDetailsTests
{
    private const uint CharacterTag = 0x22a87829, StatsTag = 0x0635cbd9, BankTag = 0x6296c122;
    private const string Profiles = """
        {"$0xdad204f6":[
          {"$0xacec22be":{"$data":"0x257e5bac"},"$0x177caa16":4,"$0x5a5b3473":0},
          {"$0xacec22be":{"$data":"0x2fe5af54"},"$0x177caa16":-80,"$0x5a5b3473":3}],
         "$0x650b110b":2,"$0xab1347a3":70,"$0xa166f47a":false}
        """;
    private const string Stats = """
        {"$0x50983a95":[4178623527,4243813399],"$0xe93457ea":[624234076,1532948478],"$0x592f1d24":[0],
         "$0x97232209":{"$0x92f37a48":{"$data":[0,1]},"$0x4d20ff5b":[0,0],"$0x46be9d78":[0,1],"$0x450ce2f0":[0,61042]}}
        """;
    private const string Bank = """
        {"$0x45a134ec":{"$0x1e1e8a08":[{"$0x6d0bd92f":3221225475,"$0x818f6f6d":0}]}}
        """;
    private const uint InventoryTag = 0xd3f59a5e;
    private const string Checking = """
        {"$0x789bdd41":[{"$0xfc8f2620":{
          "$0xb4bfeab1":[1,2,3],"$0xc5730137":[-1,0,1],
          "$0xbe8e255c":[869874572,642088078,2084597891],"$0x12ae4287":[3359303526,1490883802,6837455],
          "$0xe3fead7a":[1,1,0],"$0x63b44f39":[false,false,false]},
          "$0xd558e4da":[1,2],"$0xabb1e011":[1,17,33]},
          {"$0xfc8f2620":{"$0xbe8e255c":[]}}]}
        """;

    private static byte[] Container(params (uint Tag, string Body)[] parts)
    {
        var blocks = parts.Select(p => Encoding.UTF8.GetBytes(
            "{\"" + (p.Tag == BankTag ? "$0x24d043f2" : "$0x7a47cb05") + "\":{\"$0x" +
            p.Tag.ToString("x8") + "\":" + p.Body + "}}")).ToArray();
        int offset = 16 + 20 * parts.Length;
        var data = new byte[offset + blocks.Sum(b => b.Length)];
        void Put(int index, uint word) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(index), word);
        "JSAV"u8.CopyTo(data);
        Put(4, 3);
        Put(8, (uint)parts.Count(p => p.Tag != BankTag));
        Put(12, (uint)parts.Count(p => p.Tag == BankTag));
        for (int i = 0; i < parts.Length; i++)
        {
            int entry = 16 + 20 * i;
            Put(entry, parts[i].Tag);
            Put(entry + 12, (uint)offset);
            Put(entry + 16, (uint)blocks[i].Length);
            blocks[i].CopyTo(data, offset);
            offset += blocks[i].Length;
        }
        return data;
    }

    [TestMethod]
    public void ResolvesCharacterIdentityAndSharedAccountIncludingZero()
    {
        var result = StorySections.Read(Container((CharacterTag, Profiles), (StatsTag, Stats), (BankTag, Bank)), default);
        Assert.AreEqual("Professional", result.Jason?.Label);
        Assert.AreEqual("Irredeemable", result.Lucia?.Label);
        Assert.AreEqual("Crazy in Love (3/4)", result.RelationshipStatus);
        Assert.AreEqual(61042L, result.PlaytimeMilliseconds);
        Assert.AreEqual(0L, result.CheckingBalance);
    }

    [TestMethod]
    public void PartialOrConflictingRecordsOnlySuppressTheirDependentValues()
    {
        var result = StorySections.Read(Container((CharacterTag, "{"), (StatsTag, Stats),
            (BankTag, Bank.Replace("818f6f6d\":0", "818f6f6d\":700"))), default);
        Assert.IsNull(result.CheckingBalance);
        Assert.IsNull(result.Jason);
        Assert.AreEqual(61042L, result.PlaytimeMilliseconds);
        result = StorySections.Read(Container((CharacterTag, Profiles.Replace("257e5bac", "2fe5af54")),
            (StatsTag, Stats), (StatsTag, Stats)), default);
        Assert.IsNull(result.Lucia);
        Assert.IsNull(result.PlaytimeMilliseconds);
        Assert.AreEqual(2, result.RelationshipLevel);
        Assert.AreEqual("Violent", new CriminalProfile(-61, 0).Label);
        result = StorySections.Read(Container((CharacterTag, Profiles.Replace("false", "true"))), default);
        Assert.IsNull(result.RelationshipStatus);
    }

    [TestMethod]
    [DataRow(10d, 0, "Professional")]
    [DataRow(-0.15, 0, "Professional")]
    [DataRow(-6.9, 0, "Professional")]
    [DataRow(-10.99, 1, "Professional")]
    [DataRow(-11d, 0, "Hardened")]
    [DataRow(-40.99, 2, "Hardened")]
    [DataRow(-41d, 0, "Violent")]
    [DataRow(-70.99, 1, "Violent")]
    [DataRow(-71d, 0, "Psycho")]
    [DataRow(-100d, 2, "Psycho")]
    [DataRow(10d, 3, "Irredeemable")]
    public void CharacterLabelsFollowScoreBandsUnlessPermanent(double score, int state, string label)
    {
        var block = Profiles.Replace("0x177caa16\":4", "0x177caa16\":" + score.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("0x5a5b3473\":0", "0x5a5b3473\":" + state);
        var details = StorySections.Read(Container((CharacterTag, block)), default);
        Assert.AreEqual(label, details.Jason?.Label);
        Assert.AreEqual("Irredeemable", details.Lucia?.Label);
    }

    [TestMethod]
    [DataRow(0, "Running on Empty (1/4)")]
    [DataRow(1, "Partners in Crime (2/4)")]
    [DataRow(2, "Crazy in Love (3/4)")]
    [DataRow(3, "Hot Together (4/4)")]
    [DataRow(4, "Score 95/100")]
    public void SavedRelationshipGradeControlsTheDisplayedLabel(int grade, string expected)
    {
        var block = Profiles.Replace("650b110b\":2", "650b110b\":" + grade).Replace("ab1347a3\":70", "ab1347a3\":95");
        Assert.AreEqual(expected, StorySections.Read(Container((CharacterTag, block)), default).RelationshipStatus);
    }

    [TestMethod]
    public void InvalidCharacterScoreDoesNotHideTheOtherCharacter()
    {
        var details = StorySections.Read(Container((CharacterTag, Profiles.Replace("0x177caa16\":4", "0x177caa16\":11"))), default);
        Assert.IsNull(details.Jason);
        Assert.AreEqual("Irredeemable", details.Lucia?.Label);
    }

    [TestMethod]
    public void RejectsOutOfBoundsAndOverlappingSections()
    {
        var data = Container((CharacterTag, Profiles), (StatsTag, Stats));
        data.AsSpan(28, 4).CopyTo(data.AsSpan(48));
        Assert.AreEqual(new StoryDetails(), StorySections.Read(data, default));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), uint.MaxValue);
        Assert.AreEqual(new StoryDetails(), StorySections.Read(data, default));
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(1L)]
    [DataRow(15000L)]
    public void BalanceEditingPreservesOtherSectionsAndHandlesChangingNumberLengths(long balance)
    {
        var input = Container((CharacterTag, Profiles), (StatsTag, Stats), (InventoryTag, Checking), (BankTag, Bank));
        var before = StorySections.Read(input, default);
        var output = StorySections.EditBalance(input, balance, default);
        Assert.AreEqual(before with { CheckingBalance = balance }, StorySections.Read(output, default));
        int offset = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(28));
        int size = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(32));
        CollectionAssert.AreEqual(input.AsSpan(offset, size).ToArray(), output.AsSpan(offset, size).ToArray());
        var restored = StorySections.EditBalance(output, 0, default);
        CollectionAssert.AreEqual(input, restored);
    }

    [TestMethod]
    public void BalanceEditingRejectsUnknownConflictingAndOutOfRangeRecords()
    {
        var input = Container((StatsTag, Stats), (BankTag, Bank));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => StorySections.EditBalance(input, -1, default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => StorySections.EditBalance(input, (long)int.MaxValue + 1, default));
        Assert.ThrowsExactly<InvalidDataException>(() => StorySections.EditBalance(Container((StatsTag, Stats)), 100, default));
        Assert.ThrowsExactly<InvalidDataException>(() => StorySections.EditBalance(Container((StatsTag, Stats),
            (BankTag, Bank.Replace("818f6f6d\":0", "818f6f6d\":700"))), 100, default));
        Assert.ThrowsExactly<OperationCanceledException>(() => StorySections.EditBalance(input, 100, new(true)));
    }

    [TestMethod]
    public void SpendableInventoryOverridesMirrorsAndRepairsAnEarlierLedgerOnlyEdit()
    {
        var data = Container((StatsTag, Stats.Replace("[0,61042]", "[700,61042]")), (InventoryTag, Checking),
            (BankTag, Bank.Replace("818f6f6d\":0", "818f6f6d\":700")));
        Assert.AreEqual(0L, StorySections.Read(data, default).CheckingBalance);
        Assert.AreEqual(15000L, StorySections.Checking(data, null, default).Maximum);
        var edited = StorySections.EditBalance(data, 900, default);
        Assert.AreEqual(900L, StorySections.Checking(edited, null, default).Balance);
        Assert.AreEqual(900L, StorySections.Read(edited, default).CheckingBalance);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => StorySections.EditBalance(data, 15001, default));
    }

    [TestMethod]
    public void EmptyBankContainerGetsRegisteredMoneyRowWithoutChangingOtherInventoryEntries()
    {
        var empty = Checking.Replace("[1,2,3]", "[1,2]").Replace("[-1,0,1]", "[-1,0]")
            .Replace("[869874572,642088078,2084597891]", "[869874572,642088078]")
            .Replace("[3359303526,1490883802,6837455]", "[3359303526,1490883802]")
            .Replace("[1,1,0]", "[1,1]").Replace("[false,false,false]", "[false,false]")
            .Replace("[1,2],\"$0xabb1e011\":[1,17,33]", "[1],\"$0xabb1e011\":[1,17]");
        var data = Container((StatsTag, Stats), (InventoryTag, empty), (BankTag, Bank));
        var result = StorySections.EditBalance(data, 500, default);
        Assert.AreEqual(500L, StorySections.Checking(result, null, default).Balance);
        // Reopening validates parent linkage, column lengths and Items registration.
        Assert.AreEqual(15000L, StorySections.Checking(result, null, default).Maximum);
        Assert.AreEqual(0L, StorySections.Checking(StorySections.EditBalance(result, 0, default), null, default).Balance);
    }

    [TestMethod]
    public void UnregisteredMoneyOrUnsupportedContainersCannotBeEdited()
    {
        foreach (string invalid in new[] { Checking.Replace("[1,17,33]", "[1,17]"), Checking.Replace("642088078", "12345") })
        {
            var data = Container((StatsTag, Stats), (InventoryTag, invalid), (BankTag, Bank));
            Assert.IsNull(StorySections.Read(data, default).CheckingBalance);
            Assert.ThrowsExactly<InvalidDataException>(() => StorySections.EditBalance(data, 100, default));
        }
    }

    [TestMethod]
    public void HigherTierFillsFirstContainerAndRegistersMoneyUnderAnEmptySecondContainer()
    {
        var higher = Checking.Replace("[1,2,3]", "[1,2,3,4]").Replace("[-1,0,1]", "[-1,0,1,0]")
            .Replace("[869874572,642088078,2084597891]", "[869874572,642088078,2084597891,864635288]")
            .Replace("[3359303526,1490883802,6837455]", "[3359303526,1490883802,6837455,1490883802]")
            .Replace("[1,1,0]", "[1,1,0,1]").Replace("[false,false,false]", "[false,false,false,false]")
            .Replace("[1,17,33]", "[1,17,33,49]");
        var data = Container((StatsTag, Stats), (InventoryTag, higher), (BankTag, Bank));
        Assert.AreEqual(100000L, StorySections.Checking(data, null, default).Maximum);
        var result = StorySections.EditBalance(data, 16000, default);
        Assert.AreEqual(16000L, StorySections.Checking(result, null, default).Balance);
        int entry = 36; // second code section is the inventory.
        int offset = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(entry + 12));
        int length = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(entry + 16));
        using var json = System.Text.Json.JsonDocument.Parse(result.AsMemory(offset, length));
        var inv = json.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0xd3f59a5e").GetProperty("$0x789bdd41")[0];
        var main = inv.GetProperty("$0xfc8f2620");
        var qty = main.GetProperty("$0xe3fead7a");
        Assert.AreEqual(5, qty.GetArrayLength());
        Assert.AreEqual(15000L, qty[2].GetInt64());
        Assert.AreEqual(1000L, qty[4].GetInt64());
        Assert.AreEqual(4L, inv.GetProperty("$0xd558e4da")[2].GetInt64());
        Assert.AreEqual(2L, main.GetProperty("$0xc5730137")[4].GetInt64());
        Assert.AreEqual(65L, inv.GetProperty("$0xabb1e011")[4].GetInt64());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => StorySections.EditBalance(data, 100001, default));
    }

    [TestMethod]
    public void BothCharactersBankAndCombinedMirrorsAreRepairedFromInventory()
    {
        const string stats = """
            {"$0x50983a95":[4178623527,4207245712],"$0xe93457ea":[624234076,3009629061],"$0x592f1d24":[0],
            "$0x97232209":{"$0x92f37a48":[0,1,0,1],"$0x4d20ff5b":[0,0,0,0],
            "$0x46be9d78":[0,0,1,1],"$0x450ce2f0":[700,40,0,10]}}
            """;
        var data = Container((StatsTag, stats), (InventoryTag, Checking),
            (BankTag, Bank.Replace("818f6f6d\":0", "818f6f6d\":700")));
        var edited = StorySections.EditBalance(data, 900, default);
        int offset = BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(28));
        int size = BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(32));
        using var json = System.Text.Json.JsonDocument.Parse(edited.AsMemory(offset, size));
        var values = json.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x0635cbd9").GetProperty("$0x97232209").GetProperty("$0x450ce2f0");
        CollectionAssert.AreEqual(new long[] { 900, 940, 900, 910 }, values.EnumerateArray().Select(e => e.GetInt64()).ToArray());
    }

    [TestMethod]
    public void PendingBankMoneyStaysUntouchedWhenCheckingChanges()
    {
        var pending = Checking.Replace("[1,2,3]", "[1,2,3,4,5]").Replace("[-1,0,1]", "[-1,0,1,-1,2]")
            .Replace("[869874572,642088078,2084597891]", "[869874572,642088078,2084597891,1913985731,2084597891]")
            .Replace("[3359303526,1490883802,6837455]", "[3359303526,1490883802,6837455,3359303526,3461647605]")
            .Replace("[1,1,0]", "[1,1,0,1,500]").Replace("[false,false,false]", "[false,false,false,false,false]")
            .Replace("[1,2],\"$0xabb1e011\":[1,17,33]", "[1,2,4],\"$0xabb1e011\":[1,17,33,49,65]");
        var data = Container((StatsTag, Stats), (InventoryTag, pending), (BankTag, Bank));
        Assert.AreEqual(500L, StorySections.Checking(data, null, default).Pending);
        var edited = StorySections.EditBalance(data, 900, default);
        Assert.AreEqual(500L, StorySections.Checking(edited, null, default).Pending);
        Assert.AreEqual(900L, StorySections.Checking(edited, null, default).Balance);
        int offset = BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(28));
        int size = BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(32));
        using var json = System.Text.Json.JsonDocument.Parse(edited.AsMemory(offset, size));
        var values = json.RootElement.GetProperty("$0x7a47cb05").GetProperty("$0x0635cbd9").GetProperty("$0x97232209").GetProperty("$0x450ce2f0");
        Assert.AreEqual(1400L, values[0].GetInt64());
    }

    [TestMethod]
    public void Lz4AcceptsOverlappingMatchAndRejectsBadLengthsAndOffsets()
    {
        var result = new byte[12];
        Assert.IsTrue(PcStoryBody.Expand([0x12, 65, 1, 0, 0x50, 66, 67, 68, 69, 70], result, default));
        Assert.AreEqual("AAAAAAABCDEF", Encoding.ASCII.GetString(result));
        Assert.IsFalse(PcStoryBody.Expand([0x10, 65, 0, 0], result, default));
        Assert.IsFalse(PcStoryBody.Expand([0xf0, 255], result, default));
        Assert.IsFalse(PcStoryBody.Expand([0x10, 65], result, default));
    }
}
