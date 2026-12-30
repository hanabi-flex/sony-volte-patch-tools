using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.History;

/// <summary>작업 기록 목록과 상세, 지원용 로그의 미리보기와 저장(V06-01). 기록은 엔진만 쓴다.</summary>
public sealed partial class HistoryPageViewModel : EngineTaskViewModel
{
    private const int MaxNameLength = 80;

    private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(30);

    private readonly string _workFolder;
    private readonly Action<string, string> _copyFile;
    private readonly TimeProvider _clock;
    private readonly HistoryText _text;

    // 처음 조회가 끝나기 전에는 null이다.
    private IReadOnlyList<HistoryRecord>? _records;
    private string? _selectedId;
    private HistoryEntry? _entry;
    private CancellationTokenSource? _detailCancel;
    private string? _loadingId;
    private int _listQuery;

    // Detail을 만든 기록과 언어.
    private HistoryEntry? _shownEntry;
    private string? _shownLocale;

    private CancellationTokenSource? _previewCancel;
    private Task _previewing = Task.CompletedTask;
    private int _preview;
    private string? _previewLocale;
    private string? _previewText;
    private HistorySaveStatus? _saveStatus;
    private bool _isPicking;
    private int _copy;

    /// <param name="folder">앱 폴더.</param>
    /// <param name="copyFile">첫째 파일을 둘째 위치에 복사하고, 있으면 바꾼다.</param>
    public HistoryPageViewModel(WizardContext context, string folder, Action<string, string> copyFile, TimeProvider clock)
        : base(context)
    {
        _workFolder = Path.Combine(folder, "data", "work");
        _copyFile = copyFile;
        _clock = clock;
        _text = new HistoryText(Strings);
        ShowBar();
    }

    /// <summary>복사했다는 문구를 보이는 시간.</summary>
    public TimeSpan CopiedTime { get; init; } = TimeSpan.FromSeconds(2);

    public HistoryScreen CurrentScreen { get; private set; } = HistoryScreen.S001;

    public IReadOnlyList<HistoryGroup> GroupedRecords { get; private set; } = [];

    public bool HasRecords => GroupedRecords.Count > 0;

    public string CountText => Strings.Format(
        "history.list.count", new Dictionary<string, object> { ["count"] = GroupedRecords.Sum(group => group.Items.Count) });

    /// <summary>패치 전체를 내보낼 때는 고른 기록이 없다.</summary>
    public HistoryRecordItem? SelectedRecord => ExportRequest is null
        ? GroupedRecords.SelectMany(group => group.Items).FirstOrDefault(item => item.Id == _selectedId)
        : null;

    public HistoryDetail? Detail { get; private set; }

    /// <summary>보일 목록이 없는 동안의 조회다. 창으로 돌아와 다시 읽을 때는 보던 것을 그대로 둔다.</summary>
    public bool IsListLoading { get; private set; }

    public bool IsDetailLoading { get; private set; }

    /// <summary>고른 기록을 읽지 못했다.</summary>
    public bool HasDetailError { get; private set; }

    /// <summary>목록을 읽지 못했다.</summary>
    public bool IsReadError { get; private set; }

    public bool CanSelectRecord => CurrentScreen != HistoryScreen.S004;

    public bool IsExport => CurrentScreen == HistoryScreen.S004;

    public bool IsDetailShown => !IsExport && Detail is not null;

    public bool IsDetailErrorShown => !IsExport && HasDetailError;

    public bool IsRingShown => !IsExport && (IsListLoading || IsDetailLoading);

    public bool IsEmptyShown => CurrentScreen == HistoryScreen.S002 && !IsReadError && !IsListLoading;

    public bool IsReadErrorShown => CurrentScreen == HistoryScreen.S002 && IsReadError && !IsListLoading;

    /// <summary>결과 화면에서 이번 패치 전체를 내보내려고 열었다.</summary>
    public HistoryExportRequest? ExportRequest { get; private set; }

