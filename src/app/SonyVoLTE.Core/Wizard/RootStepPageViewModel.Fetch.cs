using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>패치한 파일을 기기에서 가져온다(6단계의 <c>V03-03-026</c>~<c>V03-03-029</c>).</summary>
public sealed partial class RootStepPageViewModel
{
    // 받아 볼 수 있는 파일 가운데 몇 번째를 받는지. 파일을 받기 전에는 null이다.
    private (int Current, int Total)? _fetchProgress;
    private FetchFailure? _fetchFailure;

    // 저장까지 마친 뒤에 '가져오기 취소'가 닿으면 완료로 본다. 그 뒤의 파일 검사는 화면을 떠날 때만 멈춘다.
    private CancellationTokenSource? _fetchInspection;
    private bool _isFetchCancelled;
    private bool _isFetchLeft;

    /// <summary>마지막으로 가져온 파일. 다른 파일을 고르면 null이다.</summary>
    public PatchedFile? FetchedFile { get; private set; }

    /// <summary>상태 카드의 문구가 바뀌면 낭독한다. 가져오는 동안 번호만 바뀔 때는 읽지 않고, 화면을 새로 보이면 다시 읽는다.</summary>
    [ObservableProperty]
    public partial bool AnnouncesCard { get; private set; } = true;

    /// <summary>비교할 순정 이미지. 이번 실행에서 변환하지 않았거나 읽을 수 없으면 null이다.</summary>
    private string? StockPath =>
        !SkippedConvert && ConvertedImage is { } image && Context.Desktop.CanRead(image.Path) ? image.Path : null;

    private StatusCardState FetchingCard => new(
        StatusCardKind.Running,
        Strings.Get("root.fetch.running.title"),
        _fetchProgress is var (current, total)
            ? Strings.Format(Text("root.fetch.running.copy", ("current", current), ("total", total)))
            : Strings.Get("root.fetch.running.body"));

    private StatusCardState FetchedCard
    {
        get
        {
            var file = FetchedFile!;
            var first = file switch
            {
                _ when PatchedCheck == FileCheckState.Warning => _patchedCheck!,
                { IsSelected: true } => Text("root.fetch.done.selected"),
                { StockMatch: true, Count: > 1 } => Text("root.fetch.done.latest", ("count", file.Count)),
                { StockMatch: true } => Text("root.fetch.done.match"),
                _ => Text("root.fetch.unverified.body"),
            };
            var isDone = PatchedCheck == FileCheckState.Ok && (file.IsSelected || file.StockMatch == true);
            var name = file.ModifiedAt is { } time
                ? Strings.Format(Text("root.fetch.done.file", ("file", file.Name), ("time", Strings.DateTime(time))))
                : file.Name;
            return new StatusCardState(
                isDone ? StatusCardKind.Done : StatusCardKind.Warning,
                Strings.Get(isDone ? "root.fetch.done.title" : "root.fetch.unverified.title"),
                $"{Strings.Format(first)}\n{name}\n{Strings.Get(isDone ? "root.fetch.done.next" : "root.fetch.unverified.next")}");
        }
    }

    private StatusCardState FetchFailedCard =>
        new(_fetchFailure!.Kind, Strings.Format(_fetchFailure.Title), Strings.Format(_fetchFailure.Body));

    public override Task CancelRunningAsync()
    {
        _isFetchLeft = true;
        _fetchInspection?.Cancel();
        return base.CancelRunningAsync();
    }

