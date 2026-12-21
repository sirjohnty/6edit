using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class IniPreferencesTests
{
    [TestMethod]
    public void LastLauncherPersistsAcrossRestartUnrelatedChangesAndRename()
    {
        var first = new GameLaunchProfile(Guid.NewGuid(), "First", Path.Combine(App, "first.exe"), App);
        var second = new GameLaunchProfile(Guid.NewGuid(), "Second", Path.Combine(App, "second.exe"), App);
        using (var store = PortableStore.Open(App))
        {
            Assert.IsNull(store.Settings.LastLauncherId);
            store.Save(store.Settings with { GameVersions = [first, second], LastLauncherId = second.Id });
            Assert.ThrowsExactly<InvalidDataException>(() => store.Save(store.Settings with { LastLauncherId = Guid.Empty }));
        }
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual(second.Id, store.Settings.LastLauncherId);
            store.Save(store.Settings with { Theme = "dark", GameVersions = [first, second with { Name = "Renamed" }] });
        }
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual("Renamed", store.Settings.GameVersions.Single(profile => profile.Id == store.Settings.LastLauncherId).Name);
            store.Save(store.Settings with { GameVersions = [first], LastLauncherId = null });
        }
        using var reopened = PortableStore.Open(App);
        Assert.IsNull(reopened.Settings.LastLauncherId);
        Assert.AreEqual(first.Id, reopened.Settings.GameVersions.Single().Id);
    }

    private DirectoryInfo temporary = null!;
    private string App => Path.Combine(temporary.FullName, "6edit");
    private string Ini => Path.Combine(App, "6edit.ini");

    [TestMethod]
    public void DiscordPresenceDefaultsOffAndPersistsWithoutAffectingOtherSettings()
    {
        using (var store = PortableStore.Open(App))
        {
            Assert.IsFalse(store.Settings.DiscordRichPresence);
            Assert.AreEqual("1582627952661897349", store.Settings.DiscordApplicationId);
            store.Save(store.Settings with { DiscordRichPresence = true, DiscordApplicationId = "123456789012345678" });
        }
        using (var store = PortableStore.Open(App))
        {
            Assert.IsTrue(store.Settings.DiscordRichPresence);
            Assert.AreEqual("123456789012345678", store.Settings.DiscordApplicationId);
            store.Save(store.Settings with { Theme = "dark", DiscordRichPresence = false });
            Assert.ThrowsExactly<InvalidDataException>(() => store.Save(store.Settings with { DiscordApplicationId = "bad-id" }));
        }
        using var reopened = PortableStore.Open(App);
        Assert.IsFalse(reopened.Settings.DiscordRichPresence);
        Assert.AreEqual("dark", reopened.Settings.Theme);
        Assert.AreEqual("123456789012345678", reopened.Settings.DiscordApplicationId);
    }

    [TestMethod]
    public void MissingOrEmptyDiscordIdUsesTheBundledApplicationWithoutEnablingPresence()
    {
        using (var store = PortableStore.Open(App))
            store.Save(store.Settings with { DiscordApplicationId = "123456789012345678" });
        string ini = File.ReadAllText(Ini);
        foreach (string replacement in new[] { "DiscordApplicationId=", "" })
        {
            File.WriteAllText(Ini, ini.Replace("DiscordApplicationId=123456789012345678", replacement));
            using var store = PortableStore.Open(App);
            Assert.AreEqual("1582627952661897349", store.Settings.DiscordApplicationId);
            Assert.IsFalse(store.Settings.DiscordRichPresence);
        }
    }

    [TestMethod]
    public void GameVersionsPersistThroughConfigurationRemovalAndUnrelatedSettingsChanges()
    {
        var first = new GameLaunchProfile(Guid.NewGuid(), "Larp 1.3.1", Path.Combine(temporary.FullName, "Game files", "launch.cmd"), temporary.FullName, "--profile \"My game\" --value=a=b;c#d", Path.Combine(temporary.FullName, "custom mods"), Path.Combine(temporary.FullName, "runtime"));
        var second = new GameLaunchProfile(Guid.NewGuid(), "Another version", Path.Combine(temporary.FullName, "Other", "game.exe"), temporary.FullName);
        using (var store = PortableStore.Open(App)) store.Save(store.Settings with { GameVersions = [first, second] });
        StringAssert.Contains(File.ReadAllText(Ini), "[Launch]");
        using (var store = PortableStore.Open(App))
        {
            CollectionAssert.AreEqual(new[] { first, second }, store.Settings.GameVersions);
            store.Save(store.Settings with { Theme = "dark" });
        }
        using (var store = PortableStore.Open(App))
        {
            CollectionAssert.AreEqual(new[] { first, second }, store.Settings.GameVersions);
            store.Save(store.Settings with { GameVersions = [first with { Name = "Updated name", Arguments = "--changed" }] });
        }
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual(first.Id, store.Settings.GameVersions.Single().Id);
            Assert.AreEqual("Updated name", store.Settings.GameVersions.Single().Name);
            Assert.AreEqual("--changed", store.Settings.GameVersions.Single().Arguments);
            store.Save(store.Settings with { GameVersions = [] });
        }
        using var reopened = PortableStore.Open(App);
        Assert.AreEqual(0, reopened.Settings.GameVersions.Length);
        Assert.AreEqual("dark", reopened.Settings.Theme);
    }

    [TestMethod]
    public void InvalidGameConfigurationDoesNotReplaceSavedSettingsAndMissingGamesCanStillBeConfigured()
    {
        var game = new GameLaunchProfile(Guid.NewGuid(), "Game", Path.Combine(temporary.FullName, "missing.exe"), temporary.FullName);
        using (var store = PortableStore.Open(App))
        {
            store.Save(store.Settings with { GameVersions = [game] });
            string before = File.ReadAllText(Ini);
            foreach (var invalid in new[] { game with { Name = "" }, game with { Executable = "relative.exe" },
                game with { WorkingDirectory = "relative" }, game with { ModsDirectory = "relative" }, game with { ViseDirectory = "relative" }, game with { Arguments = "line\nbreak" }, game with { Executable = Path.Combine(temporary.FullName, "file.txt") } })
                Assert.ThrowsExactly<InvalidDataException>(() => store.Save(store.Settings with { GameVersions = [invalid] }));
            Assert.ThrowsExactly<InvalidDataException>(() => store.Save(store.Settings with { GameVersions = [game, game with { Id = Guid.NewGuid(), Name = "GAME" }] }));
            Assert.ThrowsExactly<InvalidDataException>(() => store.Save(store.Settings with { GameVersions = [game, game with { Name = "Other" }] }));
            Assert.AreEqual(before, File.ReadAllText(Ini));
        }
        using var reopened = PortableStore.Open(App);
        Assert.AreEqual(game, reopened.Settings.GameVersions.Single());
        Assert.ThrowsExactly<FileNotFoundException>(() => GameLaunch.Prepare(game));
    }

    [TestMethod]
    public void LaunchPreparationPreservesFileWorkingFolderAndArgumentsWithoutRunningAnything()
    {
        string folder = Directory.CreateDirectory(Path.Combine(temporary.FullName, "Game files")).FullName;
        string executable = Path.Combine(folder, "game.exe"); File.WriteAllText(executable, "non-executable test fixture");
        string arguments = "--profile \"My saves\" --windowed";
        var game = new GameLaunchProfile(Guid.NewGuid(), "My version", executable, temporary.FullName, arguments);
        var start = GameLaunch.Prepare(game);
        Assert.AreEqual(executable, start.FileName);
        Assert.AreEqual(temporary.FullName, start.WorkingDirectory);
        Assert.AreEqual(arguments, start.Arguments);
        Assert.IsTrue(start.UseShellExecute);
        Assert.ThrowsExactly<DirectoryNotFoundException>(() => GameLaunch.Prepare(game with { WorkingDirectory = Path.Combine(temporary.FullName, "missing") }));
        foreach (string extension in new[] { ".cmd", ".bat", ".lnk" })
        {
            string path = Path.ChangeExtension(executable, extension); File.WriteAllText(path, "fixture only");
            Assert.AreEqual(path, GameLaunch.Prepare(game with { Executable = path }).FileName);
        }
    }

    [TestMethod]
    public void BrokenLaunchIniRecoversThePreviousVersionConfiguration()
    {
        var game = new GameLaunchProfile(Guid.NewGuid(), "Game", Path.Combine(temporary.FullName, "missing.exe"), temporary.FullName);
        using (var store = PortableStore.Open(App))
        {
            store.Save(store.Settings with { GameVersions = [game] });
            store.Save(store.Settings with { Theme = "dark" });
        }
        string ini = File.ReadAllText(Ini);
        File.WriteAllText(Ini, ini.Replace("Versions=[", "Versions=invalid["));
        using var recovered = PortableStore.Open(App);
        Assert.IsNotNull(recovered.Notice);
        Assert.AreEqual(game, recovered.Settings.GameVersions.Single());
    }

    [TestInitialize]
    public void Start() => temporary = Directory.CreateTempSubdirectory("SixEdit-ini-");

    [TestCleanup]
    public void End()
    {
        if (temporary.Name.StartsWith("SixEdit-ini-", StringComparison.Ordinal) &&
            temporary.Parent?.FullName.TrimEnd('\\') == Path.GetTempPath().TrimEnd('\\'))
            temporary.Delete(true);
    }

    [TestMethod]
    public void FirstLaunchAcceptsApplicationFilesAndKeepsPreferencesBesideTheExecutable()
    {
        string application = Directory.CreateDirectory(Path.Combine(App, "Data", "Application")).FullName;
        File.WriteAllText(Path.Combine(application, "SixEdit.Desktop.dll"), "application fixture");
        using (var store = PortableStore.Open(App))
        {
            Assert.IsTrue(File.Exists(Ini));
            store.Save(store.Settings with { Theme = "dark", LastExportFolder = temporary.FullName,
                WindowBounds = new(-900, 20, 1180, 780, true) });
        }
        string saved = File.ReadAllText(Ini);
        StringAssert.Contains(saved, "Theme=dark");
        File.WriteAllText(Ini, saved.Replace("Theme=dark", "Theme=light") + "\n[User]\nKeep=this value\n");
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual("light", store.Settings.Theme);
            Assert.AreEqual(temporary.FullName, store.Settings.LastExportFolder);
            Assert.AreEqual(new WindowBounds(-900, 20, 1180, 780, true), store.Settings.WindowBounds);
            store.Save(store.Settings with { Theme = "system" });
        }
        StringAssert.Contains(File.ReadAllText(Ini), "Keep=this value");
        Assert.AreEqual("application fixture", File.ReadAllText(Path.Combine(application, "SixEdit.Desktop.dll")));
    }

    [TestMethod]
    public void LegacyPreferencesMigrateAndInvalidIniRecoversWithoutDiscardingIt()
    {
        using (var store = PortableStore.Open(App)) store.Save(store.Settings with { Theme = "dark" });
        File.Delete(Ini);
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual("dark", store.Settings.Theme);
            store.Save(store.Settings with { Theme = "light" });
        }
        File.WriteAllText(Ini, "[6edit]\nSchemaVersion=999\nTheme=invalid\n");
        using (var store = PortableStore.Open(App))
        {
            Assert.AreEqual("dark", store.Settings.Theme);
            Assert.IsNotNull(store.Notice);
            store.Save(store.Settings);
        }
        string retained = Directory.GetFiles(Path.Combine(App, "Data"), "settings.damaged-*.ini").Single();
        StringAssert.Contains(File.ReadAllText(retained), "SchemaVersion=999");
        using var reopened = PortableStore.Open(App);
        Assert.AreEqual("dark", reopened.Settings.Theme);
    }

    [TestMethod]
    public void CompactStoreCreatesOnlyPopulatedDirectoriesAndKeepsIniAtTheRoot()
    {
        Directory.CreateDirectory(Path.Combine(App, "data"));
        File.WriteAllText(Path.Combine(App, "data", "SixEdit.Desktop.dll"), "program fixture");
        using (var store = PortableStore.Open(App, compact: true))
        {
            Assert.AreEqual(Path.Combine(App, "data", "Store"), store.DataFolder);
            Assert.AreEqual(0, store.PendingOperations().Count);
            Assert.AreEqual(0, Directory.GetDirectories(store.DataFolder).Length);
            store.Save(store.Settings with { Theme = "dark" });
        }
        Assert.IsTrue(File.Exists(Ini));
        Assert.IsFalse(File.Exists(Path.Combine(App, "data", "6edit.ini")));
        Assert.IsFalse(Directory.Exists(Path.Combine(App, "6edit-data")));
        using var reopened = PortableStore.Open(App, compact: true);
        Assert.AreEqual("dark", reopened.Settings.Theme);
        Assert.AreEqual(0, Directory.GetDirectories(reopened.DataFolder).Length);
    }

    [TestMethod]
    public void CompactLaunchCanReadALegacyStoreWithoutResettingIt()
    {
        Guid identity;
        using (var old = PortableStore.Open(App))
        {
            identity = old.Settings.StoreId;
            old.Save(old.Settings with { Theme = "light" });
        }
        using var migrated = PortableStore.Open(App, compact: true);
        Assert.AreEqual(Path.Combine(App, "data"), migrated.DataFolder);
        Assert.AreEqual(identity, migrated.Settings.StoreId);
        Assert.AreEqual("light", migrated.Settings.Theme);
        Assert.IsFalse(Directory.Exists(Path.Combine(App, "Data", "Store")));
    }

    [TestMethod]
    public void RenamedReleaseReadsAnExistingSixEditDataStoreUntilTheBatchMovesIt()
    {
        Guid identity;
        using (var store = PortableStore.Open(App, compact: true))
        {
            identity = store.Settings.StoreId;
            store.Save(store.Settings with { Theme = "dark" });
        }
        Directory.Move(Path.Combine(App, "data"), Path.Combine(App, "6edit-data"));
        Directory.CreateDirectory(Path.Combine(App, "data"));
        File.WriteAllText(Path.Combine(App, "data", "SixEdit.Desktop.dll"), "new program fixture");
        using var reopened = PortableStore.Open(App, compact: true);
        Assert.AreEqual(identity, reopened.Settings.StoreId);
        Assert.AreEqual("dark", reopened.Settings.Theme);
        Assert.AreEqual(Path.Combine(App, "6edit-data", "Store"), reopened.DataFolder);
        Assert.IsFalse(Directory.Exists(Path.Combine(App, "data", "Store")));
    }

    [TestMethod]
    public void TwoPopulatedSupportFoldersAreRetainedRatherThanChoosingAStore()
    {
        using (var store = PortableStore.Open(App, compact: true))
            store.Save(store.Settings with { Theme = "dark" });
        string previous = Path.Combine(App, "6edit-data");
        Directory.Move(Path.Combine(App, "data"), previous);
        byte[] original = File.ReadAllBytes(Path.Combine(previous, "Store", "settings.json"));
        string current = Directory.CreateDirectory(Path.Combine(App, "data", "Store")).FullName;
        File.WriteAllText(Path.Combine(current, "store.json"), "another store");

        Assert.ThrowsExactly<InvalidDataException>(() => PortableStore.Open(App, compact: true));

        CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(previous, "Store", "settings.json")));
        Assert.AreEqual("another store", File.ReadAllText(Path.Combine(current, "store.json")));
    }
}
