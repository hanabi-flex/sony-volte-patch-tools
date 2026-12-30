using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>순정 이미지의 변환(3단계)과 패치한 파일의 검사(6단계).</summary>
public sealed partial class RootStepPageViewModel
{
    private Message? _sinCheck;
    private Message? _convertFailure;
    private Message? _patchedCheck;

    /// <summary>고른 sin 파일의 전체 경로.</summary>
    [ObservableProperty]
    public partial string? SinPath { get; private set; }

    public FileCheckState SinCheck => _sinCheck is null ? FileCheckState.None : FileCheckState.Error;

    /// <summary>sin 파일의 문제. 없으면 null.</summary>
    public string? SinCheckText => _sinCheck is null ? null : Strings.Format(_sinCheck);

    public string ConvertGuide => Strings.Format("root.convert.body1", "partition", Partition);

    /// <summary>이번 단계 실행에서 변환한 이미지. 파티션이나 sin 파일을 바꾸면 비운다.</summary>
    public ConvertedImage? ConvertedImage { get; private set; }

    /// <summary>고른 패치 이미지의 전체 경로.</summary>
    [ObservableProperty]
    public partial string? PatchedPath { get; private set; }

    [ObservableProperty]
    public partial FileCheckState PatchedCheck { get; private set; }

    /// <summary>패치 이미지의 검사 결과. 6단계의 다른 화면은 이 자리까지 상태 카드가 올라오므로 파일을 고르는 화면에서만 보인다.</summary>
    public string? PatchedCheckText =>
        _patchedCheck is null || CurrentScreen != RootScreen.S016 ? null : Strings.Format(_patchedCheck);

    /// <summary>검사할 때의 SHA-256. 플래싱 직전에 엔진이 다시 비교한다.</summary>
    public string? PatchedSha256 { get; private set; }

    public string PatchedGuide =>
        Strings.Format("root.patched.body", "version", Context.Settings.Get("bundled.magiskVersion") ?? string.Empty);

    /// <summary>Magisk 앱에서 이미지를 패치하는 순서.</summary>
    public IReadOnlyList<string> PatchedSteps =>
    [
        Strings.Get("root.patched.step1"),
        Strings.Get("root.patched.step2"),
        Strings.Format("root.patched.step3", new Dictionary<string, object>
        {
            ["model"] = Device?.ModelName ?? Strings.Get("root.patched.model.unknown"),
            ["file"] = ConvertedImage is { } image ? FileName(image.Path) : Partition + "*.img",
        }),
        Strings.Get("root.patched.step4"),
        Strings.Get("root.patched.step5"),
    ];

    private bool IsSinReady => SinPath is not null && _sinCheck is null;

    private bool IsPatchedReady => PatchedCheck is FileCheckState.Ok or FileCheckState.Warning;