    /// <summary>기기의 <c>Download</c> 폴더에서 패치한 파일을 가져온다. 기기나 파일을 정하지 못하면 물어보고 다시 부른다.</summary>
    [RelayCommand(CanExecute = nameof(CanEditFile))]
    private async Task FetchPatchedAsync()
    {
        var serial = Session.TargetSerial;
        string? name = null;
        while (true)
        {
            var isMissing = false;
            EngineResult? question = null;
            _fetchProgress = null;
            _isFetchCancelled = _isFetchLeft = false;
            AnnouncesCard = true;
            Connection.Clear();
            Show(RootScreen.S026);
            await RunWorkAsync(async cancellation =>
            {
                if (!await EnsureDependenciesAsync(cancellation))
                {
                    isMissing = MissingDependencies.Count > 0;
                    ShowPatchedStart();
                    return;
                }

                question = await PullAsync(serial, name, cancellation);
            });
            if (isMissing)
            {
                await ShowMissingDependenciesAsync();
                return;
            }

            if (question is null)
            {
                return;
            }

            if (question.Reason == "device-multiple")
            {
                serial = await Context.Dialogs.SelectDeviceAsync(DeviceModes.Adb, DeviceInfo.ListFromJson(question.Data));
            }
            else
            {
                // 고르는 동안 다른 기기를 연결해도 목록을 읽은 기기에서 가져온다.
                serial = DeviceInfo.FromJson(question.DataValue("device"))?.Serial ?? serial;
                name = await Context.Dialogs.SelectPatchedFileAsync(
                    PatchedFile.ListFromResult(question),
                    HasExcluded(question),
                    question.DataFlag("isTimeReliable") == true);
            }

            if (IsLeaving || (question.Reason == "device-multiple" ? serial : name) is null)
            {
                ShowPatchedStart();
                return;
            }
        }
    }

    /// <summary>파일을 받아 검사하고 갈 화면을 연다.</summary>
    /// <returns>기기나 파일을 사용자가 골라야 하면 그 결과. 화면을 정했으면 null.</returns>
    private async Task<EngineResult?> PullAsync(string? serial, string? name, CancellationToken cancellation)
    {
        var stock = StockPath;
        var result = await RunCommandAsync(PullCommand(serial, name, stock), cancellation, received: FollowPull);
        if (IsPullStopped(result, cancellation))
        {
            ShowPatchedStart();
            return null;
        }

        if ((result.Reason == "device-multiple" && serial is null)
            || (result.Reason == "file-multiple" && name is null && PatchedFile.ListFromResult(result).Count > 0))
        {
            // 이동할지 묻는 중이면 답을 받은 뒤에 고르게 한다.
            await WaitForAnswerAsync(cancellation);
            if (!cancellation.IsCancellationRequested)
            {
                return result;
            }

            ShowPatchedStart();
            return null;
        }

        if (!result.IsDone || result.DataText("path") is not { } path)
        {
            AnnounceAutoSwitch();
            ShowFetchFailure(FailureOf(result, name));
            return null;
        }

        using var inspection = new CancellationTokenSource();
        _fetchInspection = inspection;
        var inspected = await RunCommandAsync(InspectCommand(path, stock), inspection.Token);
        _fetchInspection = null;
        if (_isFetchLeft)
        {
            ShowPatchedStart();
            return null;
        }

        AnnounceAutoSwitch();
        ShowFetched(result, path, inspected, isSelected: name is not null);
        return null;
    }

    /// <summary>취소했으면 늦게 온 결과를 쓰지 않는다. '가져오기 취소'가 닿기 전에 저장까지 마쳤으면 그대로 이어 간다.</summary>
    private bool IsPullStopped(EngineResult result, CancellationToken cancellation) =>
        result.Exit == EngineExit.Cancelled || (cancellation.IsCancellationRequested && (_isFetchLeft || !result.IsDone));

    private EngineCommand PullCommand(string? serial, string? name, string? stock)
    {
        List<string> arguments = [@"--to=data\work", "--timeout=30"];
        if (stock is not null)
        {
            arguments.Add($"--stock={stock}");
        }

        if (name is not null)
        {
            arguments.Add($"--name={name}");
        }

        if (serial is not null)
        {
            arguments.Add($"--serial={serial}");
        }

        // 기기를 바꾸지 않는 이 명령만으로는 작업 기록을 만들지 않는다(V06-01 '기록 단위와 저장 항목').
        var history = Session.History(_task);
        return EngineCommand.Run("files pull-patched", [.. arguments]) with
        {
            History = Session.OpenHistoryId is null ? history with { History = "none" } : history,
        };
    }

    private void FollowPull(EngineEvent message)
    {
        if (message is ProgressEvent { Current: { } current, Total: { } total })
        {
            AnnouncesCard = _fetchProgress is null;
            _fetchProgress = (current, total);
            OnPropertyChanged(nameof(Card));
        }
    }

    private static bool HasExcluded(EngineResult result) =>
        result.DataValue("excluded") is { ValueKind: System.Text.Json.JsonValueKind.Number } excluded && excluded.GetDouble() > 0;

