using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed class NativeXboxConnectionFactory(string scriptsFolder) : IXboxConnectionFactory
{
    public Task<IXboxCloudConnection> ConnectAsync(CancellationToken token) => NativeXboxConnection.ConnectAsync(scriptsFolder, token);
}

internal sealed class NativeXboxConnection : IXboxCloudConnection
{
    private readonly NamedPipeServerStream pipe;
    private readonly StreamReader reader;
    private readonly StreamWriter writer;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HttpClient blobs = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(45) };
    private bool closed;
    public XboxAccount Account { get; private set; } = new("", "");
    private NativeXboxConnection(NamedPipeServerStream pipe)
    {
        if (!pipe.IsConnected) throw new InvalidOperationException("Connect the Xbox helper pipe before opening its reader and writer.");
        this.pipe = pipe;
        reader = new(pipe, new UTF8Encoding(false), false, 65536, true);
        writer = new(pipe, new UTF8Encoding(false), 65536, true) { AutoFlush = true };
    }
    internal static async Task<IXboxCloudConnection> ConnectAsync(string folder, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Xbox cloud access requires Windows and the Xbox app.");
        string script = Path.Combine(Path.GetFullPath(folder), "Launch.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("The Xbox connection helper is missing. Rebuild the complete program folder.");
        string pipeName = "6edit-Xbox-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
        try
        {
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script, "-PipeName", pipeName }) start.ArgumentList.Add(arg);
            using var launcher = Process.Start(start) ?? throw new IOException("The Xbox connection helper could not start.");
            return await AcceptAsync(pipe, token);
        }
        catch { pipe.Dispose(); throw; }
    }
    // The helper must connect before AutoFlush can touch the stream. This also
    // keeps startup failure/cancellation responsible for closing the owned pipe.
    internal static async Task<NativeXboxConnection> AcceptAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        NativeXboxConnection? connection = null;
        try
        {
            await pipe.WaitForConnectionAsync(token).WaitAsync(TimeSpan.FromSeconds(45), token);
            connection = new NativeXboxConnection(pipe);
            string line = await connection.reader.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(90), token) ?? throw new IOException("The Xbox app connection closed during sign-in.");
            using var response = JsonDocument.Parse(line);
            if (response.RootElement.TryGetProperty("error", out _)) throw new IOException("Xbox app sign-in failed. Open the Xbox app, sign in with your console account, and try again.");
            string xuid = response.RootElement.GetProperty("xuid").GetString() ?? "";
            string gamertag = response.RootElement.GetProperty("gamertag").GetString() ?? "";
            if (!Regex.IsMatch(xuid, "^[0-9]{1,20}$", RegexOptions.CultureInvariant) || string.IsNullOrWhiteSpace(gamertag) || gamertag.Length > 128)
                throw new IOException("The Xbox app did not return a verified account.");
            connection.Account = new(xuid, gamertag);
            return connection;
        }
        catch
        {
            if (connection is not null) await connection.DisposeAsync();
            else pipe.Dispose();
            throw;
        }
    }
    public async Task<XboxReply> RequestAsync(string method, string suffix, byte[]? body, IReadOnlyDictionary<string, string>? headers, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (closed) throw new IOException("The Xbox app connection has closed. Select the Xbox source again.");
            string request = JsonSerializer.Serialize(new { method, suffix, body = Convert.ToBase64String(body ?? []), headers });
            await writer.WriteLineAsync(request.AsMemory(), token);
            string line = await reader.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(90), token) ?? throw new IOException("The Xbox connection ended before the request was answered.");
            if (line.Length > 24 * 1024 * 1024) throw new IOException("The Xbox connection returned an oversized response.");
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.TryGetProperty("error", out _)) throw new IOException("The Xbox app could not sign or complete the cloud request. No automatic write retry was attempted.");
            var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("headers", out var rawHeaders)) foreach (var p in rawHeaders.EnumerateObject()) kept[p.Name] = p.Value.GetString() ?? "";
            byte[] bytes = Convert.FromBase64String(root.GetProperty("body").GetString() ?? "");
            if (bytes.Length > XboxCloudProtocol.FileLimit) throw new IOException("The Xbox reply exceeds the supported size.");
            return new(root.GetProperty("status").GetInt32(), kept, bytes);
        }
        catch { await DisposeAsync(); throw; }
        finally { gate.Release(); }
    }
    public async Task UploadBlockAsync(Uri address, byte[] body, CancellationToken token)
    {
        if (!XboxCloudProtocol.TrustedBlob(address) || body.Length > 4 * 1024 * 1024) throw new InvalidDataException("Invalid Xbox upload block.");
        using var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("x-ms-blob-type", "BlockBlob");
        using var reply = await blobs.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)reply.StatusCode is not (200 or 201)) throw new IOException($"Xbox blob upload failed (HTTP {(int)reply.StatusCode}).");
    }
    public ValueTask DisposeAsync()
    {
        if (!closed)
        {
            closed = true;
            pipe.Dispose(); blobs.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
