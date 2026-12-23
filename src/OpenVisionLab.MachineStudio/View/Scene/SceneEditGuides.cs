using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>두 시점 모두 같은 XY 바닥 외곽과 간격을 투영한다. 가이드는 배치나 스냅을 바꾸지 않는다.</summary>
internal static class SceneEditGuides
{
    private const double MaxSearch2DRadius = 240;
    private static readonly double[] SegmentFractions = [0.65, 0.35, 0.8, 0.2];

    internal readonly record struct Guide(Point From, Point To, double? Gap = null);

    private struct ObstacleCheck(
        List<Rect> occupied,
        List<Rect> drawn,
        IReadOnlyList<Rect>? preferClear,
        List<(Point[] Hull, Rect Box)>? bodyHulls,
        bool padDrawn,
        bool avoidPrefer,
        bool avoidBodies)
    {
        private int _lastOccupied;
        private int _lastBody;

        public bool IsBlockedCore(Rect candidate)
        {
            var occCount = occupied.Count;
            if (occCount > 0)
            {
                if (_lastOccupied < occCount && occupied[_lastOccupied].IntersectsWith(candidate)) return true;
                for (var i = 0; i < occCount; i++)
                {
                    if (i == _lastOccupied) continue;
                    if (occupied[i].IntersectsWith(candidate)) { _lastOccupied = i; return true; }
                }
            }
            for (var i = 0; i < drawn.Count; i++)
            {
                var other = drawn[i];
                if (padDrawn) other.Inflate(2, 3);
                if (other.IntersectsWith(candidate)) return true;
            }
            if (avoidBodies && bodyHulls is { Count: > 0 } bodies)
            {
                var bodyCount = bodies.Count;
                if (_lastBody < bodyCount)
                {
                    var cached = bodies[_lastBody];
                    if (cached.Box.IntersectsWith(candidate) && SceneLabelPlacement.Intersects(candidate, cached.Hull)) return true;
                }
                for (var i = 0; i < bodyCount; i++)
                {
                    if (i == _lastBody) continue;
                    var entry = bodies[i];
                    if (entry.Box.IntersectsWith(candidate) && SceneLabelPlacement.Intersects(candidate, entry.Hull)) { _lastBody = i; return true; }
                }
            }
            return false;
        }

        public bool IsBlockedPrefer(Rect candidate)
        {
            if (!avoidPrefer || preferClear is null) return false;
            for (var i = 0; i < preferClear.Count; i++)
                if (preferClear[i].IntersectsWith(candidate)) return true;
            return false;
        }

        public bool IsBlocked(Rect candidate) => IsBlockedCore(candidate) || IsBlockedPrefer(candidate);
    }

    private readonly struct RingCandidate(Rect rect, double score, int iy, int absIx, int ix)
    {
        public readonly Rect Rect = rect;
        public readonly double Score = score;
        public readonly int Iy = iy;
        public readonly int AbsIx = absIx;
        public readonly int Ix = ix;

        public bool IsBetterThan(in RingCandidate other)
        {
            var compare = Score.CompareTo(other.Score);
            if (compare != 0) return compare < 0;
            compare = (Iy < 0 ? 0 : 1).CompareTo(other.Iy < 0 ? 0 : 1);
            if (compare != 0) return compare < 0;
            compare = AbsIx.CompareTo(other.AbsIx);
            if (compare != 0) return compare < 0;
            return other.Ix.CompareTo(Ix) < 0;
        }
    }

