using SixEdit.Core;

namespace SixEdit.Application;

public sealed record OriginalComponent(string Name, byte[] Bytes, string Sha256);
public sealed record CapturedSlot(string Container, string Revision, int Position,
    string Fingerprint, IReadOnlyList<OriginalComponent> Components);

public interface IOriginalReader
{
    CapturedSlot Capture(SaveProfile profile, SaveSlot slot, CancellationToken cancellation);
}

public interface IOriginalRepository
{
    void Export(string selectedRoot, string profile, CapturedSlot capture, string destination, CancellationToken cancellation);
}

public sealed class OriginalExport(IOriginalReader reader, IOriginalRepository repository)
{
    public Task RunAsync(SaveSession session, SaveSlot slot, string destination, CancellationToken token)
    {
        var profile = session.Current ?? throw new InvalidOperationException("Select a source first.");
        var root = session.SelectedFolder ?? throw new InvalidOperationException("Select a source first.");
        if (!profile.Slots.Contains(slot) || slot.State != SlotState.Present || slot.Fingerprint is null)
            throw new InvalidOperationException("This slot has no verified original data to export.");
        return Task.Run(() =>
        {
            var capture = reader.Capture(profile, slot, token);
            repository.Export(root, profile.Folder, capture, destination, token);
        }, token);
    }
}
