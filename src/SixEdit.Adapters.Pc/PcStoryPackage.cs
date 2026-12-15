using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SixEdit.Application;

namespace SixEdit.Adapters.Pc;

public sealed record PcStoryPackage(byte[] Data, byte[] Companion, int Index, SaveSummary Summary)
{
    private const int HeaderSize = 368;
    private static uint Word(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    private static void Put(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    public static PcStoryPackage Open(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < 416 or > 16 * 1024 * 1024 || !data.AsSpan(0, 4).SequenceEqual("ASAV"u8) ||
            Word(data, 4) != 2 || Word(data, 8) != 1 || Word(data, 12) != 3 || Word(data, 16) != 0x180 ||
            Word(data, 20) != HeaderSize || Word(data, 360) != data.Length || Word(data, 348) > 15)
            throw new InvalidDataException("Choose a complete PC story save.");
        int index = (int)Word(data, 348);
        string name = $"SARC{index:0000}";
        if (!data.AsSpan(296, 8).SequenceEqual(Encoding.ASCII.GetBytes(name)) ||
            data.AsSpan(304, 32).ContainsAnyExcept((byte)0) || Word(data, 336) != (index == 15 ? 65536u : 0u) ||
            Word(data, 352) != HeaderChecksum(data, token) ||
            !CryptographicOperations.FixedTimeEquals(data.AsSpan(^32), StoryIntegrity.Trailer(data.AsSpan(..^32), token)))
            throw new InvalidDataException("The story file failed its slot or integrity checks.");
        var companion = BuildCompanion(data, token);
        if (!PcStoryBody.TryRead(data, companion, token, out var details))
            throw new InvalidDataException("The story payload could not be decoded.");
        using var storyStream = new MemoryStream(data, writable: false);
        using var headerStream = new MemoryStream(companion, writable: false);
        var header = PcRevision.ReadStoryMetadata(storyStream, headerStream, name);
        if (header is not { Title: not null, SavedAtUtc: not null, CompletionPercent: not null })
            throw new InvalidDataException("The story summary is incomplete.");
        return new(data, companion, index, new(header, details));
    }

    public PcStoryPackage ForDestination(int position, CancellationToken token)
    {
        if (position is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(position));
        int target = position == 0 ? 15 : position - 1;
        if (target == Index) return this;
        if (target == 15 || Index == 15)
            throw new InvalidDataException("Choose a manual save for a manual slot, or an autosave for Autosave.");
        byte[] copy = (byte[])Data.Clone();
        Encoding.ASCII.GetBytes($"SARC{target:0000}").CopyTo(copy, 296);
        Put(copy, 348, (uint)target);
        Put(copy, 352, HeaderChecksum(copy, token));
        StoryIntegrity.Trailer(copy.AsSpan(..^32), token).CopyTo(copy.AsSpan(^32));
        return Open(copy, token);

    }

    public IReadOnlyList<OriginalComponent> ContainerComponents()
    {
        using var manifest = new MemoryStream();
        using (var writer = new BinaryWriter(manifest, Encoding.UTF8, leaveOpen: true))
        {
            foreach (string name in new[] { $"SARC{Index:0000}", $"SARC{Index:0000}", "Save Game Data", "Save Game Header" })
            {
                var bytes = Encoding.UTF8.GetBytes(name);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
        }
        return new[] { ("0", Data), ("1", Companion), ("blobs", new byte[] { 2, 0, 0, 0 }), ("manifest", manifest.ToArray()) }
            .Select(p => new OriginalComponent(p.Item1, p.Item2, Convert.ToHexString(SHA256.HashData(p.Item2)))).ToArray();
    }

    public PcStoryPackage WithBalance(long balance, CancellationToken token)
    {
        if (balance is < 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(balance));
        var verified = Open(Data, token);
        if (verified.Summary.Details.CheckingBalance == balance) return verified;
        var decoded = PcStoryBody.Decode(Data, token);
        var edited = StorySections.EditBalance(decoded, balance, token);
        var result = Open(PcStoryBody.Encode(Data, edited, token), token);
        if (result.Summary != (verified.Summary with { Details = verified.Summary.Details with { CheckingBalance = balance } }))
            throw new InvalidDataException("The edited save's summary changed unexpectedly.");
        return result;
    }

    public long CheckingMaximum(CancellationToken token) => StorySections.Checking(PcStoryBody.Decode(Data, token), null, token).Maximum;

    public PcStoryPackage WithSavedAt(DateTimeOffset savedAt, CancellationToken token)
    {
        long seconds = savedAt.ToUnixTimeSeconds();
        if (seconds <= 0) throw new ArgumentOutOfRangeException(nameof(savedAt));
        var verified = Open(Data, token);
        var copy = (byte[])verified.Data.Clone();
        BinaryPrimitives.WriteInt64LittleEndian(copy.AsSpan(32, 8), seconds);
        Put(copy, 352, HeaderChecksum(copy, token));
        StoryIntegrity.Trailer(copy.AsSpan(..^32), token).CopyTo(copy.AsSpan(^32));
        var result = Open(copy, token);
        var expected = verified.Summary with { Header = verified.Summary.Header with { SavedAtUtc = DateTimeOffset.FromUnixTimeSeconds(seconds) } };
        if (result.Summary != expected) throw new InvalidDataException("Updating the save date changed an unrelated save summary.");
        return result;
    }

    public (PcStoryPackage Package, IReadOnlyList<SaveEditChange> Changes) ApplyEdits(SaveEditRequest request, CancellationToken token)
    {
        var current = Open(Data, token);
        var changes = new List<SaveEditChange>();
        if (request.Balance is long balance && balance != current.Summary.Details.CheckingBalance)
        {
            var edited = current.WithBalance(balance, token);
            changes.Add(new("Buckme Balance", current.Summary.Details.CheckingBalance is long prior ? $"${prior:N0}" : "Not available", $"${balance:N0}"));
            current = edited;
        }
        if (request.MaxAmmo || request.MaxHealing)
        {
            var decoded = PcStoryBody.Decode(current.Data, token);
            var next = StorySections.EditLoadout(decoded, request, changes, token);
            if (!next.AsSpan().SequenceEqual(decoded))
            {
                var edited = Open(PcStoryBody.Encode(current.Data, next, token), token);
                if (edited.Summary != current.Summary) throw new InvalidDataException("A loadout edit changed an unrelated save summary.");
                current = edited;
            }
        }
        if (request.RevealMap)
        {
            var decoded = PcStoryBody.Decode(current.Data, token);
            var next = StorySections.RevealMap(decoded, changes, token);
            if (!next.AsSpan().SequenceEqual(decoded))
            {
                var edited = Open(PcStoryBody.Encode(current.Data, next, token), token);
                if (edited.Summary != current.Summary) throw new InvalidDataException("A map edit changed an unrelated save summary.");
                current = edited;
            }
        }
        if (request.ResetIllegalOperations)
        {
            var decoded = PcStoryBody.Decode(current.Data, token);
            var next = StorySections.ResetIllegalOperations(decoded, changes, token);
            float completion = StorySections.IllegalOperationsCompletion(next, token);
            bool completionChanged = current.Summary.Header.CompletionPercent != completion;
            if (!next.AsSpan().SequenceEqual(decoded) || completionChanged)
            {
                var headerSource = (byte[])current.Data.Clone();
                Put(headerSource, 344, BitConverter.SingleToUInt32Bits(completion));
                var edited = Open(PcStoryBody.Encode(headerSource, next, token), token);
                if (edited.Summary != (current.Summary with { Header = current.Summary.Header with { CompletionPercent = completion } }))
                    throw new InvalidDataException("An operation reset changed an unrelated save summary.");
                if (completionChanged) changes.Add(new("Overall completion", $"{current.Summary.Header.CompletionPercent:0.##}%", $"{completion:0.##}%"));
                current = edited;
            }
        }
        return (current, changes.ToArray());
    }

    private static uint HeaderChecksum(byte[] data, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        data.AsSpan(0, HeaderSize).CopyTo(header);
        header.Slice(352, 4).Clear();
        return PcStoryBody.ProviderDigest(header, token, 0x4bf672ed);
    }

    private static byte[] BuildCompanion(byte[] data, CancellationToken token)
    {
        var provider = new byte[296];
        Put(provider, 0, 6);
        Put(provider, 4, (uint)data.Length);
        Put(provider, 8, PcStoryBody.ProviderDigest(data, token));
        data.AsSpan(32, 8).CopyTo(provider.AsSpan(16));
        data.AsSpan(340, 4).CopyTo(provider.AsSpan(24));
        data.AsSpan(24, 8).CopyTo(provider.AsSpan(28));
        data.AsSpan(40, 256).CopyTo(provider.AsSpan(36));
        uint chain = 0;
        foreach (var (offset, size) in new[] { (16, 8), (36, 256), (24, 4), (28, 4), (32, 4), (8, 4) })
            chain = PcStoryBody.ProviderDigest(provider.AsSpan(offset, size), token, chain);
        Put(provider, 12, chain);
        return provider;
    }
}
