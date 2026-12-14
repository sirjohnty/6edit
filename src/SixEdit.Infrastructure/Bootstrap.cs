using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore
{
    private sealed record Initialisation(int SchemaVersion, Guid StoreId);
    private sealed record PreparedStore(int SchemaVersion, Guid StoreId, Guid StageId, string SettingsHash, string CatalogueHash);

    private Guid BeginOrResume()
    {
        string intent = At("initialising.json");
        if (File.Exists(intent))
        {
            var record = ReadJson<Initialisation>(intent);
            if (record.SchemaVersion != 1 || record.StoreId == Guid.Empty || File.Exists(At("initialisation-complete.json")))
                throw new InvalidDataException("Invalid or previously completed store initialisation. Existing data has been retained.");
            return record.StoreId;
        }
        if (Directory.EnumerateFileSystemEntries(root).Any(p => Path.GetFileName(p) != "store.lock" && !IsApplicationDirectory(p)))
            throw new InvalidDataException("The portable store is incomplete. Its surviving files have been retained.");
        var newId = Guid.NewGuid();
        PublishJson(intent, new Initialisation(1, newId), null);
        return newId;
    }

    private void Bootstrap()
    {
        string ready = At("prepared-store.json");
        bool prepared = File.Exists(ready);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            string name = Path.GetFileName(entry);
            RejectLinks(entry);
            if (IsApplicationDirectory(entry)) continue;
            if (name is "store.lock" or "initialising.json" or "prepared-store.json") continue;
            if (name.StartsWith("initial-stage-", StringComparison.Ordinal) && Guid.TryParseExact(name[14..], "N", out _) && Directory.Exists(entry)) continue;
            if (prepared && (name is "settings.json" or "catalogue.sqlite" || Areas.Contains(name) && Directory.Exists(entry) && !Directory.EnumerateFileSystemEntries(entry).Any())) continue;
            throw new InvalidDataException("Unexpected surviving files during store initialisation. They have been retained.");
        }
        PreparedStore recipe;
        if (prepared)
        {
            recipe = ReadJson<PreparedStore>(ready);
            if (recipe.SchemaVersion != 1 || recipe.StoreId != id || recipe.StageId == Guid.Empty)
                throw new InvalidDataException("The prepared store identity does not match.");
        }
        else
        {
            var stageId = Guid.NewGuid();
            string stage = Directory.CreateDirectory(At("initial-stage-" + stageId.ToString("N"))).FullName;
            string settings = Path.Combine(stage, "settings.json");
            string database = Path.Combine(stage, "catalogue.sqlite");
            PublishJson(settings, new Preferences(1, id, "system"), null);
            using (var db = OpenDatabase(true, database))
            {
                using var command = db.CreateCommand();
                command.CommandText = """
                    CREATE TABLE schema_meta (store_id TEXT PRIMARY KEY, version INTEGER NOT NULL CHECK(version=1), generation INTEGER NOT NULL);
                    INSERT INTO schema_meta VALUES ($id, 1, 1);
                    PRAGMA user_version=1;
                    """;
                command.Parameters.AddWithValue("$id", id.ToString("D"));
                command.ExecuteNonQuery();
                EnsureCatalogueVersion(db, true);
            }
            recipe = new(1, id, stageId, Digest(settings), Digest(database));
            PublishJson(ready, recipe, null);
        }
        string preparedDir = At("initial-stage-" + recipe.StageId.ToString("N"));
        CompleteFile("settings.json", recipe.SettingsHash);
        CompleteFile("catalogue.sqlite", recipe.CatalogueHash);
        _ = ReadSettings("settings.json");
        using (var db = OpenDatabase(false))
            if (Scalar(db, "PRAGMA quick_check") != "ok" || Scalar(db, "PRAGMA user_version") != "2" ||
                Scalar(db, "SELECT store_id FROM schema_meta") != id.ToString("D")) throw new InvalidDataException("Prepared catalogue failed verification.");
        PublishJson(At("store.json"), new Marker(1, id, true), null);
        RetireInitialisation();

        void CompleteFile(string name, string expected)
        {
            string final = At(name);
            string staged = Path.Combine(preparedDir, name);
            RejectLinks(staged);
            if (!File.Exists(final))
            {
                if (Digest(staged) != expected) throw new InvalidDataException("Prepared bootstrap bytes differ from their recorded digest.");
                File.Move(staged, final);
            }
            if (Digest(final) != expected) throw new InvalidDataException("Existing bootstrap bytes differ from the prepared generation.");
        }
    }

    private static bool IsApplicationDirectory(string path) =>
        Path.GetFileName(path) == "Application" && Directory.Exists(path) &&
        File.Exists(Path.Combine(path, "SixEdit.Desktop.dll"));

    private void RetireInitialisation()
    {
        string intent = At("initialising.json");
        if (!File.Exists(intent)) return;
        var record = ReadJson<Initialisation>(intent);
        if (record.SchemaVersion != 1 || record.StoreId != id) throw new InvalidDataException("The bootstrap marker and store identity differ.");
        File.Move(intent, At("initialisation-complete.json"));
        if (File.Exists(At("prepared-store.json")))
        {
            var prepared = ReadJson<PreparedStore>(At("prepared-store.json"));
            if (prepared.StoreId != id || prepared.StageId == Guid.Empty) return;
            string stage = At("initial-stage-" + prepared.StageId.ToString("N"));
            RejectLinks(stage);
            if (Directory.Exists(stage) && !Directory.EnumerateFileSystemEntries(stage).Any())
                Directory.Delete(stage);
        }
    }
}
