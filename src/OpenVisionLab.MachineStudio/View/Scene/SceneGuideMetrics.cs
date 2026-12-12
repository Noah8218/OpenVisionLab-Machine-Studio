using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 장면 안내(축 표시 · 축척 막대 · 선택 사각형)의 값 · 선택 규칙 · 테마 토큰.
/// 2D 기울인 뷰(WPF 그리기)와 GL 뷰(WPF 겹침 요소)가 같은 결과를 내도록 한 곳에서만 정한다. 그리기 호출은 각 뷰포트에 남긴다.
/// </summary>
internal static class SceneGuideMetrics
{
    public const double AxisLengthPx = 48, AxisProbeLengthMm = 100, AxisThickness = 1.5, AxisFontSize = 10, AxisLabelGapPx = 10;
    public const double ScaleBarTargetPx = 157, ScaleBarHeight = 3, ScaleTickWidth = 2, ScaleTickHeight = 14, GuideMargin = 26, ScaleFontSize = 11;
    public const double SelectionCornerRadius = 4;
    internal static readonly Color SimulationSelectionColor = Color.FromRgb(0x19, 0x7B, 0xCB);

    public static readonly string[] AxisNames = ["+X", "+Y", "+Z"];
    private static readonly double[] ScaleBarStepsMm = [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000];

    // 테마 토큰 이름과 못 찾았을 때 기본색. 2D는 ResolveBrush, GL은 TryFindResource로 읽는다.
    public readonly record struct BrushToken(string Key, Color Fallback);

    private static BrushToken Token(string key, byte r, byte g, byte b) => new(key, Color.FromRgb(r, g, b));

    public static readonly BrushToken Halo = Token("Ovl.scene-halo", 0xF0, 0xF4, 0xF8);
    public static readonly BrushToken SelectedText = Token("Ovl.n9", 0x1E, 0x29, 0x3B);
    public static readonly BrushToken UnitLabel = Token("Ovl.scene-label", 0x73, 0x90, 0xA6);
    public static readonly BrushToken FeedLabel = Token("Ovl.x-scene-feed", 0x98, 0x72, 0x2B);
    public static readonly BrushToken OkLabel = Token("Ovl.x-scene-ok", 0x21, 0x87, 0x64);
    public static readonly BrushToken NgLabel = Token("Ovl.x-scene-ng", 0xA3, 0x4F, 0x68);
    public static readonly BrushToken PushLabel = Token("Ovl.x-scene-push", 0x1F, 0x7A, 0x6D);
    public static readonly BrushToken ScaleText = Token("Ovl.scene-text", 0x47, 0x63, 0x7D);
    public static readonly BrushToken Selection = Token("Ovl.teal-600", 0x0D, 0x94, 0x88);
    public static readonly BrushToken[] Axis =
    [
        Token("Ovl.x-axis-x", 0xDC, 0x26, 0x26),
        Token("Ovl.x-axis-y", 0x16, 0xA3, 0x4A),
        Token("Ovl.x-axis-z", 0x25, 0x63, 0xEB)
    ];

    // 막대 길이가 ScaleBarTargetPx에 가장 가까운 눈금(mm).
    public static double PickScaleBarMm(double pixelsPerMm) => ScaleBarStepsMm.MinBy(step => Math.Abs(step * pixelsPerMm - ScaleBarTargetPx));

    public static string ScaleBarText(double mm) => $"{mm:0} mm";

    public static double ScaleBarTop(double viewportHeight) => viewportHeight - GuideMargin - ScaleBarHeight;

    internal static string SimulationScaleBarText(double mm) => mm < 1000 ? ScaleBarText(mm) : $"{mm / 1000:0.##} m";

    internal static (double X, double Y) ScaleBarPosition(FrameworkElement scene, FrameworkElement? progress, double length)
    {
        var fallback = (GuideMargin, ScaleBarTop(scene.ActualHeight));
        if (progress is not { IsVisible: true } || PresentationSource.FromVisual(scene) is not { } source ||
            !ReferenceEquals(PresentationSource.FromVisual(progress), source)) return fallback;

        var origin = progress.TranslatePoint(new Point(), scene);
        var x = Math.Clamp(origin.X + progress.ActualWidth * 0.46 - length / 2, GuideMargin, Math.Max(GuideMargin, scene.ActualWidth - length - GuideMargin));
        // 눈금 아래 끝과 [진행] 카드 위 끝 사이를 ScaleBarCardGap만큼 띄운다. 예전 식(카드 위 − 눈금 반 − 2)은 눈금 끝이 카드에 0.5 px로 붙었다(시각 QA S-09).
        return (x, Math.Max(26, origin.Y - ScaleBarCardGap - (ScaleBarHeight + ScaleTickHeight) / 2));
    }

