using System.Text.Json;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 고급 모드의 대본. <c>page=advanced</c>일 때만 쓰며 상황은 실행 인수로 고른다.
/// <list type="bullet">
/// <item><c>device=adb|bootloader|fastboot|recovery|many|none|unauthorized|error|timeout</c> 연결된 기기. 없으면 플래싱은 <c>fastboot</c>, 나머지는 <c>adb</c>. <c>driver=</c>가 있으면 Bootloader와 Fastboot의 기기에 드라이버가 없다.</item>
/// <item><c>slot=a|b|none</c> 그 기기의 부팅 슬롯. 없으면 <c>a</c>, <c>none</c>은 읽지 못함.</item>
/// <item><c>run=ok|slow|root|port|guide|multiple|diagopen|command|partial|partition|wait|reject|unverified|unlocked|lost|timeout|recheck|file|locked|history|tool|crash|unsaved|backup|backup-lost|diagreset|reboot|exists|bootmodified</c> 실행이 끝나는 모양.</item>
/// <item><c>missing=adb,driver,efstools</c> 없는 필수 프로그램, <c>restart=driver</c>는 PC를 다시 시작해야 끝나는 필수 프로그램.</item>
/// <item><c>plan=fail</c>은 <c>plan</c> 실패, <c>boot=</c>, <c>left=</c>, <c>unrooted=</c>는 락할 때의 부팅 이미지 확인(언루팅·락의 대본과 같은 값), <c>exists=yes</c>는 변환할 이름의 파일이 있음.</item>
/// <item><c>image=notboot|kernel|nokernel|missing|slow</c>는 img 파일 검사(<c>kernel</c>은 init_boot, <c>nokernel</c>은 boot와 맞지 않음), <c>port=open|unknown</c>은 진단 포트, <c>bandset=diff</c>는 프로필의 밴드셋이 통합 밴드셋과 다름.</item>
/// </list>
/// </summary>
internal static partial class DevEngine
{
    private const string Efs = "common.step.efs.";
    private static readonly string AdvancedRun = DevOptions.Read("run") ?? "ok";
    private static readonly string[] AdvancedMissing = DevOptions.Read("missing")?.Split(',') ?? [];
    private static readonly string[] AdvancedRestart = DevOptions.Read("restart")?.Split(',') ?? [];
    private static readonly string AdvancedDevice =
        DevOptions.Read("device") ?? (DevOptions.Read("open") == "V04-01-007" ? "fastboot" : "adb");
    private static readonly string AdvancedSlot = DevOptions.Read("slot") ?? "a";

    private static double AdvancedPace => AdvancedRun == "slow" ? 6 : 1;

    /// <returns>고급 모드가 아니거나 여기서 정하지 않은 명령이면 null.</returns>
    private static Task? RunAdvanced(ScriptedSession session) => DevOptions.Page != AppPage.Advanced ? null : session.Command switch
    {
        "devices list" => AdvancedDevicesAsync(session),
        "dependencies check" => AdvancedDependenciesAsync(session),
        "patches status" when Profile == "latest" => AdvancedStatusAsync(session),
        "device reboot" => AdvancedRebootAsync(session),
        "boot check" => CheckBootAsync(session),
        "efs diag-status" => AdvancedAnswerAsync(session, 0.3, new { port = DevOptions.Read("port") ?? "closed", portName = (string?)null }),
        "image inspect" => InspectImageAsync(session),
        "efs open-diag" => AdvancedOpenDiagAsync(session),
        "run volte" => AdvancedVolteAsync(session),
        "run unlock" or "run lock" => AdvancedBootloaderAsync(session),
        "run flash" => AdvancedFlashAsync(session),
        "run efs" => AdvancedEfsAsync(session),
        "firmware convert-sin" => AdvancedConvertAsync(session),
        var command when command.StartsWith("plan ", StringComparison.Ordinal) => AdvancedPlanAsync(session),
        _ => null,
    };

    private static async Task AdvancedAnswerAsync(ScriptedSession session, double seconds, object data)
    {
        await DelayOrCancelAsync(session, seconds);
        session.Result(0, data: data);
    }

