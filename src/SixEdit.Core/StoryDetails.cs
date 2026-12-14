namespace SixEdit.Core;

public sealed record CriminalProfile(double Score, int BreakingPoints)
{
    // Only name scores and levels that have been matched to an in-game profile.
    public string? Label => (BreakingPoints, Score) switch
    {
        (3, _) => "Irredeemable",
        (0, 4) => "Professional",
        (0, >= -29.4 and <= -24.2) => "Hardened",
        _ => null
    };
}

public sealed record StoryDetails(long? CheckingBalance = null, long? PlaytimeMilliseconds = null,
    CriminalProfile? Jason = null, CriminalProfile? Lucia = null, int? RelationshipLevel = null,
    int? RelationshipScore = null)
{
    // Paired PC save and in-game observation. Other tiers need their own observations.
    public string? RelationshipStatus => (RelationshipLevel, RelationshipScore) switch
    {
        (2, _) => "Crazy in Love (3/4)",
        (_, int score) => $"Score {score}/100",
        _ => null
    };
}
