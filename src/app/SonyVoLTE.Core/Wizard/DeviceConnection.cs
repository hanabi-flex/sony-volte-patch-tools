using CommunityToolkit.Mvvm.ComponentModel;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>
/// 다섯 단계가 함께 쓰는 기기 연결 확인(STYLE_GUIDE '기기 연결 확인'). 대상 기기를 정하고 상태 카드의 내용을 만든다.
/// 기기를 찾은 뒤의 확인은 단계마다 다르므로 단계가 이어서 하고 <see cref="Succeed"/>나 <see cref="Fail"/>로 끝낸다.
/// </summary>
public sealed class DeviceConnection : ObservableObject
{
    private readonly WizardContext _context;
    private readonly string _task;
    private readonly DeviceModes _allowed;
    private readonly Func<EngineCommand, CancellationToken, Action<EngineEvent>?, Task<EngineResult>> _run;
    private Message? _title;
    private Message? _body;
    private Message? _caution;
    private string? _otherModeSerial;
    private bool _isAskingAdmin;

    /// <param name="task">작업 기록의 이름. <c>common.task.</c> 뒤의 이름이다.</param>
    /// <param name="allowed">연결 확인이 받는 모드.</param>
    /// <param name="run">단계의 <c>RunCommandAsync</c>. 작업 종류와 취소를 단계가 맡는다.</param>
    public DeviceConnection(
        WizardContext context,
        string task,
        DeviceModes allowed,
        Func<EngineCommand, CancellationToken, Action<EngineEvent>?, Task<EngineResult>> run)
    {
        _context = context;
        _task = task;
        _allowed = allowed;
        _run = run;
    }

    public DeviceConnectState State { get; private set; }

    public string StatusTitle => Text(_title);

    public string StatusBody => _isAskingAdmin ? _context.Strings.Get(DriverConsent.TextKey) : Text(_body);

    public string? StatusCaution => _caution is null ? null : Text(_caution);

    /// <summary>카드의 제목. 실패한 작업 기록에 남긴다.</summary>
    public Message? Title => _title;

    /// <summary>
    /// 기기 선택 대화상자를 취소해 실패했다. 연결 확인이 실행의 앞부분인 단계(루팅)는 실패 화면 대신 시작한 화면으로 돌아간다.
    /// </summary>
    public bool IsSelectionCancelled { get; private set; }

    /// <summary>확인 전으로 되돌린다.</summary>
    public void Clear() => Show(DeviceConnectState.None, null, null);

    public void Start() =>
        Show(DeviceConnectState.Checking, new Message("common.device.checking.title"), new Message("common.device.checking.body"));

    /// <param name="caution">본문 아래에 주의 색으로 더하는 문구.</param>
    public void Succeed(string bodyKey, Message? caution = null) => Succeed(new Message(bodyKey), caution);

    public void Succeed(Message body, Message? caution = null) =>
        Show(DeviceConnectState.Ok, new Message("common.device.ok.title"), body, caution);

    /// <summary>확인을 마쳤지만 이어서 할 일을 사용자에게 먼저 묻는다. 제목만 보인다.</summary>
    public void Succeed() => Show(DeviceConnectState.Ok, new Message("common.device.ok.title"), null);

    public void Fail(string bodyKey) =>
        Show(DeviceConnectState.Failed, new Message("common.device.failed.title"), new Message(bodyKey));

    /// <summary>기기를 찾아 이 단계의 대상으로 고정한다. 앞서 고정한 기기가 있으면 그 기기만 받는다.</summary>
    /// <returns>대상 기기. 실패했거나 취소했으면 <see cref="State"/>를 바꾸고 null.</returns>
    public Task<DeviceInfo?> FindAsync(CancellationToken cancellation) => FindAsync(_context.Session.TargetSerial, cancellation);

    /// <summary>
    /// 재부팅 명령을 보낸 직후의 연결 확인. 끊기기 직전의 연결을 확인됨으로 보지 않게 분리된 뒤 다시 연결되기를 기다린다.
    /// </summary>
    public Task<DeviceInfo?> FindReconnectedAsync(CancellationToken cancellation) =>
        FindAsync(_context.Session.TargetSerial, cancellation, isReconnecting: true);

