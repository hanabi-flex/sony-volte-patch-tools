using System.Collections.Specialized;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SonyVoLTE.Core;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.App.Controls;

/// <summary>명령어와 결과를 보이는 로그 상자(STYLE_GUIDE '로그 상자').</summary>
public sealed partial class LogView : UserControl
{
    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<LogLine>), typeof(LogView), new PropertyMetadata(null, OnLinesChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(LogView), new PropertyMetadata(null));

    public static readonly DependencyProperty NormalBrushProperty = RegisterBrush(nameof(NormalBrush));
    public static readonly DependencyProperty OkBrushProperty = RegisterBrush(nameof(OkBrush));
    public static readonly DependencyProperty WarningBrushProperty = RegisterBrush(nameof(WarningBrush));
    public static readonly DependencyProperty ErrorBrushProperty = RegisterBrush(nameof(ErrorBrush));
    public static readonly DependencyProperty PrefixBrushProperty = RegisterBrush(nameof(PrefixBrush));

    // 줄이 쏟아질 때 줄마다 다시 배치하지 않게 모아서 넣는다.
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(100);

    // RichTextBlock은 줄이 늘 때마다 전체를 다시 배치한다. 나누면 줄이 수천 개여도 마지막 묶음만 다시 배치한다.
    private const int MaxBlocks = 50;

    private readonly DispatcherQueueTimer _batch;
    private INotifyCollectionChanged? _followed;
    private int _shown;
    private bool _followsEnd = true;
    private double _lastOffset;
    private bool _isRepaintQueued;
    private bool _wantsFocus;

    public LogView()
    {
        InitializeComponent();
        _batch = DispatcherQueue.CreateTimer();
        _batch.Interval = BatchInterval;
        _batch.IsRepeating = false;
        _batch.Tick += (_, _) => ShowNewLines();
        Loaded += (_, _) =>
        {
            Strings.PropertyChanged += OnLanguageChanged;
            Follow(Lines);
            Rebuild();
            if (_wantsFocus)
            {
                _wantsFocus = false;
                UpdateLayout();
                FocusByCode();
            }
        };
        Unloaded += (_, _) =>
        {
            Strings.PropertyChanged -= OnLanguageChanged;
            Follow(null);
            _batch.Stop();
        };
    }

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary><see cref="INotifyCollectionChanged"/>이면 더해지는 줄을 따라간다. 목록을 바꾸면 처음부터 다시 그린다.</summary>
    public IReadOnlyList<LogLine>? Lines
    {
        get => (IReadOnlyList<LogLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>접근성 이름. 없으면 '작업 로그'다.</summary>
    public string? Label
    {
        get => (string?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>새 줄을 따라 맨 아래로 간다. 미리보기처럼 처음부터 읽는 글이면 끈다.</summary>
    public bool AutoScroll { get; set; } = true;

    public Thickness TextPadding
    {
        get => Document.Padding;
        set => Document.Padding = value;
    }

    public Brush? NormalBrush
    {
        get => (Brush?)GetValue(NormalBrushProperty);
        set => SetValue(NormalBrushProperty, value);
    }

    public Brush? OkBrush
    {
        get => (Brush?)GetValue(OkBrushProperty);
        set => SetValue(OkBrushProperty, value);
    }

    public Brush? WarningBrush
    {
        get => (Brush?)GetValue(WarningBrushProperty);
        set => SetValue(WarningBrushProperty, value);
    }

    public Brush? ErrorBrush
    {
        get => (Brush?)GetValue(ErrorBrushProperty);
        set => SetValue(ErrorBrushProperty, value);
    }

    public Brush? PrefixBrush
    {
        get => (Brush?)GetValue(PrefixBrushProperty);
        set => SetValue(PrefixBrushProperty, value);
    }

    /// <summary>포커스를 준다. <see cref="FocusState.Programmatic"/>은 바깥 스크롤을 움직이지 않아 상태 줄이 밀리지 않는다.</summary>
    /// <returns>포커스를 받았으면 true. 화면에 올라오기 전이면 올라온 뒤에 받는다.</returns>
    public bool FocusByCode()
    {
        _wantsFocus = !IsLoaded;
        return Document.Children.LastOrDefault()?.Focus(FocusState.Programmatic) ?? false;
    }

    /// <summary>맨 아래로 가고 다시 새 줄을 따라간다. 결과 화면으로 바뀔 때 부른다.</summary>
    public void ScrollToEnd()
    {
        _followsEnd = true;
        ShowNewLines();
        Scroller.UpdateLayout();
        KeepEnd();
    }

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(LogView), new PropertyMetadata(null, static (sender, _) => ((LogView)sender).QueueRepaint()));

    private static void OnLinesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (LogView)sender;
        if (view.IsLoaded)
        {
            view.Follow(view.Lines);
            view.RestartFollowing();
            view.Rebuild();
        }
    }

    /// <summary>화면에 있는 동안에만 목록을 따라간다. 목록이 화면보다 오래 살 수 있다.</summary>
    private void Follow(IReadOnlyList<LogLine>? lines)
    {
        if (_followed is not null)
        {
            _followed.CollectionChanged -= OnCollectionChanged;
        }

        _followed = lines as INotifyCollectionChanged;
        if (_followed is not null)
        {
            _followed.CollectionChanged += OnCollectionChanged;
        }
    }

    private void RestartFollowing()
    {
        _followsEnd = true;
        _lastOffset = 0;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Rebuild();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add)
        {
            RestartFollowing();
            Rebuild();
        }
        else if (!_batch.IsRunning)
        {
            _batch.Start();
        }
    }

    private void Rebuild()
    {
        // 포커스가 있던 글을 지우면 포커스가 '중지' 같은 버튼으로 넘어가므로 다시 그린 글에 돌려준다.
        var hadFocus = Document.Children.Any(part => part.FocusState != FocusState.Unfocused);
        Document.Children.Clear();
        _shown = 0;

        // 줄이 오기 전에도 포커스를 받을 수 있게 빈 글을 하나 둔다.
        AddPart();
        ShowNewLines();
        if (hadFocus)
        {
            FocusByCode();
        }
    }

    private void ShowNewLines()
    {
        if (Lines is not { } lines || !IsLoaded)
        {
            return;
        }

        for (; _shown < lines.Count; _shown++)
        {
            var line = lines[_shown];
            if (LogFormat.NeedsBlankBefore(_shown > 0 ? lines[_shown - 1] : null, line))
            {
                Add(new Paragraph());
            }

            foreach (var text in LogFormat.Body(line, Strings))
            {
                Add(MakeParagraph(line, text));
            }
        }
    }

    private void Add(Paragraph paragraph)
    {
        if (Document.Children.LastOrDefault() is not RichTextBlock { Blocks.Count: < MaxBlocks } part)
        {
            part = AddPart();
        }

        part.Blocks.Add(paragraph);
    }

    private RichTextBlock AddPart()
    {
        var part = new RichTextBlock { Style = (Style)Application.Current.Resources["LogTextStyle"], IsTabStop = true };
        AutomationProperties.SetName(part, Label ?? Strings.Get("common.log.a11y"));
        Document.Children.Add(part);
        return part;
    }

    /// <summary>Tab으로 들어오면 맨 처음 글이 아니라 지금 보이는 마지막 글에 둔다.</summary>
    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.Direction is not (FocusNavigationDirection.Next or FocusNavigationDirection.Previous)
            || (args.OldFocusedElement is UIElement old && Document.Children.Contains(old)))
        {
            return;
        }

        var bottom = Scroller.VerticalOffset + Scroller.ViewportHeight;
        if (Document.Children.LastOrDefault(part => part.ActualOffset.Y < bottom) is { } shown)
        {
            args.TrySetNewFocusedElement(shown);
        }
    }

    private Paragraph MakeParagraph(LogLine line, string text)
    {
        var brush = BrushOf(line.Level);
        var paragraph = new Paragraph();
        if (LogFormat.PrefixKey(line.Kind) is { } key)
        {
            // 보통 줄은 줄머리만 강조하고, 성공·주의·오류 줄은 줄 전체를 같은 색으로 칠한다.
            paragraph.Inlines.Add(new Run
            {
                Text = Strings.Get(key) + " ",
                Foreground = line.Level == LogLevel.Normal ? PrefixBrush : brush,
            });
        }

        paragraph.Inlines.Add(new Run { Text = text, Foreground = brush });
        return paragraph;
    }

    private Brush? BrushOf(LogLevel level) => level switch
    {
        LogLevel.Ok => OkBrush,
        LogLevel.Warning => WarningBrush,
        LogLevel.Error => ErrorBrush,
        _ => NormalBrush,
    };

    /// <summary>테마가 바뀌면 브러시 다섯 개가 차례로 바뀌므로 한 번만 다시 그린다.</summary>
    private void QueueRepaint()
    {
        if (IsLoaded && !_isRepaintQueued)
        {
            _isRepaintQueued = DispatcherQueue.TryEnqueue(() =>
            {
                _isRepaintQueued = false;
                Rebuild();
            });
        }
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // 맨 아래로 돌아오면 다시 따라가고, 위로 움직였을 때만 멈춘다. 줄이 쌓이는 중에는 잠시 맨 아래가 아닐 수 있다.
        if (Scroller.ScrollableHeight - Scroller.VerticalOffset <= 1)
        {
            _followsEnd = true;
        }
        else if (Scroller.VerticalOffset < _lastOffset - 1)
        {
            _followsEnd = false;
        }

        _lastOffset = Scroller.VerticalOffset;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => KeepEnd();

    /// <summary>배치가 끝난 뒤에 불러야 새 높이로 간다.</summary>
    private void KeepEnd()
    {
        if (AutoScroll && _followsEnd)
        {
            Scroller.ChangeView(null, Scroller.ScrollableHeight, null, disableAnimation: true);
        }
    }
}
