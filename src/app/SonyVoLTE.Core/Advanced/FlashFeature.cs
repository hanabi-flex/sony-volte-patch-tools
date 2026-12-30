using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

public sealed partial class PartitionOption(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>img 파일 플래싱(<c>V04-01-007</c>).</summary>
public sealed partial class FlashFeature : AdvancedFeature
{
    private string? _sha256;
    private long _size;
    private bool _isBootImage;
    private bool? _hasKernel;
    private FileCheckState _check;

    public FlashFeature(AdvancedPageViewModel page)
        : base(page, AdvancedScreen.S007, "flash", "image")
    {
        foreach (var partition in Partitions)
        {
            partition.PropertyChanged += (_, _) => OnPartitionsChanged();
        }
    }

    public PartitionOption InitBootA { get; } = new("init_boot_a");

    public PartitionOption InitBootB { get; } = new("init_boot_b");

    public PartitionOption BootA { get; } = new("boot_a");

    public PartitionOption BootB { get; } = new("boot_b");

    /// <summary>고정 순서로 기록하는 파티션.</summary>
    public IReadOnlyList<PartitionOption> Partitions => [InitBootA, InitBootB, BootA, BootB];

    [ObservableProperty]
    public partial bool IsCustomChecked { get; set; }

    [ObservableProperty]
    public partial string CustomText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ImagePath { get; private set; }

    public override DeviceModes Modes => DeviceModes.Fastboot;

    public override string ConnectionNeedKey => "adv.flash.need.fastboot";

    public override IReadOnlyList<string> Tools => [AdvancedTools.Adb];

    public override bool IsReady =>
        SelectedPartitions.Count > 0
        && (!IsCustomChecked || (CustomPartitions.Count > 0 && !HasPartitionError))
        && _check == FileCheckState.Ok;

    /// <summary>직접 입력을 쉼표로 나눠 공백, 빈 항목과 중복을 뺀 이름.</summary>
    public IReadOnlyList<string> CustomPartitions =>
        [.. CustomText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()];

    /// <summary>기록 순서대로의 파티션.</summary>
    public IReadOnlyList<string> SelectedPartitions =>
        [.. Partitions.Where(partition => partition.IsChecked).Select(partition => partition.Name)
            .Concat(IsCustomChecked ? CustomPartitions : []).Distinct()];

    public bool HasPartitionError => IsCustomChecked && InvalidNames.Any();

    /// <summary>파티션 카드 아래의 기록 순서나 입력 안내. 직접 입력을 고르지 않았으면 비어 있다.</summary>
    public string PartitionNoteText =>
        !IsCustomChecked ? string.Empty
        : HasPartitionError ? Strings.Format("adv.flash.partition.custom.invalid", "names", string.Join(", ", InvalidNames))
        : CustomPartitions.Count == 0 ? Strings.Get("adv.flash.partition.custom.empty")
        : Strings.Format("adv.flash.partition.order", "partitions", string.Join(", ", SelectedPartitions));

    public FileCheckState ImageCheck => IsNotBoot || MismatchedPartitions.Any() ? FileCheckState.Warning : _check;

    public string? ImageCheckText => _check switch
    {
        FileCheckState.Checking => Strings.Get("common.status.checking"),
        FileCheckState.Error => Strings.Get("common.file.missing"),
        FileCheckState.Ok when IsNotBoot => Strings.Get("adv.flash.file.notboot"),
        FileCheckState.Ok when MismatchedPartitions.Any() =>
            Strings.Format("common.partition.mismatch.file", "partition", string.Join(", ", MismatchedPartitions)),
        FileCheckState.Ok => Page.FileText(ImagePath!, _size),
        _ => null,
    };

    [GeneratedRegex("^[a-z0-9_]{1,36}$")]
    private static partial Regex PartitionFormat { get; }

    [GeneratedRegex("^(init_)?boot(_[ab])?$")]
    private static partial Regex BootPartition { get; }

    private IEnumerable<string> InvalidNames => CustomPartitions.Where(name => !PartitionFormat.IsMatch(name));

    private bool IsNotBoot => _check == FileCheckState.Ok && !_isBootImage && SelectedPartitions.Any(name => BootPartition.IsMatch(name));

    /// <summary>고른 boot와 init_boot 가운데 이미지와 맞지 않는 이름.</summary>
    private IEnumerable<string> MismatchedPartitions => _check == FileCheckState.Ok
        ? SelectedPartitions.Where(name => BootPartition.IsMatch(name) && BootImage.IsOtherPartition(name, _hasKernel))
        : [];

    private bool CanBrowse => Page.CanChangeFile;

    /// <summary>파일을 고른 것으로 한다. 검사는 화면에 들어올 때 한다.</summary>
    internal void UseFile(string path)
    {
        ImagePath = path;
        SetCheck(FileCheckState.None);
    }

    internal override void Enter()
    {
        // 다른 곳으로 가느라 검사를 멈췄으면 다시 한다. 파일은 그사이 지워지거나 바뀔 수 있다.
        if (ImagePath is not null && _check != FileCheckState.Ok)
        {
            _ = CheckAsync();
        }
    }

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(device!, SelectedPartitions, ImagePath!, _sha256!);

    internal void NotifyCommands()
    {
        BrowseCommand.NotifyCanExecuteChanged();
        PickCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCustomCheckedChanged(bool value) => OnPartitionsChanged();

    partial void OnCustomTextChanged(string value) => OnPartitionsChanged();

    private void OnPartitionsChanged()
    {
        OnPropertyChanged(nameof(PartitionNoteText));
        OnPropertyChanged(nameof(HasPartitionError));
        OnPropertyChanged(nameof(ImageCheck));
        OnPropertyChanged(nameof(ImageCheckText));
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task BrowseAsync()
    {
        if (await Page.Desktop.PickFileAsync(".img") is { } path)
        {
            await PickAsync(path);
        }
    }

    /// <summary>끌어 놓은 파일을 고른다.</summary>
    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task PickAsync(string path)
    {
        ImagePath = path;
        await CheckAsync();
    }

    private async Task CheckAsync()
    {
        SetCheck(FileCheckState.Checking);
        await Page.RunReadAsync(async cancellation =>
        {
            var result = await Page.QueryAsync(EngineCommand.Query("image inspect", $"--file={ImagePath}"), cancellation);
            _size = result.DataValue("bytes") is { ValueKind: System.Text.Json.JsonValueKind.Number } bytes ? bytes.GetInt64() : 0;
            _sha256 = result.DataText("sha256");
            _isBootImage = result.DataFlag("isBootImage") == true;
            _hasKernel = result.DataFlag("hasKernel");
            SetCheck(
                result.Exit == EngineExit.Cancelled ? FileCheckState.None
                : result.IsDone && _size > 0 && _sha256 is not null ? FileCheckState.Ok
                : FileCheckState.Error);
        });

        if (_check == FileCheckState.Checking)
        {
            SetCheck(FileCheckState.None);
        }
    }

    private void SetCheck(FileCheckState state)
    {
        _check = state;
        OnPropertyChanged(nameof(ImageCheck));
        OnPropertyChanged(nameof(ImageCheckText));
    }

    private sealed class Job(DeviceInfo device, IReadOnlyList<string> partitions, string path, string sha256)
        : AdvancedJob(device, "adv.reboot.run.wait")
    {
        private const string FlashKey = "common.step.flash";

        private readonly HashSet<string> _done = [];
        private string? _step;
        private int _started;
        private int _finished;

        public override EngineCommand Command => Run(
            "run flash",
            "adv.flash",
            SerialArgument,
            $"--partition={string.Join(',', partitions)}",
            $"--file={path}",
            $"--expect-sha256={sha256}",
            "--yes");

        protected override IReadOnlyList<string> RunCauses =>
            ["common.cause.connect", "common.cause.fastboot", "adv.flash.cause.reconnect"];

        protected override string FileChangedKey => "adv.flash.error.file";

        public override async Task<bool> PrepareAsync(AdvancedPageViewModel page)
        {
            if (await page.PlanAsync(this) is not { } plan)
            {
                return false;
            }

            var isRisky = plan.HasWarning("partition-risk");
            return await page.ConfirmAsync(this, new ConfirmRequest("adv.flash.confirm.title", "adv.flash.confirm.flash")
            {
                Fields =
                [
                    DeviceField(plan),
                    new ConfirmField("adv.flash.confirm.partition", partitions.ToArray<object>()),
                    new ConfirmField("adv.flash.confirm.file", Path.GetFileName(path)) { ToolTip = path },
                ],
                Notes = isRisky ? [new ConfirmNote(new Message("adv.flash.confirm.risk"), IsCaution: true)] : [],
                AgreeKey = isRisky ? "adv.flash.confirm.risk.agree" : null,
            });
        }

        public override void Follow(EngineEvent message)
        {
            if (message is not StepEvent step)
            {
                return;
            }

            if (step is { IsStart: true, NameKey: FlashKey })
            {
                _started++;
                _step = step.Id;
                RunText = new Message("adv.flash.run", new Dictionary<string, object>
                {
                    ["partition"] = PartitionOf(step.Args) ?? partitions[Math.Min(_started, partitions.Count) - 1],
                    ["current"] = _started,
                    ["total"] = partitions.Count,
                });
            }
            else if (!step.IsStart && step.Id == _step)
            {
                _finished++;
                _step = null;
            }
            else
            {
                return;
            }

            Progress = Math.Min(1, (double)_finished / partitions.Count);
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            // 엔진이 결과 없이 끝나면 항목에 파티션 이름이 없을 수 있다. 항목은 기록 순서대로 온다.
            var statuses = result.Items.Where(item => item.NameKey == FlashKey)
                .Select((item, index) => (Name: PartitionOf(item.Args) ?? partitions.ElementAtOrDefault(index), item.Status))
                .Where(item => item.Name is not null)
                .GroupBy(item => item.Name!)
                .ToDictionary(group => group.Key, group => group.Last().Status);
            foreach (var partition in partitions.Where(name => result.IsDone || statuses.GetValueOrDefault(name) == "done"))
            {
                _done.Add(partition);
            }

            IReadOnlyList<Func<Strings, string>> items = [.. partitions.Select(name => ItemOf(name, statuses.GetValueOrDefault(name)))];
            return result.IsDone
                ? new AdvancedOutcome(AdvancedScreen.S009, StatusLineKind.Done, new Message("adv.flash.result.ok")) { Items = items }
                : Fail(page, result, items) with { Kind = KindOf(result, statuses.Values) };
        }

        public override bool CanRetry => partitions.Any(name => !_done.Contains(name));

        /// <summary>루팅과 언루팅처럼 일부만 기록했으면 주의, 기록했는지 모르는 파티션이 있으면 오류다.</summary>
        private static StatusLineKind KindOf(EngineResult result, IReadOnlyCollection<string?> statuses) =>
            result.Exit != EngineExit.Cancelled && (statuses.Contains("unknown") || !statuses.Contains("done"))
                ? StatusLineKind.Failed
                : StatusLineKind.Warning;

        public override AdvancedJob Retry(DeviceInfo? device) =>
            new Job(device!, [.. partitions.Where(name => !_done.Contains(name))], path, sha256);

        protected override Failure? Describe(AdvancedPageViewModel page, EngineResult result) => result.Reason == "partition-check"
            ? new Failure(new Message("common.flash.error.partition", new Dictionary<string, object>
            {
                ["partition"] = PartitionOf(result.Args) ?? string.Join(", ", partitions),
            }), [])
            : null;

        private static string? PartitionOf(IReadOnlyDictionary<string, object> args) =>
            args.GetValueOrDefault("partition") is string text ? text.Replace(" ", string.Empty, StringComparison.Ordinal).Replace(",", ", ", StringComparison.Ordinal) : null;

        private Func<Strings, string> ItemOf(string name, string? status)
        {
            if (status == "unknown")
            {
                return strings => $"{name} {strings.Get("common.status.unknown")}";
            }

            var key = _done.Contains(name) ? "ok" : status == "failed" ? "fail" : "skip";
            return strings => strings.Format($"adv.flash.result.item.{key}", "partition", name);
        }
    }
}
