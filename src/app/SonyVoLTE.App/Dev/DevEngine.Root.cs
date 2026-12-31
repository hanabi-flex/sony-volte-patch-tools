using SonyVoLTE.Core;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>
/// 루팅의 대본. 상황은 인수로 고르고, 적지 않은 것은 모두 성공한다. 기기 연결은 언락의 <c>connect=</c>를 함께 쓴다.
/// <list type="bullet">
/// <item><c>convert=</c> sin 변환: slow, fail, copy, locked, history, crash. 언루팅도 함께 쓴다.</item>
/// <item><c>image=</c> 이미지 검사: slow, notimage, kernel, nokernel(init_boot와 boot에 각각 맞지 않음), fail, crash.
/// 패치한 파일은 stock, maybestock, unpatched(init_boot의 순정), mismatch(다른 원본), 언루팅의 순정 이미지는 magisk, modified, firmware, unverified</item>
/// <item><c>expected=boot</c> 연결한 기기가 보통 쓰는 파티션</item>
/// <item>
/// <c>fetch=</c> 기기에서 가져오기: slow(연결 확인에서 멈춤), copying(셋째 파일에서 멈춤), one, unverified, devices(기기 선택),
/// multiple, excluded, clock(기기의 시계가 바뀜), many(파일 선택), missing, mismatch, unfinished, othermode, storage,
/// nodevice, unauthorized, otherserial, save, tool, timeout, lost, crash
/// </item>
/// <item><c>push=</c> 파일 복사: slow, fail, nofile, timeout, lost, locked, history, tool, crash, unsaved</item>
/// <item><c>apk=</c> Magisk 설치: slow, fail, downgrade, tool, timeout, lost, crash</item>
/// <item><c>fastboot=</c> Fastboot 모드로 재부팅: slow, fail, otherserial, timeout, lost, locked, history, tool, crash</item>
/// <item>
/// <c>flash=</c> 플래싱: slow, nodevice, otherserial, othermode, file, partition, a, b(그 슬롯에서 실패), timeout, lost, crash,
/// rebootfail, rebootcrash, locked, history, tool, unsaved
/// </item>
/// </list>
/// 실패하는 모양은 처음 한 번만 실패해 다시 시도까지 확인할 수 있다.
/// </summary>
internal static partial class DevEngine
{
    private const string FlashKey = "common.step.flash";
    private const string WorkFolder = @"D:\SonyVoLTE\data\work";
    private const string StockSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string StockDigest = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private const string PatchedSha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly HashSet<string> RootUsed = [];
    private static readonly string? Expected = DevOptions.Read("expected");

    /// <returns>이 화면의 명령이 아니면 null.</returns>
    private static Task? RunRoot(ScriptedSession session)
    {
        // 다른 단계와 기타 도구도 같은 명령을 쓰므로 작업 이름으로 나눈다. 고급 모드는 먼저 답한다.
        var isRoot = ArgumentOf(session, "task") == "root";
        return session.Command switch
        {
            "image inspect" => InspectAsync(session),
            "devices wait" when Expected is not null && _mode == "adb" => WaitExpectedAsync(session),
            "firmware convert-sin" => ConvertAsync(session),
            "files pull-patched" => PullPatchedAsync(session),
            "files push" when isRoot => PushAsync(session),
            "apk install" when isRoot => InstallMagiskAsync(session),
            "device reboot" when isRoot && session.Arguments.Contains("--to=fastboot") => RebootToFastbootAsync(session),
            "run flash" when isRoot => RootFlashAsync(session),
            _ => null,
        };
    }

    /// <summary>인수로 고른 상황. 느린 것이 아니면 한 번만 돌려준다.</summary>
    private static string RootSituation(string name)
    {
        var value = DevOptions.Read(name) ?? "ok";
        return value == "slow" || RootUsed.Add(name) ? value : "ok";
    }

