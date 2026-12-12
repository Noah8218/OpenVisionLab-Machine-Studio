using System.Windows;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 장면 이름표가 다른 장치 몸체를 피하는 규칙(2D 기울인 보기 · 3D 뷰가 함께 쓴다). 그리기는 각 뷰포트가 한다.
/// 시안 근거: R446(이름표가 다른 장치 몸체와 겹치면 그 장치 아래 → 위 → 오른쪽 → 왼쪽 순으로 처음 비는 자리, r446Obst는 8꼭짓점 화면 범위 + 4 px),
/// R5F5(이름표가 몸체에서 떨어지면 몸체 가장자리에서 이름표까지 점선 지시선과 점, 거리 6 px 이하면 긋지 않음).
/// 몸체는 경계 상자 대신 8꼭짓점의 볼록 껍질로 본다. 비스듬한 컨베이어 · 축은 경계 상자가 장면 대부분을 덮어 모든 이름표가 막히기 때문이다.
/// </summary>
internal static class SceneLabelPlacement
{
    /// <summary>시안 r446Obst의 몸체 여유(px).</summary>
    public const double BodyMargin = 4;

    /// <summary>시안 R5F5: 몸체와 이름표 사이가 이 거리(px) 이하면 지시선을 긋지 않는다.</summary>
    public const double LeaderMinimumLength = 6;

    /// <summary>
    /// 다른 장치 이름표가 피할 몸체인지. 제품이 놓이고 지나가는 운반 장치(컨베이어 · 회전 테이블)와 바닥판 · 제품 · 투입 자리(벨트 위 점선 칸)는 뺀다.
    /// 운반 장치 위 · 옆 장치(센서 · 투입 · 배출)의 이름표는 시안에서도 벨트 위에 놓인다.
    /// </summary>
    public static bool IsBodyObstacle(LayoutItemKind kind) =>
        kind is not (LayoutItemKind.Conveyor or LayoutItemKind.RotaryStage or LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece or LayoutItemKind.FeedPosition);

    /// <summary>점(최대 수십 개)의 볼록 껍질을 반시계 방향으로 돌려준다(Andrew monotone chain). 점이 2개 이하면 그대로다.</summary>
    public static Point[] ConvexHull(IReadOnlyList<Point> points)
    {
        var sorted = points.Distinct().OrderBy(point => point.X).ThenBy(point => point.Y).ToArray();
        if (sorted.Length <= 2) return sorted;
        var hull = new Point[sorted.Length * 2];
        var count = 0;
        foreach (var point in sorted)
        {
            while (count >= 2 && Cross(hull[count - 2], hull[count - 1], point) <= 0) count--;
            hull[count++] = point;
        }

        for (int index = sorted.Length - 2, lower = count + 1; index >= 0; index--)
        {
            var point = sorted[index];
            while (count >= lower && Cross(hull[count - 2], hull[count - 1], point) <= 0) count--;
            hull[count++] = point;
        }

        return hull[..(count - 1)];
    }

    private static double Cross(Point origin, Point a, Point b) => (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);

    /// <summary>볼록 껍질을 바깥으로 margin만큼 넓힌 근사(각 꼭짓점을 중심에서 margin 더 멀리)를 돌려준다.</summary>
    public static Point[] Inflate(Point[] hull, double margin)
    {
        if (hull.Length == 0 || margin <= 0) return hull;
        var center = new Point(hull.Average(point => point.X), hull.Average(point => point.Y));
        return hull.Select(point =>
        {
            var direction = point - center;
            if (direction.Length < 1e-6) return point;
            direction.Normalize();
            return point + direction * margin;
        }).ToArray();
    }

    /// <summary>축 정렬 사각형과 볼록 다각형이 겹치는지(분리축 판정). 꼭짓점이 3개 미만이면 경계 상자로 본다.</summary>
    public static bool Intersects(Rect rect, Point[] hull)
    {
        if (rect.IsEmpty || hull.Length == 0) return false;
        if (hull.Length < 3)
        {
            var box = new Rect(hull[0], hull[^1]);
            return box.IntersectsWith(rect);
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var point in hull) (minX, minY, maxX, maxY) = (Math.Min(minX, point.X), Math.Min(minY, point.Y), Math.Max(maxX, point.X), Math.Max(maxY, point.Y));
        if (maxX <= rect.Left || minX >= rect.Right || maxY <= rect.Top || minY >= rect.Bottom) return false;
        Span<Point> corners = [rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft];
        for (var index = 0; index < hull.Length; index++)
        {
            var a = hull[index];
            var b = hull[(index + 1) % hull.Length];
            var normal = new Vector(b.Y - a.Y, a.X - b.X);
            double hullMin = double.MaxValue, hullMax = double.MinValue;
            foreach (var point in hull)
            {
                var value = normal.X * point.X + normal.Y * point.Y;
                (hullMin, hullMax) = (Math.Min(hullMin, value), Math.Max(hullMax, value));
            }

            double rectMin = double.MaxValue, rectMax = double.MinValue;
            foreach (var corner in corners)
            {
                var value = normal.X * corner.X + normal.Y * corner.Y;
                (rectMin, rectMax) = (Math.Min(rectMin, value), Math.Max(rectMax, value));
            }

            if (rectMax <= hullMin || rectMin >= hullMax) return false;
        }

        return true;
    }

