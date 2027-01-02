namespace SonyVoLTE.Core.Tests;

internal static class TestFolder
{
    /// <summary>시험의 폴더를 지운다. 방금 끝낸 프로세스나 뒤에서 도는 확인이 파일을 놓을 때까지 2초쯤 기다린다.</summary>
    public static void Delete(string path)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception e) when (i < 20 && (e is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(100);
            }
        }
    }
}
