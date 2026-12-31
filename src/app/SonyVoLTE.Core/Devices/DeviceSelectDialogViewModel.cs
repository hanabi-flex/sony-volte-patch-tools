using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Devices;

/// <summary>대상 기기 선택(<c>V08-01-009</c>). 열려 있는 동안 2초마다 목록을 다시 조회한다.</summary>
public sealed partial class DeviceSelectDialogViewModel : ObservableObject
{
    // 부팅 슬롯은 보이지 않으므로 묻지 않는다.
    private static readonly EngineCommand ListCommand = EngineCommand.Query("devices list", "--timeout=10", "--no-slot");

    private readonly EngineClient _engine;
    private readonly Strings _strings;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _query;
    private Task _polling = Task.CompletedTask;

    public DeviceSelectDialogViewModel(
        EngineClient engine,
        Strings strings,
        DeviceModes allowedModes,
        IReadOnlyList<DeviceInfo> devices)
    {
        _engine = engine;
        _strings = strings;
        AllowedModes = allowedModes;
        Devices = new DeviceList(allowedModes, strings);
        Devices.Moved += (_, chosen) => SelectedDevice = chosen;
        Show(devices);
    }

    /// <summary>다시 조회하는 간격.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(2);

    public DeviceModes AllowedModes { get; }

    /// <summary>고른 기기가 목록에서 사라졌거나 쓸 수 없게 되었다.</summary>
    public event EventHandler? SelectedDeviceLost;

    public DeviceList Devices { get; }

    /// <summary>스스로 고르지 않는다. 고른 기기가 사라지거나 고를 수 없게 되면 null이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    public partial DeviceItem? SelectedDevice { get; set; }

    /// <summary>사용자가 누른 새로고침만 나타낸다. 2초마다 하는 조회는 버튼을 바꾸지 않는다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    public partial bool IsQuerying { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    public partial bool HasError { get; private set; }

    public bool HasUnauthorized => Devices.Any(item => item.IsUnauthorized);

    public bool HasUnsupportedMode => Devices.Any(item => !item.IsModeAllowed);

    public bool CanConfirm => SelectedDevice is not null && !HasError;

    public bool CanRefresh => !IsQuerying;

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
        await _polling;
    }

    partial void OnSelectedDeviceChanged(DeviceItem? oldValue, DeviceItem? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsQuerying = true;
        try
        {
            await QueryAsync();
        }
        finally
        {
            IsQuerying = false;
        }
    }

    private async Task PollAsync()
    {
        while (true)
        {
            try
            {
                await Task.Delay(Interval, _closing.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_query is null)
            {
                await QueryAsync();
            }
        }
    }

    private async Task QueryAsync()
    {
        // 새로고침을 누르면 진행 중이던 주기 조회는 버리고 새로 읽는다.
        _query?.Cancel();
        using var query = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _query = query;
        var result = await _engine.QueryAsync(ListCommand, query.Token);
        if (_query == query)
        {
            _query = null;
        }

        if (query.IsCancellationRequested)
        {
            return;
        }

        Show(result.IsDone ? DeviceInfo.ListFromJson(result.Data) : []);
        HasError = !result.IsDone;
    }

    private void Show(IReadOnlyList<DeviceInfo> devices)
    {
        // 줄을 지우면 목록이 먼저 선택을 풀 수 있다.
        var before = SelectedDevice;

        Devices.Show(devices, () => SelectedDevice);
        if (SelectedDevice is { } selected && (!Devices.Contains(selected) || !selected.IsSelectable))
        {
            SelectedDevice = null;
        }

        if (before is not null && SelectedDevice is null)
        {
            SelectedDeviceLost?.Invoke(this, EventArgs.Empty);
        }

        OnPropertyChanged(nameof(HasUnauthorized));
        OnPropertyChanged(nameof(HasUnsupportedMode));
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Devices.Refresh();
}
