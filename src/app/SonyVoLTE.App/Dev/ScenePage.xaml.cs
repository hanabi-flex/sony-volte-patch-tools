using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using SonyVoLTE.App.Controls;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Dev;

/// <summary>공통 컨트롤의 상태 하나를 보인다. <c>SonyVoLTE.exe dev 이름</c>으로 바로 열 수 있다.</summary>
public sealed partial class ScenePage : Page, ITaskPage
{
    public static readonly IReadOnlyList<string> Names =
    [
        "connect-none", "connect-checking", "connect-ok", "connect-ok-caution", "connect-failed", "connect-changed",
        "connect-other", "connect-other-caution", "connect-noguide",
        "run-ok", "run-fail", "run-crash", "run-slow-read", "run-flood", "run-reserved", "run-footer",
        "cards", "lines", "steps-todo", "steps-mixed", "steps-result", "header-long",
        "bar-main", "bar-three", "bar-disabled", "bar-consent", "bar-consent-body", "bar-status", "bar-status-long",
        "bar-content", "bar-busy", "bar-progress", "bar-progress-error", "bar-progress-paused", "bar-long",
        "profile-latest", "profile-outdated", "profile-querying", "profile-none", "profile-damaged", "profile-damaged-unknown",
        "profile-offline", "profile-status-error", "profile-nocache-error", "profile-nostable", "profile-ratelimit",
        "vertical-latest", "vertical-outdated", "vertical-querying", "vertical-damaged", "vertical-offline",
        "vertical-status-error", "vertical-nocache-error",
        "links", "files", "texts", "features", "choices",
    ];

    public ScenePage()
    {
        MainCommand = new AsyncRelayCommand(GoHomeAsync, () => ViewModel.CanNavigate);
        ViewModel.PropertyChanged += (_, _) => MainCommand.NotifyCanExecuteChanged();
        InitializeComponent();
        StepPanel.ItemCommand = new AsyncRelayCommand<object>(async number =>
        {
            if (await App.Current.Dialogs.ConfirmLeaveAsync(ViewModel, LeaveTarget.Step, ViewModel.Steps[(int)number! - 1].NameKey))
            {
                await ViewModel.CancelRunningAsync();
                ViewModel.CurrentStep = (int)number;
            }
        });
    }

    public SceneViewModel ViewModel { get; } = new();

    public AsyncRelayCommand MainCommand { get; }

    public IPageTask PageTask => ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (DevOptions.Width is { } width)
        {
            RootGrid.Width = width;
            RootGrid.HorizontalAlignment = HorizontalAlignment.Left;
            StepColumn.Width = width < BottomBarLayout.NarrowWidth ? new GridLength(0) : StepColumn.Width;
        }

