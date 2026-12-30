using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// EFS 패치의 대본.
/// <list type="bullet">
/// <item><c>verify=</c> <c>slow</c>, <c>mismatch</c>, <c>missing</c>, <c>crash</c>, <c>timeout</c>. 뒤의 둘은 처음 한 번만 그렇고 다시 시도하면 성공한다.</item>
/// <item><c>rootcheck=</c> <c>slow</c>, <c>denied</c>, <c>lost</c></item>
/// <item><c>efs=</c> <c>partial</c>, <c>fail</c>, <c>slow</c>, <c>open</c>(진단 포트가 이미 열려 있음),
/// <c>guide</c>(USB 연결 모드를 직접 바꾸라는 안내 뒤에 포트가 열림), <c>different</c>(다시 읽은 내용이 다른 파일이 있음), <c>crash</c>, <c>unsaved</c>,
/// <c>backup</c>, <c>diag</c>, <c>diagmultiple</c>, <c>diagopen</c>(마지막 SIM에서 진단 포트를 열지 못함. SIM을 둘 고르면 일부 적용), <c>root</c>, <c>timeout</c>, <c>lost</c>, <c>locked</c>, <c>history</c>, <c>tool</c>,
/// 재확인 실패는 <c>serial</c>, <c>file</c>, <c>commit</c>, <c>mode</c>. 처음 한 번만 그렇고 다시 시도하면 성공한다.</item>
/// <item><c>reconnect=</c> <c>wait</c>, <c>detached</c>, <c>other</c>에서 멈춘다.</item>
/// <item><c>volte=</c> <c>fail</c>, <c>root</c>, <c>timeout</c>, <c>slow</c>, <c>nowait</c>(재감지 실패), <c>diagreset</c>, <c>serial</c>, <c>crash</c></item>
/// <item><c>bandset=same</c>은 모든 프로필에 글로벌 밴드셋이 들어 있는 상황이다.</item>
/// </list>
/// </summary>
internal static partial class DevEngine
{
    private const string BackupPath = @"data\backup\XQ-EC72_QV71xxxxA2_20261224-143005";

    /// <summary>USB 연결 모드의 자동 전환까지 넣은 표준 명령어(gui-planning 'v0.30 흐름 결정').</summary>
    private const string OpenDiagCommand =
        """
        adb shell "su -c 'nohup sh -c \"sleep 10; grep -q 0x0fce /config/usb_gadget/g1/idVendor && svc usb setFunctions mtp && sleep 5 && svc usb setFunctions\" >/dev/null 2>&1 & setprop sys.usb.config diag,diag_mdm,diag_mdm2,qdss,qdss_mdm,serial_cdev,dpl,rmnet,adb'"
        """;

    private static string _verify = DevOptions.Read("verify") ?? "ok";
    private static readonly string RootCheck = DevOptions.Read("rootcheck") ?? "ok";
    private static readonly string Reconnect = DevOptions.Read("reconnect") ?? "ok";
    private static readonly string[] BackupPartitions = ["fsc", "fsg", "modemst1", "modemst2"];

    private static string _efs = DevOptions.Read("efs") ?? "ok";
    private static string _volte = DevOptions.Read("volte") ?? "ok";
    private static bool _hasEfsBackup;

    // 앞서 마친 SIM. 다시 시도의 결과에 합친다.
    private static readonly Dictionary<int, string> DoneSims = [];

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunEfs(ScriptedSession session) => session.Command switch
    {
        "patches verify" => VerifyAsync(session),
        "root check" => CheckRootAsync(session),
        "run efs" => UploadAsync(session),
        "devices wait" when session.Arguments.Contains("--reconnect") => ReconnectAsync(session),
        "run volte" => VolteAsync(session),
        _ => null,
    };

    private static object[] BandsetSame() => DevOptions.Read("bandset") == "same"
        ? [.. from carrier in new[] { "SKT", "KT", "LGU" } from sim in new[] { 1, 2 } select new { carrier, sim, same = true }]
        : [];

    private static async Task VerifyAsync(ScriptedSession session)
    {
        var situation = _verify;
        await DelayOrCancelAsync(session, situation == "slow" ? 60 : 0.8);
        switch (situation)
        {
            case "crash":
                _verify = "ok";
                break;
            case "timeout":
                _verify = "ok";
                session.Result(1, "timeout");
                break;
            case "mismatch":
                session.Result(1, "integrity", new { state = "mismatch" });
                break;
            case "missing":
                session.Result(1, "cache-missing", new { state = "missing" });
                break;
            default:
                session.Result(0, data: new { state = "ok" });
                break;
        }
    }