    /// <summary>다른 모드로 연결된 기기를 Android로 재부팅하고 다시 연결되면 <see cref="FindAsync(CancellationToken)"/>을 이어서 한다.</summary>
    public async Task<DeviceInfo?> RebootAndFindAsync(CancellationToken cancellation)
    {
        var serial = _otherModeSerial!;
        var history = _context.Session.History(_task);
        var result = await _run(
            EngineCommand.Run("device reboot", $"--serial={serial}", "--to=system", "--wait=180", "--yes") with
            {
                Kind = EngineTaskKind.Write,

                // 이 재부팅만으로는 작업 기록을 만들지 않는다(V06-01 '기록 단위와 저장 항목').
                History = _context.Session.OpenHistoryId is null ? history with { History = "none" } : history,
            },
            cancellation,
            ShowConsent);
        if (IsCancelled(result, cancellation))
        {
            return null;
        }

        var hasRebooted = result.Exit is EngineExit.Done or EngineExit.Partial
            || result.HasDone("common.step.reboot.system");
        if (!hasRebooted)
        {
            Fail(result.Reason switch
            {
                "uac" => "common.device.reboot.uac.body",
                "driver-failed" or "driver-missing" or "locked" => RunFailure.BodyKey(result.Reason)!,
                _ => "common.device.reboot.failed.body",
            });
            return null;
        }

        if (!result.IsDone)
        {
            FailSearch(result.Reason, isKnown: true);
            return null;
        }

        return await FindAsync(serial, cancellation);
    }

    private static DeviceInfo? DeviceOf(EngineResult result) => DeviceInfo.FromJson(result.DataValue("device"));

    /// <param name="serial">찾을 기기. 정하지 않았으면 null이다.</param>
    /// <param name="isSelected">앞에서 확인한 기기가 아니라 이번에 목록에서 고른 기기다.</param>
    private async Task<DeviceInfo?> FindAsync(
        string? serial, CancellationToken cancellation, bool isReconnecting = false, bool isSelected = false)
    {
        List<string> arguments =
        [
            $"--mode={(_allowed.HasFlag(DeviceModes.Fastboot) ? "adb,fastbootd" : "adb")}", "--fail-on-other-mode", "--timeout=60",
        ];
        if (serial is not null)
        {
            arguments.Add($"--serial={serial}");
            if (isReconnecting)
            {
                arguments.Add("--reconnect");
            }
        }

        var result = await _run(EngineCommand.Run("devices wait", [.. arguments]), cancellation, null);
        if (IsCancelled(result, cancellation))
        {
            return null;
        }

        var device = DeviceOf(result);
        switch (result.Reason)
        {
            case null when result.IsDone && device is not null:
                _context.Session.UseDevice(device);
                return device;
            case "device-multiple" when serial is null:
                serial = await _context.Dialogs.SelectDeviceAsync(_allowed, DeviceInfo.ListFromJson(result.Data));
                if (IsCancelled(null, cancellation))
                {
                    return null;
                }

                if (serial is null)
                {
                    Fail("common.device.select.cancelled.body");
                    IsSelectionCancelled = true;
                    return null;
                }

                // 고르는 동안 빠졌거나 모드가 바뀌었을 수 있다. 같은 기기인지 다시 확인하고 기기 정보를 받는다.
                return await FindAsync(serial, cancellation, isSelected: true);
            case "device-other-serial":
                Fail("common.device.changed.body");
                return null;

            // 다른 모드의 기기가 여러 대이면 어느 것을 재부팅할지 알 수 없다.
            case "device-other-mode" when device is not null:
                ShowOtherMode(device);
                return null;
            default:
                FailSearch(result.Reason, isKnown: serial is not null && !isSelected);
                return null;
        }
    }

    /// <summary>기다린 시간이 지난 것은 <c>common.run.timeout.body</c>가 아니다. 그 문구는 기기에 쓰던 명령에만 맞는다.</summary>
    private void FailSearch(string? reason, bool isKnown) => Fail(
        reason is "tool-missing" or EngineResult.EngineExitReason ? RunFailure.BodyKey(reason)!
        : isKnown ? RunFailure.DeviceBodyKey(reason)
        : "common.device.failed.body");

    private bool IsCancelled(EngineResult? result, CancellationToken cancellation)
    {
        if (result?.Exit != EngineExit.Cancelled && !cancellation.IsCancellationRequested)
        {
            return false;
        }

        Clear();
        return true;
    }

    private void ShowOtherMode(DeviceInfo device)
    {
        Show(
            DeviceConnectState.OtherMode,
            new Message("common.device.othermode.title"),
            new Message(
                "common.device.othermode.body",
                new Dictionary<string, object> { ["mode"] = DeviceModeNames.Display(device.Mode) }),
            _context.Session.UnfinishedFlashSerials.Contains(device.Serial)
                ? new Message("common.device.flashincomplete.body")
                : null);
        _otherModeSerial = device.Serial;
    }

    private void ShowConsent(EngineEvent message)
    {
        if (_isAskingAdmin != DriverConsent.IsAsked(message))
        {
            _isAskingAdmin = !_isAskingAdmin;
            OnPropertyChanged(nameof(StatusBody));
        }
    }

    private void Show(DeviceConnectState state, Message? title, Message? body, Message? caution = null)
    {
        (State, _title, _body, _caution) = (state, title, body, caution);
        IsSelectionCancelled = false;
        OnPropertyChanged(string.Empty);
    }

    private string Text(Message? message) => message is null ? string.Empty : _context.Strings.Format(message);
}
