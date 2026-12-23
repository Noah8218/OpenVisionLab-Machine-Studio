using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 시안 v24(11차) 2. 시퀀스 편집 3D 위의 스텝 번호. 장면이 그릴 때마다(<see cref="IMachineSceneView.SceneRendered"/>) 대상 부품 위에 다시 그린다.
/// 장면은 GL 3D 뷰포트(<see cref="Scene3DViewport"/>)가 보이면 그것, 아니면(평면 보기 · 미니맵 · GL 실패) 2D 뷰포트(<see cref="Viewport"/>)다.
/// <list type="bullet">
/// <item>재생 헤드 스텝의 앞뒤 두 스텝과 고른 스텝만 번호, 나머지는 작은 점이다. 번호 · 점을 누르면 그 스텝을 고른다.</item>
/// <item>재생 헤드 번호는 크게(실행 단추 색), 고른 번호는 테두리. OK 경로는 점선, NG 경로는 빨간 점선으로 잇는다.</item>
/// <item>고른 번호 옆 연필(재생 중에는 숨김) 또는 번호 더블클릭으로 고른 자리 편집 칸을 연다.</item>
/// <item>미니맵(<see cref="IsMinimap"/>)에서는 재생 헤드 번호 하나만 그리고 누름을 받지 않는다.</item>
/// <item>번호 · 점 · 연필 밖은 적중 판정에서 빠지므로, 장치 누름은 아래 장면이 받는다.</item>
/// </list>
/// DataContext는 MainViewModel이다.
/// </summary>
public sealed class SequenceSceneStepBadgeLayer : FrameworkElement
{
    public static readonly DependencyProperty ViewportProperty = DependencyProperty.Register(nameof(Viewport), typeof(IMachineSceneView),
        typeof(SequenceSceneStepBadgeLayer), new PropertyMetadata(null, OnViewportChanged));

    public static readonly DependencyProperty Scene3DViewportProperty = DependencyProperty.Register(nameof(Scene3DViewport), typeof(IMachineSceneView),
        typeof(SequenceSceneStepBadgeLayer), new PropertyMetadata(null, OnViewportChanged));

    public static readonly DependencyProperty IsMinimapProperty = DependencyProperty.Register(nameof(IsMinimap), typeof(bool),
        typeof(SequenceSceneStepBadgeLayer), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double NumberRadius = 10, CurrentRadius = 13, DotRadius = 4, Gap = 4;
    private static readonly Geometry PencilGlyph = Geometry.Parse("M 3,17 L 3,21 L 7,21 L 18,10 L 14,6 Z M 14,6 L 17,3 L 21,7 L 18,10");
    private readonly List<(Rect Bounds, string StepId)> _hits = [];
    private Rect? _pencil;
    private MainViewModel? _main;
    private string? _hoverStep;

    public SequenceSceneStepBadgeLayer()
    {
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as MainViewModel);
        // 고른 스텝 번호표 강조색(Ovl.cta-bg)을 OnRender에서 읽으므로 테마 모드 · 색상 팔레트가 바뀌면 다시 그린다.
        Common.AppearanceRedraw.Attach(this);
        ToolTipService.SetInitialShowDelay(this, 300);
    }

    public IMachineSceneView? Viewport { get => (IMachineSceneView?)GetValue(ViewportProperty); set => SetValue(ViewportProperty, value); }
    public IMachineSceneView? Scene3DViewport { get => (IMachineSceneView?)GetValue(Scene3DViewportProperty); set => SetValue(Scene3DViewportProperty, value); }
    public bool IsMinimap { get => (bool)GetValue(IsMinimapProperty); set => SetValue(IsMinimapProperty, value); }

    /// <summary>연필 · 번호 더블클릭. 셸이 편집 칸을 연다.</summary>
    public event EventHandler<SequenceStepEditRequest>? EditRequested;

