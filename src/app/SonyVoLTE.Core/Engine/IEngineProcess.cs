namespace SonyVoLTE.Core.Engine;

/// <summary>엔진 프로세스 하나와 주고받는 통로. 시험에서는 가짜 엔진이 대신한다.</summary>
public interface IEngineProcess : IDisposable
{
    /// <summary>표준 출력의 다음 줄. 끝났으면 null이다.</summary>
    Task<string?> ReadLineAsync();

    /// <summary>표준 입력으로 한 줄을 보낸다. 엔진이 이미 끝났으면 아무 일도 하지 않는다.</summary>
    Task SendAsync(string line);

    /// <summary>엔진과 엔진이 띄운 도구를 끝낸다. ADB 서버는 다른 프로그램도 쓰므로 남긴다.</summary>
    /// <returns>엔진이 끝났으면 true.</returns>
    bool Kill();

    /// <summary>엔진이 끝난 뒤에도 남은 도구가 끝나기를 기다린다.</summary>
    Task WaitForToolsAsync(TimeSpan limit);
}

public interface IEngineLauncher
{
    /// <summary>엔진을 시작한다. 실행 파일이 없거나 시작하지 못하면 예외를 낸다.</summary>
    IEngineProcess Start(IReadOnlyList<string> arguments);
}
