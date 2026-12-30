using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>VoLTE 패치의 단계 목록(STYLE_GUIDE '단계 목록').</summary>
public sealed partial class StepList : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IReadOnlyList<WizardStepItem>), typeof(StepList), new PropertyMetadata(null, OnItemsChanged));

    public static readonly DependencyProperty CurrentIndexProperty = DependencyProperty.Register(
        nameof(CurrentIndex), typeof(int), typeof(StepList), new PropertyMetadata(0, OnCurrentIndexChanged));

    private readonly Strings _strings = App.Current.Strings;

    public StepList()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _strings.PropertyChanged += OnLanguageChanged;
            Show();
        };
        Unloaded += (_, _) => _strings.PropertyChanged -= OnLanguageChanged;
        SizeChanged += (_, _) => ShowCurrent();
    }

    public IReadOnlyList<WizardStepItem>? ItemsSource
    {
        get => (IReadOnlyList<WizardStepItem>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>1부터 센 현재 단계. 결과 화면처럼 현재 단계가 없으면 0이다. 누른 항목으로 바뀌지 않는다.</summary>
    public int CurrentIndex
    {
        get => (int)GetValue(CurrentIndexProperty);
        set => SetValue(CurrentIndexProperty, value);
    }

    /// <summary>누른 단계의 번호를 받는다. 현재 단계를 눌러도 부른다.</summary>
    public ICommand? ItemCommand { get; set; }

    private static void OnItemsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((StepList)sender).Show();

    private static void OnCurrentIndexChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ((StepList)sender).Show();
        ((StepList)sender).ShowCurrent();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Show();

    /// <summary>항목을 새로 만들지 않고 값만 바꿔 포커스를 지킨다.</summary>
    private void Show()
    {
        var steps = ItemsSource ?? [];
        while (Items.Children.Count > steps.Count)
        {
            Items.Children.RemoveAt(Items.Children.Count - 1);
        }

        while (Items.Children.Count < steps.Count)
        {
            var added = new StepButton();
            added.Click += OnClick;
            Items.Children.Add(added);
        }

        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var button = (StepButton)Items.Children[index];
            button.Tag = step.Number;
            button.Number = step.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            button.StepName = _strings.Get(step.NameKey);
            button.IsChecked = step.IsChecked;
            button.IsCurrent = step.Number == CurrentIndex;
            AutomationProperties.SetName(button, step.AccessibleName(_strings, button.IsCurrent));
            AutomationProperties.SetPositionInSet(button, index + 1);
            AutomationProperties.SetSizeOfSet(button, steps.Count);
        }
    }

    /// <summary>낮아진 창에서 목록이 스크롤되면 현재 단계를 보이게 한다.</summary>
    private void ShowCurrent() =>
        Current()?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });

    private StepButton? Current() => Items.Children.Cast<StepButton>().FirstOrDefault(button => button.IsCurrent);

    private void OnClick(object sender, RoutedEventArgs e) => ItemCommand?.Execute(((StepButton)sender).Tag);

    /// <summary>Tab으로 들어오면 현재 단계, 없으면 첫 단계에 멈춘다.</summary>
    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.Direction is FocusNavigationDirection.Next or FocusNavigationDirection.Previous
            && args.OldFocusedElement is not StepButton
            && Current() is { IsEnabled: true } current)
        {
            args.TrySetNewFocusedElement(current);
        }
    }
}
