using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonyVoLTE.Core;

namespace SonyVoLTE.App.Controls;

public enum ExternalLinkAppearance
{
    Link,

    /// <summary>12pt 링크.</summary>
    SmallLink,

    /// <summary>기본 버튼 모양.</summary>
    Button,
}

public enum ExternalLinkFailureDisplay
{
    /// <summary>링크 아래에 안내와 복사할 주소를 띄운다.</summary>
    Flyout,

    /// <summary><see cref="ExternalLink.Failed"/>만 올린다.</summary>
    None,
}

/// <summary>기본 브라우저로 여는 링크(STYLE_GUIDE '외부 링크'). 주소가 정해지지 않았으면 보이지 않는다.</summary>
public sealed partial class ExternalLink : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ExternalLink), new PropertyMetadata(null));

    public static readonly DependencyProperty TextKeyProperty = DependencyProperty.Register(
        nameof(TextKey), typeof(string), typeof(ExternalLink), new PropertyMetadata(null));

    public static readonly DependencyProperty NameKeyProperty = DependencyProperty.Register(
        nameof(NameKey), typeof(string), typeof(ExternalLink), new PropertyMetadata(null));

    public static readonly DependencyProperty UrlKeyProperty = DependencyProperty.Register(
        nameof(UrlKey), typeof(string), typeof(ExternalLink), new PropertyMetadata(null, OnAddressChanged));

    public static readonly DependencyProperty AddressProperty = DependencyProperty.Register(
        nameof(Address), typeof(Uri), typeof(ExternalLink), new PropertyMetadata(null, OnAddressChanged));

    public static readonly DependencyProperty AppearanceProperty = DependencyProperty.Register(
        nameof(Appearance),
        typeof(ExternalLinkAppearance),
        typeof(ExternalLink),
        new PropertyMetadata(ExternalLinkAppearance.Link, OnAppearanceChanged));

    public static readonly DependencyProperty BoxHeightProperty = DependencyProperty.Register(
        nameof(BoxHeight), typeof(double), typeof(ExternalLink), new PropertyMetadata(32d));

    public static readonly DependencyProperty AddressToolTipProperty = DependencyProperty.Register(
        nameof(AddressToolTip), typeof(string), typeof(ExternalLink), new PropertyMetadata(null));

    private static readonly DependencyProperty IsBoxProperty = DependencyProperty.Register(
        nameof(IsBox), typeof(bool), typeof(ExternalLink), new PropertyMetadata(false));

    public ExternalLink()
    {
        InitializeComponent();
        ShowAddress();
    }

    /// <summary>브라우저를 열지 못했다.</summary>
    public event EventHandler? Failed;

    public Strings Strings { get; } = App.Current.Strings;

    /// <summary>번역하지 않는 글자. <see cref="TextKey"/>가 있으면 쓰지 않는다.</summary>
    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? TextKey
    {
        get => (string?)GetValue(TextKeyProperty);
        set => SetValue(TextKeyProperty, value);
    }

    /// <summary>글자만으로 무엇을 여는지 알 수 없을 때의 접근성 이름. 없으면 글자를 쓴다.</summary>
    public string? NameKey
    {
        get => (string?)GetValue(NameKeyProperty);
        set => SetValue(NameKeyProperty, value);
    }

    /// <summary>주소를 읽을 <c>urls.*</c> 설정 키.</summary>
    public string? UrlKey
    {
        get => (string?)GetValue(UrlKeyProperty);
        set => SetValue(UrlKeyProperty, value);
    }

    /// <summary>설정에 없는 주소. 있으면 <see cref="UrlKey"/>보다 먼저 쓴다.</summary>
    public Uri? Address
    {
        get => (Uri?)GetValue(AddressProperty);
        set => SetValue(AddressProperty, value);
    }

    public ExternalLinkAppearance Appearance
    {
        get => (ExternalLinkAppearance)GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    /// <summary>버튼 모양일 때의 높이.</summary>
    public double BoxHeight
    {
        get => (double)GetValue(BoxHeightProperty);
        set => SetValue(BoxHeightProperty, value);
    }

    /// <summary>글자만으로 주소를 알 수 없을 때 도구 설명으로 보일 주소.</summary>
    public string? AddressToolTip
    {
        get => (string?)GetValue(AddressToolTipProperty);
        set => SetValue(AddressToolTipProperty, value);
    }

    public ExternalLinkFailureDisplay FailureDisplay { get; set; }

    public bool IsBox
    {
        get => (bool)GetValue(IsBoxProperty);
        private set => SetValue(IsBoxProperty, value);
    }

    private string Caption(string locale, string? key, string? text) => key is null ? text ?? string.Empty : Strings.Get(key);

    private static void OnAddressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((ExternalLink)sender).ShowAddress();

    private static void OnAppearanceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((ExternalLink)sender).ShowAppearance();

    private Uri? FindAddress()
    {
        var address = Address;
        if (address is null && UrlKey is { } key && App.Current.Settings.Get(key) is { } text)
        {
            Uri.TryCreate(text, UriKind.Absolute, out address);
        }

        return address is { IsAbsoluteUri: true, Scheme: "http" or "https" } ? address : null;
    }

    private void ShowAddress() => Visibility = FindAddress() is null ? Visibility.Collapsed : Visibility.Visible;

    private void ShowAppearance()
    {
        IsBox = Appearance == ExternalLinkAppearance.Button;
        LinkButton.Visibility = IsBox ? Visibility.Collapsed : Visibility.Visible;
        var isSmall = Appearance == ExternalLinkAppearance.SmallLink;
        LinkLabel.Style = (Style)Application.Current.Resources[isSmall ? "CaptionTextBlockStyle" : "BodyTextBlockStyle"];
        LinkLabel.LineHeight = LinkGlyphBox.Height = isSmall ? 16 : 20;
    }

    private async void OnClick(object sender, RoutedEventArgs e)
    {
        if (FindAddress() is not { } address || await App.Current.Links.OpenAsync(address))
        {
            return;
        }

        Failed?.Invoke(this, EventArgs.Empty);
        if (FailureDisplay == ExternalLinkFailureDisplay.Flyout && IsLoaded)
        {
            AddressBox.Text = address.AbsoluteUri;
            FailureFlyout.ShowAt((FrameworkElement)sender);
        }
    }
}
