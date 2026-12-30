using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core;

/// <summary>Pixel IMS 설정의 상태 한 줄.</summary>
/// <param name="Key">문구의 문자열 키. 대상 기기가 없으면 비어 있다. 내려받는 비율만 바뀐 것을 가려내는 데도 쓴다.</param>
/// <param name="Kind">문구 앞의 아이콘. 없으면 null.</param>
public sealed record PixelImsRow(string Key, string Text, StatusLineKind? Kind);

/// <summary>
/// Shizuku와 Pixel IMS의 설치와 활성화(<c>V03-04-029</c>, <c>V05-01-012</c>). 상태 조회, 실행과 중지를 맡고 대상 기기와 작업 기록은 페이지가 정한다.
/// </summary>
/// <param name="page">이 내용을 보이는 페이지. 작업 종류, 중지와 이동 보호를 함께 쓴다.</param>
public sealed partial class PixelImsPanelViewModel(EngineTaskViewModel page, WizardContext context) : ObservableObject
{
    private const string CheckingKey = "common.status.checking";
    private const string UnreadKey = "tools.shizuku.unread";
    private const string InstalledKey = "tools.shizuku.app.installed";
    private const string MissingKey = "tools.shizuku.app.missing";
    private const string RunningKey = "tools.shizuku.service.running";
    private const string VersionKey = "common.pixelims.state.version";
    private const string NewerKey = "common.pixelims.state.newer";
    private const string DownloadingKey = "common.pixelims.state.downloading";
    private const string InstallingKey = "common.pixelims.state.installing";

    private CancellationTokenSource? _query;

    // 대상 기기가 정해지지 않았으면 null이다.
    private Message? _shizuku;
    private Message? _service;
    private Message? _app;
    private Message? _error;
    private bool _isHistoryUnsaved;
    private string? _expected;

    // 기기를 고르는 중이다.
    private bool _isStarting;

    // 앱을 설치하기 전이라 묻지 않고 멈출 수 있다.
    private bool _isDownloading;

    /// <summary>실행할 기기. 정하지 못했으면 null이다.</summary>
    public required Func<Task<string?>> FindSerial { get; init; }

    /// <summary>실행 한 번의 작업 기록 인수.</summary>
    public required Func<HistoryArguments> History { get; init; }

    /// <summary>실행이 끝나 작업 기록을 닫는다. 결과와 남길 문장을 받는다.</summary>
    public required Func<string, Message?, Task> CloseHistory { get; init; }

    /// <summary>페이지가 실행을 받을 수 있다.</summary>
    public Func<bool> IsAllowed { get; init; } = () => true;

    /// <summary>다른 기기만 보일 때의 문구.</summary>
    public string OtherDeviceKey { get; init; } = "common.device.notfound.body";

    public PixelImsRow ShizukuApp => Row(_shizuku);

    public PixelImsRow ShizukuService => Row(_service);

    public PixelImsRow PixelImsApp => Row(_app);

    /// <summary>실패한 이유와 작업 기록을 저장하지 못했다는 안내. 없으면 null.</summary>
    public string? ErrorText => (_error, _isHistoryUnsaved) switch
    {
        (null, false) => null,
        (null, true) => HistoryUnsavedText,
        ({ } error, false) => context.Strings.Format(error),
        ({ } error, true) => context.Strings.Format(error) + "\n" + HistoryUnsavedText,
    };

