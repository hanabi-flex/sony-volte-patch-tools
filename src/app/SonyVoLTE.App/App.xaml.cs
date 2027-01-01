using System.Globalization;
using System.Reflection;
using Microsoft.UI.Xaml;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();

        // 앱 폴더는 실행 파일이 있는 폴더다(gui-planning '앱 데이터 위치'). 배포한 앱의 BaseDirectory는 그 안의 bin이다.
        var appFolder = Path.GetDirectoryName(Environment.ProcessPath)!;
        var settings = AppSettings.Load(appFolder);
        Strings = new Strings(
            LanguageCatalog.Load(Path.Combine(appFolder, "lang")),
            CultureInfo.CurrentUICulture,
            settings.GetString("language") ?? Strings.SystemLanguage);
        var launcher = FindEngine(appFolder);
        _ = (launcher as EngineLauncher)?.DeleteLeftoverWork();
        Engine = new EngineClient(launcher);
        AdbServer = (launcher as EngineLauncher)?.CreateAdbServer();
        Settings = new SettingsStore(settings, Engine);
        Dialogs = new DialogService(Engine, Strings);
        var restart = AppUpdate.ReadRestart(Environment.GetCommandLineArgs());
        Update = new AppUpdate(Engine, Version) { Restart = restart, IsNoticeShown = restart is not null };
        Profile = new ProfileCardViewModel(Engine, Settings, Strings, Dialogs.SelectLabTagAsync);
#if DEBUG
        if (IsDevelopment && Dev.DevOptions.Page is not null)
        {
            Desktop = new Dev.DevDesktop();
        }
#endif
        WizardContext = new WizardContext(Engine, Strings, Settings, new WizardSession(Engine), Dialogs, Navigator, Desktop)
        {
            Profile = Profile,
            Update = Update,
        };
        Startup = new AppStart(appFolder);
#if DEBUG
        if (IsDevelopment)
        {
            UnhandledException += (_, e) => Console.Error.WriteLine($"{e.Message}\n{e.Exception}");
            Links = new Dev.DevLinkOpener();
            Dev.DevEngine.Prepare(Settings);
        }
#endif
    }

    public static new App Current => (App)Application.Current;

    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    internal static SingleInstance? Instance { get; set; }

    public Strings Strings { get; }

    public EngineClient Engine { get; }

    /// <summary>시험용 엔진을 쓰면 null이다.</summary>
    public AdbServer? AdbServer { get; }

    public SettingsStore Settings { get; }

    public ILinkOpener Links { get; } = new LinkOpener();

    public IDesktop Desktop { get; } = new Desktop();

    public DialogService Dialogs { get; }

    /// <summary>메인과 EFS 패치가 함께 쓰는 EFS 프로필 카드.</summary>
    public ProfileCardViewModel Profile { get; }

    /// <summary>메인의 알림과 설정의 정보가 함께 쓰는 프로그램의 새 버전.</summary>
    public AppUpdate Update { get; }

    public Navigator Navigator { get; } = new();

    /// <summary>VoLTE 패치의 단계가 함께 쓰는 것. 단계 결과는 앱을 끝낼 때까지 남는다.</summary>
    public WizardContext WizardContext { get; }

    /// <summary>메인이 앱을 실행할 때마다 한 번 확인하는 것.</summary>
    public AppStart Startup { get; }

#if DEBUG
    /// <summary>확인용 화면으로 열었다. 기기와 네트워크 대신 시험용 엔진을 쓴다.</summary>
    internal static bool IsDevelopment { get; } = Environment.GetCommandLineArgs().Contains("dev");
#endif

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppFont.Apply(Resources);
        _window = new MainWindow(this);
        Instance?.OnActivationRequested(() => _window.DispatcherQueue.TryEnqueue(_window.BringToFront));
        _window.Activate();
    }

    private static IEngineLauncher FindEngine(string appFolder)
    {
#if DEBUG
        if (IsDevelopment)
        {
            return Dev.DevEngine.Create();
        }

        // 묶은 엔진이 없으면 저장소의 소스로 실행한다.
        if (!Directory.Exists(Path.Combine(appFolder, "cli")))
        {
            for (var folder = new DirectoryInfo(appFolder); folder is not null; folder = folder.Parent)
            {
                var source = Path.Combine(folder.FullName, "src", "engine");
                if (Directory.Exists(Path.Combine(source, "sonyvolte")))
                {
                    // CLI를 묶는 Python을 쓴다. 없으면 PC에 설치된 것을 쓴다.
                    var python = Path.Combine(folder.FullName, "build", "python", "3.12.16", "python.exe");
                    return EngineLauncher.ForSource(File.Exists(python) ? python : "python.exe", source, appFolder);
                }
            }
        }
#endif
        return EngineLauncher.ForApp(appFolder);
    }
}
