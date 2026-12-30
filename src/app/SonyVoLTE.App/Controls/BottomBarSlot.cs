using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>하단 버튼 한 자리. 화면이 바뀌어도 같은 버튼을 계속 써서 포커스가 다른 곳으로 튀지 않는다.</summary>
public sealed partial class BottomBarSlot : Button
{
    private readonly ProgressRing _ring = new() { Width = 16, Height = 16, MinWidth = 0, MinHeight = 0, IsActive = false };
    private readonly TextBlock _label = new()
    {
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private BottomBarButton? _data;

    // 지금 입힌 스타일. 버튼을 숨겨도 스타일은 남는다.
    private bool _isAccent;
    private bool _isWaitingDialog;

    public BottomBarSlot()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
        Visibility = Visibility.Collapsed;

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_label, 1);
        _ring.Margin = new Thickness(0, 0, 8, 0);
        _ring.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAccessibilityView(_ring, AccessibilityView.Raw);
        content.Children.Add(_ring);
        content.Children.Add(_label);
        Content = content;
    }

    /// <summary>보일 버튼. 없으면 null.</summary>
    public BottomBarButton? Data
    {
        get => _data;
        set
        {
            if (_data is not null)
            {
                _data.Command.CanExecuteChanged -= OnCanExecuteChanged;
            }

            _data = value;
            Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (value is null)
            {
                return;
            }

            value.Command.CanExecuteChanged += OnCanExecuteChanged;
            if (_isAccent != value.IsAccent)
            {
                _isAccent = value.IsAccent;
                Style = (Style)Application.Current.Resources[value.IsAccent ? "AccentButtonStyle" : "DefaultButtonStyle"];
            }

            _label.Text = value.Text;
            _ring.IsActive = value.IsBusy;
            _ring.Visibility = value.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(this, value.Text);
            ShowEnabled();
        }
    }

    public void Run()
    {
        if (_data is { } data && data.Command.CanExecute(null))
        {
            data.Command.Execute(null);
        }
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e) => ShowEnabled();

    /// <summary>
    /// 대화상자가 떠 있는 동안에는 비활성으로 바꾸지 않는다. 바꾸면 대화상자를 연 버튼이 포커스를 잃어 닫힌 뒤 돌려받지 못한다
    /// (V08-01 '닫은 뒤'). 이때 눌러도 <see cref="Run"/>이 막는다.
    /// </summary>
    private void ShowEnabled()
    {
        var canRun = _data?.Command.CanExecute(null) ?? false;
        if (canRun || !App.Current.Dialogs.IsOpen)
        {
            // 멈추기를 기다리는 동안처럼 누른 버튼이 꺼져도 포커스가 단계 목록으로 튀지 않게 한다.
            AllowFocusWhenDisabled = !canRun && FocusState != FocusState.Unfocused;
            IsEnabled = canRun;
        }
        else if (!_isWaitingDialog)
        {
            _isWaitingDialog = true;
            _ = ShowEnabledAfterDialogAsync();
        }
    }

    private async Task ShowEnabledAfterDialogAsync()
    {
        await App.Current.Dialogs.Closed;

        // 취소했으면 대화상자를 연 명령이 끝나 다시 누를 수 있게 된 뒤에 본다.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _isWaitingDialog = false;
            ShowEnabled();
        });
    }
}
