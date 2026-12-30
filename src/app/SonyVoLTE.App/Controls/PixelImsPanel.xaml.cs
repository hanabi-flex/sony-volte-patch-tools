using System.ComponentModel;
using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>Pixel IMS 설정의 본문(<c>V03-04-029</c>, <c>V05-01-012</c>).</summary>
public sealed partial class PixelImsPanel : UserControl
{
    /// <summary>카드 두 장을 나란히 둘 수 있는 폭.</summary>
    private const double TwoColumnWidth = 560;

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(PixelImsPanelViewModel), typeof(PixelImsPanel), new PropertyMetadata(null));

    private readonly InputGuard _guard = new(TimeProvider.System);
    private readonly Dictionary<StatusLabel, string> _shownKeys = [];
    private bool _isUpdateQueued;
    private bool _isRunning;

    // 버튼이 비활성이 되어 잃은 포커스를 다시 켜질 때 돌려준다. 그사이 사용자가 포커스를 옮겼으면 그대로 둔다.
    private bool _returnsFocus;
    private object? _landed;

    public PixelImsPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Strings Strings { get; } = App.Current.Strings;

    public PixelImsPanelViewModel ViewModel
    {
        get => (PixelImsPanelViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>설치 및 활성화를 강조 버튼으로 둔다. 하단에 강조 버튼이 있는 페이지는 false다.</summary>
    public bool IsSetupAccent { get; set; }

    private ICommand Command => ViewModel.IsRunning ? ViewModel.StopCommand : ViewModel.SetupCommand;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.SetupCommand.CanExecuteChanged += OnCanExecuteChanged;
        ViewModel.StopCommand.CanExecuteChanged += OnCanExecuteChanged;
        _isRunning = ViewModel.IsRunning;
        ShowButton();
        ShowError();
        ShowRows();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.SetupCommand.CanExecuteChanged -= OnCanExecuteChanged;
        ViewModel.StopCommand.CanExecuteChanged -= OnCanExecuteChanged;
        _returnsFocus = false;
        _landed = null;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        ShowError();
        ShowRows();
        QueueButton();
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e) => QueueButton();

    // 설치 및 활성화가 중지로 바뀌는 사이에 잠깐 비활성이 되면 포커스를 잃는다. 바뀐 뒤의 상태만 보인다.
    private void QueueButton()
    {
        if (!_isUpdateQueued)
        {
            _isUpdateQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _isUpdateQueued = false;
                ShowButton();
            });
        }
    }

    private void ShowButton()
    {
        if (_isRunning != ViewModel.IsRunning)
        {
            _isRunning = ViewModel.IsRunning;
            _guard.Block();
        }

        SetupButton.Content = Strings.Get(_isRunning ? "common.button.stop" : "common.pixelims.button.setup");
        SetupButton.Style = (Style)Application.Current.Resources[
            IsSetupAccent && !_isRunning ? "AccentButtonStyle" : "DefaultButtonStyle"];
        var canExecute = Command.CanExecute(null);
        var losesFocus = !canExecute && SetupButton.FocusState != FocusState.Unfocused;
        SetupButton.IsEnabled = canExecute;
        if (losesFocus)
        {
            _returnsFocus = true;
            _landed = null;

            // 포커스는 버튼이 비활성으로 그려진 뒤에 옮겨 간다.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _landed = FocusedElement);
        }
        else if (canExecute && _returnsFocus)
        {
            var isMoved = FocusedElement is { } focused && !focused.Equals(_landed);
            _returnsFocus = false;
            _landed = null;
            if (!isMoved && !App.Current.Dialogs.IsOpen)
            {
                SetupButton.Focus(FocusState.Programmatic);
            }
        }
    }

    private object? FocusedElement => XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot);

    private void OnSetupClick(object sender, RoutedEventArgs e)
    {
        if (!_guard.IsBlocked && Command.CanExecute(null))
        {
            Command.Execute(null);
        }
    }

    private void ShowError()
    {
        if (ErrorLabel.Text != (ViewModel.ErrorText ?? string.Empty))
        {
            ErrorLabel.Text = ViewModel.ErrorText ?? string.Empty;
            ErrorLine.Visibility = ViewModel.ErrorText is null ? Visibility.Collapsed : Visibility.Visible;
            LiveRegion.Announce(ErrorLabel);
            if (ViewModel.ErrorText is not null)
            {
                // 기본 창에서도 본문이 넘쳐 아래로 밀릴 수 있다.
                Scrolling.Show(ErrorLine);
            }
        }
    }

    private void ShowRows()
    {
        ShowRow(ShizukuApp, "common.pixelims.row.shizuku", ViewModel.ShizukuApp);
        ShowRow(ShizukuService, "common.pixelims.row.service", ViewModel.ShizukuService);
        ShowRow(PixelImsApp, "common.pixelims.row.app", ViewModel.PixelImsApp);
    }

    /// <summary>행의 상태가 바뀔 때만 읽는다. 내려받는 비율과 언어만 바뀌면 읽지 않는다.</summary>
    private void ShowRow(StatusLabel label, string nameKey, PixelImsRow row)
    {
        label.Kind = row.Kind;
        label.Text = row.Text;
        AutomationProperties.SetName(label, $"{Strings.Get(nameKey)}, {row.Text}");
        if (_shownKeys.GetValueOrDefault(label) != row.Key)
        {
            // 처음 보일 때와 숨어 있는 동안에는 읽지 않는다.
            var isChanged = _shownKeys.ContainsKey(label) && ActualHeight > 0;
            _shownKeys[label] = row.Key;
            if (isChanged)
            {
                LiveRegion.Announce(label);
            }
        }
    }

    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= TwoColumnWidth * Scrolling.TextScale;
        PhoneColumn.Width = new GridLength(isWide ? 1 : 0, GridUnitType.Star);
        Grid.SetColumn(PhoneCard, isWide ? 1 : 0);
        Grid.SetRow(PhoneCard, isWide ? 0 : 1);
        Cards.ColumnSpacing = isWide ? 12 : 0;
        PhoneCard.Margin = new Thickness(0, isWide ? 0 : 12, 0, 0);
    }

    private IReadOnlyList<string> PhoneSteps(string locale) =>
        [Strings.Get("common.pixelims.phone.step1"), Strings.Get("common.pixelims.phone.step2")];
}
