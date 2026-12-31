using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Dependencies;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>기기 연결 확인(4, 6단계), 파일 복사와 Magisk 설치(5단계), 재부팅과 플래싱(7단계).</summary>
public sealed partial class RootStepPageViewModel
{
    private const string MagiskId = "magisk";
    private const string RebootStepKey = "common.step.reboot.system";
    private const string RebootKey = "root.reboot.body";
    private const string DoneKey = "root.done.body";
    private const string FailedKey = "root.failed.body";

    private DependencyInfo? _magisk;

    // 6단계에서 돌아왔을 때 다시 보일 5단계의 끝 문구.
    private Message? _transferDone;
    private bool _isTransferUnsaved;

    // 이번 단계 실행에서 슬롯을 하나라도 기록했다.
    private bool _hasWrittenSlot;

    // 기록했는지 알 수 없는 슬롯도 센다.
    private bool _hasChangedSlot;
    private bool _isPartlyFlashed;
    private bool _isRebootUnsaved;
    private bool _isFlashIncomplete;
    private Message? _rebootNote;

    /// <summary>문구에 쓰는 앱 이름. 설치할 파일의 버전을 읽었으면 붙인다.</summary>
    public string MagiskName => _magisk?.Version is { } version ? $"Magisk {version}" : "Magisk";

    /// <summary><c>V03-03-022</c>에서 자동으로 재부팅하지 못했다는 안내. 없으면 비어 있다.</summary>
    public string RebootNoteText =>
        _rebootNote is null || CurrentScreen != RootScreen.S022 ? string.Empty : Strings.Format(_rebootNote);

    private string TargetText => Strings.Format("root.patched.connect.ok.target", new Dictionary<string, object>
    {
        ["device"] = $"{Device?.ModelName ?? Device?.ModelCode ?? Strings.Get("common.device.model.unknown")} ({Device?.MaskedSerial})",
        ["partition"] = Partition,
        ["file"] = FileName(PatchedPath),
    });

    private IEnumerable<Message> TransferTexts =>
    [
        TransferText("root.transfer.pushing.body"),
        TransferText("root.transfer.pushed.body"),
        TransferText("root.transfer.installing.body"),
        TransferText("root.transfer.done.body"),
        TransferText("root.transfer.done.body.skipped"),
        Text("root.transfer.failed.connect"),
        Text("root.transfer.failed.downgrade"),
        Text("root.transfer.failed.install"),
        Text("root.transfer.failed.missing"),
    ];

    private IEnumerable<Message> FlashTexts =>
    [
        Text(RebootKey),
        Text("common.flash.status.wait"),
        FlashingText,
        Text(DoneKey),
        Text(FailedKey),
        .. DriverConsent.RunTextKeys.Select(key => Text(key)),
        Text("common.flash.failed.body", ("partition", Partition)),
        Text("common.flash.partial.body", ("partition", Partition)),
        Text("root.failed.body.wait"),
        Text("root.failed.body.reboot"),
        Text("root.failed.body.stopped.partial", ("partition", Partition + "_a")),
    ];

    private Message FlashingText => Text("root.flash.status.flashing", ("file", FileName(PatchedPath)), ("partition", Partition));

    private Message TransferText(string key) => Text(key, ("file", FileName(ConvertedImage?.Path)), ("name", MagiskName));

    private StatusCardState ConnectionCard(StatusCardKind kind) =>
        new(kind, Connection.StatusTitle, Connection.StatusBody, Connection.StatusCaution);

    private void ShowConnectStart()
    {
        Connection.Clear();
        Show(RootScreen.S009);
    }

    private void ShowPatchedStart()
    {
        // 연결이 바뀌면 페이지가 지금 화면의 카드를 다시 읽는다. 카드가 없는 화면으로 먼저 옮긴다.
        Show(RootScreen.S016);
        Connection.Clear();
    }

    /// <summary>기기를 찾는다. 고른 파일의 화면에서 부르면 6단계(<c>V03-03-017</c>), 아니면 4단계(<c>V03-03-010</c>)다.</summary>
    private Task ConnectAsync(Func<CancellationToken, Task<DeviceInfo?>> find)
    {
        var isPatched = CurrentScreen is RootScreen.S016 or RootScreen.S019 or RootScreen.S028 or RootScreen.S029;
        Show(isPatched ? RootScreen.S017 : RootScreen.S010);
        return isPatched
            ? ConnectAsync(Connection, find, CheckDeviceAsync, ShowPatchedStart, ShowConnectResult)
            : ConnectAsync(Connection, find, CheckDeviceAsync, ShowConnectStart, ShowConnectResult);
    }

