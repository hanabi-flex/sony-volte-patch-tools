using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Devices;

/// <summary>
/// 고급 모드와 기타 도구가 3초마다 하는 기기 목록 조회와 대상 기기(V04-01 '대상 기기와 연결 모드', V05-01 '대상 기기').
/// 표시용 조회라 작업으로 알리지 않는다. 화면 스레드에서만 부른다.
/// </summary>
public sealed partial class DeviceMonitor : ObservableObject
{
    private static readonly EngineCommand ListCommand = EngineCommand.Query("devices list", "--timeout=10");

    private readonly EngineClient _engine;
    private readonly Strings _strings;
    private readonly DeviceModes _allowed;
    private readonly bool _keepsTarget;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _query;
    private Task _polling = Task.CompletedTask;
    private Task _querying = Task.CompletedTask;
    private string? _chosen;

    /// <param name="allowed">대상으로 고를 수 있는 모드.</param>
    /// <param name="keepsTarget">
    /// 사용자가 고른 기기를 페이지를 떠날 때까지 대상으로 둔다. 그 기기가 사라져도 남은 기기를 대신 고르지 않는다.
    /// false이면 연결된 기기가 쓸 수 있는 하나뿐일 때만 대상이 있다.
    /// </param>
    public DeviceMonitor(EngineClient engine, Strings strings, DeviceModes allowed, bool keepsTarget)
    {
        _engine = engine;
        _strings = strings;
        _allowed = allowed;
        _keepsTarget = keepsTarget;
        Devices = new DeviceList(allowed, strings);

        // 목록 컨트롤은 옮긴 줄의 선택을 놓치고 null을 돌려보낸다.
        Devices.Moved += (_, _) => OnPropertyChanged(nameof(TargetItem));
    }

    /// <summary>조회 결과를 반영했다. 바뀐 것이 없어도 올린다.</summary>
    public event EventHandler? Updated;

    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>연결된 모든 기기.</summary>
    public DeviceList Devices { get; }

    /// <summary>작업이 실행 중이라 조회를 멈췄다. 풀면 바로 다시 조회한다.</summary>
    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    /// <summary>조회에 성공한 적이 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedText))]
    public partial bool HasResult { get; private set; }

    /// <summary>마지막 조회가 실패한 이유. 성공했으면 null이다. 목록과 대상은 앞의 값을 유지한다.</summary>
    [ObservableProperty]
    public partial string? Failure { get; private set; }

