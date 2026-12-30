using System.Security;
using Microsoft.Win32;
using SonyVoLTE.Core.Tools;

namespace SonyVoLTE.App;

/// <summary>Windows 설치 목록에서 Xperia Companion을 찾는다. 사용자별 목록을 먼저 보고 PC 전체의 64비트와 32비트 목록을 본다.</summary>
public sealed class XperiaCompanion : IXperiaCompanion
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public string? Find() => CompanionSearch.Find(
        [
            .. ReadPrograms(RegistryHive.CurrentUser, RegistryView.Default),
            .. ReadPrograms(RegistryHive.LocalMachine, RegistryView.Registry64),
            .. ReadPrograms(RegistryHive.LocalMachine, RegistryView.Registry32),
        ],
        File.Exists);

    private static List<InstalledProgram> ReadPrograms(RegistryHive hive, RegistryView view)
    {
        List<InstalledProgram> programs = [];
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(Uninstall);
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var program = Open(list!, name);
                if (program is not null)
                {
                    programs.Add(new InstalledProgram(
                        program.GetValue("DisplayName") as string,
                        program.GetValue("DisplayIcon") as string,
                        program.GetValue("InstallLocation") as string));
                }
            }
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            // 읽은 데까지만 쓴다.
        }

        return programs;
    }

    private static RegistryKey? Open(RegistryKey list, string name)
    {
        try
        {
            return list.OpenSubKey(name);
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            // 읽을 수 없는 항목 하나 때문에 나머지를 빠뜨리지 않는다.
            return null;
        }
    }
}
