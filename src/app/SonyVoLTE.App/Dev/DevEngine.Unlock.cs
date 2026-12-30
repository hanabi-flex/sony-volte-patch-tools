using System.Text.Json;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 기기 연결 확인, 재부팅과 언락의 대본. <c>connect=</c>, <c>mode=</c>, <c>reboot=</c>, <c>unlock=</c>로 상황을 고른다.
/// <c>connect=multiple</c>의 목록은 <c>devices=</c>로 고르고(<c>nodriver</c>는 드라이버가 없는 기기), 드라이버가 없는 PC는 <c>driver=</c>로 고른다.
/// 현재 펌웨어는 <c>info=</c>(<c>none</c>, <c>slow</c>)로, 기종은 <c>model=</c>(<c>1-III</c>, <c>1-IV</c>, <c>1-VIII</c>)로 고른다.
/// </summary>
internal static partial class DevEngine
{
    private const string TargetSerial = "QV71TEST00A2";
    private const string MaskedTarget = "QV71••••A2";

    private static readonly string TargetModel = $"Xperia {DevOptions.Read("model")?.Replace('-', ' ') ?? "1 VI"}";
    private static readonly string Connect = DevOptions.Read("connect") ?? "ok";
    private static readonly string Reboot = DevOptions.Read("reboot") ?? "ok";
    private static readonly string Unlock = DevOptions.Read("unlock") ?? "ok";

    // 재부팅하면 다음 연결 확인에서 보이는 모드가 바뀐다.
    private static string _mode = Connect.StartsWith("other", StringComparison.Ordinal) ? DevOptions.Read("mode") ?? "bootloader" : "adb";

    private static bool _isWizardPrepared;

    /// <summary>주소가 정해지지 않은 링크도 보이게 하고, 플래싱이 끝나지 않은 기기의 상황을 만든다.</summary>
    public static void PrepareWizard(SettingsStore settings)
    {
        settings.Set(
            ("urls.newflasherGuide", "https://example.com/newflasher"),
            ("urls.tempRootGuide", "https://example.com/guide"),
            ("urls.omdGuide", "https://example.com/omd"),
            ("urls.efsAppGuide", "https://example.com/efs-app"),
            ("urls.magiskRootGuide", "https://example.com/magisk/guide"),
            ("urls.firmwareCloud", "https://example.com/firmware"),
            ("urls.magiskPatchGuide", "https://example.com/magisk"),
            ("bundled.magiskVersion", "30.7"));
        if (Connect == "other-caution")
        {
            App.Current.WizardContext.Session.UnfinishedFlashSerials.Add(TargetSerial);
        }

        // 작업 기록이나 필수 프로그램에 다녀올 때 진행하던 패치를 지우지 않는다.
        if (!_isWizardPrepared)
        {
            _isWizardPrepared = true;
            PrepareResults(App.Current.WizardContext.Session);
        }
    }

    /// <summary>앞 단계를 마친 것으로 만든다. <c>done=1,2</c>, <c>failed=3</c>, <c>skipped=5</c>, <c>partial=3</c>.</summary>
    private static void PrepareResults(WizardSession session)
    {
        foreach (var (name, state) in new[]
        {
            ("done", WizardStepState.Done), ("failed", WizardStepState.Failed),
            ("skipped", WizardStepState.Skipped), ("partial", WizardStepState.Partial),
        })
        {
            foreach (var step in DevOptions.Read(name)?.Split(',') ?? [])
            {
                session.UseDevice(DeviceInfo.FromJson(JsonSerializer.SerializeToElement(TargetDevice("adb")))!);
                SetResult(session, int.Parse(step), state);
            }
        }

        session.ClearTarget();
        PrepareFinish(session);
    }

    /// <returns>언락 단계의 명령이 아니면 null.</returns>
    private static Task? RunUnlock(ScriptedSession session) => session.Command switch
    {
        "devices wait" => WaitAsync(session),
        "devices info" => InfoAsync(session),
        "device reboot" => RebootAsync(session),
        "run unlock" => UnlockAsync(session),
        _ => null,
    };

    /// <summary>실패 이유. 없으면 도구가 실패한 것이다.</summary>
    private static string ReasonOf(string situation) => situation switch
    {
        "timeout" => "timeout",
        "lost" => "device-lost",
        "locked" => "locked",
        "history" => "history-unwritable",
        "tool" => "tool-missing",
        _ => "command-failed",
    };

    private static object TargetDevice(string mode) =>
        Device(TargetSerial, MaskedTarget, mode, mode == "adb" ? "device" : FastbootState, mode == "adb" ? TargetModel : null);

