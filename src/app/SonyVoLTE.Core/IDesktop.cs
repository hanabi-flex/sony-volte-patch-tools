namespace SonyVoLTE.Core;

/// <summary>Windows에 맡기는 일. 화면 스레드에서 부르며 예외를 내지 않는다.</summary>
public interface IDesktop
{
    /// <summary>다른 프로그램을 쓰다가 앱 창으로 돌아왔다.</summary>
    event EventHandler? Returned;

    /// <summary>파일 하나를 고른다. 취소하면 null이다.</summary>
    /// <param name="extensions"><c>.img</c>처럼 점을 붙인 확장자.</param>
    Task<string?> PickFileAsync(params IReadOnlyList<string> extensions);

    /// <summary>파일을 여러 개 고른다. 취소하면 비어 있다.</summary>
    Task<IReadOnlyList<string>> PickFilesAsync(params IReadOnlyList<string> extensions);

    Task<string?> PickFolderAsync();

    /// <summary>파일이 있고 읽을 수 있다.</summary>
    bool CanRead(string path);

    /// <summary>저장할 파일을 정한다. 취소하면 null이다. 파일은 만들지 않는다.</summary>
    /// <param name="name">확장자를 뺀 기본 이름.</param>
    /// <param name="typeName">파일 형식 목록에 보일 이름.</param>
    Task<string?> PickSaveFileAsync(string name, string extension, string typeName);

    /// <summary>파일 탐색기로 폴더를 연다. 열지 못했으면 false.</summary>
    Task<bool> OpenFolderAsync(string path);

    /// <summary>파일을 고른 채로 파일 탐색기를 연다. 열지 못했으면 false.</summary>
    Task<bool> ShowFileAsync(string path);

    /// <summary>프로그램을 새 프로세스로 실행하고 기다리지 않는다. 시작하지 못했으면 false.</summary>
    bool Start(string path);

    /// <summary>글자만 든 파일을 메모장으로 연다. 열지 못했으면 false.</summary>
    bool OpenText(string path);

    bool CopyText(string text);

    /// <summary>창의 닫기 버튼과 같은 순서로 앱을 닫는다. 닫을 수 없으면 false.</summary>
    Task<bool> CloseAppAsync();
}
