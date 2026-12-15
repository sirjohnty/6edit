using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class NativeXboxConnectionTests
{
    private static NamedPipeServerStream Server(string name) => new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    [TestMethod]
    public void AutoFlushOnAnUnconnectedPipeReproducesTheReportedFailure()
    {
        using var pipe = Server("SixEdit-pipe-repro-" + Guid.NewGuid().ToString("N"));
        var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true);
        try { Assert.ThrowsExactly<InvalidOperationException>(() => writer.AutoFlush = true); }
        finally
        {
            // Disposal also flushes the deliberately unconnected stream.
            try { writer.Dispose(); } catch (InvalidOperationException) { }
        }
    }

    [TestMethod]
    public async Task RealPipeConnectsBeforeOpeningStreamsThenHandlesHandshakeAndRequest()
    {
        string name = "SixEdit-pipe-test-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = Server(name);
        Task<NativeXboxConnection> accepting = NativeXboxConnection.AcceptAsync(pipe, timeout.Token);
        Assert.IsFalse(accepting.IsCompleted, "Startup must wait for the helper instead of flushing an unconnected stream.");
        using var helper = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await helper.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(helper, new UTF8Encoding(false), false, 1024, true);
        using var writer = new StreamWriter(helper, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        await writer.WriteLineAsync("{\"xuid\":\"1111111111111111\",\"gamertag\":\"Pipe test\"}");
        await using var connection = await accepting;
        Assert.AreEqual("Pipe test", connection.Account.Gamertag);
        Task handle = Task.Run(async () =>
        {
            string? line = await reader.ReadLineAsync(timeout.Token);
            using var command = JsonDocument.Parse(line!);
            Assert.AreEqual("GET", command.RootElement.GetProperty("method").GetString());
            Assert.AreEqual("?maxItems=100", command.RootElement.GetProperty("suffix").GetString());
            await writer.WriteLineAsync("{\"status\":200,\"headers\":{\"etag\":\"test-version\"},\"body\":\"e30=\"}");
        }, timeout.Token);
        var reply = await connection.RequestAsync("GET", "?maxItems=100", null, null, timeout.Token);
        await handle;
        Assert.AreEqual(200, reply.Status);
        Assert.AreEqual("test-version", reply.Headers["etag"]);
        Assert.AreEqual("{}", Encoding.UTF8.GetString(reply.Body));
        // Stop the helper wrappers before the server disconnects and makes their
        // disposal attempt an automatic flush of a broken pipe.
        writer.AutoFlush = false;
    }

    [TestMethod]
    public async Task CancellationBeforeTheHelperConnectsClosesTheOwnedPipe()
    {
        using var pipe = Server("SixEdit-pipe-cancel-" + Guid.NewGuid().ToString("N"));
        using var cancellation = new CancellationTokenSource();
        var accepting = NativeXboxConnection.AcceptAsync(pipe, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await accepting);
        Assert.ThrowsExactly<ObjectDisposedException>(() => pipe.WaitForConnection());
    }

    [TestMethod]
    public async Task AHelperStartupErrorIsReportedAfterConnectionAndWithoutAccountAcceptance()
    {
        string name = "SixEdit-pipe-error-" + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = Server(name);
        var accepting = NativeXboxConnection.AcceptAsync(pipe, timeout.Token);
        using var helper = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await helper.ConnectAsync(timeout.Token);
        byte[] error = Encoding.UTF8.GetBytes("{\"error\":\"Helper startup failed\"}\n");
        await helper.WriteAsync(error, timeout.Token);
        await Assert.ThrowsExactlyAsync<IOException>(async () => await accepting);
        Assert.ThrowsExactly<ObjectDisposedException>(() => pipe.WaitForConnection());
    }
}
