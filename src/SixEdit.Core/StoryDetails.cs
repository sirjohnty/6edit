namespace SixEdit.Core;

public sealed record CriminalProfile(double Score, int BreakingPoints)
{
    // The permanent state overrides the score. Each boundary belongs to the lower tier.
    public string? Label => (BreakingPoints, Score) switch
    {
        (< 0 or > 3, _) or (_, not (>= -100 and <= 10)) => null,
        (3, _) => "Irredeemable",
        (_, > -11) => "Professional",
        (_, > -41) => "Hardened",
        (_, > -71) => "Violent",
        _ => "Psycho"
    };
}

public sealed record StoryDetails(long? CheckingBalance = null, long? PlaytimeMilliseconds = null,
    CriminalProfile? Jason = null, CriminalProfile? Lucia = null, int? RelationshipLevel = null,
    int? RelationshipScore = null)
{
    // Use the stored grade for the menu label. The relationship points are a separate field.
    public string? RelationshipStatus => (RelationshipLevel, RelationshipScore) switch
    {
        (0, _) => "Running on Empty (1/4)",
        (1, _) => "Partners in Crime (2/4)",
        (2, _) => "Crazy in Love (3/4)",
        (3, _) => "Hot Together (4/4)",
        (_, >= 0 and <= 100) => $"Score {RelationshipScore}/100",
        _ => null
    };
}
