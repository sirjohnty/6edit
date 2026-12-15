using SixEdit.Core;

namespace SixEdit.Application;

public sealed record DeletionReview(string Profile, int Position, string Fingerprint, string Mission,
    IReadOnlyList<ExpectedComponent> Reviewed);

public interface ISaveDeletion
{
    DeletionReview ReviewDeletion(SaveProfile profile, SaveSlot slot, CancellationToken token);
    void DeleteSave(DeletionReview review, CancellationToken token);
    string CheckDeletion(Guid operation, SaveProfile profile);
}
