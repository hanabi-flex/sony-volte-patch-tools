using System.Globalization;
using System.Text;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 작업 기록과 지원용 로그의 대본. <c>history=</c>의 값은 다음과 같고 <c>-</c>로 이을 수 있다.
/// <list type="bullet">
/// <item><c>empty</c>: 기록 없음. <c>error</c>: 기록 폴더를 읽지 못함. <c>retry</c>: 처음 한 번만 읽지 못함</item>
/// <item><c>slow</c>, <c>slowshow</c>: 목록이나 상세의 조회가 끝나지 않음</item>
/// <item><c>many</c>: 기록 400건</item>
/// </list>
/// <c>outcome=</c>은 맨 위 기록의 결과(<c>done</c>, <c>partial</c>, <c>failed</c>, <c>cancelled</c>, <c>action-needed</c>,
/// <c>interrupted</c>, 읽지 못하는 <c>broken</c>), <c>export=wizard</c>는 결과 화면에서 패치 전체를 내보내려고 연 때,
/// <c>preview=</c>는 미리보기의 결과(<c>slow</c>, <c>error</c>, 처음 한 번만 실패하는 <c>retry</c>, 줄이 많은 <c>long</c>)다.
/// 저장은 <c>desktop=fail</c>이면 실패하고, 아니면 파일을 만들지 않고 성공한 것으로 한다.
/// </summary>
internal static partial class DevEngine
{
    private static readonly string[] Log = (DevOptions.Read("history") ?? string.Empty).Split('-');
    private static readonly string TopOutcome = DevOptions.Read("outcome") ?? "done";
    private static readonly string Preview = DevOptions.Read("preview") ?? "ok";
    private static int _listFailures;
    private static int _previewFailures;
    private static readonly List<NewRecord> NewRecords = [];

    /// <summary>결과 화면이 넘길 이동 인자.</summary>
    public static HistoryExportRequest? ExportRequest { get; } = DevOptions.Read("export") == "wizard"
        ? new HistoryExportRequest([Id(4), Id(3), Id(2), Id(1)], AppPage.Wizard, new WizardReturnTarget(0, string.Empty))
        : null;

    /// <summary>파일을 만들지 않는다.</summary>
    public static void CopyFile(string source, string target)
    {
        if (DevOptions.Read("desktop") == "fail")
        {
            throw new IOException(target);
        }
    }

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunHistory(ScriptedSession session) => session.Command switch
    {
        "history list" => ListHistoryAsync(session),
        "history show" => ShowHistoryAsync(session),
        "history export" => ExportHistoryAsync(session),
        "history finish" => FinishHistoryAsync(session),
        _ => null,
    };

    /// <summary>마법사의 명령이 쓰는 작업 기록. 실제 엔진처럼 새로 만들거나 이어 쓰고, 만든 기록은 목록에도 보인다.</summary>
    private static string? HistoryOf(ScriptedSession session) => ArgumentOf(session, "history") switch
    {
        null or "none" => null,
        "new" => NewRecords.Find(record => record.Session == session)?.Id
            ?? AddRecord(ArgumentOf(session, "task")!, ArgumentOf(session, "source")!, session),
        var id => id,
    };

    private static string AddRecord(string task, string source, ScriptedSession? session = null)
    {
        var id = Id(Records().Length);
        NewRecords.Add(new NewRecord(id, task, source, session));
        return id;
    }

    private static async Task FinishHistoryAsync(ScriptedSession session)
    {
        await session.Delay(0.1);
        if (NewRecords.Find(record => session.Arguments.Contains(record.Id)) is { } record)
        {
            record.Outcome = ArgumentOf(session, "outcome");
            record.Seconds = (int)(DateTimeOffset.Now - record.Start).TotalSeconds;
        }

        session.Result(0);
    }

    private static string Id(int index) => $"20261219T06{59 - (index % 60):00}00Z-{index:x6}";

