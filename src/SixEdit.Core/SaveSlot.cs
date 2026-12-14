namespace SixEdit.Core;

public enum SlotState { Empty, Present, MissingComponent, Ambiguous, Unreadable, Unsupported }

public sealed record SaveHeaderMetadata(string? Title, DateTimeOffset? SavedAtUtc, float? CompletionPercent = null);

public sealed record SaveSlot(int Position, SlotState State, IReadOnlyList<string> RevisionPaths,
    string? Fingerprint = null, SaveHeaderMetadata? Header = null)
{
    public string Label => Position == 0 ? "Autosave" : Position.ToString("00");
    public string Mission => State switch
    {
        SlotState.Empty => "Empty slot",
        SlotState.Present when Header is { Title: { } title, CompletionPercent: { } percent } =>
            $"{title} ({MathF.Round(percent, MidpointRounding.AwayFromZero)}%)",
        SlotState.Present => Header?.Title ?? "Not available",
        SlotState.MissingComponent => "Incomplete save",
        SlotState.Ambiguous => "Ambiguous revisions",
        SlotState.Unreadable => "Unreadable save",
        _ => "Unsupported save"
    };
    public string DateSaved => State switch
    {
        SlotState.Empty => "—",
        SlotState.Present when Header?.SavedAtUtc is { } saved => saved.ToLocalTime().ToString("g"),
        _ => "Not available"
    };
}

public sealed record SaveProfile(string Folder, IReadOnlyList<SaveSlot> Slots);
