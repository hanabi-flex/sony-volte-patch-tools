using System.Globalization;

namespace SonyVoLTE.Core;

/// <summary>앱 폴더의 <c>lang\</c>에서 읽은 언어 목록과 시스템 언어 고르기.</summary>
public sealed class LanguageCatalog
{
    public const string DefaultLocale = "en-US";

    private static readonly string[] BuiltIn = ["ko-KR", "en-US", "ja-JP"];

    private LanguageCatalog(IReadOnlyList<LanguageFile> languages) => Languages = languages;

    /// <summary>기본 제공 언어가 먼저, 사용자가 추가한 언어가 표시 이름순으로 뒤에 온다.</summary>
    public IReadOnlyList<LanguageFile> Languages { get; }

    public static LanguageCatalog Load(string folder)
    {
        string[] paths;
        try
        {
            paths = Directory.GetFiles(folder, "*.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            paths = [];
        }

        return new LanguageCatalog([.. paths
            .Select(LanguageFile.TryLoad)
            .OfType<LanguageFile>()
            .OrderBy(file => BuiltInOrder(file.Locale))
            .ThenBy(file => file.DisplayName, StringComparer.InvariantCultureIgnoreCase)]);
    }

    public LanguageFile? Find(string locale) =>
        Languages.FirstOrDefault(file => string.Equals(file.Locale, locale, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Windows 표시 언어에 맞는 언어. 같은 지역이 없으면 가장 가까운 같은 언어를, 그것도 없으면 en-US를 쓴다.
    /// </summary>
    public LanguageFile? ResolveSystem(CultureInfo culture)
    {
        for (var current = culture; current.Name.Length > 0; current = current.Parent)
        {
            var match = Find(current.Name)
                ?? Languages.FirstOrDefault(file => IsSameOrChild(file.Locale, current.Name));
            if (match is not null)
            {
                return match;
            }
        }

        return Find(DefaultLocale);
    }

    private static bool IsSameOrChild(string locale, string ancestor)
    {
        try
        {
            for (var current = CultureInfo.GetCultureInfo(locale); current.Name.Length > 0; current = current.Parent)
            {
                if (string.Equals(current.Name, ancestor, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (CultureNotFoundException)
        {
        }

        return false;
    }

    private static int BuiltInOrder(string locale)
    {
        var index = Array.FindIndex(BuiltIn, name => string.Equals(name, locale, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? BuiltIn.Length : index;
    }
}
