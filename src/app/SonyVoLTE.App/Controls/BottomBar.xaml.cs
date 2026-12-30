using System.ComponentModel;
using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using VirtualKey = Windows.System.VirtualKey;

namespace SonyVoLTE.App.Controls;

/// <summary>하단 버튼 줄(STYLE_GUIDE '버튼', '줄어든 창'). 페이지의 뷰 모델이 준 <see cref="Source"/>를 그대로 보인다.</summary>
public sealed partial class BottomBar : UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(IBottomBarSource), typeof(BottomBar), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty MainCommandProperty = DependencyProperty.Register(
        nameof(MainCommand), typeof(ICommand), typeof(BottomBar), new PropertyMetadata(null, OnMainCommandChanged));

    public static readonly DependencyProperty StatusTemplateProperty = DependencyProperty.Register(
        nameof(StatusTemplate), typeof(DataTemplate), typeof(BottomBar), new PropertyMetadata(null));

    public static readonly DependencyProperty IsConsentInBodyProperty = DependencyProperty.Register(
        nameof(IsConsentInBody), typeof(bool), typeof(BottomBar), new PropertyMetadata(false));

    private readonly InputGuard _guard = new(TimeProvider.System);
    private bool _isRaised;
    private bool _isUpdating;
    private Page? _page;

    public BottomBar()
    {
        InitializeComponent();
        Root.RaisedChanged += OnRaisedChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public IBottomBarSource? Source
    {
        get => (IBottomBarSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public ICommand? MainCommand
    {
        get => (ICommand?)GetValue(MainCommandProperty);
        set => SetValue(MainCommandProperty, value);
    }

    /// <summary><see cref="IBottomBarSource.StatusContent"/>를 그리는 틀.</summary>
    public DataTemplate? StatusTemplate
    {
        get => (DataTemplate?)GetValue(StatusTemplateProperty);
        set => SetValue(StatusTemplateProperty, value);
    }

    /// <summary>동의 체크박스를 페이지가 본문 끝에 보여야 한다.</summary>
    public bool IsConsentInBody
    {
        get => (bool)GetValue(IsConsentInBodyProperty);
        private set => SetValue(IsConsentInBodyProperty, value);
    }

    /// <summary>동의 체크박스를 설명하는 본문. 화면 읽기 프로그램이 함께 읽는다.</summary>
    public UIElement? ConsentDescription
    {
        get => AutomationProperties.GetDescribedBy(ConsentCheck).OfType<UIElement>().FirstOrDefault();
        set
        {
            var described = AutomationProperties.GetDescribedBy(ConsentCheck);
            described.Clear();
            if (value is not null)
            {
                described.Add(value);
            }
        }
    }

    /// <summary><see cref="ConsentDescription"/>에 이어 읽을 본문을 더한다.</summary>
    public void AddConsentDescription(UIElement element) => AutomationProperties.GetDescribedBy(ConsentCheck).Add(element);

    public bool IsPrimaryFocused => PrimarySlot.FocusState != FocusState.Unfocused;

    /// <summary>주 동작 버튼에 포커스를 준다. 누를 수 없으면 메인에 준다.</summary>
    public void FocusPrimary()
    {
        if (PrimarySlot.Visibility == Visibility.Collapsed || !PrimarySlot.Focus(FocusState.Programmatic))
        {
            MainButton.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>동의 체크박스에 포커스를 준다. 본문으로 옮겼으면 false.</summary>
    public bool FocusConsent()
    {
        // 체크박스를 방금 보였으면 놓일 자리가 아직 정해지지 않았다.
        Root.UpdateLayout();
        ShowConsentPlace();
        return Source?.ConsentText is not null && !IsConsentInBody && ConsentCheck.Focus(FocusState.Programmatic);
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var bar = (BottomBar)sender;
        bar.Detach((IBottomBarSource?)e.OldValue);
        if (bar.IsLoaded)
        {
            bar.Attach();
        }
    }

    private static void OnMainCommandChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var bar = (BottomBar)sender;
        if (e.OldValue is ICommand old)
        {
            old.CanExecuteChanged -= bar.OnMainCanExecuteChanged;
        }

        if (e.NewValue is ICommand command)
        {
            command.CanExecuteChanged += bar.OnMainCanExecuteChanged;
        }

        bar.ShowMainEnabled();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
        DependencyObject? parent = this;
        while (parent is not null and not Page)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }

        _page = parent as Page;
        if (_page is not null)
        {
            _page.KeyDown += OnPageKeyDown;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Detach(Source);
        TertiarySlot.Data = SecondarySlot.Data = PrimarySlot.Data = null;
        if (_page is not null)
        {
            _page.KeyDown -= OnPageKeyDown;
            _page = null;
        }
    }

    private void Attach()
    {
        Detach(Source);
        if (Source is { } source)
        {
            source.PropertyChanged += OnSourcePropertyChanged;
            source.AutoSwitching += OnAutoSwitching;
        }

        Update();
    }

    private void Detach(IBottomBarSource? source)
    {
        if (source is not null)
        {
            source.PropertyChanged -= OnSourcePropertyChanged;
            source.AutoSwitching -= OnAutoSwitching;
        }
    }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void OnAutoSwitching(object? sender, EventArgs e) => _guard.Block();

    private void Update()
    {
        var source = Source;
        _isUpdating = true;
        MainButton.Visibility = Show(source?.ShowMain ?? false);
        TertiarySlot.Data = source?.Tertiary;
        SecondarySlot.Data = source?.Secondary;
        PrimarySlot.Data = source?.Primary;

        // 진행 표시, 동의, 페이지의 내용, 문구 순서로 하나만 보인다.
        var progress = source?.Progress;
        var consent = progress is null ? source?.ConsentText : null;
        var custom = progress is null && consent is null ? source?.StatusContent : null;
        var text = consent is null && custom is null ? source?.StatusText : null;

        TextArea.Visibility = Show(progress is not null || !string.IsNullOrEmpty(text));
        ConsentCheck.Visibility = Show(consent is not null);
        CustomStatus.Visibility = Show(custom is not null);
        StatusArea.Visibility = Show(
            TextArea.Visibility == Visibility.Visible || consent is not null || custom is not null);

        CustomStatus.Content = custom;
        ConsentLabel.Text = consent ?? string.Empty;
        ConsentCheck.IsChecked = source?.IsConsentChecked ?? false;
        ShowText(text, source?.StatusKind, progress);

        Root.StatusLabel = consent is not null ? ConsentLabel : custom is null ? StatusLabel : null;
        Root.HidesRaisedStatus = consent is not null && source!.MovesConsentToBody;
        Root.FillsStatus = progress is not null;
        Root.InvalidateMeasure();
        ShowConsentPlace();
        _isUpdating = false;
    }

    private void ShowText(string? text, StatusLineKind? kind, BottomBarProgress? progress)
    {
        // 상태 자리에서는 문구의 줄바꿈을 공백으로 잇는다(STYLE_GUIDE '문구').
        var shown = (text ?? string.Empty).Replace('\n', ' ');
        if (StatusLabel.Text != shown)
        {
            StatusLabel.Text = shown;
            if (shown.Length > 0)
            {
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LiveRegion.Announce(StatusLabel));
            }
        }

        StatusGlyph.Visibility = Show(kind is not null);
        StatusGlyph.Kind = kind ?? StatusLineKind.Waiting;
        VisualStateManager.GoToState(this, progress is null ? "Hint" : "Progress", false);

        ProgressLine.Visibility = Show(progress is not null);
        if (progress is not null)
        {
            ProgressLine.Value = progress.Value;
            ProgressLine.ShowError = progress.State == BottomBarProgressState.Error;
            ProgressLine.ShowPaused = progress.State == BottomBarProgressState.Paused;
            AutomationProperties.SetName(ProgressLine, shown);
        }
    }

    private void OnRaisedChanged(bool isRaised)
    {
        // 배치하는 중에는 속성을 바꾸지 않는다.
        _isRaised = isRaised;
        DispatcherQueue.TryEnqueue(ShowConsentPlace);
    }

    /// <summary>본문으로 옮긴 체크박스는 폭을 다시 재야 하므로 접지 않고 보이지도 눌리지도 않게 둔다.</summary>
    private void ShowConsentPlace()
    {
        var isInBody = _isRaised && Source is { ConsentText: not null, MovesConsentToBody: true, Progress: null };
        IsConsentInBody = isInBody;
        ConsentCheck.IsTabStop = ConsentCheck.IsHitTestVisible = !isInBody;
        ConsentCheck.Opacity = isInBody ? 0 : 1;
        var view = isInBody ? AccessibilityView.Raw : AccessibilityView.Content;
        AutomationProperties.SetAccessibilityView(ConsentCheck, view);
        AutomationProperties.SetAccessibilityView(ConsentLabel, view);
    }

    private void OnConsentChanged(object sender, RoutedEventArgs e)
    {
        if (!_isUpdating && Source is { } source)
        {
            source.IsConsentChecked = ConsentCheck.IsChecked == true;
        }
    }

    private void OnMainCanExecuteChanged(object? sender, EventArgs e) => ShowMainEnabled();

    private void ShowMainEnabled() => MainButton.IsEnabled = MainCommand?.CanExecute(null) ?? false;

    private void OnMainClick(object sender, RoutedEventArgs e)
    {
        if (!_guard.IsBlocked && MainCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private void OnSlotClick(object sender, RoutedEventArgs e)
    {
        if (!_guard.IsBlocked)
        {
            ((BottomBarSlot)sender).Run();
        }
    }

    /// <summary>포커스가 있는 컨트롤이 쓰지 않은 <c>Enter</c>를 주 동작에 잇는다. 대화상자에서 올라온 입력은 제외한다.</summary>
    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e is { Key: VirtualKey.Enter, Handled: false }
            && e.OriginalSource is not Control { IsEnabled: false }
            && !App.Current.Dialogs.IsOpen
            && PrimarySlot.Data is { IsAccent: true })
        {
            e.Handled = true;
            if (!_guard.IsBlocked)
            {
                PrimarySlot.Run();
            }
        }
    }

    private static Visibility Show(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;
}
