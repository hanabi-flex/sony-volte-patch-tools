using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SonyVoLTE.Core.Engine;

/// <summary>
/// 엔진과 엔진이 띄운 도구를 함께 다룬다. adb가 띄운 ADB 서버는 빼야 하므로 <see cref="Process.Kill(bool)"/>이나
/// 작업 개체(Job Object)를 쓰지 않는다. 두 방법 모두 서버까지 끝낸다.
/// </summary>
internal sealed partial class ProcessTree
{
    private const uint SnapProcess = 0x00000002;
    private static readonly nint InvalidHandle = -1;

    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(1);

    private readonly Process _root;
    private readonly DateTime _rootStart;

    public ProcessTree(Process root)
    {
        _root = root;
        _rootStart = StartTime(root) ?? DateTime.Now;
    }

    /// <returns>엔진이 끝났으면 true.</returns>
    public bool Kill()
    {
        // 엔진을 먼저 끝내야 새 도구를 띄우지 못한다. 부모가 끝나도 자식의 부모 번호는 남는다.
        var tools = FindTools([]);
        End(_root);
        tools.AddRange(FindTools(tools));
        foreach (var tool in tools)
        {
            End(tool.Process);
            tool.Process.Dispose();
        }

        return _root.WaitForExit(EndLimit);
    }

    public async Task WaitForToolsAsync(TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);

        // 도구가 다른 도구를 띄우고 끝났을 수 있어 새로 찾은 것이 없을 때까지, 끝난 도구 아래도 다시 찾는다.
        // 기다린 도구는 핸들을 열어 두어 프로세스 번호가 다시 쓰이지 않게 한다.
        List<Tool> known = [];
        try
        {
            while (!timeout.IsCancellationRequested && FindTools(known) is { Count: > 0 } tools)
            {
                known.AddRange(tools);
                await Task.WhenAll(tools.Select(tool => WaitAsync(tool.Process, timeout.Token)));
            }
        }
        finally
        {
            known.ForEach(tool => tool.Process.Dispose());
        }
    }

    private static async Task WaitAsync(Process process, CancellationToken cancellation)
    {
        try
        {
            await process.WaitForExitAsync(cancellation);
        }
        catch (Exception e) when (e is OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            // 제한 시간이 지났거나 지켜볼 수 없는 도구다.
        }
    }

    /// <summary>엔진 아래에서 실행 중인 프로세스. adb 아래는 서버이므로 들어가지 않는다.</summary>
    /// <param name="known">앞서 찾은 도구. 끝났어도 그 아래를 찾고 결과에는 넣지 않는다.</param>
    private List<Tool> FindTools(IReadOnlyList<Tool> known)
    {
        var children = Snapshot().ToLookup(entry => entry.ParentId);
        var skipped = known.Select(tool => tool.Id).Append(_root.Id).ToHashSet();
        var found = new List<Tool>();
        var pending = new Stack<(int Id, DateTime Start)>(
            [(_root.Id, _rootStart), .. known.Where(tool => !tool.IsAdb).Select(tool => (tool.Id, tool.Start))]);
        while (pending.TryPop(out var parent))
        {
            foreach (var entry in children[parent.Id].Where(entry => !skipped.Contains(entry.Id)))
            {
                if (Open(entry.Id) is not { } process)
                {
                    continue;
                }

                if (StartTime(process) is not { } start || start < parent.Start)
                {
                    // 프로세스 번호가 다시 쓰여 부모처럼 보이는 다른 프로그램이다.
                    process.Dispose();
                    continue;
                }

                var isAdb = entry.Name.Equals("adb.exe", StringComparison.OrdinalIgnoreCase);
                skipped.Add(entry.Id);
                found.Add(new Tool(process, entry.Id, start, isAdb));
                if (!isAdb)
                {
                    pending.Push((entry.Id, start));
                }
            }
        }

        return found;
    }

    private static Process? Open(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static DateTime? StartTime(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static void End(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            // 이미 끝났거나 끝낼 수 없다.
        }
    }

    private static unsafe List<(int Id, int ParentId, string Name)> Snapshot()
    {
        List<(int, int, string)> entries = [];
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle)
        {
            return entries;
        }

        try
        {
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
            {
                entries.Add(((int)entry.Id, (int)entry.ParentId, new string(entry.Name)));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return entries;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    private sealed record Tool(Process Process, int Id, DateTime Start, bool IsAdb);

    /// <summary>PROCESSENTRY32W.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentId;
        public int BasePriority;
        public uint Flags;
        public fixed char Name[260];
    }
}