    private static bool HasExtension(string path, string extension) =>
        string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);

    private bool CanEditFile() => IsFileEditable;

    [RelayCommand(CanExecute = nameof(CanEditFile))]
    private async Task BrowseSinAsync()
    {
        if (await Context.Desktop.PickFileAsync(".sin") is { } path && IsFileEditable)
        {
            SetSinFile(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditFile))]
    private void SetSinFile(string path)
    {
        var isSame = string.Equals(path, SinPath, StringComparison.OrdinalIgnoreCase);
        SinPath = path;
        CheckSin();
        if (!isSame)
        {
            ConvertedImage = null;
            ClearPatched();
        }

        Show(isSame && IsSinReady ? CurrentScreen : RootScreen.S006);
    }

    private bool CheckSin()
    {
        _sinCheck = SinPath switch
        {
            null => null,
            var path when !HasExtension(path, ".sin") => Text("root.convert.check.type", ("partition", Partition)),
            var path when !FileName(path).StartsWith(Partition, StringComparison.OrdinalIgnoreCase) =>
                Text("root.convert.check.partition", ("partition", Partition)),
            var path when !Context.Desktop.CanRead(path) => Text("root.convert.check.missing"),
            _ => null,
        };
        return IsSinReady;
    }

    /// <summary>변환할 파일이나 변환한 파일이 없어졌다. 파일을 다시 고르게 한다.</summary>
    private void ShowMissingSin()
    {
        ConvertedImage = null;
        _sinCheck = Text("root.convert.check.missing");
        Show(RootScreen.S006);
    }

    /// <summary>필수 프로그램을 확인한 뒤 sin 파일을 변환한다(<c>V03-03-007</c>).</summary>
    private async Task ConvertAsync()
    {
        if (!CheckSin())
        {
            Show(RootScreen.S006);
            return;
        }

        var isMissing = false;
        SkippedConvert = false;
        Show(RootScreen.S007);
        await RunWorkAsync(async cancellation =>
        {
            if (!await EnsureDependenciesAsync(cancellation))
            {
                isMissing = MissingDependencies.Count > 0;
                if (isMissing)
                {
                    Show(RootScreen.S006);
                }

                return;
            }

            var command = EngineCommand.Run(
                "firmware convert-sin", $"--input={SinPath}", @"--output=data\work", "--overwrite") with
            {
                History = Session.History(_task),
            };
            var result = await RunCommandAsync(command, cancellation);

            // 취소는 화면을 떠날 때만 한다. 갈 화면은 떠나는 쪽이 연다.
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            AnnounceAutoSwitch();
            ShowConvertResult(result);
        });

        if (isMissing)
        {
            await ShowMissingDependenciesAsync();
        }
    }

    private void ShowConvertResult(EngineResult result)
    {
        if (result.IsDone && result.DataText("path") is { } path)
        {
            ConvertedImage = new ConvertedImage(
                path,
                result.DataText("sha256") ?? string.Empty,
                Partition,
                Session.TargetSerial ?? string.Empty,
                result.DataText("pathBuild"));
            Session.ConvertedImage = ConvertedImage;
            Show(RootScreen.S008);
            return;
        }

        _convertFailure = result.Reason switch
        {
            "save-failed" => Text("root.convert.failed.copy"),
            "locked" or "history-unwritable" or EngineResult.EngineExitReason => Text(RunFailure.BodyKey(result.Reason)!),
            _ => Text("root.convert.failed.unsin", ("partition", Partition)),
        };

        // 상태 카드는 제목을 작업 기록에 남긴다(V06-01 '기록 단위와 저장 항목').
        _failure = new Message("root.convert.failed.title");
        Show(RootScreen.S024);
    }

    [RelayCommand(CanExecute = nameof(CanEditFile))]
    private async Task BrowsePatchedAsync()
    {
        if (await Context.Desktop.PickFileAsync(".img") is { } path && IsFileEditable)
        {
            await SetPatchedFileAsync(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditFile))]
    private async Task SetPatchedFileAsync(string path)
    {
        PatchedSha256 = null;
        PatchedPath = path;
        ShowPatchedStart();
        if (!HasExtension(path, ".img"))
        {
            SetPatchedCheck(FileCheckState.Error, "root.patched.check.type");
            return;
        }

        SetPatchedCheck(FileCheckState.Checking, "common.status.checking");
        await RunWorkAsync(async cancellation =>
        {
            var result = await RunCommandAsync(EngineCommand.Query("image inspect", $"--file={path}"), cancellation);
            if (cancellation.IsCancellationRequested)
            {
                // 검사하지 않은 파일은 남기지 않는다.
                ClearPatched();
                return;
            }

            AnnounceAutoSwitch();
            ShowInspection(result);
        });
    }

    /// <summary><c>V03-03-016</c>의 검사 표. 처음 맞는 것 하나를 보인다.</summary>
    private void ShowInspection(EngineResult result)
    {
        var hasKernel = result.DataFlag("hasKernel");

        // 적힌 해시와 내용이 같으면 고치지 않은 이미지로 본다. 커널이 있는 boot는 다른 방법으로 패치했을 수 있어 막지 않는다.
        var isUntouched = result.DataFlag("avbHashMatch") == true && result.DataFlag("magisk") != true;
        if (!result.IsDone || result.DataText("sha256") is not { } sha256)
        {
            SetPatchedCheck(
                FileCheckState.Error,
                result.Reason == EngineResult.EngineExitReason ? "common.run.engine.body" : "root.convert.check.missing");
        }
        else if (result.DataFlag("isBootImage") != true)
        {
            SetPatchedCheck(FileCheckState.Error, "root.patched.check.header");
        }
        else if (BootImage.IsOtherPartition(Partition, hasKernel))
        {
            SetPatchedCheck(FileCheckState.Error, "common.partition.mismatch.file", ("partition", Partition));
        }
        else if (string.Equals(sha256, ConvertedImage?.Sha256, StringComparison.OrdinalIgnoreCase)
            || (isUntouched && hasKernel == false))
        {
            SetPatchedCheck(FileCheckState.Error, "root.patched.check.stock");
        }
        else if (isUntouched)
        {
            PatchedSha256 = sha256;
            SetPatchedCheck(FileCheckState.Warning, "root.patched.check.maybestock");
        }
        else
        {
            PatchedSha256 = sha256;
            var isNamed = FileName(PatchedPath).StartsWith("magisk", StringComparison.OrdinalIgnoreCase);
            SetPatchedCheck(isNamed ? FileCheckState.Ok : FileCheckState.Warning, isNamed ? null : "root.patched.check.name");
        }
    }

    private void SetPatchedCheck(FileCheckState state, string? key, params (string Name, object Value)[] args)
    {
        _patchedCheck = key is null ? null : Text(key, args);
        PatchedCheck = state;
        OnPropertyChanged(nameof(PatchedCheckText));
        NextCommand.NotifyCanExecuteChanged();
    }

    private void ClearPatched()
    {
        PatchedPath = null;
        PatchedSha256 = null;
        SetPatchedCheck(FileCheckState.None, null);
    }
}