    private static async Task ConvertAsync(ScriptedSession session)
    {
        var situation = RootSituation("convert");
        session.StepStart("convert", "read", "common.step.convert", historyId: HistoryOf(session));
        session.Progress("convert", null);
        await DelayOrCancelAsync(session, situation == "slow" ? 60 : 1.5);
        if (situation == "crash")
        {
            return;
        }

        if (situation != "ok" && situation != "slow")
        {
            session.StepEnd("convert", "read", "failed");
            session.Result(1, situation == "copy" ? "save-failed" : ReasonOf(situation), historyId: HistoryOf(session));
            return;
        }

        session.StepEnd("convert", "read");
        var name = Path.GetFileNameWithoutExtension(ArgumentOf(session, "input")!);
        session.Result(
            0,
            data: new { path = $@"{WorkFolder}\{name}.img", sha256 = StockSha, pathBuild = "69.1.A.2.100" },
            historyId: HistoryOf(session));
    }

    private static async Task InspectAsync(ScriptedSession session)
    {
        var situation = RootSituation("image");
        var file = ArgumentOf(session, "file")!;
        await DelayOrCancelAsync(session, situation == "slow" ? 60 : 0.8);
        if (situation == "crash")
        {
            return;
        }

        if (situation == "fail" || file.Contains("missing", StringComparison.Ordinal))
        {
            session.Result(5, "file-missing");
            return;
        }

        // 앱이 변환한 파일만 변환 결과와 SHA-256이 같다. 기기에서 가져온 파일도 같은 폴더에 있다.
        var name = Path.GetFileName(file);
        var isStock = situation == "stock"
            || (file.StartsWith(WorkFolder, StringComparison.Ordinal) && !name.StartsWith("magisk", StringComparison.Ordinal));
        var isSigned = situation != "unverified"
            && (isStock
                || name.StartsWith("init_boot", StringComparison.Ordinal)
                || name.StartsWith("boot", StringComparison.Ordinal));
        session.Result(0, data: new
        {
            isBootImage = situation != "notimage",
            hasKernel = situation switch
            {
                "kernel" => true,
                "nokernel" or "unpatched" => false,
                _ => (bool?)null,
            },
            avbHashMatch = situation == "modified" ? false
                : isSigned || situation is "maybestock" or "unpatched" ? true
                : (bool?)null,
            avbSigned = isSigned ? true : (bool?)null,
            avbDigest = isSigned ? StockDigest : null,
            magisk = situation == "magisk",
            stockMatch = situation == "mismatch" ? false : (bool?)null,
            securityPatch = situation switch
            {
                "firmware" => "2026-06",
                "unverified" => null,
                _ => "2026-09",
            },
            pathBuild = (string?)null,
            bytes = 8388608,
            sha256 = isStock ? StockSha : PatchedSha,
        });
    }

