using System.ComponentModel;
using Microsoft.UI.Xaml;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed class SavesViewModel(SaveSession session, OriginalExport export, IStoryDetailsReader details, ISlotReplacement replacement, ISaveEditing editing,
    IXboxSource xbox, IXboxConnectionFactory xboxConnections, ISaveDeletion deletion) : INotifyPropertyChanged, IAsyncDisposable
{
    private IXboxCloudConnection? pendingXboxConnection;
    public IReadOnlyList<SaveSlot> Rows => session.Current?.Slots ?? [];
    public string? SelectedFolder => session.SelectedFolder;
    public string? SelectedProfile => session.Current?.Folder;
    public bool IsXbox => session.SelectedFolder is string folder && xbox.IsXboxFolder(folder);
    public bool CanSendXbox => IsXbox && xbox.HasXboxEdits(session.SelectedFolder!);
    public string XboxAccountName => IsXbox ? xbox.XboxAccountName(session.SelectedFolder!) : "";
    public string Source => IsXbox ? xbox.XboxSourceName(session.SelectedFolder!) : session.Current is { } profile ? $"Source: PC · {profile.Folder}" : "";
    public Visibility SourceVisibility => session.Current is null ? Visibility.Collapsed : Visibility.Visible;
    public string SourceButtonText => session.Current is null ? "Select source" : "Change source";
    public async Task<XboxAccount> ConnectXbox(CancellationToken token)
    {
        await DisposeAsync();
        pendingXboxConnection = await xboxConnections.ConnectAsync(token);
        return pendingXboxConnection.Account;
    }
    public async Task ImportXbox(IProgress<string> progress, CancellationToken token)
    {
        var connection = pendingXboxConnection ?? throw new InvalidOperationException("Connect the Xbox account first.");
        try
        {
            string folder = await xbox.ImportXboxAsync(connection, progress, token);
            await ChangeSourceAsync(folder, profiles => Task.FromResult<SaveProfile?>(profiles.Single()), token);
        }
        finally { await DisposeAsync(); }
    }
    public Task<string?> PendingXboxSource(XboxAccount account, CancellationToken token) => Task.Run(() => xbox.FindPendingXboxSource(account), token);
    public async Task ResumeXbox(string folder, CancellationToken token)
    {
        var account = pendingXboxConnection?.Account ?? throw new InvalidOperationException("Connect the Xbox account first.");
        if (await PendingXboxSource(account, token) != folder) throw new IOException("The pending Xbox workspace changed or belongs to another account.");
        await ChangeSourceAsync(folder, profiles => Task.FromResult<SaveProfile?>(profiles.Single()), token);
    }
    public async Task<int> SendXbox(IProgress<string> progress, CancellationToken token)
    {
        string folder = IsXbox ? session.SelectedFolder! : throw new InvalidOperationException("Select an Xbox source first.");
        progress.Report("Connecting to the Xbox app…");
        await using var connection = await xboxConnections.ConnectAsync(token);
        return await xbox.SendXboxAsync(folder, connection, progress, token);
    }
    public Task<string> CheckXboxEdit(Guid operation) => Task.Run(() => xbox.CheckXboxEdit(operation));
    public async ValueTask DisposeAsync()
    {
        var connection = pendingXboxConnection; pendingXboxConnection = null;
        if (connection is not null) await connection.DisposeAsync();
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public Task<SaveEditReview> ReviewEdit(string input, CancellationToken token) => Task.Run(() => editing.ReviewEdit(input, token), token);
    public Task<SaveEditReview> ReviewEdit(SaveSlot slot, CancellationToken token)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select a source first.");
        return Task.Run(() => editing.ReviewEdit(profile, slot, token), token);
    }
    public Task<SaveEditPreview> PreviewEdit(SaveEditReview review, SaveEditRequest request, CancellationToken token) =>
        Task.Run(() => editing.PreviewEdit(review, request, token), token);
    public async Task<string?> CommitEdit(SaveEditPreview preview, CancellationToken token)
    {
        await Task.Run(() => editing.CommitEdit(preview, token), token);
        if (session.SelectedFolder is not { } folder || session.Current is not { } profile) return null;
        try
        {
            if (await ChangeSourceAsync(folder, profiles => Task.FromResult(profiles.SingleOrDefault(p =>
                p.Folder.Equals(profile.Folder, StringComparison.OrdinalIgnoreCase))), default)) return null;
            return "Select the profile again to refresh the list.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { return "The list could not be refreshed. " + ex.Message; }
    }
    public Task<string> CheckEdit(Guid operation, string input) => Task.Run(() => editing.CheckEdit(operation, input));
    public Task ExportAsync(SaveSlot slot, string path, CancellationToken token) => export.RunAsync(session, slot, path, token);
    public Task<StoryDetails> ReadDetailsAsync(SaveSlot slot, CancellationToken token) =>
        Task.Run(() => details.ReadDetails(slot, token), token);

    public bool CanCommitReplacement(SaveSlot slot) => replacement.CanReplace(session.Current, slot);

    public Task<ReplacementReview> ReviewReplacement(SaveSlot slot, string file, CancellationToken token)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select a source first.");
        return Task.Run(() => replacement.Review(profile, slot, file, token), token);
    }

    public async Task<string?> CommitReplacement(ReplacementReview review, CancellationToken token)
    {
        string folder = session.SelectedFolder ?? throw new InvalidOperationException("Select a source first.");
        if (!string.Equals(session.Current?.Folder, review.Profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected profile changed.");
        await Task.Run(() => replacement.Commit(review, token), token);
        try
        {
            if (await ChangeSourceAsync(folder, profiles => Task.FromResult(profiles.SingleOrDefault(p =>
                p.Folder.Equals(review.Profile, StringComparison.OrdinalIgnoreCase))), default))
                return null;
            return "Select the profile again to refresh the list.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return "The list could not be refreshed. " + ex.Message;
        }
    }

    public Task<string> CheckReplacement(Guid id)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select the matching profile first.");
        return Task.Run(() => replacement.Check(id, profile));
    }

    public Task<DeletionReview> ReviewDeletion(SaveSlot slot, CancellationToken token)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select a source first.");
        return Task.Run(() => deletion.ReviewDeletion(profile, slot, token), token);
    }

    public async Task<string?> DeleteSave(DeletionReview review, CancellationToken token)
    {
        string folder = session.SelectedFolder ?? throw new InvalidOperationException("Select a source first.");
        if (!string.Equals(session.Current?.Folder, review.Profile, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The selected profile changed.");
        await Task.Run(() => deletion.DeleteSave(review, token), token);
        try
        {
            if (await ChangeSourceAsync(folder, profiles => Task.FromResult(profiles.SingleOrDefault(p =>
                p.Folder.Equals(review.Profile, StringComparison.OrdinalIgnoreCase))), default)) return null;
            return "Select the profile again to refresh the list.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { return "The list could not be refreshed. " + ex.Message; }
    }

    public Task<string> CheckDeletion(Guid id)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select the matching profile first.");
        return Task.Run(() => deletion.CheckDeletion(id, profile));
    }

    public async Task<bool> ChangeSourceAsync(string? folder,
        Func<IReadOnlyList<SaveProfile>, Task<SaveProfile?>> choose, CancellationToken token)
    {
        if (!await session.ChangeSourceAsync(folder, choose, token)) return false;
        PropertyChanged?.Invoke(this, new(nameof(Rows)));
        PropertyChanged?.Invoke(this, new(nameof(Source)));
        PropertyChanged?.Invoke(this, new(nameof(SourceVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(SourceButtonText)));
        return true;
    }
}
