using System.Globalization;
using System.Text.Json;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 언루팅, 락과 결과의 대본. 변환과 이미지 검사는 루팅의 <c>convert=</c>와 <c>image=</c>를, 현재 펌웨어는 언락의 <c>info=</c>를 함께 쓴다.
/// <c>partition=</c> 앞 단계에서 쓴 파티션, <c>auto=</c> 자동으로 고른 이미지(<c>ok</c>, <c>changed</c>, <c>other</c>),
/// <c>expected=</c> 기기에 맞는 파티션,
/// <c>inspect=</c> 언루팅 전의 파티션 확인(<c>slow</c>, 순정이 아닌 다른 파티션 <c>both</c>·<c>boot</c>·<c>firmware</c>, <c>unknown</c>,
/// <c>denied</c>, <c>otherfirmware</c>. 없으면 순정), <c>verify=</c> 언루팅 뒤의 부팅 이미지 확인(<c>wait</c>, <c>unknown</c>,
/// <c>modified</c>, <c>fail</c>. 없으면 순정),
/// <c>efs=</c> 업로드 경고(<c>lost</c>, <c>interrupted</c>, <c>diag</c>, <c>unknown</c>),
/// <c>flash=</c> 플래싱(<c>slow</c>, <c>reboot</c>, <c>nodevice</c>, <c>otherserial</c>, <c>othermode</c>, <c>file</c>, <c>check</c>,
/// <c>a</c>, <c>b</c>, <c>timeout</c>, <c>lost</c>, <c>crash</c>, <c>rebootfail</c>, <c>unsaved</c>),
/// <c>boot=</c> 락 전의 부팅 이미지 확인(<c>rooted</c>, <c>boot</c>, <c>firmware</c>, <c>nodigest</c>, <c>noreference</c>, <c>changed</c>,
/// <c>unconfirmed</c>, <c>timeout</c>, <c>fail</c>. 없으면 순정), <c>left=</c> 순정이 아니었던 파티션(쉼표로 나눈다),
/// <c>unrooted=none</c> 언루팅 기록 없음, <c>lock=</c> 락(언락의 <c>unlock=</c>과 같은 값). 고급 모드의 락도 부팅 이미지 확인을 함께 쓴다.
/// </summary>
internal static partial class DevEngine
{
    private static readonly string Lock = DevOptions.Read("lock") ?? "ok";
    private static readonly string Flash = DevOptions.Read("flash") ?? "ok";

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunFinish(ScriptedSession session) => session.Command switch
    {
        // Fastboot 모드의 기기도 받는 연결 확인은 언루팅뿐이다.
        "devices wait" when ArgumentOf(session, "mode") == "adb,fastbootd" => WaitUnrootAsync(session),
        "history efs-status" => EfsStatusAsync(session),
        "efs diag-setting" => DiagSettingAsync(session),
        "run flash" when ArgumentOf(session, "task") == "unroot" => FlashAsync(session),
        "boot inspect" => InspectBootAsync(session),
        "boot check" when session.Arguments.Contains("--wait=180") => VerifyBootAsync(session),
        "boot check" => CheckBootAsync(session),
        "run lock" => LockAsync(session),
        _ => null,
    };

    /// <summary>결과 화면에 보일 세부 값.</summary>
    private static void SetResult(WizardSession session, int step, WizardStepState state)
    {
        session.SetResult(
            step,
            state,
            (step, state) switch
            {
                (1, WizardStepState.Skipped) => "done.result.skipped.unlocked",
                (4, WizardStepState.Skipped) => "done.result.skipped.keeproot",
                (5, WizardStepState.Skipped) => "done.result.skipped.keepunlock",
                _ => null,
            },
            step == 2 && state == WizardStepState.Done ? "init_boot" : null,
            (step, state) switch
            {
                (3, WizardStepState.Done) => [new SimResult(1, "SKT", "done")],
                (3, WizardStepState.Partial) => [new SimResult(1, "SKT", "done"), new SimResult(2, "KT", "failed")],
                _ => null,
            },
            hasChangedDevice: state == WizardStepState.Failed);
        if (state is WizardStepState.Done or WizardStepState.Partial)
        {
            var outcome = state == WizardStepState.Done ? "done" : "partial";
            session.KeepHistory(AddRecord(WizardSession.StepName(step), "wizard"));
            _ = session.CloseHistoryAsync(outcome);
        }
    }

