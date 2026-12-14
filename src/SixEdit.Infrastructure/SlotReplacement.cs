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
        int Position, string InputHash, string PriorRevision, string NextRevision);

    public bool CanReplace(SaveProfile? profile, SaveSlot slot) => profile is not null &&
        ReplacementWorkspace.Contains(root, profile.Folder) && slot.State == SlotState.Present;

    public ReplacementReview Review(SaveProfile profile, SaveSlot slot, string input, CancellationToken token)
    {
        if (!profile.Slots.Contains(slot) || slot.State != SlotState.Present)
            throw new InvalidDataException("Choose an occupied destination slot.");
        var capture = new PcSourceReader(root).Capture(profile, slot, token);
        var current = PcStoryPackage.Open(capture.Components[0].Bytes, token);
        if (!current.Companion.AsSpan().SequenceEqual(capture.Components[1].Bytes) ||
            current.Index != (slot.Position == 0 ? 15 : slot.Position - 1))
            throw new InvalidDataException("The destination's story and provider header do not match.");
        string path = Path.GetFullPath(input);
        using var stream = OpenReplacementFile(path, profile.Folder);
        byte[] original = ReadReplacementFile(stream);
        var incoming = PcStoryPackage.Open(original, token).ForDestination(slot.Position, token);
        return new(current.Summary, incoming.Summary, LongName(profile.Folder), slot.Position,
            capture.Revision, path, Convert.ToHexString(SHA256.HashData(original)), Describe(Scope(capture)));
    }

    public void Commit(ReplacementReview review, CancellationToken token)
    {
        if (!ReplacementWorkspace.Contains(root, review.Profile))
            throw new InvalidOperationException("Select this candidate's disposable replacement-test-data profile to try Replace.");
        RejectLinks(review.Profile);
        if (!ReplacementWorkspace.Contains(root, LongName(review.Profile)))
            throw new IOException("The selected test profile moved.");
        using var input = OpenReplacementFile(review.InputPath, review.Profile);
        byte[] original = ReadReplacementFile(input);
        if (Convert.ToHexString(SHA256.HashData(original)) != review.InputHash)
            throw new IOException("The new save changed after comparison. Choose it again.");
        var package = PcStoryPackage.Open(original, token).ForDestination(review.Position, token);
        token.ThrowIfCancellationRequested();
        var target = new RevisionTarget(this, review.Profile, review.Position);
        var capture = target.Capture();
        if (capture.Revision != review.Revision || !Describe(Scope(capture)).SequenceEqual(review.Reviewed))
            throw new IOException("The destination changed after comparison. Choose the slot again.");
        if (capture.Components[0].Bytes.AsSpan().SequenceEqual(package.Data))
            throw new InvalidOperationException("This slot already contains the selected save.");
        if (!ulong.TryParse(capture.Revision.AsSpan(1), out ulong prior) || prior == ulong.MaxValue ||
            capture.Revision != $"v{prior}") throw new InvalidDataException("Unrecognised destination revision.");
        string next = $"v{prior + 1}";
        var idOperation = Guid.NewGuid();
        var operation = At(Path.Combine("operations", idOperation.ToString("N")));
        var staged = At(Path.Combine("staging", idOperation.ToString("N"), next));
        RejectLinks(operation);
        RejectLinks(staged);
        Directory.CreateDirectory(operation);
        Directory.CreateDirectory(staged);
        WriteVerified(Path.Combine(operation, "original.asav"), original, review.InputHash);
        PublishJson(Path.Combine(operation, "replacement.json"), new ReplacementContext(1, id, idOperation,
            review.Profile, review.Position, review.InputHash, capture.Revision, next), null);
        var components = new List<TargetComponent>();
        foreach (var component in capture.Components)
        {
            token.ThrowIfCancellationRequested();
            var bytes = component.Name switch { "0" => package.Data, "1" => package.Companion, _ => component.Bytes };
            WriteVerified(Path.Combine(staged, component.Name), bytes, Convert.ToHexString(SHA256.HashData(bytes)));
            components.Add(new(component.Name, bytes));
        }
        components.Add(new("revision", Encoding.ASCII.GetBytes(next)));
        var expected = Describe(components);
        target.Prepare(staged, next, review.Reviewed, expected);
        CommitProtected(idOperation, target, review.Reviewed, expected, token);
    }

    public string Check(Guid operation, SaveProfile profile)
    {
        var context = ReadJson<ReplacementContext>(At(Path.Combine("operations", operation.ToString("N"), "replacement.json")));
        if (context.SchemaVersion != 1 || context.StoreId != id || context.OperationId != operation ||
            !ReplacementWorkspace.Contains(root, profile.Folder) ||
            !LongName(profile.Folder).Equals(context.Profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select the disposable profile recorded for this replacement.");
        return Reconcile(operation, new RevisionTarget(this, context.Profile, context.Position));
    }

    private static FileStream OpenReplacementFile(string path, string profile)
    {
        RejectLinks(path);
        string final = LongName(path);
        if (final.StartsWith(LongName(profile) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an incoming file outside the destination profile.");
        return new FileStream(final, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static byte[] ReadReplacementFile(Stream stream)
    {
        if (stream.Length is < 416 or > 16 * 1024 * 1024) throw new InvalidDataException("The file is outside the PC story save size limits.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static TargetComponent[] Scope(CapturedSlot capture) => capture.Components
        .Select(c => new TargetComponent(c.Name, c.Bytes)).Append(new("revision", Encoding.ASCII.GetBytes(capture.Revision))).ToArray();

    private sealed class RevisionTarget(PortableStore store, string profile, int position) : IProtectedTarget
    {
        private readonly PcSourceReader reader = new(store.root);
        private string? staged, next;
        private IReadOnlyList<ExpectedComponent>? reviewed, expected;
        public string Identity => Path.Combine(profile, $"SARC{(position == 0 ? 15 : position - 1):0000}");

        internal CapturedSlot Capture() => reader.CaptureCurrent(profile, position, default);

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
            var snapshot = Capture();
            string container = Path.Combine(profile, snapshot.Container);
            if (!ReplacementWorkspace.Contains(store.root, container)) throw new IOException("Unexpected replacement target.");
            // Pin the path against ancestor renames before resolving it again. Publish a whole,
            // complete generation with a no-overwrite rename. The previous generation stays intact.
            var pins = new List<SafeFileHandle>();
            try
            {
                for (var folder = new DirectoryInfo(container); folder is not null; folder = folder.Parent)
                {
                    var handle = CreateFile(folder.FullName, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);
                    pins.Add(handle);
                    if (handle.IsInvalid) throw new IOException("The slot directory could not be held for publication.");
                }
                RejectLinks(container);
                if (!LongName(container).Equals(container, StringComparison.OrdinalIgnoreCase) ||
                    !Describe(ReadScope()).SequenceEqual(reviewed)) throw new IOException("The reviewed destination changed.");
                RejectLinks(staged);
                var files = new DirectoryInfo(staged).EnumerateFileSystemInfos().Take(5).ToArray();
                if (files.Length != 4 || files.Any(f => f is not FileInfo || f.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    !ComponentNames.Contains(f.Name) || ((FileInfo)f).Length > 16 * 1024 * 1024 ||
                    Digest(f.FullName) != expected.Single(x => x.Key == f.Name).Sha256))
                    throw new IOException("The prepared revision changed before publication.");
                Directory.Move(staged, Path.Combine(container, next));
            }
            finally { foreach (var pin in pins) pin.Dispose(); }
        }
    }
}
