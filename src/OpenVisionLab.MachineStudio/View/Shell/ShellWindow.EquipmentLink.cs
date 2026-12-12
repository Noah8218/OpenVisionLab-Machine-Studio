using OpenVisionLab.MachineStudio.View.Sequence;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AvalonDock.Controls;
using AvalonDock.Layout;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Project;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.Docking;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 1. 장비 배치에서 고른 목록 행과 바로 옆 [속성] 열을 한 덩어리로 보이게 한다(사용자 승인 2026-12-05 "A — 한 조각").
/// 장치 모드: 두 칸 묶음을 테두리 · 안쪽 여백 없는 틀(DockPaneChrome.IsSeamless)로 바꿔 목록은 회색, 속성은 흰색 한 면으로 위 끝부터 아래 끝까지 붙이고,
/// 그 사이 분할선도 흰색으로 칠한다(UpdateEquipmentPaneChrome). 겹침 층은 고른 행의 위 · 아래 오른쪽 모서리에 오목한 이음(반경 8)을 그려
/// 고른 행이 세로 탭처럼 속성 열로 열려 보이게 한다. 행 자체의 흰 바탕과 왼쪽 둥근 모서리는 EquipmentOutlineView가 그린다.
/// [스텝] 모드는 예전처럼 행 높이만큼의 흰 띠만 그린다.
/// 고른 행이 스크롤로 가려졌으면 목록 가장자리의 축약 줄(EquipmentOutlineView.LinkedRowElement)과 잇는다.
/// [장치 추가] 탭이 앞이거나 두 칸이 나란히 붙어 있지 않으면(떠 있는 창 · 다른 쪽에 도킹) 그리지 않는다.
/// 같은 갱신에서 [속성 | 장치 추가] 탭 줄을 장치 모드의 [속성] 상태에서는 숨긴다(목록 [+ 추가]로 [장치 추가]를 열 때만 보인다).
/// 고른 장치가 바뀌면 속성 내용이 그 행 방향(위 · 아래)에서 짧게 들어온다(동작 줄이기면 바로 바뀜).
/// </summary>
public partial class ShellWindow
{
    /// <summary>고른 목록 행의 [⋯] 단추가 보내는 명령. 매개변수는 그 행의 LayoutItem이다. 메뉴는 <see cref="BuildEquipmentRowMenu"/>가 만든다.</summary>
    public static readonly RoutedCommand EquipmentRowMenuCommand = new(nameof(EquipmentRowMenuCommand), typeof(ShellWindow));

    /// <summary>오목한 이음의 반경. 행의 왼쪽 둥근 모서리(EquipmentOutlineView, 8)와 같다.</summary>
    private const double EquipmentLinkJoinRadius = 8;

    private Path? _equipmentLinkPiece;
    private bool _equipmentLinkQueued;
    private EquipmentOutlineView? _equipmentOutline;
    private MachineLayoutViewModel? _linkLayout;
    private int _lastLinkedRowIndex = -1;
    private LayoutAnchorablePaneControl? _propsPaneControl;
    private Panel? _propsTabStrip;
    private LayoutAnchorablePaneControl? _listPaneControl;
    private LayoutAnchorablePaneControl? _seamlessPropsPane;
    private LayoutGridResizerControl? _seamlessResizer;

    private void InitializeEquipmentLink()
    {
        // LayoutUpdated는 창과 상관없이 UI 스레드의 레이아웃 단계마다 불린다. 닫힌 창이 계속 갱신을 예약하지 않게 닫힐 때 끊는다.
        EventHandler onLayoutUpdated = (_, _) => QueueEquipmentLinkUpdate();
        LayoutUpdated += onLayoutUpdated;
        Closed += (_, _) =>
        {
            LayoutUpdated -= onLayoutUpdated;
            if (_linkLayout is not null) _linkLayout.PropertyChanged -= OnLinkLayoutPropertyChanged;
            _linkLayout = null;
        };
        DataContextChanged += (_, args) =>
        {
            if (_linkLayout is not null) _linkLayout.PropertyChanged -= OnLinkLayoutPropertyChanged;
            _linkLayout = (args.NewValue as MainViewModel)?.Layout;
            if (_linkLayout is not null) _linkLayout.PropertyChanged += OnLinkLayoutPropertyChanged;
            _lastLinkedRowIndex = -1;
        };
        CommandBindings.Add(new CommandBinding(EquipmentRowMenuCommand, OnEquipmentRowMenu, (_, e) =>
        {
            e.CanExecute = DataContext is MainViewModel;
            e.Handled = true;
        }));
        // 목록 스크롤 막대가 나타나거나 사라지면(투명도만 바뀌어 LayoutUpdated가 오지 않는다) 오목한 이음의 엄지 자리 비움을 다시 정한다.
        AddHandler(OvlScroll.IsBarShownChangedEvent, new RoutedEventHandler((_, _) => QueueEquipmentLinkUpdate()));
    }

