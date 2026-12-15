using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SixEdit.Application;

namespace SixEdit.Adapters.Pc;

internal static partial class StorySections
{
    private const uint FogOfWar = 0x6ac593ca;
    private const string MapVersion = "$0x3521b964", MapList = "$0x31bfd061", MapId = "$0xbf2c8a79", MapType = "$0x9e96c714";
    private static readonly Lazy<Dictionary<uint, int>> KnownMap = new(() =>
    {
        using var source = typeof(PcStoryPackage).Assembly.GetManifestResourceStream("SixEdit.Adapters.Pc.MapRegions.json")
            ?? throw new InvalidDataException("The map region reference is missing.");
        using var document = JsonDocument.Parse(source);
        var named = document.RootElement.GetProperty("named").EnumerateArray().Select(e => ItemHash(e.GetString()!)).ToArray();
        var cells = document.RootElement.GetProperty("cells").EnumerateArray().Select(e => e.GetUInt32()).ToArray();
        if (named.Length != 52 || cells.Length != 837 || named.Concat(cells).Distinct().Count() != 889)
            throw new InvalidDataException("The map region reference is incomplete.");
        return named.Select(n => (Id: n, Type: 2)).Concat(cells.Select(n => (Id: n, Type: 1))).ToDictionary(p => p.Id, p => p.Type);
    });

    private static JsonObject MapRoot(JsonObject section, uint tag) => section["$0x7a47cb05"]?[$"$0x{tag:x8}"] as JsonObject
        ?? throw new InvalidDataException("The map save layout is unsupported.");

    private static uint MapNumber(JsonNode? node)
    {
        long n = Number(node);
        return n is >= 0 and <= uint.MaxValue ? (uint)n : throw new InvalidDataException("A map region number is invalid.");
    }

    private static JsonArray MapArray(JsonNode? node)
    {
        if (node is JsonArray array) return array;
        if (node is JsonObject wrapper)
        {
            if (wrapper["$data"] is JsonArray data) return data;
            // The serializer omits $data for an empty typed array.
            if (wrapper.Count == 1 && wrapper["$content"] is JsonValue kind &&
                kind.TryGetValue<string>(out var name) && name is "int_array" or "bool_array") return new JsonArray();
        }
        throw new InvalidDataException("A required map statistic list is unavailable.");
    }

    internal static byte[] RevealMap(byte[] data, List<SaveEditChange> changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var section = SectionJson(data, FogOfWar);
        var root = MapRoot(section, FogOfWar);
        if (root.Count != 2 || Number(root[MapVersion]) != 9 || root[MapList] is not JsonArray regions || regions.Count > 10000)
            throw new InvalidDataException("This save's map discovery version or layout is unsupported.");
        var seen = new HashSet<uint>();
        foreach (var node in regions)
        {
            token.ThrowIfCancellationRequested();
            if (node is not JsonObject entry || entry.Count != 2 || !entry.ContainsKey(MapId) || !entry.ContainsKey(MapType))
                throw new InvalidDataException("A map region entry has an unsupported layout.");
            uint id = MapNumber(entry[MapId]), type = MapNumber(entry[MapType]);
            if (type is not (1 or 2) || !seen.Add(id) || KnownMap.Value.TryGetValue(id, out int known) && known != type)
                throw new InvalidDataException("Map region identifiers or types are inconsistent.");
        }
        int before = regions.Count;
        foreach (var (id, type) in KnownMap.Value)
        {
            token.ThrowIfCancellationRequested();
            if (seen.Add(id)) regions.Add(new JsonObject { [MapId] = id, [MapType] = type });
        }
        var updated = new Dictionary<uint, byte[]>();
        var pendingChanges = new List<SaveEditChange>();
        if (regions.Count != before)
        {
            updated[FogOfWar] = JsonSerializer.SerializeToUtf8Bytes(section);
            pendingChanges.Add(new("Map regions revealed", before.ToString(CultureInfo.CurrentCulture), regions.Count.ToString(CultureInfo.CurrentCulture)));
        }
        if (SectionEntries(data).Any(e => e.Tag == Statistics))
        {
            var statsSection = SectionJson(data, Statistics);
            var stats = MapRoot(statsSection, Statistics);
            var bases = MapArray(stats["$0x50983a95"]); var qualifiers = MapArray(stats["$0x592f1d24"]); var owners = MapArray(stats["$0xe93457ea"]);
            uint LookupMap(JsonArray table, JsonNode? index)
            {
                long n = Number(index);
                return n >= 0 && n < table.Count ? Code(table[(int)n]) : throw new InvalidDataException("A region statistic index is out of range.");
            }
            var visited = new HashSet<uint>();
            int wasVisited = 0, changed = 0;
            foreach (string key in new[] { "$0x77096582", "$0x21b27639" })
            {
                if (!stats.ContainsKey(key)) continue;
                var group = stats[key] as JsonObject ?? throw new InvalidDataException("The map statistics layout is unsupported.");
                var names = MapArray(group["$0x92f37a48"]); var quals = MapArray(group["$0x4d20ff5b"]);
                var who = MapArray(group["$0x46be9d78"]); var values = MapArray(group["$0x450ce2f0"]);
                if (values.Count > 100000 || names.Count != values.Count || quals.Count != values.Count || who.Count != values.Count)
                    throw new InvalidDataException("The map statistic columns have inconsistent lengths.");
                for (int row = 0; row < values.Count; row++)
                {
                    token.ThrowIfCancellationRequested();
                    if (LookupMap(bases, names[row]) != 0x0f4a0603 || LookupMap(owners, who[row]) != TotalOwner) continue;
                    uint region = LookupMap(qualifiers, quals[row]);
                    if (!KnownMap.Value.TryGetValue(region, out int type) || type != 2) continue;
                    if (!visited.Add(region) || values[row] is not JsonValue value || !value.TryGetValue<bool>(out bool flag))
                        throw new InvalidDataException("The region visitation statistics are ambiguous or invalid.");
                    if (flag) wasVisited++;
                    else { values[row] = true; changed++; }
                }
            }
            if (changed > 0)
            {
                updated[Statistics] = JsonSerializer.SerializeToUtf8Bytes(statsSection);
                pendingChanges.Add(new("Map regions visited", wasVisited.ToString(CultureInfo.CurrentCulture), (wasVisited + changed).ToString(CultureInfo.CurrentCulture)));
            }
        }
        token.ThrowIfCancellationRequested();
        if (updated.Count == 0) return data;
        var result = RebuildSections(data, updated);
        changes.AddRange(pendingChanges);
        return result;
    }
}
