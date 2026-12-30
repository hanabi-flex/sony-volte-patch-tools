using SonyVoLTE.Core.Tools;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class CompanionSearchTests
{
    private const string Name = "Sony Xperia Companion";
    private const string Folder = @"C:\Apps\Xperia Companion";
    private const string Program = Folder + @"\Xperia Companion.exe";
    private const string Driver = @"C:\Driver\Xperia Companion.exe";

    [TestMethod]
    [DataRow(Program)]
    [DataRow(Program + ",0")]
    [DataRow("\"" + Program + "\"")]
    [DataRow("\"" + Program + "\",0")]
    [DataRow("\"" + Program + "\", -101 ")]
    public void The_icon_names_the_program(string icon) =>
        Assert.AreEqual(Program, Find(new InstalledProgram(Name, icon, null)));

    [TestMethod]
    [DataRow(null)]
    [DataRow(Folder + @"\uninstall.exe")]
    [DataRow(@"C:\Old\Xperia Companion.exe")]
    [DataRow("Xperia Companion.exe")]
    public void The_install_folder_is_used_when_the_icon_is_not_the_program(string? icon)
    {
        Assert.AreEqual(Program, Find(new InstalledProgram(Name, icon, Folder)));
        Assert.AreEqual(Program, Find(new InstalledProgram(Name, icon, "\"" + Folder + "\"")));
        Assert.IsNull(Find(new InstalledProgram(Name, icon, null)));
    }

    [TestMethod]
    public void Other_programs_and_broken_entries_are_skipped() => Assert.AreEqual(Program, Find(
        new(null, null, null),
        new("Xperia Companion Driver", Driver, null),
        new(Name, string.Empty, " "),
        new(Name, @"C:\Gone\Xperia Companion.exe", @"C:\Gone"),
        new("SONY Xperia Companion ", Program, null)));

    [TestMethod]
    public void Nothing_is_found_when_the_file_is_gone() =>
        Assert.IsNull(CompanionSearch.Find([new(Name, Program, Folder)], _ => false));

    private static string? Find(params InstalledProgram[] programs) =>
        CompanionSearch.Find(programs, path => path is Program or Driver or "Xperia Companion.exe");
}
