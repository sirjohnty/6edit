using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace SixEdit.Infrastructure;

// Discord's local RPC transport; no bot token, account login or additional runtime.
public sealed class DiscordPresence(Func<CancellationToken, Task<Stream>>? connect = null) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private Stream? connection;
    public static bool ValidApplicationId(string? value) => value is { Length: >= 17 and <= 20 } &&
        value.All(char.IsAsciiDigit) && ulong.TryParse(value, out ulong id) && id != 0;

    public Task RunAsync(string applicationId, long? startedAt) => Task.Run(async () =>
    {
        if (!ValidApplicationId(applicationId)) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = connect is null ? await Connect(stop.Token) : await connect(stop.Token);
                connection = pipe;
                await Send(pipe, 0, new { v = 1, client_id = applicationId }, stop.Token);
                using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                using (var ready = await Read(pipe, handshakeTimeout.Token))
                    if (ready.RootElement.GetProperty("evt").GetString() != "READY") throw new IOException("Discord did not accept the Rich Presence application.");
                await Send(pipe, 1, Activity(startedAt, Guid.NewGuid().ToString("N")), stop.Token);
                await ReadUpdates(pipe, stop.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or ObjectDisposedException or JsonException or InvalidOperationException or KeyNotFoundException)
            { /* Discord may be closed or restarted; gameplay must remain unaffected. */ }
            finally { connection = null; }
            try { await Task.Delay(TimeSpan.FromSeconds(15), stop.Token); }
            catch (OperationCanceledException) { break; }
        }
    });

    private async Task ReadUpdates(Stream pipe, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var reply = await Read(pipe, token);
            if (reply.RootElement.TryGetProperty("evt", out var evt) && evt.GetString() == "ERROR")
                throw new IOException("Discord rejected the presence update.");
        }
    }
    internal static object Activity(long? startedAt, string nonce)
    {
        var activity = new Dictionary<string, object>
        {
            ["type"] = 0,
            ["details"] = startedAt.HasValue ? "Playing GTA VI" : "In the launcher"
        };
        if (startedAt is { } start) activity["timestamps"] = new { start };
        return new { cmd = "SET_ACTIVITY", args = new { pid = Environment.ProcessId, activity }, nonce };
    }
    private static async Task<NamedPipeClientStream> Connect(CancellationToken token)
    {
        for (int index = 0; index < 10; index++)
        {
            var pipe = new NamedPipeClientStream(".", "discord-ipc-" + index, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await pipe.ConnectAsync(150, token); return pipe; }
            catch (Exception ex) when (ex is TimeoutException or IOException) { pipe.Dispose(); }
            catch { pipe.Dispose(); throw; }
        }
        throw new IOException("Discord desktop is not running.");
    }
    internal static byte[] Frame(int opcode, byte[] payload)
    {
        byte[] frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
        payload.CopyTo(frame, 8);
        return frame;
    }
    private async Task Send(Stream pipe, int opcode, object payload, CancellationToken token) =>
        await Write(pipe, Frame(opcode, JsonSerializer.SerializeToUtf8Bytes(payload)), token);
    private async Task Write(Stream pipe, byte[] frame, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await pipe.WriteAsync(frame, timeout.Token);
        await pipe.FlushAsync(timeout.Token);
    }
    private async Task<JsonDocument> Read(Stream pipe, CancellationToken token)
    {
        while (true)
        {
            byte[] header = new byte[8];
            await pipe.ReadExactlyAsync(header, token);
            int opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > 1024 * 1024) throw new IOException("Invalid Discord IPC frame length.");
            byte[] payload = new byte[length];
            await pipe.ReadExactlyAsync(payload, token);
            if (opcode == 3) { await Write(pipe, Frame(4, payload), token); continue; }
            if (opcode != 1) throw new IOException("Discord closed the IPC connection.");
            return JsonDocument.Parse(payload);
        }
    }
    public void Dispose()
    {
        stop.Cancel();
        // Discord clears this process's activity when the IPC connection closes.
        connection?.Dispose();
    }
}
