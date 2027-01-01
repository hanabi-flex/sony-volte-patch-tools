using System.ComponentModel;
using System.Diagnostics;

namespace SonyVoLTE.Core.Engine;

/// <summary>
/// <c>data\work\</c>에 남은 작업별 폴더와 <c>data\backup\</c>의 완성되지 않은 백업, 끝난 업데이트가 <c>data\update\</c>에 남긴 파일을
/// 지운다(gui-planning '앱 데이터 위치', '모뎀 데이터 백업', '프로그램 업데이트').
/// </summary>
public static class WorkFolder
{
    /// <summary>앱이 닫힌 뒤에 할 교체를 적은 파일. 있으면 <c>data\update\</c>를 지우지 않는다.</summary>
    internal const string UpdatePlan = "apply.json";

    /// <summary>엔진이 작업마다 만드는 폴더의 이름. 바로 아래의 파일은 변환한 이미지라 지우지 않는다.</summary>
    private const string JobFolders = "job-*";

    /// <summary>네 파티션을 모두 확인한 뒤에 쓰는 목록. 이 파일이 없으면 완성되지 않은 백업이다.</summary>
    private const string BackupList = "backup.json";

    /// <summary>완성되지 않은 백업에 있을 수 있는 파일. 다른 것이 있으면 사용자가 넣은 것이라 지우지 않는다.</summary>
    private static readonly string[] BackupFiles = ["fsc.img", "fsg.img", "modemst1.img", "modemst2.img"];

    /// <summary>작업별 폴더의 파일을 쓰는 도구. 엔진이 갑자기 끝난 뒤에도 남아 있을 수 있다.</summary>
    private const string Tool = "EfsTools";

    /// <summary>
    /// 앞선 실행이 남긴 폴더를 다른 스레드에서 지운다. 엔진을 처음 시작하기 전에 불러야 한다.
    /// </summary>
    /// <param name="data">앱 폴더의 <c>data</c> 폴더.</param>
    /// <param name="isInUse">폴더를 쓰는 프로세스가 있거나 있는지 알 수 없으면 true.</param>
    public static Task DeleteLeftovers(string data, Func<bool> isInUse)
    {
        // 목록을 먼저 만들어야 그 뒤에 시작한 엔진의 폴더가 들어가지 않는다. 프로세스는 남은 폴더가 있을 때만 찾는다.
        List<string> leftovers =
        [
            .. Find(Path.Combine(data, "work"), JobFolders),
            .. Find(Path.Combine(data, "backup"), "*").Where(IsUnfinishedBackup),
            .. Find(data, "update").Where(folder => !File.Exists(Path.Combine(folder, UpdatePlan))),
        ];
        return leftovers.Count == 0 || isInUse() ? Task.CompletedTask : Task.Run(() => leftovers.ForEach(Delete));
    }

    /// <param name="engine">엔진 실행 파일의 이름. 앱과 이름이 같을 수 있어 이 프로세스는 빼고 본다.</param>
    public static bool IsInUse(string engine)
    {
        try
        {
            string[] names = [Path.GetFileNameWithoutExtension(engine), Tool];
            return Process.GetProcesses().Any(process => process.Id != Environment.ProcessId
                && names.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return true;
        }
    }

    private static List<string> Find(string folder, string pattern)
    {
        try
        {
            // 링크는 엔진이 만든 것이 아니다.
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
            var parent = new DirectoryInfo(folder);
            return parent.Exists && !parent.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? [.. Directory.EnumerateDirectories(folder, pattern, options)]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsUnfinishedBackup(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFileSystemInfos().All(entry => entry is FileInfo
                && (BackupFiles.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                    || (entry.Name.StartsWith($"{BackupList}.", StringComparison.OrdinalIgnoreCase)
                        && entry.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Delete(string folder)
    {
        try
        {
            Delete(new DirectoryInfo(folder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 다른 프로그램이 열고 있다. 다음에 앱을 시작할 때 다시 지운다.
        }
    }

    /// <summary>링크는 링크만 지운다. <c>Directory.Delete</c>의 재귀 삭제는 정션이 있으면 관리자 권한 없이 실패한다.</summary>
    private static void Delete(DirectoryInfo folder)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo child && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Delete(child);
            }
            else
            {
                entry.Delete();
            }
        }

        folder.Delete();
    }
}