    private static async Task CheckRootAsync(ScriptedSession session)
    {
        session.Action("root-consent");
        await DelayOrCancelAsync(session, RootCheck == "slow" ? 60 : 1.5);
        switch (RootCheck)
        {
            case "denied":
                session.Result(1, "root-denied", new { granted = false, denial = "denied" });
                break;
            case "lost":
                session.Result(1, "device-lost");
                break;
            default:
                session.Result(0, data: new { granted = true });
                break;
        }
    }

    private static async Task UploadAsync(ScriptedSession session)
    {
        const string UploadKey = "common.step.efs.upload";
        var situation = _efs;
        if (situation is not ("slow" or "open"))
        {
            _efs = "ok";
        }

        if (session.Arguments.Contains("--restart"))
        {
            DoneSims.Clear();
        }

        var sims = new List<(int Slot, string? Carrier)>();
        foreach (var slot in new[] { 1, 2 })
        {
            sims.Add((slot, ArgumentOf(session, $"sim{slot}")));
        }

        var states = sims.ToDictionary(
            sim => sim.Slot,
            sim => (Carrier: sim.Carrier ?? DoneSims.GetValueOrDefault(sim.Slot),
                Status: sim.Carrier is not null ? "waiting" : DoneSims.ContainsKey(sim.Slot) ? "done" : "skipped"));

        var cancelled = WatchCancelAsync(session);
        session.StepStart("recheck", "read", "common.step.recheck");
        await Task.WhenAny(cancelled, session.Delay(0.8));
        session.StepEnd("recheck", "read");
        if (cancelled.IsCompleted)
        {
            session.Result(4, cancelRequested: true);
            return;
        }

        switch (situation)
        {
            case "serial" or "file" or "commit":
                session.Result(1, "recheck", new { mismatch = situation });
                return;
            case "mode":
                session.Result(1, "recheck", new { mismatch = "mode" });
                return;
            case "locked" or "history" or "tool":
                session.Result(1, ReasonOf(situation));
                return;
        }

        object? backup = session.Arguments.Contains("--no-backup") ? new { state = "off" }
            : _hasEfsBackup ? new { state = "reused", path = BackupPath } : null;
        if (backup is null)
        {
            session.StepStart("backup", "read", "common.step.efs.backup", historyId: HistoryOf(session));
            Check("common.efs.backup.log.folder", new { path = BackupPath });
            for (var index = 0; index < BackupPartitions.Length; index++)
            {
                var partition = BackupPartitions[index];
                session.Progress("backup", index / 4.0, index + 1, BackupPartitions.Length);
                session.Log("command", $"adb exec-out su -c \"cat /dev/block/by-name/{partition}\"");
                await Task.WhenAny(cancelled, session.Delay(situation == "slow" && index == 2 ? 30 : 0.8));
                if (cancelled.IsCompleted)
                {
                    session.StepEnd("backup", "read", "skipped");
                    session.Result(4, cancelRequested: true, historyId: HistoryOf(session));
                    return;
                }

                if (situation is "backup" or "root" && index == 1)
                {
                    session.Verdict(
                        "common.efs.backup.log.failed",
                        new { partition, cause = new { key = "common.efs.backup.cause.read" } },
                        "error");
                    session.StepEnd("backup", "read", "failed");
                    Finish(1, situation == "root" ? "root-denied" : "backup-failed", new { state = "failed" });
                    return;
                }

                session.Verdict("common.efs.backup.log.saved", new { partition }, "ok");
            }

            session.StepEnd("backup", "read");
            _hasEfsBackup = true;
            backup = new { state = "saved", path = BackupPath };
        }

        if (situation != "open")
        {
            session.StepStart("open", "write", "common.step.diag.open", historyId: HistoryOf(session));
            session.Log("command", OpenDiagCommand);
            session.Log("output", string.Empty);
            Check("efs.diag.log.switch", new { seconds = 10 });
            Check("efs.diag.log.waiting");
            await Task.WhenAny(cancelled, session.Delay(situation == "slow" ? 6 : 3));
            if (situation is "guide" or "diag" && !cancelled.IsCompleted)
            {
                Check("efs.diag.log.guide", level: "warning");
                session.Action("usb-mode");
                await Task.WhenAny(cancelled, session.Delay(situation == "guide" ? 10 : 3));
            }

            if (cancelled.IsCompleted || situation == "diag")
            {
                session.StepEnd("open", "write", cancelled.IsCompleted ? "skipped" : "failed");
                await CloseAsync();
                Finish(cancelled.IsCompleted ? 4 : 1, cancelled.IsCompleted ? null : "diag-not-found", backup);
                return;
            }

            Check("efs.diag.log.found", new { port = "COM5" });
            session.StepEnd("open", "write");
        }

        var failingSlot = situation switch
        {
            "partial" => 2,
            "diagopen" => sims.Last(sim => sim.Carrier is not null).Slot,
            _ => sims.First(sim => sim.Carrier is not null).Slot,
        };
        foreach (var (slot, carrier) in sims.Where(sim => sim.Carrier is not null))
        {
            var id = $"sim{slot}";
            session.StepStart(id, "write", UploadKey, new { slot, carrier }, HistoryOf(session));
            if (situation == "diagmultiple")
            {
                await End("failed", "diag-multiple");
                return;
            }

            session.Log("command", $"EfsTools uploadDirectory -i \"{carrier}/sim{slot}\" -o / -v --verify");
            if (situation == "diagopen" && slot == failingSlot)
            {
                session.Log("output", "Serial port 'COM5' is busy. Trying again for up to 10 seconds ...");
                await session.Delay(3);
                session.Log("output", "Critical error. Unknown error 0xAA: COM5", "error");
                ExitCode(3);
                session.Verdict("common.log.verdict.exitcode", new { code = 3 }, "error");
                await End("failed", "diag-open-failed");
                return;
            }

            string[] folders = ["", @"\nv", @"\nv\item_files", @"\nv\item_files\ims", @"\nv\item_files\modem", @"\policyman"];
            for (var index = 0; index < folders.Length; index++)
            {
                session.Log("output", $@"Processing '…\sim{slot}{folders[index]}' ...");
                await session.Delay(situation == "slow" ? 2 : 0.5);
                if (slot != failingSlot || index != 3)
                {
                    continue;
                }

                switch (situation)
                {
                    case "crash":
                        session.ToolTime = TimeSpan.FromSeconds(3);
                        return;
                    case "partial" or "fail" or "unsaved":
                        session.Log("output", "Critical error. Serial port is not open", "error");
                        ExitCode(1);
                        session.Verdict("common.log.verdict.exitcode", new { code = 1 }, "error");
                        await End("failed", "command-failed");
                        return;
                    case "timeout" or "lost":
                        await End("unknown", ReasonOf(situation));
                        return;
                }
            }

            session.Log("output", "Verifying uploaded files ...");
            await session.Delay(situation == "slow" ? 6 : 1);
            var isDifferent = situation == "different";
            if (isDifferent)
            {
                session.Log(
                    "output",
                    "File '/nv/item_files/modem/example' differs after upload. Expected 16 bytes, read 16 bytes, first difference at 4",
                    "warning");
            }

            session.Log("output", $"Verified 66 files, {(isDifferent ? 1 : 0)} different");
            ExitCode(isDifferent ? 2 : 0);
            if (isDifferent)
            {
                session.Verdict("efs.upload.log.different", level: "warning");
            }

            session.StepEnd(id, "write");
            states[slot] = (carrier, "done");
            DoneSims[slot] = carrier!;
            if (cancelled.IsCompleted && sims.Any(sim => sim.Slot > slot && sim.Carrier is not null))
            {
                await CloseAsync();
                Finish(4, null, backup);
                return;
            }

            async Task End(string status, string reason)
            {
                states[slot] = (carrier, status);
                session.StepEnd(id, "write", status);
                await CloseAsync();
                Finish(
                    states.Values.Any(state => state.Status == "done") ? 2 : 1,
                    reason,
                    backup,
                    situation == "unsaved" ? ["history-unsaved"] : null);
            }
        }

        await CloseAsync();
        if (!session.Arguments.Contains("--no-backup"))
        {
            Check("common.efs.backup.log.location", new { path = BackupPath });
        }

        Finish(0, null, backup);

        void Check(string key, object? args = null, string level = "normal") => session.Emit(new { type = "log", line = "check", level, key, args });

        void ExitCode(int code) => session.Emit(new { type = "log", line = "output", level = "normal", key = "common.log.exitcode", args = new { code } });

        async Task CloseAsync()
        {
            session.StepStart("close", "write", "common.step.diag.close");
            session.Log("command", "adb shell su -c setprop persist.usb.eng 0");
            await session.Delay(situation == "slow" ? 6 : 1);
            Check("efs.diag.log.reset");
            session.StepEnd("close", "write");
        }

        void Finish(int exit, string? reason, object? saved, string[]? warnings = null) => session.Result(
            exit,
            reason,
            new
            {
                backup = saved,
                cause = reason == "backup-failed" ? "read" : null,
                sims = states.Select(state => new
                {
                    slot = state.Key,
                    carrier = state.Value.Carrier,
                    status = state.Value.Status,
                }).ToArray(),
            },
            cancelRequested: cancelled.IsCompleted,
            historyId: HistoryOf(session),
            warnings: warnings);
    }

