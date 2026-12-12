using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using AvalonDock;

namespace OpenVisionLab.Wpf.Docking;

/// <summary>이음 없는 칸이 이웃 칸과 맞닿는 쪽. 맞닿는 쪽은 카드 모서리를 둥글게 하지 않고 테두리를 그리지 않는다.</summary>
public enum DockPaneJoin
{
    None,
    Left,
    Right,
}

/// <summary>
/// 칸 묶음(<c>LayoutAnchorablePaneControl</c> · <c>LayoutDocumentPaneControl</c>) 틀을 정하는 첨부 속성.
/// 카드 모양(2026-12-05 C 룩): 칸은 회색 바탕(Ovl.pane-gap) 위의 카드다. DockChrome.xaml 양식이 <see cref="CardRadiusProperty"/>(Ovl.Radius.Pane)와
/// <see cref="CardBorderProperty"/>(Ovl.Look.Pane.Border)에 룩 토큰을 넣고, 틀은 계산한 <see cref="EffectiveRadiusProperty"/> · <see cref="EffectiveBorderProperty"/>를 그린다.
/// <see cref="IsSeamlessProperty"/>가 참이면 안쪽 여백 · 탭 줄 위 여백을 없애고 칸 내용 자리를 그 칸 묶음의 <c>Background</c>로 칠한다(바탕 색은 앱이 정한다).
/// <see cref="JoinProperty"/>가 Left · Right이면 그 쪽 모서리를 각지게 하고 그 쪽 테두리를 그리지 않아, 이웃 칸과 한 카드처럼 붙는다
/// (Machine Studio 1. 장비 배치 목록 | 속성 열). 왼쪽으로 붙는 칸(Left)의 테두리 틀은 칸 간격(<see cref="CardGapProperty"/>)만큼 왼쪽으로 늘어나
/// 사이 분할선 위에 위 · 아래 테두리를 잇는다(<see cref="EffectiveFrameMarginProperty"/>). 분할선 양식은 AvalonDock이 직접 정하므로 분할선 쪽은 바꾸지 않는다.
/// 끌어 옮기기 · 손잡이 줄 동작은 그대로다.
/// </summary>
public static class DockPaneChrome
{
    public static readonly DependencyProperty IsSeamlessProperty = DependencyProperty.RegisterAttached(
        "IsSeamless", typeof(bool), typeof(DockPaneChrome), new PropertyMetadata(false, OnShapeInputChanged));

    public static readonly DependencyProperty JoinProperty = DependencyProperty.RegisterAttached(
        "Join", typeof(DockPaneJoin), typeof(DockPaneChrome), new PropertyMetadata(DockPaneJoin.None, OnShapeInputChanged));

    /// <summary>카드 반경 입력. 양식이 룩 토큰(Ovl.Radius.Pane)을 넣는다.</summary>
    public static readonly DependencyProperty CardRadiusProperty = DependencyProperty.RegisterAttached(
        "CardRadius", typeof(CornerRadius), typeof(DockPaneChrome), new PropertyMetadata(default(CornerRadius), OnShapeInputChanged));

    /// <summary>카드 테두리 두께 입력. 양식이 룩 토큰(Ovl.Look.Pane.Border)을 넣는다.</summary>
    public static readonly DependencyProperty CardBorderProperty = DependencyProperty.RegisterAttached(
        "CardBorder", typeof(Thickness), typeof(DockPaneChrome), new PropertyMetadata(default(Thickness), OnShapeInputChanged));

    /// <summary>칸 사이 간격 입력. 양식이 룩 토큰(Ovl.Look.Pane.Gap)을 넣는다. 왼쪽으로 붙는 칸의 테두리 틀이 이만큼 늘어난다.</summary>
    public static readonly DependencyProperty CardGapProperty = DependencyProperty.RegisterAttached(
        "CardGap", typeof(Thickness), typeof(DockPaneChrome), new PropertyMetadata(default(Thickness), OnShapeInputChanged));

    /// <summary>테두리 틀의 여백. 입력(맞닿는 쪽 · 간격)에서 계산하며 직접 정하지 않는다.</summary>
    public static readonly DependencyProperty EffectiveFrameMarginProperty = DependencyProperty.RegisterAttached(
        "EffectiveFrameMargin", typeof(Thickness), typeof(DockPaneChrome), new PropertyMetadata(default(Thickness)));

