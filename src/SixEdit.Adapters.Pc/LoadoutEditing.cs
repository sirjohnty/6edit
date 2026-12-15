using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SixEdit.Application;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    private const uint Appearance = 0x9653b39d;
    private const string MainList = "$0xfc8f2620", WardrobeList = "$0x9098d12e", CharacterList = "$0x1085013f";
    private const string Guids = "$0xb4bfeab1", Parents = "$0xc5730137", Items = "$0xbe8e255c", Slots = "$0x12ae4287",
        Quantities = "$0xe3fead7a", Equipped = "$0x63b44f39", Wear = "$0x9dac6294";
    private static readonly (string Type, string Label, int Full)[] AmmoLoads =
    [ ("pistol", "Pistol ammo", 100), ("revolver", "Revolver ammo", 100), ("smg", "SMG ammo", 300),
      ("rifle", "Assault rifle ammo", 300), ("shotgun", "Shotgun ammo", 100), ("sniper", "Sniper rifle ammo", 80),
      ("marksman", "Tactical rifle ammo", 120), ("mg", "Machine gun ammo", 200), ("minigun", "Minigun ammo", 300),
      ("sporting", "Small game rifle ammo", 200), ("launched_rpg", "RPG ammo", 5),
      ("launched_grenade", "Grenade launcher ammo", 12), ("special_flare", "Flare gun ammo", 5),
      ("special_stun", "Coil Shocker charge", 12), ("launched_spear", "Speargun ammo", 10) ];

    private static uint ItemHash(string name)
    {
        uint h = 0;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(name)) { h += b; h += h << 10; h ^= h >> 6; }
        h += h << 3; h ^= h >> 11; return h + (h << 15);
    }
    private static JsonArray List(JsonNode? node)
        => (node is JsonObject o ? o["$data"] : node) as JsonArray ?? throw new InvalidDataException("A required inventory list is unavailable.");
    private static long Number(JsonNode? node) => long.TryParse(node?.ToJsonString(), NumberStyles.Integer,
        CultureInfo.InvariantCulture, out long n) ? n : throw new InvalidDataException("An inventory number is unavailable.");
    private static ulong Identifier(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<ulong>(out ulong u)) return u;
        return unchecked((ulong)Number(node));
    }
    private static uint Code(JsonNode? node)
    {
        if (node is JsonObject o) return Code(o["$data"]);
        if (node is JsonValue v && v.TryGetValue<string>(out var text) && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.Parse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return unchecked((uint)Number(node));
    }
    private static JsonObject HashNode(uint code) => new() { ["$data"] = $"0x{code:x8}" };

    private sealed class PlayerInventory
    {
        internal readonly JsonObject Value;
        internal readonly JsonArray ParentGuids, Registered;
        internal readonly JsonObject Main, Wardrobe;
        internal readonly ulong Character;
        private readonly HashSet<ulong> used;
        private readonly ulong high;
        private uint low;
        internal PlayerInventory(JsonObject value, int character, HashSet<ulong> used)
        {
            Value = value; this.used = used;
            if (Code(value["$0x3e226822"]) != (character == 0 ? 0xc0000002 : 0xc0000003))
                throw new InvalidDataException("The player inventory identities are unsupported.");
            ParentGuids = List(value["$0xd558e4da"]);
            Registered = List(value["$0xabb1e011"]);
            Main = value[MainList] as JsonObject ?? throw new InvalidDataException("The main inventory is unavailable.");
            Wardrobe = value[WardrobeList] as JsonObject ?? throw new InvalidDataException("The wardrobe is unavailable.");
            Validate(Main, 1, false); Validate(Wardrobe, 4, true);
            var roots = value[CharacterList] as JsonObject ?? throw new InvalidDataException("The character inventory is unavailable.");
            var ids = List(roots[Items]);
            var matches = Enumerable.Range(0, ids.Count).Where(i => Code(ids[i]) == ItemHash("character") &&
                Code(List(roots[Slots])[i]) == ItemHash("slotid_character_" + character)).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("The player inventory root is ambiguous.");
            if (!Registered.Any(n => Number(n) == (((long)matches[0] << 4) | 5))) throw new InvalidDataException("The character root is not registered.");
            Character = Identifier(List(roots[Guids])[matches[0]]);
            high = Character & 0xffffffff00000000UL;
            low = used.Where(g => (g & 0xffffffff00000000UL) == high).Select(g => (uint)g).DefaultIfEmpty().Max();
        }
        private void Validate(JsonObject table, int list, bool wardrobe)
        {
            int count = List(table[Guids]).Count;
            string[] names = wardrobe ? [Guids, Parents, Items, Slots, Quantities, Equipped, Wear] : [Guids, Parents, Items, Slots, Quantities, Equipped];
            if (count > 100_000 || names.Any(k => List(table[k]).Count != count)) throw new InvalidDataException("Inventory columns have inconsistent lengths.");
            if (List(table[Guids]).Select(Identifier).Distinct().Count() != count) throw new InvalidDataException("Inventory identifiers are duplicated.");
            var entries = Registered.Select(Number).ToHashSet();
            for (int i = 0; i < count; i++)
            {
                if (!entries.Contains(((long)i << 4) | (uint)list)) throw new InvalidDataException("An inventory row is unregistered.");
                if (Number(List(table[Quantities])[i]) < 0) throw new InvalidDataException("An inventory quantity is negative.");
            }
        }
        internal ulong Parent(JsonObject table, int row)
        {
            long index = Number(List(table[Parents])[row]);
            return index >= 0 && index < ParentGuids.Count ? Identifier(ParentGuids[(int)index]) : ulong.MaxValue;
        }
        internal int[] Find(JsonObject table, uint item, uint slot, ulong parent) => Enumerable.Range(0, List(table[Items]).Count)
            .Where(i => Code(List(table[Items])[i]) == item && Code(List(table[Slots])[i]) == slot && Parent(table, i) == parent).ToArray();
        internal int Add(JsonObject table, int list, uint item, uint slot, ulong parent, long quantity, bool equipped)
        {
            if (Registered.Count >= 16_000 || low == uint.MaxValue) throw new InvalidDataException("The inventory has no room for the requested items.");
            ulong guid;
            do { if (low == uint.MaxValue) throw new InvalidDataException("Inventory identifiers are exhausted."); guid = high | ++low; } while (!used.Add(guid));
            int p = Enumerable.Range(0, ParentGuids.Count).SingleOrDefault(i => Identifier(ParentGuids[i]) == parent, -1);
            if (p < 0) { p = ParentGuids.Count; ParentGuids.Add(unchecked((long)parent)); }
            int row = List(table[Guids]).Count;
            List(table[Guids]).Add(unchecked((long)guid)); List(table[Parents]).Add(p);
            List(table[Items]).Add((long)item); List(table[Slots]).Add((long)slot);
            List(table[Quantities]).Add(quantity); List(table[Equipped]).Add(equipped);
            if (list == 4) List(table[Wear]).Add(0L);
            Registered.Add(((long)row << 4) | (uint)list);
            return row;
        }
        internal long SetItem(uint item, uint slot, long target)
        {
            int[] matches = Find(Main, item, slot, Character);
            if (matches.Length > 1) throw new InvalidDataException("A player item has duplicate inventory rows.");
            if (matches.Length == 0) { Add(Main, 1, item, slot, Character, target, false); return 0; }
            int row = matches[0];
            long before = Number(List(Main[Quantities])[row]);
            List(Main[Quantities])[row] = target;
            return before;
        }
        internal (uint Item, bool WasEquipped) EquipVest(string body)
        {
            uint slot = ItemHash("slotid_wardrobe_armor_torso");
            var variants = Enumerable.Range(1, 4).Select(n => ItemHash($"garment_s01_armortorsomilitary_{body}_000_{n:000}")).ToHashSet();
            int[] rows = Enumerable.Range(0, List(Wardrobe[Items]).Count).Where(i => variants.Contains(Code(List(Wardrobe[Items])[i])) && Code(List(Wardrobe[Slots])[i]) == slot).ToArray();
            if (rows.Select(i => Code(List(Wardrobe[Items])[i])).Distinct().Count() != rows.Length) throw new InvalidDataException("The body armour wardrobe rows are duplicated.");
            int selected = rows.FirstOrDefault(i => List(Wardrobe[Equipped])[i]!.GetValue<bool>(), -1);
            if (rows.Count(i => List(Wardrobe[Equipped])[i]!.GetValue<bool>()) > 1) throw new InvalidDataException("Multiple armour vests are equipped.");
            bool wasEquipped = selected >= 0;
            if (selected < 0) selected = rows.FirstOrDefault(-1);
            if (selected < 0)
            {
                int[] containers = Find(Main, ItemHash("wardrobe"), ItemHash("slotid_wardrobe"), Character);
                if (containers.Length != 1) throw new InvalidDataException("The character wardrobe container is unavailable.");
                selected = Add(Wardrobe, 4, ItemHash($"garment_s01_armortorsomilitary_{body}_000_001"), slot,
                    Identifier(List(Main[Guids])[containers[0]]), 1, true);
            }
            foreach (int row in rows) List(Wardrobe[Equipped])[row] = row == selected;
            List(Wardrobe[Equipped])[selected] = true;
            return (Code(List(Wardrobe[Items])[selected]), wasEquipped);
        }
    }

    private static JsonObject SectionJson(byte[] data, uint tag)
    {
        var sections = SectionEntries(data).Where(e => e.Tag == tag).ToArray();
        if (sections.Length != 1) throw new InvalidDataException($"The required save section {tag:x8} is missing or duplicated.");
        var s = sections[0];
        return JsonNode.Parse(data.AsSpan(s.Offset, s.Size)) as JsonObject ?? throw new InvalidDataException("The save section is unreadable.");
    }
    private static (int Entry, uint Tag, int Offset, int Size)[] SectionEntries(byte[] data)
    {
        int Word(int o) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o));
        return Enumerable.Range(0, Word(8) + Word(12)).Select(i => (16 + 20 * i, unchecked((uint)Word(16 + 20 * i)), Word(28 + 20 * i), Word(32 + 20 * i))).ToArray();
    }
    private static byte[] RebuildSections(byte[] data, Dictionary<uint, byte[]> changes)
    {
        var entries = SectionEntries(data);
        using var output = new MemoryStream();
        var positions = new Dictionary<int, int>();
        int copied = 0;
        foreach (var e in entries.OrderBy(e => e.Offset))
        {
            output.Write(data.AsSpan(copied, e.Offset - copied)); positions[e.Entry] = checked((int)output.Position);
            output.Write(changes.GetValueOrDefault(e.Tag) ?? data.AsSpan(e.Offset, e.Size).ToArray()); copied = e.Offset + e.Size;
        }
        output.Write(data.AsSpan(copied));
        var result = output.ToArray();
        foreach (var e in entries)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(e.Entry + 12), positions[e.Entry]);
            if (changes.TryGetValue(e.Tag, out var bytes)) BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(e.Entry + 16), bytes.Length);
        }
        return result;
    }

    internal static byte[] EditLoadout(byte[] data, SaveEditRequest request, List<SaveEditChange> changes, CancellationToken token)
    {
        int initialChanges = changes.Count;
        var inventory = SectionJson(data, Inventory);
        var inventories = List(inventory["$0x7a47cb05"]?[$"$0x{Inventory:x8}"]?["$0x789bdd41"]);
        if (inventories.Count < 2) throw new InvalidDataException("Both player inventories are required.");
        var used = new HashSet<ulong>();
        void Collect(JsonNode? n, string? name = null)
        {
            if (n is JsonObject o) foreach (var p in o) Collect(p.Value, p.Key == "$data" ? name : p.Key);
            else if (n is JsonArray a) foreach (var item in a)
                if (name is Guids or "$0xd558e4da" && item is JsonValue) used.Add(Identifier(item)); else Collect(item, name);
        }
        Collect(inventories);
        var appearance = request.MaxAmmo ? SectionJson(data, Appearance) : null;
        for (int n = 0; n < 2; n++)
        {
            token.ThrowIfCancellationRequested();
            string who = n == 0 ? "Lucia" : "Jason";
            var player = new PlayerInventory(inventories[n] as JsonObject ?? throw new InvalidDataException("The player inventory is unavailable."), n, used);
            void Item(string name, string label, string slot, int target)
            {
                long old = player.SetItem(ItemHash(name), ItemHash(slot), target);
                if (old != target) changes.Add(new($"{who} — {label}", old.ToString(CultureInfo.CurrentCulture), target.ToString(CultureInfo.CurrentCulture)));
            }
            if (request.MaxAmmo)
            {
                foreach (var ammo in AmmoLoads) Item("ammo_" + ammo.Type, ammo.Label, "slotid_ammo", ammo.Full);
                // Refill mission-specific rounds only when the save already carries them.
                foreach (var ammo in new[] { ("pistol_rubber", "Rubber pistol ammo", 100), ("rifle_rubber", "Rubber rifle ammo", 300),
                    ("sniper_non_lethal", "Non-lethal sniper ammo", 80), ("shotgun_bag", "Beanbag shotgun ammo", 100) })
                    if (player.Find(player.Main, ItemHash("ammo_" + ammo.Item1), ItemHash("slotid_ammo"), player.Character).Length > 0)
                        Item("ammo_" + ammo.Item1, ammo.Item2, "slotid_ammo", ammo.Item3);
                var vest = player.EquipVest(n == 0 ? "fr1" : "mr1");
                var outfits = List(appearance!["$0x7a47cb05"]?[$"$0x{Appearance:x8}"]?["$0x32fe6867"]);
                var matches = outfits.OfType<JsonObject>().Where(o => Code(o["$key"]) == ItemHash(n == 0 ? "player_lucia" : "player_jason")).ToArray();
                if (matches.Length != 1) throw new InvalidDataException("The player's outfit record is ambiguous.");
                var outfit = matches[0];
                var parts = List(outfit["$0x5e8a4ee1"]);
                if (parts.Count != 6) throw new InvalidDataException("The body armour parts are unsupported.");
                var part = parts[1] as JsonObject ?? throw new InvalidDataException("The vest armour is unavailable.");
                double before = part["$0x45b925e3"]!.GetValue<double>();
                double beforeMax = part["$0x9f8e2fa0"]!.GetValue<double>();
                bool wasCached = outfit["$0x65be54f8"]!.GetValue<bool>();
                uint active = Code(outfit["$0x6a7e136d"]);
                var saved = List(outfit["$0x05d6ce7c"]).OfType<JsonObject>().Where(o => Code(o["$key"]) == active).ToArray();
                if (saved.Length != 1) throw new InvalidDataException("The active outfit is unavailable.");
                var kits = List(saved[0]["$0xfb5bb20d"]);
                var vestVariants = Enumerable.Range(1, 4).Select(v => ItemHash($"garment_s01_armortorsomilitary_{(n == 0 ? "fr1" : "mr1")}_000_{v:000}")).ToHashSet();
                bool wasInOutfit = kits.OfType<JsonObject>().Any(k => Code(k["$0x65121749"]) == vest.Item);
                for (int k = kits.Count - 1; k >= 0; k--) if (vestVariants.Contains(Code(kits[k]?["$0x65121749"]))) kits.RemoveAt(k);
                kits.Add(new JsonObject { ["$0x65121749"] = HashNode(vest.Item), ["$0x3eaddcd7"] = HashNode(0x44e21c90) });
                part["$0x45b925e3"] = 150.0; part["$0x9f8e2fa0"] = 150.0; outfit["$0x65be54f8"] = true;
                if (before != 150 || beforeMax != 150 || !vest.WasEquipped || !wasInOutfit || !wasCached)
                    changes.Add(new($"{who} — Body armour", $"{before:0.##}/{beforeMax:0.##}, {(vest.WasEquipped && wasInOutfit ? "equipped" : "not equipped")}", "150/150, equipped"));
            }
            if (request.MaxHealing)
            {
                Item("consumable_pocket_pills_001", "Zombix", "slotid_pocket", 5);
                Item("consumable_pocket_bullshark_001", "Adrenaline", "slotid_pocket", 3);
            }
        }
        if (changes.Count == initialChanges) return data;
        var patched = new Dictionary<uint, byte[]> { [Inventory] = JsonSerializer.SerializeToUtf8Bytes(inventory) };
        if (appearance is not null) patched[Appearance] = JsonSerializer.SerializeToUtf8Bytes(appearance);
        return RebuildSections(data, patched);
    }
}