    /// <summary><c>이전</c>을 누르면 돌아갈 상태.</summary>
    public HistoryScreen ExportOrigin { get; private set; } = HistoryScreen.S001;

    public string ExportSubtitle => ExportRequest is null
        ? _entry is null ? string.Empty : _text.TaskName(_entry.Record)
        : Strings.Get("history.export.subtitle.wizard");

    [ObservableProperty]
    public partial bool IncludeEnv { get; set; } = true;

    public IReadOnlyList<LogLine> PreviewLines { get; private set; } = [];

    /// <summary>엔진이 만든 임시 파일. 이 파일을 그대로 보이고 복사한다.</summary>
    public string? PreviewPath { get; private set; }

    public bool IsPreviewLoading { get; private set; }

    public bool HasPreviewError { get; private set; }

    /// <summary><c>다시 시도</c>로 시작한 조회 중이다.</summary>
    [ObservableProperty]
    public partial bool IsRetrying { get; private set; }

    public ExportSaveState SaveState { get; private set; }

    public string? SavedPath { get; private set; }

    /// <summary>저장 결과(<see cref="HistorySaveStatus"/>).</summary>
    public override object? StatusContent => _saveStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    public partial bool IsCopied { get; private set; }

    public string CopyText => Strings.Get(IsCopied ? "history.export.copied" : "history.export.copy");

    private bool CanLeave => !IsLeaving;

    private bool CanOpenExport => !IsExport && Detail is not null && !IsLeaving;

    private bool CanGoBack => IsExport && !IsLeaving;

    private bool CanUsePreview => IsExport && PreviewPath is not null && !IsLeaving;

    private bool CanOpenFolder => SaveState == ExportSaveState.Saved;

    private bool CanRetry =>
        !IsLeaving && !IsBusy && (IsExport ? HasPreviewError : CurrentScreen == HistoryScreen.S002 && IsReadError);

    /// <summary>페이지에 들어왔다. 조회를 스스로 시작한다.</summary>
    /// <param name="request">결과 화면에서 이번 패치 전체를 내보내려고 열었으면 그 기록들.</param>
    public async Task EnterAsync(HistoryExportRequest? request)
    {
        Context.Desktop.Returned += OnReturned;
        ExportRequest = request;
        if (request is not null)
        {
            CurrentScreen = HistoryScreen.S004;
            await Task.WhenAll(RunInBackgroundAsync(ReadListAsync), MakePreviewAsync());
            return;
        }

        IsListLoading = true;
        Refresh();
        await RunInBackgroundAsync(ReadListAsync);
        await ShowSelectedAsync();
    }

    /// <summary>페이지를 떠났다.</summary>
    public void Close()
    {
        Context.Desktop.Returned -= OnReturned;
        _previewCancel?.Cancel();
        DeletePreview();
        Detach();
    }

    /// <summary>창을 닫을 때는 페이지를 떠나는 이벤트가 오지 않는다.</summary>
    public override Task CloseHistoryAsync()
    {
        DeletePreview();
        return Task.CompletedTask;
    }

    /// <summary>목록에서 골랐다. 앞서 고른 기록의 조회는 취소한다.</summary>
    public Task SelectAsync(HistoryRecordItem item)
    {
        if (!CanSelectRecord || IsLeaving || item.Id == _selectedId)
        {
            return Task.CompletedTask;
        }

        _selectedId = item.Id;
        _entry = null;
        return ShowSelectedAsync();
    }

    protected override void ShowBar()
    {
        Update();
        if (IsExport && _previewLocale is not null && _previewLocale != Strings.Locale)
        {
            _ = MakePreviewAsync();
        }
    }

    protected override void OnTaskChanged() => Refresh();

