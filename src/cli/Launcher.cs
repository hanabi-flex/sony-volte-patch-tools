using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

/// <summary>
/// cli\sonyvolte.exe. 함께 넣은 Python을 이 프로세스 안에서 실행한다. python.exe를 하위 프로세스로 띄우면 권한 상승
/// 보조 프로세스의 PID가 달라지고, 앱이 엔진을 끝내거나 Ctrl+C를 보낼 때 프로세스가 둘이 된다.
/// Windows에 든 csc.exe로 빌드하므로 C# 5까지만 쓴다. PythonLibrary와 어셈블리 정보는 build.py가 만든다.
/// </summary>
internal static partial class Launcher
{
    // Python의 DLL은 하위 폴더에 둔다. cli 폴더를 PATH에 넣어도 다른 프로그램이 이 DLL을 읽지 않는다.
    private const string Runtime = "runtime";

    // Python은 __PYVENV_LAUNCHER__ 환경 변수가 있으면 sys.executable을 그 값으로 정한다. 엔진은 이 값으로 앱 폴더를 찾는다.
    private const string Script =
        "import sys, _winapi; sys.executable = _winapi.GetModuleFileName(0); sys.frozen = True; "
        + "from sonyvolte.cli import run; run()";

    private const uint LoadWithAlteredSearchPath = 0x8;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate int PyMain(
        int count, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] arguments);

    private static int Main(string[] arguments)
    {
        PyMain main;
        try
        {
            main = Load();
        }
        catch (Win32Exception e)
        {
            Console.Error.WriteLine("{0}: {1}", PythonLibrary, e.Message);
            return 1;
        }

        // 모듈을 찾는 곳은 python3xx._pth가 정한다. 이 파일이 있으면 환경 변수와 레지스트리의 Python 설정을 보지 않는다.
        var fixedArguments = new[] { "sonyvolte", "-I", "-B", "-c", Script };
        var all = new string[fixedArguments.Length + arguments.Length];
        fixedArguments.CopyTo(all, 0);
        arguments.CopyTo(all, fixedArguments.Length);
        return main(all.Length, all);
    }

    private static PyMain Load()
    {
        var folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var library = LoadLibraryEx(
            Path.Combine(folder, Runtime, PythonLibrary), IntPtr.Zero, LoadWithAlteredSearchPath);
        var address = library == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(library, "Py_Main");
        if (address == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return (PyMain)Marshal.GetDelegateForFunctionPointer(address, typeof(PyMain));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "LoadLibraryExW", SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr library, string name);
}
