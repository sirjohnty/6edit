using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SixEdit.Application;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    private const uint Enterprises = 0xdee848ca, Discovery = 0x940e954d, Cooldowns = 0x749dffa7;
    private const string OperationId = "$0xe30a73b2", OperationStatus = "$0x943db143", OperationTasks = "$0xd17401d0",
        TasksUnlocked = "$0x7b0409ef", DiscoveryName = "$0xacec22be", DiscoveryFlags = "$0x56df0684";
    private static readonly string[] RecoveryTimers = ["$0x975bce26", "$0x61616409", "$0x7145cc56"];
    private sealed record IllegalOperation(uint Id, string Name, string Gang, bool Front);
    private static readonly Lazy<IllegalOperation[]> IllegalOperationRoster = new(() =>
    {
        using var input = typeof(PcStoryPackage).Assembly.GetManifestResourceStream("SixEdit.Adapters.Pc.IllegalOperations.json")
            ?? throw new InvalidDataException("The illegal-operation reference is missing.");
        using var json = JsonDocument.Parse(input);
        var result = json.RootElement.GetProperty("operations").EnumerateArray().Select(e =>
        {
            string owner = e.GetProperty("owner").GetString()!;
            uint id = owner.StartsWith("0x", StringComparison.Ordinal) ? uint.Parse(owner.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : ItemHash(owner);
            return new IllegalOperation(id, e.GetProperty("name").GetString()!, e.GetProperty("gang").GetString()!, e.GetProperty("front").GetBoolean());
        }).ToArray();
        if (result.Length != 39 || result.Select(o => o.Id).Distinct().Count() != 39 || result.Select(o => o.Gang).Distinct().Count() != 9)
            throw new InvalidDataException("The illegal-operation reference is incomplete.");
        return result;
    });

    private static JsonArray OperationArray(JsonNode? node)
    {
        JsonArray? result = node as JsonArray ?? (node as JsonObject)?["$data"] as JsonArray;
        if (result is null && node is JsonObject wrapper && wrapper.Count == 1 && wrapper["$content"] is JsonValue kind &&
            kind.TryGetValue<string>(out var name) && name.EndsWith("_array", StringComparison.Ordinal)) result = new();
        return result is not null && result.Count <= 100000 ? result : throw new InvalidDataException("The operation save layout contains an unsupported list.");
    }
    private static bool OperationBool(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out bool flag)
        ? flag : throw new InvalidDataException("An operation discovery flag is invalid.");
    private static uint GangQualifier(string gang) => gang switch { "m7" => 0x9386ea4c, "ptty" => 0x0f9c45d3, _ => ItemHash(gang) };
    private static uint GangCategory(string gang) => gang == "criminal" ? ItemHash("othercriminals") : GangQualifier(gang);

    private sealed record OperationStat(JsonArray Values, int Index)
    {
        internal bool Flag => OperationBool(Values[Index]);
        internal long Integer => Number(Values[Index]);
        internal float Percentage
        {
            get
            {
                if (Values[Index] is not JsonValue value || !value.TryGetValue<float>(out float n) || !float.IsFinite(n) || n is < 0 or > 100.001f)
                    throw new InvalidDataException("An operation completion percentage is invalid.");
                return n;
            }
        }
        internal void Set(bool value) => Values[Index] = value;
        internal void Set(long value) => Values[Index] = value;
        internal void Set(float value) => Values[Index] = value;
    }
    private sealed class OperationStatistics
    {
        private readonly Dictionary<(uint Base, uint Qualifier, uint Owner), OperationStat> rows = [];
        internal OperationStatistics(JsonObject root, CancellationToken token)
        {
            var bases = OperationArray(root["$0x50983a95"]); var quals = OperationArray(root["$0x592f1d24"]); var owners = OperationArray(root["$0xe93457ea"]);
            var relevant = new[] { "ganglocationdiscovered", "ganglocationcleared", "ganglocationsdiscovered", "ganglocationscleared",
                "successfulhits", "uniquehits", "uniqueitemsfound", "valuestolen", "totalprogressmade" }.Select(ItemHash)
                .Concat(new uint[] { 0x0e3a164e, 0x6112a557 }).ToHashSet();
            uint Lookup(JsonArray table, JsonNode? value)
            {
                long i = Number(value);
                return i >= 0 && i < table.Count ? Code(table[(int)i]) : throw new InvalidDataException("An operation statistic index is invalid.");
            }
            foreach (var property in root)
            {
                if (property.Value is not JsonObject group || !group.ContainsKey("$0x450ce2f0")) continue;
                var values = OperationArray(group["$0x450ce2f0"]); var names = OperationArray(group["$0x92f37a48"]);
                var qualifiers = OperationArray(group["$0x4d20ff5b"]); var who = OperationArray(group["$0x46be9d78"]);
                if (names.Count != values.Count || qualifiers.Count != values.Count || who.Count != values.Count)
                    throw new InvalidDataException("Operation statistic columns have inconsistent lengths.");
                for (int i = 0; i < values.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    uint name = Lookup(bases, names[i]);
                    if (!relevant.Contains(name)) continue;
                    if (!rows.TryAdd((name, Lookup(quals, qualifiers[i]), Lookup(owners, who[i])), new(values, i)))
                        throw new InvalidDataException("The operation statistics are ambiguous.");
                }
            }
        }
        internal OperationStat Require(string name, uint qualifier, uint owner) => rows.GetValueOrDefault((ItemHash(name), qualifier, owner))
            ?? throw new InvalidDataException("This save is missing a required illegal-operation statistic.");
        internal void ZeroIfPresent(string name, uint qualifier, uint owner)
        {
            if (rows.TryGetValue((ItemHash(name), qualifier, owner), out var row)) { _ = row.Integer; row.Set(0L); }
        }
        internal int ResetValuables(uint owner)
        {
            int changed = 0;
            foreach (var entry in rows.Where(r => r.Key.Owner == owner && r.Key.Base is 0x0e3a164e or 0x6112a557))
            {
                if (entry.Key.Base == 0x0e3a164e) { if (entry.Value.Flag) changed++; entry.Value.Set(false); }
                else { if (entry.Value.Integer != 0) changed++; entry.Value.Set(0L); }
            }
            return changed;
        }
    }

    // The game's 35 completion lines, in accumulation order. The gang line
    // contributes three points to the total; reset it and rebuild the cached
    // overall figure with float32 arithmetic, leaving other lines unchanged.
    private static readonly (uint Qualifier, int Weight)[] CompletionLines =
    [ (ItemHash("story"),50), (ItemHash("optionaltasks"),6), (ItemHash("allgangs"),3),
      (ItemHash("bankrobbery"),2), (ItemHash("paydayloanrobbery"),2), (ItemHash("smashngrabsrobbery"),2),
      (ItemHash("holdupsrobbery"),2), (ItemHash("solddrugs"),2), (ItemHash("soldjewelry"),2), (ItemHash("soldcash"),2),
      (ItemHash("bankvaultrobbed"),2), (ItemHash("soldvehicles"),2), (ItemHash("soldkentontreasures"),1),
      (ItemHash("soldsportscards"),1), (ItemHash("wainklocations"),1), (0x3c1ff692,1), (ItemHash("booksandmagazines"),1),
      (ItemHash("uniquemeditations"),1), (0x66d7b9dd,1), (0x69ed6abb,1), (ItemHash("styles"),1),
      (ItemHash("uniqueraceswon"),1), (ItemHash("racechallenges"),1), (ItemHash("shootingrangegoldmedals"),1),
      (ItemHash("arcadegameany"),1), (ItemHash("pool"),1), (ItemHash("golfcoursescompleted"),1),
      (ItemHash("basketballhoopalllocations"),1), (ItemHash("droneracesroutescompleted"),1), (ItemHash("totalstunts"),1),
      (ItemHash("challengescompleted"),1), (0xa49f352b,1), (ItemHash("vehiclesdiscovered"),1),
      (ItemHash("weaponsdiscovered"),1), (ItemHash("animalsdiscovered"),1) ];

    internal static float IllegalOperationsCompletion(byte[] data, CancellationToken token) =>
        new OperationStatistics(MapRoot(SectionJson(data, Statistics), Statistics), token).Require("totalprogressmade", 0, TotalOwner).Percentage;

    // New records use the structure of the owner's game-written discovery, with
    // no copied tip, tasks, timestamps, hit/clear bits or invented loot/intel values.
    private static JsonObject NewOperationRecord(uint id) => new()
    {
        [OperationId] = id, [OperationStatus] = 0x20,
        ["$0xbb844da3"] = 1, ["$0x09dc9dac"] = 1, ["$0x1bf795a5"] = 1,
        ["$0x917ad392"] = 0, ["$0xa515c4cc"] = 0, ["$0xe3dfd9a4"] = 0,
        ["$0x975bce26"] = 0, ["$0x61616409"] = 0, ["$0x7145cc56"] = 0,
        ["$0x03ba57ab"] = 0, ["$0x8182a437"] = 0, ["$0x716d040c"] = 0,
        ["$0x4d168bcb"] = 0, ["$0x175686aa"] = 0, ["$0x0a2e4b1c"] = 0,
        [TasksUnlocked] = false, [OperationTasks] = new JsonArray()
    };

    internal static byte[] ResetIllegalOperations(byte[] data, List<SaveEditChange> changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sections = new Dictionary<uint, JsonObject>
        { [Enterprises] = SectionJson(data, Enterprises), [Discovery] = SectionJson(data, Discovery), [Statistics] = SectionJson(data, Statistics) };
        var before = sections.ToDictionary(p => p.Key, p => p.Value.ToJsonString());
        var enterprise = MapRoot(sections[Enterprises], Enterprises); var discovery = MapRoot(sections[Discovery], Discovery);
        var stats = new OperationStatistics(MapRoot(sections[Statistics], Statistics), token);
        var records = OperationArray(enterprise["$0xb411fa7e"]); var gangs = OperationArray(enterprise["$0x3ee0477d"]);
        var flags = OperationArray(discovery["$0xe7c7e525"]); var discovered = OperationArray(discovery["$0x78807d00"]);
        var categories = OperationArray(discovery["$0x713b0597"]);
        Dictionary<uint, JsonObject> Index(JsonArray array, string key)
        {
            var result = new Dictionary<uint, JsonObject>();
            foreach (var row in array)
                if (row is not JsonObject record || !result.TryAdd(Code(record[key]), record))
                    throw new InvalidDataException("Operation identities are missing or duplicated.");
            return result;
        }
        var byId = Index(records, OperationId); var mapFlags = Index(flags, DiscoveryName); var gangRecords = Index(gangs, OperationId);
        var roster = IllegalOperationRoster.Value.ToList();
        uint bonus = ItemHash("compoundpttyillegalgoodsstore");
        // Include the edition-specific store only when the game has registered
        // it, so this option does not grant absent edition content.
        if (byId.ContainsKey(bonus)) roster.Add(new(bonus, "Illegal Goods Store", "ptty", false));
        int foundBefore = 0, revealed = 0, registered = 0, timers = 0, valuables = 0;
        var targeted = roster.Select(o => o.Id).ToHashSet();
        foreach (var operation in roster)
        {
            token.ThrowIfCancellationRequested();
            var found = stats.Require("ganglocationdiscovered", 0, operation.Id);
            bool wasFound = found.Flag;
            if (wasFound) foundBefore++; else { found.Set(true); revealed++; }
            var cleared = stats.Require("ganglocationcleared", 0, operation.Id);
            _ = cleared.Flag; cleared.Set(false);
            foreach (string counter in new[] { "successfulhits", "uniquehits", "uniqueitemsfound", "valuestolen" })
                stats.ZeroIfPresent(counter, 0, operation.Id);
            valuables += stats.ResetValuables(operation.Id);
            byId.TryGetValue(operation.Id, out var record);
            mapFlags.TryGetValue(operation.Id, out var flag);
            {
                if (record is null) { record = NewOperationRecord(operation.Id); records.Add(record); byId.Add(operation.Id, record); registered++; }
                uint status = MapNumber(record[OperationStatus]);
                _ = OperationBool(record[TasksUnlocked]);
                var tasks = OperationArray(record[OperationTasks]);
                // Keep discovery and initialisation; clear visited, hit, tip,
                // completed and recovery state. Retain unknown high status bits.
                uint ready = (status & ~0xf8cu) | 0x12u;
                record[OperationStatus] = ready; record[TasksUnlocked] = true;
                foreach (var node in tasks)
                {
                    if (node is not JsonObject task) throw new InvalidDataException("An operation task is invalid.");
                    _ = Code(task[OperationId]); _ = Number(task["$0x928c3ffd"]); _ = OperationBool(task["$0x249b7b4d"]);
                    task["$0x928c3ffd"] = 0; task["$0x249b7b4d"] = false;
                }
                foreach (string field in new[] { "$0x917ad392", "$0xa515c4cc", "$0xe3dfd9a4", "$0xd4aad2cb", "$0x03ba57ab",
                    "$0xbb844da3", "$0x09dc9dac", "$0x1bf795a5", "$0x8182a437", "$0x716d040c", "$0x4d168bcb", "$0x175686aa", "$0x0a2e4b1c" })
                    if (record.ContainsKey(field)) { _ = Number(record[field]); record[field] = 0; }
                foreach (string timer in RecoveryTimers)
                {
                    long prior = Number(record[timer]);
                    if (prior < -1) throw new InvalidDataException("An operation recovery timer is invalid.");
                    // One is a positive time in the past. Zero can mean an
                    // uninitialised timer, rather than an expired deadline.
                    if (prior > 1) { record[timer] = 1; timers++; }
                }
            }
            if (flag is null)
            {
                flag = new JsonObject { [DiscoveryName] = HashNode(operation.Id), [DiscoveryFlags] = 0x200 };
                flags.Add(flag); mapFlags.Add(operation.Id, flag);
            }
            else
            {
                uint old = MapNumber(flag[DiscoveryFlags]);
                flag[DiscoveryFlags] = (old & ~0xf80u) | 0x200u;
            }
        }
        var categoryIds = roster.Select(o => GangCategory(o.Gang)).Append(ItemHash("fronts")).ToHashSet();
        var done = new HashSet<uint>();
        foreach (var name in discovered) if (!done.Add(Code(name))) throw new InvalidDataException("Discovery categories are duplicated.");
        var partial = Index(categories, DiscoveryName);
        foreach (uint category in categoryIds)
        {
            if (partial.TryGetValue(category, out var record)) categories.Remove(record);
            if (done.Add(category)) discovered.Add(HashNode(category));
        }
        foreach (string gang in roster.Select(o => o.Gang).Distinct())
        {
            uint qualifier = GangQualifier(gang);
            if (!gangRecords.TryGetValue(qualifier, out var known)) throw new InvalidDataException("The save is missing an operation gang record.");
            _ = OperationBool(known["$0xbbedf3bc"]); known["$0xbbedf3bc"] = true;
            foreach (string field in new[] { "$0xd483411d", "$0xb3d8cbee", "$0xac9c1132" })
                if (known.ContainsKey(field)) { _ = Number(known[field]); known[field] = 0; }
            foreach (string name in new[] { "ganglocationscleared", "successfulhits", "uniquehits", "uniqueitemsfound", "valuestolen" })
                stats.ZeroIfPresent(name, qualifier, TotalOwner);
            var counter = stats.Require("ganglocationsdiscovered", qualifier, TotalOwner);
            long target = roster.Count(o => o.Gang == gang);
            if (counter.Integer < 0) throw new InvalidDataException("An operation discovery counter is invalid.");
            if (counter.Integer < target) counter.Set(target);
        }
        var all = stats.Require("ganglocationsdiscovered", ItemHash("allgangs"), TotalOwner);
        if (all.Integer < 0) throw new InvalidDataException("The total operation discovery counter is invalid.");
        if (all.Integer < roster.Count) all.Set(roster.Count);
        foreach (string name in new[] { "ganglocationscleared", "successfulhits", "uniquehits", "uniqueitemsfound", "valuestolen" })
            stats.ZeroIfPresent(name, ItemHash("allgangs"), TotalOwner);
        stats.Require("totalprogressmade", ItemHash("allgangs"), TotalOwner).Set(0f);
        float completion = 0;
        foreach (var line in CompletionLines)
        {
            float weighted = (line.Weight / 100f) * stats.Require("totalprogressmade", line.Qualifier, TotalOwner).Percentage;
            completion += weighted;
        }
        stats.Require("totalprogressmade", 0, TotalOwner).Set(completion);

        if (SectionEntries(data).Any(e => e.Tag == Cooldowns))
        {
            var section = SectionJson(data, Cooldowns);
            var cooldownRoot = MapRoot(section, Cooldowns);
            var group = cooldownRoot["$0xc7328abf"] as JsonObject ?? throw new InvalidDataException("Operation cooldown groups are unavailable.");
            var names = OperationArray(group["$0x98874c72"]); var expiry = OperationArray(group["$0x3fe7456c"]);
            if (names.Count != expiry.Count) throw new InvalidDataException("Operation cooldown columns have inconsistent lengths.");
            bool changed = false;
            for (int i = 0; i < names.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!targeted.Contains(Code(names[i]))) continue;
                long time = Number(expiry[i]);
                if (time < -1) throw new InvalidDataException("An operation cooldown is invalid.");
                if (time > 1) { expiry[i] = 1; changed = true; timers++; }
            }
            if (changed) { sections[Cooldowns] = section; before[Cooldowns] = ""; }
        }
        var updated = sections.Where(p => before[p.Key] != p.Value.ToJsonString()).ToDictionary(p => p.Key, p => JsonSerializer.SerializeToUtf8Bytes(p.Value));
        token.ThrowIfCancellationRequested();
        if (updated.Count == 0) return data;
        var result = RebuildSections(data, updated);
        changes.Add(new("Illegal operations reset (experimental)", "Current raid and valuable history", $"{roster.Count} locations reset, including cleared operations; valuables unknown"));
        if (valuables > 0) changes.Add(new("Operation valuable records", valuables + " collected or identified", "Uncollected and unidentified"));
        if (revealed > 0) changes.Add(new("Illegal operations discovered", foundBefore.ToString(CultureInfo.CurrentCulture), (foundBefore + revealed).ToString(CultureInfo.CurrentCulture)));
        if (registered > 0) changes.Add(new("Operation records registered", "0 new", registered + " new"));
        if (timers > 0) changes.Add(new("Illegal operation recovery timers", timers + " recorded", "Expired"));
        return result;
    }
}