    private static async Task WaitAsync(ScriptedSession session)
    {
        session.StepStart("wait", "read", "common.step.wait", new { mode = "ADB" });
        if (Connect == "unauthorized")
        {
            session.Emit(new { type = "action", action = "usb-debugging-consent" });
        }

        await DelayOrCancelAsync(session, Connect switch
        {
            "slow" => 60,
            "none" or "unauthorized" => 5,
            _ => 1.5,
        });
        var hasSerial = ArgumentOf(session, "serial") is not null;
        if (_mode != "adb")
        {
            session.Result(1, "device-other-mode", new { device = TargetDevice(_mode), otherMode = _mode });
            return;
        }

        switch (Connect)
        {
            case "none" or "unauthorized":
                session.Result(1, Connect == "none" ? "device-not-found" : "unauthorized");
                break;
            case "multiple" when !hasSerial:
                session.Result(5, "device-multiple", new { devices = DeviceFields(Devices) });
                break;
            case "changed" when hasSerial:
                session.Result(1, "device-other-serial");
                break;
            case "tool":
                session.Result(1, "tool-missing");
                break;
            case "crash":
                break;
            default:
                session.Result(0, data: new { device = TargetDevice("adb") });
                break;
        }
    }

    private static async Task InfoAsync(ScriptedSession session)
    {
        var situation = DevOptions.Read("info");
        await DelayOrCancelAsync(session, situation == "slow" ? 6 : 0.5);
        if (situation == "none")
        {
            session.Result(1, "device-not-found");
            return;
        }

        session.Result(0, data: new
        {
            serial = TargetSerial,
            build = "69.1.A.2.100",
            securityPatch = "2026-09-01",
            bootloaderLocked = Connect != "unlocked",
            oemUnlockAllowed = Connect != "oem",
        });
    }

    private static async Task RebootAsync(ScriptedSession session)
    {
        var toAndroid = session.Arguments.Contains("--to=system");
        var situation = toAndroid ? (Connect == "other-fail" ? "fail" : "ok") : Reboot;
        var (id, nameKey) = toAndroid
            ? ("reboot-system", "common.step.reboot.system")
            : ("reboot-bootloader", "common.step.reboot.bootloader");
        if (situation is "locked" or "history" or "tool")
        {
            await session.Delay(0.3);
            session.Result(1, ReasonOf(situation));
            return;
        }

        // 드라이버가 없는 기기에는 재부팅 명령을 보낼 수 없어 먼저 연결한다.
        if (toAndroid && _driver is not null)
        {
            var cancelled = WatchCancelAsync(session);
            session.StepStart("driver", "read", "common.step.wait", new { mode = DeviceModeNames.Display(_mode) });
            var reason = await ConnectDriverAsync(session, DeviceModeNames.Display(_mode), cancelled);
            session.StepEnd("driver", "read", cancelled.IsCompleted ? "skipped" : reason is null ? "done" : "failed");
            if (reason is not null || cancelled.IsCompleted)
            {
                session.Result(
                    reason is null ? 4 : 1, reason, items: new[] { Item(id, nameKey, "skipped") }, cancelRequested: cancelled.IsCompleted);
                return;
            }
        }

        LogLockNote(session);
        session.StepStart(id, "write", nameKey);
        session.Log("command", toAndroid ? "fastboot reboot" : "adb reboot bootloader");
        await session.Delay(3);
        if (situation == "crash")
        {
            return;
        }

        if (situation != "ok")
        {
            session.Log("output", "error: closed", "error");
            session.StepEnd(id, "write", "failed");
            session.Result(1, ReasonOf(situation), items: new[] { Item(id, nameKey, "failed") }, historyId: HistoryOf(session));
            return;
        }

        session.StepEnd(id, "write");
        if (toAndroid)
        {
            session.StepStart("wait", "read", "common.step.wait", new { mode = "ADB" });
            await DelayOrCancelAsync(session, 4);
            if (Connect == "other-lost")
            {
                session.StepEnd("wait", "read", "failed");
                session.Result(2, "device-not-found", items: new[] { Item(id, nameKey, "done"), Item("wait", "common.step.wait", "failed") });
                return;
            }

            session.StepEnd("wait", "read");
        }

        _mode = toAndroid ? "adb" : "bootloader";
        session.Result(0, items: new[] { Item(id, nameKey, "done") }, historyId: HistoryOf(session));
    }

