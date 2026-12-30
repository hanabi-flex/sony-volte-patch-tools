using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tools;

/// <summary>펌웨어 폴더의 검사 결과.</summary>
public enum FolderCheckState
{
    None,
    Checking,
    Ok,
    NoSin,
    ReadOnly,
    Unsafe,

    /// <summary>검사를 마치지 못했거나 계획을 만들지 못했다.</summary>
    Failed,
}

/// <summary>수동 업데이트 준비의 폴더와 옵션(<c>V05-01-008</c>).</summary>
public sealed partial class ToolsPageViewModel
{
    private CancellationTokenSource? _planning;
    private (bool KeepData, bool ExcludeModem, bool ExcludeDsp) _savedOptions;

    // 켤 수 있으면 모뎀 정리를 켠다. 사용자가 끄면 다시 켜지 않는다.
    private bool _startsKeepOnly;
    private bool _isSettlingKeepOnly;

    [ObservableProperty]
    public partial string? FirmwareFolder { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderCheckLevel), nameof(FolderCheckText), nameof(CanKeepOnly), nameof(KeepOnlyText))]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand), nameof(BrowseFolderCommand), nameof(DropFolderCommand))]
    public partial FolderCheckState FolderCheck { get; private set; }

    public FileCheckState FolderCheckLevel => FolderCheck switch
    {
        FolderCheckState.None => FileCheckState.None,
        FolderCheckState.Checking => FileCheckState.Checking,
        FolderCheckState.Ok => FileCheckState.Ok,
        _ => FileCheckState.Error,
    };

    public string? FolderCheckText => FolderCheck switch
    {
        FolderCheckState.None => null,
        FolderCheckState.Checking => Strings.Get("common.status.checking"),
        FolderCheckState.Ok => Strings.Format("tools.update.folder.summary", new Dictionary<string, object> { ["count"] = SinCount }),
        FolderCheckState.NoSin => Strings.Get("tools.update.folder.nosin"),
        FolderCheckState.ReadOnly => Strings.Get("tools.update.folder.readonly"),
        FolderCheckState.Unsafe => Strings.Get("tools.update.folder.unsafe"),
        _ => Strings.Get("tools.update.folder.failed"),
    };

    public int SinCount { get; private set; }

    public int ModemCount { get; private set; }

    public int DspCount { get; private set; }

    public bool HasTaDump { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand))]
    public partial bool KeepData { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand))]
    public partial bool ExcludeModem { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand))]
    public partial bool ExcludeDsp { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand))]
    public partial bool PrepareNewflasher { get; set; }

    /// <summary>모뎀 정리. 켜면 다른 삭제 옵션을 비우고, 끄면 켜기 전 선택으로 되돌린다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AreDeleteOptionsEnabled))]
    [NotifyCanExecuteChangedFor(nameof(PrepareUpdateCommand))]
    public partial bool KeepOnly { get; set; }

    public bool CanKeepOnly => FolderCheck == FolderCheckState.Ok && ModemCount > 0 && DspCount > 0 && !HasTaDump;

    /// <summary>켤 수 없는 이유. 폴더 검사 결과가 이유를 알리는 때는 null이다.</summary>
    public string? KeepOnlyReason => FolderCheck != FolderCheckState.Ok || CanKeepOnly
        ? null
        : Strings.Get(ModemCount > 0 && DspCount > 0 ? "tools.update.opt.keeponly.tadump" : "tools.update.opt.keeponly.missing");

    public string KeepOnlyText => KeepOnlyReason ?? Strings.Get("tools.update.opt.keeponly.desc");

    public bool AreDeleteOptionsEnabled => !KeepOnly;

    /// <summary><c>plan</c>을 기다리는 동안 true다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(PrepareUpdateCommand), nameof(BrowseFolderCommand), nameof(DropFolderCommand), nameof(BrowseNewflasherCommand),
        nameof(RetryCommand))]
    public partial bool IsPlanning { get; private set; }

    partial void OnKeepOnlyChanged(bool value)
    {
        if (value)
        {
            _savedOptions = (KeepData, ExcludeModem, ExcludeDsp);
            KeepData = ExcludeModem = ExcludeDsp = false;
        }
        else
        {
            (KeepData, ExcludeModem, ExcludeDsp) = _savedOptions;
            _startsKeepOnly &= _isSettlingKeepOnly;
        }
    }

    private bool CanChooseFolder() =>
        IsIdle && CurrentScreen == ToolsScreen.S008 && FolderCheck != FolderCheckState.Checking && !IsPlanning;

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private async Task BrowseFolderAsync()
    {
        if (await Context.Desktop.PickFolderAsync() is { } folder)
        {
            await ChooseFolderAsync(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private Task DropFolderAsync(string folder) => ChooseFolderAsync(folder);

    private Task ChooseFolderAsync(string folder)
    {
        TurnKeepOnly(false);
        FirmwareFolder = folder;
        return InspectAsync();
    }

    /// <summary>고른 폴더를 검사한다. 사용자가 고른 폴더라 이동하기 전에 묻는 조회다.</summary>
    private Task InspectAsync() => RunWorkAsync(async cancellation =>
    {
        FolderCheck = FolderCheckState.Checking;
        var result = await RunCommandAsync(EngineCommand.Query("firmware inspect-folder", $"--folder={FirmwareFolder}"), cancellation);
        (SinCount, ModemCount, DspCount) = (Number("sinCount"), Number("modemCount"), Number("dspCount"));
        HasTaDump = result.DataFlag("hasTaDump") == true;
        FolderCheck = (result.Exit, result.DataText("check")) switch
        {
            (EngineExit.Cancelled, _) => FolderCheckState.None,
            (EngineExit.Done, "ok") => FolderCheckState.Ok,
            (EngineExit.Done, "nosin") => FolderCheckState.NoSin,
            (EngineExit.Done, "readonly") => FolderCheckState.ReadOnly,
            (EngineExit.Done, "unsafe") => FolderCheckState.Unsafe,
            _ => FolderCheckState.Failed,
        };
        SettleKeepOnly();

        int Number(string name) => result.DataValue(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : 0;
    });

    /// <summary>폴더의 검사 결과에 맞게 모뎀 정리를 켜거나 끈다.</summary>
    private void SettleKeepOnly()
    {
        // 검사를 취소했으면 이 화면에 돌아와 다시 검사한 결과로 정한다.
        if (FolderCheck != FolderCheckState.None)
        {
            TurnKeepOnly(CanKeepOnly && (KeepOnly || _startsKeepOnly));
        }
    }

    /// <summary>사용자가 끈 것과 구별되게 바꾼다.</summary>
    private void TurnKeepOnly(bool value)
    {
        _isSettlingKeepOnly = true;
        KeepOnly = value;
        _isSettlingKeepOnly = false;
    }

    private bool CanPrepareUpdate() =>
        IsIdle
        && CurrentScreen == ToolsScreen.S008
        && FolderCheck == FolderCheckState.Ok
        && !IsPlanning
        && (KeepData || ExcludeModem || ExcludeDsp || PrepareNewflasher || KeepOnly);

    [RelayCommand(CanExecute = nameof(CanPrepareUpdate))]
    private Task PrepareUpdateAsync() => PlanAsync(
        new PrepareOptions(FirmwareFolder!)
        {
            KeepData = KeepData,
            ExcludeModem = ExcludeModem,
            ExcludeDsp = ExcludeDsp,
            Newflasher = PrepareNewflasher,
            KeepOnly = KeepOnly,
        },
        asks: true);

    /// <summary>정리할 목록을 받아 확인하고 실행한다. 확인한 목록과 달라지면 엔진이 지우지 않는다.</summary>
    /// <param name="asks">지우는 파일이 없는 newflasher 다시 시도는 묻지 않는다.</param>
    private async Task PlanAsync(PrepareOptions options, bool asks)
    {
        EngineResult? plan = null;
        IsPlanning = true;
        await RunInBackgroundAsync(async page =>
        {
            using var planning = CancellationTokenSource.CreateLinkedTokenSource(page);
            _planning = planning;
            var result = await Context.Engine.QueryAsync(
                EngineCommand.Query("plan firmware prepare-update", options.ToArguments()), planning.Token);
            plan = planning.IsCancellationRequested ? null : result;
            _planning = null;
        });
        IsPlanning = false;
        if (plan is null || IsLeaving)
        {
            return;
        }

        if (!plan.IsDone || plan.DataText("planHash") is not { } hash)
        {
            if (CurrentScreen != ToolsScreen.S008)
            {
                ShowTool(ToolKind.PrepareUpdate);
            }

            if (plan.Exit == EngineExit.InputError)
            {
                await InspectAsync();
            }
            else
            {
                FolderCheck = FolderCheckState.Failed;
                SettleKeepOnly();
            }

            return;
        }

        if (asks)
        {
            var isConfirmed = await Context.Dialogs.ConfirmRunAsync(options.ToRequest(plan));
            if (!IsIdle || CurrentScreen != ToolsScreen.S008)
            {
                return;
            }

            if (!isConfirmed)
            {
                RunDeclined?.Invoke(this, EventArgs.Empty);
                return;
            }
        }

        await RunAsync(new ToolRun(ToolKind.PrepareUpdate) { Options = options }, hash);
    }
}
