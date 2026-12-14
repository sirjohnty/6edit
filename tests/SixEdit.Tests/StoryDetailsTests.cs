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