    /// <summary>시안과 같은 목록에 앱을 연 뒤 만든 기록을 이은 것. 날짜는 여는 날에 맞춘다.</summary>
    private static (string Task, DateTimeOffset Start, int Seconds, string Source, string? Outcome)[] Records()
    {
        var today = new DateTimeOffset(DateTime.Today);
        (string, DateTimeOffset, int, string, string?)[] records =
        [
            ("unroot", At(0, 15, 30, 12), 102, "wizard", TopOutcome == "broken" ? "done" : TopOutcome),
            ("unroot", At(0, 15, 12, 40), 58, "wizard", "partial"),
            ("efs", At(0, 14, 48, 5), 312, "wizard", "done"),
            ("root", At(1, 21, 5, 0), 245, "wizard", "done"),
            ("unlock", At(1, 20, 31, 0), 96, "wizard", "done"),
            ("deps.install", At(3, 19, 2, 0), 181, "deps", "action-needed"),
            ("adv.flash", At(3, 18, 40, 0), 21, "adv", "failed"),
            ("adv.efs", At(4, 11, 20, 0), 0, "adv", "interrupted"),
            ("tools.apk", At(4, 11, 2, 0), 14, "tools", "cancelled"),
            ("patches.update", At(4, 10, 55, 0), 9, "home", "done"),
            ("cli", At(9, 9, 12, 0), 4000, "cli", "done"),
            ("tools.shizuku", At(9, 8, 40, 0), 12, "tools", "done"),
            ("efs.pixelims", At(9, 8, 20, 0), 41, "wizard", "done"),
            ("tools.pixelims", At(9, 8, 10, 0), 25, "tools", "failed"),
            ("adv.reboot", At(12, 22, 1, 0), 33, "adv", "done"),
            ("lock", At(12, 21, 20, 0), 74, "wizard", "done"),
        ];
        if (Log.Contains("many"))
        {
            records = [.. Enumerable.Range(0, 400).Select(index => records[index % records.Length] with { Item2 = today.AddHours(8 - (index * 5)) })];
        }

        return [.. records, .. NewRecords.Select(record => (record.Task, record.Start, record.Seconds, record.Source, record.Outcome))];

        DateTimeOffset At(int days, int hour, int minute, int second) =>
            today.AddDays(-days) + new TimeSpan(hour, minute, second);
    }

    private static object Fields(int index)
    {
        var (task, start, seconds, source, outcome) = Records()[index];
        return new
        {
            id = Id(index),
            task,
            taskArgs = task == "cli" ? new { command = "device reboot" } : null,
            source,
            startedAt = start.ToString("O", CultureInfo.InvariantCulture),
            endedAt = outcome is null or "interrupted" ? null : start.AddSeconds(seconds).ToString("O", CultureInfo.InvariantCulture),
            outcome,
        };
    }

