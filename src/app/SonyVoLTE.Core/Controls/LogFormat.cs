using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Controls;

/// <summary>로그 상자가 줄을 글로 만드는 규칙(STYLE_GUIDE '로그 상자').</summary>
public static class LogFormat
{
    /// <summary>줄머리의 문자열 키. 줄머리가 없는 줄은 null.</summary>
    public static string? PrefixKey(LogLineKind kind) => kind switch
    {
        LogLineKind.Command => "common.log.prefix.command",
        LogLineKind.Output => "common.log.prefix.output",
        LogLineKind.Check => "common.log.prefix.check",
        LogLineKind.Verdict => "common.log.prefix.verdict",
        _ => null,
    };

    /// <summary>줄머리를 뺀 본문. 도구가 여러 줄을 한 번에 냈으면 나눈다.</summary>
    public static IReadOnlyList<string> Body(LogLine line, Strings strings)
    {
        var text = line.Key is { } key
            ? line.Args is { } args ? strings.Format(key, args) : strings.Get(key)
            : line.Text ?? string.Empty;
        var lines = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

        // 아무 글자도 내지 않은 출력은 그리지 않는다.
        return line.Kind == LogLineKind.Output ? [.. lines.Where(part => !string.IsNullOrWhiteSpace(part))] : lines;
    }

    /// <summary>명령과 머리줄은 앞에 빈 줄을 하나 둔다. 맨 첫 줄과 머리줄 바로 다음은 붙인다.</summary>
    public static bool NeedsBlankBefore(LogLine? previous, LogLine line) =>
        previous is not null
        && (line.Kind == LogLineKind.Heading
            || (line.Kind == LogLineKind.Command && previous.Kind != LogLineKind.Heading));
}
