using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Profile;

/// <summary>
/// EFS 프로필 카드. 메인과 EFS 패치가 같은 것을 쓰므로 앱에 하나만 둔다(V01-01 'WinUI 구성').
/// </summary>
/// <param name="selectLabTag">실험 태그 선택 대화상자를 연다. 인자는 쓰고 있는 태그이고 취소하면 null이다.</param>
public sealed partial class ProfileCardViewModel : ObservableObject
{
    private static readonly TimeSpan StatusLimit = TimeSpan.FromSeconds(10);

    private readonly EngineClient _engine;
    private readonly SettingsStore _settings;
    private readonly Strings _strings;
    private readonly Func<string?, Task<PatchTag?>> _selectLabTag;
    private readonly Signal _idle = new();

    // 상태 줄은 하나지만 앞선 것이 없어지면 남아 있는 다음 것을 보이므로 이유를 따로 둔다('상태 줄의 우선순위').
    private ProfileStatus? _updateFailure;
    private bool _statusReadFailed;
    private ProfileStatus? _queryFailure;
    private bool _isOffline;
    private ProfileStatus? _info;

    private bool _isReadingStatus;
    private bool _isStatusAbandoned;
    private bool _hasNoLatest;
    private CancellationTokenSource? _query;
    private CancellationTokenSource? _statusQuery;
    private EngineRun? _update;
    private Task _historyClosing = Task.CompletedTask;

    public ProfileCardViewModel(
        EngineClient engine,
        SettingsStore settings,
        Strings strings,
        Func<string?, Task<PatchTag?>> selectLabTag)
    {
        _engine = engine;
        _settings = settings;
        _strings = strings;
        _selectLabTag = selectLabTag;
        Channel = settings.Get("patches.channel") == "lab" ? PatchChannel.Lab : PatchChannel.Stable;
        strings.PropertyChanged += (_, _) => Refresh();
    }

    /// <summary>업데이트를 남길 작업 기록. 카드를 연 페이지가 정한다.</summary>
    public Func<HistoryArguments> UpdateHistory { get; set; } = () => new HistoryArguments("patches.update", "home");

    public PatchChannel Channel { get; private set; }

    public string? LabTag => _settings.Get("patches.labTag");

    public string? LabCommit => _settings.Get("patches.labCommit");

    /// <summary>받아 둔 프로필. 읽는 중이거나 없거나 알 수 없으면 null.</summary>
    public PatchTag? Current { get; private set; }

