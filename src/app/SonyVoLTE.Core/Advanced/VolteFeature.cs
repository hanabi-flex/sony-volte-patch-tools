using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

/// <summary>VoLTE 활성화 설정(<c>V04-01-013</c>).</summary>
public sealed partial class VolteFeature(AdvancedPageViewModel page) : AdvancedFeature(page, AdvancedScreen.S013, "volte", "efs")
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandText))]
    public partial bool RebootsAfter { get; set; } = true;

    public override DeviceModes Modes => DeviceModes.Adb;

    public override string ConnectionNeedKey => "adv.efs.need.adb";

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb];

    public override string Caption => Strings.Get("adv.volte.note");

    public string CommandText => string.Join('\n', new[] { "ims", "volte", "vt", "wfc" }
        .Select(name => $"adb shell su -c setprop persist.dbg.{name}_avail_ovr 1")
        .Concat(RebootsAfter ? ["adb reboot"] : []));

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(device!, RebootsAfter);

    private sealed class Job(DeviceInfo device, bool rebootsAfter) : AdvancedJob(device)
    {
        private const string VolteKey = "common.step.volte";

        public override EngineCommand Command
        {
            get
            {
                List<string> arguments = [SerialArgument, "--wait-root=60"];
                if (rebootsAfter)
                {
                    arguments.AddRange(["--reboot-after", "--reconnect-timeout=180"]);
                }

                return Run("run volte", "adv.volte", [.. arguments, "--yes"]);
            }
        }

        protected override IReadOnlyList<string> RunCauses => RootCauses;

        public override void Follow(EngineEvent message)
        {
            switch (message)
            {
                case StepEvent { IsStart: true, NameKey: "common.step.root" } or ActionEvent { Action: "root-consent" }:
                    RunText = new Message("adv.run.root");
                    break;
                case StepEvent { IsStart: true, NameKey: VolteKey }:
                    RunText = new Message("adv.volte.run");
                    break;
                case StepEvent { IsStart: true, NameKey: "common.step.reboot.system" }:
                    RunText = new Message("common.flash.status.rebooting");
                    break;
                case StepEvent { IsStart: true, NameKey: "common.step.wait" }:
                    RunText = new Message("adv.reboot.run.wait");
                    break;
            }
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            if (!result.IsDone && !result.HasDone(VolteKey))
            {
                return Fail(page, result);
            }

            // 설정은 재부팅해야 반영되므로 재부팅하지 않았으면 이유와 관계없이 알린다.
            List<AdvancedNote> notes = [];
            if (!rebootsAfter || !result.HasRebooted())
            {
                notes.Add(new AdvancedNote(new Message("adv.volte.result.reboot"), IsCaution: true));
            }
            else if (result.WaitMessage(DeviceModes.Adb) is { Text: { } text } wait)
            {
                notes.Add(new AdvancedNote(text, wait.Kind == StatusLineKind.Warning));
            }

            notes.Add(new AdvancedNote(new Message("adv.volte.result.call"), IsCaution: false));
            return new AdvancedOutcome(AdvancedScreen.S009, StatusLineKind.Done, new Message("adv.volte.result.ok")) { Notes = notes };
        }

        public override AdvancedJob Retry(DeviceInfo? device) => new Job(device!, rebootsAfter);
    }
}
