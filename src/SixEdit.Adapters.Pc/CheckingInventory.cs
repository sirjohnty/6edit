using System.Globalization;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    private const uint Inventory = 0xd3f59a5e;
    private static readonly (uint Item, uint Slot, long Limit)[] CheckingBoxes =
    [ (0x26457c8e, 0x006854cf, 15000), (0x33894998, 0x81cc2559, 85000),
      (0x00fc0216, 0x9e5f7b71, 400000), (0xdb44180c, 0x33aff5cf, 1500000) ];

    internal sealed record CheckingPlan(long Balance, long Maximum, Dictionary<string, byte[]> Changes, long Pending = 0);

    internal static CheckingPlan Checking(byte[] data, long? requested, CancellationToken token)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var matches = Enumerable.Range(0, count).Select(i => 16 + 20 * i).Where(e =>
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(e)) == Inventory).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("This save has no unique bank inventory section.");
        int entry = matches[0];
        int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
        int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 16));
        using var json = JsonDocument.Parse(data.AsMemory(offset, size));
        return PlanChecking(Field(Field(json.RootElement, "$0x7a47cb05"), "$0xd3f59a5e"), requested, token);
    }

    internal static CheckingPlan PlanChecking(JsonElement root, long? requested, CancellationToken token)
    {
        uint NameHash(string name)
        {
            uint h = 0;
            foreach (byte b in Encoding.ASCII.GetBytes(name)) { h += b; h += h << 10; h ^= h >> 6; }
            h += h << 3; h ^= h >> 11; return h + (h << 15);
        }
        const string prefix = "/$0x7a47cb05/$0xd3f59a5e/$0x789bdd41";
        var inventories = ArrayField(root, "$0x789bdd41");
        if (inventories.ValueKind != JsonValueKind.Array || inventories.GetArrayLength() < 2)
            throw new InvalidDataException("The player inventories are unavailable.");
        var candidates = new List<(int Inventory, int Row)>();
        for (int n = 0; n < 2; n++)
        {
            var ids = ArrayField(Field(inventories[n], "$0xfc8f2620"), "$0xbe8e255c");
            if (ids.ValueKind != JsonValueKind.Array) throw new InvalidDataException("The inventory item table is unavailable.");
            for (int i = 0; i < ids.GetArrayLength(); i++)
                if (Hash(ids[i]) == NameHash("bank_checking")) candidates.Add((n, i));
        }
        if (candidates.Count != 1) throw new InvalidDataException("A single shared Buckme account could not be identified.");
        var (inventory, account) = candidates[0];
        var inv = inventories[inventory];
        var main = Field(inv, "$0xfc8f2620");
        string invPath = prefix + (Field(root, "$0x789bdd41").ValueKind == JsonValueKind.Object ? "/$data" : "") + "/" + inventory;
        string[] columns = ["$0xb4bfeab1", "$0xc5730137", "$0xbe8e255c", "$0x12ae4287", "$0xe3fead7a", "$0x63b44f39"];
        var arrays = columns.ToDictionary(k => k, k => ArrayField(main, k));
        int count = arrays[columns[0]].GetArrayLength();
        if (count > 100_000 || arrays.Values.Any(a => a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != count))
            throw new InvalidDataException("The inventory columns are inconsistent.");
        static ulong GuidValue(JsonElement e) => e.TryGetInt64(out long n) ? unchecked((ulong)n) : e.GetUInt64();
        var guids = arrays[columns[0]].EnumerateArray().Select(GuidValue).ToArray();
        if (guids.Distinct().Count() != count) throw new InvalidDataException("Inventory identifiers are ambiguous.");
        var parents = ArrayField(inv, "$0xd558e4da").EnumerateArray().Select(GuidValue).ToList();
        if (parents.Distinct().Count() != parents.Count) throw new InvalidDataException("Inventory parent identifiers are ambiguous.");
        var registered = ArrayField(inv, "$0xabb1e011").EnumerateArray().Select(e => e.GetInt64()).ToHashSet();
        var idsColumn = arrays[columns[2]];
        var slots = arrays[columns[3]];
        var quantities = arrays[columns[4]];
        void Registered(int row) { if (!registered.Contains(((long)row << 4) | 1)) throw new InvalidDataException("The bank has an unregistered inventory row."); }
        IEnumerable<int> Children(int row) => Enumerable.Range(0, count).Where(i => i != row &&
            Integer(arrays[columns[1]][i]) is long p && p >= 0 && p < parents.Count && parents[(int)p] == guids[row]);
        Registered(account);
        if (Hash(slots[account]) != NameHash("slotid_banks")) throw new InvalidDataException("The bank account has an unknown slot.");
        var boxes = new List<(int Row, int? Money, uint Slot, long Limit)>();
        foreach (int row in Children(account))
        {
            token.ThrowIfCancellationRequested();
            Registered(row);
            var definition = CheckingBoxes.SingleOrDefault(b => b.Item == Hash(idsColumn[row]));
            if (definition.Limit == 0 || Hash(slots[row]) != NameHash("slotid_currency_cash_container"))
                throw new InvalidDataException("The checking account contains unsupported money containers.");
            if (boxes.Any(b => Hash(idsColumn[b.Row]) == definition.Item)) throw new InvalidDataException("The checking account has duplicate money containers.");
            var money = Children(row).ToArray();
            if (money.Length > 1 || money.Any(m => Hash(idsColumn[m]) != NameHash("currency_cash") || Hash(slots[m]) != definition.Slot))
                throw new InvalidDataException("The checking account contains unsupported money stacks.");
            if (money.Length == 1) Registered(money[0]);
            boxes.Add((row, money.Length == 1 ? money[0] : null, definition.Slot, definition.Limit));
        }
        if (boxes.Count == 0) throw new InvalidDataException("The checking account has no supported money containers.");
        long balance = boxes.Sum(b => b.Money is int m ? Integer(quantities[m]) is long q && q >= 0 && q <= b.Limit ? q :
            throw new InvalidDataException("The bank quantity is outside its container's capacity.") : 0);
        long maximum = boxes.Sum(b => b.Limit);
        var pendingAccounts = Enumerable.Range(0, count).Where(r => Hash(idsColumn[r]) == 0x72151ac3 &&
            Hash(slots[r]) == NameHash("slotid_banks")).ToArray();
        if (pendingAccounts.Length > 1) throw new InvalidDataException("The pending bank account is ambiguous.");
        long pending = 0;
        foreach (int pendingAccount in pendingAccounts)
            foreach (int row in Children(pendingAccount))
            {
                Registered(row);
                if (Hash(idsColumn[row]) != NameHash("currency_cash") || Integer(quantities[row]) is not long q || q < 0)
                    throw new InvalidDataException("The pending bank account has an unsupported balance.");
                pending = checked(pending + q);
            }
        var changes = new Dictionary<string, byte[]>();
        if (requested is not long desired) return new(balance, maximum, changes, pending);
        if (desired < 0 || desired > maximum) throw new ArgumentOutOfRangeException(nameof(requested), $"This save's Buckme account supports $0 to ${maximum:N0}.");
        string ArrayPath(JsonElement parent, string key, string path) => path + "/" + key +
            (Field(parent, key).ValueKind == JsonValueKind.Object ? "/$data" : "");
        var additions = columns.ToDictionary(k => k, _ => new List<string>());
        var extraParents = new List<string>();
        var extraItems = new List<string>();
        var used = new HashSet<ulong>();
        void Collect(JsonElement e, string? key = null)
        {
            if (e.ValueKind == JsonValueKind.Object) { foreach (var p in e.EnumerateObject()) Collect(p.Value, p.Name == "$data" ? key : p.Name); }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var item in e.EnumerateArray())
                    if (key is "$0xb4bfeab1" or "$0xd558e4da" && item.ValueKind == JsonValueKind.Number) used.Add(GuidValue(item)); else Collect(item, key);
        }
        Collect(inventories);
        ulong high = guids[account] & 0xffffffff00000000UL;
        uint low = used.Where(g => (g & 0xffffffff00000000UL) == high).Select(g => (uint)g).DefaultIfEmpty().Max();
        long left = desired;
        foreach (var box in boxes.OrderBy(b => Array.FindIndex(CheckingBoxes, d => d.Item == Hash(idsColumn[b.Row]))))
        {
            long quantity = Math.Min(left, box.Limit); left -= quantity;
            if (box.Money is int row)
            {
                changes[ArrayPath(main, columns[4], invPath + "/$0xfc8f2620") + "/" + row] = Encoding.UTF8.GetBytes(quantity.ToString(CultureInfo.InvariantCulture));
            }
            else if (quantity > 0)
            {
                if (registered.Count + extraItems.Count >= 16_000 || low == uint.MaxValue) throw new InvalidDataException("The inventory has no room for a bank money row.");
                ulong guid = high | ++low;
                if (!used.Add(guid)) throw new InvalidDataException("The new inventory identifier is occupied.");
                int parent = parents.IndexOf(guids[box.Row]);
                if (parent < 0) { parent = parents.Count; parents.Add(guids[box.Row]); extraParents.Add(unchecked((long)guids[box.Row]).ToString(CultureInfo.InvariantCulture)); }
                string[] values = [unchecked((long)guid).ToString(CultureInfo.InvariantCulture), parent.ToString(CultureInfo.InvariantCulture),
                    NameHash("currency_cash").ToString(CultureInfo.InvariantCulture), box.Slot.ToString(CultureInfo.InvariantCulture), quantity.ToString(CultureInfo.InvariantCulture), "false"];
                for (int c = 0; c < columns.Length; c++) additions[columns[c]].Add(values[c]);
                extraItems.Add((((long)(count + extraItems.Count) << 4) | 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        void Append(JsonElement parent, string key, string path, List<string> values)
        {
            if (values.Count == 0) return;
            var array = ArrayField(parent, key);
            string original = array.GetRawText().TrimEnd();
            changes[ArrayPath(parent, key, path)] = Encoding.UTF8.GetBytes(original[..^1] + (array.GetArrayLength() > 0 ? "," : "") + string.Join(",", values) + "]");
        }
        // If quantity rows are appended, include updates to existing rows in that array replacement.
        if (additions[columns[4]].Count > 0)
        {
            string path = ArrayPath(main, columns[4], invPath + "/$0xfc8f2620");
            var values = quantities.EnumerateArray().Select(e => e.GetRawText()).ToArray();
            foreach (string key in changes.Keys.Where(k => k.StartsWith(path + "/", StringComparison.Ordinal)).ToArray())
            { values[int.Parse(key[(path.Length + 1)..], CultureInfo.InvariantCulture)] = Encoding.UTF8.GetString(changes[key]); changes.Remove(key); }
            changes[path] = Encoding.UTF8.GetBytes("[" + string.Join(",", values.Concat(additions[columns[4]])) + "]");
        }
        foreach (string column in columns.Where(c => c != columns[4])) Append(main, column, invPath + "/$0xfc8f2620", additions[column]);
        Append(inv, "$0xd558e4da", invPath, extraParents);
        Append(inv, "$0xabb1e011", invPath, extraItems);
        return new(balance, maximum, changes, pending);
    }
}