    private static async Task PullPatchedAsync(ScriptedSession session)
    {
        var situation = RootSituation("fetch");
        session.StepStart("wait", "read", "common.step.wait", new { mode = "ADB" }, HistoryOf(session));
        if (situation == "unauthorized")
        {
            session.Action("usb-debugging-consent");
        }

        await DelayOrCancelAsync(session, situation == "slow" ? 60 : 1.5);
        var device = TargetDevice("adb");
        switch (situation)
        {
            case "devices":
                session.Result(5, "device-multiple", new { devices = DeviceFields(Devices) });
                return;
            case "nodevice":
                Fail("device-not-found");
                return;
            case "unauthorized":
                Fail("unauthorized");
                return;
            case "otherserial":
                Fail("device-other-serial");
                return;
            case "othermode":
                device = TargetDevice("fastbootd");
                Fail("device-other-mode");
                return;
            case "tool":
                Fail("tool-missing");
                return;
        }

        session.StepEnd("wait", "read");
        session.StepStart("pull", "read", "common.step.push");
        await DelayOrCancelAsync(session, 0.5);
        PatchedCandidate[] files =
        [
            new("magisk_patched-30700_ab12C.img", new DateTime(2026, 12, 30, 14, 32, 0, DateTimeKind.Local)),
            new("magisk_patched-30700_Xy7Qe.img", new DateTime(2026, 12, 30, 14, 5, 0, DateTimeKind.Local)),
            new("magisk_patched-30600_k3PzT.img", new DateTime(2026, 11, 12, 21, 48, 0, DateTimeKind.Local)),
        ];
        switch (situation)
        {
            case "multiple" or "excluded" or "clock" or "many":
                var shown = situation == "many"
                    ? files.Concat(Enumerable.Range(1, 5).Select(number => files[2] with { Name = $"magisk_patched-30600_old{number}x.img" }))
                    : files;
                session.Result(5, "file-multiple", new
                {
                    device,
                    candidates = shown.Select(file => file.ToFields()).ToArray(),
                    count = situation == "excluded" ? 4 : shown.Count(),
                    excluded = situation == "excluded" ? 1 : 0,
                    isTimeReliable = situation != "clock",
                });
                return;
            case "missing":
                Fail("file-missing");
                return;
            case "mismatch":
                Fail("stock-mismatch");
                return;
            case "unfinished":
                Fail("patch-unfinished");
                return;
            case "storage":
                Fail("storage-locked");
                return;
        }

        var selected = ArgumentOf(session, "name");
        var total = selected is null && situation is not ("one" or "unverified") ? 3 : 1;
        for (var current = 1; current <= (situation == "copying" ? total : 1); current++)
        {
            session.Progress("pull", null, current, total);
            await DelayOrCancelAsync(session, situation == "copying" && current == total ? 60 : 1.5);
        }

        switch (situation)
        {
            case "crash":
                return;
            case "save":
                Fail("save-failed");
                return;
            case "timeout" or "lost":
                Fail(ReasonOf(situation));
                return;
        }

        var taken = files.FirstOrDefault(file => file.Name == selected) ?? files[0] with { Name = selected ?? files[0].Name };
        session.StepEnd("pull", "read");
        session.Result(
            0,
            data: new
            {
                device,
                path = $@"{WorkFolder}\{taken.Name}",
                name = taken.Name,
                bytes = PatchedCandidate.Bytes,
                sha256 = PatchedSha,
                modifiedAt = taken.ModifiedAt,
                stockMatch = selected is null && situation != "unverified" && ArgumentOf(session, "stock") is not null ? true : (bool?)null,
                count = total,
                excluded = 0,
                isTimeReliable = true,
            },
            historyId: HistoryOf(session));

        void Fail(string reason) => session.Result(1, reason, new { device }, historyId: HistoryOf(session));
    }

    /// <summary>기기의 <c>Download</c> 폴더에 있는 예시 파일.</summary>
    private sealed record PatchedCandidate(string Name, DateTime Time)
    {
        public const int Bytes = 8388608;

        public string ModifiedAt => Time.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        public object ToFields() => new { name = Name, bytes = Bytes, modifiedAt = ModifiedAt };
    }

    private static async Task WaitExpectedAsync(ScriptedSession session)
    {
        session.StepStart("wait", "read", "common.step.wait", new { mode = "ADB" });
        await DelayOrCancelAsync(session, 1.5);
        session.Result(0, data: new
        {
            device = new
            {
                serial = TargetSerial,
                maskedSerial = MaskedTarget,
                mode = "adb",
                state = "device",
                modelName = "Xperia 1 IV",
                modelTraits = TraitsOf("Xperia 1 IV"),
                expectedPartition = Expected,
                build = "64.2.A.2.250",
            },
        });
    }

