using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tests;

/// <summary>
/// 앱을 닫을 때 끝내는 ADB 서버. 실제 adb 대신 python.exe를 adb.exe로 복사한 가짜 서버를 빈 포트에 띄운다.
/// 시간을 재는 다른 시험이 늦어지지 않게 따로 실행한다.
/// </summary>
[TestClass]
[DoNotParallelize]
public class AdbServerTests
{
    private const string Kill = "0009host:kill";

    /// <summary>준비되면 포트를 출력하고, 받은 내용을 연결마다 한 줄로 출력한다. 표준 입력이 닫히면 밀린 연결까지 보고 끝난다.</summary>
    private const string Script = """
        import os, socket, sys, threading
        mode, *addresses = sys.argv[1:]
        servers = [socket.create_server((address, 0), family=socket.AF_INET6 if ":" in address else socket.AF_INET)
                   for address in addresses]

        def serve(server):
            while True:
                client = server.accept()[0]
                received = b""
                while chunk := client.recv(100):
                    received += chunk
                    if received == b"0009host:kill":
                        print(received.decode(), flush=True)
                        if mode != "deaf":
                            client.sendall(b"OKAY")
                            os._exit(0)
                if received == b"end":
                    return
                print(received.decode(), flush=True)

        threads = [threading.Thread(target=serve, args=(server,), daemon=True) for server in servers]
        for thread in threads:
            thread.start()
        print(*[server.getsockname()[1] for server in servers], flush=True)
        sys.stdin.read()
        for server, thread in zip(servers, threads):
            with socket.create_connection(server.getsockname()[:2]) as client:
                client.sendall(b"end")
            thread.join(5)
        os._exit(3)
        """;

