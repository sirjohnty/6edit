using System.Text.Json;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

internal sealed record XboxSentContainer(int Container, ulong Version, string ETag, JsonElement Manifest, XboxLocalFile[] Files);
internal sealed record XboxSentState(int Schema, Guid Snapshot, XboxSentContainer[] Containers);
internal sealed record XboxCloudLock(int Schema, string Xuid, string Value, bool Uploaded);
internal sealed record XboxSendEntry(int Container, ulong Version, string State, string PriorETag, JsonElement PriorManifest,
    XboxLocalFile[] PriorFiles, XboxLocalFile[] ExpectedFiles, string[]? ExpectedIds = null, XboxSentContainer? Verified = null);
internal sealed record XboxSendJournal(int Schema, Guid Snapshot, string Xuid, string Outcome, bool UpdateAttempted, XboxSendEntry[] Entries);

public sealed partial class PortableStore
{
    private string XboxSentPath(Guid id) => Path.Combine(XboxEdits, id.ToString("N"), "sent.json");
    private XboxSentState XboxSent(XboxSnapshot snapshot)
    {
        string path = XboxSentPath(snapshot.Id); RejectLinks(path);
        if (!File.Exists(path)) return new(1, snapshot.Id, []);
        if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("The Xbox sent-state record is oversized.");
        var state = JsonSerializer.Deserialize<XboxSentState>(File.ReadAllBytes(path), XboxCloudProtocol.Json) ?? throw new InvalidDataException("The Xbox sent-state record is unreadable.");
        if (state.Schema != 1 || state.Snapshot != snapshot.Id || state.Containers.Select(c => c.Container).Distinct().Count() != state.Containers.Length ||
            state.Containers.Any(c => c.Container < 0 || c.Container >= snapshot.Containers.Length || c.Version == 0 || string.IsNullOrWhiteSpace(c.ETag)))
            throw new InvalidDataException("The Xbox sent-state record does not match this snapshot.");
        foreach (var c in state.Containers)
        {
            var original = snapshot.Containers[c.Container];
            if (c.Files.Length != 0 && (c.Files.Length != original.Atoms.Length || !c.Files.Select(f => f.Name).SequenceEqual(original.Atoms.Select(a => a.Name))) ||
                c.Files.Any(f => f.Size is < 0 or > XboxCloudProtocol.FileLimit || !System.Text.RegularExpressions.Regex.IsMatch(f.Sha256, "^[0-9A-F]{64}$")) ||
                !XboxCloudProtocol.Atoms(c.Manifest).Select(a => a.Name).Order(StringComparer.Ordinal).SequenceEqual(original.Atoms.Select(a => a.Name).Order(StringComparer.Ordinal)))
                throw new InvalidDataException("The Xbox sent-state file mapping changed.");
        }
        return state;
    }
    private void WriteXboxSent(XboxSnapshot snapshot, IEnumerable<XboxSentContainer> updates)
    {
        var previous = XboxSent(snapshot).Containers.ToDictionary(c => c.Container);
        foreach (var item in updates) previous[item.Container] = item;
        string path = XboxSentPath(snapshot.Id); RejectLinks(path);
        XboxCloudProtocol.Record(path, new XboxSentState(1, snapshot.Id, previous.Values.OrderBy(c => c.Container).ToArray()));
    }
    private static bool SameFiles(byte[][] bytes, XboxLocalFile[] files) => bytes.Length == files.Length && bytes.Where((b, i) =>
        b.LongLength != files[i].Size || XboxCloudProtocol.Sha(b) != files[i].Sha256).Any() == false;
    private static bool SameRefs(JsonElement a, JsonElement b) => XboxCloudProtocol.Atoms(a).Select(x => (x.Name, Id: x.Id.Split(',')[0].ToUpperInvariant())).OrderBy(x => x.Name, StringComparer.Ordinal)
        .SequenceEqual(XboxCloudProtocol.Atoms(b).Select(x => (x.Name, Id: x.Id.Split(',')[0].ToUpperInvariant())).OrderBy(x => x.Name, StringComparer.Ordinal));
    private static bool ExpectedRefs(JsonElement manifest, XboxContainer c, string[] ids) => XboxCloudProtocol.Atoms(manifest)
        .Select(a => (a.Name, Id: a.Id.Split(',')[0].ToUpperInvariant())).OrderBy(x => x.Name, StringComparer.Ordinal)
        .SequenceEqual(c.Atoms.Select((a, i) => (a.Name, Id: ids[i].Split(',')[0].ToUpperInvariant())).OrderBy(x => x.Name, StringComparer.Ordinal));
    private static async Task VerifyCloudFiles(XboxCloudProtocol cloud, JsonElement manifest, XboxLocalFile[] expected, CancellationToken token)
    {
        var refs = XboxCloudProtocol.Atoms(manifest).ToDictionary(a => a.Name, StringComparer.Ordinal);
        if (refs.Count != expected.Length) throw new IOException("The cloud file set differs from the intended save.");
        for (int n = 0; n < expected.Length; n++)
        {
            if (!refs.TryGetValue(expected[n].Name, out var atom)) throw new IOException("The cloud file names differ from the intended save.");
            byte[] bytes = await cloud.DownloadAtomAsync(atom.Id, token);
            if (bytes.LongLength != expected[n].Size || XboxCloudProtocol.Sha(bytes) != expected[n].Sha256) throw new IOException("Xbox cloud readback differs from the intended save.");
        }
    }
    private string XboxTransfers(Guid snapshot) => At(Path.Combine("xbox-transfers", snapshot.ToString("N")));
    private async Task<bool> CheckPreviousXboxSend(XboxSnapshot snapshot, XboxCloudProtocol cloud, CancellationToken token)
    {
        string transfers = XboxTransfers(snapshot.Id); RejectLinks(transfers);
        if (!Directory.Exists(transfers)) return false;
        bool checkedAny = false;
        foreach (var folder in Directory.GetDirectories(transfers).OrderBy(x => x, StringComparer.Ordinal))
        {
            RejectLinks(folder);
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) throw new InvalidDataException("The Xbox transfer history contains an unexpected folder.");
            string path = Path.Combine(folder, "transfer.json"); RejectLinks(path);
            if (!File.Exists(path)) continue; // An incomplete preflight with no recorded cloud effect.
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("The Xbox transfer record is oversized.");
            var journal = JsonSerializer.Deserialize<XboxSendJournal>(File.ReadAllBytes(path), XboxCloudProtocol.Json) ?? throw new InvalidDataException("An Xbox transfer record is unreadable.");
            if (journal.Schema != 1 || journal.Snapshot != snapshot.Id || journal.Xuid != snapshot.Account.Xuid) throw new InvalidDataException("The Xbox transfer record belongs to another source.");
            if (journal.Outcome is "verified" or "reconciled" or "not-written") continue;
            var verified = new List<XboxSentContainer>();
            foreach (var entry in journal.Entries)
            {
                if (entry.State == "prepared") continue;
                if (entry.Container < 0 || entry.Container >= snapshot.Containers.Length) throw new InvalidDataException("An Xbox transfer container is invalid.");
                var c = snapshot.Containers[entry.Container];
                (JsonElement Manifest, string ETag) now;
                try { now = await cloud.ManifestAsync(c.Name, token); }
                catch (XboxCloudException ex) when (ex.Status == 404 && entry.ExpectedFiles.Length == 0)
                {
                    if ((await cloud.ListAsync(token)).Any(x => x.GetProperty("fileName").GetString() == c.Name))
                        throw new IOException("A previously deleted Xbox save still appears in the cloud index. Download a fresh source.");
                    verified.Add(new(c.Order, entry.Version, entry.PriorETag, entry.PriorManifest, []));
                    continue;
                }
                if (entry.ExpectedIds is not null && ExpectedRefs(now.Manifest, c, entry.ExpectedIds))
                {
                    await VerifyCloudFiles(cloud, now.Manifest, entry.ExpectedFiles, token);
                    verified.Add(new(c.Order, entry.Version, now.ETag, now.Manifest, entry.ExpectedFiles));
                }
                else if (now.ETag == entry.PriorETag && SameRefs(now.Manifest, entry.PriorManifest))
                    await VerifyCloudFiles(cloud, now.Manifest, entry.PriorFiles, token);
                else throw new IOException("An earlier Xbox upload differs from both its prior and intended state. Download a fresh Xbox source before making further cloud changes. The backup and transfer record were retained.");
            }
            WriteXboxSent(snapshot, verified);
            XboxCloudProtocol.Record(path, journal with { Outcome = "reconciled" });
            checkedAny = true;
        }
        return checkedAny;
    }
    public async Task<int> SendXboxAsync(string folder, IXboxCloudConnection connection, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = LoadXbox(folder, true);
        if (connection.Account.Xuid != snapshot.Account.Xuid) throw new InvalidOperationException("The Xbox app account differs from the account that downloaded these saves. Sign in with the original account.");
        if (PendingOperations().Count != 0) throw new IOException("Review the unresolved local operation before sending Xbox saves.");
        var cloud = new XboxCloudProtocol(connection);
        string lockPath = At(Path.Combine("xbox-locks", snapshot.Account.Xuid + ".json")); RejectLinks(lockPath);
        if (File.Exists(lockPath))
        {
            var left = JsonSerializer.Deserialize<XboxCloudLock>(File.ReadAllBytes(lockPath), XboxCloudProtocol.Json) ?? throw new InvalidDataException("The retained Xbox lock record is unreadable.");
            if (left.Schema != 1 || left.Xuid != snapshot.Account.Xuid || !System.Text.RegularExpressions.Regex.IsMatch(left.Value, "^[A-Za-z0-9+/]{22}==$"))
                throw new InvalidDataException("The retained Xbox lock record is invalid.");
            try { await cloud.UnlockAsync(left.Value, left.Uploaded, token); File.Delete(lockPath); }
            catch (XboxCloudException ex) when (ex.Status is 404 or 409 or 412) { File.Delete(lockPath); }
        }
        string value = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        bool attempted = false;
        XboxCloudProtocol.Record(lockPath, new XboxCloudLock(1, snapshot.Account.Xuid, value, false));
        try
        {
            progress?.Report("Locking GTA VI cloud saves…");
            await cloud.LockAsync(value, token);
            if (await CheckPreviousXboxSend(snapshot, cloud, token))
                throw new IOException("The previous Xbox upload has been checked and its verified results recorded. Select Send to console again to send any remaining local changes.");
            var pending = XboxPending(folder);
            if (pending.Count == 0) return 0;
            var sent = XboxSent(snapshot).Containers.ToDictionary(c => c.Container);
            string transfer = Path.Combine(XboxTransfers(snapshot.Id), Guid.NewGuid().ToString("N")); RejectLinks(transfer);
            Directory.CreateDirectory(transfer);
            progress?.Report("Backing up the current Xbox cloud saves…");
            var fresh = await cloud.DownloadAsync(Path.Combine(transfer, "before"), Guid.NewGuid(), progress, token);
            var plans = new List<XboxSendEntry>();
            foreach (var item in pending)
            {
                var c = item.Container;
                var remote = fresh.Containers.SingleOrDefault(x => x.Name == c.Name) ?? throw new IOException("An edited cloud save was removed. Download a fresh Xbox source.");
                string baselineTag = sent.TryGetValue(c.Order, out var prior) ? prior.ETag : c.ETag;
                var baseline = prior is null ? c.Manifest : prior.Manifest;
                var files = prior is null ? c.Atoms.Select(a => new XboxLocalFile(a.Name, a.Sha256, a.Size)).ToArray() : prior.Files;
                if (remote.ETag != baselineTag || !XboxCloudProtocol.SameManifest(remote.Manifest, baseline) ||
                    !remote.Atoms.Select(a => new XboxLocalFile(a.Name, a.Sha256, a.Size)).OrderBy(a => a.Name, StringComparer.Ordinal).SequenceEqual(files.OrderBy(a => a.Name, StringComparer.Ordinal)))
                    throw new IOException("The Xbox cloud saves changed since download or the last verified send. No save was uploaded. Download a fresh source before editing.");
                if (!c.Name.EndsWith(",savedGame", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("An edited save uses an unsupported cloud container type.");
                var expected = item.Deleted ? [] : item.Bytes.Select((b, n) => new XboxLocalFile(c.Atoms[n].Name, XboxCloudProtocol.Sha(b), b.LongLength)).ToArray();
                plans.Add(new(c.Order, item.Version, "prepared", remote.ETag, remote.Manifest, files, expected));
                for (int n = 0; n < item.Bytes.Length; n++) XboxCloudProtocol.Write(Path.Combine(transfer, $"payload/{c.Order:0000}/{n:0000}.bin"), item.Bytes[n]);
            }
            string journalPath = Path.Combine(transfer, "transfer.json");
            var journal = new XboxSendJournal(1, snapshot.Id, snapshot.Account.Xuid, "in-progress", false, plans.ToArray());
            XboxCloudProtocol.Record(journalPath, journal);
            try
            {
                var verified = new List<XboxSentContainer>();
                for (int i = 0; i < plans.Count; i++)
                {
                    var plan = plans[i]; var c = snapshot.Containers[plan.Container];
                    progress?.Report($"Uploading edited Xbox saves ({i + 1}/{plans.Count})…");
                    var before = await cloud.ManifestAsync(c.Name, token);
                    if (before.ETag != plan.PriorETag || !XboxCloudProtocol.SameManifest(before.Manifest, plan.PriorManifest)) throw new IOException("The cloud changed during upload preparation. No further save was uploaded.");
                    if (plan.ExpectedFiles.Length == 0)
                    {
                        plans[i] = plan with { State = "delete-started" };
                        attempted = true;
                        XboxCloudProtocol.Record(lockPath, new XboxCloudLock(1, snapshot.Account.Xuid, value, true));
                        journal = journal with { UpdateAttempted = true, Entries = plans.ToArray() };
                        XboxCloudProtocol.Record(journalPath, journal);
                        await cloud.DeleteAsync(c, before.ETag, token);
                        try
                        {
                            await cloud.ManifestAsync(c.Name, token);
                            throw new IOException("The deleted Xbox save is still present. The operation needs review.");
                        }
                        catch (XboxCloudException ex) when (ex.Status == 404) { }
                        if ((await cloud.ListAsync(token)).Any(x => x.GetProperty("fileName").GetString() == c.Name))
                            throw new IOException("The deleted Xbox save still appears in the cloud index. The operation needs review.");
                        var deleted = new XboxSentContainer(c.Order, plan.Version, before.ETag, before.Manifest, []);
                        verified.Add(deleted); plans[i] = plans[i] with { State = "verified", Verified = deleted };
                        journal = journal with { Entries = plans.ToArray() }; XboxCloudProtocol.Record(journalPath, journal);
                        continue;
                    }
                    var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                    var remoteRefs = XboxCloudProtocol.Atoms(before.Manifest).ToDictionary(a => a.Name, a => a.Id, StringComparer.Ordinal);
                    var ids = c.Atoms.Select(a => remoteRefs[a.Name]).ToArray();
                    for (int n = 0; n < plan.ExpectedFiles.Length; n++)
                    {
                        if (plan.ExpectedFiles[n] == plan.PriorFiles[n]) continue;
                        byte[] bytes = ReadXboxFile(transfer, $"payload/{c.Order:0000}/{n:0000}.bin", plan.ExpectedFiles[n].Size, plan.ExpectedFiles[n].Sha256);
                        ids[n] = await cloud.UploadAsync(bytes, token);
                        replacements[c.Atoms[n].Name] = ids[n];
                    }
                    var again = await cloud.ManifestAsync(c.Name, token);
                    if (again.ETag != before.ETag || !XboxCloudProtocol.SameManifest(again.Manifest, before.Manifest)) throw new IOException("The cloud changed while preparing the save. Its index was not updated.");
                    plans[i] = plan with { State = "update-started", ExpectedIds = ids };
                    attempted = true;
                    XboxCloudProtocol.Record(lockPath, new XboxCloudLock(1, snapshot.Account.Xuid, value, true));
                    journal = journal with { UpdateAttempted = true, Entries = plans.ToArray() };
                    XboxCloudProtocol.Record(journalPath, journal);
                    await cloud.UpdateAsync(c with { Manifest = before.Manifest }, replacements, before.ETag, token);
                    var result = await cloud.ManifestAsync(c.Name, token);
                    if (!ExpectedRefs(result.Manifest, c, ids)) throw new IOException("The Xbox cloud file references differ from the intended upload.");
                    await VerifyCloudFiles(cloud, result.Manifest, plan.ExpectedFiles, token);
                    var success = new XboxSentContainer(c.Order, plan.Version, result.ETag, result.Manifest, plan.ExpectedFiles);
                    verified.Add(success); plans[i] = plans[i] with { State = "verified", Verified = success };
                    journal = journal with { Entries = plans.ToArray() }; XboxCloudProtocol.Record(journalPath, journal);
                }
                WriteXboxSent(snapshot, verified);
                XboxCloudProtocol.Record(journalPath, journal with { Outcome = "verified" });
                return plans.Count;
            }
            catch
            {
                XboxCloudProtocol.Record(journalPath, journal with { Outcome = attempted ? "needs-review" : "not-written", Entries = plans.ToArray() });
                throw;
            }
        }
        finally
        {
            if (cloud.MayHoldLock)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try { await cloud.UnlockAsync(value, attempted, cleanup.Token); File.Delete(lockPath); }
                catch (Exception ex) { throw new IOException("The Xbox transfer stopped before its lock release was confirmed. Its backup and status were retained. Select Send to console again to check the result and release the lock.", ex); }
            }
            else if (File.Exists(lockPath)) File.Delete(lockPath);
        }
    }
}
