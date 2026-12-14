using System.ComponentModel;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Desktop;

public sealed class SavesViewModel(SaveSession session, OriginalExport export, IStoryDetailsReader details) : INotifyPropertyChanged
{
    public IReadOnlyList<SaveSlot> Rows => session.Current?.Slots ?? [];
    public string? SelectedFolder => session.SelectedFolder;
    public string? SelectedProfile => session.Current?.Folder;
    public string Source => session.Current is { } profile ? $"Source: PC Recomp · {profile.Folder}" : "Source: No source selected";
    public event PropertyChangedEventHandler? PropertyChanged;
    public Task ExportAsync(SaveSlot slot, string path, CancellationToken token) => export.RunAsync(session, slot, path, token);
    public Task<StoryDetails> ReadDetailsAsync(SaveSlot slot, CancellationToken token) =>
        Task.Run(() => details.ReadDetails(slot, token), token);

    public async Task<bool> ChangeSourceAsync(string? folder,
        Func<IReadOnlyList<SaveProfile>, Task<SaveProfile?>> choose, CancellationToken token)
    {
        if (!await session.ChangeSourceAsync(folder, choose, token)) return false;
        PropertyChanged?.Invoke(this, new(nameof(Rows)));
        PropertyChanged?.Invoke(this, new(nameof(Source)));
        return true;
    }
}