    partial void OnIncludeEnvChanged(bool value)
    {
        if (IsExport)
        {
            _ = MakePreviewAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanLeave), AllowConcurrentExecutions = true)]
    private Task MainAsync() => LeaveAsync(LeaveTarget.Home, AppPage.Home, null);

    private async Task LeaveAsync(LeaveTarget target, AppPage page, object? parameter)
    {
        if (!await Context.Dialogs.ConfirmLeaveAsync(this, target) || IsLeaving)
        {
            return;
        }

        IsLeaving = true;
        await CancelRunningAsync();
        Context.Navigator.Open(page, parameter);
    }

    [RelayCommand(CanExecute = nameof(CanOpenExport))]
    private Task OpenExportAsync()
    {
        ExportOrigin = CurrentScreen;
        IncludeEnv = true;
        CurrentScreen = HistoryScreen.S004;
        return MakePreviewAsync();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack), AllowConcurrentExecutions = true)]
    private async Task PreviousAsync()
    {
        if (ExportRequest is { } request)
        {
            await LeaveAsync(LeaveTarget.Previous, request.From, request.FromParameter);
            return;
        }

        if (!await Context.Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Previous) || !CanGoBack)
        {
            return;
        }

        _preview++;
        _previewCancel?.Cancel();
        await _previewing;
        ClearPreview();
        _previewLocale = null;
        CurrentScreen = ExportOrigin;
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanUsePreview))]
    private void Copy()
    {
        if (Context.Desktop.CopyText(_previewText!))
        {
            _ = ShowCopiedAsync();
        }
    }

    // 고르는 창이 떠 있는 동안 버튼이 비활성이면 닫은 뒤 포커스가 돌아오지 못한다.
    [RelayCommand(CanExecute = nameof(CanUsePreview), AllowConcurrentExecutions = true)]
    private async Task ExportAsync()
    {
        if (_isPicking)
        {
            return;
        }

        _isPicking = true;
        string? target;
        try
        {
            var name = Strings.Get(ExportRequest is null ? "history.export.filename" : "history.export.filename.wizard");
            target = await Context.Desktop.PickSaveFileAsync(
                ToFileName(name, _clock.GetLocalNow().ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)),
                ".txt",
                Strings.Get("history.export.title"));
        }
        finally
        {
            _isPicking = false;
        }

        if (target is null || !CanUsePreview || PreviewPath is not { } source)
        {
            return;
        }

        bool isSaved;
        try
        {
            await Task.Run(() => _copyFile(source, target));
            isSaved = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            isSaved = false;
        }

        // 복사하는 동안 옵션을 바꿨거나 화면을 나갔으면 지금 미리보기의 결과가 아니다.
        if (source == PreviewPath)
        {
            SaveState = isSaved ? ExportSaveState.Saved : ExportSaveState.Failed;
            SavedPath = isSaved ? target : null;
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder() => _ = Context.Desktop.ShowFileAsync(SavedPath!);

    [RelayCommand(CanExecute = nameof(CanRetry), AllowConcurrentExecutions = true)]
    private async Task RetryAsync()
    {
        IsRetrying = true;
        if (IsExport)
        {
            await MakePreviewAsync();
        }
        else
        {
            IsListLoading = true;
            Refresh();
            await RunWorkAsync(ReadListAsync);
        }

        IsRetrying = false;
        await ShowSelectedAsync();
    }

    private async Task ShowCopiedAsync()
    {
        var copy = ++_copy;
        IsCopied = true;
        await Task.Delay(CopiedTime);
        if (copy == _copy)
        {
            IsCopied = false;
        }
    }

    private async void OnReturned(object? sender, EventArgs e)
    {
        // 저장할 위치를 고르는 창을 닫을 때도 온다.
        if (IsLeaving || IsExport || IsBusy || IsListLoading)
        {
            return;
        }

        await RunInBackgroundAsync(ReadListAsync);
        await ShowSelectedAsync();
    }

    /// <summary>제한 시간을 넘기면 취소 결과다.</summary>
    private async Task<EngineResult> QueryAsync(EngineCommand command, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(QueryLimit);
        return await Context.Engine.QueryAsync(command, limit.Token);
    }

    private async Task ReadListAsync(CancellationToken cancellation)
    {
        var query = ++_listQuery;
        var result = await QueryAsync(EngineCommand.Query("history list"), cancellation);
        if (query != _listQuery || cancellation.IsCancellationRequested)
        {
            return;
        }

        IsListLoading = false;
        var records = result.IsDone && result.DataValue("records") is { ValueKind: JsonValueKind.Array } content
            ? HistoryRecord.ListFromJson(content)
            : null;
        if (ExportRequest is { } request)
        {
            // 목록은 곁들여 보일 뿐이라 읽지 못하면 비워 둔다.
            _records = [.. (records ?? []).Where(record => request.HistoryIds.Contains(record.Id))];
        }
        else if (!IsExport)
        {
            ApplyList(records);
        }

        Refresh();
    }

    private void ApplyList(IReadOnlyList<HistoryRecord>? records)
    {
        _records = records ?? [];
        IsReadError = records is null;
        var selected = _records.FirstOrDefault(record => record.Id == _selectedId) ?? _records.FirstOrDefault();
        if (selected is null)
        {
            _detailCancel?.Cancel();
            _detailCancel = null;
            (_entry, _selectedId, _loadingId) = (null, null, null);
            IsDetailLoading = false;
            HasDetailError = false;
            CurrentScreen = HistoryScreen.S002;
            return;
        }

        if (selected.Id != _selectedId || (_entry is not null && !_entry.Record.IsSameRun(selected)))
        {
            _selectedId = selected.Id;
            _entry = null;
            HasDetailError = false;
        }

        if (CurrentScreen == HistoryScreen.S002)
        {
            CurrentScreen = HistoryScreen.S001;
        }
    }

    /// <summary>고른 기록의 내용이 아직 없으면 읽는다.</summary>
    private async Task ShowSelectedAsync()
    {
        if (_selectedId is not { } id || _entry is not null || IsExport || IsLeaving || _loadingId == id)
        {
            return;
        }

        _loadingId = id;
        _detailCancel?.Cancel();
        using var cancel = new CancellationTokenSource();
        _detailCancel = cancel;
        IsDetailLoading = true;
        HasDetailError = false;
        Refresh();
        EngineResult? result = null;
        await RunInBackgroundAsync(async cancellation =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, cancel.Token);
            var shown = await QueryAsync(EngineCommand.Query("history show", id), linked.Token);
            result = linked.IsCancellationRequested ? null : shown;
        });
        if (_detailCancel != cancel)
        {
            // 그사이 다른 기록을 골랐다.
            return;
        }

        _detailCancel = null;
        _loadingId = null;
        IsDetailLoading = false;
        if (result is not null)
        {
            _entry = result.IsDone ? HistoryEntry.FromJson(result.Data) : null;
            HasDetailError = _entry is null;
            CurrentScreen = _entry is null or { Record.Outcome: HistoryOutcome.Done } ? HistoryScreen.S001 : HistoryScreen.S003;
        }

        Refresh();
    }

    /// <summary>미리보기를 처음부터 만든다. 만드는 중이면 멈추고 다시 만든다.</summary>
    private async Task MakePreviewAsync()
    {
        var preview = ++_preview;
        _previewLocale = Strings.Locale;
        ClearPreview();
        IsPreviewLoading = true;
        Refresh();
        _previewCancel?.Cancel();
        await _previewing;
        if (preview != _preview)
        {
            return;
        }

        _previewing = RunWorkAsync(cancellation => MakePreviewAsync(preview, cancellation));
        await _previewing;
        Refresh();
    }

    private async Task MakePreviewAsync(int preview, CancellationToken cancellation)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _previewCancel = cancel;
        var path = Path.Combine(_workFolder, $"export-{Guid.NewGuid():N}.txt");
        IReadOnlyList<string> ids = ExportRequest?.HistoryIds ?? [_selectedId!];
        var result = await RunCommandAsync(
            EngineCommand.Query(
                "history export",
                [.. ids, $"--output={path}", .. IncludeEnv ? ["--include-env"] : Array.Empty<string>(), $"--lang={_previewLocale}"]),
            cancel.Token);
        var text = result.IsDone && !cancel.IsCancellationRequested ? await ReadAsync(path) : null;
        _previewCancel = null;
        if (preview != _preview || cancel.IsCancellationRequested)
        {
            Delete(path);
            return;
        }

        IsPreviewLoading = false;
        HasPreviewError = text is null;
        if (text is null)
        {
            Delete(path);
            return;
        }

        PreviewPath = path;
        _previewText = text;
        PreviewLines =
        [
            .. text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')
                .Select(line => new LogLine(LogLineKind.Plain, LogLevel.Normal, line)),
        ];
    }

    /// <summary>번역 파일의 문구에 파일 이름으로 쓸 수 없는 글자가 있거나 문구가 비었거나 길어도 저장 창을 열 수 있게 한다.</summary>
    public static string ToFileName(string label, string time)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(label.Select(letter => invalid.Contains(letter) ? '_' : letter)).Trim();
        return $"{(name.Length > MaxNameLength ? name[..MaxNameLength] : name)} {time}".Trim();
    }

    private static async Task<string?> ReadAsync(string path)
    {
        try
        {
            return await File.ReadAllTextAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ClearPreview()
    {
        DeletePreview();
        PreviewLines = [];
        _previewText = null;
        IsPreviewLoading = false;
        HasPreviewError = false;
        SaveState = ExportSaveState.None;
        SavedPath = null;
        _copy++;
        IsCopied = false;
    }

    private void DeletePreview()
    {
        if (PreviewPath is { } path)
        {
            PreviewPath = null;
            Delete(path);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 만들기 전에 멈췄거나 다른 프로그램이 열고 있다. 남아도 다음 작업에 영향이 없다.
        }
    }

    /// <summary>함께 바뀌는 값을 한꺼번에 알린다.</summary>
    private void Refresh()
    {
        Update();
        OnPropertyChanged(string.Empty);
        MainCommand.NotifyCanExecuteChanged();
        OpenExportCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
    }

    /// <summary>지금 언어로 만든 값. 바뀌지 않았으면 같은 것을 두어 화면이 다시 그리지 않게 한다.</summary>
    private void Update()
    {
        var groups = _text.Groups(_records ?? [], _clock.GetLocalNow());
        if (!groups.SequenceEqual(GroupedRecords))
        {
            GroupedRecords = groups;
        }

        if (_entry is null)
        {
            Detail = null;
        }
        else if (Detail is null || _shownEntry != _entry || _shownLocale != Strings.Locale)
        {
            Detail = _text.Detail(_entry);
        }

        (_shownEntry, _shownLocale) = (_entry, Strings.Locale);
        var status = SaveState switch
        {
            ExportSaveState.Saved => new HistorySaveStatus(
                StatusLineKind.Done, Strings.Format("history.export.saved", "path", SavedPath!), SavedPath,
                Strings.Get("history.export.openfolder"), OpenFolderCommand),
            ExportSaveState.Failed => new HistorySaveStatus(
                StatusLineKind.Failed, Strings.Get("history.export.failed").Replace('\n', ' '), null,
                Strings.Get("history.export.openfolder"), OpenFolderCommand),
            _ => null,
        };
        _saveStatus = status == _saveStatus ? _saveStatus : status;

        Secondary = IsExport ? new BottomBarButton(Strings.Get("common.button.prev"), PreviousCommand) : null;
        Primary = (IsExport ? HasPreviewError : IsReadError)
            ? new BottomBarButton(Strings.Get("common.button.retry"), RetryCommand, IsAccent: true)
            : IsExport
                ? new BottomBarButton(Strings.Get("history.export.button"), ExportCommand, IsAccent: true)
                : new BottomBarButton(Strings.Get("common.button.exportlog"), OpenExportCommand, IsAccent: true);
    }
}
