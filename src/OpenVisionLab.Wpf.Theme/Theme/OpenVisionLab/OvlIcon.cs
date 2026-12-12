using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 시안 아이콘 한 개의 도형 묶음(viewBox, 기본 크기, 도형 목록)을 담는 자원 형이다.
/// 흐름: OpenVisionLab.Icons.xaml(생성물)이 키 "Ovl.Icon.세트.이름"으로 정의를 만들고 → OvlIcon이 키나 직접 지정으로 받아 그린다.
/// 상태: 로드 뒤 바뀌지 않는 값 객체이며 스레드 간 공유하지 않는다(UI 스레드 자원).
/// 연관 클래스: OvlIconPart(도형 한 개), OvlIcon(그리는 요소).
/// </summary>
[ContentProperty(nameof(Parts))]
public sealed class OvlIconDefinition
{
    public Rect ViewBox { get; set; } = new(0, 0, 24, 24);
    public Size DefaultSize { get; set; } = new(24, 24);
    public List<OvlIconPart> Parts { get; } = [];
}

/// <summary>
/// 역할: 아이콘의 도형 한 개와 그 칠 · 선 속성(SVG의 요소 한 개에 해당)이다.
/// 흐름: 생성 스크립트가 SVG 요소 값(없으면 svg 루트 값)을 풀어 넣고 → OvlIcon이 Pen · Brush로 바꿔 그린다.
/// 상태: FillBrush · StrokeBrush가 null이면 currentColor(주변 글자색)이며 고정 색이면 그 Brush다.
/// 연관 클래스: OvlIconDefinition, OvlIcon.
/// </summary>
public sealed class OvlIconPart
{
    public Geometry? Data { get; set; }
    public bool Fill { get; set; }
    public Brush? FillBrush { get; set; }
    public bool Stroke { get; set; }
    public Brush? StrokeBrush { get; set; }
    public double StrokeWidth { get; set; } = 1;
    public PenLineCap LineCap { get; set; } = PenLineCap.Flat;
    public PenLineJoin LineJoin { get; set; } = PenLineJoin.Miter;
    public double Opacity { get; set; } = 1;
}

/// <summary>
/// 역할: 아이콘 정의를 viewBox 기준 균등 배율로 그리는 요소이며 색은 주변 글자색(currentColor)을 따른다.
/// 흐름: Kind("ico.play") → 자원 "Ovl.Icon." + Kind 조회(Definition을 직접 주면 그것 우선) → Kind · Definition · Foreground · Size가 바뀔 때만 DrawingGroup을 다시 만들어 Freeze → OnRender가 그대로 그린다.
/// 상태: 정의를 못 찾으면 아무것도 그리지 않고 디버그 출력만 한다. 자원 사전이 나중에 바뀌어도 Kind를 다시 지정하기 전까지 반영하지 않는다.
/// 연관 클래스: OvlIconDefinition, OvlIconPart, OpenVisionLab.Icons.xaml.
/// </summary>
public sealed class OvlIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(OvlIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnSourceChanged));

    public static readonly DependencyProperty DefinitionProperty = DependencyProperty.Register(
        nameof(Definition), typeof(OvlIconDefinition), typeof(OvlIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnSourceChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(OvlIcon), new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits, OnSourceChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(OvlIcon), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnSourceChanged));

    private OvlIconDefinition? _resolved;
    private DrawingGroup? _drawing;
    private Size _size;

    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public OvlIconDefinition? Definition { get => (OvlIconDefinition?)GetValue(DefinitionProperty); set => SetValue(DefinitionProperty, value); }
    public Brush? Foreground { get => (Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>가로 크기(DIP). NaN이면 정의의 기본 크기. 세로는 viewBox 비율로 따라간다.</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (OvlIcon)d;
        icon._drawing = null;
        if (e.Property != ForegroundProperty) icon._resolved = null;
    }

    protected override Size MeasureOverride(Size availableSize) => Layout() ? _size : default;

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (!Layout()) return;
        _drawing ??= Build(_resolved!, _size, Foreground);
        drawingContext.DrawDrawing(_drawing);
    }

    private bool Layout()
    {
        _resolved ??= Definition ?? FindDefinition();
        if (_resolved is null) return false;
        var box = _resolved.ViewBox;
        double width = double.IsNaN(Size) ? _resolved.DefaultSize.Width : Size;
        double height = double.IsNaN(Size) ? _resolved.DefaultSize.Height : Size * box.Height / box.Width;
        _size = new Size(width, height);
        return box.Width > 0 && box.Height > 0;
    }

    private OvlIconDefinition? FindDefinition()
    {
        if (string.IsNullOrEmpty(Kind)) return null;
        var found = TryFindResource("Ovl.Icon." + Kind) as OvlIconDefinition;
        if (found is null) Debug.WriteLine($"OvlIcon: no icon definition for Kind '{Kind}'.");
        return found;
    }

    private static DrawingGroup Build(OvlIconDefinition def, Size size, Brush? foreground)
    {
        var current = Freeze(foreground ?? Brushes.Black);
        var group = new DrawingGroup();
        var box = def.ViewBox;
        // viewBox 좌표로 그려 선 굵기도 같은 배율로 따라가게 한다.
        group.Transform = new MatrixTransform(new Matrix(size.Width / box.Width, 0, 0, size.Height / box.Height, -box.X * size.Width / box.Width, -box.Y * size.Height / box.Height));
        group.Transform.Freeze();
        foreach (var part in def.Parts)
        {
            if (part.Data is null) continue;
            if (!part.Data.IsFrozen && part.Data.CanFreeze) part.Data.Freeze();
            var fill = part.Fill ? Freeze(part.FillBrush ?? current) : null;
            Pen? pen = null;
            if (part.Stroke)
            {
                pen = new Pen(Freeze(part.StrokeBrush ?? current), part.StrokeWidth)
                {
                    StartLineCap = part.LineCap, EndLineCap = part.LineCap, LineJoin = part.LineJoin
                };
                pen.Freeze();
            }
            var drawing = new GeometryDrawing(fill, pen, part.Data);
            if (part.Opacity < 1)
            {
                var layer = new DrawingGroup { Opacity = part.Opacity };
                layer.Children.Add(drawing);
                group.Children.Add(layer);
            }
            else group.Children.Add(drawing);
        }
        if (group.CanFreeze) group.Freeze();
        return group;
    }

    private static Brush Freeze(Brush brush)
    {
        if (brush.IsFrozen) return brush;
        var copy = brush.CloneCurrentValue();
        copy.Freeze();
        return copy;
    }
}
