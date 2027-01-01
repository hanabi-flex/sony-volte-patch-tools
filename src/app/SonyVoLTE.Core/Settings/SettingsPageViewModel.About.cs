using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Settings;

/// <summary>정보 분류: 프로그램의 버전과 링크, 새 버전 확인과 설치(V07-01 '정보').</summary>
public sealed partial class SettingsPageViewModel
{
    private UpdatePhase _phase;

    // 마지막 설치가 실패한 이유의 문구. 다시 확인하거나 설치하면 지운다.
    private string? _updateError;
    private bool _isUpdateCancelled;

    private enum UpdatePhase
    {
        None,
        Start,
        Download,
        Prepare,

        /// <summary>준비를 마쳐 앱을 닫는 중이다.</summary>
        Restart,
    }

    /// <summary>업데이트 준비가 끝난 뒤 이동할지 묻는 대화상자의 답을 기다리는 한도.</summary>
    public TimeSpan AnswerLimit { get; init; } = TimeSpan.FromSeconds(30);

    public bool IsAbout => SelectedCategory == SettingsCategory.About;

    public string AppVersionText => Strings.Format("home.app.version", "version", _system.App);

    public Uri? AppRepositoryAddress => Context.Settings.Get("app.repository") is { } repository
        && Uri.TryCreate("https://github.com/" + repository, UriKind.Absolute, out var address) ? address : null;

    /// <summary>새 버전을 내려받거나 준비하고 있다. 취소할 수 있다.</summary>
    public bool IsUpdating => _phase is not (UpdatePhase.None or UpdatePhase.Restart);

    public bool IsDownloadingUpdate => _phase == UpdatePhase.Download;

    /// <summary>내려받은 비율. 0~1.</summary>
    public double UpdateProgress { get; private set; }

    public string UpdateText => UpdateStatus.Text;

    public StatusLineKind UpdateKind => UpdateStatus.Kind;

    public bool HasUpdate => Update.Latest is not null;

    public Uri? ReleaseAddress => HasUpdate ? Update.Address : null;

    /// <summary>업데이트하면 일어나는 일이나 직접 내려받으라는 안내. 새 버전이 없으면 비어 있다.</summary>
    public string UpdateNote => !HasUpdate ? string.Empty
        : Strings.Get(Update.CanInstall ? "settings.about.note" : "settings.about.manual");

    public bool ShowsInstall => _phase == UpdatePhase.None && HasUpdate && Update.CanInstall;

    public bool ShowsCheck => _phase == UpdatePhase.None && !ShowsInstall;

    private AppUpdate Update => Context.Update;

    /// <summary>파일이나 캐시를 바꾸는 중이라 이 페이지의 다른 일을 시작할 수 없다.</summary>
    private bool IsChanging => IsClearing || _phase != UpdatePhase.None;

    private SettingsScreen AboutScreen => _phase != UpdatePhase.None ? SettingsScreen.S007
        : UpdateKind == StatusLineKind.Failed ? SettingsScreen.S008
        : HasUpdate ? SettingsScreen.S006
        : SettingsScreen.S005;

    private (StatusLineKind Kind, string Text) UpdateStatus
    {
        get
        {
            if (_phase != UpdatePhase.None)
            {
                return (StatusLineKind.Running, Strings.Get(IsStopping ? "common.status.stopping" : _phase switch
                {
                    UpdatePhase.Download => "common.profile.updating.download",
                    UpdatePhase.Prepare => "settings.about.preparing",
                    UpdatePhase.Restart => "settings.about.restarting",
                    _ => "common.profile.updating",
                }));
            }

            if (Update.IsChecking)
            {
                return (StatusLineKind.Running, Strings.Get("common.status.checking"));
            }

            if (_updateError is { } error)
            {
                return (StatusLineKind.Failed, Strings.Get(error));
            }

            // 스스로 한 확인이 실패해도 방금 마친 업데이트의 결과를 보인다.
            if (Update.Restart == UpdateRestart.Done && !HasUpdate)
            {
                return (StatusLineKind.Done, Strings.Format("settings.about.done", "version", _system.App));
            }

            if (_isUpdateCancelled)
            {
                return (StatusLineKind.Waiting, Strings.Get("common.profile.status.cancelled"));
            }

            if (Update.Error is { } reason)
            {
                return (StatusLineKind.Failed, Strings.Get(
                    reason == "ratelimit" ? "common.profile.error.ratelimit" : "settings.about.error.check"));
            }

            if (Update.Latest is { } latest)
            {
                return (StatusLineKind.Waiting, Strings.Format(
                    "settings.about.available",
                    new Dictionary<string, object> { ["version"] = latest, ["size"] = Strings.Size(Update.Size) }));
            }

            return (StatusLineKind.Done, Strings.Get("common.profile.status.uptodate"));
        }
    }