    internal static IReadOnlyList<Guide> Measure(IEnumerable<LayoutItem> items)
    {
        var selected = Rect.Empty;
        var others = new List<Rect>();
        foreach (var item in items)
        {
            var footprint = new SceneViewportGeometry(item.CurrentX, item.CurrentY, item.Width, item.Height, item.RotationDegrees);
            if (!footprint.IsFinite) continue;
            var rect = Rect.Empty;
            foreach (var corner in footprint.GetFootprintCorners()) rect.Union(corner);
            if (item.IsSelected) selected.Union(rect);
            else others.Add(rect);
        }
        var lines = new List<Guide>();
        if (selected.IsEmpty) return lines;
        AddAxis(false);
        AddAxis(true);
        return lines;

        void AddAxis(bool swap)
        {
            Rect Orient(Rect rect) => swap ? new(rect.Y, rect.X, rect.Height, rect.Width) : rect;
            Point At(double x, double y) => swap ? new(y, x) : new(x, y);
            var box = Orient(selected);
            var y = box.Y + box.Height / 2;
            var start = box.Left - 30;
            var end = box.Right + 30;
            Guide? closest = null;
            foreach (var other in others)
            {
                var neighbor = Orient(other);
                if (neighbor.Bottom < box.Top || neighbor.Top > box.Bottom) continue;
                var gap = Math.Max(neighbor.Left - box.Right, box.Left - neighbor.Right);
                if (gap < 0 || closest?.Gap <= gap) continue;
                var left = neighbor.Right <= box.Left;
                var middle = (Math.Max(box.Top, neighbor.Top) + Math.Min(box.Bottom, neighbor.Bottom)) / 2;
                closest = new(At(left ? box.Left : box.Right, middle), At(left ? neighbor.Right : neighbor.Left, middle), gap);
            }
            if (closest is { } measure)
            {
                var x = swap ? measure.To.Y : measure.To.X;
                start = Math.Min(start, x);
                end = Math.Max(end, x);
                lines.Add(measure);
                lines.Add(new(At(x, box.Top - 12), At(x, box.Bottom + 12)));
            }
            lines.Add(new(At(start, y), At(end, y)));
            lines.Add(new(At(box.Left, box.Top - 12), At(box.Left, box.Bottom + 12)));
            lines.Add(new(At(box.Right, box.Top - 12), At(box.Right, box.Bottom + 12)));
        }
    }

