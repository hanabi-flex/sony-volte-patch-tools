using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>확인용 화면의 뷰 모델. 값을 화면마다 직접 넣거나 시험용 엔진의 실행을 따라간다.</summary>
public sealed partial class SceneViewModel : ObservableObject, IWizardStep
{
    private EngineRun? _run;
    private AsyncRelayCommand? _stop;

    public event EventHandler? AutoSwitching;

    public string ScreenId { get; init; } = "V03-04-018";

    [ObservableProperty]
    public partial string Title { get; set; } = "EFS 패치";

    [ObservableProperty]
    public partial string Subtitle { get; set; } = "4. EFS 업로드";

    [ObservableProperty]
    public partial int CurrentStep { get; set; } = 3;

    [ObservableProperty]
    public partial IReadOnlyList<WizardStepItem> Steps { get; set; } = MakeSteps(WizardStepState.Done, WizardStepState.Done);

    [ObservableProperty]
    public partial string LineText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial StatusLineKind LineKind { get; set; }

    [ObservableProperty]
    public partial bool ShowMain { get; set; } = true;

    [ObservableProperty]
    public partial BottomBarButton? Tertiary { get; set; }

    [ObservableProperty]
    public partial BottomBarButton? Secondary { get; set; }

    [ObservableProperty]
    public partial BottomBarButton? Primary { get; set; }

    [ObservableProperty]
    public partial string? ConsentText { get; set; }

    [ObservableProperty]
    public partial bool IsConsentChecked { get; set; }

    [ObservableProperty]
    public partial bool MovesConsentToBody { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; set; }

    [ObservableProperty]
    public partial StatusLineKind? StatusKind { get; set; }

    [ObservableProperty]
    public partial object? StatusContent { get; set; }

    [ObservableProperty]
    public partial BottomBarProgress? Progress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanNavigate))]
    public partial EngineTaskKind RunningKind { get; private set; }

    [ObservableProperty]
    public partial bool IsStopping { get; private set; }

    [ObservableProperty]
    public partial StopKind? StopKind { get; set; }

    public bool CanNavigate => RunningKind != EngineTaskKind.Write;

    public ObservableCollection<LogLine> Lines { get; } = [];

    /// <summary>실행한 버튼 수. 막은 입력과 반복 입력이 명령을 부르지 않았는지 센다.</summary>
    [ObservableProperty]
    public partial int Presses { get; private set; }

    public static IReadOnlyList<WizardStepItem> MakeSteps(params WizardStepState[] states)
    {
        string[] names = ["unlock", "root", "efs", "unroot", "lock"];
        return [.. names.Select((name, index) => new WizardStepItem(
            index + 1, "common.wizard.step." + name, index < states.Length ? states[index] : WizardStepState.Todo))];
    }

    public ICommand Press(bool canExecute = true) => new RelayCommand(() => Presses++, () => canExecute);

    public async Task CancelRunningAsync()
    {
        if (_run is { } run)
        {
            run.Cancel();
            await run.Completion;
        }
    }

    /// <summary>시험용 엔진의 작업을 실행하고 이벤트를 화면에 옮긴다.</summary>
    public async Task RunAsync(string ending)
    {
        Lines.Clear();
        IsStopping = false;
        RunningKind = EngineTaskKind.Read;
        StopKind = Core.Controls.StopKind.Task;
        LineKind = StatusLineKind.Running;
        LineText = "진단 포트를 개방하는 중...\nUSB 연결음이 들리고 진단 포트가 인식되면 자동으로 업로드를 시작합니다.";
        StatusText = null;
        Secondary = null;
        _stop = new AsyncRelayCommand(StopAsync, () => !IsStopping);
        Primary = new BottomBarButton("중지", _stop);

        var run = App.Current.Engine.Start(EngineCommand.Run("dev run", "--ending=" + ending) with
        {
            History = new HistoryArguments("efs", "wizard"),
        });
        _run = run;
        await foreach (var message in run.Events)
        {
            switch (message)
            {
                case StepEvent { IsStart: true } step:
                    RunningKind = step.Kind;
                    break;
                case LogEvent log:
                    Lines.Add(log.Line);
                    break;
            }
        }

        var result = await run.Completion;
        _run = null;

        // 엔진 이벤트로 화면이 바뀌므로 바뀐 버튼을 잠깐 막는다.
        AutoSwitching?.Invoke(this, EventArgs.Empty);
        RunningKind = EngineTaskKind.None;
        IsStopping = false;
        StopKind = null;
        StatusText = null;
        LineKind = result.IsDone ? StatusLineKind.Done : result.Exit == EngineExit.Cancelled ? StatusLineKind.Warning : StatusLineKind.Failed;
        LineText = $"결과: {result.Exit}, 이유 {result.Reason ?? "없음"}, 항목 {string.Join(" ", result.Items.Select(item => item.Status))}";
        Secondary = new BottomBarButton("이전", Press());
        Primary = new BottomBarButton(result.IsDone ? "다음" : "다시 시도", new AsyncRelayCommand(() => RunAsync(ending)), IsAccent: true);
    }

    private async Task StopAsync()
    {
        if (RunningKind == EngineTaskKind.Write && !await App.Current.Dialogs.ConfirmStopAsync(this))
        {
            return;
        }

        IsStopping = true;
        StatusText = App.Current.Strings.Get("common.status.stopping");
        _stop?.NotifyCanExecuteChanged();
        _run?.Cancel();
    }
}
