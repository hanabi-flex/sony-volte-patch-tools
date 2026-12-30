using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tools;

public enum ShizukuAppState
{
    /// <summary>대상 기기가 정해지지 않았다.</summary>
    Unknown,
    Checking,
    Installed,
    Missing,

    /// <summary>읽지 못했다.</summary>
    Failed,
}

public enum ShizukuServiceState
{
    Unknown,
    Checking,
    Running,
    Stopped,

    /// <summary>읽지 못했다.</summary>
    Failed,
}

/// <summary>Shizuku 활성화의 상태 조회와 시작(<c>V05-01-007</c>).</summary>
public sealed partial class ToolsPageViewModel
{
    private CancellationTokenSource? _shizukuQuery;

    // 상태를 읽은 때의 연결된 기기. 바뀌면 다시 읽는다.
    private string? _shizukuDevices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShizukuAppText), nameof(IsShizukuMissing))]
    [NotifyCanExecuteChangedFor(nameof(ActivateShizukuCommand))]
    public partial ShizukuAppState ShizukuApp { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShizukuServiceText), nameof(IsShizukuRunning))]
    public partial ShizukuServiceState ShizukuService { get; private set; }

    /// <summary>엔진이 설치된 버전에 맞게 정한 시작 명령. 앱이 없거나 아직 모르면 null이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShizukuCommand))]
    public partial string? ShizukuCommandLine { get; private set; }

    public string ShizukuAppText => ShizukuApp switch
    {
        ShizukuAppState.Checking => Strings.Get("common.status.checking"),
        ShizukuAppState.Installed => Strings.Get("tools.shizuku.app.installed"),
        ShizukuAppState.Missing => Strings.Get("tools.shizuku.app.missing"),
        ShizukuAppState.Failed => Strings.Get("tools.shizuku.unread"),
        _ => "-",
    };

    public string ShizukuServiceText => ShizukuService switch
    {
        ShizukuServiceState.Checking => Strings.Get("common.status.checking"),
        ShizukuServiceState.Running => Strings.Get("tools.shizuku.service.running"),
        ShizukuServiceState.Stopped => Strings.Get("tools.shizuku.service.stopped"),
        ShizukuServiceState.Failed => Strings.Get("tools.shizuku.unread"),
        _ => "-",
    };

    public bool IsShizukuMissing => ShizukuApp == ShizukuAppState.Missing;

    public bool IsShizukuRunning => ShizukuService == ShizukuServiceState.Running;

    public bool HasShizukuCommand => ShizukuCommandLine is not null;

    /// <summary>연결된 기기가 바뀌었으면 상태를 다시 읽는다. 여러 대에서 고른 기기의 결과도 그때까지만 둔다.</summary>
    private void FollowDevices()
    {
        if (_shizukuDevices != DescribeDevices())
        {
            _ = ReadShizukuAsync();
        }
        else if (OnlySerial is not null && ShizukuService == ShizukuServiceState.Failed && _shizukuQuery is null)
        {
            // 기기가 막 켜졌거나 엔진이 바빴을 수 있다. 다시 읽을 때까지 '확인하지 못함'을 그대로 둔다.
            _ = ReadShizukuAsync(isRetry: true);
        }
    }

    private string DescribeDevices() =>
        string.Join('|', Monitor.Devices.Select(item => $"{item.Serial},{item.Info.Mode},{item.Info.State}"));

    private async Task ReadShizukuAsync(bool isRetry = false)
    {
        _shizukuQuery?.Cancel();
        if (OnlySerial is not { } serial || !IsAdbReady)
        {
            _shizukuDevices = DescribeDevices();
            ShowShizuku(ShizukuAppState.Unknown, ShizukuServiceState.Unknown);
            return;
        }

        await QueryShizukuAsync(serial, isRetry);
    }

    private void ShowShizuku(ShizukuAppState app, ShizukuServiceState service)
    {
        ShizukuApp = app;
        ShizukuService = service;
        ShizukuCommandLine = null;
    }

    private async Task QueryShizukuAsync(string serial, bool isRetry = false)
    {
        _shizukuDevices = DescribeDevices();
        if (!isRetry)
        {
            ShowShizuku(ShizukuAppState.Checking, ShizukuServiceState.Checking);
        }

        await RunInBackgroundAsync(async page =>
        {
            using var query = CancellationTokenSource.CreateLinkedTokenSource(page);
            _shizukuQuery = query;
            await ShowShizukuStatusAsync(serial, query.Token);
            if (_shizukuQuery == query)
            {
                _shizukuQuery = null;
            }
        });
    }

    private async Task ShowShizukuStatusAsync(string serial, CancellationToken cancellation)
    {
        var status = await Context.Engine.QueryAsync(EngineCommand.Query("tools shizuku-status", $"--serial={serial}"), cancellation);
        if (cancellation.IsCancellationRequested)
        {
            return;
        }

        if (!status.IsDone || status.DataFlag("installed") is not { } isInstalled)
        {
            ShowShizuku(ShizukuAppState.Failed, ShizukuServiceState.Failed);
            return;
        }

        ShizukuApp = isInstalled ? ShizukuAppState.Installed : ShizukuAppState.Missing;
        ShizukuService = status.DataFlag("running") switch
        {
            true => ShizukuServiceState.Running,
            false => ShizukuServiceState.Stopped,
            null => ShizukuServiceState.Failed,
        };
        if (isInstalled)
        {
            var plan = await Context.Engine.QueryAsync(
                EngineCommand.Query("plan tools shizuku-start", $"--serial={serial}"), cancellation);
            if (!cancellation.IsCancellationRequested && plan.DataValue("commands") is { ValueKind: JsonValueKind.Array } commands)
            {
                ShizukuCommandLine = string.Join('\n', commands.EnumerateArray().Select(command => command.ToString()));
            }
        }
    }

    private bool CanActivateShizuku() =>
        IsIdle
        && CurrentScreen == ToolsScreen.S007
        && HasDevice
        && ShizukuApp != ShizukuAppState.Checking
        && (OnlySerial is null || ShizukuApp == ShizukuAppState.Installed);

    [RelayCommand(CanExecute = nameof(CanActivateShizuku))]
    private async Task ActivateShizukuAsync()
    {
        var isChosen = OnlySerial is null;
        if (await FindSerialAsync() is not { } serial)
        {
            return;
        }

        if (isChosen)
        {
            await QueryShizukuAsync(serial);
        }

        // 조회하는 동안 연결된 기기가 바뀌었거나 화면을 떠났으면 새 상태를 따른다.
        if (IsLeaving || CurrentScreen != ToolsScreen.S007)
        {
            return;
        }

        if (ShizukuApp != ShizukuAppState.Installed)
        {
            RunDeclined?.Invoke(this, EventArgs.Empty);
            return;
        }

        CancelQueries();
        await RunAsync(new ToolRun(ToolKind.Shizuku) { Serial = serial });
    }
}
