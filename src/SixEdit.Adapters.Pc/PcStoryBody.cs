using System.Buffers.Binary;
using System.Security.Cryptography;
using SixEdit.Core;

namespace SixEdit.Adapters.Pc;

internal static class PcStoryBody
{
    private const int Header = 368;
    private const int Limit = 16 * 1024 * 1024;

    public static StoryDetails Read(byte[] file, byte[] companion, CancellationToken token)
        => TryRead(file, companion, token, out var details) ? details : new();

    internal static bool TryRead(byte[] file, byte[] companion, CancellationToken token, out StoryDetails details)
    {
        details = new();
        int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset));
        if (file.Length < Header + 48 || file.Length > Limit || companion.Length != 296 ||
            !file.AsSpan(0, 4).SequenceEqual("ASAV"u8) || Field(4) != 2 || Field(8) != 1 || Field(12) != 3 ||
            Field(16) != 0x180 || Field(20) != Header || Field(360) != file.Length ||
            Field(24) <= Header || Field(24) > file.Length - 32 || Field(28) <= Header || Field(28) > Header + Limit)
            return false;
        int encryptedSize = file.Length - Header - 32;
        int compressedSize = Field(24) - Header;
        int padding = encryptedSize - compressedSize;
        if (encryptedSize % 16 != 0 || padding is < 1 or > 16 ||
            BinaryPrimitives.ReadUInt32LittleEndian(companion.AsSpan(8)) != ProviderDigest(file, token)) return false;

        byte[] compressed = Decrypt(file.AsSpan(Header, encryptedSize), token);
        if (compressed.AsSpan(compressedSize).ContainsAnyExcept((byte)padding)) return false;
        var decoded = new byte[Field(28) - Header];
        return Expand(compressed.AsSpan(0, compressedSize), decoded, token) && StorySections.TryRead(decoded, token, out details);
    }

    internal static byte[] Decode(byte[] file, CancellationToken token)
    {
        int compressedSize = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(24)) - Header;
        int size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(28)) - Header;
        var plain = Decrypt(file.AsSpan(Header, file.Length - Header - 32), token);
        var result = new byte[size];
        if (!Expand(plain.AsSpan(0, compressedSize), result, token)) throw new InvalidDataException("Invalid story compression.");
        return result;
    }

    internal static byte[] Encode(byte[] original, byte[] decoded, CancellationToken token)
    {
        // A literal-only raw LZ4 block preserves the exact decoded bytes.
        using var block = new MemoryStream();
        block.WriteByte((byte)(Math.Min(15, decoded.Length) << 4));
        if (decoded.Length >= 15)
        {
            int remaining = decoded.Length - 15;
            while (remaining >= 255) { block.WriteByte(255); remaining -= 255; }
            block.WriteByte((byte)remaining);
        }
        block.Write(decoded);
        int compressedSize = checked((int)block.Length);
        int padding = 16 - compressedSize % 16;
        block.Write(Enumerable.Repeat((byte)padding, padding).ToArray());
        var encrypted = Decrypt(block.ToArray(), token); // CTR is symmetric.
        var result = new byte[Header + encrypted.Length + 32];
        if (result.Length > Limit) throw new InvalidDataException("The edited save exceeds the supported file size.");
        original.AsSpan(0, Header).CopyTo(result);
        encrypted.CopyTo(result, Header);
        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(offset), value);
        Put(24, Header + compressedSize);
        Put(28, Header + decoded.Length);
        Put(360, result.Length);
        Put(352, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(352), ProviderDigest(result.AsSpan(0, Header), token, 0x4bf672ed));
        StoryIntegrity.Trailer(result.AsSpan(..^32), token).CopyTo(result.AsSpan(^32));
        return result;
    }

    internal static uint ProviderDigest(ReadOnlySpan<byte> bytes, CancellationToken token, uint seed = 0)
    {
        uint hash = seed;
        for (int i = 0; i < bytes.Length; i++)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            hash = unchecked(hash + (uint)(sbyte)bytes[i]);
            hash += hash << 10;
            hash ^= hash >> 6;
        }
        hash += hash << 3;
        hash ^= hash >> 11;
        return hash + (hash << 15);
    }

    // Published mode-3 file format parameters. Only the counter stream is needed to read a story.
    private static byte[] Decrypt(ReadOnlySpan<byte> encrypted, CancellationToken token)
    {
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString("76a15074d1daeea87a1d19efac61e8bab3cce5a19658c5f5cb998d2261919eb2");
        byte[] counter = Convert.FromHexString("6370edc3c58aa56eaac4550b68556e06");
        var counters = new byte[Math.Min(65536, encrypted.Length)];
        var result = new byte[encrypted.Length];
        for (int offset = 0; offset < encrypted.Length; offset += counters.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(counters.Length, encrypted.Length - offset);
            for (int i = 0; i < count; i += 16)
            {
                counter.CopyTo(counters, i);
                for (int digit = 15; digit >= 0 && ++counter[digit] == 0; digit--) { }
            }
            var target = result.AsSpan(offset, count);
            aes.EncryptEcb(counters.AsSpan(0, count), target, PaddingMode.None);
            for (int i = 0; i < count; i++) target[i] ^= encrypted[offset + i];
        }
        return result;
    }

    // A raw LZ4 block has alternating literals and backwards references.
    internal static bool Expand(ReadOnlySpan<byte> source, Span<byte> output, CancellationToken token)
    {
        int input = 0, written = 0;
        while (input < source.Length)
        {
            token.ThrowIfCancellationRequested();
            int command = source[input++];
            int literals = Length(source, ref input, command >> 4);
            if (literals < 0 || literals > source.Length - input || literals > output.Length - written) return false;
            source.Slice(input, literals).CopyTo(output[written..]);
            input += literals;
            written += literals;
            if (input == source.Length) return written == output.Length;
            if (source.Length - input < 2) return false;
            int distance = BinaryPrimitives.ReadUInt16LittleEndian(source[input..]);
            input += 2;
            int extra = Length(source, ref input, command & 15);
            if (extra < 0 || distance == 0 || distance > written || extra + 4 > output.Length - written) return false;
            int remaining = extra + 4;
            // Once copied, the prefix can itself be reused to double the available match.
            int start = written - distance;
            while (remaining > 0)
            {
                int count = Math.Min(remaining, written - start);
                output.Slice(start, count).CopyTo(output[written..]);
                written += count;
                remaining -= count;
            }
        }
        return false;
    }

    private static int Length(ReadOnlySpan<byte> source, ref int input, int value)
    {
        if (value != 15) return value;
        int next;
        do
        {
            if (input >= source.Length || value > Limit) return -1;
            next = source[input++];
            value += next;
        } while (next == 255);
        return value;
    }
}
