using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SonyVoLTE.App.Controls;

/// <summary>
/// 고른 항목의 기능을 여는 목록(STYLE_GUIDE '기능 목록'). 화살표는 포커스만 옮기고 클릭, <c>Enter</c>, <c>Space</c>로 연다.
/// 선택 표시는 항상 <see cref="Current"/>를 따르므로 이동을 묻는 동안과 거절된 뒤에도 바뀌지 않는다.
/// </summary>
public sealed partial class FeatureList : ListView
{
    public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(
        nameof(Current), typeof(object), typeof(FeatureList), new PropertyMetadata(null, OnCurrentChanged));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(
        nameof(OpenCommand), typeof(ICommand), typeof(FeatureList), new PropertyMetadata(null));

    // Enter와 클릭은 선택과 누름을 함께 알린다. 한 번만 연다.
    private object? _requested;

    public FeatureList()
    {
        // 파생 클래스에는 기본 스타일이 붙지 않으므로 직접 지정한다.
        Style = (Style)Application.Current.Resources["FeatureListStyle"];
        SelectionChanged += (_, _) =>
        {
            var chosen = SelectedItem;
            ShowCurrent();
            Request(chosen);
        };
        ItemClick += (_, e) => Request(e.ClickedItem);
    }

    /// <summary>지금 열려 있는 기능.</summary>
    public object? Current
    {
        get => GetValue(CurrentProperty);
        set => SetValue(CurrentProperty, value);
    }

    /// <summary>열려는 항목을 인수로 부른다. 열었으면 <see cref="Current"/>를 바꾼다.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    private static void OnCurrentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((FeatureList)sender).ShowCurrent();

    protected override void OnItemsChanged(object e)
    {
        base.OnItemsChanged(e);
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (!Equals(SelectedItem, Current))
        {
            SelectedItem = Current;
        }
    }

    private void Request(object? item)
    {
        if (item is null || Equals(item, Current) || Equals(item, _requested))
        {
            return;
        }

        _requested = item;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _requested = null;
            if (!Equals(item, Current) && OpenCommand?.CanExecute(item) == true)
            {
                OpenCommand.Execute(item);
            }
        });
    }
}
