using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>왼쪽 카메라 카드의 "옆에서 본 모습" 도식. CameraSideDiagramModel의 그릴 요소를 248 × 123 좌표계로 그린다(그림은 이 OnRender 한 곳).</summary>
public sealed class CameraSideDiagramControl : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(CameraSideDiagramModel), typeof(CameraSideDiagramControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public CameraSideDiagramModel? Model
    {
        get => (CameraSideDiagramModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public CameraSideDiagramControl()
    {
        IsHitTestVisible = false; // 누름은 바깥 Button이 받는다
        // 브러시(강조색 Accent.Primary · Accent.Soft 포함)를 그릴 때 찾으므로 테마 모드나 색상 팔레트가 바뀌면 다시 그려야 한다.
        // 정적 이벤트라 화면에 붙어 있는 동안만 구독한다.
        Loaded += (_, _) => OvlTheme.AppearanceChanged += OnThemeChanged;
        Unloaded += (_, _) => OvlTheme.AppearanceChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(InvalidateVisual);

    private Brush Find(SideDiagramColor color)
    {
        var key = color switch
        {
            SideDiagramColor.Surface => "Surface.Raised", SideDiagramColor.Border => "Border.Default", SideDiagramColor.Primary => "Accent.Primary",
            SideDiagramColor.Soft => "Accent.Soft", SideDiagramColor.TextPrimary => "Text.Primary", SideDiagramColor.TextSecondary => "Text.Secondary",
            SideDiagramColor.Danger => "State.Fault", _ => null
        };
        return key is not null && TryFindResource(key) is Brush brush ? brush : color == SideDiagramColor.Danger ? Brushes.IndianRed : Brushes.Gray;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, CameraSideDiagramModel.Width, CameraSideDiagramModel.Height)));
        if (Model is { } model)
        {
            foreach (var shape in model.Shapes)
            {
                var fill = shape.Fill == SideDiagramColor.None ? null : Find(shape.Fill);
                var pen = shape.Stroke == SideDiagramColor.None || shape.Thickness <= 0 ? null : new Pen(Find(shape.Stroke), shape.Thickness);
                var p = shape.Points;
                Geometry? geometry = shape.Kind switch
                {
                    SideDiagramShapeKind.Line => new LineGeometry(new Point(p[0].X, p[0].Y), new Point(p[1].X, p[1].Y)),
                    SideDiagramShapeKind.Rect => new RectangleGeometry(new Rect(new Point(p[0].X, p[0].Y), new Point(p[1].X, p[1].Y)), shape.Radius, shape.Radius),
                    SideDiagramShapeKind.Dot => new EllipseGeometry(new Point(p[0].X, p[0].Y), shape.Radius, shape.Radius),
                    SideDiagramShapeKind.Polygon => Polygon(p),
                    _ => null
                };
                if (geometry is null) continue;
                if (shape.FillOpacity < 1 && fill is not null)
                {
                    // 채움만 흐리게(윤곽선은 그대로).
                    dc.PushOpacity(shape.FillOpacity); dc.DrawGeometry(fill, null, geometry); dc.Pop();
                    dc.DrawGeometry(null, pen, geometry);
                }
                else dc.DrawGeometry(fill, pen, geometry);
            }
            var caption = new FormattedText(OpenVisionLanguageService.T("Vision.CardSideDiagramCaption"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, Find(SideDiagramColor.TextSecondary), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(caption, new Point(8, model.CaptionAtTop ? 5 : 102));
        }
        dc.Pop();
    }

    private static PathGeometry Polygon(IReadOnlyList<SideDiagramPoint> points)
    {
        var figure = new PathFigure(new Point(points[0].X, points[0].Y), points.Skip(1).Select(point => (PathSegment)new LineSegment(new Point(point.X, point.Y), true)), true);
        return new PathGeometry([figure]);
    }
}