        Show((string)e.Parameter);
    }

    private async Task GoHomeAsync()
    {
        if (await App.Current.Dialogs.ConfirmLeaveAsync(ViewModel, LeaveTarget.Home))
        {
            await ViewModel.CancelRunningAsync();
            Frame.Navigate(typeof(DevPage));
        }
    }

    private void Show(string name)
    {
        ViewModel.Secondary = new BottomBarButton("이전", ViewModel.Press());
        ViewModel.Primary = new BottomBarButton("다음", ViewModel.Press(), IsAccent: true);
        var kind = name.Split('-')[0];
        var state = name[kind.Length..].TrimStart('-');
        switch (kind)
        {
            case "connect":
                ShowConnect(state);
                break;
            case "run":
                ShowRun(state);
                break;
            case "steps":
                ShowSteps(state);
                break;
            case "bar":
                ShowBar(state);
                break;
            case "header":
                ViewModel.Title = "매우 긴 단계 이름이 들어간 부트로더 언락";
                ViewModel.Subtitle = "4. 아주 긴 하위 단계 이름도 줄을 바꿔 보여야 하는 기기 연결 확인";
                break;
            case "profile" or "vertical":
                DevEngine.Profile = state;
                ShowProfile(kind == "vertical");
                break;
        }

        if (state.Length == 0)
        {
            ShowList(name);
        }
    }

    private void ShowConnect(string state)
    {
        ViewModel.Title = "부트로더 언락";
        ViewModel.Subtitle = "4. 기기 연결 확인";
        ViewModel.CurrentStep = 1;
        ViewModel.Steps = SceneViewModel.MakeSteps();
        var strings = App.Current.Strings;
        var panel = new DeviceConnectPanel { IntroKey = "common.devopt.intro.unlock", ShowOemOption = true };
        if (state == "noguide")
        {
            panel.ShowGuide = false;
        }

        (panel.State, var title, var body) = state switch
        {
            "none" => (DeviceConnectState.None, "common.device.checking.title", "common.device.checking.body"),
            "checking" or "noguide" => (DeviceConnectState.Checking, "common.device.checking.title", "common.device.checking.body"),
            "failed" => (DeviceConnectState.Failed, "common.device.failed.title", "common.device.failed.body"),
            "changed" => (DeviceConnectState.Failed, "common.device.failed.title", "common.device.changed.body"),
            "other" or "other-caution" => (DeviceConnectState.OtherMode, "common.device.othermode.title", "common.device.othermode.body"),
            _ => (DeviceConnectState.Ok, "common.device.ok.title", "unlock.connect.ok.body"),
        };
        panel.StatusTitle = strings.Get(title);
        panel.StatusBody = strings.Format(body, "mode", "Recovery");
        panel.StatusCaution = state.EndsWith("caution", StringComparison.Ordinal) ? strings.Get("common.device.flashincomplete.body") : null;
        if (state == "checking")
        {
            ViewModel.Primary = new BottomBarButton(strings.Get("common.device.cancel"), ViewModel.Press());
            panel.Loaded += (_, _) => panel.FocusStatus();
        }

        Body.Children.Add(panel);
    }

    private void ShowRun(string state)
    {
        var line = new StatusLine
        {
            ReservedTexts = ["한 줄\n두 줄\n세 줄까지 쓰는 화면이 있으면 자리를 잡아 둔다."],
        };
        Bind(line, StatusLine.TextProperty, nameof(SceneViewModel.LineText));
        Bind(line, StatusLine.KindProperty, nameof(SceneViewModel.LineKind));
        var layout = new RunLayout { Header = line, Log = new LogView { Lines = ViewModel.Lines } };
        layout.SetBinding(RunLayout.ViewportHeightProperty, new Binding { Source = BodyScroller, Path = new PropertyPath("ViewportHeight") });
        Body.Children.Add(layout);

        if (state is "reserved" or "footer")
        {
            ViewModel.LineKind = StatusLineKind.Failed;
            ViewModel.LineText = "EFS를 업로드하지 못했습니다.\nUSB 케이블을 확인한 후 다시 시도해 주세요.";
            foreach (var level in Enum.GetValues<LogLevel>())
            {
                ViewModel.Lines.Add(new LogLine(LogLineKind.Command, LogLevel.Normal, "adb shell su -c id"));
                ViewModel.Lines.Add(new LogLine(LogLineKind.Output, level, $"출력 {level}\n둘째 줄"));
                ViewModel.Lines.Add(new LogLine(LogLineKind.Verdict, level, null, "common.status.done"));
            }

            if (state == "footer")
            {
                line.AppendedText = App.Current.Strings.Get("common.run.historyunsaved.body");
                line.LinkText = "로그 전체 보기";
                layout.Footer = new StatusCard { Kind = StatusCardKind.Neutral, Title = "다음에 할 일", Body = "카드가 있으면 로그 상자가 줄어든다." };
            }

            return;
        }

        _ = ViewModel.RunAsync(state);

        void Bind(FrameworkElement target, DependencyProperty property, string path) =>
            target.SetBinding(property, new Binding { Source = ViewModel, Path = new PropertyPath(path), Mode = BindingMode.OneWay });
    }

    private void ShowSteps(string state)
    {
        (ViewModel.CurrentStep, ViewModel.Steps) = state switch
        {
            "todo" => (1, SceneViewModel.MakeSteps()),
            "mixed" => (4, SceneViewModel.MakeSteps(
                WizardStepState.Skipped, WizardStepState.Done, WizardStepState.Partial, WizardStepState.Done, WizardStepState.Failed)),
            _ => (0, SceneViewModel.MakeSteps(
                WizardStepState.Done, WizardStepState.Done, WizardStepState.Partial, WizardStepState.Skipped, WizardStepState.Failed)),
        };
    }

    private void ShowBar(string state)
    {
        var strings = App.Current.Strings;
        BottomBarButton Button(string text, bool isAccent = false, bool canExecute = true, bool isBusy = false) =>
            new(text, ViewModel.Press(canExecute), isAccent, isBusy);

        var count = new TextBlock();
        count.SetBinding(TextBlock.TextProperty, new Binding { Source = ViewModel, Path = new PropertyPath(nameof(SceneViewModel.Presses)), Mode = BindingMode.OneWay });
        Body.Children.Add(count);
        switch (state)
        {
            case "main":
                (ViewModel.Secondary, ViewModel.Primary) = (null, null);
                break;
            case "three":
                ViewModel.Tertiary = Button("건너뛰기");
                break;
            case "disabled":
                ViewModel.Primary = Button("다음", isAccent: true, canExecute: false);
                break;
            case "consent" or "consent-body":
                ViewModel.ConsentText = "모든 데이터가 초기화되는 것에 동의합니다.";
                ViewModel.MovesConsentToBody = state == "consent-body";
                var inBody = new CheckBox { Content = "본문으로 옮긴 동의", VerticalAlignment = VerticalAlignment.Bottom };
                inBody.SetBinding(VisibilityProperty, new Binding { Source = Bar, Path = new PropertyPath("IsConsentInBody") });
                Body.Children.Add(inBody);
                break;
            case "status":
                ViewModel.StatusText = strings.Get("common.status.stopping");
                ViewModel.Secondary = null;
                break;
            case "status-long":
                ViewModel.Tertiary = Button("다시 업로드");
                ViewModel.StatusText = strings.Get("common.link.failed") + "\n" + strings.Get("common.run.historyunsaved.body");
                break;
            case "content":
                ViewModel.StatusContent = "페이지가 그리는 내용";
                break;
            case "busy":
                (ViewModel.Secondary, ViewModel.Primary) = (null, Button("새로고침", isAccent: true, canExecute: false, isBusy: true));
                break;
            case "long":
                ViewModel.Secondary = Button("Cancel permission check");
                ViewModel.Primary = Button("Restart the device to Android and check it", isAccent: true);
                break;
            default:
                ViewModel.ShowMain = false;
                (ViewModel.StatusKind, ViewModel.StatusText, ViewModel.Progress) = state switch
                {
                    "progress" => (StatusLineKind.Running, "ADB 설치 중... (2/5)", new BottomBarProgress(0.4)),
                    "progress-error" => (StatusLineKind.Failed, "설치하지 못한 항목이 있습니다.", new BottomBarProgress(0.6, BottomBarProgressState.Error)),
                    _ => (StatusLineKind.Warning, "설치를 취소했습니다.", new BottomBarProgress(0.6, BottomBarProgressState.Paused)),
                };
                ViewModel.Secondary = state == "progress" ? null : ViewModel.Secondary;
                break;
        }
    }

    private void ShowProfile(bool isVertical)
    {
        ViewModel.Subtitle = "1. 안내";
        ViewModel.Secondary = new BottomBarButton("건너뛰기", ViewModel.Press());
        var card = new ProfileCard { VerticalAlignment = VerticalAlignment.Bottom };
        if (isVertical)
        {
            // 메인의 카드는 폭 284이고 이 틀의 본문보다 높아 따로 띄운다.
            card.Width = 284;
            card.HorizontalAlignment = HorizontalAlignment.Left;
            Header.Visibility = Visibility.Collapsed;
        }
        else
        {
            card.Orientation = Orientation.Horizontal;
        }

        Body.Children.Add(card);
        _ = App.Current.Profile.EnterAsync();
    }

    private void ShowList(string name)
    {
        var list = new StackPanel { Spacing = 8 };
        Body.Children.Add(list);
        switch (name)
        {
            case "cards":
                foreach (var kind in Enum.GetValues<StatusCardKind>())
                {
                    list.Children.Add(new StatusCard { Kind = kind, Title = $"{kind} 카드", Body = "설명 문구입니다.\n둘째 줄입니다." });
                }

                list.Children.Add(new StatusCard
                {
                    Kind = StatusCardKind.Failed,
                    Title = "루트 권한이 확인되지 않음",
                    Body = "링크와 주의가 있는 카드입니다.",
                    Caution = "플래싱이 끝나지 않은 기기입니다.",
                    Link = new StatusLink("common.link.magiskroot", "urls.magiskRootGuide"),
                });
                list.Children.Add(new StatusCard
                {
                    Kind = StatusCardKind.Done, Height = 104, Title = "높이를 정한 카드", Body = string.Join('\n', Enumerable.Range(1, 6).Select(line => $"{line}째 줄")),
                });
                break;
            case "lines":
                foreach (var kind in Enum.GetValues<StatusLineKind>())
                {
                    list.Children.Add(new StatusLine { Kind = kind, Text = $"{kind} 상태 줄\n둘째 줄입니다." });
                }

                list.Children.Add(new StatusLine { Kind = StatusLineKind.Warning, Text = "링크가 있는 줄입니다.", LinkText = "로그 전체 보기" });
                break;
            case "links":
                list.Children.Add(new ExternalLink { TextKey = "common.link.magiskroot", UrlKey = "urls.guide" });
                list.Children.Add(new ExternalLink { TextKey = "common.link.magiskroot", UrlKey = "urls.magiskRootGuide" });
                list.Children.Add(new ExternalLink { TextKey = "common.profile.repo", UrlKey = "urls.guide", Appearance = ExternalLinkAppearance.SmallLink });
                list.Children.Add(new ExternalLink
                {
                    TextKey = "common.link.magiskroot", UrlKey = "urls.guide", Appearance = ExternalLinkAppearance.Button, Width = 163, BoxHeight = 36, HorizontalAlignment = HorizontalAlignment.Left,
                });
                list.Children.Add(new ExternalLink { Text = "주소가 없어 보이면 안 되는 링크", UrlKey = "urls.omdGuide" });
                var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                icons.Children.Add(new IconButton { Glyph = "", Label = "작업 기록" });
                icons.Children.Add(new IconButton { Glyph = "", Label = "설정" });
                icons.Children.Add(new IconButton { Glyph = "", Label = "복사", Style = (Style)Application.Current.Resources["SubtleIconButtonStyle"] });
                list.Children.Add(icons);
                break;
            case "files":
                foreach (var state in Enum.GetValues<FileCheckState>())
                {
                    var row = new FilePickerRow
                    {
                        Label = "파일",
                        Path = state == FileCheckState.None ? string.Empty : @"C:\Firmware\init_boot_X-FLASH-ALL-C93B.img",
                        CheckState = state,
                        CheckText = state == FileCheckState.None ? string.Empty : $"{state} 검사 결과",
                    };
                    row.BrowseCommand = new AsyncRelayCommand(async () =>
                        row.Path = await App.Current.Desktop.PickFileAsync(".img", ".sin") ?? row.Path);
                    row.DropCommand = new RelayCommand<string>(path => row.Path = path ?? string.Empty);
                    list.Children.Add(row);
                }

                break;
            case "texts":
                list.Children.Add(new NoticeBar { Text = "ADB를 찾을 수 없습니다.\n필수 프로그램 설치에서 확인해 주세요.", LinkText = "필수 프로그램 설치" });
                list.Children.Add(new NoticeBar { Text = "주의 막대입니다.", Severity = InfoBarSeverity.Warning });
                list.Children.Add(new CommandBox { Text = "adb shell sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh" });
                var clicked = new TextBlock { Text = "누른 링크 없음" };
                var linked = new LinkedText { TextKey = "tools.restore.desc" };
                linked.Links.Add(new LinkPart { Name = "unroot", TextKey = "tools.restore.link.unroot", Command = new RelayCommand(() => clicked.Text = "unroot") });
                linked.Links.Add(new LinkPart { Name = "flash", TextKey = "tools.restore.link.flash", Command = new RelayCommand(() => clicked.Text = "flash") });
                list.Children.Add(linked);
                list.Children.Add(clicked);
                list.Children.Add(new GuideList { IsNumbered = true, Items = ["첫째 순서입니다.", "길어서 줄이 바뀌는 둘째 순서입니다. " + new string('가', 60), "셋째 순서입니다."] });
                list.Children.Add(new GuideList { Items = ["USB 케이블로 연결되어 있는지 확인", "USB 디버깅을 허용했는지 확인"] });
                break;
            case "features":
                var opened = new TextBlock { Text = "연 항목 없음" };
                var features = new FeatureList { Width = 220, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = new[] { "업데이트 후 최적화", "수동 업데이트 준비", "열리지 않는 항목", "APK 설치" } };
                features.Current = "업데이트 후 최적화";
                features.OpenCommand = new RelayCommand<object>(item =>
                {
                    opened.Text = $"{opened.Text} / {item}";
                    if (item is not "열리지 않는 항목")
                    {
                        features.Current = item;
                    }
                });
                list.Children.Add(features);
                list.Children.Add(opened);
                break;
            case "choices":
                var cards = new Grid { ColumnSpacing = 12 };
                foreach (var (title, column) in new[] { ("init_boot", 0), ("boot", 1) })
                {
                    cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var text = new StackPanel { Spacing = 4 };
                    text.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
                    text.Children.Add(new TextBlock { Text = "Xperia 10 VII 이후 기종은 이 파티션을 고릅니다.", TextWrapping = TextWrapping.Wrap });
                    var card = new RadioButton { Content = text, GroupName = "choice", IsChecked = column == 0, Style = (Style)Application.Current.Resources["ChoiceCardStyle"] };
                    Grid.SetColumn(card, column);
                    cards.Children.Add(card);
                }

                list.Children.Add(cards);
                list.Children.Add(new RadioButton { Content = "쓸 수 없는 카드", IsChecked = true, IsEnabled = false, GroupName = "off", Style = (Style)Application.Current.Resources["ChoiceCardStyle"] });
                break;
        }
    }
}
