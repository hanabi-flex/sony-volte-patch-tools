using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using SonyVoLTE.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace SonyVoLTE.App;

/// <summary>파일과 폴더 고르기, 폴더와 프로그램 열기, 클립보드.</summary>
internal sealed class Desktop : IDesktop
{
    // 앱을 닫을 때까지만 기억한다. 확장자마다 마지막으로 고른 폴더에서 연다.
    private readonly Dictionary<string, string> _folders = [];
    private WindowId _window;
    private Func<Task<bool>> _close = () => Task.FromResult(false);
    private bool _wasLeft;

    public event EventHandler? Returned;

    public void Attach(MainWindow window)
    {
        _close = window.CloseAsync;
        _window = window.AppWindow.Id;
        window.Activated += (_, e) =>
        {
            var isLeft = e.WindowActivationState == WindowActivationState.Deactivated;
            if (_wasLeft && !isLeft)
            {
                Returned?.Invoke(this, EventArgs.Empty);
            }

            _wasLeft = isLeft;
        };
    }

    public async Task<string?> PickFileAsync(params IReadOnlyList<string> extensions)
    {
        var picked = await PickAsync(async () => (await OpenPicker(extensions).PickSingleFileAsync())?.Path);
        return Remember(extensions[0], picked);
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync(params IReadOnlyList<string> extensions)
    {
        var picked = await PickAsync(async () => (await OpenPicker(extensions).PickMultipleFilesAsync()).Select(file => file.Path).ToList());
        Remember(extensions[0], picked?.FirstOrDefault());
        return picked ?? [];
    }

    public async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(_window);
        if (LastFolder(string.Empty) is { } folder)
        {
            picker.SuggestedStartFolder = folder;
        }

        var picked = await PickAsync(async () => (await picker.PickSingleFolderAsync())?.Path);
        if (picked is not null)
        {
            _folders[string.Empty] = picked;
        }

        return picked;
    }

    public bool CanRead(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public async Task<string?> PickSaveFileAsync(string name, string extension, string typeName)
    {
        var picker = new FileSavePicker(_window)
        {
            SuggestedFileName = name,
            DefaultFileExtension = extension,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeChoices.Add(typeName, [extension]);
        if (LastFolder("save") is { } folder)
        {
            picker.SuggestedStartFolder = folder;
        }

        return Remember("save", await PickAsync(async () => (await picker.PickSaveFileAsync())?.Path));
    }

    public async Task<bool> OpenFolderAsync(string path)
    {
        try
        {
            return Directory.Exists(path) && await Launcher.LaunchFolderPathAsync(path);
        }
        catch (Exception)
        {
            // 정책이나 셸 확장 때문에 실패하면 예외 종류가 정해져 있지 않다.
            return false;
        }
    }

    public async Task<bool> ShowFileAsync(string path)
    {
        try
        {
            var options = new FolderLauncherOptions();
            options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(path));
            return await Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(path), options);
        }
        catch (Exception)
        {
            // 그사이 지운 파일이거나 셸이 실패했다.
            return false;
        }
    }

    public bool Start(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            });
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    public bool OpenText(string path)
    {
        // 확장자가 없는 파일을 셸로 열면 Windows가 여는 앱을 묻는다.
        try
        {
            using var process = Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), [path]);
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    public bool CopyText(string text)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);

            // 앱을 닫은 뒤에도 붙여 넣을 수 있게 한다.
            Clipboard.Flush();
            return true;
        }
        catch (Exception)
        {
            // 다른 프로그램이 클립보드를 잡고 있으면 COM 오류가 난다.
            return false;
        }
    }

    public Task<bool> CloseAppAsync() => _close();

    /// <summary>고르는 창을 열지 못하면 취소한 것으로 본다.</summary>
    private static async Task<T?> PickAsync<T>(Func<Task<T?>> pick)
        where T : class
    {
        try
        {
            return await pick();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private FileOpenPicker OpenPicker(IReadOnlyList<string> extensions)
    {
        var picker = new FileOpenPicker(_window) { SuggestedStartLocation = PickerLocationId.Downloads };
        foreach (var extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        if (LastFolder(extensions[0]) is { } folder)
        {
            picker.SuggestedStartFolder = folder;
        }

        return picker;
    }

    private string? LastFolder(string kind) =>
        _folders.GetValueOrDefault(kind) is { } folder && Directory.Exists(folder) ? folder : null;

    private string? Remember(string kind, string? file)
    {
        if (Path.GetDirectoryName(file) is { Length: > 0 } folder)
        {
            _folders[kind] = folder;
        }

        return file;
    }
}
