using SonyVoLTE.Core;

namespace SonyVoLTE.App;

public static class Program
{
    [STAThread]
    public static int Main()
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            // 확인용 화면은 기기를 다루지 않으므로 여러 개를 함께 띄울 수 있다.
            XamlGeneratedProgram.XamlGeneratedMain();
            return 0;
        }
#endif
        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            // 이미 실행 중인 창을 앞으로 가져오게 하고 창을 열지 않고 끝낸다.
            return 0;
        }

        // 업데이트하다 멈췄으면 앱 폴더에 두 버전의 파일이 섞여 있을 수 있으므로 창을 열기 전에 이어서 한다.
        if (AppUpdate.Resume(Path.GetDirectoryName(Environment.ProcessPath)!, Environment.GetCommandLineArgs()))
        {
            return 0;
        }

        App.Instance = instance;
        XamlGeneratedProgram.XamlGeneratedMain();
        return 0;
    }
}
