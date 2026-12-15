using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    internal static byte[] EditBalance(byte[] data, long balance, CancellationToken token)
    {
        if (balance is < 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(balance), "Enter a whole-dollar balance from 0 to 2,147,483,647.");
        if (!TryRead(data, token, out var details) || details.CheckingBalance is null)
            throw new InvalidDataException("This save's Buckme balance could not be verified for editing.");
        var inventoryPlan = Checking(data, balance, token);
        int Word(int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
        int count = Word(8) + Word(12);
        var entries = Enumerable.Range(0, count).Select(i => (Entry: 16 + i * 20,
            Tag: unchecked((uint)Word(16 + i * 20)), Offset: Word(28 + i * 20), Size: Word(32 + i * 20))).ToArray();
        if (new[] { Banking, Statistics, Inventory }.Any(tag => entries.Count(e => e.Tag == tag) != 1))
            throw new InvalidDataException("The save's bank, statistics or inventory section is missing or ambiguous.");
        var bank = entries.Single(e => e.Tag == Banking);
        var stats = entries.Single(e => e.Tag == Statistics);
        var inventory = entries.Single(e => e.Tag == Inventory);
        using var bankJson = JsonDocument.Parse(data.AsMemory(bank.Offset, bank.Size));
        var rows = ArrayField(Field(Field(Field(bankJson.RootElement, "$0x24d043f2"), "$0x6296c122"), "$0x45a134ec"), "$0x1e1e8a08");
        var last = rows[rows.GetArrayLength() - 1];
        string bankPath = "/$0x24d043f2/$0x6296c122/$0x45a134ec/$0x1e1e8a08";
        if (Field(Field(Field(Field(bankJson.RootElement, "$0x24d043f2"), "$0x6296c122"), "$0x45a134ec"), "$0x1e1e8a08").ValueKind == JsonValueKind.Object) bankPath += "/$data";
        bankPath += "/" + (rows.GetArrayLength() - 1).ToString(CultureInfo.InvariantCulture);
        var bankChanges = new Dictionary<string, long> { [bankPath + "/$0x818f6f6d"] = balance };
        // Keep the final transaction's delta consistent with its closing balance.
        if (Integer(Field(last, "$0xa662d8be")) is long amount && Integer(Field(last, "$0x818f6f6d")) is long closing)
            bankChanges[bankPath + "/$0xa662d8be"] = checked(amount + balance - closing);

        using var statsJson = JsonDocument.Parse(data.AsMemory(stats.Offset, stats.Size));
        var root = Field(Field(statsJson.RootElement, "$0x7a47cb05"), "$0x0635cbd9");
        var bases = ArrayField(root, "$0x50983a95").EnumerateArray().Select(Hash).ToArray();
        var qualifiers = ArrayField(root, "$0x592f1d24").EnumerateArray().Select(Hash).ToArray();
        var owners = ArrayField(root, "$0xe93457ea").EnumerateArray().Select(Hash).ToArray();
        var group = Field(root, "$0x97232209");
        var names = ArrayField(group, "$0x92f37a48");
        var quals = ArrayField(group, "$0x4d20ff5b");
        var who = ArrayField(group, "$0x46be9d78");
        var values = ArrayField(group, "$0x450ce2f0");
        string statPath = "/$0x7a47cb05/$0x0635cbd9/$0x97232209/$0x450ce2f0";
        if (Field(group, "$0x450ce2f0").ValueKind == JsonValueKind.Object) statPath += "/$data";
        var statChanges = new Dictionary<string, long>();
        uint MoneyHash(string name)
        {
            uint h = 0;
            foreach (byte b in Encoding.ASCII.GetBytes(name)) { h += b; h += h << 10; h ^= h >> 6; }
            h += h << 3; h ^= h >> 11; return h + (h << 15);
        }
        foreach (uint character in new[] { LuciaOwner, JasonOwner })
        {
            int[] Rows(uint name) => Enumerable.Range(0, values.GetArrayLength()).Where(i => Lookup(bases, names[i]) == name &&
                Lookup(qualifiers, quals[i]) == 0 && Lookup(owners, who[i]) == character).ToArray();
            var bankRows = Rows(BankBalance);
            var combinedRows = Rows(MoneyHash("moneyownednow"));
            if (bankRows.Length > 1 || combinedRows.Length > 1) throw new InvalidDataException("The balance statistics are ambiguous.");
            if (bankRows.Length == 0) continue;
            long oldBank = Integer(values[bankRows[0]]) ?? throw new InvalidDataException("Invalid bank statistic.");
            long mirroredBalance = checked(balance + inventoryPlan.Pending);
            statChanges[statPath + "/" + bankRows[0]] = mirroredBalance;
            if (combinedRows.Length == 1)
            {
                long combined = Integer(values[combinedRows[0]]) ?? throw new InvalidDataException("Invalid total-money statistic.");
                var pocketRows = Rows(MoneyHash("moneyownednowpocket"));
                var stashRows = Rows(MoneyHash("moneyownednowstash"));
                if (pocketRows.Length > 1 || stashRows.Length > 1) throw new InvalidDataException("The other money statistics are ambiguous.");
                if (pocketRows.Length == 1)
                {
                    long pocket = Integer(values[pocketRows[0]]) ?? throw new InvalidDataException("Invalid pocket statistic.");
                    long stash = stashRows.Length == 1 ? Integer(values[stashRows[0]]) ?? throw new InvalidDataException("Invalid stash statistic.") : 0;
                    if (pocket < 0 || stash < 0) throw new InvalidDataException("Other money statistics are negative.");
                    statChanges[statPath + "/" + combinedRows[0]] = checked(pocket + stash + mirroredBalance);
                }
                else
                {
                    // Earlier 6edit versions changed the bank mirror alone. Use
                    // the real inventory as the basis when that mirror is stale.
                    long basis = oldBank == 0 ? 0 : inventoryPlan.Balance + inventoryPlan.Pending;
                    if (combined < basis && combined >= oldBank) basis = oldBank;
                    if (combined < basis) throw new InvalidDataException("The total-money statistic cannot be reconciled.");
                    statChanges[statPath + "/" + combinedRows[0]] = checked(combined + mirroredBalance - basis);
                }
            }
        }
        if (statChanges.Count == 0) throw new InvalidDataException("The balance statistics are missing.");
        var replacements = new Dictionary<int, byte[]>
        {
            [bank.Entry] = PatchNumbers(data.AsSpan(bank.Offset, bank.Size), bankChanges, token),
            [stats.Entry] = PatchNumbers(data.AsSpan(stats.Offset, stats.Size), statChanges, token),
            [inventory.Entry] = PatchValues(data.AsSpan(inventory.Offset, inventory.Size), inventoryPlan.Changes, token)
        };
        using var output = new MemoryStream();
        int copied = 0;
        var offsets = new Dictionary<int, int>();
        foreach (var entry in entries.OrderBy(e => e.Offset))
        {
            output.Write(data.AsSpan(copied, entry.Offset - copied));
            offsets[entry.Entry] = checked((int)output.Position);
            output.Write(replacements.GetValueOrDefault(entry.Entry) ?? data.AsSpan(entry.Offset, entry.Size).ToArray());
            copied = entry.Offset + entry.Size;
        }
        output.Write(data.AsSpan(copied));
        var result = output.ToArray();
        foreach (var entry in entries)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(entry.Entry + 12), offsets[entry.Entry]);
            if (replacements.TryGetValue(entry.Entry, out var bytes))
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(entry.Entry + 16), bytes.Length);
        }
        if (Read(result, token) != (details with { CheckingBalance = balance }))
            throw new InvalidDataException("The edited save failed balance verification.");
        return result;
    }

    // Patch numeric tokens in place without reserialising unrelated JSON fields.
    private static byte[] PatchNumbers(ReadOnlySpan<byte> json, Dictionary<string, long> changes, CancellationToken token)
        => PatchValues(json, changes.ToDictionary(p => p.Key, p => Encoding.UTF8.GetBytes(p.Value.ToString(CultureInfo.InvariantCulture))), token);

    private static byte[] PatchValues(ReadOnlySpan<byte> json, Dictionary<string, byte[]> changes, CancellationToken token)
    {
        var edits = new List<(int Start, int End, byte[] Bytes)>();
        var reader = new Utf8JsonReader(json);
        reader.Read();
        Visit(ref reader, "", changes, edits, token);
        if (edits.Count != changes.Count || reader.Read()) throw new InvalidDataException("The balance fields are ambiguous.");
        using var output = new MemoryStream();
        int copied = 0;
        foreach (var edit in edits.OrderBy(e => e.Start))
        {
            output.Write(json[copied..edit.Start]);
            output.Write(edit.Bytes);
            copied = edit.End;
        }
        output.Write(json[copied..]);
        return output.ToArray();
    }

    private static void Visit(ref Utf8JsonReader reader, string path, Dictionary<string, byte[]> changes,
        List<(int Start, int End, byte[] Bytes)> edits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (changes.TryGetValue(path, out var value))
        {
            int start = checked((int)reader.TokenStartIndex);
            reader.Skip();
            edits.Add((start, checked((int)reader.BytesConsumed), value));
            return;
        }
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString()!;
                if (!names.Add(name)) throw new InvalidDataException("Duplicate fields prevent safe editing.");
                reader.Read();
                Visit(ref reader, path + "/" + name.Replace("~", "~0").Replace("/", "~1"), changes, edits, token);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartArray)
        {
            int index = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                Visit(ref reader, path + "/" + (index++).ToString(CultureInfo.InvariantCulture), changes, edits, token);
        }
    }
}