    /// <summary>찾은 기기를 이번 실행의 기기로 두고 변환한 이미지에도 적는다.</summary>
    private void KeepDevice(DeviceInfo device)
    {
        Device = device;
        if (device.Build is { } build)
        {
            Session.RootedBuild = (device.Serial, build);
        }

        if (ConvertedImage is { } image)
        {
            ConvertedImage = image with { Serial = device.Serial };
            Session.ConvertedImage = ConvertedImage;
        }
    }

    private Task CheckDeviceAsync(DeviceInfo device, CancellationToken cancellation)
    {
        KeepDevice(device);
        var mismatch = device.ExpectedPartition is { } expected && expected != Partition
            ? Text("common.partition.mismatch.body", ("partition", expected))
            : null;
        if (CurrentScreen == RootScreen.S010)
        {
            Connection.Succeed("root.connect.ok.body", mismatch);
        }
        else
        {
            // 4단계를 거쳤으면 그때 알렸다.
            Connection.Succeed("root.patched.connect.ok.body", SkippedConvert ? mismatch : null);
        }

        return Task.CompletedTask;
    }

    private void ShowConnectResult()
    {
        var isPatched = CurrentScreen == RootScreen.S017;
        if (Connection.State == DeviceConnectState.Ok)
        {
            Show(isPatched ? RootScreen.S018 : RootScreen.S011);
        }
        else if (!Connection.IsSelectionCancelled)
        {
            ShowConnectFailure(isPatched);
        }
        else if (isPatched)
        {
            ShowPatchedStart();
        }
        else
        {
            ShowConnectStart();
        }
    }

    private void ShowConnectFailure(bool isPatched)
    {
        // 앞서 플래싱하다 실패했으면 그 이유를 기록에 남긴다.
        _failure = HasWritten ? _failure : Connection.Title;
        Show(isPatched ? RootScreen.S019 : RootScreen.S012);
    }

    private bool CanRebootToAndroid() =>
        !IsLeaving
        && RunningKind == EngineTaskKind.None
        && Connection.State == DeviceConnectState.OtherMode
        && (CurrentScreen == RootScreen.S012 || (CurrentScreen == RootScreen.S019 && IsPatchedReady));

    [RelayCommand(CanExecute = nameof(CanRebootToAndroid))]
    private Task RebootToAndroidAsync() => ConnectAsync(Connection.RebootAndFindAsync);

    private bool CanCancelConnect() =>
        !IsLeaving && !IsStopping && RunningKind == EngineTaskKind.Read && CurrentScreen is RootScreen.S010 or RootScreen.S017;

    [RelayCommand(CanExecute = nameof(CanCancelConnect))]
    private Task CancelConnectAsync() => CancelRunningAsync();

    private EngineCommand WriteCommand(string name, params string[] arguments) =>
        EngineCommand.Run(name, [$"--serial={Session.TargetSerial}", .. arguments, "--yes"]) with
        {
            Kind = EngineTaskKind.Write,
            History = Session.History(_task),
        };

    /// <summary>변환한 이미지를 기기에 복사하고 Magisk를 설치할지 묻는다(<c>V03-03-013</c>, <c>V03-03-014</c>).</summary>
    private async Task TransferAsync()
    {
        if (ConvertedImage is not { } image || Session.TargetSerial is null)
        {
            ShowConnectStart();
            return;
        }

        var isPushed = false;
        _transferLog.Clear();
        _isTransferUnsaved = false;
        Show(RootScreen.S013, TransferText("root.transfer.pushing.body"));
        await RunWorkAsync(async cancellation =>
        {
            var result = await RunCommandAsync(
                WriteCommand("files push", $"--file={image.Path}", "--to=/sdcard"), cancellation, received: AddLog);
            _isTransferUnsaved = result.HasWarning("history-unsaved");
            if (!result.IsDone)
            {
                AnnounceAutoSwitch();
                ShowTransferFailure(result.Reason == "file-missing"
                    ? "common.file.missing"
                    : RunFailure.BodyKey(result.Reason) ?? "root.transfer.failed.connect");
                return;
            }

            await ReadMagiskAsync();
            isPushed = true;
        });

        if (!isPushed)
        {
            return;
        }

        SetRunMessage(TransferText("root.transfer.pushed.body"));
        AnnounceAutoSwitch();
        if (await Context.Dialogs.ConfirmMagiskInstallAsync(MagiskName))
        {
            await InstallMagiskAsync();
        }
        else
        {
            _transferDone = TransferText("root.transfer.done.body.skipped");
            ShowTransferDone();
        }
    }

