using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OpenVisionLab;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.View.Scene;

internal static class ObservedSequenceConnectionOverlay
{
    private const double StrokeWidth = 2;
    private static readonly ConditionalWeakTable<FrameworkElement, DashStyle> ActiveDashes = new();
    private static readonly DoubleAnimation DashAnimation = CreateDashAnimation();

    public static void Draw(FrameworkElement viewport, DrawingContext drawing, SimulationSnapshot snapshot, string? activeRunId,
        Func<string, string, string, Point?> projectPart)
    {
        var line = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var pen = new Pen(line, StrokeWidth);
        Pen? animatedPen = null;
        bool canAnimate = viewport.IsVisible && !OvlMotion.IsReduced;
        var bounds = new Rect(viewport.RenderSize);
        var pixelsPerDip = VisualTreeHelper.GetDpi(viewport).PixelsPerDip;
        foreach (var observed in snapshot.ObservedSequenceConnections)
        {
            var link = observed.Connection;
            if (observed.RuntimeGeneration != snapshot.RuntimeGeneration ||
                projectPart(link.SensorComponentId, link.SensorDeviceId, link.UnitId) is not { } sensor ||
                projectPart(link.ConveyorComponentId, link.ConveyorDeviceId, link.UnitId) is not { } conveyor ||
                !bounds.Contains(sensor) || !bounds.Contains(conveyor)) continue;

            // Motion indicates a step visited in the live run. The mark does not encode a signal value.
            Vector direction = conveyor - sensor;
            if (direction.Length > 4)
            {
                direction.Normalize();
                var arrowBase = conveyor - 7 * direction;
                var side = new Vector(-direction.Y, direction.X) * 4;
                var edgePen = canAnimate && IsLiveObservation(activeRunId, observed.RunId)
                    ? animatedPen ??= new Pen(line, StrokeWidth) { DashStyle = ActiveDashes.GetValue(viewport, static _ => CreateDashes()) }
                    : pen;
                drawing.DrawLine(edgePen, sensor, conveyor);
                drawing.DrawLine(pen, conveyor, arrowBase + side);
                drawing.DrawLine(pen, conveyor, arrowBase - side);
            }

            string key = observed.CommandObservedTick.HasValue ? "Scene.ObservedSequenceLink.Command" : "Scene.ObservedSequenceLink.Wait";
            var text = new FormattedText(OpenVisionLanguageService.T(key), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, Common.ThemeTypeface.Get(viewport), 11, ink, pixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, bounds.Width - 16),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            double width = text.Width + 8, height = text.Height + 4;
            var label = new Point(Math.Clamp((sensor.X + conveyor.X - width) / 2, 0, Math.Max(0, bounds.Width - width)),
                Math.Clamp((sensor.Y + conveyor.Y) / 2 - height - 3, 0, Math.Max(0, bounds.Height - height)));
            drawing.DrawRoundedRectangle(panel, null, new Rect(label, new Size(width, height)), 3, 3);
            drawing.DrawText(text, label + new Vector(4, 2));
        }
        if (animatedPen is null) Stop(viewport);
    }

    internal static bool IsLiveObservation(string? activeRunId, string observationRunId) =>
        activeRunId is not null && string.Equals(activeRunId, observationRunId, StringComparison.Ordinal);

    internal static DashStyle CreateDashes()
    {
        var style = new DashStyle([6 / StrokeWidth, 5 / StrokeWidth], 0);
        style.BeginAnimation(DashStyle.OffsetProperty, DashAnimation);
        return style;
    }

    public static void Stop(FrameworkElement viewport)
    {
        if (!ActiveDashes.TryGetValue(viewport, out var style)) return;
        style.BeginAnimation(DashStyle.OffsetProperty, null);
        ActiveDashes.Remove(viewport);
    }

    private static DoubleAnimation CreateDashAnimation()
    {
        // SVG uses pixels; WPF DashStyle lengths and offsets are multiples of the pen thickness.
        var animation = new DoubleAnimation(0, -22 / StrokeWidth, TimeSpan.FromSeconds(.7)) { RepeatBehavior = RepeatBehavior.Forever };
        animation.Freeze();
        return animation;
    }
}