    private static async Task ReconnectAsync(ScriptedSession session)
    {
        var cancelled = WatchCancelAsync(session);
        foreach (var (state, name) in new[] { ("waiting-detach", "wait"), ("other-device", "other"), ("detached", "detached") })
        {
            if (state == "other-device" && Reconnect != "other")
            {
                continue;
            }

            session.Action("usb-reconnect", new { state });
            await Task.WhenAny(cancelled, session.Delay(Reconnect == name ? 60 : 2));
            if (cancelled.IsCompleted)
            {
                session.Result(4, cancelRequested: true);
                return;
            }
        }

        session.Result(0, data: new { device = TargetDevice("adb") });
    }

    private static async Task VolteAsync(ScriptedSession session)
    {
        const string VolteKey = "common.step.volte";
        const string RebootKey = "common.step.reboot.system";
        const string WaitKey = "common.step.wait";
        var situation = _volte;
        if (situation != "slow")
        {
            _volte = "ok";
        }

        var cancelled = WatchCancelAsync(session);
        session.StepStart("recheck", "read", "common.step.recheck");
        await Task.WhenAny(cancelled, session.Delay(0.8));
        session.StepEnd("recheck", "read");
        if (cancelled.IsCompleted)
        {
            session.Result(4, cancelRequested: true);
            return;
        }

        if (situation == "serial")
        {
            session.Result(1, "recheck", new { mismatch = "serial" });
            return;
        }

        var diagReset = situation == "diagreset" ? "failed" : "unchanged";
        session.StepStart("close", "write", "common.step.diag.close");
        await session.Delay(0.5);
        session.StepEnd("close", "write", situation == "diagreset" ? "failed" : "done");
        session.StepStart("volte", "write", VolteKey);
        foreach (var name in new[] { "ims_avail_ovr", "volte_avail_ovr", "vt_avail_ovr", "wfc_avail_ovr" })
        {
            session.Log("command", $"adb shell su -c setprop persist.dbg.{name} 1");
            await session.Delay(situation == "slow" ? 5 : 0.8);
            if (situation == "crash")
            {
                return;
            }

            if (situation is "fail" or "root" or "timeout" || cancelled.IsCompleted)
            {
                if (situation == "fail")
                {
                    session.Log("output", "error: no devices/emulators found", "error");
                    session.Verdict("common.log.verdict.exitcode", new { code = 1 }, "error");
                }

                session.StepEnd("volte", "write", situation == "timeout" ? "unknown" : "failed");
                var reason = cancelled.IsCompleted ? null : situation == "root" ? "root-denied" : ReasonOf(situation);
                session.Result(
                    reason is null ? 4 : 1,
                    reason,
                    new { diagReset },
                    new[] { Item("volte", VolteKey, "failed"), Item("reboot", RebootKey, "skipped") },
                    cancelRequested: cancelled.IsCompleted);
                return;
            }
        }

        session.StepEnd("volte", "write");
        session.StepStart("reboot", "write", RebootKey);
        session.Log("command", "adb reboot");
        await session.Delay(1.5);
        session.StepEnd("reboot", "write");
        session.StepStart("wait", "read", WaitKey, new { mode = "ADB" });
        await Task.WhenAny(cancelled, session.Delay(situation == "slow" ? 60 : 3));
        var wait = cancelled.IsCompleted ? "skipped" : situation == "nowait" ? "failed" : "done";
        session.StepEnd("wait", "read", wait);
        session.Result(
            wait switch { "done" => 0, "failed" => 2, _ => 4 },
            wait == "failed" ? "device-not-found" : null,
            new { diagReset },
            new[] { Item("volte", VolteKey, "done"), Item("reboot", RebootKey, "done"), Item("wait", WaitKey, wait) },
            cancelRequested: cancelled.IsCompleted);
    }
}
