using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Adapters.Pc;
using SixEdit.Application;
using SixEdit.Core;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class ExportTests
{
    private DirectoryInfo temp = null!;
    private string app = null!;
    private PcSourceReader reader = null!;
    private PortableStore store = null!;
    private SaveSession session = null!;
    private OriginalExport export = null!;
    [TestInitialize]
    public void Start()
    {
        temp = Directory.CreateTempSubdirectory("SixEdit-export-");
        app = Directory.CreateDirectory(Path.Combine(temp.FullName, "app")).FullName;
        reader = new(Path.Combine(app, "Data"));
        store = PortableStore.Open(app);
        session = new(reader);
        export = new(reader, store);
    }

    [TestCleanup]
    public void End()
    {
        store.Dispose();
        if (temp.FullName == Path.GetFullPath(temp.FullName) && temp.Name.StartsWith("SixEdit-export-", StringComparison.Ordinal) &&
            string.Equals(temp.Parent?.FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            temp.Delete(true);
    }

    private async Task Select(string path) => Assert.IsTrue(await session.ChangeSourceAsync(path, _ => throw new AssertFailedException("Unexpected profile choice."), default));
    private string Local(string name) => Path.Combine(temp.FullName, name);

    [TestMethod]
    public async Task VerifiedExportRetainsAllFourOriginalsAndReplacesChosenOrdinaryFile()
    {
        var source = Local("source");
        var revision = FoundationTests.Example(source);
        await Select(source);
        var output = Local("example.dat");
        File.WriteAllText(output, "previous export");
        await export.RunAsync(session, session.Current!.Slots[1], output, default);
        CollectionAssert.AreEqual(new byte[]{65,83,65,86,2,0,0,0,42}, File.ReadAllBytes(output));
        string captured = Directory.GetDirectories(Path.Combine(app, "Data", "originals")).Single();
        foreach (var name in new[] {"0","1","blobs","manifest"})
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(revision, name)), File.ReadAllBytes(Path.Combine(captured, name)));
        var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(captured, "input.json")));
        Assert.AreEqual(4, manifest.RootElement.GetProperty("files").GetArrayLength());
        Assert.AreEqual(1, manifest.RootElement.GetProperty("position").GetInt32());
        using var db = OpenCatalogue();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT count(*) FROM dataset_files";
        Assert.AreEqual(4L, command.ExecuteScalar());
        Assert.AreEqual(1, Directory.GetFiles(Path.Combine(app, "Data", "operations"), "complete.json", SearchOption.AllDirectories).Length);
    }

    private SqliteConnection OpenCatalogue()
    {
        var db = new SqliteConnection($"Data Source={Path.Combine(app,"Data","catalogue.sqlite")};Pooling=False");
        db.Open();
        return db;
    }

    [TestMethod]
    public async Task ExistingNamedStreamIsPreserved()
    {
        var source = Local("source");
        FoundationTests.Example(source);
        await Select(source);
        string file = Local("notes.dat");
        File.WriteAllText(file, "keep these bytes");
        File.WriteAllText(file + ":fixture", "keep this stream");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => export.RunAsync(session, session.Current!.Slots[1], file, default));
        Assert.AreEqual("keep these bytes", File.ReadAllText(file));
        Assert.AreEqual("keep this stream", File.ReadAllText(file + ":fixture"));
    }

    [TestMethod]
    public async Task ChangedBytesStopExportBeforePublication()
    {
        var source = Local("source");
        var revision = FoundationTests.Example(source);
        await Select(source);
        string input = Path.Combine(revision, "0");
        var bytes = File.ReadAllBytes(input);
        bytes[^1] = 99;
        File.WriteAllBytes(input, bytes);
        string output = Local("result.dat");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => export.RunAsync(session, session.Current!.Slots[1], output, default));
        Assert.IsFalse(File.Exists(output));
        Assert.AreEqual(0, Directory.GetDirectories(Path.Combine(app, "Data", "originals")).Length);
    }

    [TestMethod]
    public async Task DestinationOutsideSourceAndStoreRequired()
    {
        var source = Local("source");
        var revision = FoundationTests.Example(source);
        await Select(source);
        foreach (string output in new[] {Path.Combine(revision,"out.dat"), Path.Combine(app,"Data","out.dat")})
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => export.RunAsync(session, session.Current!.Slots[1], output, default));
            Assert.IsFalse(File.Exists(output));
        }
    }

    [TestMethod]
    public void UpgradeV1ProtectsAndVerifiesCatalogue()
    {
        store.Dispose();
        using (var db = OpenCatalogue())
        using (var command = db.CreateCommand())
        {
            command.CommandText = "DROP TABLE dataset_files; DROP TABLE datasets; DROP TABLE schema_migrations; PRAGMA user_version=1;";
            command.ExecuteNonQuery();
        }
        store = PortableStore.Open(app);
        var backup = Directory.GetDirectories(Path.Combine(app, "Data", "backups")).Single();
        Assert.IsTrue(File.Exists(Path.Combine(backup, "migration.json")));
        using var old = new SqliteConnection($"Data Source={Path.Combine(backup,"catalogue.sqlite")};Mode=ReadOnly;Pooling=False");
        old.Open();
        using var version = old.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.AreEqual(1L,version.ExecuteScalar());
        using var db2 = OpenCatalogue();
        using var check = db2.CreateCommand();
        check.CommandText = "SELECT count(*) FROM schema_migrations WHERE from_version=1 AND to_version=2";
        Assert.AreEqual(1L,check.ExecuteScalar());
    }

    [TestMethod, TestCategory("ExplicitExample")]
    public async Task ExplicitTwoSlotExampleIsReadOnly()
    {
        string? source = Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_FOLDER");
        if (string.IsNullOrWhiteSpace(source)) Assert.Inconclusive("Requires an explicitly authorised two-slot example folder.");
        // The independently inspected reference shape has exactly sixteen files, all in four v-folders.
        static Dictionary<string,string> Snapshot(string folder)
        {
            var dirs = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
            return Directory.EnumerateFiles(folder, "*", dirs).Take(17).ToDictionary(p => p, p =>
            {
                using var file = File.OpenRead(p);
                Assert.IsTrue(file.Length <= 16 * 1024 * 1024);
                return Convert.ToHexString(SHA256.HashData(file));
            });
        }
        var before = Snapshot(source);
        Assert.AreEqual(16, before.Count);
        await Select(source);
        var rows = session.Current!.Slots;
        CollectionAssert.AreEqual(new[] { "Autosave", "01" }, rows.Where(s => s.State == SlotState.Present).Select(s => s.Label).ToArray());
        Assert.AreEqual(14, rows.Count(s => s.State == SlotState.Empty));
        foreach (var slot in rows.Where(s => s.State == SlotState.Present))
        {
            string path = Local(slot.Label + ".dat");
            await export.RunAsync(session, slot, path, default);
            var key = slot.Position == 0 ? "SARC0015~" : "SARC0000~";
            string expected = before.Single(pair => pair.Key.Contains(Path.DirectorySeparatorChar + key, StringComparison.Ordinal) && Path.GetFileName(pair.Key) == "0").Value;
            using var result = File.OpenRead(path);
            Assert.AreEqual(expected, Convert.ToHexString(SHA256.HashData(result)));
            if (Environment.GetEnvironmentVariable("SIXEDIT_EXAMPLE_DETAILS") is { Length: > 0 } observations)
            {
                using var evidence = JsonDocument.Parse(File.ReadAllBytes(observations));
                var row = evidence.RootElement.GetProperty(slot.Label);
                Assert.AreEqual(expected, row.GetProperty("sha256").GetString());
                var details = reader.ReadDetails(slot, default);
                Assert.AreEqual(row.GetProperty("balance").GetInt64(), details.CheckingBalance);
                Assert.AreEqual(row.GetProperty("playtimeMs").GetInt64(), details.PlaytimeMilliseconds);
                Assert.AreEqual(row.GetProperty("jasonScore").GetDouble(), details.Jason?.Score);
                Assert.AreEqual(row.GetProperty("luciaScore").GetDouble(), details.Lucia?.Score);
                Assert.AreEqual(row.GetProperty("jason").GetString(), details.Jason?.Label);
                Assert.AreEqual(row.GetProperty("lucia").GetString(), details.Lucia?.Label);
                Assert.AreEqual(row.GetProperty("relationship").GetString(), details.RelationshipStatus);
            }
        }
        var after = Snapshot(source);
        CollectionAssert.AreEquivalent(before.ToArray(), after.ToArray());
    }
}
