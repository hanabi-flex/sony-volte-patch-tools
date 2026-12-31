using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace SonyVoLTE.Core.Engine;

/// <summary>이 PC의 TCP 소켓 하나. 한 PC 안의 연결은 양쪽 소켓이 따로 나온다.</summary>
public sealed record TcpEntry(TcpState State, IPEndPoint Local, IPEndPoint Remote, int ProcessId);

/// <summary>프로세스 번호가 있는 TCP 표. <see cref="IPGlobalProperties"/>는 프로세스 번호를 알려 주지 않는다.</summary>
public static partial class TcpTable
{
    // AF_INET, AF_INET6, TCP_TABLE_OWNER_PID_ALL.
    private const uint V4 = 2;
    private const uint V6 = 23;
    private const int AllWithProcessId = 5;

    private const uint InsufficientBuffer = 122;

    /// <summary>IPv4와 IPv6의 소켓. 읽지 못하면 <see cref="Win32Exception"/>을 낸다.</summary>
    public static IReadOnlyList<TcpEntry> Read() =>
        [.. Read<Row4>(V4).Select(ToEntry), .. Socket.OSSupportsIPv6 ? Read<Row6>(V6).Select(ToEntry) : []];

    private static unsafe T[] Read<T>(uint family)
        where T : unmanaged
    {
        uint size = 0;
        byte[] table = [];
        while (true)
        {
            uint error;
            fixed (byte* start = table)
            {
                error = GetExtendedTcpTable(start, ref size, false, family, AllWithProcessId, 0);
            }

            if (error == InsufficientBuffer)
            {
                // 다시 읽기 전에 연결이 늘 수 있다.
                size += 4096;
                table = new byte[size];
                continue;
            }

            if (error != 0)
            {
                throw new Win32Exception((int)error);
            }

            // 앞의 4바이트는 줄의 개수다. 줄은 모두 DWORD로 이루어져 바로 이어진다.
            var count = table.Length == 0 ? 0 : MemoryMarshal.Read<int>(table);
            return MemoryMarshal.Cast<byte, T>(table.AsSpan(table.Length == 0 ? 0 : 4))[..count].ToArray();
        }
    }

    private static TcpEntry ToEntry(Row4 row) => new(
        (TcpState)row.State,
        new IPEndPoint(row.LocalAddress, Port(row.LocalPort)),
        new IPEndPoint(row.RemoteAddress, Port(row.RemotePort)),
        (int)row.ProcessId);

    private static unsafe TcpEntry ToEntry(Row6 row) => new(
        (TcpState)row.State,
        new IPEndPoint(new IPAddress(new ReadOnlySpan<byte>(row.LocalAddress, 16)), Port(row.LocalPort)),
        new IPEndPoint(new IPAddress(new ReadOnlySpan<byte>(row.RemoteAddress, 16)), Port(row.RemotePort)),
        (int)row.ProcessId);

    /// <summary>아래 두 바이트에 네트워크 바이트 순서로 들어 있다.</summary>
    private static int Port(uint value) => (ushort)IPAddress.NetworkToHostOrder((short)value);

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(
        byte* table,
        ref uint size,
        [MarshalAs(UnmanagedType.Bool)] bool isSorted,
        uint family,
        int kind,
        uint reserved);

    /// <summary>MIB_TCPROW_OWNER_PID.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Row4
    {
        public uint State;
        public uint LocalAddress;
        public uint LocalPort;
        public uint RemoteAddress;
        public uint RemotePort;
        public uint ProcessId;
    }

    /// <summary>MIB_TCP6ROW_OWNER_PID.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Row6
    {
        public fixed byte LocalAddress[16];
        public uint LocalScope;
        public uint LocalPort;
        public fixed byte RemoteAddress[16];
        public uint RemoteScope;
        public uint RemotePort;
        public uint State;
        public uint ProcessId;
    }
}
