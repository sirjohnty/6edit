using System.Buffers.Binary;
using System.Text.Json;
using SixEdit.Core;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    private const uint Characters = 0x22a87829, Statistics = 0x0635cbd9, Banking = 0x6296c122;
    private const uint TotalOwner = 1532948478, LuciaOwner = 3009629061, JasonOwner = 624234076;
    private const uint PlayingTime = 0xfcf37417, BankBalance = 0xf910bc27;

    internal static StoryDetails Read(byte[] data, CancellationToken token)
        => TryRead(data, token, out var details) ? details : new();

    internal static bool TryRead(byte[] data, CancellationToken token, out StoryDetails result)
    {
        result = new();
        uint Word(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        if (data.Length < 16 || !data.AsSpan(0, 4).SequenceEqual("JSAV"u8) || Word(4) != 3) return false;
        uint code = Word(8), script = Word(12);
        if (code > 1024 || script > 1024 || code + script == 0) return false;
        int count = (int)(code + script), tableEnd = 16 + 20 * count;
        if (tableEnd > data.Length) return false;
        var sections = new Dictionary<uint, (int Offset, int Size)>();
        var ranges = new List<(int Start, int End)>();
        for (int i = 0; i < count; i++)
        {
            int entry = 16 + 20 * i;
            uint tag = Word(entry), offset = Word(entry + 12), size = Word(entry + 16);
            if (offset < tableEnd || offset > data.Length || size > data.Length - offset) return false;
            if (size > 0) ranges.Add(((int)offset, (int)(offset + size)));
            if ((i < code && tag is Characters or Statistics or Inventory) || (i >= code && tag == Banking))
                if (!sections.TryAdd(tag, ((int)offset, (int)size))) sections[tag] = default;
        }
        ranges.Sort();
        for (int i = 1; i < ranges.Count; i++)
            if (ranges[i].Start < ranges[i - 1].End) return false;

        var details = new StoryDetails();
        var stats = new Dictionary<(uint Name, uint Owner), long?>();
        long? ledgerBalance = null;
        uint? ledgerOwner = null;
        long? inventoryBalance = null;
        foreach (var (tag, section) in sections)
        {
            token.ThrowIfCancellationRequested();
            if (section.Size == 0) continue;
            try
            {
                using var json = JsonDocument.Parse(data.AsMemory(section.Offset, section.Size));
                var wrapper = Field(json.RootElement, tag == Banking ? "$0x24d043f2" : "$0x7a47cb05");
                var root = Field(wrapper, $"$0x{tag:x8}");
                if (tag == Characters) details = ReadCharacters(root);
                if (tag == Statistics) stats = ReadStats(root, token);
                if (tag == Inventory) inventoryBalance = PlanChecking(root, null, token).Balance;
                if (tag == Banking)
                {
                    var transactions = ArrayField(Field(root, "$0x45a134ec"), "$0x1e1e8a08");
                    if (transactions.ValueKind != JsonValueKind.Array || transactions.GetArrayLength() == 0) continue;
                    var last = transactions[transactions.GetArrayLength() - 1];
                    ledgerBalance = Integer(Field(last, "$0x818f6f6d"));
                    ledgerOwner = Hash(Field(last, "$0x6d0bd92f")) switch
                    {
                        0xc0000002 => LuciaOwner, 0xc0000003 => JasonOwner, _ => null
                    };
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or OverflowException)
            { /* An unreadable section leaves only its dependent fields unavailable. */ }
        }
        long? ms = stats.GetValueOrDefault((PlayingTime, TotalOwner));
        result = details with
        {
            PlaytimeMilliseconds = ms >= 0 ? ms : null,
            CheckingBalance = sections.ContainsKey(Inventory) ? inventoryBalance : ledgerOwner is uint owner && stats.GetValueOrDefault((BankBalance, owner)) == ledgerBalance
                ? ledgerBalance : null
        };
        return true;
    }

    private static StoryDetails ReadCharacters(JsonElement root)
    {
        var profiles = new Dictionary<string, CriminalProfile?>(StringComparer.OrdinalIgnoreCase);
        var characters = ArrayField(root, "$0xdad204f6");
        if (characters.ValueKind == JsonValueKind.Array && characters.GetArrayLength() <= 128)
        {
            foreach (var row in characters.EnumerateArray())
            {
                var id = Field(Field(row, "$0xacec22be"), "$data");
                if (id.ValueKind != JsonValueKind.String || id.GetString() is not string key) continue;
                var score = Field(row, "$0x177caa16");
                long? breaks = Integer(Field(row, "$0x5a5b3473"));
                CriminalProfile? value = score.ValueKind == JsonValueKind.Number && score.TryGetDouble(out var n) &&
                    n is >= -100 and <= 10 && breaks is >= 0 and <= 3 ? new(n, (int)breaks.Value) : null;
                if (!profiles.TryAdd(key, value)) profiles[key] = null;
            }
        }
        var level = Integer(Field(root, "$0x650b110b"));
        var relationship = Integer(Field(root, "$0xab1347a3"));
        bool active = Field(root, "$0xa166f47a").ValueKind == JsonValueKind.False;
        return new(Jason: profiles.GetValueOrDefault("0x257e5bac"), Lucia: profiles.GetValueOrDefault("0x2fe5af54"),
            RelationshipLevel: active && level is >= 0 and <= 3 ? (int)level.Value : null,
            RelationshipScore: active && relationship is >= 0 and <= 100 ? (int)relationship.Value : null);
    }

    private static Dictionary<(uint, uint), long?> ReadStats(JsonElement root, CancellationToken token)
    {
        var result = new Dictionary<(uint, uint), long?>();
        var bases = ArrayField(root, "$0x50983a95");
        var qualifiers = ArrayField(root, "$0x592f1d24");
        var owners = ArrayField(root, "$0xe93457ea");
        var group = Field(root, "$0x97232209");
        var names = ArrayField(group, "$0x92f37a48");
        var quals = ArrayField(group, "$0x4d20ff5b");
        var who = ArrayField(group, "$0x46be9d78");
        var values = ArrayField(group, "$0x450ce2f0");
        if (new[] { bases, qualifiers, owners, names, quals, who, values }.Any(a =>
            a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > 100_000))
            return result;
        int count = values.GetArrayLength();
        if (names.GetArrayLength() != count || quals.GetArrayLength() != count ||
            who.GetArrayLength() != count) return result;
        var baseHashes = bases.EnumerateArray().Select(Hash).ToArray();
        var qualifierHashes = qualifiers.EnumerateArray().Select(Hash).ToArray();
        var ownerHashes = owners.EnumerateArray().Select(Hash).ToArray();
        var nameColumn = names.EnumerateArray();
        var qualifierColumn = quals.EnumerateArray();
        var ownerColumn = who.EnumerateArray();
        var valueColumn = values.EnumerateArray();
        for (int i = 0; i < count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            nameColumn.MoveNext();
            qualifierColumn.MoveNext();
            ownerColumn.MoveNext();
            valueColumn.MoveNext();
            var name = Lookup(baseHashes, nameColumn.Current);
            if (name is not (PlayingTime or BankBalance) || Lookup(qualifierHashes, qualifierColumn.Current) != 0) continue;
            var owner = Lookup(ownerHashes, ownerColumn.Current);
            if (owner is not (TotalOwner or LuciaOwner or JasonOwner)) continue;
            var key = (name.Value, owner.Value);
            if (!result.TryAdd(key, Integer(valueColumn.Current))) result[key] = null;
        }
        return result;
    }

    private static uint? Lookup(uint?[] table, JsonElement index) =>
        Integer(index) is long i && i >= 0 && i < table.Length ? table[(int)i] : null;

    private static uint? Hash(JsonElement value) =>
        Integer(value) is long n && n is >= int.MinValue and <= uint.MaxValue ? unchecked((uint)n) : null;

    private static long? Integer(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) ? n : null;

    private static JsonElement ArrayField(JsonElement parent, string name)
    {
        var value = Field(parent, name);
        return value.ValueKind == JsonValueKind.Object ? Field(value, "$data") : value;
    }

    private static JsonElement Field(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object) return default;
        JsonElement found = default;
        foreach (var p in parent.EnumerateObject())
        {
            if (!p.NameEquals(name)) continue;
            if (found.ValueKind != JsonValueKind.Undefined) return default;
            found = p.Value;
        }
        return found;
    }
}
