using System.Text.Json;
using System.Text.RegularExpressions;

namespace SonyVoLTE.Core;

/// <summary><c>lang\*.json</c> 파일 하나(STYLE_GUIDE '다중 언어'의 번역 파일 규칙).</summary>
public sealed partial record LanguageFile(string Locale, string DisplayName, IReadOnlyDictionary<string, string> Strings)
{
    public const int SupportedFormatVersion = 1;

    /// <summary>규칙에 맞지 않거나 읽을 수 없으면 null. 이런 파일은 언어 목록에서 뺀다.</summary>
    public static LanguageFile? TryLoad(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;

            var locale = root.GetProperty("locale").GetString();
            var displayName = root.GetProperty("displayName").GetString();
            if (root.GetProperty("formatVersion").GetInt32() != SupportedFormatVersion
                || locale is null
                || !LocalePattern().IsMatch(locale)
                || !string.Equals(locale, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(displayName))
            {
                return null;
            }

            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in root.GetProperty("strings").EnumerateObject())
            {
                // 문자열이 아니거나 빈 값은 빠진 키로 보고 en-US로 표시한다.
                if (entry.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.Value.GetString()))
                {
                    strings[entry.Name] = entry.Value.GetString()!;
                }
            }

            return new LanguageFile(locale, displayName, strings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial Regex LocalePattern();
}
