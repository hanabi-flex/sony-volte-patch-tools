using System.Diagnostics;
using System.Runtime.CompilerServices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>
/// 실제 프로세스로 확인한다. 엔진 대신 짧은 Python 모듈을 쓰고, 진짜 엔진은 조회 하나만 부른다.
/// 걸린 시간을 재므로 다른 시험과 함께 실행하지 않는다.
/// </summary>
[TestClass]
[DoNotParallelize]
public class EngineProcessTests
{
    // PC에 설치된 Python에 기대지 않고 개발용 앱이 쓰는 것을 쓴다.
    private static readonly string Python =
        Path.GetFullPath(Path.Combine(ProjectFolder(), "..", "..", "..", "build", "python", "3.12.16", "python.exe"));

    private string _folder = null!;

    [TestInitialize]
    public void CreateFolder()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-engine-").FullName;
        Directory.CreateDirectory(Path.Combine(_folder, "sonyvolte"));
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (Exception e) when (i < 20 && (e is IOException or UnauthorizedAccessException))
            {
                // 방금 끝낸 프로세스가 파일을 놓을 때까지 기다린다.
                Thread.Sleep(100);
            }
        }
    }

    [TestMethod]
    public async Task Source_engine_answers_in_utf8()
    {
        var root = Path.Combine(ProjectFolder(), "..", "..", "..");
        File.Copy(Path.Combine(root, "src", "defaults.json"), Path.Combine(_folder, "defaults.json"));

        var client = new EngineClient(EngineLauncher.ForSource(Python, Path.Combine(root, "src", "engine"), _folder));

        var saved = await client.QueryAsync(EngineCommand.Query("config set", "pathWarning.dismissedPath", @"D:\다운로드"));
        var shown = await client.QueryAsync(EngineCommand.Query("config show"));

        Assert.IsTrue(saved.IsDone, saved.Reason);
        Assert.IsTrue(shown.Data.GetProperty("values").EnumerateArray().Any(item =>
            item.GetProperty("key").GetString() == "pathWarning.dismissedPath"
            && item.GetProperty("value").GetString() == @"D:\다운로드"));
        Assert.AreEqual(@"D:\다운로드", AppSettings.Load(_folder).GetString("pathWarning.dismissedPath"));
    }

    /// <summary>PC의 파일만 바꾸는 명령으로 기록을 열고, 앱처럼 닫은 뒤 다시 읽는다.</summary>
    [TestMethod]
    public async Task Source_engine_keeps_the_history_the_app_closes()
    {
        var root = Path.Combine(ProjectFolder(), "..", "..", "..");
        File.Copy(Path.Combine(root, "src", "defaults.json"), Path.Combine(_folder, "defaults.json"));
        var firmware = Directory.CreateTempSubdirectory("sonyvolte-펌웨어 ");
        try
        {
            File.WriteAllText(Path.Combine(firmware.FullName, "system.sin"), "x");
            File.WriteAllText(Path.Combine(firmware.FullName, "a.ta"), "x");
            var client = new EngineClient(EngineLauncher.ForSource(Python, Path.Combine(root, "src", "engine"), _folder));
            string[] arguments = [$"--folder={firmware.FullName}", "--keep-data"];

            var plan = await client.QueryAsync(EngineCommand.Query("plan firmware prepare-update", arguments));
            var result = await client.Start(EngineCommand.Run(
                "firmware prepare-update", [.. arguments, $"--expect-plan={plan.DataText("planHash")}", "--yes"]) with
            {
                History = new HistoryArguments("tools.prepare", "tools"),
            }).Completion;
            await client.FinishHistoryAsync(result.HistoryId!, "failed", new Message(
                "common.run.engine.finished", new Dictionary<string, object> { ["name"] = "\"따옴표\" \\" }));
            var shown = await client.QueryAsync(EngineCommand.Query("history show", result.HistoryId!));

            Assert.IsTrue(result.IsDone, result.Reason);
            Assert.HasCount(1, firmware.GetFiles());
            Assert.AreEqual("failed", shown.DataText("outcome"));
            Assert.AreEqual("\"따옴표\" \\", shown.Data.GetProperty("error").GetProperty("messageArgs").GetProperty("name").GetString());
        }
        finally
        {
            firmware.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Large_output_after_exit_is_not_lost()
    {
        var client = Client("""
            import json, sys
            for i in range(5000):
                print(json.dumps({"type": "log", "line": "output", "text": str(i)}))
            print("x" * 200000, file=sys.stderr)
            print(json.dumps({"type": "result", "exitCode": 0}))
            """);

        var run = client.Start(EngineCommand.Run("test"));
        var count = 0;
        await foreach (var item in run.Events)
        {
            count += item is LogEvent ? 1 : 0;
        }

        Assert.AreEqual(5000, count);
        Assert.IsTrue((await run.Completion).IsDone);
    }

    [TestMethod]
    public async Task Kill_ends_tools_but_keeps_what_adb_started()
    {
        // cmd를 adb.exe로 이름만 바꿔, adb가 서버를 띄운 모양을 만든다.
        var adb = Path.Combine(_folder, "adb.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), adb);
        File.WriteAllText(Path.Combine(_folder, "server.py"), """
            import os, time
            with open("server.tmp", "w") as file:
                file.write(str(os.getpid()))
            os.replace("server.tmp", "server.pid")
            time.sleep(30)
            """);
        var client = Client($$"""
            import json, os, subprocess, sys, time
            os.chdir(r"{{_folder}}")
            quiet = dict(stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=0x08000000)
            tool = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"], **quiet)
            adb = subprocess.Popen([r"{{adb}}", "/d", "/c", sys.executable, "server.py"], **quiet)
            while not os.path.exists("server.pid"):
                time.sleep(0.05)
            args = dict(tool=tool.pid, adb=adb.pid, server=open("server.pid").read())
            print(json.dumps(dict(type="action", action="pids", args=args)), flush=True)
            time.sleep(30)
            """);

        var run = client.Start(EngineCommand.Run("test"));
        IReadOnlyDictionary<string, string> pids = new Dictionary<string, string>();
        await foreach (var item in run.Events)
        {
            if (item is ActionEvent action)
            {
                pids = action.Args.ToDictionary(entry => entry.Key, entry => (string)entry.Value);
                run.Cancel();
            }
        }

        try
        {
            Assert.AreEqual(EngineExit.Cancelled, (await run.Completion).Exit);
            Assert.IsFalse(IsRunning(pids["tool"]));
            Assert.IsFalse(IsRunning(pids["adb"]));
            Assert.IsTrue(IsRunning(pids["server"]));
        }
        finally
        {
            using var server = Process.GetProcessById(int.Parse(pids["server"]));
            server.Kill();
            server.WaitForExit();
        }
    }

    [TestMethod]
    public async Task Tools_left_by_a_dead_engine_are_waited_for()
    {
        var client = Client($"""
            import json, os, subprocess
            print(json.dumps(dict(type="step", id="a", phase="start", kind="write")), flush=True)
            subprocess.Popen([r"{Path.Combine(Environment.SystemDirectory, "PING.EXE")}", "-n", "3", "127.0.0.1"],
                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=0x08000000)
            os._exit(9)
            """);
        var clock = Stopwatch.StartNew();

        var result = await client.Start(EngineCommand.Run("test")).Completion;

        Assert.AreEqual(EngineResult.EngineExitReason, result.Reason);
        Assert.AreEqual("unknown", result.Items.Single().Status);
        Assert.IsGreaterThan(TimeSpan.FromSeconds(1.8), clock.Elapsed);
    }

    /// <summary>설치 프로그램처럼 다른 프로세스를 띄우고 먼저 끝나는 도구.</summary>
    [TestMethod]
    public async Task Tools_started_by_a_finished_tool_are_waited_for()
    {
        File.WriteAllText(Path.Combine(_folder, "first.py"), """
            import subprocess, sys, time
            time.sleep(1)
            subprocess.Popen([sys.executable, "-c", "import time; time.sleep(2)"], creationflags=0x08000000)
            """);
        var client = Client($"""
            import json, os, subprocess, sys
            print(json.dumps(dict(type="step", id="a", phase="start", kind="write")), flush=True)
            subprocess.Popen([sys.executable, r"{Path.Combine(_folder, "first.py")}"],
                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=0x08000000)
            os._exit(9)
            """);
        var clock = Stopwatch.StartNew();

        await client.Start(EngineCommand.Run("test")).Completion;

        Assert.IsGreaterThan(TimeSpan.FromSeconds(2.8), clock.Elapsed);
    }

    [TestMethod]
    public async Task Tool_holding_the_output_handles_does_not_delay_the_result()
    {
        var client = Client($"""
            import os, subprocess
            subprocess.Popen([r"{Path.Combine(Environment.SystemDirectory, "PING.EXE")}", "-n", "7", "127.0.0.1"],
                stdin=subprocess.DEVNULL, cwd=r"{Environment.SystemDirectory}", creationflags=0x08000000)
            os._exit(9)
            """);
        var clock = Stopwatch.StartNew();

        await client.Start(EngineCommand.Run("test")).Completion;

        Assert.IsLessThan(TimeSpan.FromSeconds(4), clock.Elapsed);
    }

    private static bool IsRunning(string id)
    {
        try
        {
            using var process = Process.GetProcessById(int.Parse(id));
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string ProjectFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private EngineClient Client(string module)
    {
        File.WriteAllText(Path.Combine(_folder, "sonyvolte", "__main__.py"), module);
        return new EngineClient(EngineLauncher.ForSource(Python, _folder, _folder))
        {
            CancelLimit = TimeSpan.FromMilliseconds(500),
        };
    }
}
