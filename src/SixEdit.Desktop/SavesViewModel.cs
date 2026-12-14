using System.ComponentModel;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed class SavesViewModel(SaveSession session, OriginalExport export, IStoryDetailsReader details, ISlotReplacement replacement) : INotifyPropertyChanged
{
    public IReadOnlyList<SaveSlot> Rows => session.Current?.Slots ?? [];
    public string? SelectedFolder => session.SelectedFolder;
    public string? SelectedProfile => session.Current?.Folder;
    public string Source => session.Current is { } profile ? $"Source: PC Recomp · {profile.Folder}" : "Source: No source selected";
    public event PropertyChangedEventHandler? PropertyChanged;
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

    public async Task<bool> ChangeSourceAsync(string? folder,
        Func<IReadOnlyList<SaveProfile>, Task<SaveProfile?>> choose, CancellationToken token)
    {
        if (!await session.ChangeSourceAsync(folder, choose, token)) return false;
        PropertyChanged?.Invoke(this, new(nameof(Rows)));
        PropertyChanged?.Invoke(this, new(nameof(Source)));
        return true;
    }
}
