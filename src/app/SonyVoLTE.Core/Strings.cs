using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SonyVoLTE.Core;

/// <summary>
/// 현재 언어의 문구를 키로 찾는다. XAML은 <c>{x:Bind Strings.Get('키'), Mode=OneWay}</c>로 묶고,
/// 언어를 바꾸면 <see cref="PropertyChanged"/>가 모든 묶음을 다시 계산하게 한다.
/// </summary>
public sealed partial class Strings : INotifyPropertyChanged
{
    /// <summary>설정 <c>language</c>에서 Windows 표시 언어를 따른다는 값.</summary>
    public const string SystemLanguage = "system";

    private readonly LanguageCatalog _catalog;
    private readonly CultureInfo _systemCulture;
    private readonly LanguageFile? _fallback;
    private LanguageFile? _current;

    public Strings(LanguageCatalog catalog, CultureInfo systemCulture, string language)
    {
        _catalog = catalog;
        _systemCulture = systemCulture;
        _fallback = catalog.Find(LanguageCatalog.DefaultLocale);
        Apply(language);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LanguageCatalog Catalog => _catalog;

    /// <summary>고른 값. <c>system</c>이거나 언어 코드다.</summary>
    public string Language { get; private set; } = SystemLanguage;

    /// <summary>지금 화면에 쓰는 언어 코드.</summary>
    public string Locale => _current?.Locale ?? LanguageCatalog.DefaultLocale;

    public void SetLanguage(string language)
    {
        Apply(language);

        // 이름이 빈 알림은 이 객체에서 읽은 모든 값이 바뀌었다는 뜻이다. 함수 묶음도 다시 계산된다.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>빠진 키와 자리 표시자가 en-US와 다른 문구는 en-US 값으로, 그것도 없으면 키를 그대로 돌려준다.</summary>
    public string Get(string key)
    {
        string? fallback = null;
        _fallback?.Strings.TryGetValue(key, out fallback);
        if (_current is not null
            && _current.Strings.TryGetValue(key, out var text)
            && (fallback is null || ReferenceEquals(_current, _fallback) || HasSamePlaceholders(text, fallback)))
        {
            return text;
        }

        return fallback ?? key;
    }

    /// <summary>
    /// 자리 표시자를 이름으로 바꿔 넣는다. 값을 주지 않은 자리는 그대로 둔다.
    /// 값이 <see cref="Message"/>이면 그 문구도 지금 언어로 만들어 넣는다.
    /// </summary>
    public string Format(string key, IReadOnlyDictionary<string, object> args) =>
        Placeholder().Replace(Get(key), match => args.GetValueOrDefault(match.Groups[1].Value) switch
        {
            null => match.Value,
            Message message => Format(message),
            var value => value.ToString() ?? string.Empty,
        });

    public string Format(Message message) =>
        message.Args is { } args ? Format(message.Key, args) : Get(message.Key);

    /// <summary>자리 표시자가 하나인 문구를 XAML에서 바로 묶을 때 쓴다.</summary>
    public string Format(string key, string name, string value) =>
        Format(key, new Dictionary<string, object> { [name] = value });

    /// <summary>이 PC의 시각을 고른 언어의 짧은 날짜와 24시간제로 적는다(STYLE_GUIDE '다중 언어').</summary>
    public string DateTime(DateTimeOffset time)
    {
        var local = time.LocalDateTime;
        return $"{ShortDate(local)} {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>이 PC의 날짜만. 작업 기록의 날짜 묶음이 쓴다.</summary>
    public string Date(DateTimeOffset time) => ShortDate(time.LocalDateTime);

    /// <summary>초까지 적은 시각. 작업 기록의 상세가 쓴다.</summary>
    public string DateTimeWithSeconds(DateTimeOffset time)
    {
        var local = time.LocalDateTime;
        return $"{ShortDate(local)} {local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
    }

    /// <summary>걸린 시간(V06-01 '실행 위치와 소요 시간 문구'). 1초 미만은 0초로 적는다.</summary>
    public string Duration(TimeSpan time)
    {
        var (key, args) = time switch
        {
            { TotalMinutes: < 1 } => ("history.duration.seconds", Args(("seconds", Math.Max(0, time.Seconds)))),
            { TotalHours: < 1 } => ("history.duration.minutes", Args(("minutes", time.Minutes), ("seconds", time.Seconds))),
            _ => ("history.duration.hours", Args(("hours", (int)time.TotalHours), ("minutes", time.Minutes))),
        };
        return Format(key, args);

        static Dictionary<string, object> Args(params (string Name, int Value)[] values) =>
            values.ToDictionary(value => value.Name, value => (object)value.Value);
    }

    /// <summary>파일 크기. 단위는 번역하지 않는다.</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var value = (double)bytes;
        var unit = 0;

        // 1023.95처럼 반올림하면 1024.0이 되는 값도 다음 단위로 적는다.
        while (unit < units.Length - 1 && Math.Round(value, 1) >= 1024)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.0} {units[unit]}");
    }

    private string ShortDate(DateTime local)
    {
        if (string.Equals(Locale, "ko-KR", StringComparison.OrdinalIgnoreCase))
        {
            return local.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
        }

        try
        {
            return local.ToString("d", CultureInfo.GetCultureInfo(Locale));
        }
        catch (CultureNotFoundException)
        {
            // 사용자가 더한 언어 파일의 코드를 Windows가 모를 수 있다.
            return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    private void Apply(string language)
    {
        // 지정한 언어 파일이 없어졌으면 시스템 언어로 표시한다.
        var chosen = language == SystemLanguage ? null : _catalog.Find(language);
        Language = chosen?.Locale ?? SystemLanguage;
        _current = chosen ?? _catalog.ResolveSystem(_systemCulture);
    }

    private static bool HasSamePlaceholders(string text, string reference) =>
        Names(text).SetEquals(Names(reference));

    private static HashSet<string> Names(string text) =>
        [.. Placeholder().Matches(text).Select(match => match.Groups[1].Value)];

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Placeholder();
}
