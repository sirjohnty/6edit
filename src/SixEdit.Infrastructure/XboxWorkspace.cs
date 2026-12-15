using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Infrastructure;

internal sealed record XboxLocalFile(string Name, string Sha256, long Size);
internal sealed record XboxLocalRevision(int Schema, Guid Snapshot, int Container, ulong Version, XboxLocalFile[] Files, bool Deleted = false);

public sealed partial class PortableStore : IXboxSource
{
    private sealed record XboxEditContext(int Schema, Guid Store, Guid Operation, Guid Snapshot, int Position);
    private string XboxSupport => new DirectoryInfo(root).Name == "Store" ? Directory.GetParent(root)!.FullName : root;
    private string XboxImports => Path.Combine(XboxSupport, "temp", "xbox-import");
    private string XboxEdits => Path.Combine(XboxSupport, "temp", "xbox-edited");
    public bool IsXboxFolder(string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return string.Equals(Path.GetDirectoryName(full), XboxImports, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(Path.GetFileName(full), "N", out _);
    }
    internal string? XboxFolderForPath(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (string prefix in new[] { XboxImports, XboxEdits })
        {
            if (!full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = Path.GetRelativePath(prefix, full);
            string session = relative.Split(Path.DirectorySeparatorChar)[0];
            if (!Guid.TryParseExact(session, "N", out _)) throw new InvalidDataException("The Xbox workspace identity is invalid.");
            return Path.Combine(XboxImports, session);
        }
        return null;
    }
    private XboxSnapshot LoadXbox(string folder, bool verifyAll = false)
    {
        if (!IsXboxFolder(folder)) throw new InvalidDataException("Choose a downloaded Xbox source.");
        RejectLinks(folder);
        string path = Path.Combine(folder, "snapshot.json"); RejectLinks(path);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 8 * 1024 * 1024) throw new InvalidDataException("The Xbox snapshot is missing or oversized.");
        byte[] bytes = File.ReadAllBytes(path);
        string proof = path + ".sha256"; RejectLinks(proof);
        if (File.ReadAllText(proof) != XboxCloudProtocol.Sha(bytes)) throw new InvalidDataException("The Xbox import manifest changed.");
        var snapshot = JsonSerializer.Deserialize<XboxSnapshot>(bytes, XboxCloudProtocol.Json) ?? throw new InvalidDataException("The Xbox import manifest is unreadable.");
        if (snapshot.Schema != 1 || snapshot.Id.ToString("N") != Path.GetFileName(folder) ||
            !Regex.IsMatch(snapshot.Account.Xuid, "^[0-9]{1,20}$") || snapshot.Containers.Length is < 1 or > 256 ||
            snapshot.Containers.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != snapshot.Containers.Length)
            throw new InvalidDataException("The Xbox snapshot has invalid identities.");
        for (int i = 0; i < snapshot.Containers.Length; i++)
        {
            var c = snapshot.Containers[i]; var refs = XboxCloudProtocol.Atoms(c.Manifest);
            if (c.Order != i || c.Atoms.Length != refs.Length || string.IsNullOrWhiteSpace(c.ETag) ||
                !c.Index.TryGetProperty("fileName", out var indexName) || indexName.GetString() != c.Name)
                throw new InvalidDataException("The downloaded Xbox container mapping changed.");
            for (int n = 0; n < refs.Length; n++)
            {
                var a = c.Atoms[n];
                if (a.Name != refs[n].Name || a.Id != refs[n].Id || a.File != $"containers/{i:0000}/atoms/{n:0000}.bin" ||
                    a.Size is < 0 or > XboxCloudProtocol.FileLimit || !Regex.IsMatch(a.Sha256, "^[0-9A-F]{64}$"))
                    throw new InvalidDataException("The downloaded Xbox file mapping changed.");
                if (verifyAll) ReadXboxFile(folder, a.File, a.Size, a.Sha256);
            }
            if (verifyAll)
            {
                string originalManifest = Path.Combine(folder, $"containers/{i:0000}/manifest.json"); RejectLinks(originalManifest);
                if (new FileInfo(originalManifest).Length > XboxCloudProtocol.FileLimit) throw new InvalidDataException("The original Xbox manifest is oversized.");
                using var document = JsonDocument.Parse(File.ReadAllBytes(originalManifest));
                if (!JsonElement.DeepEquals(document.RootElement, c.Manifest)) throw new InvalidDataException("The original Xbox manifest changed.");
            }
        }
        return snapshot;
    }
    private static byte[] ReadXboxFile(string folder, string relative, long size, string hash)
    {
        string path = Path.GetFullPath(Path.Combine(folder, relative));
        if (!path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("An Xbox file escaped its workspace.");
        RejectLinks(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != size || size > XboxCloudProtocol.FileLimit) throw new InvalidDataException("An Xbox workspace file changed size.");
        byte[] bytes = new byte[file.Length]; file.ReadExactly(bytes);
        if (XboxCloudProtocol.Sha(bytes) != hash) throw new InvalidDataException("An Xbox workspace file changed after verification.");
        return bytes;
    }
    public string XboxSourceName(string folder) => "Source: Xbox Series X|S · " + LoadXbox(folder).Account.Gamertag;
    public string XboxAccountName(string folder) => LoadXbox(folder).Account.Gamertag;
    public string? FindPendingXboxSource(XboxAccount account)
    {
        RejectLinks(XboxImports);
        if (!Directory.Exists(XboxImports)) return null;
        var candidates = new List<(string Folder, DateTimeOffset Created)>();
        foreach (string folder in Directory.GetDirectories(XboxImports))
        {
            if (!IsXboxFolder(folder) || !File.Exists(Path.Combine(folder, "snapshot.json.sha256"))) continue;
            try
            {
                var snapshot = LoadXbox(folder);
                if (snapshot.Account.Xuid == account.Xuid && XboxPending(folder).Count > 0) candidates.Add((folder, snapshot.DownloadedAt));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            { /* Incomplete or damaged earlier imports are retained, never reused. */ }
        }
        return candidates.OrderByDescending(c => c.Created).Select(c => c.Folder).FirstOrDefault();
    }
    public async Task<string> ImportXboxAsync(IXboxCloudConnection connection, IProgress<string>? progress, CancellationToken token)
    {
        Guid session = Guid.NewGuid();
        string folder = Path.Combine(XboxImports, session.ToString("N")); RejectLinks(folder);
        var snapshot = await new XboxCloudProtocol(connection).DownloadAsync(folder, session, progress, token);
        byte[] manifest = File.ReadAllBytes(Path.Combine(folder, "snapshot.json"));
        XboxCloudProtocol.Write(Path.Combine(folder, "snapshot.json.sha256"), Encoding.ASCII.GetBytes(XboxCloudProtocol.Sha(manifest)));
        LoadXbox(folder, true);
        return folder;
    }
    private (string Directory, ulong Version, byte[][] Bytes, bool Deleted) XboxCurrent(string folder, XboxSnapshot snapshot, XboxContainer c)
    {
        string container = Path.Combine(XboxEdits, snapshot.Id.ToString("N"), "containers", c.Order.ToString("0000"));
        RejectLinks(container);
        if (!Directory.Exists(container)) return (Path.Combine(folder, "containers", c.Order.ToString("0000")), 0,
            c.Atoms.Select(a => ReadXboxFile(folder, a.File, a.Size, a.Sha256)).ToArray(), false);
        var versions = new SortedDictionary<ulong, string>();
        foreach (var entry in new DirectoryInfo(container).EnumerateFileSystemInfos())
        {
            RejectLinks(entry.FullName);
            if (entry is not DirectoryInfo || !Regex.IsMatch(entry.Name, "^v[1-9][0-9]*$") || !ulong.TryParse(entry.Name.AsSpan(1), out ulong version) ||
                !versions.TryAdd(version, entry.FullName)) throw new InvalidDataException("The edited Xbox revision layout is unsupported.");
        }
        if (versions.Count == 0) return (Path.Combine(folder, "containers", c.Order.ToString("0000")), 0,
            c.Atoms.Select(a => ReadXboxFile(folder, a.File, a.Size, a.Sha256)).ToArray(), false);
        var latest = versions.Last();
        byte[][] bytes = ReadXboxRevision(latest.Value, snapshot, c, latest.Key);
        return (latest.Value, latest.Key, bytes, XboxRevisionDeleted(latest.Value));
    }
    private static bool XboxRevisionDeleted(string folder) =>
        JsonSerializer.Deserialize<XboxLocalRevision>(File.ReadAllBytes(Path.Combine(folder, "revision.json")), XboxCloudProtocol.Json)!.Deleted;
    private static byte[][] ReadXboxRevision(string folder, XboxSnapshot snapshot, XboxContainer c, ulong version)
    {
        string path = Path.Combine(folder, "revision.json"); RejectLinks(path);
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The Xbox revision manifest is oversized.");
        var revision = JsonSerializer.Deserialize<XboxLocalRevision>(File.ReadAllBytes(path), XboxCloudProtocol.Json) ?? throw new InvalidDataException("An Xbox edited revision is incomplete.");
        if (revision.Schema != 1 || revision.Snapshot != snapshot.Id || revision.Container != c.Order || revision.Version != version || revision.Files.Length != c.Atoms.Length)
            throw new InvalidDataException("An Xbox edited revision does not match its import.");
        var bytes = new byte[c.Atoms.Length][];
        for (int n = 0; n < bytes.Length; n++)
        {
            var f = revision.Files[n];
            if (f.Name != c.Atoms[n].Name) throw new InvalidDataException("The Xbox edited file order changed.");
            bytes[n] = ReadXboxFile(folder, $"atoms/{n:0000}.bin", f.Size, f.Sha256);
            if (f.Name is not ("Save Game Data" or "Save Game Header") && f.Sha256 != c.Atoms[n].Sha256)
                throw new InvalidDataException("An unsupported Xbox file was changed.");
        }
        return bytes;
    }
    private static PcStoryPackage XboxPackage(XboxContainer c, byte[][] bytes, CancellationToken token)
    {
        int data = Array.FindIndex(c.Atoms, a => a.Name == "Save Game Data");
        int header = Array.FindIndex(c.Atoms, a => a.Name == "Save Game Header");
        if (data < 0 || header < 0) throw new InvalidDataException("The Xbox story data/header pair is incomplete.");
        var package = PcStoryPackage.Open(bytes[data], token);
        if (!package.Companion.AsSpan().SequenceEqual(bytes[header])) throw new InvalidDataException("The Xbox story data and provider header disagree.");
        string name = c.Name.Split(',')[0];
        if (!name.Equals($"SARC{package.Index:0000}", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The Xbox slot name does not match its story header.");
        return package;
    }
    private static TargetComponent[] XboxScope(XboxContainer c, byte[][] bytes, ulong version, bool deleted = false) =>
        bytes.Select((b, n) => new TargetComponent(n.ToString("0000"), b)).Append(new("manifest", Encoding.UTF8.GetBytes(c.Manifest.GetRawText())))
            .Append(new("revision", Encoding.ASCII.GetBytes((deleted ? "deleted:" : "") + version.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToArray();
    private static string XboxFingerprint(XboxContainer c, byte[][] bytes, ulong version) =>
        XboxCloudProtocol.Sha(JsonSerializer.SerializeToUtf8Bytes(Describe(XboxScope(c, bytes, version))));
    internal SaveProfile DiscoverXbox(string folder, CancellationToken token)
    {
        var snapshot = LoadXbox(folder);
        var slots = Enumerable.Range(0, 16).Select(n => new SaveSlot(n, SlotState.Empty, [])).ToArray();
        foreach (var c in snapshot.Containers)
        {
            string name = c.Name.Split(',')[0];
            if (!Regex.IsMatch(name, "^SARC[0-9]{4}$", RegexOptions.IgnoreCase)) continue;
            if (!int.TryParse(name.AsSpan(4), out int index) || index > 15) continue;
            int position = index == 15 ? 0 : index + 1;
            if (slots[position].State != SlotState.Empty) { slots[position] = new(position, SlotState.Ambiguous, []); continue; }
            try
            {
                var current = XboxCurrent(folder, snapshot, c);
                if (current.Deleted) continue;
                var package = XboxPackage(c, current.Bytes, token);
                slots[position] = new(position, SlotState.Present, [current.Directory], XboxFingerprint(c, current.Bytes, current.Version), package.Summary.Header);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { slots[position] = new(position, SlotState.Unsupported, []); }
        }
        return new(folder, slots);
    }
    private (XboxSnapshot Snapshot, XboxContainer Container, string Directory, ulong Version, byte[][] Bytes, PcStoryPackage Package, bool Deleted) CaptureXbox(string folder, int position, CancellationToken token)
    {
        var snapshot = LoadXbox(folder);
        int index = position == 0 ? 15 : position - 1;
        var entries = snapshot.Containers.Where(c => c.Name.Split(',')[0].Equals($"SARC{index:0000}", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length != 1) throw new InvalidDataException("Select a complete, unambiguous downloaded Xbox slot.");
        var c = entries[0]; var current = XboxCurrent(folder, snapshot, c);
        return (snapshot, c, current.Directory, current.Version, current.Bytes, XboxPackage(c, current.Bytes, token), current.Deleted);
    }
    internal StoryDetails ReadXboxDetails(SaveSlot slot, CancellationToken token)
    {
        string folder = XboxFolderForPath(slot.RevisionPaths.Single()) ?? throw new InvalidDataException("The Xbox slot has no import context.");
        var current = CaptureXbox(folder, slot.Position, token);
        if (slot.Fingerprint != XboxFingerprint(current.Container, current.Bytes, current.Version)) throw new IOException("The Xbox slot changed. Select it again.");
        return current.Package.Summary.Details;
    }
    internal CapturedSlot CaptureXboxOriginal(SaveProfile profile, SaveSlot slot, CancellationToken token)
    {
        var current = CaptureXbox(profile.Folder, slot.Position, token);
        if (slot.Fingerprint != XboxFingerprint(current.Container, current.Bytes, current.Version)) throw new IOException("The Xbox slot changed. Select it again.");
        return new(current.Container.Name, current.Version.ToString(), slot.Position, slot.Fingerprint!, current.Package.ContainerComponents());
    }
    private ReplacementReview ReviewXboxReplacement(SaveProfile profile, SaveSlot slot, string input, CancellationToken token)
    {
        var current = CaptureXbox(profile.Folder, slot.Position, token);
        if (current.Deleted || !profile.Slots.Contains(slot) || slot.State != SlotState.Present || slot.Fingerprint != XboxFingerprint(current.Container, current.Bytes, current.Version))
            throw new IOException("The Xbox slot changed or is unavailable. Select it again.");
        using var stream = OpenReplacementFile(input); byte[] bytes = ReadReplacementFile(stream);
        var incoming = PcStoryPackage.Open(bytes, token).ForDestination(slot.Position, token);
        return new(current.Package.Summary, incoming.Summary, profile.Folder, slot.Position, current.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Path.GetFullPath(input), XboxCloudProtocol.Sha(bytes), Describe(XboxScope(current.Container, current.Bytes, current.Version)));
    }
    private SaveEditReview ReviewXboxEdit(SaveProfile profile, SaveSlot slot, CancellationToken token)
    {
        var current = CaptureXbox(profile.Folder, slot.Position, token);
        int data = Array.FindIndex(current.Container.Atoms, a => a.Name == "Save Game Data");
        string input = Path.Combine(current.Directory, "atoms", data.ToString("0000") + ".bin");
        var review = ReviewXboxReplacement(profile, slot, input, token);
        return new(input, review.InputHash, current.Package.Summary, review, Maximum(current.Package, token));
    }
    private void CommitXboxPackage(ReplacementReview review, PcStoryPackage package, CancellationToken token)
    {
        var current = CaptureXbox(review.Profile, review.Position, token);
        if (current.Deleted || current.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) != review.Revision ||
            !Describe(XboxScope(current.Container, current.Bytes, current.Version)).SequenceEqual(review.Reviewed))
            throw new IOException("The Xbox slot changed after comparison. Open it again.");
        if (package.Index != current.Package.Index) throw new InvalidDataException("The Xbox replacement belongs to another slot.");
        if (package.Data.AsSpan().SequenceEqual(current.Package.Data)) throw new InvalidOperationException("No Xbox save values changed.");
        if (current.Version == ulong.MaxValue) throw new IOException("The Xbox revision counter is full.");
        ulong next = current.Version + 1;
        Guid operation = Guid.NewGuid();
        string stage = At(Path.Combine("staging", "xbox-" + operation.ToString("N"))); RejectLinks(stage);
        string evidence = At(Path.Combine("operations", operation.ToString("N"))); RejectLinks(evidence);
        Directory.CreateDirectory(evidence);
        PublishJson(Path.Combine(evidence, "xbox-edit.json"), new XboxEditContext(1, id, operation, current.Snapshot.Id, review.Position), null);
        var bytes = current.Bytes.Select((b, n) => current.Container.Atoms[n].Name switch
        { "Save Game Data" => package.Data, "Save Game Header" => package.Companion, _ => b }).ToArray();
        for (int n = 0; n < bytes.Length; n++) XboxCloudProtocol.Write(Path.Combine(stage, $"atoms/{n:0000}.bin"), bytes[n]);
        var revision = new XboxLocalRevision(1, current.Snapshot.Id, current.Container.Order, next,
            bytes.Select((b, n) => new XboxLocalFile(current.Container.Atoms[n].Name, XboxCloudProtocol.Sha(b), b.LongLength)).ToArray());
        XboxCloudProtocol.Write(Path.Combine(stage, "revision.json"), JsonSerializer.SerializeToUtf8Bytes(revision, XboxCloudProtocol.Json));
        var expected = Describe(XboxScope(current.Container, bytes, next));
        var target = new XboxRevisionTarget(this, review.Profile, review.Position, stage, next, review.Reviewed, expected);
        CommitProtected(operation, target, review.Reviewed, expected, token);
    }
    private sealed class XboxRevisionTarget(PortableStore store, string source, int position, string? stage = null, ulong next = 0,
        IReadOnlyList<ExpectedComponent>? before = null, IReadOnlyList<ExpectedComponent>? expected = null) : IProtectedTarget
    {
        public string Identity => "Xbox/" + Path.GetFileName(source) + "/slot/" + position;
        public IReadOnlyList<TargetComponent> ReadScope()
        {
            var current = store.CaptureXbox(source, position, default);
            return XboxScope(current.Container, current.Bytes, current.Version, current.Deleted);
        }
        public void ApplyPrepared()
        {
            if (stage is null || before is null || expected is null) throw new InvalidOperationException();
            var current = store.CaptureXbox(source, position, default);
            if (!Describe(ReadScope()).SequenceEqual(before)) throw new IOException("The local Xbox slot changed before publication.");
            byte[][] prepared = ReadXboxRevision(stage, current.Snapshot, current.Container, next);
            if (!Describe(XboxScope(current.Container, prepared, next, XboxRevisionDeleted(stage))).SequenceEqual(expected)) throw new IOException("The prepared Xbox edit changed.");
            string destination = Path.Combine(store.XboxEdits, current.Snapshot.Id.ToString("N"), "containers", current.Container.Order.ToString("0000"), "v" + next);
            RejectLinks(stage); RejectLinks(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(stage, destination);
        }
    }
    public string CheckXboxEdit(Guid operation)
    {
        var context = ReadJson<XboxEditContext>(At(Path.Combine("operations", operation.ToString("N"), "xbox-edit.json")));
        if (context.Schema != 1 || context.Store != id || context.Operation != operation || context.Snapshot == Guid.Empty)
            throw new InvalidDataException("The Xbox operation context is invalid.");
        string source = Path.Combine(XboxImports, context.Snapshot.ToString("N"));
        return Reconcile(operation, new XboxRevisionTarget(this, source, context.Position));
    }
    public bool HasXboxEdits(string folder)
    {
        var snapshot = LoadXbox(folder);
        if (File.Exists(At(Path.Combine("xbox-locks", snapshot.Account.Xuid + ".json")))) return true;
        var sent = XboxSent(snapshot).Containers.ToDictionary(c => c.Container);
        foreach (var c in snapshot.Containers)
        {
            string container = Path.Combine(XboxEdits, snapshot.Id.ToString("N"), "containers", c.Order.ToString("0000")); RejectLinks(container);
            if (!Directory.Exists(container)) continue;
            var versions = new List<(ulong Number, string Folder)>();
            foreach (var entry in new DirectoryInfo(container).EnumerateFileSystemInfos())
            {
                RejectLinks(entry.FullName);
                if (entry is not DirectoryInfo || !Regex.IsMatch(entry.Name, "^v[1-9][0-9]*$") || !ulong.TryParse(entry.Name.AsSpan(1), out ulong n))
                    throw new InvalidDataException("The Xbox edit layout is unsupported.");
                versions.Add((n, entry.FullName));
            }
            if (versions.Count == 0) continue;
            var latest = versions.MaxBy(v => v.Number);
            string path = Path.Combine(latest.Folder, "revision.json"); RejectLinks(path);
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The Xbox revision record is oversized.");
            var revision = JsonSerializer.Deserialize<XboxLocalRevision>(File.ReadAllBytes(path), XboxCloudProtocol.Json) ?? throw new InvalidDataException("The Xbox edit is incomplete.");
            if (revision.Schema != 1 || revision.Snapshot != snapshot.Id || revision.Container != c.Order || revision.Version != latest.Number)
                throw new InvalidDataException("The Xbox edit record does not match its import.");
            var baseline = sent.TryGetValue(c.Order, out var uploaded) ? uploaded.Files : c.Atoms.Select(a => new XboxLocalFile(a.Name, a.Sha256, a.Size)).ToArray();
            if (revision.Deleted ? uploaded is null || uploaded.Files.Length != 0 : !revision.Files.SequenceEqual(baseline)) return true;
        }
        return false;
    }
    private List<(XboxContainer Container, ulong Version, byte[][] Bytes, bool Deleted)> XboxPending(string folder)
    {
        var snapshot = LoadXbox(folder);
        var sent = XboxSent(snapshot).Containers.ToDictionary(c => c.Container);
        var pending = new List<(XboxContainer, ulong, byte[][], bool)>();
        foreach (var c in snapshot.Containers)
        {
            var current = XboxCurrent(folder, snapshot, c);
            if (current.Version == 0) continue;
            XboxPackage(c, current.Bytes, default);
            var baseline = sent.TryGetValue(c.Order, out var uploaded) ? uploaded.Files : c.Atoms.Select(a => new XboxLocalFile(a.Name, a.Sha256, a.Size)).ToArray();
            if (uploaded is not null && current.Version < uploaded.Version) throw new InvalidDataException("The local Xbox save was rolled back behind its last verified upload.");
            if (current.Deleted ? uploaded is null || uploaded.Files.Length != 0 : !SameFiles(current.Bytes, baseline))
                pending.Add((c, current.Version, current.Bytes, current.Deleted));
        }
        return pending;
    }
}

public sealed class SaveSourceReader(PcSourceReader pc, PortableStore store) : IPcSourceReader, IStoryDetailsReader, IOriginalReader
{
    public IReadOnlyList<SaveProfile> Discover(string folder, CancellationToken token) => store.IsXboxFolder(folder) ? [store.DiscoverXbox(folder, token)] : pc.Discover(folder, token);
    public StoryDetails ReadDetails(SaveSlot slot, CancellationToken token) => slot.RevisionPaths.Count == 1 && store.XboxFolderForPath(slot.RevisionPaths[0]) is not null ?
        store.ReadXboxDetails(slot, token) : pc.ReadDetails(slot, token);
    public CapturedSlot Capture(SaveProfile profile, SaveSlot slot, CancellationToken token) => store.IsXboxFolder(profile.Folder) ? store.CaptureXboxOriginal(profile, slot, token) : pc.Capture(profile, slot, token);
}
