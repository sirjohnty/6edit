using Microsoft.Win32.SafeHandles;
using System.Text.Json;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : ISaveDeletion
{
    private sealed record DeletionContext(int Schema, Guid Store, Guid Operation, string Profile, int Position,
        string Archive, IReadOnlyList<ExpectedComponent> Before);

    public DeletionReview ReviewDeletion(SaveProfile profile, SaveSlot slot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!profile.Slots.Contains(slot) || slot.State != SlotState.Present || slot.Fingerprint is null)
            throw new InvalidDataException("Choose an occupied save slot.");
        if (IsXboxFolder(profile.Folder))
        {
            var current = CaptureXbox(profile.Folder, slot.Position, token);
            if (current.Deleted || slot.Fingerprint != XboxFingerprint(current.Container, current.Bytes, current.Version))
                throw new IOException("The Xbox slot changed. Select it again.");
            return new(profile.Folder, slot.Position, slot.Fingerprint, slot.Mission,
                Describe(XboxScope(current.Container, current.Bytes, current.Version)));
        }
        string folder = CheckReplacementProfile(profile.Folder);
        var capture = new PcSourceReader(root).CaptureCurrent(folder, slot.Position, token);
        if (capture?.Fingerprint != slot.Fingerprint || capture is null ||
            !slot.RevisionPaths.SequenceEqual([Path.Combine(folder, capture.Container, capture.Revision)], StringComparer.OrdinalIgnoreCase))
            throw new IOException("The save changed. Select it again.");
        var scope = ReadDeletionFiles(Path.Combine(folder, PcSourceReader.FolderName(slot.Position)), token);
        // Capture again so a newer generation cannot slip into the confirmation.
        if (new PcSourceReader(root).CaptureCurrent(folder, slot.Position, token)?.Fingerprint != slot.Fingerprint)
            throw new IOException("The save changed during review.");
        return new(folder, slot.Position, slot.Fingerprint, slot.Mission, Describe(scope));
    }

    private static TargetComponent[] ReadDeletionFiles(string container, CancellationToken token)
    {
        RejectLinks(container);
        var parts = new List<TargetComponent>();
        long total = 0;
        var pending = new Stack<(string Path, int Depth)>(); pending.Push((container, 0));
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested(); RejectLinks(entry.FullName);
                if (entry is DirectoryInfo)
                {
                    if (folder.Depth >= 1) throw new InvalidDataException("The slot contains an unsupported folder layout.");
                    pending.Push((entry.FullName, folder.Depth + 1));
                }
                else
                {
                    using var file = File.Open(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                    total += file.Length;
                    if (file.Length > 16 * 1024 * 1024 || total > 64 * 1024 * 1024 || parts.Count >= 4096)
                        throw new InvalidDataException("The save history exceeds the supported deletion backup size.");
                    byte[] bytes = new byte[file.Length]; file.ReadExactly(bytes);
                    parts.Add(new(Path.GetRelativePath(container, entry.FullName), bytes));
                }
            }
        }
        return parts.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
    }

    public void DeleteSave(DeletionReview review, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsXboxFolder(review.Profile)) { DeleteXboxSave(review, token); return; }
        string profile = CheckReplacementProfile(review.Profile);
        var current = new PcSourceReader(root).CaptureCurrent(profile, review.Position, token);
        if (current?.Fingerprint != review.Fingerprint) throw new IOException("The save changed after confirmation. Select it again.");
        Guid operation = Guid.NewGuid();
        // Renaming the entire container removes all historical generations in one
        // same-volume operation. The archive is retained in addition to Store backups.
        string archive = Path.Combine(profile, ".6edit-staging-deleted-" + operation.ToString("N"));
        var context = new DeletionContext(1, id, operation, profile, review.Position, archive, review.Reviewed);
        string evidence = At(Path.Combine("operations", operation.ToString("N")));
        Directory.CreateDirectory(evidence);
        PublishJson(Path.Combine(evidence, "deletion.json"), context, null);
        CommitProtected(operation, new PcDeletionTarget(context), review.Reviewed,
            review.Reviewed.Select(p => new ExpectedComponent(p.Key, null)).ToArray(), token);
    }

    public string CheckDeletion(Guid operation, SaveProfile profile)
    {
        var context = ReadJson<DeletionContext>(At(Path.Combine("operations", operation.ToString("N"), "deletion.json")));
        if (context.Schema != 1 || context.Store != id || context.Operation != operation ||
            !CheckReplacementProfile(profile.Folder).Equals(context.Profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select the profile recorded for this deletion.");
        return Reconcile(operation, new PcDeletionTarget(context));
    }

    private void DeleteXboxSave(DeletionReview review, CancellationToken token)
    {
        var current = CaptureXbox(review.Profile, review.Position, token);
        if (current.Deleted || current.Version == ulong.MaxValue ||
            review.Fingerprint != XboxFingerprint(current.Container, current.Bytes, current.Version) ||
            !Describe(XboxScope(current.Container, current.Bytes, current.Version)).SequenceEqual(review.Reviewed))
            throw new IOException("The Xbox save changed after confirmation. Select it again.");
        Guid operation = Guid.NewGuid(); ulong next = current.Version + 1;
        string stage = At(Path.Combine("staging", "xbox-" + operation.ToString("N"))); RejectLinks(stage);
        string evidence = At(Path.Combine("operations", operation.ToString("N"))); RejectLinks(evidence);
        Directory.CreateDirectory(evidence);
        PublishJson(Path.Combine(evidence, "xbox-edit.json"), new XboxEditContext(1, id, operation, current.Snapshot.Id, review.Position), null);
        for (int n = 0; n < current.Bytes.Length; n++)
            XboxCloudProtocol.Write(Path.Combine(stage, $"atoms/{n:0000}.bin"), current.Bytes[n]);
        var revision = new XboxLocalRevision(1, current.Snapshot.Id, current.Container.Order, next,
            current.Bytes.Select((b, n) => new XboxLocalFile(current.Container.Atoms[n].Name, XboxCloudProtocol.Sha(b), b.LongLength)).ToArray(), true);
        XboxCloudProtocol.Write(Path.Combine(stage, "revision.json"), JsonSerializer.SerializeToUtf8Bytes(revision, XboxCloudProtocol.Json));
        var expected = Describe(XboxScope(current.Container, current.Bytes, next, true));
        CommitProtected(operation, new XboxRevisionTarget(this, review.Profile, review.Position, stage, next, review.Reviewed, expected),
            review.Reviewed, expected, token);
    }

    private sealed class PcDeletionTarget(DeletionContext context) : IProtectedTarget
    {
        private string Container => Path.Combine(context.Profile, PcSourceReader.FolderName(context.Position));
        public string Identity => Path.Combine(context.Profile, $"SARC{(context.Position == 0 ? 15 : context.Position - 1):0000}");
        public IReadOnlyList<TargetComponent> ReadScope()
        {
            RejectLinks(Container);
            return Directory.Exists(Container) ? ReadDeletionFiles(Container, default) : context.Before.Select(k => new TargetComponent(k.Key, null)).ToArray();
        }
        public void ApplyPrepared()
        {
            var pins = new List<SafeFileHandle>();
            try
            {
                for (var folder = new DirectoryInfo(context.Profile); folder is not null; folder = folder.Parent)
                {
                    var handle = CreateFile(folder.FullName, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
                    pins.Add(handle);
                    if (handle.IsInvalid) throw new IOException("The save directory could not be held for deletion.");
                }
                RejectLinks(Container); RejectLinks(context.Archive);
                if (!LongName(context.Profile).Equals(context.Profile, StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetDirectoryName(context.Archive)!.Equals(context.Profile, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(context.Archive) != ".6edit-staging-deleted-" + context.Operation.ToString("N"))
                    throw new IOException("The deletion destination changed.");
                if (!Describe(ReadScope()).SequenceEqual(context.Before)) throw new IOException("The save changed before deletion.");
                Directory.Move(Container, context.Archive);
                if (!Describe(ReadDeletionFiles(context.Archive, default)).SequenceEqual(context.Before))
                    throw new IOException("The archived save changed. Its deletion needs review.");
            }
            finally { foreach (var pin in pins) pin.Dispose(); }
        }
    }
}
