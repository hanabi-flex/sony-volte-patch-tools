using CommunityToolkit.Mvvm.ComponentModel;

namespace SonyVoLTE.Core.Tools;

/// <summary>APK 목록의 한 줄.</summary>
/// <param name="isBundled">앱에 들어 있는 파일이라 목록에서 뺄 수 없다.</param>
public sealed partial class ApkItem(string path, bool isBundled, Strings strings) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileName(path);

    public bool IsBundled { get; } = isBundled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckText), nameof(AccessibleName))]
    public partial bool IsChecked { get; set; }

    /// <summary>파일이 없어졌다. 다시 생길 때까지 체크할 수 없다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(AccessibleName))]
    public partial bool IsMissing { get; private set; }

    public bool CanCheck => !IsMissing;

    /// <summary>파일 이름 뒤에 붙이는 글.</summary>
    public string BundledText => IsBundled ? strings.Get("tools.apk.bundled") : string.Empty;

    public string MissingText => strings.Get("common.file.missing");

    public string CheckText => strings.Get(IsChecked ? "deps.item.checked" : "deps.item.unchecked");

    public string AccessibleName => string.Join(", ", new[]
    {
        Name,
        CheckText,
        IsBundled ? BundledText : null,
        IsMissing ? MissingText : null,
    }.OfType<string>());

    public void ShowFile(bool exists)
    {
        IsMissing = !exists;
        IsChecked &= exists;
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}