    /// <summary>
    /// 선분 a–b가 사각형을 지나가는지(Liang–Barsky 자르기). 끝점이 사각형 안이면 지나간 것이다. 이름표 지시선이 다른 이름표 글자를 가르지 않게 할 때 쓴다(시각 QA S-02).
    /// </summary>
    public static bool SegmentIntersectsRect(Point a, Point b, Rect rect)
    {
        if (rect.IsEmpty) return false;
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        return Clip(-dx, a.X - rect.Left) && Clip(dx, rect.Right - a.X) && Clip(-dy, a.Y - rect.Top) && Clip(dy, rect.Bottom - a.Y);

        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            var r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }

            return true;
        }
    }

    /// <summary>
    /// 고른 장치가 아닌 우선 이름표(제품 · 푸셔 방향)의 옆 자리가 기준점에서 떨어져도 되는 최대 거리(기준점 → 이름표 사각형의 가장 가까운 점, px).
    /// 이보다 먼 옆 자리는 쓰지 않는다. 이름을 붙인 대상에서 멀리 떨어진 이름표는 작은 겹침보다 읽기 어렵다(시각 QA S-02: 푸셔 방향 글이 약 400 px 밖에 놓임).
    /// </summary>
    public const double MaxPriorityLabelGap = 80;

    /// <summary>점에서 사각형의 가장 가까운 점까지의 거리. 점이 사각형 안이면 0이다.</summary>
    public static double DistanceToRect(Point point, Rect rect)
    {
        if (rect.IsEmpty) return double.PositiveInfinity;
        var dx = Math.Max(0, Math.Max(rect.Left - point.X, point.X - rect.Right));
        var dy = Math.Max(0, Math.Max(rect.Top - point.Y, point.Y - rect.Bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// 시안 R446의 몸체 기준 후보(앞 후보가 모두 막혔을 때): 몸체 아래(아래 끝 + 4) → 몸체 위(위 끝 − 4) → 오른쪽(+6, 세로 가운데) → 왼쪽(−6).
    /// body는 자기 장치 몸체의 화면 범위다.
    /// </summary>
    public static Rect[] BodyCandidates(Rect body, Size size)
    {
        var centerX = (body.Left + body.Right - size.Width) / 2;
        var centerY = (body.Top + body.Bottom - size.Height) / 2;
        return
        [
            new Rect(centerX, body.Bottom + 4, size.Width, size.Height),
            new Rect(centerX, body.Top - 4 - size.Height, size.Width, size.Height),
            new Rect(body.Right + 6, centerY, size.Width, size.Height),
            new Rect(body.Left - 6 - size.Width, centerY, size.Width, size.Height)
        ];
    }

    /// <summary>
    /// 시안 R5F5 지시선: 몸체 쪽 끝은 기준점(이름표 가운데 X, 이름표 위 끝 근처 Y)을 몸체 범위 안으로 당긴 점, 이름표 쪽 끝은 그 점을 이름표 범위 안으로 당긴 점이다.
    /// 둘 사이가 6 px 이하면 null(붙어 있어 지시선이 필요 없음).
    /// </summary>
    public static (Point Body, Point Label)? BodyLeader(Rect body, Rect label)
    {
        if (body.IsEmpty || label.IsEmpty) return null;
        var labelCenter = new Point(label.Left + label.Width / 2, label.Top + label.Height / 2);
        var onBody = new Point(Math.Clamp(labelCenter.X, body.Left, body.Right), Math.Clamp(labelCenter.Y, body.Top, body.Bottom));
        var onLabel = new Point(Math.Clamp(onBody.X, label.Left, label.Right), Math.Clamp(onBody.Y, label.Top, label.Bottom));
        return (onLabel - onBody).Length > LeaderMinimumLength ? (onBody, onLabel) : null;
    }
}
