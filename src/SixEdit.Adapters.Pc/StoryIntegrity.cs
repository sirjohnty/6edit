using System.Buffers.Binary;
using System.Numerics;

namespace SixEdit.Adapters.Pc;

// ASAV begins each SHA-256 pass immediately after the format's fixed first block.
// Format parameters and attribution are in Notices/gta6-save-to-anything.txt.
internal static class StoryIntegrity
{
    private static ReadOnlySpan<uint> Inner => [0x4710eaaa, 0x037ccc2c, 0x6f0951e4, 0xf47e5cab, 0x4336b48a, 0xd406ccbd, 0xffb06142, 0x3ab12b69];
    private static ReadOnlySpan<uint> Outer => [0x249f1d72, 0x38af7fb4, 0xfb751a8b, 0x18cc9974, 0x1983ca88, 0x9600194a, 0x1f423665, 0x81b17751];
    private static ReadOnlySpan<uint> Round => [
        0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
        0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
        0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
        0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
        0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
        0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
        0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
        0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2];

    internal static byte[] Trailer(ReadOnlySpan<byte> story, CancellationToken token) =>
        Finish(Outer, Finish(Inner, story, token), token);

    private static byte[] Finish(ReadOnlySpan<uint> initial, ReadOnlySpan<byte> input, CancellationToken token)
    {
        var state = initial.ToArray();
        ulong lengthBits = (64UL + (ulong)input.Length) * 8;
        while (input.Length >= 64)
        {
            token.ThrowIfCancellationRequested();
            Compress(state, input[..64]);
            input = input[64..];
        }
        Span<byte> last = stackalloc byte[128];
        last.Clear();
        last = last[..(input.Length < 56 ? 64 : 128)];
        input.CopyTo(last);
        last[input.Length] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(last[^8..], lengthBits);
        Compress(state, last[..64]);
        if (last.Length == 128) Compress(state, last[64..]);
        var digest = new byte[32];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(digest.AsSpan(i * 4), state[i]);
        return digest;
    }

    private static void Compress(uint[] state, ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (int i = 0; i < 16; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(block[(4 * i)..]);
        for (int i = 16; i < 64; i++)
        {
            uint x = w[i - 15], y = w[i - 2];
            uint s0 = BitOperations.RotateRight(x, 7) ^ BitOperations.RotateRight(x, 18) ^ (x >> 3);
            uint s1 = BitOperations.RotateRight(y, 17) ^ BitOperations.RotateRight(y, 19) ^ (y >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint a = state[0], b = state[1], c = state[2], d = state[3];
        uint e = state[4], f = state[5], g = state[6], h = state[7];
        for (int i = 0; i < 64; i++)
        {
            uint sum1 = BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25);
            uint sum0 = BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22);
            uint t1 = h + sum1 + ((e & f) ^ (~e & g)) + Round[i] + w[i];
            uint t2 = sum0 + ((a & b) ^ (a & c) ^ (b & c));
            h = g; g = f; f = e; e = d + t1;
            d = c; c = b; b = a; a = t1 + t2;
        }
        state[0] += a; state[1] += b; state[2] += c; state[3] += d;
        state[4] += e; state[5] += f; state[6] += g; state[7] += h;
    }
}
