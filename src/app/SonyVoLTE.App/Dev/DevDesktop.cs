using SonyVoLTE.Core;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 확인용 페이지의 Windows 기능. 고르는 창, 탐색기와 다른 프로그램을 열지 않고 클립보드도 바꾸지 않는다.
/// <c>pick=경로|경로</c>로 고를 파일을, <c>pick=cancel</c>로 취소를, <c>desktop=fail</c>로 실패를 고른다.
/// 이름에 <c>missing</c>이 있는 파일은 읽을 수 없다.
/// </summary>
internal sealed class DevDesktop : IDesktop
{
    private static readonly string? Pick = DevOptions.Read("pick");
    private static readonly bool Works = DevOptions.Read("desktop") != "fail";

    public event EventHandler? Returned
    {
        add { }
        remove { }
    }

    public Task<string?> PickFileAsync(params IReadOnlyList<string> extensions)
    {
        var files = Files(extensions[0] == ".zip" ? @"D:\Download\newflasher_v58.zip" : @"C:\Firmware\init_boot_X-FLASH-ALL-C93B" + extensions[0]);

        // 한 페이지에서 종류가 다른 파일을 따로 고르면 확장자가 맞는 것을 먼저 쓴다.
        return Task.FromResult(
            files.FirstOrDefault(file => extensions.Contains(Path.GetExtension(file))) ?? files.FirstOrDefault());
    }

    public Task<IReadOnlyList<string>> PickFilesAsync(params IReadOnlyList<string> extensions) =>
        Task.FromResult(Files(@"C:\Download\example" + extensions[0]));

    public Task<string?> PickFolderAsync() => Task.FromResult(Files(@"C:\Firmware\XQ-EC72_69.1.A.2.78").FirstOrDefault());

    public bool CanRead(string path) => !path.Contains("missing", StringComparison.Ordinal);

    public Task<string?> PickSaveFileAsync(string name, string extension, string typeName) =>
        Task.FromResult(Files($@"C:\Documents\{name}{extension}").FirstOrDefault());

    public Task<bool> OpenFolderAsync(string path) => Report("폴더 열기", path);

    public Task<bool> ShowFileAsync(string path) => Report("파일 보기", path);

    public bool Start(string path) => Report("실행", path).Result;

    public bool OpenText(string path) => Report("메모장", path).Result;

    public bool CopyText(string text) => Report("복사", text).Result;

    public Task<bool> CloseAppAsync() => Report("앱 닫기", DevOptions.Read("install") ?? string.Empty);

    private static IReadOnlyList<string> Files(string fallback) => Pick switch
    {
        null => [fallback],
        "cancel" => [],
        _ => Pick.Split('|'),
    };

    private static Task<bool> Report(string action, string target)
    {
        Console.Error.WriteLine($"[{action}] {target}");
        return Task.FromResult(Works);
    }
}
