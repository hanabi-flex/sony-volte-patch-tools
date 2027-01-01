using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Win32;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.App;

/// <summary>설정(V07-01).</summary>
public sealed partial class SettingsPage : Page, ITaskPage
{
    // 검사하는 동안 비활성이 된 버튼에서 포커스가 옮겨 간 곳. 사용자가 다시 옮기지 않았으면 되돌린다.
    private readonly Dictionary<ToolRowViewModel, object?> _movedFocus = [];
    private SettingsCategory _category;
    private bool _wasLocked;
    private bool _wasClearing;
    private bool _wasUpdating;
    private bool _wasInfoCopied;
    private bool _wasPathCopied;
    private bool _wereExamplesCopied;
    private bool _hadLicenseError;
    private string _updateText = string.Empty;

    public SettingsPage()
    {
        var app = App.Current;
#if DEBUG
        if (App.IsDevelopment)
        {
            Dev.DevEngine.Prepare(app.Startup);
        }
#endif
        ViewModel = new SettingsPageViewModel(app.WizardContext, app.Startup.Folder, Exists(), ReadVersions());
        InitializeComponent();
        Scrolling.KeepBody(PageScroll, RootGrid, Grid.GetRow(BodyGrid));
        Scrolling.AllowKeyboard(DetailScroller);
        ViewModel.PropertyChanged += OnViewModelChanged;
        foreach (var row in ViewModel.Tools)
        {
            row.PropertyChanged += OnToolChanged;
        }

        Loaded += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusCategory);
    }

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>배율이 높아도 흐려지지 않게 아이콘 파일의 가장 큰 그림을 줄여 보인다.</summary>
    public ImageSource AppIcon { get; } = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico")));

    public SettingsPageViewModel ViewModel { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
#if DEBUG
        Dev.DevOptions.Shrink(PageScroll);
#endif
        _ = ViewModel.EnterAsync(e.Parameter as SettingsTarget);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private static Func<string, bool> Exists()
    {
#if DEBUG
        if (App.IsDevelopment)
        {
            return Dev.DevEngine.HasFile;
        }
#endif
        return Path.Exists;
    }

    private static SystemVersions ReadVersions()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var build = Environment.OSVersion.Version.Build;

        // Windows 11도 레지스트리의 이름은 Windows 10이다.
        var name = Registry.GetValue(key, "ProductName", null) as string ?? "Windows";
        if (build >= 22000)
        {
            name = name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        }

        var windows = string.Join(' ', new[]
        {
            name,
            Registry.GetValue(key, "DisplayVersion", null) as string,
            RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            build.ToString(CultureInfo.InvariantCulture),
        }.Where(part => !string.IsNullOrEmpty(part)));

        // 자체 포함한 런타임은 API가 0.0.0으로 답하므로 파일에서 읽는다.
        var runtime = Path.Combine(AppContext.BaseDirectory, "Microsoft.WindowsAppRuntime.dll");
        return new SystemVersions(
            App.Version, File.Exists(runtime) ? FileVersionInfo.GetVersionInfo(runtime).ProductVersion ?? string.Empty : string.Empty, windows);
    }

    /// <summary>x:Bind는 인자가 null이 되면 함수를 부르지 않는다. null이 될 수 있는 값을 묶으면 앞의 표시가 남는다.</summary>
    private Visibility IsShown(string text) => text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>진행 링이 그 자리에 보이는 동안에도 폭은 지킨다.</summary>
    private double ClearOpacity(bool isClearing) => isClearing ? 0 : 1;

    private string OpenCacheName(string locale) => $"{Strings.Get("settings.storage.cache")}, {Strings.Get("settings.storage.open")}";

    private Style ResultStyle(StatusLineKind kind) =>
        (Style)(kind == StatusLineKind.Failed ? Resources["ErrorCaptionStyle"] : Application.Current.Resources["CaptionTextBlockStyle"]);

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) =>
        ListColumn.Width = new GridLength(e.NewSize.Width < BottomBarLayout.NarrowWidth ? 240 : 332);

    /// <summary>복사 버튼은 짧은 첫 두 줄의 오른쪽에 있다. 줄바꿈할 만큼 좁으면 글을 버튼 앞에서 멈춘다.</summary>
    private void OnExamplesSizeChanged(object sender, SizeChangedEventArgs e) =>
        ExamplesText.Margin = new Thickness(12, 10, e.NewSize.Width < 480 ? 44 : 12, 10);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ViewModel.SelectedCategory != _category)
        {
            _category = ViewModel.SelectedCategory;
            DetailScroller.ChangeView(null, 0, null, disableAnimation: true);
        }

        Announce(ref _wasLocked, ViewModel.IsEngineLocked, () => LockedBar);
        Announce(ref _wasInfoCopied, ViewModel.IsInfoCopied, () => CopiedText);
        Announce(ref _wasPathCopied, ViewModel.IsPathCopied, () => PathCopiedText);
        Announce(ref _wereExamplesCopied, ViewModel.AreExamplesCopied, () => ExamplesCopiedText);
        Announce(ref _hadLicenseError, ViewModel.HasLicenseError, () => ViewModel.IsAbout ? AboutLicenseError : LicenseError);
        AnnounceUpdate();
        if (!_wasUpdating && ViewModel.IsUpdating)
        {
            // 새 버전 알림에서 들어와 바로 시작하면 포커스가 있던 분류 목록이 비활성이 된다.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (IsLoaded && ViewModel.IsUpdating && !App.Current.Dialogs.IsOpen)
                {
                    FocusUpdate();
                }
            });
        }

        _wasUpdating = ViewModel.IsUpdating;
        if (_wasClearing && !ViewModel.IsClearing)
        {
            // 지우는 동안 버튼과 목록이 비활성이라 포커스를 잃었다.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (OpenCacheButton?.Focus(FocusState.Programmatic) != true)
                {
                    FocusCategory();
                }

                if (ViewModel.CacheResult is not null && CacheResultText is not null)
                {
                    LiveRegion.Announce(CacheResultText);
                }
            });
        }

        _wasClearing = ViewModel.IsClearing;
    }

    /// <summary>바뀐 업데이트 상태를 읽고, 누른 버튼이 다른 버튼으로 바뀌면 포커스를 넘긴다.</summary>
    private void AnnounceUpdate()
    {
        var text = ViewModel.IsAbout ? ViewModel.UpdateText : string.Empty;
        if (text == _updateText)
        {
            return;
        }

        _updateText = text;
        var hadFocus = UpdateButtons is not null && HasFocus(UpdateButtons);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (UpdateStatusText is null || !IsLoaded || text != _updateText || text.Length == 0)
            {
                return;
            }

            if (hadFocus && !App.Current.Dialogs.IsOpen && UpdateButtons is not null && !HasFocus(UpdateButtons))
            {
                FocusUpdate();
            }

            LiveRegion.Announce(UpdateStatusText);
        });
    }

    private void OnToolChanged(object? sender, PropertyChangedEventArgs e)
    {
        var row = (ToolRowViewModel)sender!;
        if (row.Status == ToolStatus.Checking)
        {
            if (row.IsAnnounced && !_movedFocus.ContainsKey(row) && FindPicker(row) is { } picker && HasFocus(picker))
            {
                _movedFocus[row] = null;
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (_movedFocus.ContainsKey(row))
                    {
                        _movedFocus[row] = FocusManager.GetFocusedElement(XamlRoot);
                    }
                });
            }
        }
        else if (_movedFocus.Remove(row, out var moved))
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (IsLoaded && !App.Current.Dialogs.IsOpen && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), moved))
                {
                    FindPicker(row)?.FocusBrowse();
                }
            });
        }
    }

    private FilePickerRow? FindPicker(ToolRowViewModel row) =>
        ToolRows?.ContainerFromItem(row) is { } container && VisualTreeHelper.GetChildrenCount(container) > 0
            ? (VisualTreeHelper.GetChild(container, 0) as FieldRow)?.Children.OfType<FilePickerRow>().FirstOrDefault()
            : null;

    private bool HasFocus(DependencyObject parent)
    {
        var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (element is not null && element != parent)
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    /// <summary>안내가 보이고 나서 읽게 한다.</summary>
    private void Announce(ref bool wasShown, bool isShown, Func<UIElement?> find)
    {
        if (isShown && !wasShown)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (find() is { } text)
                {
                    LiveRegion.Announce(text);
                }
            });
        }

        wasShown = isShown;
    }

    private void FocusCategory()
    {
        if (!App.Current.Dialogs.IsOpen
            && (CategoryList.ContainerFromItem(ViewModel.SelectedItem) as Control)?.Focus(FocusState.Programmatic) != true
            && UpdateStatusText is not null)
        {
            // 새 버전 알림에서 들어와 바로 업데이트를 시작하면 목록이 비활성이다.
            FocusUpdate();
            LiveRegion.Announce(UpdateStatusText);
        }
    }

    private void FocusUpdate() =>
        _ = InstallButton.Focus(FocusState.Programmatic)
            || CancelUpdateButton.Focus(FocusState.Programmatic)
            || CheckButton.Focus(FocusState.Programmatic);
}
