using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>두 시점 모두 같은 XY 바닥 외곽과 간격을 투영한다. 가이드는 배치나 스냅을 바꾸지 않는다.</summary>
internal static class SceneEditGuides
{
    internal readonly record struct Guide(Point From, Point To, double? Gap = null);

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

    internal static void Draw(FrameworkElement viewport, DrawingContext context, LayoutSceneGuides guides,
        IEnumerable<LayoutItem> items, Func<double, double, Point?> project, Func<string, Point?> anchor, IReadOnlyList<Rect> sceneLabels, bool plan)
    {
        if (viewport.ActualWidth < 64 || viewport.ActualHeight < 40) return;
        var accent = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var line = new Pen(accent, 1.8);
        var guide = new Pen(accent, 1.4) { DashStyle = DashStyles.Dash };
        var halo = new Pen(panel, 3);
        var labels = new List<(Point Position, string Label)>();
        // 이미 배치된 장치 이름·치수 글자는 남기고 그 영역에서만 안내선을 끊는다.
        var occupied = sceneLabels.Where(rect => !rect.IsEmpty).Select(rect => Rect.Inflate(rect, 4, 4)).ToList();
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
                if (measure.Gap is { } gap) labels.Add((a + (b - a) * 0.5 + new Vector(0, -14), $"{gap:0.###} mm"));
            }
        }
        else
        {
            foreach (var link in guides.Links)
            {
                if (anchor(link.SubjectId) is not { } a || anchor(link.TargetId) is not { } b) continue;
                if (!plan || !link.ExistingPlanLine)
                {
                    context.DrawLine(halo, a, b);
                    context.DrawLine(line, a, b);
                    context.DrawEllipse(accent, null, b, 3, 3);
                }
                labels.Add((a + (b - a) * 0.5 + new Vector(0, plan && link.ExistingPlanLine ? 24 : 0), link.Label));
            }
            if (guides.Signal.Length > 0 && items.FirstOrDefault(item => item.IsSelected) is { } selected &&
                anchor(selected.Id) is { } tip) labels.Add((tip + new Vector(0, 42), guides.Signal));
        }

        if (occupied.Count > 0) context.Pop();
        foreach (var (point, label) in labels)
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
            var rect = new Rect(Math.Clamp(point.X - width / 2, 4, Math.Max(4, viewport.ActualWidth - width - 4)),
                Math.Clamp(point.Y - height / 2, 4, Math.Max(4, viewport.ActualHeight - height - 4)), width, height);
            var top = rect.Y;
            for (var step = 1; step <= 12 && occupied.Any(other => other.IntersectsWith(rect)); step++)
            {
                var offset = (step + 1) / 2 * (height + 3);
                rect.Y = Math.Clamp(top + (step % 2 == 1 ? -offset : offset), 4, Math.Max(4, viewport.ActualHeight - height - 4));
            }
            if (occupied.Any(other => other.IntersectsWith(rect))) continue;
            occupied.Add(rect);
            context.DrawRoundedRectangle(panel, line, rect, 4, 4);
            context.DrawText(text, rect.TopLeft + new Vector(6, 3));
        }
    }
}
