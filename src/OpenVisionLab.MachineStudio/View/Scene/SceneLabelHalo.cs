using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 장면 이름표 글자 뒤에 단색 테두리(후광)를 그린다. 시안은 SVG 글자에 paint-order:stroke · stroke-width 3 · 둥근 이음으로
/// 글자 둘레를 배경색으로 덮어, 컨베이어 같은 어두운 면 위에서도 글자가 읽힌다. WPF TextBlock에는 글자 테두리가 없어
/// 같은 칸에 놓인 원본 TextBlock의 Run들을 FormattedText 윤곽으로 만들어 굵은 펜으로 그린다(글자 자체는 원본 TextBlock이 그린다).
/// 원본 글자가 바뀌면 소유자가 InvalidateVisual을 부른다.
/// </summary>
internal sealed class SceneLabelHalo : FrameworkElement
{
    private readonly TextBlock _source;
    private Pen _pen;

    internal SceneLabelHalo(TextBlock source, Color halo, double thickness)
    {
        _source = source;
        _pen = CreatePen(halo, thickness);
        IsHitTestVisible = false;
        // 글자는 이 요소가 윤곽으로 직접 채운다. 원본 TextBlock은 크기 측정 · Run 값 보관용으로만 남기고 글리프는 그리지 않는다.
        source.Opacity = 0;
    }

    internal void SetHalo(Color halo, double thickness)
    {
        _pen = CreatePen(halo, thickness);
        InvalidateVisual();
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var runs = _source.Inlines.OfType<Run>().Where(run => !string.IsNullOrEmpty(run.Text)).ToArray();
        if (runs.Length == 0) return;
        var formatted = FormatText(runs);
        // SVG paint-order:stroke와 같게 테두리를 먼저 그리고 같은 윤곽을 Run 글자색으로 그 위에 채운다.
        // 펜은 윤곽 안쪽으로도 반(1.5px) 들어간다. 글자를 TextBlock 자체 글리프로 얹으면 그 글리프가 윤곽보다 가늘어 안쪽 후광이
        // 획 사이로 비쳐 흰 얼룩처럼 보였다. 윤곽을 직접 채우면 안쪽 절반이 덮여 글자 밖 1.5px만 남는다.
        var geometry = formatted.BuildGeometry(new Point(0, 0));
        drawingContext.DrawGeometry(null, _pen, geometry);
        // Run마다 글자색이 다르므로(이름 · 고정 글자 · 상태) 각 Run의 글자 상자로 잘라 같은 윤곽을 그 Run 색으로 채운다.
        int start = 0;
        foreach (var run in runs)
        {
            var fill = run.Foreground ?? _source.Foreground;
            var box = formatted.BuildHighlightGeometry(new Point(0, 0), start, run.Text.Length);
            if (fill is not null && box is not null)
            {
                drawingContext.PushClip(box);
                drawingContext.DrawGeometry(fill, null, geometry);
                drawingContext.Pop();
            }
            start += run.Text.Length;
        }
    }

    internal Rect GetRenderedBounds()
    {
        var runs = _source.Inlines.OfType<Run>().Where(run => !string.IsNullOrEmpty(run.Text)).ToArray();
        return runs.Length == 0 ? Rect.Empty : FormatText(runs).BuildGeometry(new Point(0, 0)).GetRenderBounds(_pen);
    }

    private FormattedText FormatText(Run[] runs)
    {
        string text = string.Concat(runs.Select(run => run.Text));
        var typeface = new Typeface(_source.FontFamily, _source.FontStyle, _source.FontWeight, _source.FontStretch);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, _source.FlowDirection, typeface,
            _source.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        // Run마다 크기 · 굵기가 다를 수 있어(상태 글자는 굵게) 같은 범위로 맞춰 윤곽 폭이 원본 글자와 같게 한다.
        int start = 0;
        foreach (var run in runs)
        {
            formatted.SetFontSize(run.FontSize, start, run.Text.Length);
            formatted.SetFontWeight(run.FontWeight, start, run.Text.Length);
            start += run.Text.Length;
        }
        return formatted;
    }
}
