using SixEdit.Core;

namespace SixEdit.Application;

public sealed record SaveSummary(SaveHeaderMetadata Header, StoryDetails Details);
public sealed record ReplacementReview(SaveSummary? Current, SaveSummary Incoming, string Profile, int Position,
    string? Revision, string InputPath, string InputHash, IReadOnlyList<ExpectedComponent> Reviewed);

public static class ReplacementWorkspace
{
    public static string Saves(string appData)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(appData));
        if (directory.Name == "Store" && directory.Parent is { } parent &&
            (parent.Name.Equals("data", StringComparison.OrdinalIgnoreCase) || parent.Name.Equals("6edit-data", StringComparison.OrdinalIgnoreCase))) directory = parent;
        return Path.GetFullPath(Path.Combine(directory.FullName, "..", "..", "replacement-test-data", "7952987A", "saves"));
    }

    public static bool Contains(string appData, string path)
    {
        string root = Saves(appData);
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public interface ISlotReplacement
{
    bool CanReplace(SaveProfile? profile, SaveSlot slot);
    ReplacementReview Review(SaveProfile profile, SaveSlot slot, string input, CancellationToken token);
    void Commit(ReplacementReview review, CancellationToken token);
    string Check(Guid operation, SaveProfile profile);
}
