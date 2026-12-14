using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Adapters.Pc;

internal static class PcRevision
{
    private static readonly string[] Names = ["0", "1", "blobs", "manifest"];
    internal sealed record Inspection(SlotState State, string? Fingerprint = null, OriginalComponent[]? Components = null,
        SaveHeaderMetadata? Metadata = null);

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

            var metadata = label.StartsWith("SARC", StringComparison.Ordinal)
                ? ReadStoryMetadata(streams[0], streams[1], label) : null;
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
            return new(SlotState.Present, Convert.ToHexString(setHash.GetHashAndReset()), components.ToArray(), metadata);
        }
        finally { foreach (var stream in streams) stream.Dispose(); }
    }

    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);

    internal static SaveHeaderMetadata? ReadStoryMetadata(Stream data, Stream companion, string label)
    {
        const int headerSize = 368;
        if (data.Length < headerSize) return null;
        Span<byte> story = stackalloc byte[headerSize];
        Span<byte> provider = stackalloc byte[296];
        data.Position = companion.Position = 0;
        data.ReadExactly(story);
        companion.ReadExactly(provider);
        if (BinaryPrimitives.ReadUInt32LittleEndian(story[20..]) != headerSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(story[360..]) != data.Length ||
            !story.Slice(296, label.Length).SequenceEqual(Encoding.ASCII.GetBytes(label)) || story[296 + label.Length] != 0)
            return null;

        // The ASAV and provider headers each carry a 128-code-unit title and a Unix timestamp.
        string? title = ReadTitle(story.Slice(40, 256));
        if (title != ReadTitle(provider.Slice(36, 256))) title = null;
        long seconds = BinaryPrimitives.ReadInt64LittleEndian(story[32..]);
        DateTimeOffset? savedAt = seconds > 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() &&
            seconds == BinaryPrimitives.ReadInt64LittleEndian(provider[16..])
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        float? completion = null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(story[8..]) == 1 &&
            BinaryPrimitives.ReadUInt32LittleEndian(story[12..]) == 3)
        {
            float percent = BinaryPrimitives.ReadSingleLittleEndian(story[344..]);
            if (percent is >= 0 and <= 100) completion = percent;
        }
        return new(title, savedAt, completion);
    }

    private static string? ReadTitle(ReadOnlySpan<byte> field)
    {
        for (int end = 0; end < field.Length; end += 2)
        {
            if (field[end] != 0 || field[end + 1] != 0) continue;
            try
            {
                string title = StrictUtf16.GetString(field[..end]);
                return string.IsNullOrWhiteSpace(title) || title.Any(char.IsControl) ? null : title;
            }
            catch (DecoderFallbackException) { return null; }
        }
        return null;
    }
}