    private static readonly string Python = Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "build", "python", "3.12.16"));

    private readonly List<FakeServer> _servers = [];
    private string _root = null!;
    private string _app = null!;

    [TestInitialize]
    public void CreateFolder()
    {
        _root = Directory.CreateTempSubdirectory("sonyvolte-adb-").FullName;
        _app = Path.Combine(_root, "app");
        Directory.CreateDirectory(_app);
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        _servers.ForEach(server => server.Dispose());
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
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
    [DataRow("127.0.0.1")]
    [DataRow("::1")]
    public async Task Server_of_the_app_is_stopped(string address)
    {
        if (address == "::1" && !Socket.OSSupportsIPv6)
        {
            Assert.Inconclusive("IPv6을 쓸 수 없는 PC다.");
        }

        var server = await StartAsync(_app, addresses: address);

        await Create(_app).StopAsync();

        await AssertStoppedAsync(server);
    }

    [TestMethod]
    public async Task Path_that_differs_only_in_case_is_the_same()
    {
        var server = await StartAsync(_app);

        await Create(_app.ToUpperInvariant() + '\\').StopAsync();

        await AssertStoppedAsync(server);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Junction_to_the_app_folder_is_the_same(bool isServerStartedThroughIt)
    {
        var link = Path.Combine(_root, "link");
        AddTools(_app);
        Junction(link, _app);
        try
        {
            var server = await StartAsync(isServerStartedThroughIt ? link : _app);

            await Create(isServerStartedThroughIt ? _app : link).StopAsync();

            await AssertStoppedAsync(server);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [TestMethod]
    public async Task Server_of_another_folder_is_kept()
    {
        var other = Path.Combine(_root, "other");
        var server = await StartAsync(other);
        AddTools(_app);

        await Create(_app).StopAsync();

        await AssertKeptAsync(server);
    }

    [TestMethod]
    public async Task Tools_linked_from_outside_are_kept()
    {
        var outside = Path.Combine(_root, "outside");
        AddTools(outside);
        Directory.CreateDirectory(Path.Combine(_app, "data"));
        var link = Path.Combine(_app, "data", "tools");
        Junction(link, Path.Combine(outside, "data", "tools"));
        try
        {
            var server = await StartAsync(_app);

            await Create(_app).StopAsync();

            await AssertKeptAsync(server);
        }
        finally
        {
            _servers.ForEach(server => server.Dispose());
            Directory.Delete(link);
        }
    }

    /// <summary>adb forward의 포트도 서버가 수신한다. 그 포트로 보내면 기기의 앱이 받는다.</summary>
    [TestMethod]
    public async Task Server_with_a_forward_is_kept()
    {
        var server = await StartAsync(_app, addresses: ["127.0.0.1", "127.0.0.1"]);

        await Create(_app).StopAsync();

        await AssertKeptAsync(server);
    }

    [TestMethod]
    public async Task Server_used_by_another_program_is_kept()
    {
        var server = await StartAsync(_app);
        using var other = Process.Start(new ProcessStartInfo(Path.Combine(Python, "python.exe"),
        [
            "-I", "-c",
            $"""
            import socket, sys
            client = socket.create_connection(("127.0.0.1", {server.Port}))
            print("ready", flush=True)
            sys.stdin.read()
            """,
        ])
        { CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        try
        {
            Assert.AreEqual("ready", await other.StandardOutput.ReadLineAsync());

            await Create(_app).StopAsync();
        }
        finally
        {
            other.StandardInput.Close();
            await other.WaitForExitAsync();
        }

        // 다른 프로그램의 연결 하나만 있었고 그 연결로 받은 것은 없다.
        await AssertKeptAsync(server, "");
    }

    /// <summary>같은 연결의 서버 쪽 소켓은 다른 프로그램이 아니다.</summary>
    [TestMethod]
    public async Task Connection_seen_only_from_the_server_does_not_count()
    {
        var server = await StartAsync(_app);
        var ours = new IPEndPoint(IPAddress.Loopback, server.Port);

        await Create(_app, table: () =>
        [
            .. TcpTable.Read(),
            new TcpEntry(TcpState.Established, ours, new IPEndPoint(IPAddress.Loopback, 1), server.Id),
        ]).StopAsync();

        await AssertStoppedAsync(server);
    }

    [TestMethod]
    public async Task Server_that_accepts_other_computers_is_kept()
    {
        var server = await StartAsync(_app);

        // 실제로 모든 주소에서 수신하면 Windows 방화벽이 묻는다.
        await Create(_app, table: () =>
        [
            .. TcpTable.Read().Select(entry => entry.State == TcpState.Listen && entry.ProcessId == server.Id
                ? entry with { Local = new IPEndPoint(IPAddress.Any, server.Port) }
                : entry),
        ]).StopAsync();

        await AssertKeptAsync(server);
    }

    /// <summary>확인한 뒤 연결하기 전에 같은 포트의 서버가 바뀌었다.</summary>
    [TestMethod]
    public async Task Nothing_is_sent_to_a_different_server()
    {
        var server = await StartAsync(_app);

        await Create(_app, table: () =>
        [
            .. TcpTable.Read().Select(entry => entry.State == TcpState.Established && entry.ProcessId == server.Id
                ? entry with { ProcessId = 4 }
                : entry),
        ]).StopAsync();

        // 연결만 하고 보내지 않았다.
        await AssertKeptAsync(server, "");
    }

    [TestMethod]
    public async Task Server_is_kept_while_another_engine_runs()
    {
        var server = await StartAsync(_app);

        await Create(_app, isInUse: () => true, limit: 0.3).StopAsync();

        await AssertKeptAsync(server);
    }

    [TestMethod]
    public async Task Engine_that_is_just_ending_is_waited_for()
    {
        var server = await StartAsync(_app);
        var checks = 0;

        await Create(_app, isInUse: () => ++checks < 3).StopAsync();

        await AssertStoppedAsync(server);
        Assert.AreEqual(3, checks);
    }

    [TestMethod]
    public async Task Server_that_does_not_answer_is_not_killed()
    {
        var server = await StartAsync(_app, "deaf");
        var received = server.ReadLineAsync();

        // PC가 바쁘면 보내기 전에 시간이 끝날 수 있다.
        for (var i = 0; i < 20 && !received.IsCompleted; i++)
        {
            await Create(_app, limit: 0.5).StopAsync();
        }

        Assert.IsTrue(server.IsRunning);
        server.End();
        Assert.AreEqual(Kill, await received);
        await server.ReadToEndAsync();
        Assert.AreEqual(3, server.ExitCode);
    }

    [TestMethod]
    public async Task Without_a_server_or_a_readable_table_nothing_happens()
    {
        Func<bool> isInUse = () => throw new InvalidOperationException("서버가 없으면 프로세스를 찾지 않는다.");
        await Create(_app, isInUse).StopAsync();
        await Create(Path.Combine(_root, "missing"), isInUse).StopAsync();

        var server = await StartAsync(_app);
        await Create(_app, table: () => throw new System.ComponentModel.Win32Exception(5)).StopAsync();
        await Create(_app, isInUse).StopAsync();

        await AssertKeptAsync(server);
    }

    [TestMethod]
    public void Server_is_waited_for_one_second() =>
        Assert.AreEqual(TimeSpan.FromSeconds(1), new AdbServer(_app, () => false).Limit);

    /// <param name="limit">다른 시험으로 PC가 바쁠 때 먼저 끝나지 않게 넉넉히 둔다. 끝난 서버는 더 기다리지 않는다.</param>
    private static AdbServer Create(
        string folder, Func<bool>? isInUse = null, Func<IReadOnlyList<TcpEntry>>? table = null, double limit = 20) =>
        new(folder, isInUse ?? (() => false), table) { Limit = TimeSpan.FromSeconds(limit) };

    private static async Task AssertStoppedAsync(FakeServer server)
    {
        Assert.AreEqual(Kill, await server.ReadToEndAsync());
        Assert.AreEqual(0, server.ExitCode);
    }

    /// <param name="received">연결마다 받은 내용. 연결한 적이 없으면 비운다.</param>
    private static async Task AssertKeptAsync(FakeServer server, params string[] received)
    {
        Assert.IsTrue(server.IsRunning);
        server.End();
        Assert.AreEqual(string.Join('|', received), await server.ReadToEndAsync());
        Assert.AreEqual(3, server.ExitCode);
    }

    private static void AddTools(string app)
    {
        var folder = Directory.CreateDirectory(Path.Combine(app, "data", "tools", "platform-tools")).FullName;
        File.Copy(Path.Combine(Python, "python.exe"), Path.Combine(folder, "adb.exe"), overwrite: true);
        foreach (var name in new[] { "python312.dll", "vcruntime140.dll" })
        {
            File.Copy(Path.Combine(Python, name), Path.Combine(folder, name), overwrite: true);
        }
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(
            new ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, target]) { CreateNoWindow = true })!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private async Task<FakeServer> StartAsync(string app, string mode = "answer", params string[] addresses)
    {
        var adb = Path.Combine(app, "data", "tools", "platform-tools", "adb.exe");
        if (!File.Exists(adb))
        {
            AddTools(app);
        }

        var server = new FakeServer(adb, mode, addresses is [] ? ["127.0.0.1"] : addresses);
        _servers.Add(server);
        await server.WaitUntilReadyAsync();
        return server;
    }

    private sealed class FakeServer : IDisposable
    {
        private readonly Process _process;

        public FakeServer(string adb, string mode, string[] addresses)
        {
            var start = new ProcessStartInfo(adb, ["-P", "-c", Script, mode, .. addresses])
            {
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            };
            start.Environment["PYTHONHOME"] = Python;
            _process = Process.Start(start)!;
        }

        public int Port { get; private set; }

        public int Id => _process.Id;

        public bool IsRunning => !_process.HasExited;

        public int ExitCode => _process.ExitCode;

        public async Task WaitUntilReadyAsync() =>
            Port = int.Parse((await ReadLineAsync())!.Split(' ')[0]);

        public async Task<string?> ReadLineAsync() => await _process.StandardOutput.ReadLineAsync();

        public void End() => _process.StandardInput.Close();

        public async Task<string> ReadToEndAsync()
        {
            var output = await _process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await _process.WaitForExitAsync();
            return string.Join('|', output.ReplaceLineEndings("\n").Split('\n')[..^1]);
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit();
            }
        }
    }
}
