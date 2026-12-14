namespace SixEdit.Core;

public enum SlotState { Empty, Present, MissingComponent, Ambiguous, Unreadable, Unsupported }

public sealed record SaveSlot(int Position, SlotState State, IReadOnlyList<string> RevisionPaths, string? Fingerprint = null)
{
    public string Label => Position == 0 ? "Autosave" : Position.ToString("00");
    public string Mission => State switch
    {
        SlotState.Empty => "Empty slot",
        SlotState.Present => "Not available",
        SlotState.MissingComponent => "Incomplete save",
        SlotState.Ambiguous => "Ambiguous revisions",
        SlotState.Unreadable => "Unreadable save",
        _ => "Unsupported save"
    };
    public string DateSaved => State == SlotState.Empty ? "—" : "Not available";
}

public sealed record SaveProfile(string Folder, IReadOnlyList<SaveSlot> Slots);