    /// <summary>연결·신호 글자를 그리고 실제로 놓은 글자 상자를 돌려준다. 자리를 못 찾아 생략한 글자는 포함하지 않는다.
    /// preferClear(티칭 손잡이 이동선 칸)와 bodyHulls(장비 몸체 화면 껍질)는 가능하면 피하되 자리가 없으면 겹쳐서라도 놓는다(글자를 지우지 않는다).
    /// pins가 있으면 이번에 놓은 글자 자리를 글자 문구별로 남기고, reusePins가 true면 직전 자리가 아직 비어 있는 글자는 그 자리에 그대로 둔다(끄는 동안 글자가 따라 움직이지 않게).</summary>
    internal static IReadOnlyList<Rect> Draw(FrameworkElement viewport, DrawingContext context, LayoutSceneGuides guides,
        IEnumerable<LayoutItem> items, Func<double, double, Point?> project, Func<string, Point?> anchor, IReadOnlyList<Rect> sceneLabels, bool plan,
        Dictionary<string, Rect>? pins = null, bool reusePins = false, IReadOnlyList<Rect>? preferClear = null,
        IReadOnlyList<(string PartId, Point[] Hull, Rect Box)>? bodyHulls = null,
        Func<LayoutSceneLink, (Point Head, Point Mount)?>? projectMount = null)
    {
        var drawn = new List<Rect>();
        if (viewport.ActualWidth < 64 || viewport.ActualHeight < 40) return drawn;
        var accent = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var line = new Pen(accent, 1.8);
        var guide = new Pen(accent, 1.4) { DashStyle = DashStyles.Dash };
        var halo = new Pen(panel, 3);
        var labels = new List<(Point Position, string Label, Point? LinkStart, Point? LinkEnd)>();
        // 이미 배치된 장치 이름·치수 글자는 남기고 그 영역에서만 안내선을 끊는다.
        var occupied = new List<Rect>(sceneLabels.Count);
        for (var i = 0; i < sceneLabels.Count; i++)
        {
            var rect = sceneLabels[i];
            if (!rect.IsEmpty) occupied.Add(Rect.Inflate(rect, 4, 4));
        }
        if (occupied.Count > 0)
        {
            var holes = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var bounds in occupied) holes.Children.Add(new RectangleGeometry(bounds));
            context.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(viewport.RenderSize)), holes));
        }
        if (guides.Dragging)
        {
            foreach (var measure in Measure(items))
            {
                if (project(measure.From.X, measure.From.Y) is not { } a || project(measure.To.X, measure.To.Y) is not { } b) continue;
                context.DrawLine(halo, a, b);
                context.DrawLine(measure.Gap.HasValue ? line : guide, a, b);
                if (measure.Gap is { } gap) labels.Add((a + (b - a) * 0.5 + new Vector(0, -14), $"{gap:0.###} mm", a, b));
            }
        }
        else
        {
            foreach (var link in guides.Links)
            {
                var mount = projectMount?.Invoke(link);
                if ((mount?.Head ?? anchor(link.SubjectId)) is not { } a ||
                    (mount?.Mount ?? anchor(link.TargetId)) is not { } b) continue;
                if (!plan || !link.ExistingPlanLine)
                {
                    context.DrawLine(halo, a, b);
                    context.DrawLine(line, a, b);
                    if (mount is not null)
                    {
                        context.DrawEllipse(panel, line, a, 3, 3);
                        context.DrawEllipse(panel, line, b, 5, 5);
                    }
                    context.DrawEllipse(accent, null, b, 3, 3);
                }
                labels.Add((a + (b - a) * 0.5 + new Vector(0, plan && link.ExistingPlanLine ? 24 : 0), link.Label, a, b));
            }
            if (guides.Signal.Length > 0 && items.FirstOrDefault(item => item.IsSelected) is { } selected &&
                anchor(selected.Id) is { } tip) labels.Add((tip + new Vector(0, 42), guides.Signal, null, null));
        }

        if (occupied.Count > 0) context.Pop();
        var hasPrefer = preferClear is { Count: > 0 };
        var hasBodies = bodyHulls is { Count: > 0 };

        var nextPins = new Dictionary<string, Rect>();
        var seen = new Dictionary<string, int>();
        var tried = hasBodies ? new HashSet<long>() : null;
        var localOccupied = hasBodies ? new List<Rect>(occupied.Count) : null;
        var localBodies = hasBodies ? new List<(Point[] Hull, Rect Box)>(bodyHulls!.Count) : null;
        var viewportBounds = new Rect(4, 4, Math.Max(0, viewport.ActualWidth - 8), Math.Max(0, viewport.ActualHeight - 8));
        var renderBounds = new Rect(viewport.RenderSize);
        foreach (var (point, label, linkStart, linkEnd) in labels)
        {
            var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Common.ThemeTypeface.Get(viewport, "Ovl.FontWeight.Strong"),
                12, ink, VisualTreeHelper.GetDpi(viewport).PixelsPerDip)
            {
                MaxTextWidth = Math.Min(340, viewport.ActualWidth - 24),
                MaxLineCount = 3,
                Trimming = TextTrimming.CharacterEllipsis
            };
            var width = text.Width + 12;
            var height = text.Height + 6;
            var size = new Size(width, height);
            var rect = default(Rect);
            var key = label + "#" + (seen[label] = seen.GetValueOrDefault(label) + 1);
            // 직전에 놓은 자리가 아직 비어 있으면 그대로 쓴다. 손잡이나 숫자 상자가 겹친 글자만 자리를 다시 찾는다.
            if (reusePins && pins is not null && pins.TryGetValue(key, out var pinned) && Math.Abs(pinned.Width - width) < 0.5 && Math.Abs(pinned.Height - height) < 0.5
                && renderBounds.Contains(pinned) && !IntersectsAny(occupied, pinned) && !IntersectsAny(drawn, pinned))
            {
                rect = pinned;
            }
            else
            {
                // 우선순위: ① 이동선 칸·몸체 모두 회피 → ② 몸체 회피(이동선 허용) → ③ 이동선 칸 회피(몸체 허용) → ④ 이름표·손잡이·숫자 상자만 회피.
                // 몸체 회피 라운드(①·②)는 단일 2차원 탐색으로 묶어, ①에서 실패한 몸체 판정을 ②에서 되풀이하지 않는다.
                var found = false;
                if (hasBodies)
                {
                    var maxX = Math.Max(viewportBounds.Left, viewportBounds.Right - size.Width);
                    var maxY = Math.Max(viewportBounds.Top, viewportBounds.Bottom - size.Height);
                    var idealX = Math.Clamp(point.X - size.Width / 2, viewportBounds.Left, maxX);
                    var idealY = Math.Clamp(point.Y - size.Height / 2, viewportBounds.Top, maxY);
                    var padY = Math.Max(MaxSearch2DRadius, 6 * (size.Height + 3));
                    var searchBox = new Rect(idealX - MaxSearch2DRadius, idealY - padY, MaxSearch2DRadius * 2 + size.Width, padY * 2 + size.Height);
                    if (linkStart is { } segA && linkEnd is { } segB && (segB - segA).LengthSquared >= 3600)
                    {
                        var segMinX = Math.Min(segA.X, segB.X) - size.Width;
                        var segMaxX = Math.Max(segA.X, segB.X) + size.Width;
                        var segMinY = Math.Min(segA.Y, segB.Y) - (size.Height + 3) * 4;
                        var segMaxY = Math.Max(segA.Y, segB.Y) + (size.Height + 3) * 4;
                        searchBox.Union(new Rect(segMinX, segMinY, segMaxX - segMinX, segMaxY - segMinY));
                    }
                    localOccupied!.Clear();
                    for (var i = 0; i < occupied.Count; i++)
                        if (occupied[i].IntersectsWith(searchBox)) localOccupied.Add(occupied[i]);
                    localBodies!.Clear();
                    for (var i = 0; i < bodyHulls!.Count; i++)
                    {
                        var entry = bodyHulls[i];
                        if (entry.Box.IntersectsWith(searchBox)) localBodies.Add((entry.Hull, entry.Box));
                    }
                    var checker = new ObstacleCheck(localOccupied, drawn, preferClear, localBodies, padDrawn: true, avoidPrefer: hasPrefer, avoidBodies: true);
                    found = TryFindClearRect2D(viewportBounds, size, point, linkStart, linkEnd, ref checker, hasPrefer, tried!, out rect);
                }
                for (var round = 2; round < 4 && !found; round++)
                {
                    var avoidPrefer = round == 2;
                    if (avoidPrefer && !hasPrefer) continue;
                    var checker = new ObstacleCheck(occupied, drawn, preferClear, null, padDrawn: round < 3, avoidPrefer, avoidBodies: false);
                    found = TryFindClearRectVertical(viewportBounds, size, point, ref checker, out rect);
                }

                if (!found) continue;
            }

            nextPins[key] = rect;
            drawn.Add(rect);
            context.DrawRoundedRectangle(panel, line, rect, 4, 4);
            context.DrawText(text, rect.TopLeft + new Vector(6, 3));
        }
        if (pins is not null)
        {
            pins.Clear();
            foreach (var (key, value) in nextPins) pins[key] = value;
        }
        return drawn;
    }

    private static bool IntersectsAny(List<Rect> rects, Rect target)
    {
        for (var i = 0; i < rects.Count; i++)
            if (rects[i].IntersectsWith(target)) return true;
        return false;
    }

    private static bool TryFindClearRectVertical(Rect bounds, Size size, Point anchor, ref ObstacleCheck checker, out Rect result)
    {
        var maxX = Math.Max(bounds.Left, bounds.Right - size.Width);
        var maxY = Math.Max(bounds.Top, bounds.Bottom - size.Height);
        var idealX = Math.Clamp(anchor.X - size.Width / 2, bounds.Left, maxX);
        var idealY = Math.Clamp(anchor.Y - size.Height / 2, bounds.Top, maxY);
        var rect = new Rect(idealX, idealY, size.Width, size.Height);
        if (!checker.IsBlocked(rect))
        {
            result = rect;
            return true;
        }
        for (var step = 1; step <= 12; step++)
        {
            var offset = (step + 1) / 2 * (size.Height + 3);
            rect.Y = Math.Clamp(idealY + (step % 2 == 1 ? -offset : offset), bounds.Top, maxY);
            if (!checker.IsBlocked(rect))
            {
                result = rect;
                return true;
            }
        }
        result = default;
        return false;
    }

    private static bool TryFindClearRect2D(Rect bounds, Size size, Point anchor, Point? linkStart, Point? linkEnd,
        ref ObstacleCheck checker, bool hasPrefer, HashSet<long> seenGrid, out Rect result)
    {
        var maxX = Math.Max(bounds.Left, bounds.Right - size.Width);
        var maxY = Math.Max(bounds.Top, bounds.Bottom - size.Height);
        var idealX = Math.Clamp(anchor.X - size.Width / 2, bounds.Left, maxX);
        var idealY = Math.Clamp(anchor.Y - size.Height / 2, bounds.Top, maxY);
        var hasFallback = false;
        var fallback = default(Rect);
        var fallbackFromRing = false;
        var fallbackRing = int.MaxValue;
        var fallbackCandidate = default(RingCandidate);

        // 1단계: 기존과 같은 세로 줄(중점 위·아래)을 먼저 찾아, 위아래로 열린 자리가 있으면 불필요하게 옆으로 치우치지 않게 한다.
        if (TryVerticalColumn2D(bounds, maxX, maxY, size, idealX, idealY, 12, ref checker, hasPrefer, ref hasFallback, ref fallback, out result)) return true;

        // 2단계: 긴 연결선이면 선 위의 다른 지점(중점 양쪽) 위·아래 가까운 빈 자리를 먼저 본다.
        if (linkStart is { } segStart && linkEnd is { } segEnd && (segEnd - segStart).LengthSquared >= 3600)
        {
            for (var i = 0; i < SegmentFractions.Length; i++)
            {
                var along = segStart + (segEnd - segStart) * SegmentFractions[i];
                if (TryVerticalColumn2D(bounds, maxX, maxY, size, along.X - size.Width / 2, along.Y - size.Height / 2, 6, ref checker, hasPrefer, ref hasFallback, ref fallback, out result)) return true;
            }
        }

        // 3단계: 위 두 단계가 모두 막히면 선호 지점 주변 MaxSearch2DRadius 안에서 고리 확장 탐색을 수행하고, 못 찾으면 다음 라운드로 넘긴다.
        const double stepX = 16;
        const double stepY = 12;
        const double maxRadiusSq = MaxSearch2DRadius * MaxSearch2DRadius;
        var maxStepsX = (int)Math.Ceiling(MaxSearch2DRadius / stepX);
        var maxStepsY = (int)Math.Ceiling(MaxSearch2DRadius / stepY);
        var minIx = Math.Max(-maxStepsX, -(int)Math.Ceiling((idealX - bounds.Left) / stepX));
        var maxIx = Math.Min(maxStepsX, (int)Math.Ceiling((maxX - idealX) / stepX));
        var minIy = Math.Max(-maxStepsY, -(int)Math.Ceiling((idealY - bounds.Top) / stepY));
        var maxIy = Math.Min(maxStepsY, (int)Math.Ceiling((maxY - idealY) / stepY));
        var maxRing = Math.Max(Math.Max(-minIx, maxIx), Math.Max(-minIy, maxIy));
        seenGrid.Clear();
        seenGrid.Add(PackGrid((int)Math.Round(idealX), (int)Math.Round(idealY)));

        for (var ring = 1; ring <= maxRing; ring += ring < 5 ? 1 : 2)
        {
            var stride = ring <= 5 ? 1 : 2;
            var hasBest = false;
            var best = default(RingCandidate);
            var collectFallback = hasPrefer && (!hasFallback || (fallbackFromRing && ring == fallbackRing));
            var xStart = Math.Max(minIx, -ring);
            var xEnd = Math.Min(maxIx, ring);
            if (-ring >= minIy)
                for (var ix = xStart; ix <= xEnd; ix += stride)
                    ConsiderCandidate(ix, -ring, ring, bounds, maxX, maxY, idealX, idealY, size, anchor, linkStart, linkEnd, maxRadiusSq, seenGrid, ref checker, hasPrefer, collectFallback, ref hasBest, ref best, ref hasFallback, ref fallbackFromRing, ref fallbackRing, ref fallbackCandidate);
            if (ring <= maxIy)
                for (var ix = xStart; ix <= xEnd; ix += stride)
                    ConsiderCandidate(ix, ring, ring, bounds, maxX, maxY, idealX, idealY, size, anchor, linkStart, linkEnd, maxRadiusSq, seenGrid, ref checker, hasPrefer, collectFallback, ref hasBest, ref best, ref hasFallback, ref fallbackFromRing, ref fallbackRing, ref fallbackCandidate);
            var yStart = Math.Max(minIy, -ring + stride);
            var yEnd = Math.Min(maxIy, ring - stride);
            if (-ring >= minIx)
                for (var iy = yStart; iy <= yEnd; iy += stride)
                    ConsiderCandidate(-ring, iy, ring, bounds, maxX, maxY, idealX, idealY, size, anchor, linkStart, linkEnd, maxRadiusSq, seenGrid, ref checker, hasPrefer, collectFallback, ref hasBest, ref best, ref hasFallback, ref fallbackFromRing, ref fallbackRing, ref fallbackCandidate);
            if (ring <= maxIx)
                for (var iy = yStart; iy <= yEnd; iy += stride)
                    ConsiderCandidate(ring, iy, ring, bounds, maxX, maxY, idealX, idealY, size, anchor, linkStart, linkEnd, maxRadiusSq, seenGrid, ref checker, hasPrefer, collectFallback, ref hasBest, ref best, ref hasFallback, ref fallbackFromRing, ref fallbackRing, ref fallbackCandidate);

            if (hasBest)
            {
                result = best.Rect;
                return true;
            }
        }

        if (hasFallback)
        {
            result = fallbackFromRing ? fallbackCandidate.Rect : fallback;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryVerticalColumn2D(Rect bounds, double maxX, double maxY, Size size,
        double columnX, double baseY, int maxSteps, ref ObstacleCheck checker, bool hasPrefer,
        ref bool hasFallback, ref Rect fallback, out Rect found)
    {
        var clampedX = Math.Clamp(columnX, bounds.Left, maxX);
        var clampedY = Math.Clamp(baseY, bounds.Top, maxY);
        var probe = new Rect(clampedX, clampedY, size.Width, size.Height);
        if (!checker.IsBlockedCore(probe))
        {
            if (!hasPrefer || !checker.IsBlockedPrefer(probe))
            {
                found = probe;
                return true;
            }
            if (!hasFallback) { hasFallback = true; fallback = probe; }
        }

        for (var step = 1; step <= maxSteps; step++)
        {
            var offset = (step + 1) / 2 * (size.Height + 3);
            probe.Y = Math.Clamp(clampedY + (step % 2 == 1 ? -offset : offset), bounds.Top, maxY);
            if (!checker.IsBlockedCore(probe))
            {
                if (!hasPrefer || !checker.IsBlockedPrefer(probe))
                {
                    found = probe;
                    return true;
                }
                if (!hasFallback) { hasFallback = true; fallback = probe; }
            }
        }

        found = default;
        return false;
    }

    private static void ConsiderCandidate(int ix, int iy, int ring, Rect bounds, double maxX, double maxY,
        double idealX, double idealY, Size size, Point anchor, Point? linkStart, Point? linkEnd,
        double maxRadiusSq, HashSet<long> seenGrid, ref ObstacleCheck checker, bool hasPrefer, bool collectFallback,
        ref bool hasBest, ref RingCandidate best,
        ref bool hasFallback, ref bool fallbackFromRing, ref int fallbackRing, ref RingCandidate fallbackCandidate)
    {
        const double stepX = 16;
        const double stepY = 12;
        var rawX = idealX + ix * stepX;
        var rawY = idealY + iy * stepY;
        var clamped = rawX < bounds.Left || rawX > maxX || rawY < bounds.Top || rawY > maxY;
        var cx = clamped ? Math.Clamp(rawX, bounds.Left, maxX) : rawX;
        var cy = clamped ? Math.Clamp(rawY, bounds.Top, maxY) : rawY;
        var dx = cx - idealX;
        var dy = cy - idealY;
        if (dx * dx + dy * dy > maxRadiusSq) return;
        if (clamped && !seenGrid.Add(PackGrid((int)Math.Round(cx), (int)Math.Round(cy)))) return;
        var candidateRect = new Rect(cx, cy, size.Width, size.Height);
        if (!hasBest && !collectFallback)
        {
            if (checker.IsBlockedCore(candidateRect)) return;
            if (hasPrefer && checker.IsBlockedPrefer(candidateRect)) return;
            var center0 = new Point(cx + size.Width / 2, cy + size.Height / 2);
            var distAnchor0 = (center0 - anchor).LengthSquared;
            var score0 = linkStart is { } a0 && linkEnd is { } b0
                ? DistanceToSegmentSquared(center0, a0, b0) + 0.25 * distAnchor0
                : distAnchor0;
            best = new RingCandidate(candidateRect, score0, iy, Math.Abs(ix), ix);
            hasBest = true;
            return;
        }
        if (checker.IsBlockedCore(candidateRect)) return;
        var center = new Point(cx + size.Width / 2, cy + size.Height / 2);
        var distAnchor = (center - anchor).LengthSquared;
        var score = linkStart is { } a && linkEnd is { } b
            ? DistanceToSegmentSquared(center, a, b) + 0.25 * distAnchor
            : distAnchor;
        var entry = new RingCandidate(candidateRect, score, iy, Math.Abs(ix), ix);
        if (hasPrefer && checker.IsBlockedPrefer(candidateRect))
        {
            if (collectFallback && (!hasFallback || entry.IsBetterThan(in fallbackCandidate)))
            {
                hasFallback = true;
                fallbackFromRing = true;
                fallbackRing = ring;
                fallbackCandidate = entry;
            }
            return;
        }
        if (!hasBest || entry.IsBetterThan(in best))
        {
            best = entry;
            hasBest = true;
        }
    }

    private static long PackGrid(int x, int y) => ((long)x << 32) | (uint)y;

    private static double DistanceToSegmentSquared(Point p, Point a, Point b)
    {
        var ab = b - a;
        var lenSq = ab.LengthSquared;
        if (lenSq < 1e-9) return (p - a).LengthSquared;
        var t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / lenSq, 0, 1);
        var nearest = a + ab * t;
        return (p - nearest).LengthSquared;
    }
}