    private static void PrepareFinish(WizardSession session)
    {
        if (DevOptions.Read("partition") is not { } partition)
        {
            return;
        }

        session.LastPartition = partition;
        if (DevOptions.Read("auto") is { } auto)
        {
            session.ConvertedImage = new ConvertedImage(
                $@"{WorkFolder}\{partition}_X-FLASH-ALL-C93B.img",
                auto == "changed" ? PatchedSha : StockSha,
                partition,
                auto == "other" ? "HQ63TEST00K9" : TargetSerial,
                "69.1.A.2.100");
        }
    }

    private static async Task WaitUnrootAsync(ScriptedSession session)
    {
        if (_mode == "bootloader" || Connect is not ("ok" or "other"))
        {
            await WaitAsync(session);
            return;
        }

        session.StepStart("wait", "read", "common.step.wait", new { mode = "ADB" });
        await DelayOrCancelAsync(session, 1.5);
        session.Result(0, data: new
        {
            device = new
            {
                serial = TargetSerial,
                maskedSerial = MaskedTarget,
                mode = _mode,
                state = _mode == "adb" ? "device" : FastbootState,
                modelName = _mode == "adb" ? TargetModel : null,
                modelTraits = _mode == "adb" ? TraitsOf(TargetModel) : null,
                expectedPartition = DevOptions.Read("expected"),
            },
        });
    }