    private bool CanCheckUpdate => ShowsCheck && !Update.IsChecking && !IsLeaving;

    private bool CanInstallUpdate => ShowsInstall && !Update.IsChecking && !IsEngineLocked && !IsClearing && !IsCheckingPath && !IsLeaving;

    private bool CanCancelUpdate => IsUpdating && !IsStopping;

    /// <summary>업데이트하고 다시 시작한 결과를 이 페이지에 보인다.</summary>
    private void ShowRestart() => _updateError = Update.Restart switch
    {
        UpdateRestart.Failed => "settings.about.error.apply",
        UpdateRestart.InUse => "settings.about.error.inuse",
        UpdateRestart.Incomplete => "settings.about.error.incomplete",
        _ => null,
    };

    /// <summary>정보를 처음 열면 스스로 확인한다.</summary>
    private void CheckUpdateIfNeeded()
    {
        if (IsAbout && !Update.IsChecked)
        {
            _ = Update.CheckAsync();
        }
    }

    private void OnUpdateChanged(object? sender, EventArgs e) => Refresh();

    [RelayCommand(CanExecute = nameof(CanCheckUpdate))]
    private Task CheckUpdateAsync()
    {
        ForgetUpdateResult();
        return Update.CheckAsync();
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        ForgetUpdateResult();
        SetPhase(UpdatePhase.Start);
        EngineResult? result = null;
        var (isReady, isLate) = (false, false);
        await RunWorkAsync(async cancellation =>
        {
            result = await RunCommandAsync(
                EngineCommand.Run("update install", "--yes", "--restart"), cancellation, received: OnUpdateEvent);
            isReady = result is { IsDone: true } && result.DataValue("isReplacing") is { ValueKind: JsonValueKind.True };
            if (isReady)
            {
                // 이동하거나 닫을지 묻는 중이면 답을 따른다.
                var waiting = Stopwatch.StartNew();
                await WaitForAnswerAsync(cancellation);

                // 복사한 엔진은 60초까지만 기다리므로, 늦게 답했으면 닫아도 다시 열리지 않을 수 있다.
                isLate = !cancellation.IsCancellationRequested && waiting.Elapsed > AnswerLimit;
                if (cancellation.IsCancellationRequested || isLate)
                {
                    await AppUpdate.DiscardAsync(_folder);
                    (isReady, result) = (false, null);
                }
            }
        });
        if (isReady)
        {
            // 이 앱이 끝나면 엔진이 파일을 바꾸고 다시 실행한다.
            SetPhase(UpdatePhase.Restart);
            if (await Context.Desktop.CloseAppAsync())
            {
                return;
            }

            _updateError = await AppUpdate.DiscardAsync(_folder) ? "settings.about.error.inuse" : "settings.about.error.incomplete";
        }
        else if (AppUpdate.IsUnfinished(_folder))
        {
            _updateError = "settings.about.error.incomplete";
        }
        else if (isLate)
        {
            _updateError = "settings.about.error.unknown";
        }
        else if (result is { IsDone: true })
        {
            // 그사이 릴리스를 내렸다.
            SetPhase(UpdatePhase.None);
            await Update.CheckAsync();
            return;
        }
        else if (result is null or { Exit: EngineExit.Cancelled })
        {
            _isUpdateCancelled = true;
        }
        else
        {
            _updateError = result.Reason switch
            {
                "network" or "http" or "timeout" => "settings.about.error.download",
                "ratelimit" => "common.profile.error.ratelimit",
                "integrity" => "settings.about.error.integrity",
                "save-failed" => "settings.about.error.save",
                "locked" => "settings.about.error.locked",
                "update-unsupported" => "settings.about.manual",
                _ => "settings.about.error.unknown",
            };
        }

        SetPhase(UpdatePhase.None);
    }

    [RelayCommand(CanExecute = nameof(CanCancelUpdate))]
    private Task CancelUpdateAsync() => StopAsync(asks: false);

    private void OnUpdateEvent(EngineEvent message)
    {
        switch (message)
        {
            case StepEvent { IsStart: true, Id: "download" }:
                UpdateProgress = 0;
                SetPhase(UpdatePhase.Download);
                break;
            case StepEvent { IsStart: true, Id: "prepare" }:
                SetPhase(UpdatePhase.Prepare);
                break;
            case ProgressEvent { Id: "download", Value: { } value }:
                UpdateProgress = Math.Clamp(value, 0, 1);
                OnPropertyChanged(nameof(UpdateProgress));
                break;
        }
    }

    private void ForgetUpdateResult()
    {
        _updateError = null;
        _isUpdateCancelled = false;
        Update.Restart = null;
    }

    private void SetPhase(UpdatePhase phase)
    {
        _phase = phase;
        Refresh();
    }
}