    /// <summary>틀이 그리는 반경. 입력(반경 · 맞닿는 쪽)에서 계산하며 직접 정하지 않는다.</summary>
    public static readonly DependencyProperty EffectiveRadiusProperty = DependencyProperty.RegisterAttached(
        "EffectiveRadius", typeof(CornerRadius), typeof(DockPaneChrome), new PropertyMetadata(default(CornerRadius)));

    /// <summary>틀이 그리는 테두리 두께. 입력(두께 · 맞닿는 쪽)에서 계산하며 직접 정하지 않는다.</summary>
    public static readonly DependencyProperty EffectiveBorderProperty = DependencyProperty.RegisterAttached(
        "EffectiveBorder", typeof(Thickness), typeof(DockPaneChrome), new PropertyMetadata(default(Thickness)));

    /// <summary>요소를 이 반경의 둥근 사각형으로 자른다(크기가 바뀔 때마다 다시 만든다). 반경이 모두 0이면 자르지 않는다.</summary>
    public static readonly DependencyProperty ClipRadiusProperty = DependencyProperty.RegisterAttached(
        "ClipRadius", typeof(CornerRadius), typeof(DockPaneChrome), new PropertyMetadata(default(CornerRadius), OnClipRadiusChanged));

    /// <summary>
    /// 칸 사이 간격(룩 토큰 Ovl.Look.Pane.Gap). <see cref="DockingManager"/>에 걸면 분할선 폭 · 높이를 이 값(왼쪽 · 위, 최소 1)으로 맞춘다.
    /// AvalonDock은 배치 격자를 다시 만들 때 분할선 크기를 읽으므로, 룩을 바꾸면 다음 배치 변경부터 새 간격이 보인다.
    /// </summary>
    public static readonly DependencyProperty PaneGapProperty = DependencyProperty.RegisterAttached(
        "PaneGap", typeof(Thickness), typeof(DockPaneChrome), new PropertyMetadata(default(Thickness), OnPaneGapChanged));

    public static bool GetIsSeamless(DependencyObject element) => (bool)element.GetValue(IsSeamlessProperty);

    public static void SetIsSeamless(DependencyObject element, bool value) => element.SetValue(IsSeamlessProperty, value);

    public static DockPaneJoin GetJoin(DependencyObject element) => (DockPaneJoin)element.GetValue(JoinProperty);

    public static void SetJoin(DependencyObject element, DockPaneJoin value) => element.SetValue(JoinProperty, value);

    public static CornerRadius GetCardRadius(DependencyObject element) => (CornerRadius)element.GetValue(CardRadiusProperty);

    public static void SetCardRadius(DependencyObject element, CornerRadius value) => element.SetValue(CardRadiusProperty, value);

    public static Thickness GetCardBorder(DependencyObject element) => (Thickness)element.GetValue(CardBorderProperty);

    public static void SetCardBorder(DependencyObject element, Thickness value) => element.SetValue(CardBorderProperty, value);

    public static Thickness GetCardGap(DependencyObject element) => (Thickness)element.GetValue(CardGapProperty);

    public static void SetCardGap(DependencyObject element, Thickness value) => element.SetValue(CardGapProperty, value);

    public static Thickness GetEffectiveFrameMargin(DependencyObject element) => (Thickness)element.GetValue(EffectiveFrameMarginProperty);

    public static CornerRadius GetEffectiveRadius(DependencyObject element) => (CornerRadius)element.GetValue(EffectiveRadiusProperty);

    public static Thickness GetEffectiveBorder(DependencyObject element) => (Thickness)element.GetValue(EffectiveBorderProperty);

    public static CornerRadius GetClipRadius(DependencyObject element) => (CornerRadius)element.GetValue(ClipRadiusProperty);

    public static void SetClipRadius(DependencyObject element, CornerRadius value) => element.SetValue(ClipRadiusProperty, value);

    public static Thickness GetPaneGap(DependencyObject element) => (Thickness)element.GetValue(PaneGapProperty);