    // 3D ↔ 2D 전환(기울임 · 평면, 미니맵)에서는 새로 보이는 장면이 그리기 전에도 번호를 옮겨야 한다. 3D는 다시 붙을 때 남겨 둔 프레임을 그대로 쓰면 그리지 않으므로 보임 변경도 받는다.
    private static void OnViewportChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var layer = (SequenceSceneStepBadgeLayer)sender;
        if (e.OldValue is IMachineSceneView old)
        {
            old.SceneRendered -= layer.OnSceneRendered;
            if (old is UIElement oldElement) oldElement.IsVisibleChanged -= layer.OnViewportVisibilityChanged;
        }
        if (e.NewValue is IMachineSceneView viewport)
        {
            viewport.SceneRendered += layer.OnSceneRendered;
            if (viewport is UIElement element) element.IsVisibleChanged += layer.OnViewportVisibilityChanged;
        }
        layer.InvalidateVisual();
    }

    private void OnSceneRendered(object? sender, EventArgs e) => InvalidateVisual();
    private void OnViewportVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => InvalidateVisual();

    /// <summary>마지막으로 그린 번호 · 점의 누름 영역(층 좌표). 시험이 번호 자리를 장면 그림과 비교할 때만 읽는다.</summary>
    internal IReadOnlyList<(Rect Bounds, string StepId)> HitRegions => _hits;

    /// <summary>지금 번호를 얹는 장면: 보이는 GL 3D, 아니면 보이는 2D.</summary>
    internal IMachineSceneView? ActiveViewport => Scene3DViewport is { IsVisible: true } scene3D ? scene3D : Viewport is { IsVisible: true } scene2D ? scene2D : null;

    private void Attach(MainViewModel? main)
    {
        if (ReferenceEquals(_main, main)) return;
        if (_main is { } previous)
        {
            previous.SequencePlayback.TimelineChanged -= OnModelChanged;
            previous.SequencePlayback.TimeChanged -= OnModelChanged;
            previous.SequencePlayback.PropertyChanged -= OnPlaybackPropertyChanged;
            previous.SequenceEditor.PropertyChanged -= OnEditorPropertyChanged;
        }
        _main = main;
        if (main is not null)
        {
            main.SequencePlayback.TimelineChanged += OnModelChanged;
            main.SequencePlayback.TimeChanged += OnModelChanged;
            main.SequencePlayback.PropertyChanged += OnPlaybackPropertyChanged;
            main.SequenceEditor.PropertyChanged += OnEditorPropertyChanged;
        }
        InvalidateVisual();
    }

    private void OnModelChanged(object? sender, EventArgs e) => InvalidateVisual();
    private void OnPlaybackPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SequencePlaybackViewModel.IsPlaying) or nameof(SequencePlaybackViewModel.IsPreviewActive)) InvalidateVisual();
    }
    private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SequenceEditorViewModel.SelectedStep)) InvalidateVisual();
    }

    private sealed record Badge(string StepId, int Order, string Name, Point Center, bool IsNg, bool IsNumber, bool IsCurrent, bool IsSelected);

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        _pencil = null;
        if (_main is not { } main || ActiveViewport is not { } viewport || !main.Navigation.IsSequenceWorkspace) return;
        var timeline = main.SequencePlayback.Timeline;
        if (timeline.IsEmpty) return;
        var badges = BuildBadges(main, viewport, timeline);
        if (badges.Count == 0) return;

        Brush Res(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        var accent = Res("Ovl.cta-bg", Color.FromRgb(0x0f, 0x6e, 0x63));
        var accentText = Res("Ovl.cta-fg", Colors.White);
        var panel = Res("Surface.Panel", Colors.White);
        var text = Res("Text.Primary", Color.FromRgb(0x1f, 0x29, 0x37));
        var muted = Res("Text.Secondary", Color.FromRgb(0x6b, 0x72, 0x80));
        var ok = Res("State.Running", Color.FromRgb(0x16, 0x8a, 0x5b));
        var ng = Res("State.Fault", Color.FromRgb(0xc0, 0x39, 0x2b));

        if (!IsMinimap)
        {
            // OK 경로 점선 → NG 경로 빨간 점선(분기한 스텝에서 출발).
            DrawPath(dc, badges.Where(badge => !badge.IsNg).Select(badge => badge.Center).ToArray(), new Pen(ok, 1.4) { DashStyle = new DashStyle([3, 3], 0) });
            var ngBadges = badges.Where(badge => badge.IsNg).ToArray();
            if (ngBadges.Length > 0)
            {
                var firstNg = timeline.Items.First(item => item.IsNg);
                var origin = timeline.OkItems.LastOrDefault(item => item.End <= firstNg.Start + 1e-9) is { } fork
                    ? badges.FirstOrDefault(badge => badge.StepId == fork.StepId && !badge.IsNg) : null;
                var points = (origin is null ? Array.Empty<Point>() : new[] { origin.Center }).Concat(ngBadges.Select(badge => badge.Center)).ToArray();
                DrawPath(dc, points, new Pen(ng, 1.4) { DashStyle = new DashStyle([3, 3], 0) });
            }
        }

        var typeface = Common.ThemeTypeface.Get(this, "Ovl.FontWeight.Strong");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var badge in badges.OrderBy(badge => badge.IsCurrent ? 2 : badge.IsSelected ? 1 : 0))
        {
            if (!badge.IsNumber)
            {
                dc.DrawEllipse(badge.IsNg ? ng : muted, new Pen(panel, 1.2), badge.Center, DotRadius, DotRadius);
                _hits.Add((new Rect(badge.Center.X - 7, badge.Center.Y - 7, 14, 14), badge.StepId));
                continue;
            }
            var radius = badge.IsCurrent ? CurrentRadius : NumberRadius;
            var fill = badge.IsCurrent ? accent : panel;
            var stroke = badge.IsNg ? ng : badge.IsCurrent ? accent : text;
            dc.DrawEllipse(fill, new Pen(stroke, badge.IsCurrent ? 1 : 1.2), badge.Center, radius, radius);
            if (badge.IsSelected) dc.DrawEllipse(null, new Pen(accent, 2), badge.Center, radius + 3, radius + 3);
            var label = new FormattedText(badge.Order.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, badge.IsCurrent ? 12.5 : 11, badge.IsCurrent ? accentText : badge.IsNg ? ng : text, dpi);
            dc.DrawText(label, new Point(badge.Center.X - label.Width / 2, badge.Center.Y - label.Height / 2));
            _hits.Add((new Rect(badge.Center.X - radius - 2, badge.Center.Y - radius - 2, 2 * radius + 4, 2 * radius + 4), badge.StepId));
        }

        // 고른 번호 옆 연필(시안 12차). 재생 중 · 미니맵에서는 숨긴다.
        if (!IsMinimap && !main.SequencePlayback.IsPlaying && badges.FirstOrDefault(badge => badge.IsSelected && badge.IsNumber) is { } chosen)
        {
            var radius = chosen.IsCurrent ? CurrentRadius : NumberRadius;
            var rect = new Rect(Math.Min(ActualWidth - 24, chosen.Center.X + radius + 6), chosen.Center.Y - 11, 22, 22);
            if (viewport is MachineScene3DViewport scene)
            {
                bool CoversName(Rect area) => scene.IntersectsSceneLabel(new Rect(TranslatePoint(area.TopLeft, scene), area.Size));
                if (CoversName(rect) || _hits.Any(hit => hit.Bounds.IntersectsWith(rect)))
                {
                    var left = new Rect(chosen.Center.X - radius - 28, rect.Y, rect.Width, rect.Height);
                    if (left.Left >= 2 && !CoversName(left) && !_hits.Any(hit => hit.Bounds.IntersectsWith(left)))
                        rect = left;
                }
            }
            _pencil = rect;
            dc.DrawRoundedRectangle(panel, new Pen(accent, 1), rect, 6, 6);
            dc.PushTransform(new TranslateTransform(rect.Left + 4.4, rect.Top + 4.4));
            dc.PushTransform(new ScaleTransform(0.55, 0.55));
            dc.DrawGeometry(null, new Pen(accent, 1.6 / 0.55) { LineJoin = PenLineJoin.Round }, PencilGlyph);
            dc.Pop();
            dc.Pop();
        }
    }

    private List<Badge> BuildBadges(MainViewModel main, IMachineSceneView viewport, SequenceTimeline timeline)
    {
        var playback = main.SequencePlayback;
        var current = playback.IsPreviewActive ? playback.CurrentItem?.StepId : null;
        var selected = main.SequenceEditor.SelectedStep?.Id;
        var steps = main.SequenceEditor.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        var okOrder = timeline.OkItems.Select(item => item.StepId).Distinct(StringComparer.Ordinal).ToList();
        var currentIndex = current is null ? -1 : okOrder.IndexOf(current);
        var ordered = okOrder.Select(id => (Id: id, IsNg: false))
            .Concat(timeline.Items.Where(item => item.IsNg).Select(item => item.StepId).Distinct(StringComparer.Ordinal)
                .Where(id => !okOrder.Contains(id)).Select(id => (Id: id, IsNg: true)));
        var perItem = new Dictionary<string, int>(StringComparer.Ordinal);
        var badges = new List<Badge>();
        foreach (var (id, isNg) in ordered)
        {
            if (!steps.TryGetValue(id, out var step) || main.SequenceStepSceneItemId(id) is not { } itemId
                || viewport.GetRenderedItemBounds(itemId) is not { } bounds) continue;
            var isCurrent = id == current;
            if (IsMinimap && !isCurrent) continue;
            var okIndex = isNg ? -1 : okOrder.IndexOf(id);
            var isNumber = isCurrent || id == selected || (currentIndex >= 0 && okIndex >= 0 && Math.Abs(okIndex - currentIndex) <= 2)
                || (currentIndex < 0 && okIndex >= 0 && okIndex < 3);
            // 한 부품에 스텝이 여럿이면 부품 위쪽에서 오른쪽으로 나란히 둔다.
            var slot = perItem.GetValueOrDefault(itemId);
            perItem[itemId] = slot + 1;
            var origin = ((UIElement)viewport).TranslatePoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top), this);
            var center = new Point(origin.X - 8 + slot * (2 * NumberRadius + Gap), origin.Y - NumberRadius - 6);
            center = new Point(Math.Max(CurrentRadius + 2, Math.Min(ActualWidth - CurrentRadius - 2, center.X)), Math.Max(CurrentRadius + 2, Math.Min(ActualHeight - CurrentRadius - 2, center.Y)));
            badges.Add(new Badge(id, step.Order, step.DisplayName, center, isNg, isNumber, isCurrent, id == selected));
        }
        return badges;
    }

    private static void DrawPath(DrawingContext dc, IReadOnlyList<Point> points, Pen pen)
    {
        for (int index = 1; index < points.Count; index++)
            if ((points[index] - points[index - 1]).Length > 1) dc.DrawLine(pen, points[index - 1], points[index]);
    }

    // 번호 · 점 · 연필만 누름을 받는다. 나머지는 아래 장면(장치 누름 → 고르기, 끌기 → 회전 · 이동)으로 지나간다.
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        if (IsMinimap) return null;
        var point = hitTestParameters.HitPoint;
        return _pencil is { } pencil && pencil.Contains(point) || _hits.Any(hit => hit.Bounds.Contains(point)) ? new PointHitTestResult(this, point) : null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_main is not { } main || main.SequenceEditor.SelectedSequence is not { } sequence) return;
        var point = e.GetPosition(this);
        if (_pencil is { } pencil && pencil.Contains(point) && main.SequenceEditor.SelectedStep?.Id is { } editId)
        {
            EditRequested?.Invoke(this, new SequenceStepEditRequest(editId, HitBounds(editId) ?? pencil));
            e.Handled = true;
            return;
        }
        var index = _hits.FindLastIndex(hit => hit.Bounds.Contains(point));
        if (index < 0) return;
        var (bounds, stepId) = _hits[index];
        if (main.SequenceEditor.SelectedStep?.Id != stepId) main.SequenceEditor.SelectStep(sequence.Id, stepId);
        if (e.ClickCount == 2 && main.SequenceEditor.SelectedStep?.Id == stepId)
            EditRequested?.Invoke(this, new SequenceStepEditRequest(stepId, bounds));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        var index = _hits.FindLastIndex(hit => hit.Bounds.Contains(point));
        string? step = _pencil is { } pencil && pencil.Contains(point) ? "\u0001" : index < 0 ? null : _hits[index].StepId;
        if (step == _hoverStep) return;
        _hoverStep = step;
        Cursor = step is null ? null : Cursors.Hand;
        ToolTip = step switch
        {
            null => null,
            "\u0001" => OpenVisionLanguageService.T("Seq.EditCard.PencilTip"),
            _ when _main?.SequenceEditor.Steps.FirstOrDefault(item => item.Id == step) is { } item => $"{item.Order:00} · {item.DisplayName}",
            _ => null
        };
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverStep = null;
        ToolTip = null;
    }

    private Rect? HitBounds(string stepId) => _hits.Where(hit => hit.StepId == stepId).Select(hit => (Rect?)hit.Bounds).LastOrDefault();
}
