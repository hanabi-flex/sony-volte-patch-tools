using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

/// <summary>부트로더 언락과 락(<c>V04-01-006</c>).</summary>
public sealed partial class BootloaderFeature(AdvancedPageViewModel page)
    : AdvancedFeature(page, AdvancedScreen.S006, "bootloader", "image")
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeIndex), nameof(IsUnlock), nameof(AgreeText))]
    public partial bool IsLock { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCodeEnabled), nameof(HasCodeError), nameof(CodeNoteText))]
    public partial bool UseFlashing { get; set; }

    [ObservableProperty]
    public partial bool IsAgreed { get; set; }

    /// <summary>입력란의 원문. 화면과 기록에 남기지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCodeError), nameof(CodeNoteText))]
    public partial string CodeInput { get; set; } = string.Empty;

    /// <summary>다른 제조사의 Bootloader는 드라이버를 연결하기 전까지 Fastboot로 보일 수 있다.</summary>
    public override DeviceModes Modes =>
        DeviceModes.Adb | DeviceModes.Bootloader | (UseFlashing ? DeviceModes.DriverlessFastboot : DeviceModes.None);

    public override string ConnectionNeedKey => "adv.bootloader.need.bootloader";

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb];

    public override bool IsReady => IsAgreed && !HasCodeError;

    protected override IReadOnlyList<string> DescriptionKeys =>
        ["adv.bootloader.desc.wipe", "adv.bootloader.desc.mode", "adv.bootloader.desc.adb"];

    public bool IsUnlock => !IsLock;

    public int ModeIndex
    {
        get => IsLock ? 1 : 0;
        set
        {
            if (value >= 0)
            {
                IsLock = value == 1;
            }
        }
    }

    public bool IsCodeEnabled => !UseFlashing;

    public bool HasCodeError => IsUnlock && !UseFlashing && CleanCode() is { Length: > 0 } code && !CodeFormat.IsMatch(code);

    public string CodeNoteText => Strings.Get(
        UseFlashing ? "adv.bootloader.code.unused"
        : HasCodeError ? "adv.bootloader.code.invalid"
        : "adv.bootloader.code.note");

    public string AgreeText => Strings.Get(IsLock ? "adv.bootloader.agree.lock" : "adv.bootloader.agree.unlock");

    [GeneratedRegex("^[0-9A-Fa-f]{16}$")]
    private static partial Regex CodeFormat { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces { get; }

    internal override void Enter()
    {
        IsLock = false;
        UseFlashing = false;
        Clear();
    }

    internal override void Leave() => Clear();

    internal override AdvancedJob CreateJob(DeviceInfo? device) =>
        new Job(
            device!,
            IsLock,
            UseFlashing,
            IsLock || UseFlashing || CleanCode() is not { Length: > 0 } code ? null : code.ToUpperInvariant(),
            new Verification());

    partial void OnIsLockChanged(bool value) => Clear();

    private void Clear()
    {
        CodeInput = string.Empty;
        IsAgreed = false;
    }

    private string CleanCode()
    {
        var code = Spaces.Replace(CodeInput, string.Empty);
        return code.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? code[2..] : code;
    }

    /// <summary>락하기 전의 부팅 이미지 확인. 다시 시도한 작업이 이어 쓴다.</summary>
    private sealed class Verification
    {
        /// <summary>로그와 작업 기록에 남길 문구. 마지막 확인이 순정이거나 체크를 받은 때만 있다.</summary>
        public string? Note { get; set; }
    }

    private sealed class Job(DeviceInfo device, bool isLock, bool isFlashing, string? code, Verification verification)
        : AdvancedJob(device, StartKey(device, isLock, isFlashing))
    {
        private readonly string _name = isLock ? "lock" : "unlock";

        private string StepKey => $"common.step.{_name}";

        public override EngineCommand Command
        {
            get
            {
                List<string> arguments = [SerialArgument];
                if (isFlashing)
                {
                    arguments.Add("--method=flashing");
                }

                if (code is not null)
                {
                    arguments.Add("--code-stdin");
                }

                arguments.Add("--reboot-first");
                if (isLock)
                {
                    arguments.Add("--allow-unverified");
                }

                arguments.Add("--yes");
                IReadOnlyList<string>? notes = verification.Note is { } note ? [note] : null;
                return EngineCommand.Run($"run {_name}", [.. arguments]) with
                {
                    History = new HistoryArguments($"adv.{_name}", "adv", Notes: notes),
                };
            }
        }

        public override async Task<bool> PrepareAsync(AdvancedPageViewModel page)
        {
            if (isLock && !await CheckBootAsync(page))
            {
                return false;
            }

            if (await page.PlanAsync(this) is not { } plan)
            {
                return false;
            }

            List<ConfirmField> fields = [DeviceField(plan)];
            if (!isLock && !isFlashing)
            {
                fields.Add(new ConfirmField("common.bootloader.code.label", new Message(
                    code is null ? "adv.bootloader.confirm.code.none" : "adv.bootloader.confirm.code.entered")));
            }

            fields.Add(new ConfirmField("common.command.label", MainCommandOf(plan)) { IsCommand = true });
            List<ConfirmNote> notes = [new(new Message("adv.bootloader.confirm.wipe"))];
            if (Device!.Mode == "adb")
            {
                notes.Add(new ConfirmNote(new Message("adv.bootloader.confirm.reboot")));
            }

            if (isFlashing)
            {
                notes.Add(new ConfirmNote(new Message("adv.bootloader.confirm.device")));
            }

            return await page.ConfirmAsync(this, new ConfirmRequest($"adv.bootloader.confirm.title.{_name}", $"adv.bootloader.confirm.{_name}")
            {
                Fields = fields,
                Notes = notes,
            });
        }

        public override void Start(EngineRun run)
        {
            if (code is not null)
            {
                _ = run.SendUnlockCodeAsync(code);
            }
        }

        public override void Follow(EngineEvent message)
        {
            switch (message)
            {
                case StepEvent { IsStart: true } step when step.NameKey == StepKey:
                    RunText = new Message($"adv.bootloader.run.{_name}");
                    break;
                case ActionEvent { Action: "device-confirm" }:
                    RunText = new Message($"adv.bootloader.run.device.{_name}");
                    break;
            }
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            if (!result.IsDone)
            {
                if (result.Reason == "boot-modified")
                {
                    verification.Note = null;
                }

                return Fail(page, result);
            }

            // 기기 화면에서 고르기 전에 명령이 끝나는 기기가 있다.
            var isUnknown = result.Items.Any(item => item.NameKey == StepKey && item.Status == "unknown");
            return new AdvancedOutcome(
                AdvancedScreen.S009,
                isUnknown ? StatusLineKind.Warning : StatusLineKind.Done,
                new Message(result.DataFlag("alreadyUnlocked") == true ? "adv.bootloader.result.already"
                    : isUnknown ? "adv.bootloader.result.unverified"
                    : $"adv.bootloader.result.{_name}"))
            {
                Notes =
                [
                    new AdvancedNote(
                        new Message("adv.bootloader.result.reboot"),
                        IsCaution: false,
                        new AdvancedNoteLink("adv.list.reboot", page.GoRebootCommand, "reboot")),
                ],
            };
        }

        public override AdvancedJob Retry(DeviceInfo? device) =>
            new Job(device!, isLock, isFlashing, code, verification);

        protected override Failure? Describe(AdvancedPageViewModel page, EngineResult result) => result.Reason switch
        {
            // 파란색 LED는 Xperia에만 맞다.
            "device-not-found" when isFlashing => new Failure(
                "adv.bootloader.error.wait",
                ["adv.bootloader.cause.connect", "adv.bootloader.cause.mode", "adv.bootloader.cause.driver"]),
            "device-not-found" => new Failure("adv.bootloader.error.wait", ["common.cause.connect", "common.cause.bootloader"]),
            "not-applied" => new Failure("adv.bootloader.error.rejected"),
            _ => null,
        };

        protected override Failure DescribeOther(EngineResult result) => new(
            "adv.bootloader.error.command",
            result.Reason != "command-failed" ? []
                : isFlashing ? ["adv.bootloader.cause.oem", "adv.bootloader.cause.device"]
                : !isLock && code is null ? ["adv.bootloader.cause.code"]
                : []);

        private static string StartKey(DeviceInfo device, bool isLock, bool isFlashing) =>
            device.Mode != "adb" ? (isLock ? "adv.bootloader.run.lock" : "adv.bootloader.run.unlock")
            : isFlashing ? "adv.bootloader.run.reboot.flashing"
            : "adv.bootloader.run.reboot";

        /// <summary>계획에는 재부팅 명령이 앞에 올 수 있다. 데이터를 지우는 마지막 명령만 보인다.</summary>
        private static string MainCommandOf(EngineResult plan) => plan.CommandsOf().LastOrDefault() ?? string.Empty;

        /// <summary>
        /// 순정 이미지로 부팅했는지 본다(V04-01 '락하기 전의 부팅 이미지 확인'). 순정이 아니면 막고, 알 수 없으면 체크를 받는다.
        /// </summary>
        private async Task<bool> CheckBootAsync(AdvancedPageViewModel page)
        {
            // 다시 시도하는 기기는 앞 실행이 모드를 바꿨을 수 있어 지금 목록에서 본다.
            var current = page.Monitor.Devices.FirstOrDefault(item => item.Serial == Device!.Serial);
            var isAdb = current is { IsSelectable: true, Info.Mode: "adb" };
            if (!isAdb && verification.Note is not null)
            {
                return true;
            }

            // ADB가 아니어도 언루팅 기록은 온다.
            verification.Note = null;
            if (await page.AskAsync(EngineCommand.Query("boot check", SerialArgument)) is not { } result)
            {
                return false;
            }

            var check = BootCheck.FromResult(result);
            if (check.State == BootState.Modified)
            {
                await page.ShowLockBlockedAsync(check);
                return false;
            }

            if (isAdb && check.State == BootState.Stock)
            {
                verification.Note = BootCheck.StockNote;
                return true;
            }

            var isOtherMode = current is not null && current.Info.Mode != "adb";
            if (!await page.ConfirmLockUnverifiedAsync(check, isOtherMode))
            {
                return false;
            }

            verification.Note = BootCheck.AcceptedNote;
            return true;
        }
    }
}

internal static class PlanResult
{
    /// <summary><c>plan</c>이 돌려준 명령어 원문.</summary>
    public static IReadOnlyList<string> CommandsOf(this EngineResult plan) =>
        plan.DataValue("commands") is { ValueKind: JsonValueKind.Array } commands
            ? [.. commands.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!)]
            : [];
}