    private void ShowFetched(EngineResult result, string path, EngineResult inspected, bool isSelected)
    {
        var (state, check, sha256) = Judge(inspected, path);
        if (state == FileCheckState.Error)
        {
            // 앞서 고른 파일을 같은 이름으로 덮어썼으면 그 파일도 쓸 수 없다.
            if (string.Equals(path, PatchedPath, StringComparison.OrdinalIgnoreCase))
            {
                ClearPatched();
            }

            ShowFetchFailure(new FetchFailure(StatusCardKind.Failed, Text("root.fetch.failed.title"), check!));
            return;
        }

        FetchedFile = PatchedFile.FromResult(result, path, isSelected);
        PatchedPath = path;
        PatchedSha256 = sha256;
        SetPatchedCheck(state, check);
        if (Session.TargetSerial is null && DeviceInfo.FromJson(result.DataValue("device")) is { } device)
        {
            Session.UseDevice(device);
            KeepDevice(device);
        }

        Show(RootScreen.S028);
    }

    private void ShowFetchFailure(FetchFailure failure)
    {
        _fetchFailure = failure;

        // 앞서 플래싱하다 실패했으면 그 이유를 기록에 남긴다.
        _failure = HasWritten ? _failure : failure.Title;
        Show(RootScreen.S029);
    }

    /// <summary><c>V03-03-029</c>의 표. 기기에서 할 일이 남았으면 주의, 연결이나 오류 때문이면 실패다.</summary>
    /// <param name="name">목록에서 고른 파일. 없으면 null이다.</param>
    private FetchFailure FailureOf(EngineResult result, string? name)
    {
        return result.Reason switch
        {
            // 고른 파일이 그사이 없어졌거나 비교할 이미지를 읽지 못한 것은 폴더가 빈 것이 아니다.
            "file-missing" when name is null && result.Exit == EngineExit.Failed => Caution("root.fetch.none.title", Text("root.fetch.none.body")),
            "stock-mismatch" => Caution("root.fetch.none.title", Text("root.fetch.mismatch.body", ("file", FileName(ConvertedImage?.Path)))),
            "patch-unfinished" => Caution("root.fetch.unfinished.title", Text("root.fetch.unfinished.body")),
            "storage-locked" => Caution("root.fetch.failed.title", Text("root.fetch.locked.body")),

            // 다른 모드의 기기가 여러 대이면 어느 기기인지 알 수 없다.
            "device-other-mode" when DeviceInfo.FromJson(result.DataValue("device")) is { } device => Caution(
                "common.device.othermode.title",
                Text("root.fetch.othermode.body", ("mode", DeviceModeNames.Display(device.Mode)))),
            "device-not-found" => Failed("common.device.failed.title", "common.device.notfound.body"),
            "unauthorized" or "device-other-mode" => Failed("common.device.failed.title", "common.device.failed.body"),
            "device-other-serial" => Failed("common.device.failed.title", "common.device.changed.body"),
            "save-failed" or "tool-missing" or EngineResult.EngineExitReason =>
                Failed("root.fetch.failed.title", RunFailure.BodyKey(result.Reason)!),
            _ => Failed("root.fetch.failed.title", "root.fetch.failed.body"),
        };

        static FetchFailure Caution(string titleKey, Message body) => new(StatusCardKind.Warning, Text(titleKey), body);

        static FetchFailure Failed(string titleKey, string bodyKey) => new(StatusCardKind.Failed, Text(titleKey), Text(bodyKey));
    }

    private bool CanCancelFetch() =>
        !IsLeaving
        && !IsStopping
        && !_isFetchCancelled
        && RunningKind == EngineTaskKind.Read
        && CurrentScreen == RootScreen.S026;

    [RelayCommand(CanExecute = nameof(CanCancelFetch))]
    private Task CancelFetchAsync()
    {
        _isFetchCancelled = true;
        NotifyCommands();
        return _fetchInspection is null ? base.CancelRunningAsync() : Task.CompletedTask;
    }

    /// <summary>가져오지 못한 이유를 보일 상태 카드.</summary>
    private sealed record FetchFailure(StatusCardKind Kind, Message Title, Message Body);
}
