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

        App.Instance = instance;
        XamlGeneratedProgram.XamlGeneratedMain();
        return 0;
    }
}