    private static async Task UnlockAsync(ScriptedSession session)
    {
        const string UnlockKey = "common.step.unlock";
        const string RebootKey = "common.step.reboot.system";

        // 첫 줄은 언락 코드다. 받기만 하고 남기지 않는다.
        await session.ReceiveAsync();
        if (Unlock == "badcode")
        {
            session.Result(5, "invalid-args");
            return;
        }

        if (Unlock is "locked" or "history" or "tool")
        {
            await session.Delay(0.3);
            session.Result(1, ReasonOf(Unlock));
            return;
        }

        var isHeld = false;
        var cancelled = WatchCancelAsync(session, value => isHeld = value);
        session.StepStart("wait", "read", "common.step.wait", new { mode = "Bootloader" });
        session.Log("command", "fastboot devices");
        await Task.WhenAny(cancelled, session.Delay(Unlock switch
        {
            "slow" => 20,
            "nodevice" or "otherserial" => 5,
            _ => 1.5,
        }));

        // 이동을 묻는 동안에는 기기를 찾아도 언락하지 않는다.
        var driverReason = Unlock is "nodevice" or "otherserial" ? null
            : await ConnectDriverAsync(session, "Bootloader", cancelled, () => isHeld);

        if (cancelled.IsCompleted)
        {
            session.StepEnd("wait", "read", "skipped");
            session.Result(4, items: new[] { Item("unlock", UnlockKey, "skipped") }, cancelRequested: true);
            return;
        }

        if (driverReason is not null)
        {
            Fail(driverReason);
            return;
        }

        switch (Unlock)
        {
            case "nodevice":
                Fail("device-not-found");
                return;
            case "otherserial":
                Fail("device-other-serial");
                return;
            case "othermode":
                // 기기가 스스로 Android로 돌아간 상황이라 이어지는 연결 확인은 성공한다.
                _mode = "adb";
                Fail("recheck", new { mismatch = "mode" });
                return;
        }

        session.Log("output", $"{MaskedTarget}\tfastboot");
        session.StepEnd("wait", "read");

        if (Unlock is "already" or "already-rebootfail")
        {
            // 재확인에서 읽은 상태가 이미 언락됨이라 언락 명령을 보내지 않고 재부팅만 한다.
            session.Emit(new { type = "log", line = "check", key = "adv.bootloader.result.already" });
            await RebootAsync("skipped", new { alreadyUnlocked = true });
            return;
        }

        session.StepStart("unlock", "write", UnlockKey);
        session.Log("command", "fastboot oem unlock 0x****************");
        await session.Delay(Unlock == "slow" ? 15 : 4);
        switch (Unlock)
        {
            case "crash":
                return;
            case "fail":
                session.Log("output", "Unlock failed", "error");
                session.Verdict("common.log.verdict.exitcode", new { code = 1 }, "error");
                FinishUnlock("failed");
                return;
            case "timeout":
                session.Verdict(
                    "common.log.verdict.timeout", new { step = new { key = UnlockKey }, seconds = 120 }, "error");
                FinishUnlock("unknown");
                return;
            case "lost":
                session.Verdict("common.log.verdict.devicelost", new { step = new { key = UnlockKey } }, "error");
                FinishUnlock("unknown");
                return;
        }

        session.Log("output", "Unlock Success", "ok");
        session.StepEnd("unlock", "write", nameKey: UnlockKey);
        if (cancelled.IsCompleted)
        {
            session.Result(
                4, items: new[] { Item("unlock", UnlockKey, "done"), Item("reboot", RebootKey, "skipped") }, cancelRequested: true);
            return;
        }

        await RebootAsync("done");

        async Task RebootAsync(string unlockStatus, object? data = null)
        {
            session.StepStart("reboot", "write", RebootKey);
            session.Log("command", "fastboot reboot");
            await session.Delay(1.5);
            if (Unlock == "rebootcrash")
            {
                return;
            }

            var hasRebooted = !Unlock.EndsWith("rebootfail", StringComparison.Ordinal);
            session.StepEnd("reboot", "write", hasRebooted ? "done" : "failed");
            _mode = hasRebooted ? "adb" : _mode;
            session.Result(
                hasRebooted ? 0 : 2,
                hasRebooted ? null : "command-failed",
                data,
                new[] { Item("unlock", UnlockKey, unlockStatus), Item("reboot", RebootKey, hasRebooted ? "done" : "failed") },
                warnings: Unlock == "unsaved" ? ["history-unsaved"] : null);
        }

        void Fail(string reason, object? data = null)
        {
            session.StepEnd("wait", "read", "failed");
            session.Result(1, reason, data, new[] { Item("unlock", UnlockKey, "skipped") });
        }

        void FinishUnlock(string status)
        {
            session.StepEnd("unlock", "write", status);
            session.Result(
                1,
                ReasonOf(Unlock),
                items: new[] { Item("unlock", UnlockKey, status), Item("reboot", RebootKey, "skipped") },
                cancelRequested: cancelled.IsCompleted);
        }
    }

    private static object Item(string id, string nameKey, string status) => new { id, nameKey, status };
}
