using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

internal sealed record XboxAtom(string Name, string Id, string File, long Size, string Sha256);
internal sealed record XboxContainer(int Order, string Name, string DisplayName, string ETag, JsonElement Index, JsonElement Manifest, XboxAtom[] Atoms);
internal sealed record XboxSnapshot(int Schema, Guid Id, XboxAccount Account, DateTimeOffset DownloadedAt, XboxContainer[] Containers);
internal sealed class XboxCloudException(int status, string message) : IOException(message) { internal int Status { get; } = status; }

internal sealed class XboxCloudProtocol(IXboxCloudConnection connection)
{
    internal const string Scid = "00000000-0000-0000-0000-00007952987a";
    internal const string Pfn = "RockstarGamesInc.28872443D20A7_k2ss7vbb13xte";
    internal const int FileLimit = 16 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, AllowDuplicateProperties = false };
    private string? lockId;
    internal bool MayHoldLock => lockId is not null;

    internal static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    internal static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { file.Write(bytes); file.Flush(true); }
        using var check = File.OpenRead(path);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(check), SHA256.HashData(bytes)))
            throw new IOException("An Xbox backup or prepared file failed disk readback verification.");
    }
    internal static void Record<T>(string path, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Write(stage, bytes); File.Move(stage, path, true);
    }
    private static JsonElement Parse(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }
    private async Task<XboxReply> Call(string method, string path, CancellationToken token, byte[]? body = null,
        IReadOnlyDictionary<string, string>? extra = null, params int[] expected)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { ["x-xbl-contract-version"] = "107", ["x-xbl-pfn"] = Pfn, ["Accept"] = "application/json", ["Accept-Encoding"] = "identity",
            ["MS-CV"] = Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('=') + ".0" };
        if (body is not null) headers["Content-Type"] = "application/json";
        if (lockId is not null) headers["x-xbl-lock-ext"] = lockId;
        if (extra is not null) foreach (var p in extra) headers[p.Key] = p.Value;
        var reply = await connection.RequestAsync(method, path, body, headers, token);
        if (!(expected.Length == 0 ? reply.Status == 200 : expected.Contains(reply.Status)))
            throw new XboxCloudException(reply.Status, $"Xbox cloud {method} failed (HTTP {reply.Status}). " + (reply.Status == 409 ? "The cloud saves are locked. Close the game and let it finish syncing before trying again." :
                reply.Status == 401 || reply.Status == 403 ? "Check the account signed into the Xbox app." : "No automatic write retry was attempted."));
        if (reply.Body.Length > FileLimit) throw new InvalidDataException("The cloud response exceeds the supported size.");
        return reply;
    }
    internal static (string Name, string Id, long? Size)[] Atoms(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("atoms", out var raw) && !manifest.TryGetProperty("Atoms", out raw)) throw new InvalidDataException("The cloud manifest has no atoms.");
        var atoms = new List<(string, string, long?)>();
        if (raw.ValueKind == JsonValueKind.Object)
            foreach (var p in raw.EnumerateObject()) atoms.Add((p.Name, p.Value.GetString() ?? "", null));
        else if (raw.ValueKind == JsonValueKind.Array)
            foreach (var a in raw.EnumerateArray())
            {
                string Text(string lower, string upper) => (a.TryGetProperty(lower, out var v) ? v : a.GetProperty(upper)).GetString() ?? "";
                long? size = a.TryGetProperty("size", out var s) || a.TryGetProperty("Size", out s) ? s.GetInt64() : null;
                atoms.Add((Text("name", "Name"), Text("atom", "Atom"), size));
            }
        else throw new InvalidDataException("The cloud manifest atom shape is unsupported.");
        if (atoms.Count > 256 || atoms.Select(a => a.Item1).Distinct(StringComparer.Ordinal).Count() != atoms.Count ||
            atoms.Any(a => string.IsNullOrWhiteSpace(a.Item1) || a.Item1.Length > 512 ||
                !Guid.TryParseExact(a.Item2.Split(',')[0], "D", out _) ||
                a.Item2.Split(',').Length > 2 || a.Item2.Contains(',') && !a.Item2.EndsWith(",binary", StringComparison.OrdinalIgnoreCase) || a.Item3 is < 0 or > FileLimit))
            throw new InvalidDataException("The cloud manifest contains invalid or duplicate file references.");
        return atoms.ToArray();
    }
    internal static bool SameManifest(JsonElement a, JsonElement b)
    {
        JsonNode Normalise(JsonElement element)
        {
            var root = JsonNode.Parse(element.GetRawText())!.AsObject();
            string key = root.ContainsKey("atoms") ? "atoms" : "Atoms";
            if (root[key] is JsonArray list)
            {
                string Name(JsonNode? n) => (n?["name"] ?? n?["Name"])!.GetValue<string>();
                var ordered = list.OrderBy(Name, StringComparer.Ordinal).Select(n => n!.DeepClone()).ToArray();
                root[key] = new JsonArray(ordered);
            }
            return root;
        }
        // JSON object/member order is not a cloud version. Keep the downloaded
        // representation untouched and normalise only temporary comparisons.
        return JsonNode.DeepEquals(Normalise(a), Normalise(b));
    }
    internal async Task<JsonElement[]> ListAsync(CancellationToken token)
    {
        var containers = new List<JsonElement>();
        var names = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? next = null;
        for (int page = 0; page < 100; page++)
        {
            string path = "?maxItems=100" + (next is null ? "" : "&continuationToken=" + Uri.EscapeDataString(next));
            var root = Parse((await Call("GET", path, token)).Body);
            if (!root.TryGetProperty("blobs", out var blobs) || blobs.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Xbox cloud returned no container index.");
            foreach (var entry in blobs.EnumerateArray())
            {
                string name = entry.GetProperty("fileName").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512) throw new InvalidDataException("Xbox returned an invalid container name.");
                if (names.TryGetValue(name, out var prior))
                { if (!JsonElement.DeepEquals(prior, entry)) throw new InvalidDataException("Xbox returned conflicting entries for a save container."); continue; }
                if (containers.Count >= 256) throw new InvalidDataException("The cloud container count exceeds the supported limit.");
                names.Add(name, entry); containers.Add(entry);
            }
            next = root.TryGetProperty("pagingInfo", out var paging) && paging.TryGetProperty("continuationToken", out var n) ? n.GetString() : null;
            if (string.IsNullOrEmpty(next)) return containers.ToArray();
            if (!tokens.Add(next)) throw new InvalidDataException("Xbox cloud repeated an index page.");
        }
        throw new InvalidDataException("Xbox cloud returned too many index pages.");
    }
    internal async Task<(JsonElement Manifest, string ETag)> ManifestAsync(string name, CancellationToken token)
    {
        var reply = await Call("GET", "/" + Uri.EscapeDataString(name).Replace("%2C", ",", StringComparison.OrdinalIgnoreCase), token);
        var manifest = Parse(reply.Body); Atoms(manifest);
        string etag = reply.Headers.FirstOrDefault(p => p.Key.Equals("etag", StringComparison.OrdinalIgnoreCase)).Value ?? "";
        if (string.IsNullOrWhiteSpace(etag)) throw new InvalidDataException("Xbox did not supply a save version. Download/upload was refused.");
        return (manifest, etag);
    }
    internal async Task<byte[]> DownloadAtomAsync(string id, CancellationToken token) =>
        (await Call("GET", "/" + Uri.EscapeDataString(id.Contains(',') ? id : id + ",binary").Replace("%2C", ",", StringComparison.OrdinalIgnoreCase), token)).Body;

    internal async Task<XboxSnapshot> DownloadAsync(string destination, Guid id, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("The Xbox download destination already exists.");
        Directory.CreateDirectory(destination);
        var index = await ListAsync(token);
        if (index.Length == 0) throw new InvalidDataException("This Xbox account has no GTA VI cloud saves. Save and close the game on the console, allow it to sync, then try again.");
        var containers = new List<XboxContainer>();
        long total = 0;
        for (int i = 0; i < index.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string name = index[i].GetProperty("fileName").GetString()!;
            progress?.Report($"Downloading Xbox saves ({i + 1}/{index.Length})…");
            var (manifest, etag) = await ManifestAsync(name, token);
            var atoms = new List<XboxAtom>();
            var entries = Atoms(manifest);
            for (int n = 0; n < entries.Length; n++)
            {
                var entry = entries[n]; byte[] bytes = await DownloadAtomAsync(entry.Id, token);
                if (entry.Size is long size && bytes.LongLength != size) throw new IOException("An Xbox download does not match its manifest size.");
                total += bytes.LongLength;
                if (total > 512L * 1024 * 1024) throw new InvalidDataException("The Xbox download exceeds the supported total size.");
                string file = $"containers/{i:0000}/atoms/{n:0000}.bin";
                Write(Path.Combine(destination, file), bytes);
                atoms.Add(new(entry.Name, entry.Id, file, bytes.LongLength, Sha(bytes)));
            }
            var again = await ManifestAsync(name, token);
            if (again.ETag != etag || !SameManifest(manifest, again.Manifest)) throw new IOException("The Xbox saves changed during download. Download a fresh snapshot.");
            Write(Path.Combine(destination, $"containers/{i:0000}/manifest.json"), Encoding.UTF8.GetBytes(manifest.GetRawText()));
            string display = index[i].TryGetProperty("displayName", out var d) ? d.GetString() ?? name : name;
            containers.Add(new(i, name, display, etag, index[i], manifest, atoms.ToArray()));
        }
        var latest = await ListAsync(token);
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(index), JsonSerializer.SerializeToElement(latest)))
            throw new IOException("The Xbox cloud index changed during download. The partial snapshot was retained.");
        var snapshot = new XboxSnapshot(1, id, connection.Account, DateTimeOffset.UtcNow, containers.ToArray());
        Write(Path.Combine(destination, "snapshot.json"), JsonSerializer.SerializeToUtf8Bytes(snapshot, Json));
        return snapshot;
    }

    internal async Task LockAsync(string value, CancellationToken token)
    {
        lockId = value;
        try { await Call("PUT", "/lock?friendlyName=6edit", token, extra: new Dictionary<string, string> { ["x-xbl-lock-ver"] = "1" }, expected: [200, 201]); }
        catch (XboxCloudException) { lockId = null; throw; }
    }
    internal async Task UnlockAsync(string value, bool uploaded, CancellationToken token)
    {
        lockId = value;
        await Call("DELETE", "/lock?newSavesUploaded=" + (uploaded ? "true" : "false"), token, expected: [200, 204]);
        lockId = null;
    }
    internal async Task<string> UploadAsync(byte[] bytes, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("D").ToUpperInvariant();
        var reply = Parse((await Call("POST", "/atoms/" + id, token, JsonSerializer.SerializeToUtf8Bytes(new { size = bytes.Length }), expected: [200, 201])).Body);
        string text = (reply.TryGetProperty("blobUri", out var u) ? u : reply.GetProperty("BlobUri")).GetString() ?? "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || !TrustedBlob(uri)) throw new InvalidDataException("Xbox supplied an untrusted upload destination.");
        var blocks = new List<string>();
        for (int offset = 0, n = 0; offset < bytes.Length; offset += 4 * 1024 * 1024, n++)
        {
            byte[] number = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(number, n);
            string block = Convert.ToBase64String(number); blocks.Add(block);
            string address = text + (string.IsNullOrEmpty(uri.Query) ? "?" : "&") + "comp=block&blockid=" + Uri.EscapeDataString(block);
            await connection.UploadBlockAsync(new Uri(address), bytes.AsSpan(offset, Math.Min(4 * 1024 * 1024, bytes.Length - offset)).ToArray(), token);
        }
        await Call("POST", "/atoms/" + id + "?commit=true", token,
            JsonSerializer.SerializeToUtf8Bytes(new { blockIds = blocks, size = bytes.Length }), expected: [200, 201, 204]);
        return id + ",binary";
    }
    internal static bool TrustedBlob(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Fragment) && uri.DnsSafeHost.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase) &&
        uri.DnsSafeHost.Length > ".blob.core.windows.net".Length;
    internal async Task UpdateAsync(XboxContainer container, IReadOnlyDictionary<string, string> replacements, string etag, CancellationToken token)
    {
        if (!container.Name.EndsWith(",savedGame", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The cloud save does not use the supported upload protocol.");
        string name = container.Name[..^",savedGame".Length];
        var current = Atoms(container.Manifest).ToDictionary(a => a.Name, a => a.Id, StringComparer.Ordinal);
        if (current.Count != container.Atoms.Length || container.Atoms.Any(a => !current.ContainsKey(a.Name))) throw new InvalidDataException("The cloud file set changed.");
        var refs = container.Atoms.Select(a => new { name = a.Name, atom = (replacements.TryGetValue(a.Name, out var id) ? id : current[a.Name]).Split(',')[0] }).ToArray();
        string query = "?clientFileTime=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O")) + "&displayName=" + Uri.EscapeDataString(container.DisplayName);
        await Call("PUT", "/savedgames/" + Uri.EscapeDataString(name) + query, token, JsonSerializer.SerializeToUtf8Bytes(new { atoms = refs }),
            new Dictionary<string, string> { ["If-Match"] = etag }, 200, 201, 204);
    }
    internal Task DeleteAsync(XboxContainer container, string etag, CancellationToken token)
    {
        string name = container.Name.Split(',')[0];
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^SARC[0-9]{4}$") ||
            !container.Name.Equals(name + ",savedGame", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(etag))
            throw new InvalidDataException("Only a verified story save container can be deleted.");
        return Call("DELETE", "/savedgames/" + Uri.EscapeDataString(name), token,
            extra: new Dictionary<string, string> { ["If-Match"] = etag }, expected: [200, 204]);
    }
}