    private void QueueEquipmentLinkUpdate()
    {
        if (_equipmentLinkQueued) return;
        _equipmentLinkQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(UpdateEquipmentLink));
    }

    private void UpdateEquipmentLink()
    {
        _equipmentLinkQueued = false;
        UpdateEquipmentPropsTabStrip();
        UpdateEquipmentPaneChrome();
        if (TryGetEquipmentLinkShape() is not { } shape)
        {
            if (_equipmentLinkPiece is { Visibility: Visibility.Visible }) _equipmentLinkPiece.Visibility = Visibility.Collapsed;
            if (_equipmentLinkStrip is { Visibility: Visibility.Visible }) _equipmentLinkStrip.Visibility = Visibility.Collapsed;
            return;
        }
        var piece = _equipmentLinkPiece ??= CreateLinkPiece(aliased: false);
        var strip = _equipmentLinkStrip ??= CreateLinkPiece(aliased: true);
        // 같은 모양이면 다시 넣지 않는다(LayoutUpdated마다 불리므로 그리기 무효화를 줄인다).
        if (piece.Data is null || _equipmentLinkShape != shape)
        {
            _equipmentLinkShape = shape;
            piece.Data = shape.ToGeometry();
            strip.Data = shape.ToStripGeometry();
        }
        if (piece.Visibility != Visibility.Visible) piece.Visibility = Visibility.Visible;
        var stripVisibility = strip.Data is null ? Visibility.Collapsed : Visibility.Visible;
        if (strip.Visibility != stripVisibility) strip.Visibility = stripVisibility;
    }

    /// <summary>
    /// 연결 모양(겹침 층 좌표). Step이면 Band 하나(행 높이 띠). 아니면 행 쪽 1 DIP 겹침(Right · Top · Bottom) + 위 · 아래 오목한 이음(TopJoin · BottomJoin)
    /// + Strip(분할선 자리 띠, 분할선을 흰색으로 칠하지 못했을 때만. 그 밖에는 Rect.Empty)
    /// + ThumbCut(목록 스크롤 막대가 보이는 동안 엄지 모양 자리. 이음에서 이 자리를 빼 엄지가 이음 위에 그려진 것처럼 보이게 한다. 막대가 숨어 있으면 Rect.Empty).
    /// </summary>
    private readonly record struct EquipmentLinkShape(bool Step, Rect Band, Rect Strip, double Right, double Top, double Bottom, bool TopJoin, bool BottomJoin, Rect ThumbCut)
    {
        /// <summary>엄지 모양(Ovl.ScrollBar.Overlay.VerticalThumb의 Bar)의 모서리 반경.</summary>
        private const double ThumbRadius = 3;

        public Geometry ToGeometry()
        {
            if (Step)
            {
                var band = new RectangleGeometry(Band);
                band.Freeze();
                return band;
            }
            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            // 행과 띠가 만나는 자리: 행 쪽으로 1 DIP 겹쳐 행 가장자리(소수 픽셀)와 띠 사이에 틈이 보이지 않게 한다. 행 바탕도 흰색이라 겹쳐도 같은 색이다.
            group.Children.Add(new RectangleGeometry(new Rect(Right - 1, Top, 1.5, Math.Max(0, Bottom - Top))));
            if (TopJoin) group.Children.Add(ConcaveJoin(Right, Top, EquipmentLinkJoinRadius, above: true));
            if (BottomJoin) group.Children.Add(ConcaveJoin(Right, Bottom, EquipmentLinkJoinRadius, above: false));
            group.Freeze();
            // 2026-12-05: 오목한 이음은 목록 끝 안쪽 반경 8까지 그려져, 막대가 보이는 동안 엄지 오른쪽 끝을 2~3 px 덮어 흰 홈을 냈다.
            // 연결 층은 목록 위에 겹친 층이라 막대 아래로 내릴 수 없으므로, 엄지 모양 자리를 이음에서 뺀다(엄지가 없는 곳의 이음은 그대로).
            if (ThumbCut.IsEmpty || (!TopJoin && !BottomJoin) || !ThumbCut.IntersectsWith(group.Bounds)) return group;
            var cut = Geometry.Combine(group, new RectangleGeometry(ThumbCut, ThumbRadius, ThumbRadius), GeometryCombineMode.Exclude, null);
            cut.Freeze();
            return cut;
        }

        /// <summary>분할선 자리 띠(장치 모드)만. 끝이 장치 픽셀에 맞춰져 있어 앤티앨리어싱 없이 그린다. [스텝] 모드 · 띠가 없으면 null.</summary>
        public Geometry? ToStripGeometry()
        {
            if (Step || Strip.Width <= 0 || Strip.Height <= 0) return null;
            var strip = new RectangleGeometry(Strip);
            strip.Freeze();
            return strip;
        }
    }

    private EquipmentLinkShape? _equipmentLinkShape;
    private Path? _equipmentLinkStrip;

    /// <summary>
    /// 연결 층의 흰 조각. 띠(aliased)는 앤티앨리어싱을 끈다. 셸 배율(1.06 · 1.15)에서 앤티앨리어싱한 띠는 장치 픽셀에 맞춘 끝에서도
    /// 아래 상태 줄 선을 1 px 옅게 덮었다(2026-12-05 1920x1032 캡처). 칸 바탕처럼 픽셀 경계에 딱 맞게 그린다. 오목한 이음의 곡선은 앤티앨리어싱한다.
    /// </summary>
    private Path CreateLinkPiece(bool aliased)
    {
        var piece = new Path { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        piece.SetResourceReference(Shape.FillProperty, "Ovl.panel");
        if (aliased) RenderOptions.SetEdgeMode(piece, EdgeMode.Aliased);
        EquipmentLinkOverlay.Children.Add(piece);
        return piece;
    }

    /// <summary>
    /// 겹침 층 좌표의 연결 모양. 장치 모드는 행 높이 겹침 1 DIP + 위 · 아래 오목한 이음(분할선을 칠하지 못했으면 분할선 띠도),
    /// [스텝] 모드는 행 높이 띠 하나. 바깥 경계는 장치 픽셀에 맞춘다(125 % · 150 %에서 흰 조각 사이 1 px 틈이 생기지 않게).
    /// </summary>
    private EquipmentLinkShape? TryGetEquipmentLinkShape()
    {
        if (DataContext is not MainViewModel main || !main.Navigation.IsEquipmentWorkspace) return null;
        if (!RightToolRegionView.IsVisible || !LeftToolRegionView.IsVisible || !EquipmentLinkOverlay.IsVisible) return null;
        FrameworkElement row;
        FrameworkElement? viewport = null;
        ScrollViewer? listScroll = null;
        bool stepMode = main.Navigation.IsEquipmentStepList;
        if (stepMode)
        {
            // 시안 v26 E23 · R09: [스텝] 모드에서는 고른 스텝 줄이 [속성] 열과 붙는다(예전 행 높이 띠 그대로).
            if (main.SequenceEditor.SelectedStep is null || LeftToolRegionView.SequenceStepListHost is not { IsVisible: true } steps || steps.Content is not ISequenceStepListView { LinkedRowElement: { } stepRow }) return null;
            row = stepRow;
        }
        else
        {
            if (main.Layout.SelectionCount != 1) return null;
            _equipmentOutline ??= FindDescendant<EquipmentOutlineView>(LeftToolRegionView);
            if (_equipmentOutline is not { IsVisible: true } outline || outline.LinkedRowElement is not { } deviceRow) return null;
            row = deviceRow;
            viewport = outline.FindName("OutlineListHost") as FrameworkElement;
            listScroll = outline.OutlineListScrollViewer;
        }
        var source = PresentationSource.FromVisual(EquipmentLinkOverlay);
        if (source is null || !ReferenceEquals(PresentationSource.FromVisual(row), source)
            || !ReferenceEquals(PresentationSource.FromVisual(RightToolRegionView), source)) return null; // 떠 있는 창
        var rowRect = row.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(row.RenderSize));
        var inspector = RightToolRegionView.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(RightToolRegionView.RenderSize));
        var gap = inspector.Left - rowRect.Right;
        // 목록 바로 오른쪽에 속성 열이 붙어 있을 때만(분할선 · 칸 테두리 몇 픽셀). 행이 속성 열 높이 안에 있어야 한다
        // (장치 모드는 아래에서 목록에 보이는 부분만 따진다. 목록 아래 끝에 반쯤 걸린 행은 속성 열 아래로 넘어가도 보이는 부분이 이어진다).
        if (gap < -1 || gap > 24 || rowRect.Height < 4) return null;
        var snap = DevicePixelSnapper(source);
        if (stepMode)
            return rowRect.Top < inspector.Top || rowRect.Bottom > inspector.Bottom ? null
                : new EquipmentLinkShape(true, snap(new Rect(rowRect.Right - 1, rowRect.Top, gap + 3, rowRect.Height)), Rect.Empty, 0, 0, 0, false, false, Rect.Empty);

        var list = LeftToolRegionView.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(LeftToolRegionView.RenderSize));
        // 두 칸 묶음(도킹 틀)의 위 · 아래 끝. 띠는 뷰가 아니라 칸 끝까지 그린다(칸 위의 손잡이 줄 · 아래 끝까지 한 면으로 이어지게).
        var listPane = _listPaneControl is { IsVisible: true } listControl ? listControl.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(listControl.RenderSize)) : list;
        var propsPane = _propsPaneControl is { IsVisible: true } propsControl ? propsControl.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(propsControl.RenderSize)) : inspector;
        // 띠는 목록 열 오른쪽 끝에서 시작한다. 행이 목록 끝보다 안쪽에서 끝나도 목록 머리 · 걸러 보기 칸을 덮지 않는다.
        var stripLeft = Math.Max(rowRect.Right, list.Right);
        // 오목한 이음: 목록 보이는 범위 안에 있을 때만(가장자리 축약 줄의 바깥쪽 이음은 목록 머리 위로 넘어가므로 그리지 않는다).
        var visible = viewport is { IsVisible: true } ? viewport.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(viewport.RenderSize)) : list;
        // 행 쪽 1 DIP 겹침은 목록 보이는 범위 안만. 반쯤 가려진 행에서 보이지 않는 부분까지 그리면 걸러 보기 칸 오른쪽 끝에 흰 선이 남는다.
        var rowTop = Math.Max(rowRect.Top, visible.Top);
        var rowBottom = Math.Min(rowRect.Bottom, visible.Bottom);
        if (rowBottom - rowTop < 1 || rowTop < inspector.Top - 0.5 || rowBottom > inspector.Bottom + 0.5) return null;
        var edge = snap(new Rect(stripLeft, rowTop, Math.Max(0, inspector.Left - stripLeft), rowBottom - rowTop));
        // 분할선 자리: 보통은 분할선 자체를 흰색으로 칠해 두었다(UpdateEquipmentPaneChrome, 칸 바탕과 같은 픽셀 경계). 그 분할선을 찾지 못했을 때만
        // 목록 열 오른쪽 끝에서 속성 열 왼쪽까지, 두 칸 묶음이 겹치는 높이 전체를 덮는 띠를 그린다. 속성 열 쪽으로 1 DIP 더 덮는다(속성 칸 바탕과 같은 흰색).
        var strip = _seamlessResizer is not null ? Rect.Empty
            : snap(new Rect(new Point(stripLeft, Math.Max(listPane.Top, propsPane.Top)), new Point(inspector.Left + 1, Math.Min(listPane.Bottom, propsPane.Bottom))));
        // 목록 스크롤 막대는 행 위에 겹치는 자동 숨김 막대(Ovl.ScrollViewer.Overlay)라 행은 늘 목록 끝까지 닿는다. 막대가 화면에 있는 동안만 엄지 자리를 이음에서 뺀다.
        return new EquipmentLinkShape(false, Rect.Empty, strip, edge.Left, edge.Top, edge.Bottom,
            rowRect.Top >= visible.Top - 0.5 && edge.Top - EquipmentLinkJoinRadius >= visible.Top - 0.5,
            rowRect.Bottom <= visible.Bottom + 0.5 && edge.Bottom + EquipmentLinkJoinRadius <= visible.Bottom + 0.5,
            VisibleThumbRect(listScroll));
    }

    /// <summary>
    /// 자동 숨김 목록 막대(OvlScroll)가 화면에 있으면(나타나는 중 · 사라지는 중 포함) 세로 엄지 모양의 겹침 층 좌표. 막대가 숨었거나 스크롤할 내용이 없으면 Rect.Empty.
    /// 엄지 모양은 엄지 템플릿의 "Bar"(폭 6, 오른쪽 2 들임)이고, 없으면 엄지 전체 자리를 쓴다.
    /// </summary>
    private Rect VisibleThumbRect(ScrollViewer? scroll)
    {
        if (scroll is null || !OvlScroll.GetIsBarShown(scroll)
            || scroll.Template?.FindName("PART_VerticalScrollBar", scroll) is not ScrollBar { IsVisible: true, Track.Thumb: { IsVisible: true } thumb }) return Rect.Empty;
        var mark = thumb.Template?.FindName("Bar", thumb) as FrameworkElement ?? thumb;
        return mark.ActualWidth > 0 && mark.ActualHeight > 0 ? mark.TransformToVisual(EquipmentLinkOverlay).TransformBounds(new Rect(mark.RenderSize)) : Rect.Empty;
    }

    /// <summary>
    /// (x, y) 모서리 왼쪽 위(above) 또는 왼쪽 아래의 반경 r 정사각형에서 원 바깥쪽만 채운 오목한 이음.
    /// 행 쪽과 띠 쪽으로 1 DIP씩 겹친다(둘 다 같은 흰색이라 겹친 자리는 보이지 않고, 소수 픽셀 경계의 틈만 메운다).
    /// 위 · 아래 모두 띠 사각형(RectangleGeometry)과 같은 방향으로 돈다. 연결 모양은 GeometryGroup(Nonzero)이라 방향이 반대이면
    /// 겹친 1 DIP가 채워지지 않아 아래 이음 옆에 옅은 세로 선이 남았다(2026-12-05 셸 배율 1.15 캡처에서 확인).
    /// </summary>
    private static Geometry ConcaveJoin(double x, double y, double r, bool above)
    {
        // 원 중심은 (x - r, y ∓ r). 행 쪽 점(x - r, y)과 띠 쪽 점(x, y ∓ r)을 잇는, 행 모서리를 향해 볼록한 사분원.
        var figure = new PathFigure { IsClosed = true, IsFilled = true };
        if (above)
        {
            figure.StartPoint = new Point(x + 1, y - r);
            figure.Segments.Add(new LineSegment(new Point(x + 1, y + 1), true));
            figure.Segments.Add(new LineSegment(new Point(x - r, y + 1), true));
            figure.Segments.Add(new LineSegment(new Point(x - r, y), true));
            figure.Segments.Add(new ArcSegment(new Point(x, y - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true));
        }
        else
        {
            figure.StartPoint = new Point(x, y + r);
            figure.Segments.Add(new ArcSegment(new Point(x - r, y), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true));
            figure.Segments.Add(new LineSegment(new Point(x - r, y - 1), true));
            figure.Segments.Add(new LineSegment(new Point(x + 1, y - 1), true));
            figure.Segments.Add(new LineSegment(new Point(x + 1, y + r), true));
        }
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>겹침 층 좌표의 사각형을 장치 픽셀 경계로 맞추는 함수. 셸 배율(ShellScale)과 Windows 배율을 함께 반영한다.</summary>
    private Func<Rect, Rect> DevicePixelSnapper(PresentationSource source)
    {
        if (source.RootVisual is not Visual root || source.CompositionTarget is not { } target) return rect => rect;
        GeneralTransform toDevice, fromDevice;
        try
        {
            var toRoot = EquipmentLinkOverlay.TransformToAncestor(root);
            var device = target.TransformToDevice;
            var group = new TransformGroup();
            if (toRoot is Transform transform) group.Children.Add(transform);
            else return rect => rect;
            group.Children.Add(new MatrixTransform(device));
            toDevice = group;
            fromDevice = group.Inverse ?? Transform.Identity;
        }
        catch (InvalidOperationException) { return rect => rect; }
        return rect =>
        {
            var a = toDevice.Transform(rect.TopLeft);
            var b = toDevice.Transform(rect.BottomRight);
            return new Rect(fromDevice.Transform(new Point(Math.Round(a.X), Math.Round(a.Y))), fromDevice.Transform(new Point(Math.Round(b.X), Math.Round(b.Y))));
        };
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found) return found;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    // ---- [속성 | 장치 추가] 탭 줄: 장치 모드의 [속성] 상태에서는 숨긴다 ----

    private LayoutAnchorable? FindDockAnchorable(string id) =>
        WorkspaceDockHost.Manager.Layout?.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(item => item.ContentId == id);

    /// <summary>
    /// 장비 배치 장치 모드에서 [속성] 탭이 앞이면 그 칸 묶음의 탭 줄을 접는다. 목록 [+ 추가] · 활동 막대 [장치 추가]가 [장치 추가] 탭을 앞으로 가져오면
    /// 탭 줄이 다시 보이고, [속성] 탭을 누르거나 장치를 고르면 다시 접힌다. [스텝] 모드([속성 | 스텝 추가])와 다른 단계는 그대로 둔다.
    /// </summary>
    private void UpdateEquipmentPropsTabStrip()
    {
        var inspector = DataContext is MainViewModel { Navigation.IsEquipmentWorkspace: true } ? FindDockAnchorable("equipment.inspector") : null;
        var pane = inspector?.Parent as LayoutAnchorablePane;
        if (_propsPaneControl is not null && (!ReferenceEquals(_propsPaneControl.Model, pane) || !_propsPaneControl.IsLoaded))
        {
            _propsTabStrip?.ClearValue(VisibilityProperty);
            _propsPaneControl = null;
            _propsTabStrip = null;
        }
        if (pane is null) return;
        if (_propsPaneControl is null)
        {
            _propsPaneControl = FindDescendants<LayoutAnchorablePaneControl>(WorkspaceDockHost).FirstOrDefault(control => ReferenceEquals(control.Model, pane));
            _propsTabStrip = _propsPaneControl?.Template?.FindName("HeaderPanel", _propsPaneControl) as Panel;
        }
        if (_propsTabStrip is null) return;
        bool hide = DataContext is MainViewModel { Navigation.IsEquipmentStepList: false } && inspector!.IsSelected && !inspector.IsFloating;
        var wanted = hide ? Visibility.Collapsed : Visibility.Visible;
        if (_propsTabStrip.Visibility != wanted)
        {
            if (hide) _propsTabStrip.Visibility = Visibility.Collapsed;
            else _propsTabStrip.ClearValue(VisibilityProperty);
        }
    }

    /// <summary>
    /// 장비 배치 장치 모드에서 목록 칸 묶음과 [속성 | 장치 추가] 칸 묶음을 이음 없는 틀(DockPaneChrome.IsSeamless)로 바꾼다.
    /// AvalonDock 기본 틀은 칸마다 1 px 회색 테두리 · 안쪽 여백 2 · 손잡이 줄 6(관리자 바탕색)을 그려, 두 열이 위 · 아래 끝에서 계단처럼 어긋나 보였다.
    /// 목록 칸은 목록과 같은 회색(Ovl.list-bg), 속성 칸은 흰색(Ovl.panel) 한 면이 된다. [스텝] 모드 · 다른 단계 · 떠 있는 칸은 기본 틀로 되돌린다.
    /// </summary>
    private void UpdateEquipmentPaneChrome()
    {
        bool deviceMode = DataContext is MainViewModel { Navigation: { IsEquipmentWorkspace: true, IsEquipmentStepList: false } };
        ApplySeamlessPane(ref _listPaneControl, deviceMode ? Docked(FindAncestor<LayoutAnchorablePaneControl>(LeftToolRegionView)) : null, "Ovl.list-bg");
        ApplySeamlessPane(ref _seamlessPropsPane, deviceMode ? Docked(_propsPaneControl) : null, "Ovl.panel");

        // 두 열 사이 분할선(칸 간격 Ovl.Look.Pane.Gap)도 [속성] 탭이 앞인 동안 속성 열과 같은 흰색으로 칠한다. 칸 바탕과 같은 레이아웃 픽셀 경계라
        // 위 · 아래 끝이 도구 막대 선 · 상태 줄 선과 정확히 맞는다(겹침 층 띠는 셸 배율에서 그 선을 1 px 옅게 덮었다). 끌기 동작은 그대로다.
        var resizer = _listPaneControl is { } listPane && _seamlessPropsPane is { } propsPane && FindDockAnchorable("equipment.inspector") is { IsSelected: true }
            ? ResizerBetween(listPane, propsPane) : null;
        if (!ReferenceEquals(_seamlessResizer, resizer))
        {
            _seamlessResizer?.ClearValue(BackgroundProperty);
            resizer?.SetResourceReference(BackgroundProperty, "Ovl.panel");
            _seamlessResizer = resizer;
        }
        // 카드 틀(C 룩): 분할선으로 이어 붙인 동안만 두 칸의 맞닿는 쪽 모서리 · 테두리를 없애 한 카드로 보인다([장치 추가] 탭이 앞이면 카드 두 장).
        // 사이 분할선 위의 위 · 아래 테두리는 오른쪽 칸(Join = Left)의 틀이 칸 간격만큼 늘어나 그린다.
        _listPaneControl?.SetValue(DockPaneChrome.JoinProperty, resizer is null ? DockPaneJoin.None : DockPaneJoin.Right);
        _seamlessPropsPane?.SetValue(DockPaneChrome.JoinProperty, resizer is null ? DockPaneJoin.None : DockPaneJoin.Left);

        static LayoutAnchorablePaneControl? Docked(LayoutAnchorablePaneControl? control) =>
            control is { IsLoaded: true, Model: LayoutAnchorablePane { IsHostedInFloatingWindow: false } } ? control : null;
    }

    /// <summary>
    /// 왼쪽 칸 묶음 바로 오른쪽의 분할선이 오른쪽 칸 묶음 바로 앞에 있으면 그 분할선. AvalonDock 배치 격자는 [열, 분할선, 열, …] 순서로 자식을 둔다.
    /// 두 열이 같은 가로 격자에 나란히 있지 않으면 null이다.
    /// </summary>
    private static LayoutGridResizerControl? ResizerBetween(LayoutAnchorablePaneControl left, LayoutAnchorablePaneControl right)
    {
        var leftColumn = FindAncestor<LayoutAnchorablePaneGroupControl>(left);
        var rightColumn = FindAncestor<LayoutAnchorablePaneGroupControl>(right);
        if (leftColumn is null || rightColumn is null || VisualTreeHelper.GetParent(leftColumn) is not Panel grid || !ReferenceEquals(VisualTreeHelper.GetParent(rightColumn), grid)) return null;
        int index = grid.Children.IndexOf(leftColumn);
        return index >= 0 && index + 2 < grid.Children.Count && grid.Children[index + 1] is LayoutGridResizerControl resizer
            && ReferenceEquals(grid.Children[index + 2], rightColumn) && resizer.IsVisible ? resizer : null;
    }

    private static void ApplySeamlessPane(ref LayoutAnchorablePaneControl? current, LayoutAnchorablePaneControl? wanted, string surfaceKey)
    {
        if (ReferenceEquals(current, wanted)) return;
        if (current is not null)
        {
            current.ClearValue(DockPaneChrome.IsSeamlessProperty);
            current.ClearValue(DockPaneChrome.JoinProperty);
            current.ClearValue(BackgroundProperty);
        }
        if (wanted is not null)
        {
            DockPaneChrome.SetIsSeamless(wanted, true);
            wanted.SetResourceReference(BackgroundProperty, surfaceKey);
        }
        current = wanted;
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(start); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T found) return found;
        return null;
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found) yield return found;
            foreach (var deeper in FindDescendants<T>(child)) yield return deeper;
        }
    }

    // ---- 고른 행의 [⋯] 메뉴 ----

    private void OnEquipmentRowMenu(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainViewModel main || e.OriginalSource is not FrameworkElement target) return;
        var menu = BuildEquipmentRowMenu(main, e.Parameter as Model.LayoutItem ?? main.Layout.SelectedItem);
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>
    /// 고른 행 [⋯] 메뉴: 사용하는 스텝 N개 · 스텝 삽입 · 복제 · 동작 테스트 | 숨은 칸까지 보기(켜져 있으면 자주 쓰는 칸만 보기) | 삭제.
    /// 예전 속성 열 요약 상자와 바닥 단추가 하던 일을 같은 명령으로 부른다. "숨은 칸까지 보기"는 속성 열의 [전체]를 고르고, 그동안 칸 검색 · [기본 | 전체] 줄이 보인다.
    /// </summary>
    internal ContextMenu BuildEquipmentRowMenu(MainViewModel main, Model.LayoutItem? item)
    {
        var menu = new ContextMenu();
        if (TryFindResource("Ovl.ContextMenu") is Style style) menu.Style = style;
        static string WithoutLead(string text) => text.TrimStart('+', ' ');
        if (ModuleGate.IsLoaded("sequenceediting")) menu.Items.Add(new MenuItem
        {
            Name = "EquipmentRowMenuReferences",
            Header = main.Layout.EquipmentSelectionStepsText.TrimEnd(' ', '→'),
            Command = main.OpenEquipmentSequenceReferencesCommand
        });
        var insert = new MenuItem { Name = "EquipmentRowMenuInsertStep", Header = WithoutLead(OpenVisionLanguageService.Tr("+ 스텝 삽입")) };
        insert.IsEnabled = item is { Component: not null } && main.IsSceneEditable && View.Scene.SceneDocumentView.UnitSequenceOf(main, item) is not null;
        insert.Click += (_, _) => { if (item is not null) SceneDocumentView.OpenStepInsert(main, item); };
        if (ModuleGate.IsLoaded("sequenceediting")) menu.Items.Add(insert);
        menu.Items.Add(new MenuItem { Name = "EquipmentRowMenuDuplicate", Header = OpenVisionLanguageService.Tr("복제"), Command = main.DuplicateLayoutSelectionCommand });
        menu.Items.Add(new MenuItem { Name = "EquipmentRowMenuActionTest", Header = OpenVisionLanguageService.Tr("동작 테스트"), Command = main.OpenEquipmentSinglePartCheckCommand });
        menu.Items.Add(new Separator());
        bool showingAll = RightToolRegionView.EquipmentFieldsAll.IsChecked == true;
        var scope = new MenuItem
        {
            Name = "EquipmentRowMenuFieldScope",
            Header = OpenVisionLanguageService.T(showingAll ? "V26A.ShowCommonFields" : "V26A.ShowHiddenFields")
        };
        scope.Click += (_, _) =>
        {
            if (showingAll) RightToolRegionView.EquipmentFieldsBasic.IsChecked = true;
            else RightToolRegionView.EquipmentFieldsAll.IsChecked = true;
        };
        menu.Items.Add(scope);
        menu.Items.Add(new Separator());
        var delete = new MenuItem { Name = "EquipmentRowMenuDelete", Header = OpenVisionLanguageService.Tr("삭제"), Command = main.DeleteLayoutComponentCommand };
        delete.SetResourceReference(Control.ForegroundProperty, "Ovl.bad");
        menu.Items.Add(delete);
        return menu;
    }

    // ---- L05: 고른 장치가 바뀌면 속성 내용이 그 행 방향에서 짧게 들어온다 ----

    private void OnLinkLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MachineLayoutViewModel.SelectedItems) || sender is not MachineLayoutViewModel layout) return;
        // 장치 추가 탭을 보던 중에 장치를 고르면 그 장치의 속성으로 돌아간다(탭 줄도 다시 접힌다).
        if (layout.SelectionCount == 1 && DataContext is MainViewModel { Navigation: { IsEquipmentWorkspace: true, IsEquipmentStepList: false } }
            && FindDockAnchorable("equipment.library") is { IsSelected: true, IsFloating: false })
            WorkspaceDockHost.ActivatePane("equipment.inspector");
        var index = layout.SelectionCount == 1 && layout.SelectedItem is { } selected
            ? Array.FindIndex(layout.EquipmentOutlineDevices.ToArray(), part => ReferenceEquals(part.Item, selected)) : -1;
        var previous = _lastLinkedRowIndex;
        _lastLinkedRowIndex = index;
        if (index < 0 || previous < 0 || index == previous || DataContext is not MainViewModel { Navigation.IsEquipmentWorkspace: true }) return;
        if (!RightToolRegionView.IsVisible || OvlMotion.IsReduced) return;
        PlayInspectorEnter(index > previous ? 10 : -10);
    }

    private void PlayInspectorEnter(double fromY)
    {
        if (RightToolRegionView.RenderTransform is not TranslateTransform shift)
        {
            shift = new TranslateTransform();
            RightToolRegionView.RenderTransform = shift;
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(140));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, duration) { EasingFunction = ease });
        RightToolRegionView.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, duration) { EasingFunction = ease });
    }
}