    /// <summary>이 기종은 Pixel IMS를 쓰지 않는다. 모르는 기종이면 false다.</summary>
    [ObservableProperty]
    public partial bool IsNotNeeded { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetupCommand), nameof(StopCommand))]
    public partial bool IsRunning { get; private set; }

    /// <summary>대상 기기의 상태를 처음 읽는 중이다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetupCommand))]
    public partial bool IsReading { get; private set; }

    /// <summary>읽지 못한 상태가 있고 다시 읽는 중이 아니다.</summary>
    public bool CanReadAgain =>
        _query is null && new[] { _shizuku, _service, _app }.Any(message => message?.Key == UnreadKey);

    /// <summary>기기의 상태를 읽는다. 기기가 없으면 비워 둔다.</summary>
    /// <param name="isRetry">읽을 때까지 지금 보이는 상태를 그대로 둔다.</param>
    public async Task ReadAsync(string? serial, bool isRetry = false)
    {
        CancelQuery();
        if (!isRetry)
        {
            _error = null;
            _isHistoryUnsaved = false;
            IsNotNeeded = false;
            ShowAll(serial is null ? null : CheckingKey);
        }

        if (serial is null)
        {
            return;
        }

        IsReading = !isRetry;
        await page.RunInBackgroundAsync(async cancellation =>
        {
            using var query = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            _query = query;
            var result = await context.Engine.QueryAsync(
                EngineCommand.Query("tools pixelims-status", $"--serial={serial}"), query.Token);
            if (_query == query)
            {
                _query = null;
                IsReading = false;
            }

            if (!query.IsCancellationRequested)
            {
                ShowStatus(result);
            }
        });
    }

    /// <summary>화면을 떠나 쓸모없어진 조회를 그만둔다.</summary>
    public void CancelQuery()
    {
        _query?.Cancel();
        _query = null;
        IsReading = false;
    }

    /// <summary>페이지의 작업 상태나 기기가 바뀌었다.</summary>
    public void NotifyCommands()
    {
        SetupCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    /// <summary>언어가 바뀌면 번역한 값을 다시 읽게 한다.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    private bool CanSetUp() =>
        !page.IsLeaving && !page.IsBusy && page.RunningKind == EngineTaskKind.None && !IsRunning && !IsReading && IsAllowed();

    // 시작하는 동안 버튼이 비활성이 되면 중지로 바뀐 뒤에 포커스가 남지 않으므로 겹친 실행은 직접 막는다.
    [RelayCommand(CanExecute = nameof(CanSetUp), AllowConcurrentExecutions = true)]
    private async Task SetupAsync()
    {
        if (_isStarting)
        {
            return;
        }

        _isStarting = true;
        string? serial;
        try
        {
            serial = await FindSerial();
        }
        finally
        {
            _isStarting = false;
        }

        if (serial is null || !CanSetUp())
        {
            return;
        }

        CancelQuery();
        _isDownloading = true;
        ShowError(null);
        var command = EngineCommand.Run("tools pixelims-setup", $"--serial={serial}", "--yes") with
        {
            Kind = EngineTaskKind.Write,
            History = History(),
        };
        IsRunning = true;
        await page.RunWorkAsync(async cancellation =>
        {
            var result = await page.RunCommandAsync(command, cancellation, received: Follow);
            ShowError(ErrorOf(result), result.HasWarning("history-unsaved"));
            _ = CloseHistory(
                result.Exit switch
                {
                    EngineExit.Done => "done",
                    EngineExit.Partial => "partial",
                    EngineExit.Cancelled => "cancelled",
                    _ => "failed",
                },
                result.IsDone ? null : _error);
            if (result.DataValue("shizuku").ValueKind == JsonValueKind.Object)
            {
                ShowData(result);
            }
            else
            {
                ShowAll(CheckingKey);
            }
        });
        IsRunning = false;
        await ReadAsync(serial, isRetry: true);
    }

    private bool CanStop() => IsRunning && !page.IsLeaving && !page.IsStopping;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task Stop() => page.StopAsync(asks: !_isDownloading);

    private void Follow(EngineEvent message)
    {
        switch (message)
        {
            case ProgressEvent { Value: { } value } progress:
                Show(progress.Id, Downloading(value));
                break;
            case StepEvent { IsStart: true } step:
                _isDownloading &= step.Id.StartsWith("download-", StringComparison.Ordinal);
                Show(step.Id, step.Id switch
                {
                    "download-shizuku" or "download-pixelims" => Downloading(0),
                    "install-shizuku" or "install-pixelims" => new Message(InstallingKey),
                    _ => new Message("tools.shizuku.run"),
                });
                break;
            case StepEvent { Status: "done" } step:
                switch (step.Id)
                {
                    case "install-shizuku":
                        Show(step.Id, new Message(InstalledKey));
                        break;
                    case "install-pixelims":
                        Show(step.Id, Version(_expected));
                        break;
                    case "shizuku":
                        Show(step.Id, new Message(RunningKey));
                        break;
                }

                break;
        }
    }

    private static Message Downloading(double value) => new(DownloadingKey, new Dictionary<string, object>
    {
        ["percent"] = (int)(Math.Clamp(value, 0, 1) * 100),
    });

    private static Message Version(string? version) => version is null
        ? new Message(InstalledKey)
        : new Message(VersionKey, new Dictionary<string, object> { ["version"] = version });

    /// <summary>단계의 상태를 그 앱이나 서비스의 줄에 보인다.</summary>
    private void Show(string id, Message message)
    {
        switch (id)
        {
            case "download-shizuku" or "install-shizuku":
                _shizuku = message;
                OnPropertyChanged(nameof(ShizukuApp));
                break;
            case "download-pixelims" or "install-pixelims":
                _app = message;
                OnPropertyChanged(nameof(PixelImsApp));
                break;
            case "shizuku":
                _service = message;
                OnPropertyChanged(nameof(ShizukuService));
                break;
        }
    }

    private void ShowAll(string? key)
    {
        _shizuku = _service = _app = key is null ? null : new Message(key);
        Refresh();
    }

    private void ShowStatus(EngineResult result)
    {
        if (!result.IsDone)
        {
            ShowAll(UnreadKey);
            return;
        }

        ShowData(result);
        IsNotNeeded = DeviceInfo.FromJson(result.DataValue("device"))?.ModelTraits is { } traits && !traits.HasFlag(ModelTraits.PixelIms);
    }

    private void ShowData(EngineResult result)
    {
        var shizuku = result.DataValue("shizuku");
        var app = result.DataValue("pixelIms");
        _expected = app.Text("expected");
        _shizuku = new Message(shizuku.Flag("installed") switch
        {
            true => InstalledKey,
            false => MissingKey,
            null => UnreadKey,
        });
        _service = new Message(shizuku.Flag("running") switch
        {
            true => RunningKey,
            false => "tools.shizuku.service.stopped",
            null => UnreadKey,
        });
        _app = (app.Flag("installed"), app.Text("version")) switch
        {
            (true, { } version) when app.Text("state") == "newer" => new Message(NewerKey, new Dictionary<string, object>
            {
                ["version"] = version,
                ["expected"] = _expected ?? string.Empty,
            }),
            (true, var version) => Version(version),
            (false, _) => new Message(MissingKey),
            _ => new Message(UnreadKey),
        };
        Refresh();
    }

    private void ShowError(Message? error, bool isHistoryUnsaved = false)
    {
        _error = error;
        _isHistoryUnsaved = isHistoryUnsaved;
        OnPropertyChanged(nameof(ErrorText));
    }

    private string HistoryUnsavedText => context.Strings.Get("common.run.historyunsaved.body");

    private Message? ErrorOf(EngineResult result)
    {
        if (result.Exit is EngineExit.Done or EngineExit.Cancelled)
        {
            return null;
        }

        return RefusalOf(result) ?? new Message(result.Reason switch
        {
            "network" or "http" or "ratelimit" => "common.pixelims.error.download",
            "integrity" => "common.pixelims.error.hash",
            "not-applied" => "tools.shizuku.error.start",
            "device-not-found" or "unauthorized" => RunFailure.DeviceBodyKey(result.Reason),
            "device-other-serial" => OtherDeviceKey,
            var reason => RunFailure.BodyKey(reason) ?? "tools.fail.title",
        });
    }

    /// <summary>기기가 설치를 거부하며 알린 Android의 코드와 앱 이름. 그런 실패가 아니면 null이다.</summary>
    private static Message? RefusalOf(EngineResult result)
    {
        var args = result.Items.FirstOrDefault(item => item.Status == "failed" && item.Args.ContainsKey("code"))?.Args ?? result.Args;
        if (result.Reason != "command-failed"
            || args.GetValueOrDefault("code") is not string code
            || !code.StartsWith("INSTALL_", StringComparison.Ordinal))
        {
            return null;
        }

        return new Message("tools.apk.error.refused", new Dictionary<string, object>
        {
            ["file"] = args.GetValueOrDefault("name") ?? string.Empty,
            ["code"] = code,
        });
    }

    private PixelImsRow Row(Message? message) => message is null
        ? new PixelImsRow(string.Empty, "-", null)
        : new PixelImsRow(message.Key, context.Strings.Format(message), message.Key switch
        {
            RunningKey => StatusLineKind.Done,
            NewerKey => StatusLineKind.Warning,
            _ => null,
        });
}