    /// <summary>설치할 APK의 위치와 버전을 읽는다. 단계에 들어올 때의 점검이 실패했으면 다시 본다.</summary>
    private async Task ReadMagiskAsync()
    {
        IReadOnlyList<DependencyInfo> items = Session.DependencyCheck is { } check ? await check : [];
        if (items.Count == 0)
        {
            var result = await RunCommandAsync(
                EngineCommand.Query("dependencies check", $"--for={_task}"), CancellationToken.None);
            items = [.. result.Items.Select(DependencyInfo.FromItem)];
        }

        _magisk = items.FirstOrDefault(item => item.Id == MagiskId);
    }

    private async Task InstallMagiskAsync()
    {
        if (_magisk?.Path is not { } path)
        {
            ShowTransferFailure("root.transfer.failed.missing");
            return;
        }

        SetRunMessage(TransferText("root.transfer.installing.body"));
        await RunWorkAsync(async cancellation =>
        {
            var result = await RunCommandAsync(WriteCommand("apk install", $"--file={path}"), cancellation, received: AddLog);
            _isTransferUnsaved |= result.HasWarning("history-unsaved");
            AnnounceAutoSwitch();
            if (result.IsDone)
            {
                _transferDone = TransferText("root.transfer.done.body");
                ShowTransferDone();
            }
            else
            {
                ShowTransferFailure(InstallFailureKey(result));
            }
        });
    }

    private static string InstallFailureKey(EngineResult result) => result.Reason switch
    {
        "tool-missing" => "root.transfer.failed.missing",
        _ when RunFailure.BodyKey(result.Reason) is { } key => key,
        _ when result.Items.Any(item => item.Args.Values.Any(value => value is "INSTALL_FAILED_VERSION_DOWNGRADE")) =>
            "root.transfer.failed.downgrade",
        _ => "root.transfer.failed.install",
    };

    private void ShowTransferDone()
    {
        SetHistoryUnsaved(_isTransferUnsaved);
        Show(RootScreen.S015, _transferDone);
    }

    private void ShowTransferFailure(string key)
    {
        _failure = Text(key);
        SetHistoryUnsaved(_isTransferUnsaved);
        Show(RootScreen.S025, _failure);
    }

    /// <summary>Fastboot 모드로 재부팅한다. 기기 화면은 사용자가 확인한다(<c>V03-03-020</c>).</summary>
    private async Task RebootToFastbootAsync()
    {
        if (Session.TargetSerial is null)
        {
            ShowPatchedStart();
            return;
        }

        _flashLog.Clear();
        _isFlashIncomplete = false;
        _isRebootUnsaved = false;
        Show(RootScreen.S020, Text(RebootKey));
        await RunWorkAsync(async cancellation =>
        {
            var result = await RunCommandAsync(WriteCommand("device reboot", "--to=fastboot"), cancellation, received: AddLog);
            _isRebootUnsaved = result.HasWarning("history-unsaved");
            AnnounceAutoSwitch();
            if (result.IsDone)
            {
                return;
            }

            if (result.Reason == "device-other-serial")
            {
                ShowOtherDevice();
                return;
            }

            SetHistoryUnsaved(_isRebootUnsaved);
            ShowFlashFailure(RootFailure.Reboot, Text(RunFailure.BodyKey(result.Reason) ?? "root.failed.body.reboot"));
        });
    }

    /// <summary>두 슬롯을 기록하고 재부팅한다(<c>V03-03-021</c>).</summary>
    private async Task FlashAsync()
    {
        if (Session.TargetSerial is not { } serial || !IsPatchedReady)
        {
            ShowPatchedStart();
            return;
        }

        var needsReconnect = false;
        _isFlashIncomplete = false;
        Show(RootScreen.S021, Text("common.flash.status.wait"));
        await RunWorkAsync(async cancellation =>
        {
            var command = WriteCommand(
                "run flash",
                $"--partition={Partition}",
                "--slots=a,b",
                $"--file={PatchedPath}",
                $"--expect-sha256={PatchedSha256}",
                "--reboot-after") with { Kind = EngineTaskKind.Read };
            var result = await RunCommandAsync(command, cancellation, received: FollowFlash);
            SetHistoryUnsaved(_isRebootUnsaved || result.HasWarning("history-unsaved"));
            AnnounceAutoSwitch();
            needsReconnect = ShowFlashResult(serial, result) && !cancellation.IsCancellationRequested;
        });

        if (needsReconnect)
        {
            await ConnectAsync(Connection.FindAsync);
        }
    }

