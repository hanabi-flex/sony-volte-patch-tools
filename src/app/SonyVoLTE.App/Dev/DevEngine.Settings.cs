using System.Globalization;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 설정의 대본. <c>settings=</c>의 값은 <c>locked-noadb</c>처럼 이을 수 있다.
/// <list type="bullet">
/// <item><c>slow</c>, <c>error</c>: 버전 조회가 끝나지 않음, 실패</item>
/// <item><c>locked</c>: 다른 프로세스의 작업 중</item>
/// <item><c>noadb</c>: ADB가 설치되지 않음</item>
/// <item><c>damaged</c>: Magisk APK가 손상됨</item>
/// <item><c>newflasher</c>, <c>nozip</c>, <c>badzip</c>: 고른 newflasher의 zip을 쓸 수 있음, 없어짐, 맞지 않음. 없으면 고르지 않았다</item>
/// <item><c>nocli</c>: CLI 파일과 스킬 폴더가 없음</item>
/// <item><c>mismatch</c>: CLI와 프로그램의 버전이 다름</item>
/// <item><c>nofolders</c>: 저장 위치의 폴더가 아직 없음</item>
/// <item><c>nolicense</c>: 라이선스 문서가 없음</item>
/// </list>
/// 기타 도구도 newflasher의 상태를 여기서 고르며 기본값은 <c>newflasher</c>이고 고르지 않은 상태는 <c>nonewflasher</c>다.
/// <c>check=</c>은 고른 파일의 검사 결과, <c>clear=</c>는 캐시 비우기의 결과다. 엔진의 이유 코드나 <c>slow</c>를 쓴다.
/// </summary>
internal static partial class DevEngine
{
    private static readonly string[] Settings = (DevOptions.Read("settings") ?? string.Empty).Split('-');
    private static readonly string Check = DevOptions.Read("check") ?? "ok";
    private static readonly string Clear = DevOptions.Read("clear") ?? "ok";
    private static bool _isAdbReset;

    private static object _newflasher = Settings switch
    {
        _ when Settings.Contains("nozip") => NewflasherTool("missing"),
        _ when Settings.Contains("badzip") => NewflasherTool("invalid"),
        _ when Settings.Contains("newflasher") || (DevOptions.Page == AppPage.Tools && !Settings.Contains("nonewflasher")) =>
            NewflasherTool("ok", "58"),
        _ => new { id = "newflasher", path = (string?)null, version = (string?)null, state = "none" },
    };

    public static bool HasFile(string path) => Path.GetFileName(path) is "LICENSE" or "THIRD-PARTY-NOTICES.txt"
        ? !Settings.Contains("nolicense")
        : !Settings.Contains("nofolders");

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunSettings(ScriptedSession session) => session.Command switch
    {
        "version" => VersionAsync(session),
        "config show" => ConfigAsync(session),
        "config set" when session.Arguments.Any(argument => argument.StartsWith("tools.", StringComparison.Ordinal)) => SetToolAsync(session),
        "patches cache clear" => ClearCacheAsync(session),
        "update check" => CheckAppAsync(session),
        "update install" => InstallAppAsync(session),
        _ => null,
    };