    public PatchTag? Latest { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>글로벌 밴드셋이 이미 들어 있는 통신사 폴더와 SIM 슬롯.</summary>
    public IReadOnlySet<(string Carrier, int Sim)> BandsetSame { get; private set; } = new HashSet<(string, int)>();

    public CacheState Cache { get; private set; }

    public bool HasValidCache => Cache == CacheState.Valid;

    public bool IsQuerying => _query is not null;

    public bool IsUpdating => _update is not null;

    /// <summary>첫 자동 조회나 사용자가 시작한 조회를 끝까지 실행했다.</summary>
    public bool IsAutoQueryDone { get; private set; }

    /// <summary>실행 중인 조회를 사용자가 시작했다. 이동할 때 확인을 거친다.</summary>
    public bool IsUserQuery { get; private set; }

    public UpdateStage Stage { get; private set; }

    /// <summary>0~1.</summary>
    public double Progress { get; private set; }

    /// <summary>페이지의 이동 확인이 쓰는 작업 종류.</summary>
    public EngineTaskKind RunningKind =>
        IsUpdating || (IsQuerying && IsUserQuery) ? EngineTaskKind.Read : EngineTaskKind.None;

    public ProfileStatus? Status =>
        IsUpdating ? null
        : _updateFailure
            ?? (Cache == CacheState.Damaged ? new ProfileStatus(ProfileStatusKind.Error, "common.profile.error.integrity.cache") : null)
            ?? (_statusReadFailed ? new ProfileStatus(ProfileStatusKind.Error, "common.profile.error.status") : null)
            ?? _queryFailure
            ?? OfflineStatus()
            ?? _info;

    public bool CanSelectChannel => !IsUpdating;

    /// <summary>화면에 보이는 채널 순서. 되돌릴 때 같은 값을 다시 알릴 수 있게 저장하지 않고 계산한다.</summary>
    public int ChannelIndex => (int)Channel;

    public bool IsReadingStatus => _isReadingStatus;

    public bool IsCurrentDamaged => Cache == CacheState.Damaged;

    public string CurrentText => Cache switch
    {
        _ when _isReadingStatus => _strings.Get("common.status.checking"),
        CacheState.None => _strings.Get("common.status.none"),
        CacheState.Damaged => VersionText("common.profile.damaged", Current),
        _ => VersionText("common.profile.version", Current),
    };

    /// <summary>태그와 커밋 앞자리. 둘 가운데 하나라도 모르면 null.</summary>
    public string? CurrentDetail => Detail(Current) is { } detail ? _strings.Format(detail) : null;

    public string LatestText =>
        IsQuerying ? _strings.Get("common.status.checking")
        : _hasNoLatest ? _strings.Get("common.status.none")
        : VersionText("common.profile.version", Latest);

    public string UpdatedText => Cache switch
    {
        _ when _isReadingStatus => _strings.Get("common.status.checking"),
        CacheState.None => _strings.Get("common.status.none"),
        _ => UpdatedAt is { } time ? _strings.DateTime(time) : _strings.Get("common.profile.unknown"),
    };

    public string? StatusText => Status is { } status ? _strings.Get(status.Key).Replace('\n', ' ') : null;

    public string? StatusDetail => Status?.Detail is { } detail ? _strings.Format(detail) : null;

    public string StageText => _strings.Get(Stage switch
    {
        UpdateStage.Download => "common.profile.updating.download",
        UpdateStage.Verify => "common.profile.updating.verify",
        _ => "common.profile.updating",
    });

    /// <summary>저장소 이름. 링크 글자로 쓴다.</summary>
    public string Repository => _settings.Get("patches.repository") ?? string.Empty;

    public Uri? RepositoryAddress =>
        Repository.Length > 0 && Uri.TryCreate("https://github.com/" + Repository, UriKind.Absolute, out var address) ? address : null;

    /// <summary>카드가 있는 페이지에 들어왔다. 저장된 상태를 읽고, 최신 버전은 앱에서 한 번만 스스로 조회한다.</summary>
    public async Task EnterAsync()
    {
        if (IsUpdating)
        {
            return;
        }

        var status = ReadStatusAsync();
        if (!IsAutoQueryDone && !IsQuerying)
        {
            await QueryLatestAsync(isUser: false);
        }

        await status;
    }

    /// <summary>실행 중인 조회와 업데이트를 취소하고, 끝나서 작업 기록을 닫을 때까지 기다린다.</summary>
    public async Task CancelAsync()
    {
        _isStatusAbandoned = _isReadingStatus;
        _statusQuery?.Cancel();
        _query?.Cancel();
        _update?.Cancel();
        while (_isReadingStatus || IsQuerying || IsUpdating)
        {
            await _idle.Task;
        }

        await _historyClosing;
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        // 저장된 상태를 읽지 못했으면 그것부터 다시 읽는다.
        var status = _statusReadFailed ? ReadStatusAsync() : Task.CompletedTask;
        if (Channel == PatchChannel.Lab)
        {
            if (await _selectLabTag(LabTag) is { } tag)
            {
                UseLabTag(tag);
            }
        }
        else
        {
            await QueryLatestAsync(isUser: true);
        }

        await status;
    }

    /// <summary>
    /// 채널을 바꾼다. 실험 채널은 태그를 고른 뒤에 바꾸며, 취소하면 <see cref="ChannelIndex"/>를 다시 알려 화면을 되돌린다.
    /// </summary>
    public async Task SelectChannelAsync(PatchChannel channel)
    {
        if (channel == Channel || !CanSelectChannel)
        {
            Refresh();
            return;
        }

        if (channel == PatchChannel.Lab)
        {
            if (await _selectLabTag(LabTag) is { } tag)
            {
                UseLabTag(tag);
            }

            Refresh();
            return;
        }

        Channel = PatchChannel.Stable;
        _settings.Set(("patches.channel", "stable"));
        await QueryLatestAsync(isUser: true);
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        if (Latest is null)
        {
            // 손상된 프로필은 최신 버전을 몰라도 다시 받을 수 있다.
            await QueryLatestAsync(isUser: true);
            if (Latest is null)
            {
                // 업데이트를 눌러 한 조회이므로 그 실패를 손상 문구보다 먼저 알린다.
                _updateFailure = _queryFailure;
                Refresh();
                return;
            }
        }

        if (Latest is not { } target || !CanUpdate)
        {
            return;
        }

        List<string> arguments = [$"--tag={target.Tag}", "--yes"];
        if (target.Channel == PatchChannel.Lab)
        {
            arguments.Add($"--expect-commit={target.Commit}");
        }

        _updateFailure = null;
        _isOffline = false;
        _info = null;
        Stage = UpdateStage.Resolve;
        Progress = 0;
        var update = _engine.Start(EngineCommand.Run("patches update", [.. arguments]) with { History = UpdateHistory() });
        _update = update;
        Refresh();

        await foreach (var message in update.Events)
        {
            switch (message)
            {
                case StepEvent { IsStart: true, NameKey: "common.step.profile.download" }:
                    Stage = UpdateStage.Download;
                    break;
                case StepEvent { IsStart: true, NameKey: "common.step.profile.verify" }:
                    Stage = UpdateStage.Verify;
                    break;
                case ProgressEvent { Value: { } value }:
                    Progress = Math.Clamp(value, 0, 1);
                    break;
                default:
                    continue;
            }

            Refresh();
        }

        var result = await update.Completion;
        ApplyUpdateResult(result);
        CloseHistory(result);
        _update = null;
        Settle();
    }

    [RelayCommand(CanExecute = nameof(CanCancelUpdate))]
    private void CancelUpdate()
    {
        _update?.Cancel();
        CancelUpdateCommand.NotifyCanExecuteChanged();
    }

    private bool CanCheck => !IsQuerying && !IsUpdating;

    private bool CanUpdate =>
        !IsQuerying && !IsUpdating && !_isReadingStatus && Cache switch
        {
            CacheState.Unknown => false,
            CacheState.Damaged => true,
            CacheState.None => Latest is not null,
            _ => Latest is not null && Latest.Commit != Current?.Commit,
        };

    private bool CanCancelUpdate => _update is { IsCancelRequested: false };

    private void UseLabTag(PatchTag tag)
    {
        _query?.Cancel();
        Channel = PatchChannel.Lab;
        _settings.Set(("patches.labTag", tag.Tag), ("patches.labCommit", tag.Commit), ("patches.channel", "lab"));
        ClearQuery();
        Latest = tag;
        IsAutoQueryDone = true;
        ShowUpToDate();
        Refresh();
    }

    private async Task ReadStatusAsync()
    {
        if (_isReadingStatus)
        {
            return;
        }

        _isReadingStatus = true;
        Refresh();
        using var limit = new CancellationTokenSource(StatusLimit);
        _statusQuery = limit;
        var result = await _engine.QueryAsync(EngineCommand.Query("patches status"), limit.Token);
        _statusQuery = null;
        _isReadingStatus = false;
        if (!_isStatusAbandoned)
        {
            ApplyStatus(result.IsDone ? result.Data : default);
            ShowUpToDate();
        }

        // 화면을 떠나며 그만둔 것은 읽기 실패가 아니므로 앞서 읽은 값을 그대로 둔다.
        _isStatusAbandoned = false;
        Settle();
    }

    private void ApplyStatus(JsonElement data)
    {
        Cache = data.Text("integrity") switch
        {
            "none" => CacheState.None,
            "ok" => CacheState.Valid,
            "damaged" => CacheState.Damaged,
            _ => CacheState.Unknown,
        };
        _statusReadFailed = Cache == CacheState.Unknown;
        UpdatedAt = data.Time("updatedAt");
        Current = data.Text("tag") is { } tag && data.Text("commit") is { } commit
            ? new PatchTag(tag, data.Text("displayVersion") ?? tag, commit)
            : null;
        BandsetSame = data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("bandsetSame", out var same) && same.ValueKind == JsonValueKind.Array
            ? same.EnumerateArray()
                .Where(item => item.TryGetProperty("same", out var value) && value.ValueKind == JsonValueKind.True)
                .Select(item => (item.Text("carrier") ?? string.Empty, item.Number("sim") ?? 0))
                .ToHashSet()
            : [];
    }

    private async Task QueryLatestAsync(bool isUser)
    {
        _query?.Cancel();
        using var query = new CancellationTokenSource();
        _query = query;
        IsUserQuery = isUser;
        ClearQuery();
        Latest = null;
        Refresh();

        var channel = Channel;
        var result = await _engine.QueryAsync(
            EngineCommand.Query("patches list", channel == PatchChannel.Lab ? "--channel=lab" : "--channel=stable"),
            query.Token);
        if (_query != query)
        {
            // 새 조회나 태그 선택이 이 조회를 대신했다.
            return;
        }

        _query = null;
        IsUserQuery = false;
        if (!query.IsCancellationRequested)
        {
            IsAutoQueryDone = true;
            ApplyList(result, channel);
        }

        ShowUpToDate();
        Settle();
    }

    private void ApplyList(EngineResult result, PatchChannel channel)
    {
        if (!result.IsDone || PatchTag.ListFromJson(result.Data) is not { } tags)
        {
            _isOffline = result.Reason == "network";
            _queryFailure = new ProfileStatus(
                ProfileStatusKind.Error,
                result.Reason == "ratelimit" ? "common.profile.error.ratelimit" : "common.profile.error.list");
            return;
        }

        if (channel == PatchChannel.Stable)
        {
            Latest = tags.FirstOrDefault();
            _hasNoLatest = Latest is null;
            _queryFailure = _hasNoLatest ? new ProfileStatus(ProfileStatusKind.Warning, "common.profile.error.nostable") : null;
            return;
        }

        var found = tags.FirstOrDefault(tag => tag.Tag == LabTag);
        if (found is null)
        {
            _hasNoLatest = true;
            _queryFailure = new ProfileStatus(ProfileStatusKind.Warning, "common.profile.error.notag");
        }
        else if (!string.Equals(found.Commit, LabCommit, StringComparison.OrdinalIgnoreCase))
        {
            // 고를 때의 커밋만 받는다. 최신 버전을 비워 업데이트를 막는다.
            _queryFailure = new ProfileStatus(ProfileStatusKind.Warning, "common.profile.status.tagmoved");
        }
        else
        {
            Latest = found;
        }
    }

    private void ApplyUpdateResult(EngineResult result)
    {
        if (result.IsDone)
        {
            ApplyStatus(result.Data);
            _info = new ProfileStatus(ProfileStatusKind.Success, "common.profile.status.updated");
            return;
        }

        if (result.Exit == EngineExit.Cancelled)
        {
            _info = new ProfileStatus(ProfileStatusKind.Info, "common.profile.status.cancelled");
            return;
        }

        if (result.Reason == "network" && HasValidCache)
        {
            _isOffline = true;
            Latest = null;
            return;
        }

        if (result.Reason is "tag-moved" or "notfound")
        {
            // 조회에서 같은 이유가 나왔을 때처럼 업데이트를 막는다.
            Latest = null;
            _hasNoLatest = result.Reason == "notfound";
        }

        _updateFailure = result.Reason switch
        {
            "network" => new(ProfileStatusKind.Error, "common.profile.error.list"),
            "integrity" => new(ProfileStatusKind.Error, "common.profile.error.integrity.download"),
            "ratelimit" => new(ProfileStatusKind.Error, "common.profile.error.ratelimit"),
            "locked" => new(ProfileStatusKind.Warning, "common.profile.error.locked"),
            "tag-moved" => new(ProfileStatusKind.Warning, "common.profile.status.tagmoved"),
            "notfound" => new(
                ProfileStatusKind.Warning,
                Channel == PatchChannel.Lab ? "common.profile.error.notag" : "common.profile.error.nostable"),
            _ => new(
                ProfileStatusKind.Error,
                HasValidCache ? "common.profile.error.download" : "common.profile.error.download.nocache"),
        };
    }

    /// <summary>업데이트 한 번이 기록 한 건이다. 앞에서 정한 상태 줄의 문구를 남긴다.</summary>
    private void CloseHistory(EngineResult result)
    {
        if (result.HistoryId is not { } id)
        {
            return;
        }

        var outcome = result.Exit switch
        {
            EngineExit.Done => "done",
            EngineExit.Cancelled => "cancelled",
            _ => "failed",
        };
        var status = _updateFailure ?? OfflineStatus() ?? _info;
        _historyClosing = _engine.FinishHistoryAsync(id, outcome, status is null ? null : new Message(status.Key));
    }

    private ProfileStatus? OfflineStatus() =>
        _isOffline && HasValidCache
            ? new ProfileStatus(ProfileStatusKind.Warning, "common.profile.offline", Detail(Current))
            : null;

    private static Message? Detail(PatchTag? tag) => tag is null
        ? null
        : new Message(
            "common.profile.offline.detail",
            new Dictionary<string, object> { ["tag"] = tag.Tag, ["commit"] = tag.ShortCommit });

    private string VersionText(string key, PatchTag? tag) => tag is null
        ? _strings.Get("common.profile.unknown")
        : _strings.Format(key, new Dictionary<string, object>
        {
            ["version"] = tag.Version,
            ["channel"] = _strings.Get(tag.Channel == PatchChannel.Lab ? "common.profile.channel.lab" : "common.profile.channel.stable"),
        });

    private void ClearQuery()
    {
        _updateFailure = null;
        _queryFailure = null;
        _isOffline = false;
        _info = null;
        _hasNoLatest = false;
    }

    /// <summary>
    /// 쓸 수 있는 프로필이 최신이면 알린다. 업데이트 완료 문구는 다음 조회나 저장된 프로필이 없다고 읽을 때까지 바꾸지 않는다.
    /// </summary>
    private void ShowUpToDate()
    {
        if (Cache == CacheState.None && _info?.Key == "common.profile.status.updated")
        {
            _info = null;
        }

        if (_info?.Key is not (null or "common.profile.status.uptodate"))
        {
            return;
        }

        _info = HasValidCache && Latest is not null && Latest.Commit == Current?.Commit
            ? new ProfileStatus(ProfileStatusKind.Success, "common.profile.status.uptodate")
            : null;
    }

    private void Settle()
    {
        // 오프라인이면서 쓸 프로필이 있으면 조회 오류 대신 오프라인으로 알린다.
        if (_isOffline && HasValidCache)
        {
            _queryFailure = null;
        }

        Refresh();
        _idle.Raise();
    }

    /// <summary>값 대부분이 서로 이어져 있어 하나씩 알리지 않고 한 번에 다시 읽게 한다.</summary>
    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        CheckCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>실행 중인 일 하나가 끝날 때마다 기다리던 쪽을 깨운다.</summary>
    private sealed class Signal
    {
        private TaskCompletionSource _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task => _source.Task;

        public void Raise()
        {
            var raised = _source;
            _source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            raised.SetResult();
        }
    }
}
