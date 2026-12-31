using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

public enum RebootTarget
{
    System,
    Bootloader,
    Fastboot,
    Recovery,
    Custom,
}

/// <summary>재부팅(<c>V04-01-005</c>).</summary>
public sealed partial class RebootFeature(AdvancedPageViewModel page) : AdvancedFeature(page, AdvancedScreen.S005, "reboot", "connect")
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetIndex), nameof(IsCustom), nameof(CustomErrorText), nameof(CommandText))]
    public partial RebootTarget Target { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomErrorText), nameof(CommandText))]
    public partial string CustomValue { get; set; } = string.Empty;

    public override DeviceModes Modes => DeviceModes.Adb | DeviceModes.Bootloader | DeviceModes.Fastboot;

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb];

    public override bool IsReady => !IsCustom || CustomFormat.IsMatch(CustomValue);

    public override string ExtraLabel => ExtraText.Length == 0 ? string.Empty : Strings.Get("common.device.slot.label");

    /// <summary>대상 기기의 부팅 슬롯. 대상이 없거나 드라이버가 없으면 비어 있다.</summary>
    public override string ExtraText => Page.Monitor.Target is { State: DeviceInfo.Ready } device
        ? device.Slot switch
        {
            "a" => "A",
            "b" => "B",
            _ => Strings.Get("common.device.slot.unknown"),
        }
        : string.Empty;

    /// <summary>라디오 묶음의 고른 자리. 다시 그리는 동안의 -1은 받지 않는다.</summary>
    public int TargetIndex
    {
        get => (int)Target;
        set
        {
            if (value >= 0)
            {
                Target = (RebootTarget)value;
            }
        }
    }

    public bool IsCustom => Target == RebootTarget.Custom;

    public string CustomErrorText =>
        IsCustom && CustomValue.Length > 0 && !IsReady ? Strings.Get("adv.reboot.custom.invalid") : string.Empty;

    /// <summary>실행할 명령어. 대상 기기가 없으면 쓸 도구를 모르므로 비어 있다.</summary>
    public string CommandText
    {
        get
        {
            if (Page.Monitor.Target is not { } device)
            {
                return string.Empty;
            }

            var tool = device.Mode == "adb" ? "adb" : "fastboot";
            return EngineTarget is "" or "system"
                ? $"{tool} reboot"
                : $"{tool} reboot {EngineTarget}";
        }
    }

    [GeneratedRegex("^[a-z0-9_][a-z0-9_-]{0,31}$")]
    private static partial Regex CustomFormat { get; }

    private string EngineTarget => IsCustom ? CustomValue : Target.ToString().ToLowerInvariant();

    internal override void Enter()
    {
        Target = RebootTarget.System;
        CustomValue = string.Empty;
    }

    internal override void OnDevicesUpdated() => OnPropertyChanged(nameof(CommandText));

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(device!, Target, EngineTarget);

    private sealed class Job(DeviceInfo device, RebootTarget target, string value) : AdvancedJob(device, "common.flash.status.rebooting")
    {
        private bool _isRebooting;

        public override EngineCommand Command
        {
            get
            {
                List<string> arguments = [SerialArgument, $"--to={value}", "--yes"];
                if (target is RebootTarget.System or RebootTarget.Bootloader or RebootTarget.Fastboot)
                {
                    arguments.Add(target == RebootTarget.System ? "--wait=180" : "--wait=60");
                }

                return Run("device reboot", "adv.reboot", [.. arguments]) with { Kind = EngineTaskKind.Write };
            }
        }

        protected override IReadOnlyList<string> RunCauses => Device!.Mode switch
        {
            "bootloader" => ["common.cause.connect", "common.cause.bootloader"],
            "fastbootd" => ["common.cause.connect", "common.cause.fastboot"],
            _ => AdbCauses,
        };

        public override void Follow(EngineEvent message)
        {
            if (message is not StepEvent { IsStart: true } step)
            {
                return;
            }

            // 기기에 드라이버가 없으면 재부팅 명령을 보내기 전에도 같은 단계로 기다린다.
            if (step.NameKey != "common.step.wait")
            {
                _isRebooting = true;
            }
            else if (_isRebooting)
            {
                RunText = new Message("adv.reboot.run.wait");
            }
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            if (!result.HasRebooted())
            {
                return Fail(page, result);
            }

            if (result.Reason is "uac" or "driver-failed" or "driver-missing" or "locked")
            {
                return new AdvancedOutcome(AdvancedScreen.S009, StatusLineKind.Warning, new Message("adv.reboot.result.driver"));
            }

            var (kind, text) = result.WaitMessage(target switch
            {
                RebootTarget.Bootloader => DeviceModes.Bootloader,
                RebootTarget.Fastboot => DeviceModes.Fastboot,
                _ => DeviceModes.Adb,
            });
            return new AdvancedOutcome(AdvancedScreen.S009, kind, text ?? new Message("adv.reboot.result.sent"));
        }

        public override AdvancedJob Retry(DeviceInfo? device) => new Job(device!, target, value);
    }
}

/// <summary>재부팅과 재연결 대기의 결과. 재부팅과 VoLTE 활성화 설정이 같이 쓴다.</summary>
internal static class RebootResult
{
    public static bool HasRebooted(this EngineResult result) =>
        result.IsDone && result.Items.Count == 0
        || result.Items.Any(item => item is { Status: "done" } && item.NameKey?.StartsWith("common.step.reboot.", StringComparison.Ordinal) == true);

    /// <summary>재연결의 결과 문구. 기다리지 않았거나 사용자가 멈췄으면 null이다.</summary>
    public static (StatusLineKind Kind, Message? Text) WaitMessage(this EngineResult result, DeviceModes mode)
    {
        // 재부팅 명령을 보내기 전에 드라이버를 연결했으면 같은 이름의 항목이 앞에도 있다.
        var status = result.Items.LastOrDefault(item => item.NameKey == "common.step.wait")?.Status;
        return status switch
        {
            "done" => (StatusLineKind.Done, new Message("adv.reboot.result.reconnected", new Dictionary<string, object>
            {
                ["mode"] = mode == DeviceModes.Adb ? "ADB" : mode.ToString(),
            })),
            null or "skipped" => (StatusLineKind.Done, null),
            _ => (StatusLineKind.Warning, new Message("adv.reboot.result.timeout")),
        };
    }
}
