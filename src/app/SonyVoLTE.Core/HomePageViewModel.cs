using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;
using SonyVoLTE.Core.Settings;

namespace SonyVoLTE.Core;

/// <summary>메인의 화면. 이름은 화면 ID <c>V01-01-006</c>의 끝 세 자리다.</summary>
public enum HomeScreen
{
    /// <summary>사용 동의.</summary>
    S005,
    S006,

    /// <summary>EFS 프로필 업데이트 중.</summary>
    S007,

    /// <summary>조회나 다운로드 실패.</summary>
    S009,

    /// <summary>무결성 검사 실패.</summary>
    S010,

    /// <summary>오프라인.</summary>
    S011,
}

/// <summary>메인 페이지. 동의하기 전에는 사용 동의를 보인다(V01-01).</summary>
public sealed partial class HomePageViewModel : ObservableObject, IPageTask
{
    private readonly Strings _strings;
    private readonly SettingsStore _settings;
    private readonly LanguageItem _systemItem;
    private bool _isLeaving;
    private bool _isOpen;
    private bool _isClosing;

    public HomePageViewModel(Strings strings, SettingsStore settings, string appVersion)
    {
        _strings = strings;
        _settings = settings;
        AppVersion = appVersion;
        _systemItem = new LanguageItem(Strings.SystemLanguage, strings.Get("home.language.system"));
        Languages = [_systemItem, .. strings.Catalog.Languages.Select(file => new LanguageItem(file.Locale, file.DisplayName))];
        SelectedLanguage = Languages.First(item => item.Language == strings.Language);
    }

    public ProfileCardViewModel Profile { get; init; } = null!;

    public AppStart Startup { get; init; } = null!;

    public AppUpdate Update { get; init; } = null!;

    public IDialogs Dialogs { get; init; } = null!;

    public INavigator Navigator { get; init; } = null!;

    public IDesktop Desktop { get; init; } = null!;

    /// <summary>파일이 있는지 확인한다. 시험에서 바꾼다.</summary>
    public Func<string, bool> Exists { get; init; } = File.Exists;

    public string AppVersion { get; }

    public IReadOnlyList<LanguageItem> Languages { get; }

    [ObservableProperty]
    public partial LanguageItem SelectedLanguage { get; set; }

