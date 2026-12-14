using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixEdit.Application;
using SixEdit.Infrastructure;

namespace SixEdit.Tests;

[TestClass]
public class IniPreferencesTests
{
    private DirectoryInfo temporary = null!;
    private string App => Path.Combine(temporary.FullName, "6edit");
    private string Ini => Path.Combine(App, "6edit.ini");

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
}
