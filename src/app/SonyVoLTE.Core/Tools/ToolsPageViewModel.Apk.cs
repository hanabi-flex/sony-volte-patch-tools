using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SonyVoLTE.Core.Tools;

/// <summary>APK 설치의 목록(<c>V05-01-006</c>).</summary>
public sealed partial class ToolsPageViewModel
{
    private const string ApkExtension = ".apk";

    public ObservableCollection<ApkItem> ApkItems { get; } = [];

    /// <summary>강조한 줄. <c>삭제</c>의 대상이고 체크와는 관계없다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveApkCommand))]
    public partial ApkItem? SelectedApk { get; set; }

    /// <summary>점검이 끝나기 전에는 앱에 넣은 APK가 아직 없는 것이라 빈 목록으로 알리지 않는다.</summary>
    public bool IsApkListEmpty => _isChecked && ApkItems.Count == 0;

    /// <summary>끌어 놓은 파일을 더한다.</summary>
    public void AddApkFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (Path.GetExtension(path).Equals(ApkExtension, StringComparison.OrdinalIgnoreCase)
                && !ApkItems.Any(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                AddApkItem(new ApkItem(path, isBundled: false, Strings) { IsChecked = true }, ApkItems.Count);
            }
        }

        _ = ShowApkFilesAsync();
    }

    /// <summary>처음 목록의 Magisk APK. 설정에서 바꾼 파일이면 <c>기본 제공</c>을 붙이지 않는다.</summary>
    private void AddMagisk(string? path)
    {
        var isBundled = Context.Settings.Get("tools.magisk") is null;
        if (path is not null)
        {
            // 점검이 끝나기 전에 같은 파일을 추가했으면 그 줄을 바꾼다.
            var added = ApkItems.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            var item = new ApkItem(path, isBundled, Strings) { IsChecked = added is { IsChecked: true } };
            var isSelected = added is not null && SelectedApk == added;
            if (added is not null)
            {
                ApkItems.Remove(added);
            }

            AddApkItem(item, 0);
            if (isSelected)
            {
                SelectedApk = item;
            }
        }

        ShowApkList();
        _ = ShowApkFilesAsync();
    }

    private void AddApkItem(ApkItem item, int index)
    {
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApkItem.IsChecked))
            {
                InstallApkCommand.NotifyCanExecuteChanged();
            }
        };
        ApkItems.Insert(index, item);
    }

    private void ShowApkList()
    {
        OnPropertyChanged(nameof(IsApkListEmpty));
        InstallApkCommand.NotifyCanExecuteChanged();
    }

    /// <summary>없어진 파일을 표시하고 체크를 푼다. 네트워크 폴더는 답이 늦을 수 있어 화면 스레드에서 읽지 않는다.</summary>
    private async Task ShowApkFilesAsync()
    {
        var items = ApkItems.ToList();
        var exists = await Task.Run(() => items.ConvertAll(item => File.Exists(item.Path)));
        for (var index = 0; index < items.Count; index++)
        {
            items[index].ShowFile(exists[index]);
        }
    }

    [RelayCommand]
    private async Task AddApkAsync() => AddApkFiles(await Context.Desktop.PickFilesAsync(ApkExtension));

    private bool CanRemoveApk() => SelectedApk is { IsBundled: false };

    [RelayCommand(CanExecute = nameof(CanRemoveApk))]
    private void RemoveApk()
    {
        var index = ApkItems.IndexOf(SelectedApk!);
        ApkItems.RemoveAt(index);
        SelectedApk = ApkItems.Count > 0 ? ApkItems[Math.Min(index, ApkItems.Count - 1)] : null;
    }

    private bool CanInstallApk() =>
        IsIdle && CurrentScreen == ToolsScreen.S006 && HasDevice && ApkItems.Any(item => item.IsChecked);

    [RelayCommand(CanExecute = nameof(CanInstallApk))]
    private async Task InstallApkAsync()
    {
        var chosen = ApkItems.Where(item => item.IsChecked).ToList();
        await ShowApkFilesAsync();
        if (IsLeaving || CurrentScreen != ToolsScreen.S006)
        {
            return;
        }

        // 없어진 파일은 목록에 보였다. 남은 파일만 설치할지는 사용자가 다시 정한다.
        if (chosen.Any(item => item.IsMissing) || await FindSerialAsync() is not { } serial)
        {
            RunDeclined?.Invoke(this, EventArgs.Empty);
            return;
        }

        await RunAsync(new ToolRun(ToolKind.Apk)
        {
            Serial = serial,
            Files = [.. chosen.Select(item => item.Path)],
        });
    }
}
