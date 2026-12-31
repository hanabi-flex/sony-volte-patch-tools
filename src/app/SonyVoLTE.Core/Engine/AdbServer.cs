using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SonyVoLTE.Core.Engine;

/// <summary>
/// 앱 폴더의 adb.exe가 띄운 ADB 서버를 창을 닫을 때 끝낸다. 다른 프로그램이 쓰는 중이거나 판단할 수 없으면 남긴다.
/// <c>adb kill-server</c>는 포트의 서버가 누구 것인지 가리지 않으므로 쓰지 않는다.
/// </summary>
/// <param name="appFolder">앱 폴더.</param>
/// <param name="isInUse">다른 엔진이 실행 중이거나 실행 중인지 알 수 없으면 true.</param>
/// <param name="readTable">이 PC의 TCP 소켓을 읽는다. 시험에서만 바꾼다.</param>
public sealed partial class AdbServer(string appFolder, Func<bool> isInUse, Func<IReadOnlyList<TcpEntry>>? readTable = null)
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const int MaxPath = 32768;

    private readonly Func<IReadOnlyList<TcpEntry>> _readTable = readTable ?? TcpTable.Read;

    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 엔진을 모두 멈춘 뒤에 부른다. <see cref="Limit"/>까지만 기다리고 예외를 내지 않는다. 서버가 응답하지 않아도 강제로 끝내지 않고,
    /// 남은 서버는 다음에 앱을 닫을 때 다시 판단한다.
    /// </summary>
    public async Task StopAsync()
    {
        var limit = new CancellationTokenSource(Limit);
        await Task.WhenAny(Task.Run(() => StopAsync(limit.Token)), Task.Delay(Limit));
    }

    private async Task StopAsync(CancellationToken cancellation)
    {
        if (FinalPath(appFolder) is not { } folder)
        {
            return;
        }

        // 도구 폴더가 앱 폴더 밖을 가리키는 링크이면 그 adb는 앱의 것으로 보지 않는다.
        var adb = Path.Combine(folder, "data", "tools", "platform-tools", "adb.exe");
        foreach (var id in _readTable().Where(entry => entry.State == TcpState.Listen).Select(entry => entry.ProcessId).Distinct())
        {
            // 핸들을 열어 두어 끝날 때까지 프로세스 번호가 다시 쓰이지 않게 한다. 다른 사용자의 프로세스는 열 수 없다.
            using var process = OpenProcess(QueryLimitedInformation | Synchronize, false, (uint)id);
            if (ImagePath(process) is { } path
                && Path.GetFileName(path).Equals("adb.exe", StringComparison.OrdinalIgnoreCase)
                && adb.Equals(FinalPath(path), StringComparison.OrdinalIgnoreCase))
            {
                await StopAsync(id, process, cancellation);
            }
        }
    }

    private async Task StopAsync(int id, SafeProcessHandle process, CancellationToken cancellation)
    {
        // 결과를 보낸 엔진도 잠깐 더 남아 있다.
        while (isInUse())
        {
            await Task.Delay(50, cancellation);
        }

        if (FindUnused(_readTable(), id) is not { } server)
        {
            return;
        }

        using var socket = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(server, cancellation);

        // 그사이 다른 서버로 바뀌었을 수 있으므로 연결한 상대를 확인하고 같은 연결로 보낸다.
        var table = _readTable();
        if (!server.Equals(FindUnused(table, id))
            || !table.Any(entry => entry.ProcessId == id
                && entry.Local.Equals(server) && entry.Remote.Equals(socket.LocalEndPoint)))
        {
            return;
        }

        await socket.SendAsync("0009host:kill"u8.ToArray(), cancellation);
        while (WaitForSingleObject(process, 0) != 0)
        {
            await Task.Delay(10, cancellation);
        }
    }

    /// <summary>
    /// 이 서버가 수신하는 주소. 다른 프로그램이 쓰는 중일 수 있으면 null이다. <c>adb forward</c>의 포트도 서버가 수신하므로
    /// 수신하는 곳이 둘 이상이면 forward를 쓰는 중으로 본다. 다른 PC의 연결을 받는 서버(<c>adb -a</c>)도 남긴다.
    /// </summary>
    private static IPEndPoint? FindUnused(IReadOnlyList<TcpEntry> table, int id)
    {
        List<TcpEntry> servers = [.. table.Where(entry => entry.State == TcpState.Listen && entry.ProcessId == id)];
        if (servers is not [{ Local: var server }] || !IPAddress.IsLoopback(server.Address))
        {
            return null;
        }

        // 서버 쪽 소켓은 세지 않는다. 연결한 프로그램의 소켓이 따로 나온다.
        return table.Any(entry => entry.State == TcpState.Established && entry.Remote.Equals(server)
            && entry.ProcessId != id && entry.ProcessId != Environment.ProcessId)
            ? null
            : server;
    }

    private static string? ImagePath(SafeProcessHandle process)
    {
        var buffer = new char[MaxPath];
        var length = (uint)buffer.Length;
        return !process.IsInvalid && QueryFullProcessImageName(process, 0, buffer, ref length)
            ? new string(buffer, 0, (int)length)
            : null;
    }

    /// <summary>정션과 subst 드라이브를 따라간 실제 경로. 읽지 못하면 null이다.</summary>
    private static string? FinalPath(string path)
    {
        using var file = CreateFile(path, 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        var buffer = new char[MaxPath];
        var length = file.IsInvalid ? 0 : GetFinalPathNameByHandle(file, buffer, (uint)buffer.Length, 0);
        return length is > 0 and < MaxPath ? new string(buffer, 0, (int)length) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(
        uint access, [MarshalAs(UnmanagedType.Bool)] bool inherits, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(
        SafeProcessHandle process, uint flags, [Out] char[] path, ref uint length);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandle(
        SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
