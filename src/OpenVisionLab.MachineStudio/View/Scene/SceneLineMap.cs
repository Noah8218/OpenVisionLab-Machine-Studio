using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>장비 배치의 실제 XY 좌표와 현재 시점만 표시한다. 격리된 유닛 바깥의 장치도 지도에는 남는다.</summary>
public sealed class SceneLineMap : FrameworkElement
{
    public static readonly DependencyProperty Scene2DProperty = DependencyProperty.Register(nameof(Scene2D), typeof(MachineSceneViewport), typeof(SceneLineMap));
    public static readonly DependencyProperty Scene3DProperty = DependencyProperty.Register(nameof(Scene3D), typeof(MachineScene3DViewport), typeof(SceneLineMap));
    public static readonly DependencyProperty ShowUnitCommandProperty = DependencyProperty.Register(nameof(ShowUnitCommand), typeof(ICommand), typeof(SceneLineMap));
    public static readonly DependencyProperty ShowOverviewCommandProperty = DependencyProperty.Register(nameof(ShowOverviewCommand), typeof(ICommand), typeof(SceneLineMap));
    public static readonly DependencyProperty HoverNameProperty = DependencyProperty.Register(nameof(HoverName), typeof(string), typeof(SceneLineMap));

    private MachineLayoutViewModel? _layout;
    private SceneViewportProjection _map;
    private readonly Dictionary<string, Rect> _units = [];
    private string? _hover;
    private Point? _lastPointer;

    public SceneLineMap()
    {
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        IsVisibleChanged += (_, _) => Subscribe();
        DataContextChanged += (_, _) => Subscribe();
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
        CommandBindings.Add(new CommandBinding(NavigationCommands.BrowseHome, (_, _) => ShowAll()));
        Common.AppearanceRedraw.Attach(this);
    }

    public MachineSceneViewport Scene2D { get => (MachineSceneViewport)GetValue(Scene2DProperty); set => SetValue(Scene2DProperty, value); }
    public MachineScene3DViewport Scene3D { get => (MachineScene3DViewport)GetValue(Scene3DProperty); set => SetValue(Scene3DProperty, value); }
    public ICommand ShowUnitCommand { get => (ICommand)GetValue(ShowUnitCommandProperty); set => SetValue(ShowUnitCommandProperty, value); }
    public ICommand ShowOverviewCommand { get => (ICommand)GetValue(ShowOverviewCommandProperty); set => SetValue(ShowOverviewCommandProperty, value); }
    public string? HoverName { get => (string?)GetValue(HoverNameProperty); private set => SetValue(HoverNameProperty, value); }

    private void Subscribe()
    {
        Unsubscribe();
        if (!IsVisible || !IsLoaded || DataContext is not MachineLayoutViewModel layout) return;
        _layout = layout;
        layout.PropertyChanged += OnLayoutChanged;
        Scene2D.SceneRendered += OnSceneRendered;
        Scene3D.SceneRendered += OnSceneRendered;
        InvalidateVisual();
    }

    private void Unsubscribe()
    {
        if (_layout is null) return;
        _layout.PropertyChanged -= OnLayoutChanged;
        Scene2D.SceneRendered -= OnSceneRendered;
        Scene3D.SceneRendered -= OnSceneRendered;
        _layout = null;
        _lastPointer = null;
        _hover = null;
        HoverName = null;
    }