    private static async Task VersionAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Settings.Contains("slow") ? 60 : 0.3);
        if (Settings.Contains("error"))
        {
            session.Result(1, "timeout");
            return;
        }

        const string folder = @"C:\SonyVoLTE\";
        var hasAdb = !Settings.Contains("noadb") && !_isAdbReset;
        var hasCli = !Settings.Contains("nocli");
        var isDamaged = Settings.Contains("damaged");
        session.Result(0, data: new
        {
            app = "1.0.0",
            engine = "1.0.0",
            cli = "1.0.0",
            compatible = !Settings.Contains("mismatch"),
            cliPath = hasCli ? folder + @"cli\sonyvolte.exe" : null,
            skillPath = hasCli ? folder + @"skills\sony-volte" : null,
            tools = new object[]
            {
                Tool("adb", folder + @"data\tools\platform-tools\adb.exe", hasAdb ? "1.0.41" : null, hasAdb ? "ok" : "missing"),
                Tool("efstools", folder + @"util\EfsTools\EfsTools.exe", "0.14"),
                _newflasher,
                Tool("magisk", @"D:\Android\Magisk-30.7(30700).apk", isDamaged ? null : "30.7 (30700)", isDamaged ? "invalid" : "ok"),
            },
        });

        static object Tool(string id, string path, string? version, string state = "ok") => new { id, path, version, state };
    }

    private static async Task ConfigAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.2);
        session.Result(0, data: new
        {
            values = new[] { "adb", "efstools", "newflasher", "magisk" }
                .Select(id => new
                {
                    key = $"tools.{id}",
                    value = string.Empty,
                    isDefault = id == "newflasher" ? !Settings.Any(name => name is "newflasher" or "nozip" or "badzip") : id != "magisk",
                }).ToArray(),
            locks = Settings.Contains("locked") ? new[] { new { target = "dependencies", task = "deps.install", startedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) } } : [],
        });
    }

    private static async Task SetToolAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Check == "slow" ? 60 : 1);
        var (key, value) = (session.Arguments[^2], session.Arguments[^1]);
        if (Check is not ("ok" or "slow"))
        {
            session.Result(Check is "file-missing" or "tool-invalid" or "fastboot-missing" ? 5 : 1, Check);
            return;
        }

        _isAdbReset |= key == "tools.adb" && value.Length == 0;
        var version = "1.0.40";
        if (key == "tools.newflasher")
        {
            version = value.Contains("v58", StringComparison.Ordinal) ? "58" : null;
            _newflasher = value.Length == 0
                ? new { id = "newflasher", path = (string?)null, version, state = "none" }
                : new { id = "newflasher", path = (string?)value, version, state = "ok" };
        }

        session.Result(0, data: new { values = new[] { new { key, value, isDefault = value.Length == 0, version } } });
    }

    /// <summary><c>newversion=available|manual|slow|이유 코드</c>. 생략하면 최신 버전이다.</summary>
    private static async Task CheckAppAsync(ScriptedSession session)
    {
        var state = DevOptions.Read("newversion") ?? "latest";
        await DelayOrCancelAsync(session, state == "slow" ? 60 : 0.5);
        if (state is not ("latest" or "available" or "manual"))
        {
            session.Result(1, state);
            return;
        }

        session.Result(0, data: new
        {
            current = App.Version,
            latest = state == "latest" ? App.Version : "1.0",
            isAvailable = state != "latest",
            url = "https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0",
            bytes = 131072000,
            canInstall = state == "available",
            isReplacing = false,
        });
    }

    /// <summary><c>install=slow|이유 코드</c>. 생략하면 앱을 닫는 데까지 간다. 파일은 바꾸지 않는다.</summary>
    private static async Task InstallAppAsync(ScriptedSession session)
    {
        var ending = DevOptions.Read("install") ?? "ok";
        var cancelled = WatchCancelAsync(session);
        session.StepStart("download", "read", "common.step.update.download", new { version = "1.0" });
        for (var value = 0.0; value <= 1; value += 0.05)
        {
            session.Progress("download", value);
            await Task.WhenAny(cancelled, session.Delay(ending == "slow" && value >= 0.4 ? 60 : 0.1));
            if (cancelled.IsCompleted)
            {
                session.Result(4, cancelRequested: true);
                return;
            }
        }

        session.StepEnd("download", "read");
        session.StepStart("prepare", "read", "common.step.update.prepare");
        await session.Delay(1.5);
        session.StepEnd("prepare", "read");
        if (ending is "ok" or "slow")
        {
            session.Result(0, data: new { isReplacing = true });
        }
        else
        {
            session.Result(1, ending);
        }
    }

    private static object NewflasherTool(string state, string? version = null) =>
        new { id = "newflasher", path = @"D:\Download\newflasher_v58.zip", version, state };

    private static async Task ClearCacheAsync(ScriptedSession session)
    {
        await session.Delay(Clear == "slow" ? 60 : 1.5);
        if (Clear is "ok" or "slow")
        {
            session.Result(0);
        }
        else
        {
            session.Result(1, Clear);
        }
    }
}
