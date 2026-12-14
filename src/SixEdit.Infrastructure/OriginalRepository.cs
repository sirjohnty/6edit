using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Microsoft.Data.Sqlite;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : IOriginalRepository
{
    private static readonly string[] ComponentNames = ["0", "1", "blobs", "manifest"];
    private static readonly string[] Roles = ["original-data", "companion-header", "blob-count", "container-manifest"];

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void WriteVerified(string file, byte[] contents, string expected)
    {
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(contents);
            stream.Flush(true);
        }
        if (Digest(file) != expected) throw new IOException("Written bytes failed readback.");
    }

    private sealed record ManifestFile(string OriginalName, string Role, long Bytes, string Sha256);
    private sealed record InputManifest(int SchemaVersion, Guid DatasetId, Guid StoreId, string Profile, string Container,
        string Revision, int Position, string Reader, string Fingerprint, ManifestFile[] Files);
    private sealed record OperationNote(int SchemaVersion, Guid StoreId, Guid OperationId, string Phase, Guid DatasetId);
    private sealed record ExportContext(int SchemaVersion, Guid StoreId, Guid OperationId, string Source, string Profile);

    public void Export(string selectedRoot, string profile, CapturedSlot capture, string destination, CancellationToken cancellation)
    {
        if (capture.Components.Count != 4 || !capture.Components.Select(c => c.Name).SequenceEqual(ComponentNames) ||
            capture.Components.Any(c => c.Bytes.Length is 0 or > 16 * 1024 * 1024))
            throw new InvalidDataException("The captured dataset is incomplete or outside its bounds.");
        var output = CheckDestination(selectedRoot, destination);
        cancellation.ThrowIfCancellationRequested();

        Guid operationId = Guid.NewGuid();
        var temporary = Path.Combine(Path.GetDirectoryName(output)!, ".6edit-" + operationId.ToString("N") + ".tmp");
        var target = new ExportTarget(output, temporary, () => CheckDestination(selectedRoot, destination));
        var reviewed = Describe(target.ReadScope());
        target.Replacing = reviewed[0].Sha256 is not null;
        Guid datasetId = Guid.NewGuid();
        string operation = At(Path.Combine("operations", operationId.ToString("N")));
        string staging = At(Path.Combine("staging", operationId.ToString("N")));
        string published = At(Path.Combine("originals", datasetId.ToString("N")));
        foreach (var path in new[] { operation, staging, published }) RejectLinks(path);
        Directory.CreateDirectory(operation);
        Directory.CreateDirectory(staging);
        PublishJson(Path.Combine(operation, "context.json"), new ExportContext(1, id, operationId, LongName(selectedRoot), LongName(profile)), null);
        PublishJson(Path.Combine(operation, "intent.json"), new OperationNote(1, id, operationId, "preserve-originals", datasetId), null);
        var entries = new List<ManifestFile>();
        for (int i = 0; i < capture.Components.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var component = capture.Components[i];
            WriteVerified(Path.Combine(staging, component.Name), component.Bytes, component.Sha256);
            entries.Add(new(component.Name, Roles[i], component.Bytes.LongLength, component.Sha256));
        }
        var manifest = new InputManifest(1, datasetId, id, profile, capture.Container, capture.Revision, capture.Position,
            "cnf-observed-layout/1", capture.Fingerprint, entries.ToArray());
        PublishJson(Path.Combine(staging, "input.json"), manifest, null);
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(published)!);
        Directory.Move(staging, published);
        using (var db = OpenDatabase(false))
        using (var transaction = db.BeginTransaction())
        {
            using var insert = db.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO datasets(id,manifest,sha256,fingerprint) VALUES($id,$path,$sha,$fp)";
            insert.Parameters.AddWithValue("$id", datasetId.ToString("N"));
            insert.Parameters.AddWithValue("$path", Path.GetRelativePath(root, Path.Combine(published, "input.json")));
            insert.Parameters.AddWithValue("$sha", Digest(Path.Combine(published, "input.json")));
            insert.Parameters.AddWithValue("$fp", capture.Fingerprint);
            insert.ExecuteNonQuery();
            foreach (var file in entries)
            {
                using var row = db.CreateCommand();
                row.Transaction = transaction;
                row.CommandText = "INSERT INTO dataset_files(dataset,name,role,bytes,sha256) VALUES($id,$name,$role,$bytes,$hash)";
                row.Parameters.AddWithValue("$id", datasetId.ToString("N"));
                row.Parameters.AddWithValue("$name", file.OriginalName);
                row.Parameters.AddWithValue("$role", file.Role);
                row.Parameters.AddWithValue("$bytes", file.Bytes);
                row.Parameters.AddWithValue("$hash", file.Sha256);
                row.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        cancellation.ThrowIfCancellationRequested();
        string original = Path.Combine(published, "0");
        using var preservedStream = File.OpenRead(original);
        if (preservedStream.Length != entries[0].Bytes) throw new IOException("The preserved original changed before export.");
        byte[] preserved = new byte[preservedStream.Length];
        preservedStream.ReadExactly(preserved);
        WriteVerified(temporary, preserved, entries[0].Sha256);
        if (!string.Equals(output, CheckDestination(selectedRoot, destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The export destination changed.");
        cancellation.ThrowIfCancellationRequested();
        CommitProtected(operationId, target, reviewed, [new("file", entries[0].Sha256)], cancellation);
        PublishJson(Path.Combine(operation, "complete.json"), new OperationNote(1, id, operationId, "verified-data-only-export", datasetId), null);
    }

    private sealed class ExportTarget(string output, string temporary, Func<string> resolve) : IProtectedTarget
    {
        public bool Replacing { get; set; }
        public string Identity => output;
        public IReadOnlyList<TargetComponent> ReadScope()
        {
            if (!string.Equals(resolve(), output, StringComparison.OrdinalIgnoreCase)) throw new IOException("The destination moved.");
            try
            {
                using var file = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.Read);
                RequireOrdinaryFile(output, file.SafeFileHandle);
                if (file.Length > 16 * 1024 * 1024) throw new InvalidDataException("Choose a new file. The existing file exceeds the protected overwrite limit.");
                byte[] bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                return [new("file", bytes)];
            }
            catch (FileNotFoundException) { return [new("file", null)]; }
        }
        public void ApplyPrepared()
        {
            if (Replacing) File.Replace(temporary, output, null);
            else File.Move(temporary, output);
        }
    }

    private string CheckDestination(string source, string destination)
    {
        if (!Path.IsPathFullyQualified(destination) || destination.StartsWith(@"\\", StringComparison.Ordinal) ||
            destination.Skip(2).Contains(':')) throw new InvalidDataException("Choose a local file on NTFS.");
        string path = Path.GetFullPath(destination);
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Choose a file.");
        string name = Path.GetFileName(path);
        if (!name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Split('.')[0].ToUpperInvariant() is
                "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$" ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(COM|LPT)[1-9¹²³](\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Choose an ordinary .dat file for original story data.");
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") throw new InvalidDataException("This export requires local fixed NTFS storage.");
        RejectLinks(path);
        directory = LongName(directory);
        path = File.Exists(path) ? LongName(path) : Path.Combine(directory, name);
        if (!path.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Choose an ordinary .dat file.");
        string sourceRoot = LongName(source);
        string managedRoot = LongName(root);
        for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
        {
            if (parent.FullName.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase) ||
                parent.FullName.Equals(managedRoot, StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(parent.FullName, "6edit.exe")) || File.Exists(Path.Combine(parent.FullName, "store.json")) ||
                File.Exists(Path.Combine(parent.FullName, "6edit_Documentation.docx")))
                throw new InvalidDataException("Choose an export location outside the selected source and protected project or application folders.");
        }
        return path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare sharing, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder buffer, uint capacity, uint flags);

    private static string LongName(string path)
    {
        using var handle = CreateFile(Path.GetFullPath(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS permits directory handles */, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("Cannot inspect the selected path.", new Win32Exception(Marshal.GetLastWin32Error()));
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity) throw new IOException("Cannot resolve the export path.", new Win32Exception(Marshal.GetLastWin32Error()));
        var result = buffer.ToString();
        if (!result.StartsWith(@"\\?\", StringComparison.Ordinal) || result.Length < 7 || result[5] != ':')
            throw new InvalidDataException("The selected path is outside a local drive.");
        return Path.TrimEndingDirectorySeparator(result[4..]);
    }
}
