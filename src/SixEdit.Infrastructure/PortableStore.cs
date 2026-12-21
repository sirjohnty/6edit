using System.Text.Json;
using Microsoft.Data.Sqlite;
using SixEdit.Application;

namespace SixEdit.Infrastructure;

public sealed partial class PortableStore : IDisposable, IPreferencesStore
{
    private const int Limit = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 32, WriteIndented = true,
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };
    private static readonly string[] Areas = ["originals", "backups", "operations", "staging", "cache", "logs"];
    private readonly FileStream ownership;
    private readonly string root;
    private readonly string home;
    private readonly Guid id;
    private bool recoveredSettings;
    public Preferences Settings { get; private set; }
    public string? Notice { get; private set; }
    public string DataFolder => root;
    public string HomeFolder => home;
    private sealed record Marker(int SchemaVersion, Guid StoreId, bool Complete);

    public static PortableStore Open(string executableFolder, bool compact = false)
    {
        string home = Path.GetFullPath(executableFolder);
        var data = Path.Combine(home, "data");
        if (compact)
        {
            string previous = Path.Combine(home, "6edit-data");
            if (HasStore(previous))
            {
                if (HasStore(data)) throw new InvalidDataException("Both data folders contain a store. Their records have been retained.");
                data = previous;
            }
        }
        // A directly copied upgrade can still open its original store. The batch
        // migrates that store under data/Store while holding ownership locks.
        bool legacy = File.Exists(Path.Combine(data, "store.json")) ||
            File.Exists(Path.Combine(data, "initialising.json")) || File.Exists(Path.Combine(data, "catalogue.sqlite"));
        if (compact && !legacy) data = Path.Combine(data, "Store");
        var drive = new DriveInfo(Path.GetPathRoot(data)!);
        if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This candidate requires a writable local fixed NTFS drive for its portable folder.");
        RejectLinks(data);
        Directory.CreateDirectory(data);
        string lockPath = Path.Combine(data, "store.lock");
        RejectLinks(lockPath);
        var ownership = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var store = new PortableStore(home, data, ownership);
            store.LoadIni();
            return store;
        }
        catch { ownership.Dispose(); throw; }

        static bool HasStore(string folder) => new[] { folder, Path.Combine(folder, "Store") }.Any(p =>
            File.Exists(Path.Combine(p, "store.json")) || File.Exists(Path.Combine(p, "initialising.json")) ||
            File.Exists(Path.Combine(p, "catalogue.sqlite")));
    }

    private PortableStore(string executableFolder, string data, FileStream owner)
    {
        home = executableFolder;
        root = data;
        ownership = owner;
        foreach (var name in Areas.Concat(["store.json", "settings.json", "settings.previous.json", "catalogue.sqlite",
                     "catalogue.sqlite-journal", "catalogue.sqlite-wal", "catalogue.sqlite-shm"])) RejectLinks(At(name));
        string markerPath = At("store.json");
        if (!File.Exists(markerPath))
        {
            id = BeginOrResume();
            Bootstrap();
            Settings = ReadSettings("settings.json");
        }
        else
        {
            var marker = ReadJson<Marker>(markerPath);
            if (marker is not { SchemaVersion: 1, Complete: true } || marker.StoreId == Guid.Empty)
                throw new InvalidDataException("Unsupported portable store version or incomplete identity.");
            id = marker.StoreId;
            using var db = OpenDatabase(false);
            if (Scalar(db, "SELECT store_id FROM schema_meta WHERE version=1") != id.ToString("D"))
                throw new InvalidDataException("The catalogue version or store identity does not match.");
            try { Settings = ReadSettings("settings.json"); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or FileNotFoundException)
            {
                Settings = ReadSettings("settings.previous.json");
                recoveredSettings = true;
                Notice = "The previous settings were recovered. The incomplete generation has been retained.";
            }
            EnsureCatalogueVersion(db, false);
            RetireInitialisation();
        }
    }

    public void Save(Preferences value)
    {
        Validate(value);
        if (value == Settings && !recoveredSettings && !recoveredIni) return;
        string current = At("settings.json");
        // Preserve a damaged current generation and the last known valid previous generation.
        string previous = recoveredSettings ? At("settings.damaged-" + Guid.NewGuid().ToString("N") + ".json") : At("settings.previous.json");
        SaveIni(value);
        PublishJson(current, value, File.Exists(current) ? previous : null);
        Settings = value;
        recoveredSettings = false;
    }

    private string At(string name) => Path.Combine(root, name);
    private Preferences ReadSettings(string name)
    {
        var value = ReadJson<Preferences>(At(name));
        Validate(value);
        return value;
    }
    private void Validate(Preferences value)
    {
        GameLaunch.Validate(value.GameVersions);
        if (value.LastLauncherId == Guid.Empty) throw new InvalidDataException("Invalid last launcher identity.");
        if (value.DiscordApplicationId is null || value.DiscordApplicationId.Length > 0 && !DiscordPresence.ValidApplicationId(value.DiscordApplicationId))
            throw new InvalidDataException("DiscordApplicationId must be a numeric Discord application ID.");
        if (value.SchemaVersion != 1 || value.StoreId != id || value.Theme is not ("system" or "light" or "dark") ||
            value.WindowBounds is { Width: < 1 or > 65535 } or { Height: < 1 or > 65535 } ||
            new[] {value.LastPcPickerFolder, value.LastExportFolder}.Any(p => p is not null &&
                (p.Length > 32767 || !Path.IsPathFullyQualified(p) || p.IndexOf('\0') >= 0)))
            throw new InvalidDataException("The preferences contain an unsupported version, identity or value.");
    }

    private static int JsonLimit(string path) => Path.GetFileName(path) is "input.json" or "protection.json" or "commit-intent.json" ? 8 * Limit : Limit;

    private static T ReadJson<T>(string path, int? sizeLimit = null)
    {
        RejectLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > (sizeLimit ?? JsonLimit(path))) throw new InvalidDataException("Invalid JSON record size.");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("Empty JSON record.");
    }

    private static void PublishJson<T>(string path, T value, string? previous)
    {
        RejectLinks(path);
        if (previous is not null) RejectLinks(previous);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > JsonLimit(path)) throw new InvalidDataException("The record exceeds its size limit.");
        string candidate = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        _ = ReadJson<T>(candidate, JsonLimit(path));
        if (!File.ReadAllBytes(candidate).AsSpan().SequenceEqual(bytes)) throw new IOException("Failed to verify the published record.");
        if (previous is null) File.Move(candidate, path);
        else File.Replace(candidate, path, previous);
    }

    private SqliteConnection OpenDatabase(bool create, string? databasePath = null)
    {
        string database = databasePath ?? At("catalogue.sqlite");
        foreach (string path in new[] { database, database + "-journal", database + "-wal", database + "-shm" })
        {
            RejectLinks(path);
            if (!File.Exists(path)) continue;
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            RequireOrdinaryFile(path, handle);
        }
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Pooling = false, DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            connection.Open();
            if (!create && (Scalar(connection, "PRAGMA user_version") is not ("1" or "2") ||
                Scalar(connection, "SELECT store_id FROM schema_meta WHERE version=1") != id.ToString("D")))
                throw new InvalidDataException("The catalogue version or store identity does not match.");
            if (Scalar(connection, "PRAGMA journal_mode=DELETE") != "delete") throw new IOException("DELETE journal mode unavailable.");
            Scalar(connection, "PRAGMA synchronous=EXTRA");
            Scalar(connection, "PRAGMA foreign_keys=ON");
            if (Scalar(connection, "PRAGMA synchronous") != "3" || Scalar(connection, "PRAGMA foreign_keys") != "1")
                throw new IOException("The catalogue protection settings failed readback.");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static string? Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    internal static void RejectLinks(string path)
    {
        for (string? entry = Path.GetFullPath(path); entry is not null; entry = Path.GetDirectoryName(entry))
        {
            try
            {
                if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("A portable-store path contains a link or reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
    public void Dispose() => ownership.Dispose();
}
