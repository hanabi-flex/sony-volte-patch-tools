using System.Globalization;

namespace SonyVoLTE.Core.Tests;

/// <summary>배포할 언어 파일을 읽은 문자열.</summary>
internal static class Shipped
{
    public static Strings Strings(string locale) => new(
        LanguageCatalog.Load(Path.Combine(AppContext.BaseDirectory, "lang")), CultureInfo.GetCultureInfo(locale), locale);
}