    public static void SetPaneGap(DependencyObject element, Thickness value) => element.SetValue(PaneGapProperty, value);

    /// <summary>탭 밑줄 여백: 탭 안쪽 여백의 왼쪽 · 오른쪽만 남긴다(밑줄이 글 폭에 맞고 탭 아래 끝에 붙는다).</summary>
    public static IValueConverter HorizontalPadding { get; } = new HorizontalPaddingConverter();

    private static void OnShapeInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var radius = GetCardRadius(d);
        var border = GetCardBorder(d);
        var frameMargin = default(Thickness);
        switch (GetJoin(d))
        {
            case DockPaneJoin.Right:
                radius = new CornerRadius(radius.TopLeft, 0, 0, radius.BottomLeft);
                border = new Thickness(border.Left, border.Top, 0, border.Bottom);
                break;
            case DockPaneJoin.Left:
                radius = new CornerRadius(0, radius.TopRight, radius.BottomRight, 0);
                border = new Thickness(0, border.Top, border.Right, border.Bottom);
                // 배치 격자에서 오른쪽 칸은 사이 분할선보다 뒤에 그려지므로, 이 칸의 틀만 늘리면 분할선 위에 위 · 아래 테두리가 보인다.
                frameMargin = new Thickness(-GetCardGap(d).Left, 0, 0, 0);
                break;
        }
        d.SetValue(EffectiveRadiusProperty, radius);
        d.SetValue(EffectiveBorderProperty, border);
        d.SetValue(EffectiveFrameMarginProperty, frameMargin);
    }

    private static void OnPaneGapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DockingManager manager || e.NewValue is not Thickness gap) return;
        manager.GridSplitterWidth = Math.Max(1, gap.Left);
        manager.GridSplitterHeight = Math.Max(1, gap.Top);
    }

    private static void OnClipRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.SizeChanged -= OnClipHostSizeChanged;
        element.SizeChanged += OnClipHostSizeChanged;
        UpdateClip(element);
    }

    private static void OnClipHostSizeChanged(object sender, SizeChangedEventArgs e) => UpdateClip((FrameworkElement)sender);

    private static void UpdateClip(FrameworkElement element)
    {
        var radius = GetClipRadius(element);
        if (radius == default || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            element.ClearValue(UIElement.ClipProperty);
            return;
        }
        element.Clip = RoundedRectangle(new Rect(0, 0, element.ActualWidth, element.ActualHeight), radius);
    }

    /// <summary>모서리마다 반경이 다른 둥근 사각형. 반경은 짧은 변의 절반을 넘지 않는다.</summary>
    internal static Geometry RoundedRectangle(Rect rect, CornerRadius radius)
    {
        double limit = Math.Min(rect.Width, rect.Height) / 2;
        double tl = Math.Clamp(radius.TopLeft, 0, limit), tr = Math.Clamp(radius.TopRight, 0, limit);
        double br = Math.Clamp(radius.BottomRight, 0, limit), bl = Math.Clamp(radius.BottomLeft, 0, limit);
        if (tl == tr && tr == br && br == bl)
        {
            var uniform = new RectangleGeometry(rect, tl, tl);
            uniform.Freeze();
            return uniform;
        }
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(rect.Left + tl, rect.Top), true, true);
            context.LineTo(new Point(rect.Right - tr, rect.Top), false, false);
            if (tr > 0) context.ArcTo(new Point(rect.Right, rect.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            context.LineTo(new Point(rect.Right, rect.Bottom - br), false, false);
            if (br > 0) context.ArcTo(new Point(rect.Right - br, rect.Bottom), new Size(br, br), 0, false, SweepDirection.Clockwise, false, false);
            context.LineTo(new Point(rect.Left + bl, rect.Bottom), false, false);
            if (bl > 0) context.ArcTo(new Point(rect.Left, rect.Bottom - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, false, false);
            context.LineTo(new Point(rect.Left, rect.Top + tl), false, false);
            if (tl > 0) context.ArcTo(new Point(rect.Left + tl, rect.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private sealed class HorizontalPaddingConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is Thickness padding ? new Thickness(padding.Left, 0, padding.Right, 0) : default(Thickness);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