    private static async Task ListHistoryAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Log.Contains("slow") ? 60 : 0.3);
        if (Log.Contains("error") || (Log.Contains("retry") && _listFailures++ == 0))
        {
            session.Result(1, "history-unreadable", args: new { cause = "folder" });
            return;
        }

        session.Result(0, data: new
        {
            records = Log.Contains("empty") ? [] : Enumerable.Range(0, Records().Length).Select(Fields).ToArray(),
            unreadable = 0,
        });
    }

    private static async Task ShowHistoryAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Log.Contains("slowshow") ? 60 : 0.2);
        var index = Convert.ToInt32(session.Arguments[^1][^6..], 16);
        if (index == 0 && TopOutcome == "broken")
        {
            session.Result(1, "history-unreadable");
            return;
        }

        var (task, start, seconds, source, outcome) = Records()[index];
        const string image = "init_boot_X-FLASH-ALL-C93B.img";
        const string flash = $"fastboot flash init_boot_b \"{image}\"";
        session.Result(0, data: new
        {
            formatVersion = 1,
            id = Id(index),
            task,
            taskArgs = task == "cli" ? new { command = "device reboot" } : null,
            source,
            startedAt = start.ToString("O", CultureInfo.InvariantCulture),
            endedAt = outcome is null or "interrupted" ? null : start.AddSeconds(seconds).ToString("O", CultureInfo.InvariantCulture),
            outcome,
            exitCode = outcome switch
            {
                "done" => 0,
                "failed" => 1,
                "partial" => 2,
                "action-needed" => 3,
                "cancelled" => 4,
                _ => (int?)null,
            },
            device = source is "deps" or "home" ? null : new { model = "Xperia 1 VI", maskedSerial = "QV71••••A2", build = "69.1.A.2.78" },
            versions = new { app = "1.0-beta1", engine = "1.0-beta1" },
            inputs = Inputs(),
            steps = Steps(),
            error = outcome switch
            {
                "done" => null,
                "interrupted" => new { stepId = "slot-b", command = flash, output = Array.Empty<string>(), messageKey = (string?)null, messageArgs = (object?)null },
                "cancelled" => new { stepId = "slot-b", command = flash, output = Array.Empty<string>(), messageKey = (string?)null, messageArgs = (object?)null },
                _ => new
                {
                    stepId = "slot-b",
                    command = flash,
                    output = new[] { "Sending 'init_boot_b' (8192 KB)                    OKAY [  0.203s]", "FAILED (remote: 'Flashing failed')" },
                    messageKey = (string?)"common.flash.partial.body",
                    messageArgs = (object?)new { partition = "init_boot" },
                },
            },
        });

        object Inputs() => task switch
        {
            "efs" or "adv.efs" => new { sim1 = "SKT/sim1/", sim2 = "KT/sim2/", source = "Xperia_KR_EFS_REPO · 261111-1425 · 1a2b3c4" },
            "efs.pixelims" or "tools.pixelims" => new { shizukuVersion = "13.5.4", pixelImsVersion = "1.3.2" },
            // .NET과 UnSIN은 이전 버전의 기록에만 있다. 목록에서 뺀 항목도 이름으로 보이는지 본다.
            "deps.install" => new { items = new[] { "deps.item.driver.name", "deps.item.dotnet.name", "deps.item.adb.name", "deps.item.unsin.name" } },
            "patches.update" => new { source = "Xperia_KR_EFS_REPO · 261111-1425 · 1a2b3c4" },
            _ => new { partition = "init_boot", file = image },
        };

        object[] Steps() =>
        [
            Step("fastboot", "common.step.reboot.fastboot", null, "done"),
            Step("slot-a", "common.step.flash", new { partition = "init_boot_a" }, "done"),
            Step("slot-b", "common.step.flash", new { partition = "init_boot_b" }, outcome switch
            {
                "done" => "done",
                "cancelled" => "skipped",
                "interrupted" => "started",
                "action-needed" => "usercheck",
                _ => "failed",
            }),
            Step("reboot", "common.step.reboot.system", null, outcome switch
            {
                "done" => "done",
                "cancelled" => "skipped",
                _ => null,
            }),
        ];

        static object Step(string id, string nameKey, object? args, string? status) => new { id, nameKey, args, kind = "write", status };
    }

    private static async Task ExportHistoryAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, Preview == "slow" ? 60 : 0.8);
        if (Preview == "error" || (Preview == "retry" && _previewFailures++ == 0))
        {
            session.Result(1, "save-failed");
            return;
        }

        var path = ArgumentOf(session, "output")!;
        var text = new StringBuilder("SONY VoLTE Patch Tools 지원용 로그\n앱 1.0-beta1 · 엔진 1.0-beta1\n내보낸 시각 2026.12.19 15:34:05\n");
        if (session.Arguments.Contains("--include-env"))
        {
            text.Append("Windows 11 24H2 x64 · ADB 1.0.41 · EFS Tools 0.14.1\n");
        }

        foreach (var id in session.Arguments.SkipWhile(argument => argument != "--json").Skip(1).TakeWhile(argument => !argument.StartsWith("--", StringComparison.Ordinal)))
        {
            text.Append(
                $"""

                VoLTE 패치 · 언루팅 ({id})
                결과 일부 적용 · 종료 코드 2 · 2026.12.19 15:12:40 · 58초
                기기 Xperia 1 VI · QV71••••A2 · 69.1.A.2.78

                Fastboot 모드로 재부팅 · 완료
                init_boot_a 기록 · 완료
                init_boot_b 기록 · 실패

                15:12:41 명령어: adb reboot fastboot
                15:13:20 명령어: fastboot flash init_boot_b "init_boot_X-FLASH-ALL-C93B.img"
                15:13:22 출력: FAILED (remote: 'Flashing failed')

                """.ReplaceLineEndings("\n"));
        }

        for (var line = 1; Preview == "long" && line <= 5000; line++)
        {
            text.Append(CultureInfo.InvariantCulture, $"15:14:00 출력: {line}: /nv/item_files/ims/example_{line} 0123456789abcdef\n");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text.ToString());
        session.Result(0);
    }

    /// <summary>앱을 연 뒤 만든 기록. <see cref="Outcome"/>은 기록을 닫을 때 정해진다.</summary>
    private sealed class NewRecord(string id, string task, string source, ScriptedSession? session)
    {
        public string Id { get; } = id;

        public string Task { get; } = task;

        public string Source { get; } = source;

        /// <summary>기록을 만든 명령.</summary>
        public ScriptedSession? Session { get; } = session;

        public DateTimeOffset Start { get; } = DateTimeOffset.Now;

        public int Seconds { get; set; }

        public string? Outcome { get; set; }
    }
}