    private static async Task AdvancedDevicesAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.3);
        if (AdvancedDevice is "error" or "timeout")
        {
            session.Result(1, AdvancedDevice == "error" ? "tool-missing" : "timeout");
            return;
        }

        var hasDriver = AdvancedDevice is not ("bootloader" or "fastboot") || _driver is null;
        var target = Device(TargetSerial, MaskedTarget, AdvancedDevice switch
        {
            "bootloader" => "bootloader",
            "fastboot" => "fastbootd",
            "recovery" => "recovery",
            _ => "adb",
        }, hasDriver ? "device" : "no-driver", hasDriver ? TargetModel : null);
        var isAsked = AdvancedDevice is not ("bootloader" or "fastboot") || hasDriver && !session.Arguments.Contains("--no-slot");
        var fields = JsonSerializer.SerializeToNode(target)!;
        fields["slot"] = isAsked && AdvancedSlot != "none" ? AdvancedSlot : null;
        var waiting = Device("HQ63TEST00K9", "HQ63••••K9", "adb", "unauthorized", null);
        session.Result(0, data: new
        {
            devices = AdvancedDevice switch
            {
                "none" => [],
                "unauthorized" => [waiting],
                "many" => DeviceFields("six"),
                _ => [fields, waiting],
            },
        });
    }

    private static async Task AdvancedDependenciesAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.5);
        session.Result(0, items: new[] { "driver", "adb", "efstools" }.Select(id => new
        {
            id,
            nameKey = $"deps.item.{id}.name",
            kind = id == "efstools" ? "bundled" : "install",
            required = true,
            state = AdvancedMissing.Contains(id) ? "missing" : "installed",
            rebootPending = AdvancedRestart.Contains(id),
        }));
    }

    private static async Task AdvancedStatusAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.2);
        var isSame = DevOptions.Read("bandset") != "diff";
        session.Result(0, data: new
        {
            integrity = "ok",
            tag = StableTag,
            displayVersion = StableTag,
            commit = StableCommit,
            updatedAt = "2026-11-10T21:55:00Z",
            bandsetSame = new[] { "SKT", "KT", "LGU" }.SelectMany(carrier => new[] { 1, 2 }.Select(sim => new { carrier, sim, same = isSame })),
        });
    }

    private static async Task AdvancedPlanAsync(ScriptedSession session)
    {
        await DelayOrCancelAsync(session, 0.4);
        if (DevOptions.Read("plan") == "fail")
        {
            session.Result(1, "command-failed");
            return;
        }

        var isFlashing = session.Arguments.Contains("--method=flashing");
        string[] commands = session.Command switch
        {
            "plan efs open-diag" when ArgumentOf(session, "variant") == "mark4" => ["adb shell su -c setprop persist.usb.eng 1"],
            "plan efs open-diag" => [OpenDiagCommand],
            "plan run unlock" when isFlashing => ["adb reboot bootloader", "fastboot flashing unlock"],
            "plan run unlock" when session.Arguments.Contains("--code-stdin") => ["adb reboot bootloader", "fastboot oem unlock 0x••••"],
            "plan run unlock" => ["adb reboot bootloader", "fastboot oem unlock"],
            "plan run lock" => ["adb reboot bootloader", isFlashing ? "fastboot flashing lock" : "fastboot oem lock"],
            _ => [],
        };
        var isRisky = ArgumentOf(session, "partition")?.Split(',').Any(name => !name.Contains("boot", StringComparison.Ordinal)) == true;
        session.Result(
            0,
            data: new { commands, outputs = new[] { new { path = @"D:\SonyVoLTE\data\output\init_boot.img", exists = DevOptions.Read("exists") == "yes" } } },
            warnings: isRisky ? ["partition-risk"] : null);
    }

    private static async Task InspectImageAsync(ScriptedSession session)
    {
        var kind = DevOptions.Read("image");
        await DelayOrCancelAsync(session, kind == "slow" ? 60 : 0.5);
        if (kind == "missing")
        {
            session.Result(5, "file-missing");
            return;
        }

        bool? hasKernel = kind switch
        {
            "kernel" => true,
            "nokernel" => false,
            _ => null,
        };
        session.Result(0, data: new { isBootImage = kind != "notboot", hasKernel, bytes = 8_388_608, sha256 = StableCommit });
    }

    private static async Task AdvancedRebootAsync(ScriptedSession session)
    {
        var to = ArgumentOf(session, "to")!;
        var key = $"common.step.reboot.{(to is "system" or "bootloader" or "fastboot" or "recovery" ? to : "custom")}";
        await RunAdvancedAsync(session, async run =>
        {
            if (AdvancedDevice is "bootloader" or "fastboot" && _driver is not null)
            {
                await run.WaitForModeAsync(AdvancedDevice, id: "driver");
            }

            await run.StepAsync("reboot", "write", key, new { target = to }, to == "system" ? "adb reboot" : $"adb reboot {to}", string.Empty);
            if (ArgumentOf(session, "wait") is not null)
            {
                await run.WaitForModeAsync(to, 3);
            }
        });
    }

    private static Task AdvancedOpenDiagAsync(ScriptedSession session) => RunAdvancedAsync(session, async run =>
    {
        await run.StepAsync("root", "read", "common.step.root", null, "adb shell su -c id", "uid=0(root) gid=0(root)", action: "root-consent");
        await OpenDiagAsync(run);
    });

    private static Task OpenDiagAsync(AdvancedScript run) => run.StepAsync(
        "open", "write", "common.step.diag.open", null, DiagCommand(run.Session), string.Empty, 3, sent: async () =>
        {
            if (ArgumentOf(run.Session, "variant") != "mark4")
            {
                run.Check("efs.diag.log.switch", new { seconds = 10 });
            }

            run.Check("efs.diag.log.waiting");
            if (AdvancedRun is "guide" or "port")
            {
                await run.Session.Delay(3);
                run.Check("efs.diag.log.guide", level: "warning");
                run.Session.Action("usb-mode");
                await run.Session.Delay(3);
            }
        });

    private static string DiagCommand(ScriptedSession session) => ArgumentOf(session, "variant") == "mark4"
        ? "adb shell su -c setprop persist.usb.eng 1"
        : OpenDiagCommand;

    private static Task AdvancedVolteAsync(ScriptedSession session) => RunAdvancedAsync(session, async run =>
    {
        await run.StepAsync("root", "read", "common.step.root", null, "adb shell su -c id", "uid=0(root) gid=0(root)", action: "root-consent");
        await run.StepAsync("volte", "write", "common.step.volte", null, "adb shell su -c setprop persist.dbg.volte_avail_ovr 1", string.Empty);
        if (session.Arguments.Contains("--reboot-after"))
        {
            await run.StepAsync("reboot", "write", "common.step.reboot.system", null, "adb reboot", string.Empty);
            await run.StepAsync("wait", "read", "common.step.wait", new { mode = "ADB" }, "adb devices", $"{MaskedTarget} device", 3);
        }
    });

    private static async Task AdvancedBootloaderAsync(ScriptedSession session)
    {
        if (session.Arguments.Contains("--code-stdin"))
        {
            await session.ReceiveAsync();
        }

        var isFlashing = session.Arguments.Contains("--method=flashing");
        var name = session.Command == "run lock" ? "lock" : "unlock";
        await RunAdvancedAsync(session, async run =>
        {
            LogLockNote(session);
            if (AdvancedDevice == "adb")
            {
                await run.StepAsync("reboot", "write", "common.step.reboot.bootloader", null, "adb reboot bootloader", string.Empty);
            }

            await run.WaitForModeAsync("bootloader");
            if (AdvancedRun == "unlocked" && name == "unlock")
            {
                run.Skip("unlock", "common.step.unlock", "adv.bootloader.result.already");
                return;
            }

            await run.StepAsync(
                name,
                "write",
                $"common.step.{name}",
                null,
                isFlashing ? $"fastboot flashing {name}"
                    : session.Arguments.Contains("--code-stdin") ? "fastboot oem unlock 0x••••" : $"fastboot oem {name}",
                "OKAY [  0.052s]",
                3,
                isFlashing ? "device-confirm" : null);
        });
    }

    private static Task AdvancedFlashAsync(ScriptedSession session) => RunAdvancedAsync(session, async run =>
    {
        if (_driver is not null)
        {
            await run.WaitForModeAsync("fastboot");
        }

        await run.StepAsync("recheck", "read", "common.step.recheck", null, "fastboot devices", $"{MaskedTarget} fastboot");
        foreach (var partition in ArgumentOf(session, "partition")!.Split(','))
        {
            await run.StepAsync(
                partition, "write", "common.step.flash", new { partition }, $"fastboot flash {partition} \"{ArgumentOf(session, "file")}\"", "OK", 2,
                verdict: "common.flash.log.ok");
        }
    });

    private static Task AdvancedEfsAsync(ScriptedSession session)
    {
        var slots = new[] { 1, 2 }.Select(slot => (Slot: slot, Carrier: ArgumentOf(session, $"sim{slot}"))).Where(sim => sim.Carrier is not null).ToArray();
        var hasBackup = !session.Arguments.Contains("--no-backup");
        return RunAdvancedAsync(session, async run =>
        {
            await run.StepAsync("recheck", "read", "common.step.recheck", null, "adb devices", $"{MaskedTarget} device");
            await run.StepAsync("root", "read", "common.step.root", null, "adb shell su -c id", "uid=0(root) gid=0(root)", action: "root-consent");
            if (hasBackup)
            {
                session.StepStart("backup", "read", Efs + "backup");
                string[] partitions = ["fsc", "fsg", "modemst1", "modemst2"];
                for (var index = 0; index < partitions.Length; index++)
                {
                    session.Progress("backup", index / 4d, index + 1, 4);
                    session.Log("command", $"adb exec-out su -c dd if=/dev/block/by-name/{partitions[index]}");
                    await run.WaitAsync(1);
                    session.Verdict("common.efs.backup.log.saved", new { partition = partitions[index] }, "ok");
                }

                run.End("backup", "read", Efs + "backup", null);
            }

            if (ArgumentOf(session, "open-diag") == "auto")
            {
                await OpenDiagAsync(run);
            }

            foreach (var (slot, carrier) in slots)
            {
                await run.StepAsync(
                    $"sim{slot}", "write", Efs + "upload", new { slot }, $"EfsTools uploadDirectory -i \"{carrier}/sim{slot}\" -o / -v --verify", "Verified 66 files, 0 different", 3);
            }
        });
    }

    private static Task AdvancedConvertAsync(ScriptedSession session) =>
        RunAdvancedAsync(session, run => run.ConvertAsync(Path.GetFileName(ArgumentOf(session, "input"))!));

    /// <summary>단계를 차례로 보내다가 <c>run=</c>으로 고른 곳에서 끝낸다.</summary>
    private static async Task RunAdvancedAsync(ScriptedSession session, Func<AdvancedScript, Task> script)
    {
        var run = new AdvancedScript(session, WatchCancelAsync(session));
        (int Exit, string? Reason)? early = AdvancedRun switch
        {
            "recheck" => (1, "recheck"),
            "file" => (1, "recheck"),
            "locked" => (1, "locked"),
            "history" => (1, "history-unwritable"),
            "exists" => (5, "output-exists"),
            "multiple" => (1, "diag-multiple"),
            "tool" => (1, "tool-missing"),
            "partition" => (1, "partition-check"),
            "bootmodified" => (1, "boot-modified"),
            _ => null,
        };
        if (early is { } blocked)
        {
            await session.Delay(1);
            session.Result(
                blocked.Exit,
                blocked.Reason,
                data: new { mismatch = AdvancedRun == "recheck" ? "mode" : "file" },
                args: new { name = "adb.exe", partition = ArgumentOf(session, "partition")?.Split(',')[0] });
            return;
        }

        try
        {
            await script(run);
        }
        catch (AdvancedEndException)
        {
        }

        if (AdvancedRun == "crash")
        {
            return;
        }

        await CloseDiagAsync(run);
        var exit = run.Exit;
        session.Result(
            exit,
            run.Reason,
            ResultDataOf(session, run),
            run.Items,
            run.Args,
            cancelRequested: exit == 4,
            warnings: AdvancedRun == "unsaved" ? ["history-unsaved"] : null);
    }

    private static async Task CloseDiagAsync(AdvancedScript run)
    {
        if (run.Session.Command == "run efs" && run.HasWritten)
        {
            run.Session.StepStart("close", "write", "common.step.diag.close");
            await run.Session.Delay(3 * AdvancedPace);
            var isOk = AdvancedRun != "diagreset";
            run.Session.Verdict(isOk ? "efs.diag.log.reset" : "efs.diag.log.resetfailed", level: isOk ? "ok" : "error");
            run.Session.StepEnd("close", "write", isOk ? "done" : "failed");
        }
    }

    private static object? ResultDataOf(ScriptedSession session, AdvancedScript run) => session.Command switch
    {
        "firmware convert-sin" => new { path = Path.Combine(ArgumentOf(session, "output")!, "init_boot_X-FLASH-ALL-C93B.img") },
        "run efs" => new
        {
            sims = new[] { 1, 2 }.Where(slot => ArgumentOf(session, $"sim{slot}") is not null)
                .Select(slot => new
                {
                    slot,
                    status = run.StatusOf($"sim{slot}") ?? "waiting",
                }),
            diagReset = AdvancedRun == "diagreset" ? "failed" : "reset",
            backup = new { state = session.Arguments.Contains("--no-backup") ? "off" : "saved", path = @"D:\SonyVoLTE\data\backup\QV71••••A2-1" },
            cause = AdvancedRun == "backup-lost" ? "device-lost" : "read",
        },
        "run unlock" when run.StatusOf("unlock") == "skipped" => new { alreadyUnlocked = true },
        _ => null,
    };

    private sealed class AdvancedEndException : Exception;

    /// <summary>실행 하나의 진행 상태.</summary>
    private sealed class AdvancedScript(ScriptedSession session, Task cancelled)
    {
        private readonly List<object> _items = [];
        private readonly Dictionary<string, string> _statuses = [];
        private int _writes;

        public ScriptedSession Session { get; } = session;

        public int Exit { get; private set; }

        public string? Reason { get; private set; }

        public object? Args { get; private set; }

        public object Items => _items;

        public bool HasWritten => _writes > 0;

        public string? StatusOf(string id) => _statuses.GetValueOrDefault(id);

        public void Check(string key, object? args = null, string level = "normal") =>
            Session.Emit(new { type = "log", line = "check", level, key, args });

        public void Begin(string id, string kind, string key, object? args) => Session.StepStart(id, kind, key, args);

        public void End(string id, string kind, string key, object? args, string status = "done")
        {
            _statuses[id] = status;
            Session.StepEnd(id, kind, status);
            _items.Add(new { id, nameKey = key, args, status });
        }

        /// <summary>할 필요가 없는 단계. 이유만 로그에 남긴다.</summary>
        public void Skip(string id, string key, string reasonKey)
        {
            Check(reasonKey);
            _statuses[id] = "skipped";
            _items.Add(new { id, nameKey = key, status = "skipped" });
        }

        /// <summary>조회 단계에서는 취소를 바로 받는다.</summary>
        public async Task WaitAsync(double seconds)
        {
            if (await Task.WhenAny(cancelled, Session.Delay(seconds * AdvancedPace)) == cancelled)
            {
                Stop(4, null);
            }

            if (AdvancedRun is "backup" or "backup-lost")
            {
                Session.Verdict("common.efs.backup.log.failed", new
                {
                    partition = "fsc",
                    cause = new { key = "common.efs.backup.cause." + (AdvancedRun == "backup" ? "read" : "devicelost") },
                }, "error");
                Stop(1, "backup-failed");
            }
        }

        public async Task StepAsync(
            string id,
            string kind,
            string key,
            object? args,
            string command,
            string output,
            double seconds = 1.5,
            string? action = null,
            string? verdict = null,
            Func<Task>? sent = null)
        {
            if (cancelled.IsCompleted)
            {
                _items.Add(new { id, nameKey = key, args, status = "skipped" });
                Stop(4, null);
            }

            Begin(id, kind, key, args);
            if (action is not null)
            {
                Session.Action(action);
            }

            Session.Log("command", command);
            if (sent is not null)
            {
                await sent();
            }

            if (kind == "write")
            {
                _writes++;
                await Session.Delay(seconds * AdvancedPace);
            }
            else if (await Task.WhenAny(cancelled, Session.Delay(seconds * AdvancedPace)) == cancelled)
            {
                End(id, kind, key, args, "skipped");
                Stop(4, null);
            }

            if (FailureOf(key) is { } failure)
            {
                if (failure.Exit > 0)
                {
                    Session.Log("output", "error: failed", "error");
                    Session.Verdict("common.log.verdict.exitcode", new { code = failure.Reason == "diag-open-failed" ? 3 : 1 }, "error");
                }

                End(id, kind, key, args, failure.Status);
                if (failure.Exit > 0)
                {
                    Stop(failure.Exit, failure.Reason);
                }

                return;
            }

            if (output.Length > 0)
            {
                Session.Log("output", output);
            }

            if (verdict is not null)
            {
                Session.Verdict(verdict, args, "ok");
            }

            End(id, kind, key, args);
        }

        /// <summary>모드 연결 대기. Bootloader와 Fastboot의 기기에 드라이버가 없으면 그 안에서 연결한다.</summary>
        /// <param name="target">재부팅할 대상과 같은 이름(<c>bootloader</c>, <c>fastboot</c>). 나머지는 ADB다.</param>
        public Task WaitForModeAsync(string target, double seconds = 2, string id = "wait")
        {
            const string Key = "common.step.wait";
            var mode = target switch
            {
                "bootloader" => "Bootloader",
                "fastboot" => "Fastboot",
                _ => "ADB",
            };
            return mode == "ADB"
                ? StepAsync(id, "read", Key, new { mode }, "adb devices", $"{MaskedTarget} device", seconds)
                : StepAsync(id, "read", Key, new { mode }, "fastboot devices", $"{MaskedTarget} fastboot", seconds, sent: async () =>
                {
                    if (await ConnectDriverAsync(Session, mode, cancelled) is { } reason)
                    {
                        End(id, "read", Key, new { mode }, "failed");
                        Stop(1, reason);
                    }
                });
        }

        /// <summary>엔진이 직접 하므로 명령과 출력 줄이 없다.</summary>
        public async Task ConvertAsync(string file)
        {
            const string Key = "common.step.convert";
            Begin("convert", "read", Key, null);
            Check("common.convert.log.source", new { file, count = 1 });
            await WaitAsync(3);
            if (FailureOf(Key) is { Exit: > 0 } failure)
            {
                Session.Verdict("common.convert.log.failed", new { file, cause = new { key = "common.convert.cause.format" } }, "error");
                End("convert", "read", Key, null, failure.Status);
                Stop(failure.Exit, failure.Reason);
            }

            Session.Verdict("common.convert.log.ok", new { file = Path.ChangeExtension(file, ".img") }, "ok");
            End("convert", "read", Key, null);
        }

        /// <summary>고른 상황이 이 단계에서 실패하면 그 단계의 결과와 종료 코드.</summary>
        private (int Exit, string? Reason, string Status)? FailureOf(string key) => (AdvancedRun, key) switch
        {
            ("root", "common.step.root") => (1, "root-denied", "failed"),
            ("port", "common.step.diag.open") => (1, "diag-not-found", "failed"),
            ("diagopen", Efs + "upload") => (1, "diag-open-failed", "failed"),
            ("wait", "common.step.wait") => (Session.Command is "run unlock" or "run lock" ? 1 : 2, "device-not-found", "failed"),
            ("reboot", "common.step.reboot.system") => (2, "command-failed", "failed"),
            ("command", _) when IsMain(key) => (1, "command-failed", "failed"),
            ("reject", _) when IsMain(key) => (1, "not-applied", "failed"),
            ("unverified", _) when IsMain(key) => (0, null, "unknown"),
            ("lost" or "timeout", _) when IsMain(key) => (_writes > 1 ? 2 : 1, AdvancedRun == "lost" ? "device-lost" : "timeout", "unknown"),

            // 진단 포트 개방도 기록이라 첫 SIM은 그냥 지나간다.
            ("partial", Efs + "upload") when !_statuses.Keys.Any(id => id.StartsWith("sim", StringComparison.Ordinal)) => null,
            ("partial", _) when IsMain(key) && _writes > 1 => (2, "command-failed", "failed"),
            _ => null,
        };

        private static bool IsMain(string key) =>
            key is "common.step.unlock" or "common.step.lock" or "common.step.flash" or "common.step.volte" or "common.step.convert"
                or Efs + "upload" || key.StartsWith("common.step.reboot.", StringComparison.Ordinal) && key != "common.step.reboot.bootloader";

        private void Stop(int exit, string? reason)
        {
            Exit = exit;
            Reason = reason;
            Args = reason == "tool-missing" ? new { name = "adb.exe" } : null;
            throw new AdvancedEndException();
        }
    }
}