    private static async Task EfsStatusAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.3);
        var reason = DevOptions.Read("efs") switch
        {
            "lost" => "disconnected",
            "interrupted" => "interrupted",
            _ => null,
        };
        session.Result(0, data: new
        {
            record = reason is null ? null : new
            {
                id = "dev-efs",
                model = "Xperia 1 VI",
                maskedSerial = MaskedTarget,
                startedAt = new DateTimeOffset(2026, 11, 12, 14, 32, 0, TimeSpan.FromHours(9)).ToString("o", CultureInfo.InvariantCulture),
                reason,
            },
        });
    }

    private static async Task DiagSettingAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.3);
        session.Result(0, data: new
        {
            setting = DevOptions.Read("efs") switch
            {
                "diag" => "on",
                "unknown" => "unknown",
                _ => "off",
            },
        });
    }

    private static async Task FlashAsync(ScriptedSession session)
    {
        const string RebootFastboot = "common.step.reboot.fastboot";
        const string FlashKey = "common.step.flash";
        const string RebootSystem = "common.step.reboot.system";
        if (Flash is "locked" or "history" or "tool" or "file")
        {
            await session.Delay(0.3);
            session.Result(1, Flash == "file" ? "recheck" : ReasonOf(Flash), Flash == "file" ? new { mismatch = "file" } : null);
            return;
        }

        var partition = ArgumentOf(session, "partition");
        var file = ArgumentOf(session, "file");
        var items = new List<object>();
        var cancelled = WatchCancelAsync(session);
        if (_mode == "adb")
        {
            session.StepStart("reboot-fastboot", "write", RebootFastboot);
            session.Log("command", "adb reboot fastboot");
            await session.Delay(3);
            var isRebooted = Flash != "reboot";
            session.StepEnd("reboot-fastboot", "write", isRebooted ? "done" : "failed");
            items.Add(Item("reboot-fastboot", RebootFastboot, isRebooted ? "done" : "failed"));
            if (!isRebooted)
            {
                session.Log("output", "error: closed", "error");
                End(1, "command-failed");
                return;
            }

            _mode = "fastbootd";
        }

        session.StepStart("wait", "read", "common.step.wait", new { mode = "Fastboot" });
        session.Log("command", "fastboot devices");
        await Task.WhenAny(cancelled, session.Delay(Flash == "slow" ? 15 : 2));
        var driverReason = Flash is "nodevice" or "otherserial" ? null : await ConnectDriverAsync(session, "Fastboot", cancelled);
        if (cancelled.IsCompleted)
        {
            End(4, null);
            return;
        }

        var stop = driverReason ?? Flash switch
        {
            "nodevice" => "device-not-found",
            "otherserial" => "device-other-serial",
            "othermode" => "recheck",
            "check" => "partition-check",
            _ => null,
        };
        if (stop is not null)
        {
            var isOtherMode = stop == "recheck";
            _mode = isOtherMode ? "adb" : _mode;
            session.StepEnd("wait", "read", "failed");
            session.Result(1, stop, isOtherMode ? new { mismatch = "mode" } : null, items.ToArray(), historyId: HistoryOf(session));
            return;
        }

        session.Log("output", $"{MaskedTarget}\tfastboot");
        session.StepEnd("wait", "read");
        foreach (var slot in new[] { "a", "b" })
        {
            var target = $"{partition}_{slot}";
            session.StepStart("flash-" + slot, "write", FlashKey, new { partition = target });
            session.Log("command", $"fastboot flash {target} \"{file}\"");
            await session.Delay(Flash == "slow" ? 10 : 3);
            if (Flash == "crash" && slot == "b")
            {
                return;
            }

            var status = Flash == slot ? "failed" : slot == "b" && Flash is "timeout" or "lost" ? "unknown" : "done";
            session.Log(
                "output",
                status == "done" ? $"Writing '{target}' OKAY" : $"FAILED: Writing '{target}'",
                status == "done" ? "ok" : "error");
            session.StepEnd("flash-" + slot, "write", status, FlashKey, new { partition = target });
            items.Add(new { id = "flash-" + slot, nameKey = FlashKey, args = new { partition = target }, status });
            if (status != "done")
            {
                End(slot == "a" ? 1 : 2, ReasonOf(Flash));
                return;
            }

            if (cancelled.IsCompleted)
            {
                if (slot == "a")
                {
                    items.Add(new { id = "flash-b", nameKey = FlashKey, args = new { partition = partition + "_b" }, status = "skipped" });
                }

                items.Add(Item("reboot-system", RebootSystem, "skipped"));
                End(4, null);
                return;
            }
        }

        session.StepStart("reboot-system", "write", RebootSystem);
        session.Log("command", "fastboot reboot");
        await session.Delay(3);
        var hasRestarted = Flash != "rebootfail";
        session.StepEnd("reboot-system", "write", hasRestarted ? "done" : "failed");
        items.Add(Item("reboot-system", RebootSystem, hasRestarted ? "done" : "failed"));
        _mode = hasRestarted ? "adb" : _mode;
        End(hasRestarted ? 0 : 2, hasRestarted ? null : "command-failed");

        void End(int exit, string? reason) => session.Result(
            exit, reason, items: items.ToArray(), historyId: HistoryOf(session),
            warnings: Flash == "unsaved" ? ["history-unsaved"] : null, cancelRequested: cancelled.IsCompleted);
    }

    private static async Task InspectBootAsync(ScriptedSession session)
    {
        var situation = DevOptions.Read("inspect");
        await DelayOrCancelAsync(session, situation == "slow" ? 60 : 3);
        var isDenied = situation == "denied";
        string[] changed = situation switch
        {
            "both" => ["boot", "vendor_boot"],
            "boot" => ["boot"],
            "firmware" => ["vendor_boot"],
            _ => [],
        };
        session.Result(isDenied ? 1 : 0, isDenied ? "root-denied" : null, new
        {
            partitions = isDenied ? [] : new[] { "boot", "init_boot", "vendor_boot", "dtbo" }.Select(name => new
            {
                partition = name,
                state = changed.Contains(name) ? "modified"
                    : situation == "unknown" && name == "vendor_boot" ? "unknown"
                    : "stock",
                expected = situation == "otherfirmware" ? PatchedSha : StockDigest,
            }).ToArray(),
            build = "69.1.A.2.100",
            securityPatch = "2026-09-01",
            slot = "a",
            referenceSaved = !isDenied,
            denial = isDenied ? "denied" : null,
        });
    }

    private static async Task VerifyBootAsync(ScriptedSession session)
    {
        var situation = DevOptions.Read("verify");
        await DelayOrCancelAsync(session, situation == "wait" ? 180 : 4);
        if (situation == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        var boot = situation switch { "modified" => "rooted", "unknown" => "nodigest", _ => null };
        session.Result(0, data: BootFields(boot));
    }

    private static async Task CheckBootAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 1);
        var isAdb = DevOptions.Page != AppPage.Advanced || AdvancedDevice == "adb";
        var boot = isAdb ? DevOptions.Read("boot") : "notconnected";
        if (boot == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        session.Result(0, data: BootFields(boot));
    }

    /// <summary>순정인지 확인한 결과를 로그의 첫 줄에 남긴다.</summary>
    private static void LogLockNote(ScriptedSession session)
    {
        if (ArgumentOf(session, "note") is { } note)
        {
            session.Verdict(note, level: note == BootCheck.StockNote ? "ok" : "warning");
        }
    }

    /// <summary><c>boot check</c>의 값. 대화상자 목록도 쓴다.</summary>
    private static object BootFields(string? boot, string? left = null, bool hasRecord = true)
    {
        var (state, cause) = boot switch
        {
            "rooted" => ("modified", "rooted"),
            "boot" or "firmware" => ("modified", "digest"),
            "nodigest" => ("unknown", "no-digest"),
            "noreference" => ("unknown", "no-reference"),
            "changed" => ("unknown", "firmware-changed"),
            "unconfirmed" or "timeout" => ("unknown", boot),
            "notconnected" => ("unknown", "not-connected"),
            _ => ("stock", null),
        };
        left ??= DevOptions.Read("left");
        var unrootedAt = new DateTimeOffset(2026, 12, 28, 14, 32, 0, TimeSpan.FromHours(9)).ToString("o", CultureInfo.InvariantCulture);
        return new
        {
            state,
            cause,
            partitions = boot switch
            {
                "boot" => ["init_boot", "vendor_boot"],
                "firmware" => ["dtbo", "vendor_boot"],
                _ => Array.Empty<string>(),
            },
            left = left?.Split(',') ?? [],
            unrooted = hasRecord && DevOptions.Read("unrooted") != "none"
                ? new { partition = "init_boot", at = unrootedAt }
                : null,
        };
    }

    /// <summary>대화상자 목록에서 고른 모양의 확인 결과.</summary>
    public static BootCheck Boot(string? boot, string? left = null, bool hasRecord = true) =>
        BootCheck.FromResult(new EngineResult
        {
            Exit = EngineExit.Done,
            Data = JsonSerializer.SerializeToElement(BootFields(boot, left, hasRecord)),
        });

    private static async Task LockAsync(ScriptedSession session)
    {
        const string LockKey = "common.step.lock";
        const string RebootKey = "common.step.reboot.system";
        if (Lock is "locked" or "history" or "tool")
        {
            await session.Delay(0.3);
            session.Result(1, ReasonOf(Lock));
            return;
        }

        var isHeld = false;
        var cancelled = WatchCancelAsync(session, value => isHeld = value);
        session.StepStart("wait", "read", "common.step.wait", new { mode = "Bootloader" });
        session.Log("command", "fastboot devices");
        await Task.WhenAny(cancelled, session.Delay(Lock == "slow" ? 20 : 1.5));

        // 이동을 묻는 동안에는 기기를 찾아도 락하지 않는다.
        var driverReason = Lock is "nodevice" or "otherserial" ? null
            : await ConnectDriverAsync(session, "Bootloader", cancelled, () => isHeld);

        if (cancelled.IsCompleted)
        {
            session.StepEnd("wait", "read", "skipped");
            session.Result(4, items: new[] { Item("lock", LockKey, "skipped") }, cancelRequested: true);
            return;
        }

        if (driverReason is not null)
        {
            session.StepEnd("wait", "read", "failed");
            session.Result(1, driverReason, items: new[] { Item("lock", LockKey, "skipped") });
            return;
        }

        if (Lock is "nodevice" or "otherserial" or "othermode")
        {
            _mode = Lock == "othermode" ? "adb" : _mode;
            session.StepEnd("wait", "read", "failed");
            session.Result(
                1,
                Lock switch { "nodevice" => "device-not-found", "otherserial" => "device-other-serial", _ => "recheck" },
                Lock == "othermode" ? new { mismatch = "mode" } : null,
                new[] { Item("lock", LockKey, "skipped") });
            return;
        }

        session.Log("output", $"{MaskedTarget}\tfastboot");
        session.StepEnd("wait", "read");
        session.StepStart("lock", "write", LockKey);
        session.Log("command", "fastboot oem lock");
        await session.Delay(Lock == "slow" ? 15 : 4);
        if (Lock == "crash")
        {
            return;
        }

        if (Lock is "fail" or "timeout" or "lost")
        {
            var status = Lock == "fail" ? "failed" : "unknown";
            session.Log("output", "Lock failed", "error");
            session.StepEnd("lock", "write", status);
            session.Result(1, ReasonOf(Lock), items: new[] { Item("lock", LockKey, status), Item("reboot", RebootKey, "skipped") });
            return;
        }

        session.Log("output", "OKAY", "ok");
        session.StepEnd("lock", "write", nameKey: LockKey);
        if (cancelled.IsCompleted)
        {
            session.Result(4, items: new[] { Item("lock", LockKey, "done"), Item("reboot", RebootKey, "skipped") }, cancelRequested: true);
            return;
        }

        session.StepStart("reboot", "write", RebootKey);
        session.Log("command", "fastboot reboot");
        await session.Delay(1.5);
        var hasRebooted = Lock != "rebootfail";
        session.StepEnd("reboot", "write", hasRebooted ? "done" : "failed");
        _mode = hasRebooted ? "adb" : _mode;
        session.Result(
            hasRebooted ? 0 : 2,
            hasRebooted ? null : "command-failed",
            items: new[] { Item("lock", LockKey, "done"), Item("reboot", RebootKey, hasRebooted ? "done" : "failed") },
            warnings: Lock == "unsaved" ? ["history-unsaved"] : null);
    }
}
