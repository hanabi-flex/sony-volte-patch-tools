using System.Globalization;

namespace SonyVoLTE.Core;

/// <summary>앱을 실행할 때마다 한 번 확인하고 알리는 것(V01-01). 앱에 하나다.</summary>
/// <param name="folder">실행 파일이 있는 앱 폴더.</param>
public sealed class AppStart(string folder)
{
    /// <summary>지금 동의 문구(<c>home.agree.body.*</c>)의 버전. 문구의 뜻을 바꾸면 올려 다시 동의를 받는다.</summary>
    public const string AgreementVersion = "1";

    public string Folder { get; private set; } = Path.TrimEndingDirectorySeparator(folder);

    /// <summary>앱을 시작할 때 <c>data</c> 폴더에 파일을 쓸 수 있었다. 실행하는 동안 다시 검사하지 않는다.</summary>
    public bool CanWriteFolder { get; private set; } = CanWrite(Path.Combine(folder, "data"));

    /// <summary>경로에 외부 도구가 실패할 수 있는 문자가 있다. 엔진의 <c>path-chars</c>와 같은 기준이다.</summary>
    public bool HasUnsafePath =>
        Folder.Any(character => !char.IsAsciiLetterOrDigit(character) && !@"\:._-".Contains(character));

    /// <summary>앱 폴더의 문제를 이번 실행에서 이미 알렸다. 둘 가운데 하나만 알리므로 함께 쓴다.</summary>
    public bool IsFolderNoticeShown { get; set; }

    public static bool IsAgreed(SettingsStore settings) => settings.Get("agreement.version") == AgreementVersion;

    /// <summary>동의 기록을 저장한다. 저장하지 못해도 <see cref="SettingsStore"/>가 이번 실행 동안 동의한 것으로 답한다.</summary>
    public static void Agree(SettingsStore settings) => settings.Set(
        ("agreement.acceptedAt", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
        ("agreement.version", AgreementVersion));

#if DEBUG
    /// <summary>확인용 화면에서 실제 앱 폴더 대신 보일 상황.</summary>
    public void Pretend(string folder, bool canWrite) => (Folder, CanWriteFolder) = (folder, canWrite);
#endif

    private static bool CanWrite(string data)
    {
        var isNew = !Directory.Exists(data);
        try
        {
            Directory.CreateDirectory(data);
            var path = Path.Combine(data, Path.GetRandomFileName());
            using var file = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.DeleteOnClose);
            file.WriteByte(0);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (isNew)
            {
                DeleteEmptyFolder(data);
            }
        }
    }

    private static void DeleteEmptyFolder(string path)
    {
        try
        {
            Directory.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 만들지 못했거나 그사이 엔진이 쓰기 시작했다.
        }
    }
}
