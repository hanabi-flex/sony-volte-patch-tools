using System.Runtime.InteropServices;

namespace SonyVoLTE.App;

internal static partial class NativeMethods
{
    public const int AnyProcess = -1;
    public const uint EsSystemRequired = 0x00000001;
    public const uint EsContinuous = 0x80000000;
    public const uint WmQueryEndSession = 0x0011;
    public const uint WmSettingChange = 0x001A;
    public const uint WmDisplayChange = 0x007E;
    public const uint WmSetIcon = 0x0080;
    public const uint WmSysCommand = 0x0112;
    public const uint WmEnterSizeMove = 0x0231;
    public const uint WmExitSizeMove = 0x0232;
    public const uint WmDpiChanged = 0x02E0;
    public const nuint IconSmall = 0;
    public const nuint IconBig = 1;
    public const nuint ScClose = 0xF060;
    public const nuint SpiSetWorkArea = 0x002F;
    private const int DwmExtendedFrameBounds = 9;
    private const nint CurrentProcess = -1;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint PrivilegeEnabled = 0x00000002;
    private const uint EwxReboot = 0x00000002;
    private const uint ImageIcon = 1;
    private const uint LoadFromFile = 0x0010;

    /// <summary>응용 프로그램 설치 때문에 계획한 종료.</summary>
    private const uint ReasonPlannedInstallation = 0x80040002;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    /// <summary>눈에 보이는 창의 범위. 읽지 못하면 null.</summary>
    public static Rect? GetVisibleBounds(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DwmExtendedFrameBounds, out var rect, Marshal.SizeOf<Rect>()) == 0 ? rect : null;

    /// <summary>아이콘 파일에서 크기가 같거나 바로 위인 그림을 골라 줄인다. 읽지 못하면 0.</summary>
    /// <remarks>
    /// <c>LoadIconWithScaleDown</c>은 시스템의 큰 아이콘 크기가 32나 48이고 그 크기를 요청하면 파일을 읽지 못한다.
    /// 두 크기는 파일에 그대로 있으므로 <c>LoadImage</c>로 읽는다.
    /// </remarks>
    public static nint LoadIconFile(string path, int size) =>
        LoadIconWithScaleDown(0, path, size, size, out var icon) == 0
            ? icon
            : LoadImage(0, path, ImageIcon, size, size, LoadFromFile);

    /// <summary>Windows를 다시 시작한다. 저장하지 않은 프로그램을 강제로 끝내지 않는다.</summary>
    /// <returns>Windows가 거부하면 false.</returns>
    public static bool RestartWindows()
    {
        // 권한이 있어도 켜 두지 않으면 거부된다.
        if (!OpenProcessToken(CurrentProcess, TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            var privileges = new TokenPrivileges { Count = 1, Attributes = PrivilegeEnabled };
            return LookupPrivilegeValue(null, "SeShutdownPrivilege", out privileges.Luid)
                && AdjustTokenPrivileges(token, false, in privileges, 0, 0, 0)
                && ExitWindowsEx(EwxReboot, ReasonPlannedInstallation);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    public static partial nint SendMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShutdownBlockReasonCreate(nint hwnd, string reason);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShutdownBlockReasonDestroy(nint hwnd);

    [LibraryImport("kernel32.dll")]
    public static partial uint SetThreadExecutionState(uint flags);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    public static partial nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("comctl32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LoadIconWithScaleDown(nint instance, string path, int width, int height, out nint icon);

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImage(nint instance, string path, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValue(string? system, string name, out long luid);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(
        nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, in TokenPrivileges privileges, uint size, nint previous, nint previousSize);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // LUID는 4바이트에 맞춰 놓인다.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }
}
