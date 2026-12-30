using System.Diagnostics;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>앱을 시작할 때 지우는 <c>data\work\</c>의 작업별 폴더(gui-planning '앱 데이터 위치').</summary>
[TestClass]
public class WorkFolderTests
{
    private string _root = null!;
    private string _work = null!;

    [TestInitialize]
    public void CreateFolder()
    {
        _root = Directory.CreateTempSubdirectory("sonyvolte-work-").FullName;
        _work = Path.Combine(_root, "work");
    }

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task Only_job_folders_are_deleted()
    {
        Write(@"job-ab12\files\a.sin");
        Write(@"job-cd34\b.img");
        Write("init_boot_X-FLASH-ALL-C93B.img");
        Write("job-notes.txt");
        Write(@"mine\c.txt");

        await WorkFolder.DeleteLeftovers(_root, () => false);

        CollectionAssert.AreEquivalent(
            new[] { "init_boot_X-FLASH-ALL-C93B.img", "job-notes.txt", "mine" },
            Directory.GetFileSystemEntries(_work).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task Links_are_not_followed()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");
        Write(@"job-ab12\a.sin");
        Junction(Path.Combine(_work, "job-ab12", "link"), outside);
        Junction(Path.Combine(_work, "job-link"), outside);

        await WorkFolder.DeleteLeftovers(_root, () => false);

        Assert.IsTrue(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_work, "job-ab12")));
        Assert.IsTrue(Directory.Exists(Path.Combine(_work, "job-link")));

        // 재귀 삭제는 정션이 있으면 실패한다.
        Directory.Delete(Path.Combine(_work, "job-link"));
    }

    [TestMethod]
    public async Task Linked_work_folder_is_left_alone()
    {
        Write(@"job-ab12\a.sin");
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        var link = Path.Combine(other, "work");
        Junction(link, _work);

        await WorkFolder.DeleteLeftovers(other, () => false);

        Assert.IsTrue(File.Exists(Path.Combine(_work, "job-ab12", "a.sin")));
        Directory.Delete(link);
    }

    [TestMethod]
    public async Task Nothing_is_deleted_while_an_engine_may_be_running()
    {
        Write(@"job-ab12\a.sin");

        await WorkFolder.DeleteLeftovers(_root, () => true);

        Assert.IsTrue(File.Exists(Path.Combine(_work, "job-ab12", "a.sin")));
    }

    [TestMethod]
    public async Task Only_unfinished_backups_are_deleted()
    {
        Write(@"..\backup\half\fsc.img");
        Write(@"..\backup\half\backup.json.42.tmp");
        Write(@"..\backup\whole\fsc.img");
        Write(@"..\backup\whole\backup.json");
        Write(@"..\backup\mine\fsc.img");
        Write(@"..\backup\mine\note.txt");
        Write(@"..\backup\file.txt");
        var backup = Path.Combine(_root, "backup");

        await WorkFolder.DeleteLeftovers(_root, () => true);
        Assert.IsTrue(Directory.Exists(Path.Combine(backup, "half")));

        await WorkFolder.DeleteLeftovers(_root, () => false);
        CollectionAssert.AreEquivalent(
            new[] { "whole", "mine", "file.txt" },
            Directory.GetFileSystemEntries(backup).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task Folder_of_an_engine_started_after_the_check_is_kept()
    {
        Write(@"job-ab12\a.sin");

        await WorkFolder.DeleteLeftovers(_root, () =>
        {
            Write(@"job-new\b.sin");
            return false;
        });

        Assert.IsFalse(Directory.Exists(Path.Combine(_work, "job-ab12")));
        Assert.IsTrue(File.Exists(Path.Combine(_work, "job-new", "b.sin")));
    }

    [TestMethod]
    public async Task File_in_use_and_missing_folder_are_ignored()
    {
        await WorkFolder.DeleteLeftovers(_root, () => throw new InvalidOperationException("남은 폴더가 없으면 프로세스를 찾지 않는다."));

        Write(@"job-ab12\a.sin");
        Write(@"job-cd34\b.sin");
        using (File.Open(Path.Combine(_work, "job-ab12", "a.sin"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await WorkFolder.DeleteLeftovers(_root, () => false);
        }

        Assert.IsTrue(File.Exists(Path.Combine(_work, "job-ab12", "a.sin")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_work, "job-cd34")));
    }

    [TestMethod]
    public void Running_engine_is_found_but_not_this_process()
    {
        // 앱(SonyVoLTE.exe)과 엔진(sonyvolte.exe)은 대소문자만 다른 이름이다.
        Assert.IsFalse(WorkFolder.IsInUse(Path.GetFileName(Environment.ProcessPath)!.ToUpperInvariant()));

        var engine = Path.Combine(_root, "sonyvolte-test-engine.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), engine);
        Assert.IsFalse(WorkFolder.IsInUse(engine));

        using var running = Process.Start(new ProcessStartInfo(engine, "-n 30 127.0.0.1") { CreateNoWindow = true })!;
        try
        {
            Assert.IsTrue(WorkFolder.IsInUse(engine));
        }
        finally
        {
            running.Kill();
            running.WaitForExit();
        }
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, target]) { CreateNoWindow = true })!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);
    }

    private void Write(string name)
    {
        var path = Path.Combine(_work, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
