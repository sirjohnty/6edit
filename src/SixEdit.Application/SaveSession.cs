using SixEdit.Core;

namespace SixEdit.Application;

public interface IStoryDetailsReader
{
    StoryDetails ReadDetails(SaveSlot slot, CancellationToken cancellation);
}

public interface IPcSourceReader
{
    IReadOnlyList<SaveProfile> Discover(string selectedFolder, CancellationToken cancellation);
}

public sealed class SaveSession(IPcSourceReader reader)
{
    public SaveProfile? Current { get; private set; }
    public string? SelectedFolder { get; private set; }

    public async Task<bool> ChangeSourceAsync(string? folder,
        Func<IReadOnlyList<SaveProfile>, Task<SaveProfile?>> choose, CancellationToken cancellation)
    {
        if (folder is null) return false;
        var profiles = await Task.Run(() => reader.Discover(folder, cancellation), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (profiles.Count == 0) throw new InvalidDataException("No supported PC save profile was found in this folder.");
        var selected = profiles.Count == 1 ? profiles[0] : await choose(profiles);
        cancellation.ThrowIfCancellationRequested();
        if (selected is null) return false;
        if (!profiles.Contains(selected)) throw new InvalidOperationException("The chosen profile is outside this selection.");
        Current = selected;
        SelectedFolder = folder;
        return true;
    }
}
