using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.App.Controls;

/// <summary>EFS 프로필 카드(STYLE_GUIDE '프로필 카드'). 메인은 세로, EFS 패치는 가로로 둔다.</summary>
public sealed partial class ProfileCard : UserControl
{
    private const double NarrowWidth = 480;

    private Orientation _orientation = Orientation.Vertical;
    private bool _isShowingChannel;
    private bool _wasUpdating;

    // 포커스가 있던 버튼이 없어지면 WinUI가 곧바로 다른 곳으로 옮기고 이벤트는 나중에 준다. 그래서 직전 상태가 남는다.
    private bool _hasFocus;

    public ProfileCard()
    {
        InitializeComponent();
        GotFocus += (_, _) => _hasFocus = true;
        LostFocus += (_, _) => _hasFocus = false;
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += OnViewModelChanged;
            _wasUpdating = ViewModel.IsUpdating;
            Show();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public ProfileCardViewModel ViewModel { get; } = App.Current.Profile;

    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            _orientation = value;
            ShowLayout(ActualWidth);

            // 세로 카드의 업데이트는 그 자리의 주 동작이고, 가로 카드가 있는 화면의 주 동작은 하단의 '다음'이다.
            UpdateButton.Style = (Style)Application.Current.Resources[
                value == Orientation.Vertical ? "AccentButtonStyle" : "DefaultButtonStyle"];
        }
    }

    private static Visibility When(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    private Visibility Unless(bool isHidden) => When(!isHidden);

    private static Visibility WhenAny(string? text) => When(!string.IsNullOrEmpty(text));

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) => Show();

    private void Show()
    {
        _isShowingChannel = true;
        ChannelSelector.SelectedIndex = ViewModel.ChannelIndex;
        _isShowingChannel = false;

        StatusGlyph.Kind = ViewModel.Status?.Kind switch
        {
            ProfileStatusKind.Success => StatusLineKind.Done,
            ProfileStatusKind.Warning => StatusLineKind.Warning,
            ProfileStatusKind.Error => StatusLineKind.Failed,
            _ => StatusLineKind.Waiting,
        };
        // x:Bind 함수는 인자가 null로 바뀌면 다시 계산하지 않으므로 여기서 정한다.
        StatusBox.Visibility = WhenAny(ViewModel.StatusText);
        StatusDetailLabel.Text = ViewModel.StatusDetail ?? string.Empty;
        StatusDetailLabel.Visibility = WhenAny(ViewModel.StatusDetail);
        var isInline = _orientation == Orientation.Horizontal && ViewModel.StatusDetail is not null && ActualWidth >= NarrowWidth;
        StatusTexts.Orientation = isInline ? Orientation.Horizontal : Orientation.Vertical;
        StatusTexts.Spacing = isInline ? 8 : 0;
        SetLive(StatusLabel, ViewModel.StatusText ?? string.Empty);
        SetLive(StageLabel, ViewModel.StageText);
        MoveFocus();
    }

    private void SetLive(TextBlock label, string text)
    {
        if (label.Text == text)
        {
            return;
        }

        label.Text = text;
        if (text.Length > 0)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LiveRegion.Announce(label));
        }
    }

    /// <summary>업데이트를 시작하거나 끝내 누른 버튼이 없어지면 그 자리에 나온 버튼으로 포커스를 옮긴다.</summary>
    /// <summary>업데이트 버튼에 포커스를 준다. 비활성이면 업데이트 확인으로 간다.</summary>
    public void FocusUpdate()
    {
        if (!UpdateButton.Focus(FocusState.Programmatic))
        {
            CheckButton.Focus(FocusState.Programmatic);
        }
    }

    private void MoveFocus()
    {
        if (_wasUpdating == ViewModel.IsUpdating)
        {
            return;
        }

        _wasUpdating = ViewModel.IsUpdating;
        if (!_hasFocus)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_wasUpdating)
            {
                CancelButton.Focus(FocusState.Programmatic);
            }
            else if (!UpdateButton.Focus(FocusState.Programmatic))
            {
                CheckButton.Focus(FocusState.Programmatic);
            }
        });
    }

    private async void OnChannelSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_isShowingChannel && IsLoaded && ChannelSelector.SelectedIndex >= 0)
        {
            await ViewModel.SelectChannelAsync((PatchChannel)ChannelSelector.SelectedIndex);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ShowLayout(e.NewSize.Width);

    private void ShowLayout(double width)
    {
        var state = _orientation == Orientation.Vertical ? "Vertical" : width is > 0 and < NarrowWidth ? "HorizontalNarrow" : "Horizontal";
        VisualStateManager.GoToState(this, state, false);
        if (_orientation == Orientation.Horizontal)
        {
            StatusScroller.MaxHeight = double.PositiveInfinity;
        }
    }

    private void OnReserveSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_orientation == Orientation.Vertical)
        {
            StatusScroller.MaxHeight = e.NewSize.Height;
        }
    }

    /// <summary>넘칠 때만 Tab으로 들어가 화살표로 스크롤할 수 있게 한다.</summary>
    private void OnStatusSizeChanged(object sender, SizeChangedEventArgs e) =>
        StatusScroller.IsTabStop = StatusScroller.ScrollableHeight > 0;
}
