using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>VoLTE 패치의 틀. 단계 목록과 이동을 맡고 작업은 열린 단계가 한다(V03-01).</summary>
public sealed partial class WizardPageViewModel : ObservableObject, IPageTask, IWizardHost
{
    private readonly WizardContext _context;
    private readonly Func<int, WizardStepViewModel> _createStep;
    private bool _isLeaving;

    /// <param name="createStep">단계의 뷰 모델을 만든다. 0은 결과 화면이다.</param>
    public WizardPageViewModel(WizardContext context, Func<int, WizardStepViewModel> createStep)
    {
        _context = context;
        _createStep = createStep;
        Steps = context.Session.StepItems();
        context.Session.ResultsChanged += OnResultsChanged;
    }

    /// <summary>열린 단계. 바뀌면 페이지가 <c>StepFrame</c>에 그 단계의 페이지를 연다.</summary>
    [ObservableProperty]
    public partial WizardStepViewModel? Current { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<WizardStepItem> Steps { get; private set; }

    /// <summary>1부터 센 현재 단계. 결과 화면은 0이다.</summary>
    public int CurrentStep => Current?.Number ?? 0;

    public EngineTaskKind RunningKind => Current?.RunningKind ?? EngineTaskKind.None;

    public bool IsStopping => Current?.IsStopping ?? false;

    public StopKind? StopKind => Current?.StopKind;

    public bool CanNavigateSteps => RunningKind != EngineTaskKind.Write && !_isLeaving;

    /// <summary>페이지에 들어왔다. 돌아올 위치가 없으면 끝나지 않은 첫 단계를 연다.</summary>
    public void Enter(WizardReturnTarget? target)
    {
        var session = _context.Session;
        if (target is not null && session.PausedStep is { } paused && paused.ScreenId == target.ScreenId)
        {
            session.PausedStep = null;
            Show(paused);
            paused.Resume();
            return;
        }

        Show(_createStep(target?.Step ?? session.FirstUnfinishedStep ?? 0));
    }

    /// <summary>페이지를 떠났다.</summary>
    public void Close()
    {
        _context.Session.ResultsChanged -= OnResultsChanged;
        if (Current is not null)
        {
            Current.PropertyChanged -= OnStepChanged;

            // 필수 프로그램 설치에 다녀오면 이 단계를 다시 연다.
            if (Current != _context.Session.PausedStep)
            {
                Current.Close();
            }
        }
    }

    public async Task CancelRunningAsync()
    {
        _context.Session.CancelDependencyCheck();
        if (Current is { } current)
        {
            await current.CancelRunningAsync();
        }
    }

    public void HoldWrite(bool isHeld) => Current?.HoldWrite(isHeld);

    public void SetClosing(bool isClosing)
    {
        if (Current is { } current)
        {
            current.IsLeaving = isClosing;
        }

        SetLeaving(isClosing);
    }

    public Task CloseHistoryAsync() => Current?.CloseHistoryAsync() ?? Task.CompletedTask;

    public async Task OpenStepAsync(int step)
    {
        // 단계가 스스로 부르면 여기서 막고, 메인이나 단계 목록에서 오면 이미 막혀 있다.
        var wasLeaving = _isLeaving;
        SetLeaving(true);
        try
        {
            await LeaveStepAsync();
            Show(_createStep(step));
        }
        finally
        {
            SetLeaving(wasLeaving);
        }
    }

    public Task OpenResultAsync() => OpenStepAsync(0);

    public async Task OpenToolsAsync(ToolsTarget target)
    {
        SetLeaving(true);
        try
        {
            await CancelRunningAsync();
            await LeaveStepAsync();
            _context.Navigator.Open(AppPage.Tools, target);
        }
        finally
        {
            SetLeaving(false);
        }
    }

    // 이동을 묻는 동안 버튼이 비활성이면 대화상자를 닫은 뒤 포커스가 돌아오지 못한다.
    [RelayCommand(CanExecute = nameof(CanNavigateSteps), AllowConcurrentExecutions = true)]
    private Task MainAsync() => LeaveAsync(LeaveTarget.Home, null, async () =>
    {
        await LeaveStepAsync();
        _context.Navigator.Open(AppPage.Home);
    });

    /// <summary>현재 단계를 눌러도 처음부터 다시 시작한다.</summary>
    [RelayCommand(CanExecute = nameof(CanNavigateSteps), AllowConcurrentExecutions = true)]
    private Task GoToStepAsync(int step) =>
        LeaveAsync(LeaveTarget.Step, WizardSession.StepNameKey(step), () => OpenStepAsync(step));

    private async Task LeaveAsync(LeaveTarget target, string? stepKey, Func<Task> leave)
    {
        if (_isLeaving || !await _context.Dialogs.ConfirmLeaveAsync(this, target, stepKey) || _isLeaving)
        {
            return;
        }

        SetLeaving(true);
        try
        {
            if (Current is { } current)
            {
                current.IsLeaving = true;
            }

            await CancelRunningAsync();
            if (RunningKind == EngineTaskKind.Write)
            {
                // 취소하는 사이에 기록이 시작됐다. 그 화면에 남아 지금 명령이 끝나기를 기다린다.
                Current?.IsLeaving = false;
                return;
            }

            await leave();
        }
        finally
        {
            SetLeaving(false);
        }
    }

    private void SetLeaving(bool value)
    {
        _isLeaving = value;
        NotifyNavigation();
    }

    private async Task LeaveStepAsync()
    {
        _context.Session.CancelDependencyCheck();
        if (Current is { } current)
        {
            await current.LeaveAsync();
        }
    }

    private void Show(WizardStepViewModel step)
    {
        if (Current is not null)
        {
            Current.PropertyChanged -= OnStepChanged;
        }

        step.Host = this;
        step.PropertyChanged += OnStepChanged;
        if (step.Number > 0)
        {
            _context.Session.StartDependencyCheck(step.Number);
        }

        Current = step;
        OnPropertyChanged(nameof(CurrentStep));
        NotifyTask();
    }

    private void OnResultsChanged() => Steps = _context.Session.StepItems();

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(RunningKind) or nameof(IsStopping) or nameof(StopKind))
        {
            NotifyTask();
        }
    }

    private void NotifyTask()
    {
        OnPropertyChanged(nameof(RunningKind));
        OnPropertyChanged(nameof(IsStopping));
        OnPropertyChanged(nameof(StopKind));
        NotifyNavigation();
    }

    private void NotifyNavigation()
    {
        OnPropertyChanged(nameof(CanNavigateSteps));
        MainCommand.NotifyCanExecuteChanged();
        GoToStepCommand.NotifyCanExecuteChanged();
    }
}