    private void FollowFlash(EngineEvent message)
    {
        FollowWrite(message, FlashSlots.StepKey);
        if (message is StepEvent { IsStart: true } step)
        {
            SetRunMessage(step.NameKey switch
            {
                FlashSlots.StepKey => FlashingText,
                RebootStepKey => Text("common.flash.status.rebooting"),
                _ => Text("common.flash.status.wait"),
            });
        }
    }

    /// <summary><c>run flash</c>의 결과로 갈 화면을 정한다(<c>V03-03-021</c>의 표).</summary>
    /// <returns>기기의 모드가 바뀌어 연결 확인부터 다시 해야 하면 true.</returns>
    private bool ShowFlashResult(string serial, EngineResult result)
    {
        var slots = FlashSlots.Read(result);
        Session.TrackFlash(serial, slots);
        _hasWrittenSlot |= slots.Written is not null;
        _hasChangedSlot |= slots.HasWritten;
        if (result.IsDone || slots.IsComplete)
        {
            ShowRooted(result);
            return false;
        }

        switch (result)
        {
            case { Exit: EngineExit.Cancelled } when slots.Written is { } written:
                ShowFlashFailure(
                    RootFailure.Flash,
                    Text("root.failed.body.stopped.partial", ("partition", written.Partition)),
                    slots.IsPartial);
                break;
            case { Exit: EngineExit.Cancelled }:
                Show(RootScreen.S020, Text(RebootKey));
                break;
            case { Reason: "device-other-serial" }:
            case { Reason: "recheck" } when result.DataText("mismatch") == "serial":
                ShowOtherDevice();
                break;
            case { Reason: "recheck" } when result.DataText("mismatch") == "mode":
                ShowPatchedStart();
                return true;
            case { Reason: "recheck" } when result.DataText("mismatch") == "file":
                ClearPatched();
                ShowPatchedStart();
                SetPatchedCheck(FileCheckState.Error, Text("root.patched.changed.file"));
                break;
            default:
                // 기록을 시작한 뒤 결과를 알 수 없게 끝났으면 재부팅하지 말라고 알린다.
                _isFlashIncomplete = slots.HasWritten
                    && result.Reason is "timeout" or "device-lost" or EngineResult.EngineExitReason;
                ShowFlashFailure(RootFailure.Flash, result.Reason switch
                {
                    "device-not-found" => Text("root.failed.body.wait"),
                    "partition-check" => Text("common.flash.error.partition", ("partition", Partition)),
                    _ when RunFailure.BodyKey(result.Reason) is { } key => Text(key),
                    _ when slots.Written is not null => Text("common.flash.partial.body", ("partition", Partition)),
                    _ when slots.HasFailed => Text("common.flash.failed.body", ("partition", Partition)),
                    _ => Text(FailedKey),
                }, slots.IsPartial);
                break;
        }

        return false;
    }

    private void ShowOtherDevice()
    {
        Connection.Fail("common.device.changed.body");
        ShowConnectFailure(isPatched: true);
    }

    private void ShowFlashFailure(RootFailure failure, Message message, bool isPartial = false)
    {
        LastFailure = failure;
        _isPartlyFlashed = isPartial;
        _failure = message;
        Show(RootScreen.S023, message);
    }

    private void ShowRooted(EngineResult result)
    {
        _rebootNote = result switch
        {
            { Exit: EngineExit.Cancelled } => Text("root.done.rebootstopped"),
            { IsDone: false } when !result.HasDone(RebootStepKey) => Text("root.done.rebootfailed"),
            _ => null,
        };
        HasWritten = false;
        Session.SetResult(Number, WizardStepState.Done, partition: Partition);

        // 저장하는 동안 완료 화면을 늦추지 않는다. 떠나거나 창을 닫을 때 세션이 끝나기를 기다린다.
        _ = Session.CloseHistoryAsync("done", new Message(DoneKey));
        Show(RootScreen.S022, Text(DoneKey));
    }
}
