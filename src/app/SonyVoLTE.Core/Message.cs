namespace SonyVoLTE.Core;

/// <summary>
/// 화면의 언어로 만들 문구. 문자열로 굳히지 않고 넘겨 언어를 바꾸면 다시 만들 수 있게 한다.
/// </summary>
/// <param name="Args">자리 표시자의 값. 값도 번역할 문구이면 <see cref="Message"/>를 넣는다.</param>
public sealed record Message(string Key, IReadOnlyDictionary<string, object>? Args = null);
