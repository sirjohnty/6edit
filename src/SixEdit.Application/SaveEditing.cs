using SixEdit.Core;

namespace SixEdit.Application;

public sealed record SaveEditReview(string InputPath, string InputHash, SaveSummary Current, ReplacementReview? Slot = null, long MaximumBalance = 0);
public sealed record SaveEditRequest(long? Balance = null, bool MaxAmmo = false, bool MaxHealing = false, bool RevealMap = false, bool ResetIllegalOperations = false);
public sealed record SaveEditChange(string Name, string Before, string After);
public sealed record SaveEditPreview(SaveEditReview Review, SaveEditRequest Request, IReadOnlyList<SaveEditChange> Changes);

public interface ISaveEditing
{
    SaveEditReview ReviewEdit(string input, CancellationToken token);
    SaveEditReview ReviewEdit(SaveProfile profile, SaveSlot slot, CancellationToken token);
    void CommitEdit(SaveEditReview review, long balance, CancellationToken token);
    SaveEditPreview PreviewEdit(SaveEditReview review, SaveEditRequest request, CancellationToken token);
    void CommitEdit(SaveEditPreview preview, CancellationToken token);
    string CheckEdit(Guid operation, string input);
}
