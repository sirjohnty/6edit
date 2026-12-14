using Microsoft.Data.Sqlite;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore
{
    private const string DatasetSchema = """
        CREATE TABLE datasets (
            id TEXT PRIMARY KEY, manifest TEXT NOT NULL UNIQUE,
            sha256 TEXT NOT NULL, fingerprint TEXT NOT NULL
        );
        CREATE TABLE dataset_files (
            dataset TEXT NOT NULL REFERENCES datasets(id), name TEXT NOT NULL,
            role TEXT NOT NULL, bytes INTEGER NOT NULL CHECK(bytes>0), sha256 TEXT NOT NULL,
            PRIMARY KEY(dataset,name)
        );
        CREATE TABLE schema_migrations (
            id TEXT PRIMARY KEY, from_version INTEGER NOT NULL, to_version INTEGER NOT NULL,
            backup TEXT NOT NULL
        );
        PRAGMA user_version=2;
        """;

    private void EnsureCatalogueVersion(SqliteConnection db, bool newStore)
    {
        var version = Scalar(db, "PRAGMA user_version");
        if (version == "2") return;
        if (version != "1") throw new InvalidDataException("Unsupported catalogue schema.");
        string? backup = null;
        string? migration = null;
        if (!newStore)
        {
            migration = Guid.NewGuid().ToString("N");
            backup = At(Path.Combine("backups", migration));
            RejectLinks(backup);
            Directory.CreateDirectory(backup);
            // v1 has only schema_meta. This migration changes the catalogue alone.
            string snapshot = Path.Combine(backup, "catalogue.sqlite");
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapshot, Pooling = false }.ToString()))
            {
                target.Open();
                db.BackupDatabase(target);
                if (Scalar(target, "PRAGMA quick_check") != "ok" || Scalar(target, "PRAGMA user_version") != "1" ||
                    Scalar(target, "SELECT store_id FROM schema_meta") != id.ToString("D"))
                    throw new InvalidDataException("Catalogue snapshot verification failed.");
            }
            var files = new Dictionary<string,string> { ["catalogue.sqlite"] = Digest(snapshot) };
            foreach (var name in new[] { "store.json", "settings.json", "settings.previous.json" })
            {
                if (!File.Exists(At(name))) continue;
                using var file = File.OpenRead(At(name));
                if (file.Length > 1024 * 1024) throw new IOException("Migration cannot safely snapshot an oversized preference record.");
                byte[] bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                files[name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                WriteVerified(Path.Combine(backup, name), bytes, files[name]);
            }
            PublishJson(Path.Combine(backup, "migration.json"), new { schemaVersion = 1, storeId = id, from = 1, to = 2, files }, null);
        }
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = DatasetSchema;
        command.ExecuteNonQuery();
        if (migration is not null)
        {
            command.CommandText = "INSERT INTO schema_migrations VALUES($id,1,2,$backup)";
            command.Parameters.AddWithValue("$id", migration);
            command.Parameters.AddWithValue("$backup", Path.GetRelativePath(root, backup!));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        if (Scalar(db, "PRAGMA user_version") != "2") throw new IOException("Catalogue migration readback failed.");
    }
}