    /// <summary>사용자가 누른 새로고침이 진행 중이다.</summary>
    [ObservableProperty]
    public partial bool IsRefreshing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedText))]
    [NotifyPropertyChangedFor(nameof(TargetItem))]
    public partial DeviceInfo? Target { get; private set; }

    /// <summary>기기 표에서 고른 줄. 고를 수 없는 줄은 받지 않고, 줄이 사라지며 온 null은 무시한다.</summary>
    public DeviceItem? TargetItem
    {
        get => Target is { } target ? Devices.FirstOrDefault(item => item.Serial == target.Serial) : null;
        set
        {
            // 목록 컨트롤이 묶인 값을 그대로 돌려보낸다. 다시 알리면 서로 끝없이 되부른다.
            if (value is not null && value.Serial == Target?.Serial)
            {
                return;
            }

            if (value is { IsSelectable: true })
            {
                Choose(value.Serial);
            }
            else if (value is not null)
            {
                OnPropertyChanged();
            }
        }
    }

    /// <summary>연결된 기기 줄의 값(V04-01 '연결된 기기 값').</summary>
    public string ConnectedText => _strings.Format(ConnectedMessage());

    private IEnumerable<DeviceItem> Selectable => Devices.Where(item => item.IsSelectable);

    public void Open()
    {
        _strings.PropertyChanged += OnLanguageChanged;
        _polling = PollAsync();
    }

    /// <summary>조회를 취소하고 끝날 때까지 기다린다.</summary>
    public async Task CloseAsync()
    {
        _strings.PropertyChanged -= OnLanguageChanged;
        _closing.Cancel();
        await Task.WhenAll(_polling, _querying);
    }

    public async Task RefreshAsync()
    {
        IsRefreshing = true;
        try
        {
            await QueryAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>사용자가 고르거나 작업한 기기를 대상으로 기억한다.</summary>
    public void Choose(string serial)
    {
        if (_keepsTarget)
        {
            _chosen = serial;
            UpdateTarget();
        }
    }

    /// <summary>
    /// 이 모드들을 받는 기능을 실행할 수 있다. 대상이 있으면 그 기기로, 없으면 받을 수 있는 기기가 하나라도 있는지로 정한다.
    /// </summary>
    public bool CanUse(DeviceModes modes) => Target is { } target
        ? target.IsIn(modes)
        : Selectable.Any(item => item.Info.IsIn(modes));

    /// <summary>실행 전 확인을 띄운 동안 이 기기가 같은 모드로 남아 있는지 지켜본다.</summary>
    public IConfirmTarget Watch(DeviceInfo device) => new Watched(this, device);

    partial void OnIsPausedChanged(bool value)
    {
        if (value)
        {
            _query?.Cancel();
        }
        else if (!_closing.IsCancellationRequested)
        {
            _ = QueryAsync();
        }
    }

    private async Task PollAsync()
    {
        while (!_closing.IsCancellationRequested)
        {
            if (!IsPaused && _query is null)
            {
                await QueryAsync();
            }

            await Task.Delay(Interval, _closing.Token).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private Task QueryAsync() => _querying = RunQueryAsync(_querying);

    private async Task RunQueryAsync(Task previous)
    {
        // 새로고침을 누르면 진행 중이던 조회는 버리고 새로 읽는다.
        _query?.Cancel();
        using var query = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _query = query;
        var result = await _engine.QueryAsync(ListCommand, query.Token);
        if (_query == query)
        {
            _query = null;
        }

        await previous;
        if (query.IsCancellationRequested)
        {
            return;
        }

        if (result.IsDone)
        {
            Devices.Show(DeviceInfo.ListFromJson(result.Data));
            HasResult = true;
            Failure = null;
            UpdateTarget();
        }
        else
        {
            Failure = result.Reason ?? "engine-exit";
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTarget()
    {
        var usable = Selectable.ToList();
        if (_keepsTarget && Target is { } current && usable.Count > 1 && usable.Any(item => item.Serial == current.Serial))
        {
            // 다른 기기가 함께 연결되면 지금 대상이 사라져도 그 기기로 저절로 바뀌지 않게 한다.
            _chosen ??= current.Serial;
        }

        var item = _chosen is not null
            ? usable.FirstOrDefault(item => item.Serial == _chosen)
            : usable.Count == 1 && (_keepsTarget || Devices.Count == 1) ? usable[0]
            : _keepsTarget ? usable.FirstOrDefault(item => item.Serial == Target?.Serial)
            : null;
        Target = item?.Info;
        OnPropertyChanged(nameof(TargetItem));
        OnPropertyChanged(nameof(ConnectedText));
        foreach (var row in Devices)
        {
            row.IsSelected = row == item;
        }
    }

    private Message ConnectedMessage()
    {
        if (!HasResult)
        {
            return new Message("common.status.checking");
        }

        if (Target is { } target)
        {
            return new Message("common.device.connected.value", new Dictionary<string, object>
            {
                ["model"] = ModelOf(target),
                ["mode"] = DeviceModeNames.Display(target.Mode),
            });
        }

        return Devices switch
        {
            { Count: 0 } => new Message("common.device.none"),
            [{ IsUnauthorized: true } only] => new Message("common.device.unauthorized", new Dictionary<string, object>
            {
                ["model"] = ModelOf(only.Info),
            }),
            _ when !Selectable.Any() => new Message("common.device.unusable"),
            _ => new Message("common.device.multiple", new Dictionary<string, object> { ["count"] = Devices.Count }),
        };
    }

    private static object ModelOf(DeviceInfo device) =>
        device.ModelName ?? device.ModelCode ?? (object)new Message("common.device.model.unknown");

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Devices.Refresh();
        OnPropertyChanged(nameof(ConnectedText));
    }

    private sealed class Watched(DeviceMonitor monitor, DeviceInfo device) : IConfirmTarget
    {
        public event EventHandler? Changed
        {
            add => monitor.Updated += value;
            remove => monitor.Updated -= value;
        }

        public bool IsUnchanged => monitor.Devices.Any(item =>
            item.Serial == device.Serial && item.Info.Mode == device.Mode && item.Info.State == device.State);
    }
}
