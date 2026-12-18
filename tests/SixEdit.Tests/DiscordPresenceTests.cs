using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class DiscordPresenceTests
{
    [TestMethod]
    public void TracksNestedBatchChildrenAndExcludesPreexistingProcesses()
    {
        var snapshot = new LaunchedGameSession.ProcessNode[]
        {
            new(40, 30, "larp.exe"), new(30, 20, "cmd.exe"), new(20, 10, "cmd.exe"),
            new(90, 10, "unrelated.exe"), new(91, 90, "unrelated-child.exe")
        };
        var tracked = LaunchedGameSession.Descendants(snapshot, new HashSet<int> { 10 }, new HashSet<int> { 90 });
        CollectionAssert.AreEquivalent(new[] { 10, 20, 30, 40 }, tracked.ToArray());
    }

    [TestMethod]
    public void GamePresenceOmitsLauncherLabelAndRetainsElapsedTime()
    {
        using var json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(DiscordPresence.Activity(1700000000, "test")));
        var args = json.RootElement.GetProperty("args");
        Assert.AreEqual(Environment.ProcessId, args.GetProperty("pid").GetInt32());
        var activity = args.GetProperty("activity");
        Assert.AreEqual("Playing GTA VI", activity.GetProperty("details").GetString());
        Assert.IsFalse(activity.TryGetProperty("state", out _));
        Assert.AreEqual(1700000000L, activity.GetProperty("timestamps").GetProperty("start").GetInt64());
        Assert.IsFalse(activity.TryGetProperty("secrets", out _));
    }

    [TestMethod]
    public async Task InvalidApplicationIdNeverConnects()
    {
        int connections = 0;
        using var presence = new DiscordPresence(_ => { connections++; throw new IOException(); });
        await presence.RunAsync("", 1);
        await presence.RunAsync("not-a-discord-id", 1);
        await presence.RunAsync("", null);
        Assert.AreEqual(0, connections);
        Assert.IsFalse(DiscordPresence.ValidApplicationId("12345678901234567\n"));
        Assert.IsTrue(DiscordPresence.ValidApplicationId("123456789012345678"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HandshakeActivityPingAndDisconnectUseLocalIpcOnly(bool playing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        string name = "SixEdit-discord-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var presence = new DiscordPresence(async token =>
        {
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(token);
            return client;
        });
        var running = presence.RunAsync("123456789012345678", playing ? 123L : null);
        await server.WaitForConnectionAsync(timeout.Token);
        var handshake = await Read(server, timeout.Token);
        Assert.AreEqual(0, handshake.Opcode);
        using (var json = JsonDocument.Parse(handshake.Payload))
        {
            Assert.AreEqual("123456789012345678", json.RootElement.GetProperty("client_id").GetString());
            Assert.AreEqual(1, json.RootElement.GetProperty("v").GetInt32());
        }
        await server.WriteAsync(DiscordPresence.Frame(1, "{\"evt\":\"READY\"}"u8.ToArray()), timeout.Token);
        var activity = await Read(server, timeout.Token);
        Assert.AreEqual(1, activity.Opcode);
        using (var json = JsonDocument.Parse(activity.Payload))
        {
            Assert.AreEqual("SET_ACTIVITY", json.RootElement.GetProperty("cmd").GetString());
            var published = json.RootElement.GetProperty("args").GetProperty("activity");
            Assert.AreEqual(playing ? "Playing GTA VI" : "In the launcher", published.GetProperty("details").GetString());
            if (playing) Assert.AreEqual(123L, published.GetProperty("timestamps").GetProperty("start").GetInt64());
            else Assert.IsFalse(published.TryGetProperty("timestamps", out _));
            Assert.IsFalse(published.TryGetProperty("state", out _));
        }
        byte[] ping = "ping-test"u8.ToArray();
        await server.WriteAsync(DiscordPresence.Frame(3, ping), timeout.Token);
        var pong = await Read(server, timeout.Token);
        Assert.AreEqual(4, pong.Opcode);
        CollectionAssert.AreEqual(ping, pong.Payload);
        presence.Dispose();
        await running.WaitAsync(timeout.Token);
        byte[] probe = new byte[1];
        Assert.AreEqual(0, await server.ReadAsync(probe, timeout.Token));
    }
    private static async Task<(int Opcode, byte[] Payload)> Read(Stream pipe, CancellationToken token)
    {
        byte[] header = new byte[8];
        await pipe.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        Assert.IsTrue(length is >= 0 and < 4096);
        byte[] bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, token);
        return (BinaryPrimitives.ReadInt32LittleEndian(header), bytes);
    }
}
