using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OpenVisionLab.MachineStudio.Theme;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

public sealed partial class SceneDraftPreviewLayer
{
    private readonly List<(Point Start, Point End)> _links = [];
    private readonly List<(Point At, string Label, string Color)> _markers = [];
    private Point[]? _detection;
    private string? _dragKey;
    private string[] _overlaps = [];

    private string? _emphasizedStop;
    private static readonly DependencyProperty StopEmphasisProperty = DependencyProperty.Register(
        "StopEmphasis", typeof(double), typeof(SceneDraftPreviewLayer),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    private void UpdateStopEmphasis(string? deviceId)
    {
        if (_emphasizedStop == deviceId) return;
        _emphasizedStop = deviceId;
        if (deviceId is null || OvlMotion.IsReduced)
        {
            BeginAnimation(StopEmphasisProperty, null);
            return;
        }

        // Only the attention ring fades. The recorded location and stop label stay fixed.
        var duration = TryFindResource("Ovl.Motion.Ms220") is Duration value ? value : new Duration(TimeSpan.FromMilliseconds(220));
        BeginAnimation(StopEmphasisProperty, new DoubleAnimation(1, 0, duration) { FillBehavior = FillBehavior.Stop });
    }

    private string UpdateFlow()
    {
        _links.Clear();
        _markers.Clear();
        _detection = null;
        if (DataContext is not MainViewModel main || !IsVisible)
        {
            UpdateStopEmphasis(null);
            return string.Empty;
        }
        var layout = main.Layout;
        if (layout.AlarmDeviceId is null) UpdateStopEmphasis(null);
        bool dragging = main.Navigation.IsEquipmentWorkspace && layout.IsHintDragging && layout.SelectionCount == 1;
        if (!dragging) _dragKey = null;
        if (layout.ConveyorLinks.Count == 0 && layout.AlarmDeviceId is null && !dragging) return string.Empty;
        var items = layout.SceneItems;
        LayoutItem? Find(string id) => items.FirstOrDefault(i => i.Id == id);
        var model = Scene3D is { IsVisible: true } view ? view.Model : null;
        Point? Center(LayoutItem item) => model?.GetPartBounds(item.Id) is { } box
            ? Project(box.CenterX, box.CenterY, box.MaxZ)
            : Project(item.CurrentX, item.CurrentY, item.CurrentVerticalBaseElevation + item.CurrentVerticalHeight);
        foreach (var link in layout.ConveyorLinks)
        {
            if (Find(link.From) is not { } from || Find(link.To) is not { } to) continue;
            Point? left, right;
            if (model is not null)
            {
                var band = model.Shapes.FirstOrDefault(shape => shape.PartId == "__unit-transfer-" + to.UnitId);
                if (band is null) continue;
                var angle = band.RotationDegrees * Math.PI / 180;
                double dx = Math.Cos(angle) * band.SizeX / 2, dy = Math.Sin(angle) * band.SizeX / 2;
                left = Project(band.X - dx, band.Y - dy, band.Elevation + band.SizeZ / 2);
                right = Project(band.X + dx, band.Y + dy, band.Elevation + band.SizeZ / 2);
            }
            else
            {
                left = Center(from);
                right = Center(to);
            }
            if (left is not { } start || right is not { } end) continue;
            var span = end - start;
            if (span.Length < 20) continue;
            // Use the free length of the projected strip, leaving labels in their stable positions.
            var length = span.Length;
            var direction = span / length;
            for (var size = Math.Min(68, length - 4); size >= 14; size -= 6)
            {
                bool placed = false;
                foreach (var position in new[] { 0.5, 0.25, 0.75, 0, 1 })
                {
                    var a = start + direction * (2 + (length - size - 4) * position);
                    var b = a + direction * size;
                    if (model is not null)
                    {
                        var bounds = new Rect(TranslatePoint(a, Scene3D!), TranslatePoint(b, Scene3D!));
                        if (Scene3D!.IntersectsSceneLabel(Rect.Inflate(bounds, 6, 6))) continue;
                    }
                    _links.Add((a, b));
                    placed = true;
                    break;
                }
                if (placed) break;
            }
        }
        if (layout.AlarmDeviceId is { } id && Find(id) is { } alarm && Center(alarm) is { } point)
        {
            if (alarm.Kind == LayoutItemKind.Conveyor && model is not null &&
                layout.Items.Count(i => i.Kind == LayoutItemKind.Conveyor && i.UnitId == alarm.UnitId) == 1 &&
                model.Parts.Where(part => part.UnitId == alarm.UnitId && part.Kind == LayoutItemKind.Workpiece &&
                    !part.IsSelectable).Take(2).ToArray() is [var product] &&
                model.GetPartBounds(product.Id) is { } bounds &&
                Project(bounds.CenterX, bounds.CenterY, bounds.MaxZ) is { } stopped)
                point = stopped;
            UpdateStopEmphasis(id);
            _markers.Add((point, OpenVisionLanguageService.T("Scene.Flow.Stopped") + " · " + layout.PartLabel(alarm), "Ovl.bad"));
        }
        if (dragging && layout.SelectedItem is { Component: { } part } moving && layout.Definition is { } definition)
        {
            var key = FormattableString.Invariant($"{part.Id}:{moving.CurrentX}:{moving.CurrentY}");
            if (_dragKey != key)
            {
                _dragKey = key;
                _overlaps = SceneFlowReview.Overlaps(main.CurrentProject, definition, part);
            }
            if (_overlaps.Length > 0 && Center(moving) is { } at && Find(_overlaps[0]) is { } other)
                _markers.Add((at, OpenVisionLanguageService.T("Scene.Flow.Overlap") + " · " + layout.PartLabel(other), "Ovl.bad"));
            if (moving.Kind == LayoutItemKind.DigitalSensor)
            {
                var center = main.CurrentProject.Devices.FirstOrDefault(d => d.Id == part.BehaviorBindingId)?.Sensor?.DetectionCenterY;
                double angle = center.HasValue ? 0 : moving.CurrentRotationDegrees * Math.PI / 180;
                Point? Corner(int u, int v)
                {
                    var dx = u * moving.CurrentWidth / 2;
                    var dy = v * moving.CurrentHeight / 2;
                    return Project(moving.CurrentX + dx * Math.Cos(angle) - dy * Math.Sin(angle),
                        (center ?? moving.CurrentY) + dx * Math.Sin(angle) + dy * Math.Cos(angle), 81.5);
                }
                if (Corner(-1, -1) is { } a && Corner(1, -1) is { } b && Corner(1, 1) is { } c && Corner(-1, 1) is { } d)
                    _detection = [a, b, c, d];
            }
        }
        return string.Join("|", _links) + string.Join("|", _markers) + _dragKey;
    }

    // The drawing layer lets scene gestures pass through. Only the action buttons accept input.
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    private void PositionStopActions()
    {
        if (Children.Count < 2 || Children[0] is not StackPanel actions || Children[1] is not Button target) return;
        if (DataContext is not MainViewModel { Layout.AlarmDeviceId: not null } || _markers.Count == 0 ||
            !new Rect(RenderSize).Contains(_markers[0].At))
        {
            target.Visibility = actions.Visibility = Visibility.Collapsed;
            return;
        }
        var (at, label, _) = _markers[0];
        var button = (Button)actions.Children[0];
        var text = (TextBlock)button.Content;
        text.Text = label;
        target.Visibility = actions.Visibility = Visibility.Visible;
        SetLeft(target, at.X - target.Width / 2);
        SetTop(target, at.Y - target.Height / 2);
        actions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(actions, Math.Clamp(at.X - actions.DesiredSize.Width / 2, 3, Math.Max(3, ActualWidth - actions.DesiredSize.Width - 3)));
        SetTop(actions, at.Y > 80 ? at.Y - 76 : at.Y + 24);
    }

    private void DrawFlow(DrawingContext dc)
    {
        if (_links.Count == 0 && _markers.Count == 0 && _detection is null) return;
        var accent = (Brush)FindResource("Ovl.cta-bg");
        var panel = (Brush)FindResource("Ovl.panel");
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        foreach (var (start, end) in _links)
        {
            var direction = end - start;
            direction.Normalize();
            var wing = new Vector(-direction.Y, direction.X) * 5;
            foreach (var pen in new[] { new Pen(panel, 5), new Pen(accent, 2.5) })
            {
                dc.DrawLine(pen, start, end);
                dc.DrawLine(pen, end - direction * 9 + wing, end);
                dc.DrawLine(pen, end - direction * 9 - wing, end);
            }
        }
        if (_detection is { } corners)
        {
            var outline = new Pen(accent, 2) { DashStyle = DashStyles.Dash };
            for (int i = 0; i < corners.Length; i++) dc.DrawLine(outline, corners[i], corners[(i + 1) % corners.Length]);
        }
        foreach (var (at, label, color) in _markers)
        {
            var brush = (Brush)FindResource(color);
            var pen = new Pen(brush, 2);
            dc.DrawEllipse(null, new Pen(panel, 5), at, 11, 11);
            dc.DrawEllipse(null, pen, at, 11, 11);
            if (_emphasizedStop is not null && at == _markers[0].At && !OvlMotion.IsReduced &&
                GetValue(StopEmphasisProperty) is double strength && strength > 0)
            {
                var radius = 23 - strength * 9;
                dc.PushOpacity(strength);
                dc.DrawEllipse(null, pen, at, radius, radius);
                dc.Pop();
            }
            var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Common.ThemeTypeface.Get(this, "Ovl.FontWeight.Strong"), 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = Math.Max(1, Math.Min(240, ActualWidth - 24)), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            var width = text.Width + 14;
            var x = Math.Clamp(at.X - width / 2, 3, Math.Max(3, ActualWidth - width - 3));
            if (!new Rect(RenderSize).Contains(at)) continue;
            var y = at.Y > 80 ? at.Y - 66 : at.Y + 24;
            dc.DrawLine(new Pen(brush, 1), new Point(at.X, at.Y + (y < at.Y ? -12 : 12)), new Point(at.X, y < at.Y ? y + text.Height + 6 : y));
            if (Children.Count > 0 && Children[0].Visibility == Visibility.Visible && at == _markers[0].At) continue;
            dc.DrawRoundedRectangle(panel, pen, new Rect(x, y, width, text.Height + 6), 4, 4);
            dc.DrawText(text, new Point(x + 7, y + 3));
        }
        dc.Pop();
    }
}
