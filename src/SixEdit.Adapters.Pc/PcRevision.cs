using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Adapters.Pc;

internal static class PcRevision
{
    private static readonly string[] Names = ["0", "1", "blobs", "manifest"];
    internal sealed record Inspection(SlotState State, string? Fingerprint = null, OriginalComponent[]? Components = null);

    internal static Inspection Read(string path, string label, Action count, CancellationToken token, bool capture = false)
    {
        var directory = new DirectoryInfo(path);
        for (var ancestor = directory; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint)) return new(SlotState.Unsupported);
        var remaining = new HashSet<string>(Names, StringComparer.Ordinal);
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            count();
            if (entry is not FileInfo || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || !remaining.Remove(entry.Name))
                return new(SlotState.Unsupported);
        }
        if (remaining.Count != 0) return new(SlotState.MissingComponent);

        var streams = new List<FileStream>();
        try
        {
            foreach (string name in Names)
                streams.Add(new FileStream(Path.Combine(path, name), FileMode.Open, FileAccess.Read, FileShare.Read));
            if (streams[0].Length is < 8 or > 16 * 1024 * 1024 || streams[1].Length != 296 ||
                streams[2].Length != 4 || streams[3].Length > 1024) return new(SlotState.Unsupported);
            Span<byte> header = stackalloc byte[8];
            streams[0].ReadExactly(header);
            if (!header[..4].SequenceEqual("ASAV"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != 2) return new(SlotState.Unsupported);
            streams[1].ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 6 || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != streams[0].Length)
                return new(SlotState.Unsupported);
            streams[2].ReadExactly(header[..4]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 2) return new(SlotState.Unsupported);
            using var manifest = new BinaryReader(streams[3], Encoding.UTF8, true);
            foreach (string expected in new[] { label, label, "Save Game Data", "Save Game Header" })
            {
                if (streams[3].Length - streams[3].Position < 4 || manifest.ReadUInt32() != expected.Length ||
                    !manifest.ReadBytes(expected.Length).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(expected))) return new(SlotState.Unsupported);
            }
            if (streams[3].Position != streams[3].Length) return new(SlotState.Unsupported);

            var components = new List<OriginalComponent>();
            using var setHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            for (int i = 0; i < streams.Count; i++)
            {
                var stream = streams[i];
                stream.Position = 0;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var copy = capture ? new MemoryStream((int)stream.Length) : null;
                int read;
                while ((read = stream.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                    copy?.Write(buffer, 0, read);
                }
                byte[] digest = hash.GetHashAndReset();
                setHash.AppendData(digest); // Four fixed 32-byte hashes in the order defined by Names.
                if (copy is not null) components.Add(new(Names[i], copy.ToArray(), Convert.ToHexString(digest)));
            }
            return new(SlotState.Present, Convert.ToHexString(setHash.GetHashAndReset()), components.ToArray());
        }
        finally { foreach (var stream in streams) stream.Dispose(); }
    }
}
