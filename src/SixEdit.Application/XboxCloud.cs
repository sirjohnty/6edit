namespace SixEdit.Application;

public sealed record XboxAccount(string Xuid, string Gamertag);
public sealed record XboxReply(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body);
public interface IXboxCloudConnection : IAsyncDisposable
{
    XboxAccount Account { get; }
    Task<XboxReply> RequestAsync(string method, string suffix, byte[]? body, IReadOnlyDictionary<string, string>? headers, CancellationToken token);
    Task UploadBlockAsync(Uri address, byte[] body, CancellationToken token);
}
public interface IXboxConnectionFactory
{
    Task<IXboxCloudConnection> ConnectAsync(CancellationToken token);
}
public interface IXboxSource
{
    bool IsXboxFolder(string folder);
    string XboxSourceName(string folder);
    string XboxAccountName(string folder);
    bool HasXboxEdits(string folder);
    string? FindPendingXboxSource(XboxAccount account);
    Task<string> ImportXboxAsync(IXboxCloudConnection connection, IProgress<string>? progress, CancellationToken token);
    Task<int> SendXboxAsync(string folder, IXboxCloudConnection connection, IProgress<string>? progress, CancellationToken token);
    string CheckXboxEdit(Guid operation);
}
