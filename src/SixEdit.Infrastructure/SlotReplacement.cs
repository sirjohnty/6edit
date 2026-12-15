using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : ISlotReplacement
{
    private sealed record ReplacementContext(int SchemaVersion, Guid StoreId, Guid OperationId, string Profile,
        int Position, string InputHash, string? PriorRevision, string NextRevision, string? StagingFolder = null);

    public bool CanReplace(SaveProfile? profile, SaveSlot slot) => profile is not null &&
        profile.Slots.Contains(slot) && (IsXboxFolder(profile.Folder) ? slot.State == SlotState.Present : slot.State is SlotState.Present or SlotState.Empty);

    public ReplacementReview Review(SaveProfile profile, SaveSlot slot, string input, CancellationToken token)
    {
        if (!CanReplace(profile, slot)) throw new InvalidDataException("Choose a complete save or an empty slot.");
        if (IsXboxFolder(profile.Folder)) return ReviewXboxReplacement(profile, slot, input, token);
        string folder = CheckReplacementProfile(profile.Folder);
        var capture = new PcSourceReader(root).CaptureCurrent(folder, slot.Position, token);
        if ((capture is null) != (slot.State == SlotState.Empty) ||
            capture is not null && (capture.Fingerprint != slot.Fingerprint ||
                !slot.RevisionPaths.SequenceEqual([Path.Combine(folder, capture.Container, capture.Revision)], StringComparer.OrdinalIgnoreCase)))
            throw new IOException("The destination changed. Select the slot again.");
        SaveSummary? current = null;
        if (capture is not null)
        {
            var package = PcStoryPackage.Open(capture.Components[0].Bytes, token);
            if (!package.Companion.AsSpan().SequenceEqual(capture.Components[1].Bytes) ||
                package.Index != (slot.Position == 0 ? 15 : slot.Position - 1))
                throw new InvalidDataException("The destination's story and provider header do not match.");
            current = package.Summary;
        }
        string path = Path.GetFullPath(input);
        using var stream = OpenReplacementFile(path);
        byte[] original = ReadReplacementFile(stream);
        var incoming = PcStoryPackage.Open(original, token).ForDestination(slot.Position, token);
        return new(current, incoming.Summary, folder, slot.Position,
            capture?.Revision, path, Convert.ToHexString(SHA256.HashData(original)), Describe(Scope(capture)));
    }

    public void Commit(ReplacementReview review, CancellationToken token)
    {
        string profile = CheckReplacementProfile(review.Profile);
        if (!profile.Equals(review.Profile, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The selected profile moved.");
        using var input = OpenReplacementFile(review.InputPath);
        byte[] original = ReadReplacementFile(input);
        if (Convert.ToHexString(SHA256.HashData(original)) != review.InputHash)
            throw new IOException("The new save changed after comparison. Choose it again.");
        var package = PcStoryPackage.Open(original, token).ForDestination(review.Position, token);
        CommitPackage(review, package, original, token);
    }

    private void CommitPackage(ReplacementReview review, PcStoryPackage package, byte[] original, CancellationToken token)
    {
        if (IsXboxFolder(review.Profile)) { CommitXboxPackage(review, package, token); return; }
        string profile = CheckReplacementProfile(review.Profile);
        token.ThrowIfCancellationRequested();
        var target = new RevisionTarget(this, profile, review.Position);
        var capture = target.Capture();
        if (capture?.Revision != review.Revision || !Describe(Scope(capture)).SequenceEqual(review.Reviewed))
            throw new IOException("The destination changed after comparison. Select the slot again.");
        if (capture is not null && capture.Components[0].Bytes.AsSpan().SequenceEqual(package.Data))
            throw new InvalidOperationException("This slot already contains the selected save.");

        ulong highest = 0;
        if (capture is not null)
        {
            foreach (var entry in new DirectoryInfo(Path.Combine(profile, capture.Container)).EnumerateFileSystemInfos())
            {
                if (!ulong.TryParse(entry.Name.AsSpan(1), out ulong version) || entry.Name != $"v{version}")
                    throw new IOException("The destination revision layout changed.");
                highest = Math.Max(highest, version);
            }
        }
        if (highest == ulong.MaxValue) throw new InvalidDataException("The destination revision counter is full.");
        string next = $"v{highest + 1}";
        var operationId = Guid.NewGuid();
        string operation = At(Path.Combine("operations", operationId.ToString("N")));
        // Preparation must be on the destination volume so publishing the complete
        // container/generation can use a single no-overwrite directory rename.
        string staging = Path.Combine(Path.GetDirectoryName(profile)!, ".6edit-staging-" + operationId.ToString("N"));
        string stagedContainer = Path.Combine(staging, PcSourceReader.FolderName(review.Position));
        string staged = Path.Combine(stagedContainer, next);
        RejectLinks(operation);
        RejectLinks(staged);
        if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException("The preparation folder is occupied.");
        Directory.CreateDirectory(operation);
        WriteVerified(Path.Combine(operation, "original.asav"), original, review.InputHash);
        PublishJson(Path.Combine(operation, "replacement.json"), new ReplacementContext(1, id, operationId,
            profile, review.Position, review.InputHash, capture?.Revision, next, staging), null);
        Directory.CreateDirectory(staged);
        var components = new List<TargetComponent>();
        var containerComponents = capture?.Components ?? package.ContainerComponents();
        foreach (var component in containerComponents)
        {
            token.ThrowIfCancellationRequested();
            var bytes = component.Name switch { "0" => package.Data, "1" => package.Companion, _ => component.Bytes };
            WriteVerified(Path.Combine(staged, component.Name), bytes, Convert.ToHexString(SHA256.HashData(bytes)));
            components.Add(new(component.Name, bytes));
        }
        components.Add(new("revision", Encoding.ASCII.GetBytes(next)));
        var expected = Describe(components);
        target.Prepare(staged, next, review.Reviewed, expected);
        CommitProtected(operationId, target, review.Reviewed, expected, token);
        // Remove only empty preparation directories after verified publication.
        try
        {
            if (Directory.Exists(stagedContainer)) Directory.Delete(stagedContainer);
            Directory.Delete(staging);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public string Check(Guid operation, SaveProfile profile)
    {
        var context = ReadJson<ReplacementContext>(At(Path.Combine("operations", operation.ToString("N"), "replacement.json")));
        if (context.SchemaVersion != 1 || context.StoreId != id || context.OperationId != operation ||
            !CheckReplacementProfile(profile.Folder).Equals(context.Profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select the profile recorded for this replacement.");
        return Reconcile(operation, new RevisionTarget(this, context.Profile, context.Position));
    }

    private static string CheckReplacementProfile(string profile)
    {
        RejectLinks(profile);
        string final = LongName(profile);
        var drive = new DriveInfo(Path.GetPathRoot(final)!);
        if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS")
            throw new InvalidDataException("Save replacement requires a local fixed NTFS drive.");
        return final;
    }

    private static FileStream OpenReplacementFile(string path)
    {
        RejectLinks(path);
        string final = LongName(path);
        return new FileStream(final, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static byte[] ReadReplacementFile(Stream stream)
    {
        if (stream.Length is < 416 or > 16 * 1024 * 1024) throw new InvalidDataException("The file is outside the PC story save size limits.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static TargetComponent[] Scope(CapturedSlot? capture)
    {
        var parts = ComponentNames.Select(name => new TargetComponent(name,
            capture?.Components.Single(c => c.Name == name).Bytes));
        return parts.Append(new("revision", capture is null ? null : Encoding.ASCII.GetBytes(capture.Revision))).ToArray();
    }

    private sealed class RevisionTarget(PortableStore store, string profile, int position) : IProtectedTarget
    {
        private readonly PcSourceReader reader = new(store.root);
        private string? staged, next;
        private IReadOnlyList<ExpectedComponent>? reviewed, expected;
        public string Identity => Path.Combine(profile, $"SARC{(position == 0 ? 15 : position - 1):0000}");

        internal CapturedSlot? Capture() => reader.CaptureCurrent(profile, position, default);

        public IReadOnlyList<TargetComponent> ReadScope() => Scope(Capture());

        internal void Prepare(string directory, string revision, IReadOnlyList<ExpectedComponent> before, IReadOnlyList<ExpectedComponent> after)
        {
            staged = directory;
            next = revision;
            reviewed = before;
            expected = after;
        }

        public void ApplyPrepared()
        {
            if (staged is null || next is null || reviewed is null || expected is null) throw new InvalidOperationException();
            string container = Path.Combine(profile, PcSourceReader.FolderName(position));
            bool occupied = reviewed.Single(c => c.Key == "revision").Sha256 is not null;
            var pins = new List<SafeFileHandle>();
            try
            {
                string anchor = occupied ? container : profile;
                for (var folder = new DirectoryInfo(anchor); folder is not null; folder = folder.Parent)
                {
                    var handle = CreateFile(folder.FullName, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
                    pins.Add(handle);
                    if (handle.IsInvalid) throw new IOException("The destination directory could not be held for publication.");
                }
                RejectLinks(container);
                if (!LongName(anchor).Equals(anchor, StringComparison.OrdinalIgnoreCase) ||
                    !Describe(ReadScope()).SequenceEqual(reviewed)) throw new IOException("The reviewed destination changed.");
                RejectLinks(staged);
                var files = new DirectoryInfo(staged).EnumerateFileSystemInfos().Take(5).ToArray();
                if (files.Length != 4 || files.Any(f => f is not FileInfo || f.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    !ComponentNames.Contains(f.Name) || ((FileInfo)f).Length > 16 * 1024 * 1024 ||
                    Digest(f.FullName) != expected.Single(x => x.Key == f.Name).Sha256))
                    throw new IOException("The prepared revision changed before publication.");
                if (occupied) Directory.Move(staged, Path.Combine(container, next));
                else Directory.Move(Path.GetDirectoryName(staged)!, container);
            }
            finally { foreach (var pin in pins) pin.Dispose(); }
        }
    }
}
