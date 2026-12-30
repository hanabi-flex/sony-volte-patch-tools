using SonyVoLTE.Core;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class AppSettingsTests
{
    private string _folder = null!;

    [TestInitialize]
    public void CreateFolder()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-settings-").FullName;
        Directory.CreateDirectory(Path.Combine(_folder, "data"));
        File.WriteAllText(Path.Combine(_folder, "defaults.json"), """{"formatVersion":1,"settings":{"language":"system","a":"1"}}""");
    }

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    [DataRow(null, "system")]
    [DataRow("""{"formatVersion":1,"settings":{"language":"ja-JP"}}""", "ja-JP")]
    [DataRow("""{"formatVersion":2,"settings":{"language":"ja-JP"}}""", "system")]
    [DataRow("{ broken", "system")]
    [DataRow("[]", "system")]
    public void User_file_overrides_defaults_only_when_readable(string? user, string expected)
    {
        if (user is not null)
        {
            File.WriteAllText(Path.Combine(_folder, "data", "settings.json"), user);
        }

        var settings = AppSettings.Load(_folder);

        Assert.AreEqual(expected, settings.GetString("language"));
        Assert.AreEqual("1", settings.GetString("a"));
        Assert.IsNull(settings.GetString("none"));
    }
}
