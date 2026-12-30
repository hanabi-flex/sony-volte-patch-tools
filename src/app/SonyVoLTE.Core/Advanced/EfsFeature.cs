using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.Advanced;

/// <summary>SIM 슬롯에 올릴 EFS 프로필의 통신사. U+는 저장소의 <c>LGU</c> 폴더를 쓴다.</summary>
public enum Carrier
{
    None,
    Skt,
    Kt,
    Lgu,
}

/// <summary>EFS 업로드(<c>V04-01-010</c>). 통신사 선택은 페이지에 머무는 동안 기억한다.</summary>
public sealed partial class EfsFeature : AdvancedFeature
{
    private readonly FixedPatchChoice _fixed1;
    private readonly FixedPatchChoice _fixed2;
    private EngineResult? _status;

    public EfsFeature(AdvancedPageViewModel page)
        : base(page, AdvancedScreen.S010, "efs", "efs")
    {
        _fixed1 = new FixedPatchChoice(value => Fixes1 = value);
        _fixed2 = new FixedPatchChoice(value => Fixes2 = value);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Sim1Index), nameof(CanFix1))]
    public partial Carrier Sim1 { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Sim2Index), nameof(CanFix2))]
    public partial Carrier Sim2 { get; set; }

    [ObservableProperty]
    public partial bool OpensDiag { get; set; } = true;

    [ObservableProperty]
    public partial bool BacksUp { get; set; } = true;

    [ObservableProperty]
    public partial bool UsesGlobalBandset { get; set; }

    [ObservableProperty]
    public partial bool Fixes1 { get; set; }

    [ObservableProperty]
    public partial bool Fixes2 { get; set; }

    public override DeviceModes Modes => DeviceModes.Adb;

    public override string ConnectionNeedKey => "adv.efs.need.adb";

    public override string? InputNeedKey => _status switch
    {
        null => null,
        { IsDone: false } => "adv.efs.profile.error",
        _ => Integrity switch
        {
            "ok" when Commit is not null => null,
            "damaged" => "adv.efs.error.cache",
            "none" => "adv.efs.profile.need",
            _ => "adv.efs.profile.error",
        },
    };

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb, AdvancedTools.Driver, AdvancedTools.EfsTools];

    public override bool IsReady => HasProfile && (Sim1 != Carrier.None || Sim2 != Carrier.None);

    public override string ExtraLabel => Strings.Get("common.profile.label");

    public override string ExtraText => _status is null ? Strings.Get("common.status.checking")
        : Integrity == "none" ? Strings.Get("common.status.none")
        : Tag is null ? Strings.Get("common.profile.unknown")
        : Strings.Format(IsProfileDamaged ? "common.profile.damaged" : "common.profile.version", new Dictionary<string, object>
        {
            ["version"] = Version,
            ["channel"] = Strings.Get(PatchTag.ChannelOf(Tag) == PatchChannel.Lab ? "common.profile.channel.lab" : "common.profile.channel.stable"),
        });

    public bool IsProfileDamaged => Integrity == "damaged";

    /// <summary>프로필을 조회한 결과가 있다.</summary>
    internal bool HasStatus => _status is not null;

    public bool HasProfile => _status is not null && InputNeedKey is null;

    /// <summary>슬롯마다 고른 막대의 자리.</summary>
    public int Sim1Index
    {
        get => (int)Sim1;
        set => Sim1 = value < 0 ? Sim1 : (Carrier)value;
    }

    public int Sim2Index
    {
        get => (int)Sim2;
        set => Sim2 = value < 0 ? Sim2 : (Carrier)value;
    }

    public bool CanFix1 => Sim1 != Carrier.None;

    public bool CanFix2 => Sim2 != Carrier.None;

    /// <summary>고른 SIM의 프로필에 글로벌 밴드셋이 이미 들어 있으면 켤 필요가 없다.</summary>
    public bool CanUseBandset => Slots is not { Count: > 0 } slots || !slots.All(slot => SameBandsets.Contains((slot.Carrier, slot.Number)));

    public string BandsetText => Strings.Get(CanUseBandset ? "common.efs.bandset.desc" : "common.efs.bandset.same");

    /// <summary>대상 기기가 고정 패치를 쓰는 기종이다. 모르면 아닌 것으로 본다.</summary>
    private bool IsFixedPatchModel => Page.Monitor.Target?.Has(ModelTraits.SoftbankModem) == true;

    private string? Integrity => _status is { IsDone: true } status ? status.DataText("integrity") : null;

    private string? Tag => _status is { IsDone: true } status ? status.DataText("tag") : null;

    private string? Commit => _status?.DataText("commit");

    private string Version => _status?.DataText("displayVersion") ?? Tag ?? string.Empty;

    private IReadOnlyList<Slot> Slots =>
        [.. new[] { new Slot(1, Sim1, Fixes1), new Slot(2, Sim2, Fixes2) }.Where(slot => slot.Carrier != Carrier.None)];

    private HashSet<(Carrier Carrier, int Slot)> SameBandsets { get; set; } = [];

    /// <summary><c>patches status</c>의 결과를 받았다.</summary>
    internal void ShowStatus(EngineResult status)
    {
        _status = status;
        SameBandsets = [.. ReadBandsets(status)];
        Refresh();
        UpdateBandset();
    }

    /// <summary>대상 기기가 바뀌어 고정 패치의 기본값을 다시 정한다.</summary>
    internal override void OnDevicesUpdated()
    {
        _fixed1.Decide(CanFix1, IsFixedPatchModel);
        _fixed2.Decide(CanFix2, IsFixedPatchModel);
    }

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(
        device!, Slots, new Options(OpensDiag, BacksUp, UsesGlobalBandset, Version, Commit!));

    partial void OnSim1Changed(Carrier value)
    {
        _fixed1.Decide(CanFix1, IsFixedPatchModel);
        UpdateBandset();
    }

    partial void OnSim2Changed(Carrier value)
    {
        _fixed2.Decide(CanFix2, IsFixedPatchModel);
        UpdateBandset();
    }

    partial void OnFixes1Changed(bool value) => _fixed1.Remember(value);

    partial void OnFixes2Changed(bool value) => _fixed2.Remember(value);

    private static IEnumerable<(Carrier Carrier, int Slot)> ReadBandsets(EngineResult status)
    {
        if (status.DataValue("bandsetSame") is not { ValueKind: JsonValueKind.Array } items)
        {
            yield break;
        }

        foreach (var item in items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object))
        {
            if (item.TryGetProperty("same", out var same) && same.ValueKind == JsonValueKind.True
                && item.TryGetProperty("sim", out var sim) && sim.ValueKind == JsonValueKind.Number
                && item.TryGetProperty("carrier", out var carrier) && carrier.ValueKind == JsonValueKind.String
                && Enum.TryParse<Carrier>(carrier.GetString(), ignoreCase: true, out var known))
            {
                yield return (known, sim.GetInt32());
            }
        }
    }

    private void UpdateBandset()
    {
        UsesGlobalBandset &= CanUseBandset;
        OnPropertyChanged(nameof(CanUseBandset));
        OnPropertyChanged(nameof(BandsetText));
    }

    private sealed record Slot(int Number, Carrier Carrier, bool IsFixed)
    {
        public string Folder => Carrier.ToString().ToUpperInvariant();

        public Message Name => new($"common.carrier.{Carrier.ToString().ToLowerInvariant()}");

        public Dictionary<string, object> Args => new() { ["slot"] = Number, ["carrier"] = Name };
    }

    private sealed record Options(bool OpensDiag, bool BacksUp, bool UsesGlobalBandset, string Version, string Commit);

    private sealed class Job(DeviceInfo device, IReadOnlyList<Slot> slots, Options options) : AdvancedJob(device)
    {
        private const int BackupPartitions = 4;
        private const string UploadKey = "common.step.efs.upload";

        private readonly HashSet<int> _done = [];
        private string? _backupStep;
        private string? _uploadStep;
        private int _startedSims;
        private int _finishedSims;

        public override EngineCommand Command
        {
            get
            {
                List<string> arguments = [SerialArgument, .. slots.Select(slot => $"--sim{slot.Number}={slot.Folder}"), $"--commit={options.Commit}"];
                if (!options.BacksUp)
                {
                    arguments.Add("--no-backup");
                }

                if (options.UsesGlobalBandset)
                {
                    arguments.Add("--bandset=global");
                }

                if (slots.Any(slot => slot.IsFixed))
                {
                    arguments.Add($"--fixed={string.Join(',', slots.Where(slot => slot.IsFixed).Select(slot => slot.Number))}");
                }

                return Run(
                    "run efs",
                    "adv.efs",
                    [
                        .. arguments,
                        options.OpensDiag ? "--open-diag=auto" : "--open-diag=never",
                        "--diag-timeout=180",
                        "--wait-root=60",
                        "--yes",
                    ]);
            }
        }

        protected override IReadOnlyList<string> RunCauses => ["common.cause.connect", "common.cause.root", "adv.efs.cause.mtp"];

        protected override string FileChangedKey => "adv.efs.error.cache";

        public override async Task<bool> PrepareAsync(AdvancedPageViewModel page)
        {
            if (await page.PlanAsync(this) is not { } plan)
            {
                return false;
            }

            List<object> chosen = [];
            if (options.OpensDiag)
            {
                chosen.Add(new Message("common.step.diag.open"));
            }

            if (options.UsesGlobalBandset)
            {
                chosen.Add(new Message("efs.confirm.bandset"));
            }

            chosen.AddRange(slots.Where(slot => slot.IsFixed).Select(slot => new Message("adv.efs.confirm.fixed", slot.Args)));
            return await page.ConfirmAsync(this, new ConfirmRequest("adv.efs.confirm.title", "adv.efs.confirm.upload")
            {
                Fields =
                [
                    DeviceField(plan),
                    new ConfirmField("adv.efs.confirm.profile", new Message("adv.efs.confirm.profile.value", new Dictionary<string, object>
                    {
                        ["version"] = options.Version,
                        ["commit"] = PatchTag.Shorten(options.Commit),
                    })),
                    .. slots.Select(slot => new ConfirmField(
                        $"common.efs.sim{slot.Number}",
                        new Message("adv.efs.confirm.slot.value", new Dictionary<string, object>
                        {
                            ["carrier"] = slot.Name,
                            ["path"] = $"{slot.Folder}/sim{slot.Number}/",
                        }))),
                    new ConfirmField(
                        "adv.efs.confirm.options", chosen.Count > 0 ? chosen.ToArray() : new Message("common.status.none")),
                    new ConfirmField("common.efs.backup.title", new Message(
                        options.BacksUp ? "adv.efs.confirm.backup.on" : "adv.efs.confirm.backup.off")),
                ],
                Notes = Device?.Has(ModelTraits.SoftbankModem) == true
                    ? [new ConfirmNote(new Message("adv.efs.confirm.modem"), IsCaution: true)]
                    : [],
            });
        }

        public override void Follow(EngineEvent message)
        {
            switch (message)
            {
                case StepEvent { IsStart: true } step:
                    StartStep(step);
                    break;
                case StepEvent { IsStart: false } step when step.Id == _uploadStep:
                    _finishedSims++;
                    _uploadStep = null;
                    Progress = Math.Min(1, (double)_finishedSims / slots.Count);
                    break;
                case ActionEvent { Action: "root-consent" } when _startedSims == 0:
                    RunText = new Message("adv.run.root");
                    break;
                case ActionEvent { Action: "usb-mode" }:
                    RunText = new Message("common.efs.diagguide.body");
                    break;
                case ProgressEvent { Current: { } current, Total: { } total and > 0 } progress when progress.Id == _backupStep:
                    ShowBackup(current, total, progress.Value);
                    break;
            }
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            var statuses = StatusesOf(result);
            foreach (var slot in slots.Where(slot => result.IsDone || statuses.GetValueOrDefault(slot.Number) == "done"))
            {
                _done.Add(slot.Number);
            }

            IReadOnlyList<Func<Strings, string>> items = [.. slots.Select(slot => ItemOf(slot, statuses.GetValueOrDefault(slot.Number)))];
            var hasResetFailed = result.DataText("diagReset") == "failed";
            if (!result.IsDone)
            {
                return Fail(page, result, items, hasResetFailed ? ["common.efs.diagreset.failed"] : null);
            }

            List<AdvancedNote> notes = [];
            if (hasResetFailed)
            {
                notes.Add(new AdvancedNote(new Message("common.efs.diagreset.failed"), IsCaution: true));
            }

            if (result.DataValue("backup") is { ValueKind: JsonValueKind.Object } backup
                && backup.TryGetProperty("state", out var state) && state.ValueEquals("saved")
                && backup.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
            {
                notes.Add(new AdvancedNote(
                    new Message("common.efs.backup.keep"),
                    IsCaution: false,
                    new AdvancedNoteLink("common.efs.backup.open", page.OpenFolderCommand(path.GetString()!))));
            }

            notes.Add(new AdvancedNote(
                new Message("adv.efs.result.next"),
                IsCaution: false,
                new AdvancedNoteLink("adv.list.volte", page.GoVolteCommand, "volte")));
            return new AdvancedOutcome(AdvancedScreen.S009, StatusLineKind.Done, new Message("adv.efs.result.ok"))
            {
                Items = items,
                Notes = notes,
            };
        }

        public override bool CanRetry => slots.Any(slot => !_done.Contains(slot.Number));

        public override AdvancedJob Retry(DeviceInfo? device) =>
            new Job(device!, [.. slots.Where(slot => !_done.Contains(slot.Number))], options);

        protected override Failure? Describe(AdvancedPageViewModel page, EngineResult result) => result.Reason switch
        {
            "backup-failed" => new Failure(
                "common.efs.backup.failed.body",
                result.DataText("cause") is "device-lost" or "timeout" ? ["common.cause.connect"] : []),
            "diag-not-found" => new Failure("adv.diag.error.port", options.OpensDiag ? ["adv.efs.cause.mtp"] : [])
            {
                Link = page.ToolLink(AdvancedTools.Driver),
            },
            "diag-multiple" => new Failure("common.efs.diagmultiple.body"),
            "diag-open-failed" => new Failure("common.efs.diagopen.body"),
            _ => null,
        };

        /// <summary>SIM마다의 결과. 엔진이 결과 없이 끝났으면 받은 단계로 정하며, 끝나지 않은 슬롯은 적용 여부를 알 수 없다.</summary>
        private Dictionary<int, string?> StatusesOf(EngineResult result)
        {
            if (result.DataValue("sims") is { ValueKind: JsonValueKind.Array } sims)
            {
                return sims.EnumerateArray()
                    .Where(sim => sim.ValueKind == JsonValueKind.Object
                        && sim.TryGetProperty("slot", out var slot) && slot.ValueKind == JsonValueKind.Number
                        && sim.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String)
                    .GroupBy(sim => sim.GetProperty("slot").GetInt32())
                    .ToDictionary(group => group.Key, group => group.Last().GetProperty("status").GetString());
            }

            // 슬롯을 적지 않은 항목은 올린 순서로 맞춘다.
            return result.Items.Where(item => item.NameKey == UploadKey)
                .Select((item, index) => (
                    Slot: int.TryParse(item.Args.GetValueOrDefault("slot") as string, out var slot) ? slot : slots.ElementAtOrDefault(index)?.Number ?? 0,
                    item.Status))
                .GroupBy(item => item.Slot)
                .ToDictionary(group => group.Key, group => group.Last().Status);
        }

        private Func<Strings, string> ItemOf(Slot slot, string? status)
        {
            if (status == "unknown")
            {
                return strings => $"SIM {slot.Number} {strings.Format(slot.Name)} {strings.Get("common.status.unknown")}";
            }

            var key = _done.Contains(slot.Number) ? "ok" : status == "failed" ? "fail" : "skip";
            return strings => strings.Format($"adv.efs.result.item.{key}", slot.Args);
        }

        private void StartStep(StepEvent step)
        {
            switch (step.NameKey)
            {
                case "common.step.root":
                    RunText = new Message("adv.run.root");
                    break;
                case "common.step.efs.backup":
                    _backupStep = step.Id;
                    ShowBackup(1, BackupPartitions, 0);
                    break;
                case "common.step.diag.open":
                    RunText = new Message("adv.diag.run");
                    Progress = null;
                    break;
                case UploadKey:
                    _uploadStep = step.Id;
                    _startedSims++;
                    ShowUpload(_startedSims);
                    break;
                case "common.step.diag.close":
                    // 되돌리는 동안에는 문구와 막대를 그대로 두고 중지만 막는다.
                    IsClosingDiag = true;
                    break;
            }
        }

        private void ShowBackup(int current, int total, double? value)
        {
            RunText = new Message("common.efs.backup.running", new Dictionary<string, object> { ["current"] = current, ["total"] = total });
            Progress = Math.Clamp(value ?? (current - 1d) / total, 0, 1);
        }

        /// <param name="position">1부터 센 SIM의 순서.</param>
        private void ShowUpload(int position)
        {
            var current = Math.Min(position, slots.Count);
            var slot = slots[current - 1];
            RunText = new Message("adv.efs.run.upload", new Dictionary<string, object>(slot.Args)
            {
                ["current"] = current,
                ["total"] = slots.Count,
            });
            Progress = Math.Min(1, (double)_finishedSims / slots.Count);
        }
    }
}
