using System.Security.Cryptography;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : ISaveEditing
{
    private sealed record EditContext(int SchemaVersion, Guid StoreId, Guid OperationId, string Input);

    public SaveEditReview ReviewEdit(SaveProfile profile, SaveSlot slot, CancellationToken token)
    {
        if (slot.State != SlotState.Present) throw new InvalidDataException("Choose an occupied, readable save to edit.");
        if (IsXboxFolder(profile.Folder)) return ReviewXboxEdit(profile, slot, token);
        var review = Review(profile, slot, Path.Combine(slot.RevisionPaths.Single(), "0"), token);
        using var input = OpenReplacementFile(review.InputPath);
        var package = PcStoryPackage.Open(ReadReplacementFile(input), token);
        return new(review.InputPath, review.InputHash, review.Current!, review, Maximum(package, token));
    }

    public SaveEditReview ReviewEdit(string input, CancellationToken token)
    {
        string path = Path.GetFullPath(input);
        if (XboxFolderForPath(path) is string xboxFolder)
        {
            var profile = DiscoverXbox(xboxFolder, token);
            foreach (var slot in profile.Slots.Where(s => s.State == SlotState.Present))
            {
                var current = CaptureXbox(xboxFolder, slot.Position, token);
                int data = Array.FindIndex(current.Container.Atoms, a => a.Name == "Save Game Data");
                string expected = Path.Combine(current.Directory, "atoms", data.ToString("0000") + ".bin");
                if (path.Equals(expected, StringComparison.OrdinalIgnoreCase)) return ReviewXboxEdit(profile, slot, token);
            }
            throw new InvalidDataException("Choose the current Xbox Save Game Data file, or use Edit on its save-list row.");
        }
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        // A managed container must be edited as a complete new generation.
        bool container = File.Exists(Path.Combine(directory.FullName, "manifest")) ||
            File.Exists(Path.Combine(directory.FullName, "blobs")) ||
            (Path.GetFileName(path) is "0" or "1" &&
                (File.Exists(Path.Combine(directory.FullName, "1")) ||
                 directory.Parent?.Name.StartsWith("SARC", StringComparison.OrdinalIgnoreCase) == true));
        if (container)
        {
            if (Path.GetFileName(path) != "0" || directory.Parent?.Parent is not { } profileFolder)
                throw new InvalidDataException("Choose the story data file named 0 from the current slot revision.");
            var matches = new PcSourceReader(root).Discover(profileFolder.FullName, token)
                .SelectMany(p => p.Slots.Select(s => (Profile: p, Slot: s)))
                .Where(p => p.Slot.State == SlotState.Present && p.Slot.RevisionPaths.Any(r =>
                    r.Equals(directory.FullName, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("Choose the current readable revision of this save.");
            return ReviewEdit(matches[0].Profile, matches[0].Slot, token);
        }
        path = CheckEditFile(path);
        var target = new ExportTarget(path, "", () => CheckEditFile(path));
        byte[] bytes = target.ReadScope().Single().Bytes ?? throw new IOException("The selected save is missing.");
        var package = PcStoryPackage.Open(bytes, token);
        return new(path, Convert.ToHexString(SHA256.HashData(bytes)), package.Summary, MaximumBalance: Maximum(package, token));
    }

    private static long Maximum(PcStoryPackage package, CancellationToken token)
    {
        try { return package.CheckingMaximum(token); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or System.Text.Json.JsonException) { return 0; }
    }

    public SaveEditPreview PreviewEdit(SaveEditReview review, SaveEditRequest request, CancellationToken token)
    {
        using var input = OpenReplacementFile(review.InputPath);
        var bytes = ReadReplacementFile(input);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != review.InputHash) throw new IOException("The save changed while the editor was open. Open it again before editing.");
        var package = PcStoryPackage.Open(bytes, token);
        if (package.Summary != review.Current) throw new IOException("The reviewed save summary changed.");
        var result = package.ApplyEdits(request, token);
        if (result.Changes.Count == 0) throw new InvalidOperationException("The save already has the requested values. No changes were made.");
        return new(review, request, result.Changes);
    }

    public void CommitEdit(SaveEditReview review, long balance, CancellationToken token)
        => CommitEdit(PreviewEdit(review, new(Balance: balance), token), token);

    public void CommitEdit(SaveEditPreview preview, CancellationToken token)
    {
        var review = preview.Review;
        token.ThrowIfCancellationRequested();
        using var input = OpenReplacementFile(review.InputPath);
        var original = ReadReplacementFile(input);
        if (Convert.ToHexString(SHA256.HashData(original)) != review.InputHash)
            throw new IOException("The save changed while the editor was open. Open it again before editing.");
        var package = PcStoryPackage.Open(original, token);
        if (package.Summary != review.Current) throw new IOException("The reviewed save summary changed.");
        var result = package.ApplyEdits(preview.Request, token);
        if (result.Changes.Count == 0 || !result.Changes.SequenceEqual(preview.Changes)) throw new IOException("The edited values differ from the reviewed changes. Open the editor again.");
        // Stamp only a confirmed edit, after the deterministic preview has been
        // rechecked. Companion/provider metadata is rebuilt from this header.
        var edited = result.Package.WithSavedAt(DateTimeOffset.UtcNow, token);
        if (review.Slot is { } slot)
        {
            if (slot.InputPath != review.InputPath || slot.InputHash != review.InputHash || slot.Current != review.Current ||
                package.Index != (slot.Position == 0 ? 15 : slot.Position - 1)) throw new InvalidDataException("The editor target is inconsistent.");
            CommitPackage(slot, edited, original, token);
            return;
        }
        string path = CheckEditFile(review.InputPath);
        Guid operationId = Guid.NewGuid();
        string operation = At(Path.Combine("operations", operationId.ToString("N")));
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, ".6edit-edit-" + operationId.ToString("N") + ".tmp");
        RejectLinks(operation);
        Directory.CreateDirectory(operation);
        PublishJson(Path.Combine(operation, "edit.json"), new EditContext(1, id, operationId, path), null);
        var target = new ExportTarget(path, temporary, () => CheckEditFile(path)) { Replacing = true };
        var reviewed = new[] { new ExpectedComponent("file", review.InputHash) };
        try
        {
            WriteVerified(temporary, edited.Data, Convert.ToHexString(SHA256.HashData(edited.Data)));
            // File.Replace needs the original read handle closed. The protected
            // commit rechecks its complete bytes after verified backup.
            input.Dispose();
            CommitProtected(operationId, target, reviewed, [new("file", Convert.ToHexString(SHA256.HashData(edited.Data)))], token);
        }
        finally
        {
            // Only the exact temporary file created by this operation is retired.
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public string CheckEdit(Guid operation, string input)
    {
        var context = ReadJson<EditContext>(At(Path.Combine("operations", operation.ToString("N"), "edit.json")));
        string path = CheckEditFile(input);
        if (context.SchemaVersion != 1 || context.StoreId != id || context.OperationId != operation ||
            !path.Equals(context.Input, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Choose the file recorded for this edit.");
        return Reconcile(operation, new ExportTarget(path, "", () => CheckEditFile(path)));
    }

    private string CheckEditFile(string input)
    {
        RejectLinks(input);
        string path = LongName(input);
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS")
            throw new InvalidDataException("Save editing requires a local fixed NTFS drive.");
        string managed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (path.StartsWith(managed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a save outside 6edit's stored records and backups.");
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(path)!); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "manifest")) || File.Exists(Path.Combine(folder.FullName, "blobs")) ||
                File.Exists(Path.Combine(folder.FullName, "store.json")))
                throw new InvalidDataException("Open the current save through its slot to edit a managed container.");
        return path;
    }
}