    private void OnSceneRendered(object? sender, EventArgs e) => InvalidateVisual();

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineLayoutViewModel.UnitOverviewItems) or nameof(MachineLayoutViewModel.SceneItems)
            or nameof(MachineLayoutViewModel.IsLargeOverview)) InvalidateVisual();
    }

    internal static SceneViewportProjection Fit(Rect extent, Size size)
    {
        var scale = Math.Min((size.Width - 12) / Math.Max(1, extent.Width), (size.Height - 12) / Math.Max(1, extent.Height));
        return new(extent.Left, extent.Top, scale, (size.Width - extent.Width * scale) / 2, (size.Height - extent.Height * scale) / 2);
    }

    private static SceneViewportGeometry Footprint(LayoutItem item) =>
        new(item.CurrentX, item.CurrentY, item.Width, item.Height, item.RotationDegrees);

    private Rect ToMap(Rect rect) => new(_map.ToScreen(rect.Left, rect.Top), _map.ToScreen(rect.Right, rect.Bottom));

    private Point? Center(SceneViewportProjection? plan)
    {
        if (Scene3D.IsVisible) return new Point(Scene3D.OrbitTarget.X, Scene3D.OrbitTarget.Y);
        if (plan is { CanMapToWorld: true } projection)
            return projection.ToWorld(new Point(Scene2D.ActualWidth / 2, Scene2D.ActualHeight / 2));
        return null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_layout is not { } layout || ActualWidth <= 12 || ActualHeight <= 12) return;
        var accent = (Brush)FindResource("Ovl.cta-bg");
        var text = (Brush)FindResource("Ovl.text");
        var muted = (Brush)FindResource("Ovl.muted");
        var line = (Brush)FindResource("Ovl.line2");
        var frame = new Rect(1, 1, ActualWidth - 2, ActualHeight - 2);
        dc.DrawRectangle((Brush)FindResource("Ovl.bg"), new Pen(IsKeyboardFocused ? accent : line, IsKeyboardFocused ? 2 : 1), frame);
        _units.Clear();
        var extent = Rect.Empty;
        foreach (var item in layout.Items)
        {
            var part = Footprint(item);
            if (!part.IsFinite) continue;
            var bounds = Rect.Empty;
            foreach (var corner in part.GetFootprintCorners()) bounds.Union(corner);
            extent.Union(bounds);
            if (item.UnitId is { } id) _units[id] = _units.TryGetValue(id, out var unit) ? Rect.Union(unit, bounds) : bounds;
        }
        if (extent.IsEmpty) return;

        var visible = Rect.Empty;
        var plan = Scene2D.IsVisible ? Scene2D.CurrentViewProjection : null;
        if (plan is { IsObliqueView: false } projection)
        {
            visible = new Rect(projection.ToWorld(default), projection.ToWorld(new Point(Scene2D.ActualWidth, Scene2D.ActualHeight)));
            extent.Union(visible);
        }
        var center = Center(plan);
        if (center is { } target) extent.Union(target);
        _map = Fit(extent, RenderSize);
        foreach (var (id, unit) in _units)
        {
            var rect = ToMap(unit);
            rect.Inflate(1, 1);
            dc.DrawRectangle(null, id == layout.ActiveUnitId ? new Pen(accent, 2) : new Pen(id == _hover ? text : line, 1), rect);
        }
        foreach (var item in layout.Items)
        {
            var part = Footprint(item);
            if (!part.IsFinite) continue;
            var point = _map.ToScreen(part.X, part.Y);
            var width = Math.Max(1, part.Width * _map.Scale);
            var height = Math.Max(1, part.Height * _map.Scale);
            if (part.RotationDegrees != 0) dc.PushTransform(new RotateTransform(part.RotationDegrees, point.X, point.Y));
            var brush = item.UnitId is not null && item.UnitId == layout.ActiveUnitId ? accent : muted;
            dc.DrawRectangle(brush, null, new Rect(point.X - width / 2, point.Y - height / 2, width, height));
            if (part.RotationDegrees != 0) dc.Pop();
        }
        if (!visible.IsEmpty)
        {
            dc.DrawRectangle(null, new Pen(text, 1.5) { DashStyle = DashStyles.Dash }, ToMap(visible));
        }
        else if (center is { } focus)
        {
            var p = _map.ToScreen(focus.X, focus.Y);
            dc.DrawEllipse((Brush)FindResource("Ovl.panel"), new Pen(text, 1), p, 4, 4);
            dc.DrawLine(new Pen(text, 1.5), p - new Vector(5, 0), p + new Vector(5, 0));
            dc.DrawLine(new Pen(text, 1.5), p - new Vector(0, 5), p + new Vector(0, 5));
        }
    }

    private string? HitUnit(Point point)
    {
        if (_layout is null) return null;
        var hit = _layout.Items.LastOrDefault(item => item.UnitId is not null && Footprint(item).ContainsFootprintPoint(point));
        if (hit is not null) return hit.UnitId;
        return _units.Where(pair => pair.Value.Contains(point) || _layout.IsLargeOverview)
            .OrderBy(pair => (point - (pair.Value.TopLeft + (pair.Value.BottomRight - pair.Value.TopLeft) / 2)).LengthSquared)
            .Select(pair => pair.Key).FirstOrDefault();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_layout is null || _map.Scale <= 0) return;
        // 키보드로 이동하면 레이아웃 갱신이 같은 위치에서 MouseMove를 다시 보낼 수 있다.
        var pointer = e.GetPosition(null);
        if (_lastPointer == pointer) return;
        _lastPointer = pointer;
        var unit = HitUnit(_map.ToWorld(e.GetPosition(this)));
        if (_hover == unit) return;
        _hover = unit;
        HoverName = _layout.UnitOverviewItems.FirstOrDefault(entry => entry.UnitId == unit)?.UnitName;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _lastPointer = null;
        ClearHover();
    }

    private void ClearHover()
    {
        if (_hover is null) return;
        _hover = null;
        HoverName = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_layout is null || _map.Scale <= 0) return;
        Focus();
        e.Handled = true;
        var point = _map.ToWorld(e.GetPosition(this));
        if (HitUnit(point) is { } unit && unit != _layout.ActiveUnitId && (_layout.HasSceneScope || _layout.IsLargeOverview))
            OpenUnit(unit);
        else MoveCenter(point);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_layout is null || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.PageUp or Key.PageDown or Key.Left or Key.Right or Key.Up or Key.Down) ClearHover();
        if (e.Key is Key.PageUp or Key.PageDown)
        {
            e.Handled = true;
            // The first key can arrive before OnRender populates the hit-test rectangles.
            var mapped = _layout.Items.Where(item => item.UnitId is not null && Footprint(item).IsFinite)
                .Select(item => item.UnitId).ToHashSet(StringComparer.Ordinal);
            var units = _layout.UnitOverviewItems.Where(item => mapped.Contains(item.UnitId)).ToList();
            if (units.Count == 0) return;
            var index = units.FindIndex(item => item.UnitId == _layout.ActiveUnitId);
            var next = e.Key == Key.PageDown ? index + 1 : (index <= 0 ? units.Count : index) - 1;
            OpenUnit(units[next % units.Count].UnitId);
            return;
        }
        var direction = e.Key switch
        {
            Key.Left => new Vector(-1, 0), Key.Right => new Vector(1, 0),
            Key.Up => new Vector(0, -1), Key.Down => new Vector(0, 1),
            _ => default
        };
        if (direction == default || _map.Scale <= 0 || Center(Scene2D.IsVisible ? Scene2D.CurrentViewProjection : null) is not { } center) return;
        e.Handled = true;
        MoveCenter(center + direction * (4 / _map.Scale));
    }

    private void OpenUnit(string id)
    {
        if (_layout?.ActiveUnitId != id && ShowUnitCommand.CanExecute(id)) ShowUnitCommand.Execute(id);
    }

    private void ShowAll()
    {
        if (_layout is not { } layout) return;
        ClearHover();
        if (layout.HasSceneScope && ShowOverviewCommand.CanExecute(null)) ShowOverviewCommand.Execute(null);
        if (layout.HasSceneScope) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_layout != layout || layout.HasSceneScope) return;
            if (Scene3D.IsVisible) Scene3D.FitEquipmentCamera(selectionOnly: false);
            else if (Scene2D.IsVisible) Scene2D.FitToLayout();
            Focus();
        }));
    }

    private void MoveCenter(Point point)
    {
        if (Scene3D.IsVisible)
        {
            // GL 좌표는 레이아웃 X, 고도, 레이아웃 Y 순이다. 각도·고도·배율은 유지한다.
            var view = Scene3D.GetCameraView();
            Scene3D.SetCameraView(view.Yaw, view.Pitch, view.Distance, point.X, view.Y, point.Y);
        }
        else if (Scene2D.IsVisible && Scene2D.CurrentViewProjection is { } projection)
        {
            Scene2D.PanBy(new Point(Scene2D.ActualWidth / 2, Scene2D.ActualHeight / 2) - projection.ToScreen(point.X, point.Y));
        }
    }
}
