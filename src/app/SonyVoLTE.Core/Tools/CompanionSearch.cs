using System.Text.RegularExpressions;

namespace SonyVoLTE.Core.Tools;

/// <summary>Windows 설치 목록의 항목 하나. 없는 값은 null이다.</summary>
public sealed record InstalledProgram(string? DisplayName, string? DisplayIcon, string? InstallLocation);

/// <summary>설치 목록에서 Xperia Companion의 실행 파일을 찾는 규칙(V05-01의 기술 세부 'Xperia Companion').</summary>
public static partial class CompanionSearch
{
    private const string Name = "Sony Xperia Companion";
    private const string FileName = "Xperia Companion.exe";

    /// <param name="exists">파일이 있는지 본다.</param>
    /// <returns>실제로 있는 실행 파일의 경로. 없으면 null이다.</returns>
    public static string? Find(IEnumerable<InstalledProgram> programs, Func<string, bool> exists) =>
        programs
            .Where(program => string.Equals(program.DisplayName?.Trim(), Name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(Candidates)
            .FirstOrDefault(path => Path.IsPathFullyQualified(path) && exists(path));

    private static IEnumerable<string> Candidates(InstalledProgram program)
    {
        // 아이콘이 제거 프로그램 같은 다른 파일이면 실행하지 않는다.
        var icon = IconIndex().Replace(program.DisplayIcon ?? string.Empty, string.Empty).Trim().Trim('"');
        if (string.Equals(Path.GetFileName(icon), FileName, StringComparison.OrdinalIgnoreCase))
        {
            yield return icon;
        }

        if (program.InstallLocation?.Trim().Trim('"') is { Length: > 0 } folder)
        {
            yield return Path.Combine(folder, FileName);
        }
    }

    [GeneratedRegex(@",\s*-?\d+\s*$")]
    private static partial Regex IconIndex();
}
