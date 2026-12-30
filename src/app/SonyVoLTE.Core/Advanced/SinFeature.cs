using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Advanced;

/// <summary>sin → img 변환(<c>V04-01-011</c>).</summary>
public sealed partial class SinFeature : AdvancedFeature
{
    private readonly string _defaultOutput;
    private long? _size;
    private bool? _canWrite;

    public SinFeature(AdvancedPageViewModel page, string appFolder)
        : base(page, AdvancedScreen.S011, "sin", "file")
    {
        _defaultOutput = Path.Combine(appFolder, "data", "output");
        OutputFolder = _defaultOutput;
    }

    [ObservableProperty]
    public partial string? SinPath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputText))]
    public partial string OutputFolder { get; private set; }

    public override string RunKey => "adv.sin.button.convert";

    public override bool IsReady => _size > 0 && _canWrite == true;

    /// <summary>저장 위치 상자의 글. 기본 폴더는 긴 경로 대신 이름으로 보인다.</summary>
    public string OutputText => OutputFolder == _defaultOutput ? Strings.Get("adv.sin.output.default") : OutputFolder;

    public FileCheckState SinCheck => _size switch
    {
        null => FileCheckState.None,
        > 0 => FileCheckState.Ok,
        _ => FileCheckState.Error,
    };

    public string? SinCheckText => _size switch
    {
        null => null,
        > 0 => Page.FileText(SinPath!, _size.Value),
        _ => Strings.Get("common.file.missing"),
    };

    public FileCheckState OutputCheck => _canWrite == false ? FileCheckState.Error : FileCheckState.None;

    public string? OutputErrorText => _canWrite == false ? Strings.Get("adv.sin.output.readonly") : null;

    private bool CanBrowse => Page.CanChangeFile;

    /// <summary>파일과 폴더는 화면을 떠난 사이에 없어질 수 있어 들어올 때마다 다시 본다.</summary>
    internal override void Enter()
    {
        _ = CheckFileAsync();
        _ = CheckFolderAsync();
    }

    internal override AdvancedJob CreateJob(DeviceInfo? device) => new Job(SinPath!, OutputFolder);

    internal void NotifyCommands()
    {
        BrowseSinCommand.NotifyCanExecuteChanged();
        PickSinCommand.NotifyCanExecuteChanged();
        BrowseOutputCommand.NotifyCanExecuteChanged();
        PickOutputCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task BrowseSinAsync()
    {
        if (await Page.Desktop.PickFileAsync(".sin") is { } path)
        {
            await PickSinAsync(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private Task PickSinAsync(string path)
    {
        SinPath = path;
        ShowSize(null);
        return CheckFileAsync();
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private async Task BrowseOutputAsync()
    {
        if (await Page.Desktop.PickFolderAsync() is { } path)
        {
            await PickOutputAsync(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanBrowse))]
    private Task PickOutputAsync(string path)
    {
        OutputFolder = path;
        ShowWritable(null);
        return CheckFolderAsync();
    }

    // 끊긴 네트워크 드라이브는 답이 늦으므로 화면 스레드에서 읽지 않는다.
    private async Task CheckFileAsync()
    {
        if (SinPath is not { } path)
        {
            return;
        }

        var size = await Task.Run(() => SizeOf(path));
        if (path == SinPath)
        {
            ShowSize(size);
        }
    }

    private void ShowSize(long? size)
    {
        _size = size;
        OnPropertyChanged(nameof(SinCheck));
        OnPropertyChanged(nameof(SinCheckText));
    }

    private async Task CheckFolderAsync()
    {
        var path = OutputFolder;
        var canWrite = await Task.Run(() => CanWrite(path));
        if (path == OutputFolder)
        {
            ShowWritable(canWrite);
        }
    }

    private void ShowWritable(bool? canWrite)
    {
        _canWrite = canWrite;
        OnPropertyChanged(nameof(OutputCheck));
        OnPropertyChanged(nameof(OutputErrorText));
    }

    /// <returns>없거나 읽을 수 없으면 0.</returns>
    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true } file ? file.Length : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    /// <summary>파일을 만들어 본다. 아직 없는 기본 폴더는 만들어질 자리인 위쪽 폴더에서 본다.</summary>
    private static bool CanWrite(string path)
    {
        try
        {
            var folder = path;
            while (!Directory.Exists(folder))
            {
                if (Path.GetDirectoryName(folder) is not { } parent)
                {
                    return false;
                }

                folder = parent;
            }

            using var file = new FileStream(
                Path.Combine(folder, Path.GetRandomFileName()),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 0,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private sealed class Job(string path, string folder) : AdvancedJob(null, "adv.sin.run")
    {
        private bool _overwrites;

        public override EngineCommand Command
        {
            get
            {
                List<string> arguments = [$"--input={path}", $"--output={folder}"];
                if (_overwrites)
                {
                    arguments.Add("--overwrite");
                }

                return Run("firmware convert-sin", "adv.unsin", [.. arguments]);
            }
        }

        public override async Task<bool> PrepareAsync(AdvancedPageViewModel page)
        {
            if (await page.PlanAsync(this) is not { } plan)
            {
                return false;
            }

            if (!HasExistingOutput(plan))
            {
                return true;
            }

            _overwrites = await page.ConfirmAsync(this, new ConfirmRequest("adv.sin.overwrite.title", "adv.sin.overwrite.ok"));
            return _overwrites;
        }

        public override AdvancedOutcome Finish(AdvancedPageViewModel page, EngineResult result)
        {
            if (!result.IsDone)
            {
                return Fail(page, result);
            }

            var image = result.DataText("path") ?? Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + ".img");
            return new AdvancedOutcome(
                AdvancedScreen.S009,
                StatusLineKind.Done,
                new Message("adv.sin.result.ok", new Dictionary<string, object> { ["file"] = image }))
            {
                Notes =
                [
                    new AdvancedNote(
                        null,
                        IsCaution: false,
                        new AdvancedNoteLink("adv.sin.result.open", page.OpenFolderCommand(Path.GetDirectoryName(image) ?? folder)),
                        new AdvancedNoteLink("adv.sin.result.flash", page.UseImageCommand(image))),
                ],
            };
        }

        public override AdvancedJob Retry(DeviceInfo? device) => new Job(path, folder);

        protected override Failure? Describe(AdvancedPageViewModel page, EngineResult result) =>
            result.Reason == "output-exists" ? new Failure("adv.sin.error.exists") : null;

        protected override Failure DescribeOther(EngineResult result) => new("adv.sin.error.convert");

        private static bool HasExistingOutput(EngineResult plan) =>
            plan.DataValue("outputs") is { ValueKind: JsonValueKind.Array } outputs
            && outputs.EnumerateArray().Any(output =>
                output.ValueKind == JsonValueKind.Object
                && output.TryGetProperty("exists", out var exists)
                && exists.ValueKind == JsonValueKind.True);
    }
}