    /// <summary>축척 막대 눈금 아래 끝과 그 아래 [진행] 카드 사이 간격(px).</summary>
    public const double ScaleBarCardGap = 8;

    /// <summary>축 글자(+X · +Y · +Z) 상자 크기. 두 뷰 모두 글자 가운데를 축 선 끝 바깥 점에 둔다.</summary>
    public const double AxisLabelBoxWidth = 18, AxisLabelBoxHeight = 14;

    /// <summary>
    /// 이름표가 피할 축척 막대 범위: 막대 · 양 끝 눈금(막대 가운데 기준 높이 ScaleTickHeight)과 막대 위 글자를 합친 사각형을 4 px 넓힌 것(시각 QA S-02 · S-09 · X-05 · P-09).
    /// </summary>
    internal static Rect ScaleBarBounds(double x, double barTop, double length, Rect text)
    {
        var tickTop = barTop + (ScaleBarHeight - ScaleTickHeight) / 2;
        var bounds = new Rect(x, tickTop, Math.Max(0, length), ScaleTickHeight);
        if (!text.IsEmpty) bounds.Union(text);
        bounds.Inflate(4, 4);
        return bounds;
    }

    /// <summary>사각형 테두리 네 변을 두께 2 × pad 띠로 target에 더한다(안쪽은 비워 둔다). 매 프레임 새 배열을 만들지 않도록 호출한 쪽 목록에 바로 넣는다.</summary>
    internal static void AddOutlineEdges(List<Rect> target, Rect outline, double pad)
    {
        if (outline.IsEmpty || outline.Width <= 0 || outline.Height <= 0) return;
        target.Add(new Rect(outline.Left - pad, outline.Top - pad, outline.Width + 2 * pad, 2 * pad));
        target.Add(new Rect(outline.Left - pad, outline.Bottom - pad, outline.Width + 2 * pad, 2 * pad));
        target.Add(new Rect(outline.Left - pad, outline.Top - pad, 2 * pad, outline.Height + 2 * pad));
        target.Add(new Rect(outline.Right - pad, outline.Top - pad, 2 * pad, outline.Height + 2 * pad));
    }

    internal static Rect PlaceSimulationLabel(Rect silhouette, Size size, Rect available, IReadOnlyList<Rect> overlays)
    {
        const double gap = 4;
        var maxX = Math.Max(available.Left, available.Right - size.Width);
        var maxY = Math.Max(available.Top, available.Bottom - size.Height);
        var centerX = (silhouette.Left + silhouette.Right - size.Width) / 2;
        var centerY = (silhouette.Top + silhouette.Bottom - size.Height) / 2;
        var above = silhouette.Top - size.Height - gap;
        var preferred = Clamp(centerX, above);
        if (IsClear(preferred)) return new Rect(preferred, size);

        Point[] alternatives =
        [
            Clamp(centerX, silhouette.Bottom + gap),
            Clamp(silhouette.Right + gap, centerY),
            Clamp(silhouette.Left - size.Width - gap, centerY),
            Clamp(silhouette.Right - size.Width, above),
            Clamp(silhouette.Left, above),
            Clamp(centerX, centerY)
        ];
        foreach (var candidate in alternatives)
            if (IsClear(candidate)) return new Rect(candidate, size);
        return new Rect(preferred, size);

        Point Clamp(double x, double y) => new(Math.Clamp(x, available.Left, maxX), Math.Clamp(y, available.Top, maxY));

        bool IsClear(Point origin)
        {
            var bounds = new Rect(origin, size);
            bounds.Inflate(2, 2);
            foreach (var overlay in overlays)
                if (overlay.IntersectsWith(bounds)) return false;
            return true;
        }
    }

    // 원점에서 +축 방향으로 100 mm 떨어진 점의 화면 위치(tip)가 원점과 1 px 미만이면 방향을 못 쓰므로 그리지 않는다.
    // 선 끝(end)과, 글자 중심(labelCenter: 선 끝에서 바깥쪽으로 AxisLabelGapPx)을 돌려준다.
    public static bool TryGetAxisGuide(Point origin, Point tip, out Point end, out Point labelCenter)
    {
        var direction = tip - origin;
        end = labelCenter = origin;
        if (direction.Length < 1) return false;
        direction.Normalize();
        end = origin + direction * AxisLengthPx;
        labelCenter = end + direction * AxisLabelGapPx;
        return true;
    }
}