    private static Task PushAsync(ScriptedSession session)
    {
        var situation = RootSituation("push");
        if (situation == "nofile")
        {
            session.Result(5, "file-missing");
            return Task.CompletedTask;
        }

        var file = Path.GetFileName(ArgumentOf(session, "file")!);
        return RunOneWriteAsync(
            session,
            situation,
            ("push", "common.step.push", null),
            $"adb push \"./{file}\" \"/sdcard\"",
            $"./{file}: 1 file pushed, 0 skipped.",
            "adb: error: failed to get feature set: device not found");
    }

    private static Task InstallMagiskAsync(ScriptedSession session)
    {
        var situation = RootSituation("apk");
        return RunOneWriteAsync(
            session,
            situation,
            ("install", "common.step.install", new { name = "Magisk", code = "INSTALL_FAILED_VERSION_DOWNGRADE" }),
            "adb install \"./Magisk.apk\"",
            "Success",
            situation == "downgrade"
                ? "adb: failed to install ./Magisk.apk: Failure [INSTALL_FAILED_VERSION_DOWNGRADE]"
                : "adb: failed to install ./Magisk.apk: Failure [INSTALL_FAILED_INSUFFICIENT_STORAGE]");
    }

    /// <summary>기록 단계 하나로 끝나는 명령. 중지해도 실제 결과로 끝난다.</summary>
    /// <param name="step">단계의 id, 이름과 인수. 인수는 <c>downgrade</c>일 때만 결과의 항목에 붙인다.</param>
    private static async Task RunOneWriteAsync(
        ScriptedSession session, string situation, (string Id, string NameKey, object? Args) step, string command, string output, string error)
    {
        if (situation is "locked" or "history" or "tool")
        {
            await session.Delay(0.3);
            session.Result(1, ReasonOf(situation));
            return;
        }

        var cancelled = WatchCancelAsync(session);
        session.StepStart(step.Id, "write", step.NameKey, new { name = "Magisk" }, HistoryOf(session));
        session.Log("command", command);
        session.Progress(step.Id, null);
        await session.Delay(situation == "slow" ? 15 : 2);
        if (situation == "crash")
        {
            return;
        }

        var isDone = situation is "ok" or "slow" or "unsaved";
        if (situation is not ("timeout" or "lost"))
        {
            session.Log("output", isDone ? output : error, isDone ? "normal" : "error");
        }

        var status = isDone ? "done" : situation is "timeout" or "lost" ? "unknown" : "failed";
        session.StepEnd(step.Id, "write", status);
        session.Result(
            isDone ? 0 : 1,
            isDone ? null : ReasonOf(situation),
            items: new[] { new { id = step.Id, nameKey = step.NameKey, status, args = situation == "downgrade" ? step.Args : null } },
            cancelRequested: cancelled.IsCompleted,
            historyId: HistoryOf(session),
            warnings: situation == "unsaved" ? ["history-unsaved"] : null);
    }

    private static async Task RebootToFastbootAsync(ScriptedSession session)
    {
        var situation = RootSituation("fastboot");
        if (situation == "otherserial")
        {
            await session.Delay(0.5);
            session.Result(1, "device-other-serial");
            return;
        }

        await RunOneWriteAsync(
            session,
            situation,
            ("reboot-fastboot", "common.step.reboot.fastboot", null),
            "adb reboot fastboot",
            string.Empty,
            "error: closed");
        _mode = situation is "ok" or "slow" ? "fastbootd" : _mode;
    }

