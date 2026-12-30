namespace SonyVoLTE.Core.Controls;

/// <summary>화면이 스스로 바뀐 직후의 입력을 막는다(STYLE_GUIDE '키보드와 접근성').</summary>
public sealed class InputGuard(TimeProvider time)
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(0.5);

    private long? _start;

    public bool IsBlocked => _start is { } start && time.GetElapsedTime(start) < Duration;

    public void Block() => _start = time.GetTimestamp();
}
