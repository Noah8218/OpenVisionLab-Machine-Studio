using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>관측 순번은 빈 위치까지 포함한다. 기록에 없는 중간 경로와 높이는 만들지 않는다.</summary>
public sealed record ArchivedProductPath(IReadOnlyList<Point?> Positions, int SelectedIndex)
{
    internal void Draw(MachineScene3DViewport viewport, DrawingContext drawing)
    {
        var accent = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        var border = new Pen(panel, 2);
        var ring = new Pen(accent, 2);
        var pixelsPerDip = VisualTreeHelper.GetDpi(viewport).PixelsPerDip;
        var occupied = new HashSet<(int, int)>();

        // 같은 위치에서 반복 기록하면 선택 시점의 기호와 번호가 우선이다.
        if (Positions[SelectedIndex] is { } xy && viewport.ProjectToScreen(xy.X, xy.Y, 0) is { } selected)
            occupied.Add(((int)(selected.X / 30), (int)(selected.Y / 24)));
        for (var i = 0; i < Positions.Count; i++)
            if (i != SelectedIndex) DrawPoint(i);
        DrawPoint(SelectedIndex);

        void DrawPoint(int index)
        {
            if (Positions[index] is not { } xy || viewport.ProjectToScreen(xy.X, xy.Y, 0) is not { } point ||
                point.X < 0 || point.X > viewport.ActualWidth || point.Y < 0 || point.Y > viewport.ActualHeight) return;
            var cell = ((int)(point.X / 30), (int)(point.Y / 24));
            if (index == SelectedIndex)
            {
                drawing.DrawEllipse(panel, ring, point, 9, 9);
                drawing.DrawEllipse(accent, null, point, 5, 5);
            }
            else if (index < SelectedIndex)
                drawing.DrawRectangle(accent, border, new Rect(point.X - 5, point.Y - 5, 10, 10));
            else drawing.DrawEllipse(panel, ring, point, 5, 5);
            if (index != SelectedIndex && !occupied.Add(cell)) return;
            var number = new FormattedText((index + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, Common.ThemeTypeface.Get(viewport), 12, ink, pixelsPerDip);
            var label = new Rect(Math.Clamp(point.X - number.Width / 2 - 3, 0, Math.Max(0, viewport.ActualWidth - number.Width - 6)),
                point.Y >= number.Height + 16 ? point.Y - number.Height - 14 : point.Y + 12, number.Width + 6, number.Height + 2);
            drawing.DrawRoundedRectangle(panel, index == SelectedIndex ? ring : null, label, 3, 3);
            drawing.DrawText(number, label.TopLeft + new Vector(3, 1));
        }
    }
}