    private static async Task RootFlashAsync(ScriptedSession session)
    {
        var situation = RootSituation("flash");
        var partition = ArgumentOf(session, "partition")!;
        var file = Path.GetFileName(ArgumentOf(session, "file")!);
        if (situation is "locked" or "history" or "tool")
        {
            await session.Delay(0.3);
            session.Result(1, ReasonOf(situation));
            return;
        }

        var isHeld = false;
        var cancelled = WatchCancelAsync(session, value => isHeld = value);
        session.StepStart("wait", "read", "common.step.wait", new { mode = "Fastboot" });
        session.Log("command", "fastboot devices");
        await Task.WhenAny(cancelled, session.Delay(situation == "slow" ? 12 : 2));
        var driverReason = situation is "nodevice" or "otherserial" ? null
            : await ConnectDriverAsync(session, "Fastboot", cancelled, () => isHeld);

        if (cancelled.IsCompleted)
        {
            session.StepEnd("wait", "read", "skipped");
            session.Result(4, items: Slots("skipped", "skipped"), cancelRequested: true, historyId: HistoryOf(session));
            return;
        }

        var (reason, mismatch) = driverReason is not null ? (driverReason, null) : situation switch
        {
            "nodevice" => ("device-not-found", null),
            "otherserial" => ("device-other-serial", null),
            "othermode" => ("recheck", "mode"),
            "file" => ("recheck", "file"),
            "partition" => ("partition-check", null),
            _ => ((string?)null, (string?)null),
        };
        if (reason is not null)
        {
            _mode = mismatch == "mode" ? "adb" : _mode;
            session.StepEnd("wait", "read", "failed");
            session.Result(1, reason, new { mismatch }, Slots("skipped", "skipped"), historyId: HistoryOf(session));
            return;
        }

        session.Log("output", $"{MaskedTarget}\tfastboot");
        session.StepEnd("wait", "read");
        session.StepStart("recheck", "read", "common.step.recheck");
        await session.Delay(0.3);
        session.StepEnd("recheck", "read");

        foreach (var slot in new[] { "a", "b" })
        {
            var name = $"{partition}_{slot}";
            session.StepStart(name, "write", FlashKey, new { partition = name });
            session.Log("command", $"fastboot flash {name} \"./{file}\"");
            await session.Delay(situation == "slow" ? 12 : 3);
            if (situation == "crash" && slot == "b")
            {
                return;
            }

            var isUnknown = situation is "timeout" or "lost" && slot == "b";
            if (situation == slot || isUnknown)
            {
                var status = isUnknown ? "unknown" : "failed";
                if (!isUnknown)
                {
                    session.Log("output", "FAILED (Write to device failed)", "error");
                }

                session.Verdict($"common.flash.log.{status}", new { partition = name }, "error");
                session.StepEnd(name, "write", status);
                session.Result(
                    slot == "a" ? 1 : 2,
                    ReasonOf(situation),
                    items: slot == "a" ? Slots(status, "skipped") : Slots("done", status),
                    cancelRequested: cancelled.IsCompleted,
                    historyId: HistoryOf(session));
                return;
            }

            session.Log("output", "OK");
            session.Verdict("common.flash.log.ok", new { partition = name }, "ok");
            session.StepEnd(name, "write");
            if (cancelled.IsCompleted)
            {
                session.Result(4, items: Slots("done", slot == "a" ? "skipped" : "done"), cancelRequested: true, historyId: HistoryOf(session));
                return;
            }
        }

        session.StepStart("reboot", "write", "common.step.reboot.system");
        session.Log("command", "fastboot reboot");
        await session.Delay(1.5);
        if (situation == "rebootcrash")
        {
            return;
        }

        var hasRebooted = situation != "rebootfail";
        _mode = hasRebooted ? "adb" : _mode;
        session.StepEnd("reboot", "write", hasRebooted ? "done" : "failed");
        session.Result(
            hasRebooted ? 0 : 2,
            hasRebooted ? null : "command-failed",
            items: Slots("done", "done", hasRebooted ? "done" : "failed"),
            historyId: HistoryOf(session),
            warnings: situation == "unsaved" ? ["history-unsaved"] : null);

        object[] Slots(string first, string second, string reboot = "skipped") =>
        [
            Slot("a", first),
            Slot("b", second),
            Item("reboot", "common.step.reboot.system", reboot),
        ];

        object Slot(string slot, string status) =>
            new { id = $"{partition}_{slot}", nameKey = FlashKey, args = new { partition = $"{partition}_{slot}" }, status };
    }
}
