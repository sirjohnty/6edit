using System.Security.Cryptography;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : IOperationReview
{
    private sealed record ProtectionFile(string Key, string? Copy, string? Sha256);
    private sealed record Protection(int SchemaVersion, Guid StoreId, Guid OperationId, string Identity, ProtectionFile[] Files);
    private sealed record CommitIntent(int SchemaVersion, Guid StoreId, Guid OperationId, string Identity,
        string Backup, IReadOnlyList<ExpectedComponent> Before, IReadOnlyList<ExpectedComponent> After);
    private sealed record VerifiedEffect(int SchemaVersion, Guid StoreId, Guid OperationId, bool Verified);

    internal static ExpectedComponent[] Describe(IReadOnlyList<TargetComponent> scope)
    {
        if (scope.Count is 0 or > 4096 || scope.Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() != scope.Count ||
            scope.Any(c => string.IsNullOrWhiteSpace(c.Key) || c.Key.Length > 1024 || c.Bytes?.Length > 16 * 1024 * 1024) ||
            scope.Sum(c => (long)(c.Bytes?.Length ?? 0)) > 64 * 1024 * 1024)
            throw new InvalidDataException("Affected scope is ambiguous or exceeds the candidate limits.");
        return scope.Select(c => new ExpectedComponent(c.Key, c.Bytes is null ? null : Convert.ToHexString(SHA256.HashData(c.Bytes))))
            .OrderBy(c => c.Key, StringComparer.Ordinal).ToArray();
    }

    // Called only after the use case has reviewed its scope and prepared its output.
    internal void CommitProtected(Guid operationId, IProtectedTarget adapter, IReadOnlyList<ExpectedComponent> reviewed,
        IReadOnlyList<ExpectedComponent> expected, CancellationToken cancellation)
    {
        using var coordination = new Mutex(false, @"Global\SixEdit.ProtectedEffects.v1");
        bool owns;
        try { owns = coordination.WaitOne(0); }
        catch (AbandonedMutexException) { owns = true; }
        if (!owns) throw new IOException("Another 6edit operation is using a target. Review its result and try again.");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (PendingOperations().Count != 0)
                throw new IOException("Review the unresolved operation before starting another protected effect in this store.");
            string operation = At(Path.Combine("operations", operationId.ToString("N")));
            RejectLinks(operation);
            Directory.CreateDirectory(operation);
            if (File.Exists(Path.Combine(operation, "commit-intent.json"))) throw new IOException("Operation already has a recorded intent. Review its evidence.");
            var before = adapter.ReadScope();
            var observed = Describe(before);
            if (!observed.SequenceEqual(reviewed) ||
                !observed.Select(c => c.Key).SequenceEqual(expected.Select(c => c.Key), StringComparer.Ordinal))
                throw new IOException("The reviewed target or affected scope changed.");
            string backup = PreserveScope(operationId, operationId, adapter.Identity, before, observed, cancellation);
            if (!Describe(adapter.ReadScope()).SequenceEqual(observed)) throw new IOException("Target changed after protection. No commit was started.");
            cancellation.ThrowIfCancellationRequested();
            PublishJson(Path.Combine(operation, "commit-intent.json"),
                new CommitIntent(1, id, operationId, adapter.Identity, Path.GetRelativePath(root, backup), reviewed, expected), null);
            try
            {
                adapter.ApplyPrepared();
                if (!Describe(adapter.ReadScope()).SequenceEqual(expected)) throw new IOException("Target readback differs from the prepared output.");
                PublishJson(Path.Combine(operation, "effect-verified.json"), new VerifiedEffect(1, id, operationId, true), null);
            }
            catch (Exception ex)
            {
                throw new IOException("The operation needs review. Its effect is uncertain. The verified protection and intent have been retained.", ex);
            }
        }
        finally { coordination.ReleaseMutex(); }
    }

    private sealed record Reconciliation(int SchemaVersion, Guid StoreId, Guid OperationId, string Outcome, string Protection);

    private string PreserveScope(Guid operation, Guid backupId, string identity, IReadOnlyList<TargetComponent> scope,
        IReadOnlyList<ExpectedComponent> hashes, CancellationToken cancellation)
    {
        string backup = At(Path.Combine("backups", backupId.ToString("N")));
        RejectLinks(backup);
        Directory.CreateDirectory(backup);
        var entries = new List<ProtectionFile>();
        var expected = hashes.ToDictionary(c => c.Key, c => c.Sha256, StringComparer.Ordinal);
        for (int i = 0; i < scope.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var component = scope[i];
            var digest = expected[component.Key];
            string? file = null;
            if (component.Bytes is not null)
            {
                file = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".bin";
                WriteVerified(Path.Combine(backup, file), component.Bytes, digest!);
            }
            entries.Add(new(component.Key, file, digest));
        }
        PublishJson(Path.Combine(backup, "protection.json"), new Protection(1, id, operation, identity, entries.ToArray()), null);
        VerifyProtection(backup, operation, identity, hashes);
        return backup;
    }

    private void VerifyProtection(string backup, Guid operation, string identity, IReadOnlyList<ExpectedComponent> expected)
    {
        var manifest = ReadJson<Protection>(Path.Combine(backup, "protection.json"));
        if (manifest.SchemaVersion != 1 || manifest.StoreId != id || manifest.OperationId != operation ||
            manifest.Identity != identity || manifest.Files.Length > 4096 ||
            !manifest.Files.Select(f => new ExpectedComponent(f.Key, f.Sha256)).OrderBy(f => f.Key, StringComparer.Ordinal).SequenceEqual(expected))
            throw new InvalidDataException("Affected-target protection failed manifest verification.");
        for (int i = 0; i < manifest.Files.Length; i++)
        {
            var entry = manifest.Files[i];
            if (entry.Copy is null && entry.Sha256 is null) continue;
            string name = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".bin";
            if (entry.Copy != name) throw new InvalidDataException("Invalid protection component reference.");
            string file = Path.Combine(backup, name);
            RejectLinks(file);
            if (new FileInfo(file).Length > 16 * 1024 * 1024 || Digest(file) != entry.Sha256)
                throw new InvalidDataException("A protection component failed verification.");
        }
    }

    public IReadOnlyList<PendingOperation> PendingOperations()
    {
        var messages = new List<PendingOperation>();
        if (!Directory.Exists(At("operations"))) return messages;
        foreach (var folder in Directory.EnumerateDirectories(At("operations")))
        {
            RejectLinks(folder);
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) continue;
            string intent = Path.Combine(folder, "commit-intent.json");
            if (!File.Exists(intent)) continue;
            string verified = Path.Combine(folder, "effect-verified.json");
            if (File.Exists(verified))
            {
                var result = ReadJson<VerifiedEffect>(verified);
                if (result.SchemaVersion != 1 || !result.Verified || result.StoreId != id || result.OperationId.ToString("N") != Path.GetFileName(folder))
                    throw new InvalidDataException("Unrecognised operation completion record.");
                continue;
            }
            var record = ReadJson<CommitIntent>(intent);
            if (record.SchemaVersion != 1 || record.StoreId != id || record.OperationId.ToString("N") != Path.GetFileName(folder))
                throw new InvalidDataException("Unrecognised operation review record.");
            string checkedFile = Path.Combine(folder, "reconciled.json");
            if (File.Exists(checkedFile))
            {
                var check = ReadJson<Reconciliation>(checkedFile);
                if (check.OperationId != record.OperationId || check.StoreId != id || check.SchemaVersion != 1 ||
                    check.Outcome is not ("matches-prepared" or "matches-prior")) throw new InvalidDataException("Unrecognised reconciliation record.");
                continue;
            }
            string protection = Path.Combine(Path.GetRelativePath(home, root), record.Backup);
            messages.Add(new(record.OperationId, record.Identity, $"The last recorded phase is commit intent. Protection is retained in {protection}.",
                File.Exists(Path.Combine(folder, "replacement.json")), File.Exists(Path.Combine(folder, "edit.json")), File.Exists(Path.Combine(folder, "xbox-edit.json")), File.Exists(Path.Combine(folder, "deletion.json"))));
        }
        return messages;
    }

    public string CheckExport(Guid operation, string selectedSource, string selectedProfile, string explicitlySelectedFile)
    {
        var context = ReadJson<ExportContext>(At(Path.Combine("operations", operation.ToString("N"), "context.json")));
        if (context.SchemaVersion != 1 || context.StoreId != id || context.OperationId != operation ||
            !string.Equals(context.Source, LongName(selectedSource), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(context.Profile, LongName(selectedProfile), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the source folder and profile recorded for this operation.");
        var output = CheckDestination(selectedSource, explicitlySelectedFile);
        var target = new ExportTarget(output, "", () => CheckDestination(selectedSource, explicitlySelectedFile));
        return Reconcile(operation, target);
    }

    internal string Reconcile(Guid operationId, IProtectedTarget freshlySelected)
    {
        string folder = At(Path.Combine("operations", operationId.ToString("N")));
        var record = ReadJson<CommitIntent>(Path.Combine(folder, "commit-intent.json"));
        if (record.StoreId != id || record.OperationId != operationId || record.SchemaVersion != 1 ||
            !string.Equals(record.Identity, freshlySelected.Identity, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The freshly selected target does not match this operation.");
        using var coordination = new Mutex(false, @"Global\SixEdit.ProtectedEffects.v1");
        bool owns;
        try { owns = coordination.WaitOne(0); }
        catch (AbandonedMutexException) { owns = true; }
        if (!owns) throw new IOException("A protected operation is in progress.");
        try
        {
            VerifyProtection(At(Path.Combine("backups", operationId.ToString("N"))), operationId, record.Identity, record.Before);
            var before = freshlySelected.ReadScope();
            var hashes = Describe(before);
            string backup = PreserveScope(operationId, Guid.NewGuid(), freshlySelected.Identity, before, hashes, default);
            if (!Describe(freshlySelected.ReadScope()).SequenceEqual(hashes)) throw new IOException("The target changed during review.");
            string outcome = hashes.SequenceEqual(record.After) ? "matches-prepared" :
                hashes.SequenceEqual(record.Before) ? "matches-prior" : "divergent";
            var result = new Reconciliation(1, id, operationId, outcome, Path.GetRelativePath(root, backup));
            if (outcome == "divergent")
            {
                PublishJson(Path.Combine(folder, "review-" + Guid.NewGuid().ToString("N") + ".json"), result, null);
                return "The current bytes differ from both recorded states. Current-state protection and unresolved evidence were retained.";
            }
            PublishJson(Path.Combine(folder, "reconciled.json"), result, null);
            return outcome == "matches-prepared" ? "The current bytes match the prepared output. Current-state protection was retained." :
                "The current bytes match the prior state. Current-state protection was retained.";
        }
        finally { coordination.ReleaseMutex(); }
    }
}