    public bool IsAgreed => AppStart.IsAgreed(_settings);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AgreeCommand))]
    public partial bool IsAgreeChecked { get; set; }

    /// <summary>라이선스 문서는 배포할 때 넣는다. 없으면 링크를 숨긴다.</summary>
    public bool HasGpl => Exists(InFolder("LICENSE"));

    public bool HasNotices => Exists(InFolder("THIRD-PARTY-NOTICES.txt"));

    /// <summary>라이선스 문서를 열지 못했다.</summary>
    [ObservableProperty]
    public partial bool HasLicenseError { get; private set; }

    public HomeScreen CurrentScreen =>
        !IsAgreed ? HomeScreen.S005
        : Profile.IsUpdating ? HomeScreen.S007
        : Profile.Status switch
        {
            { Key: "common.profile.offline" } => HomeScreen.S011,
            { Key: "common.profile.error.integrity.cache" or "common.profile.error.integrity.download" } => HomeScreen.S010,
            { Kind: ProfileStatusKind.Warning or ProfileStatusKind.Error } => HomeScreen.S009,
            _ => HomeScreen.S006,
        };

    public EngineTaskKind RunningKind => Profile.RunningKind;

    public bool IsStopping => false;

    public StopKind? StopKind => null;

    /// <summary>페이지에 들어왔다. 떠날 때 <see cref="Close"/>를 부른다.</summary>
    public void Open()
    {
        _isOpen = true;
        Profile.PropertyChanged += OnProfileChanged;
    }

    public void Close()
    {
        _isOpen = false;
        Profile.PropertyChanged -= OnProfileChanged;
    }

    /// <summary>
    /// 사용 동의나 메인이 화면에 나온 뒤 할 일. 대화상자가 포커스를 되돌릴 수 있게 페이지가 처음 포커스를 준 뒤 부른다.
    /// </summary>
    public async Task OnShownAsync()
    {
        var profile = IsAgreed ? Profile.EnterAsync() : Task.CompletedTask;
        var update = IsAgreed && !Update.IsChecked ? Update.CheckAsync() : Task.CompletedTask;
        await ShowFolderNoticeAsync();
        await profile;
        await update;
        await ShowUpdateNoticeAsync();
    }

    public Task CancelRunningAsync() => Profile.CancelAsync();

    [RelayCommand(CanExecute = nameof(IsAgreeChecked))]
    private void Agree()
    {
        AppStart.Agree(_settings);
        OnPropertyChanged(nameof(IsAgreed));
        OnPropertyChanged(nameof(CurrentScreen));
    }

    /// <param name="name">앱 폴더에 있는 문서의 파일 이름.</param>
    [RelayCommand]
    private void OpenLicense(string name) => HasLicenseError = !Desktop.OpenText(InFolder(name));

    private string InFolder(string name) => Path.Combine(Startup.Folder, name);

    private bool CanNavigate => !Profile.IsUpdating;

    // 묻는 동안 카드가 비활성이 되면 취소했을 때 대화상자가 포커스를 되돌리지 못하므로 겹친 실행은 직접 막는다.
    [RelayCommand(CanExecute = nameof(CanNavigate), AllowConcurrentExecutions = true)]
    private async Task NavigateAsync(AppPage page)
    {
        if (_isLeaving)
        {
            return;
        }

        _isLeaving = true;
        try
        {
            if (await Dialogs.ConfirmLeaveAsync(this, LeaveTarget.Page))
            {
                await Profile.CancelAsync();
                Navigator.Open(page);
            }
        }
        finally
        {
            _isLeaving = false;
        }
    }

    partial void OnSelectedLanguageChanged(LanguageItem value)
    {
        if (value.Language != _strings.Language)
        {
            _strings.SetLanguage(value.Language);
            _settings.Set(("language", value.Language));
            _systemItem.DisplayName = _strings.Get("home.language.system");
        }
    }

    private async Task ShowFolderNoticeAsync()
    {
        if (Startup.IsFolderNoticeShown)
        {
            return;
        }

        if (!Startup.CanWriteFolder)
        {
            // 경로보다 먼저 해결할 문제이므로 이것만 알린다. 동의 화면에서는 아직 알리지 않는다.
            if (IsAgreed)
            {
                Startup.IsFolderNoticeShown = true;
                await Dialogs.ShowUnwritableFolderAsync(Startup.Folder);
            }

            return;
        }

        if (Startup.HasUnsafePath
            && !string.Equals(_settings.Get("pathWarning.dismissedPath"), Startup.Folder, StringComparison.OrdinalIgnoreCase))
        {
            Startup.IsFolderNoticeShown = true;
            if (await Dialogs.ShowPathWarningAsync(Startup.Folder))
            {
                _settings.Set(("pathWarning.dismissedPath", Startup.Folder));
            }
        }
    }

    public void SetClosing(bool isClosing) => _isClosing = isClosing;

    /// <returns>기다리는 동안 메인을 떠났으면 false.</returns>
    private async Task<bool> WaitUntilFreeAsync()
    {
        while (_isOpen)
        {
            if (Dialogs.IsOpen)
            {
                await Dialogs.Closed;

                // 닫은 쪽이 답에 따른 일을 먼저 시작하게 한다.
                await Task.Delay(1);
            }
            else if (_isLeaving || _isClosing)
            {
                // 떠나거나 닫는 중이다. 그만두고 머물면 알린다.
                await Task.Delay(50);
            }
            else if (Profile.IsUpdating)
            {
                await WaitForUpdateAsync();
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    private async Task WaitForUpdateAsync()
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Profile.PropertyChanged += OnChanged;
        try
        {
            if (Profile.IsUpdating)
            {
                await changed.Task;
            }
        }
        finally
        {
            Profile.PropertyChanged -= OnChanged;
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (!Profile.IsUpdating)
            {
                changed.TrySetResult();
            }
        }
    }

    /// <summary>새 버전을 한 번 알린다. 다른 대화상자나 EFS 프로필 업데이트는 끝나기를 기다리고, 메인을 떠났으면 다시 들어왔을 때 알린다.</summary>
    private async Task ShowUpdateNoticeAsync()
    {
        if (!IsAgreed || Update.Latest is not { } latest || Update.IsNoticeShown || _settings.Get("updates.dismissedVersion") == latest
            || !await WaitUntilFreeAsync() || Update.IsNoticeShown)
        {
            return;
        }

        Update.IsNoticeShown = true;
        var answer = await Dialogs.ShowUpdateAsync(Update);
        if (answer.IsDismissed)
        {
            _settings.Set(("updates.dismissedVersion", latest));
        }

        if (answer.IsAccepted && _isOpen && !_isLeaving)
        {
            _isLeaving = true;
            await Profile.CancelAsync();
            Navigator.Open(AppPage.Settings, new SettingsTarget(SettingsCategory.About, StartsUpdate: true));
        }
    }

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(RunningKind));
        OnPropertyChanged(nameof(CurrentScreen));
        NavigateCommand.NotifyCanExecuteChanged();
    }
}
