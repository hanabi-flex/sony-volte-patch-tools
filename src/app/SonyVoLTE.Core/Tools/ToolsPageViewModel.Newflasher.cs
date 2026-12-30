using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.Tools;

/// <summary>사용자가 고른 newflasher zip의 상태.</summary>
public enum NewflasherState
{
    Checking,
    None,
    Ok,
    Missing,
    Invalid,

    /// <summary>읽지 못했다.</summary>
    Failed,
}

/// <summary>수동 업데이트 준비에서 쓸 newflasher의 조회와 선택(<c>V05-01-008</c>). 설정의 도구 경로와 같은 값이다.</summary>
public sealed partial class ToolsPageViewModel
{
    private const string NewflasherKey = "tools.newflasher";

    private CancellationTokenSource? _newflasherQuery;
    private string? _newflasherVersion;

    /// <summary>쓰고 있는 zip의 전체 경로. 고르지 않았으면 null이다.</summary>
    public string? NewflasherPath { get; private set; }

    /// <summary>파일 이름 자리의 문구. 고른 파일을 저장하지 못했으면 이유다.</summary>
    public string NewflasherText => NewflasherErrorKey is { } error ? Strings.Get(error) : Newflasher switch
    {
        var state when IsCheckingNewflasher || state == NewflasherState.Checking => Strings.Get("common.status.checking"),
        NewflasherState.None => Strings.Get("tools.update.newflasher.none"),
        NewflasherState.Ok => _newflasherVersion is { } version
            ? Strings.Format("tools.update.newflasher.file", new Dictionary<string, object>
            {
                ["name"] = Path.GetFileName(NewflasherPath!),
                ["version"] = version,
            })
            : Path.GetFileName(NewflasherPath!),
        NewflasherState.Missing => Strings.Get("common.file.missing"),
        NewflasherState.Invalid => Strings.Get("tools.update.newflasher.invalid"),
        _ => Strings.Get("settings.error.query"),
    };

    public bool HasNewflasherError => NewflasherErrorKey is not null
        || (!IsCheckingNewflasher && Newflasher is NewflasherState.Missing or NewflasherState.Invalid or NewflasherState.Failed);

    public bool CanPrepareNewflasher => Newflasher == NewflasherState.Ok;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPrepareNewflasher))]
    private partial NewflasherState Newflasher { get; set; }

    /// <summary>고른 파일을 검사하는 중이다. 끝날 때까지 이전 선택이 그대로다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewflasherText), nameof(HasNewflasherError))]
    private partial bool IsCheckingNewflasher { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewflasherText), nameof(HasNewflasherError))]
    private partial string? NewflasherErrorKey { get; set; }

    /// <summary>준비할 수 있게 되면 켠다. 사용자가 끈 뒤에 같은 파일을 다시 읽은 것은 바뀐 것이 아니다.</summary>
    partial void OnNewflasherChanged(NewflasherState oldValue, NewflasherState newValue) => PrepareNewflasher = CanPrepareNewflasher;

    private void OnReturned(object? sender, EventArgs e)
    {
        if (CurrentScreen == ToolsScreen.S008 && !IsCheckingNewflasher)
        {
            _ = ReadNewflasherAsync();
        }
    }

    /// <summary>쓰고 있는 파일을 읽는다. 읽을 때까지 앞서 읽은 상태를 그대로 둔다.</summary>
    private Task ReadNewflasherAsync() => RunInBackgroundAsync(async page =>
    {
        _newflasherQuery?.Cancel();
        using var query = CancellationTokenSource.CreateLinkedTokenSource(page);
        _newflasherQuery = query;
        var result = await Context.Engine.QueryAsync(EngineCommand.Query("version"), query.Token);
        if (_newflasherQuery == query)
        {
            _newflasherQuery = null;
        }

        if (query.IsCancellationRequested)
        {
            return;
        }

        var tool = result.IsDone && result.DataValue("tools") is { ValueKind: JsonValueKind.Array } tools
            ? tools.EnumerateArray().FirstOrDefault(tool => tool.Text("id") == "newflasher")
            : default;
        ShowNewflasher(tool.Text("path"), tool.Text("version"), tool.Text("state") switch
        {
            "none" => NewflasherState.None,
            "ok" when tool.Text("path") is not null => NewflasherState.Ok,
            "missing" => NewflasherState.Missing,
            "invalid" => NewflasherState.Invalid,
            _ => NewflasherState.Failed,
        });
    });

    private void ShowNewflasher(string? path, string? version, NewflasherState state)
    {
        NewflasherPath = path;
        _newflasherVersion = version;
        Newflasher = state;
        OnPropertyChanged(nameof(NewflasherPath));
        OnPropertyChanged(nameof(NewflasherText));
        OnPropertyChanged(nameof(HasNewflasherError));
    }

    private bool CanBrowseNewflasher() => IsIdle && CurrentScreen == ToolsScreen.S008 && !IsPlanning;

    [RelayCommand(CanExecute = nameof(CanBrowseNewflasher))]
    private async Task BrowseNewflasherAsync()
    {
        if (await Context.Desktop.PickFileAsync(".zip") is { } path && CanBrowseNewflasher())
        {
            await SaveNewflasherAsync(path);
        }
    }

    /// <summary>고른 파일을 검사하고 저장한다. 통과하지 못하면 이전 선택을 그대로 쓴다.</summary>
    private async Task SaveNewflasherAsync(string path)
    {
        _newflasherQuery?.Cancel();
        NewflasherErrorKey = null;
        IsCheckingNewflasher = true;
        EngineResult? result = null;
        await RunWorkAsync(async cancellation => result = await RunCommandAsync(
            EngineCommand.Query("config set", NewflasherKey, path), cancellation));
        IsCheckingNewflasher = false;
        if (result is { IsDone: true })
        {
            var saved = result.DataValue("values") is { ValueKind: JsonValueKind.Array } values
                ? values.EnumerateArray().FirstOrDefault(value => value.Text("key") == NewflasherKey)
                : default;
            ShowNewflasher(path, saved.Text("version"), NewflasherState.Ok);
            PrepareNewflasher = true;
            return;
        }

        NewflasherErrorKey = result switch
        {
            // 저장한 뒤에 멈췄을 수도 있어 다시 읽은 상태만 보인다.
            null or { Exit: EngineExit.Cancelled } or { Reason: "timeout" or EngineResult.EngineExitReason } => null,
            { Reason: "file-missing" } => "common.file.missing",
            { Reason: "tool-invalid" } => "tools.update.newflasher.invalid",
            { Reason: "save-failed" or "locked" } => "settings.error.save",
            _ => "settings.error.query",
        };
        _ = ReadNewflasherAsync();
    }
}
