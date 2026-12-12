using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 시안 v24(13차, 사용자 결정 2026-12-04 "그렇게 수정하고 다시 주세요") 2. 시퀀스 편집의 3D 미니맵.
/// <list type="bullet">
/// <item>[미니맵으로]: 3D 칸을 숨기고(도킹이 원래 자리 · 비율을 기억한다) 그 칸의 장면 표면을 덮개 층의 미니맵 틀로 옮긴다.
/// 빈 자리는 옆 칸이 채운다.</item>
/// <item>미니맵: 흐름도가 든 문서 칸 오른쪽 아래 300 × 196. 평면도로만 그리고(다른 단계의 보기 설정은 그대로), 머리 · 도구 · 범례를 숨기며
/// 장면 조작은 받지 않는다. [크게 보기]는 그 칸의 64% × 60%. 작게 볼 때 머리를 끌면 칸 안에서 옮겨진다.</item>
/// <item>[원래 자리로] · 몸통 누름 · 창 메뉴로 3D 칸을 다시 열기 · [기본 배치]: 표면을 칸으로 되돌리고 칸을 다시 보인다.</item>
/// <item>켜짐 · 크게 보기는 단계별 화면 설정에 남아 다시 열어도 유지된다.</item>
/// </list>
/// </summary>
internal sealed class SequenceMinimapController(ShellWindow shell) : ISequenceMinimap
{
    private readonly ShellWindow _shell = shell;
    private const string SequenceScenePaneId = "sequence.scene";
    private const double MinimapWidth = 300, MinimapHeight = 196, MinimapMargin = 12;
    private SequenceSceneMinimap? _minimap;
    private UserControl? _minimapPaneHost;
    private BindingBase? _minimapObliqueBinding;
    private Vector _minimapOffset;
    private bool _minimapSwitching;

    public bool IsActive => _minimap?.Surface is not null;

    /// <summary>3D 칸의 [미니맵으로].</summary>
    public void Enter()
    {
        if (IsActive || _shell.ActiveDockWorkspace != "sequence"
            || _shell.ActiveDockPanes.FirstOrDefault(pane => pane.Id == SequenceScenePaneId)?.Content is not UserControl { Content: FrameworkElement surface } host) return;
        if (_minimap is null)
        {
            _minimap = new SequenceSceneMinimap { Name = "SequenceSceneMinimap" };
            _minimap.RestoreRequested += (_, _) => Exit(showPane: true);
            _minimap.SizeToggleRequested += (_, _) => ToggleSequenceMinimapSize();
            _minimap.MoveRequested += (_, delta) => { _minimapOffset += delta; PlaceSequenceMinimap(); };
            Panel.SetZIndex(_minimap, 0);
            _shell.SequenceEditOverlay.Children.Insert(0, _minimap);
            _shell.WorkspaceDockHost.LayoutUpdated += (_, _) => QueuePlacement();
        }
        _minimapSwitching = true;
        try { _shell.WorkspaceDockHost.SetPaneVisible(SequenceScenePaneId, false); }
        finally { _minimapSwitching = false; }
        _minimapPaneHost = host;
        host.Content = null;
        // 표면 안의 StaticResource는 이미 풀렸다. 템플릿을 다시 쓸 때 찾을 자원만 칸과 같게 이어 둔다.
        _minimap.Resources.MergedDictionaries.Clear();
        foreach (var dictionary in host.Resources.MergedDictionaries) _minimap.Resources.MergedDictionaries.Add(dictionary);
        _minimap.DataContext = host.DataContext;
        _minimap.Surface = surface;
        SetMinimapSurfaceLook(host, minimap: true);
        _minimap.IsLarge = _shell.DockViewModel?.Navigation.IsSceneMinimapLargeFor("sequence") == true;
        _minimapOffset = default;
        _minimap.Visibility = Visibility.Visible;
        _shell.DockViewModel?.Navigation.RememberSceneMinimap("sequence", true, null);
        PlaceSequenceMinimap();
        FitMinimapSceneLater(host);
    }

    /// <param name="showPane">거짓이면 칸은 숨긴 채로 둔다(이미 열린 경우 · 기본 배치가 칸을 다시 만드는 경우).</param>
    public void Exit(bool showPane, bool remember = true)
    {
        if (_minimap?.Surface is not { } surface || _minimapPaneHost is not { } host) return;
        _minimap.Surface = null;
        _minimap.Visibility = Visibility.Collapsed;
        host.Content = surface;
        SetMinimapSurfaceLook(host, minimap: false);
        if (remember) _shell.DockViewModel?.Navigation.RememberSceneMinimap("sequence", false, null);
        if (showPane)
        {
            _minimapSwitching = true;
            try { _shell.WorkspaceDockHost.ActivatePane(SequenceScenePaneId); }
            finally { _minimapSwitching = false; }
            _shell.RefreshDockPaneMenu();
        }
        FitMinimapSceneLater(host);
    }

    private void ToggleSequenceMinimapSize()
    {
        if (_minimap is null) return;
        _minimap.IsLarge = !_minimap.IsLarge;
        _shell.DockViewModel?.Navigation.RememberSceneMinimap("sequence", null, _minimap.IsLarge);
        PlaceSequenceMinimap();
        if (_minimapPaneHost is { } host) FitMinimapSceneLater(host);
        _minimap.FocusSizeButton();
    }

    /// <summary>단계 전환 · 배치 복원 뒤: 저장한 미니맵 상태를 다시 건다.</summary>
    public void ApplyPreference()
    {
        if (_shell.ActiveDockWorkspace != "sequence" || _shell.DockViewModel is not { } main) return;
        var wanted = main.Navigation.IsSceneMinimapFor("sequence");
        if (wanted && !IsActive) Enter();
        else if (!wanted && IsActive) Exit(showPane: true, remember: false);
        else if (wanted && _shell.WorkspaceDockHost.IsPaneVisible(SequenceScenePaneId))
        {
            // 표면은 미니맵에 있는데 복원한 배치가 3D 칸을 보이게 만든 경우(단계별 배치 저장을 끈 경우 등): 빈 칸을 숨긴다.
            _minimapSwitching = true;
            try { _shell.WorkspaceDockHost.SetPaneVisible(SequenceScenePaneId, false); }
            finally { _minimapSwitching = false; }
        }
        QueuePlacement();
    }

    /// <summary>창 메뉴 · 탭 머리로 3D 칸이 다시 열리면 표면을 칸으로 되돌린다.</summary>
    public void OnPaneShown(string paneId, bool visible)
    {
        if (_minimapSwitching || !visible || paneId != SequenceScenePaneId || !IsActive) return;
        Exit(showPane: false);
    }

    private void SetMinimapSurfaceLook(UserControl host, bool minimap)
    {
        foreach (var name in new[] { "SequenceSceneHeader", "SequenceSceneTools", "SequenceSceneFooter" })
            if (host.FindName(name) is FrameworkElement part)
            {
                if (minimap) part.Visibility = Visibility.Collapsed;
                else part.ClearValue(UIElement.VisibilityProperty);
            }
        // 미니맵에는 재생 헤드 번호 하나만(시안 13차).
        if (host.FindName("SequenceSceneStepBadges") is SequenceSceneStepBadgeLayer badges) badges.IsMinimap = minimap;
        // 칸에서는 GL 3D(SequenceScene3DViewport)가 기울인 보기를 맡고, 미니맵은 평면도라 2D 뷰포트를 쓴다. 보임은 로컬 값으로 덮고 나올 때 지운다(스타일 트리거로 돌아감).
        var viewport3D = host.FindName("SequenceScene3DViewport") as MachineScene3DViewport;
        if (minimap && viewport3D is not null) viewport3D.Visibility = Visibility.Collapsed;
        else viewport3D?.ClearValue(UIElement.VisibilityProperty);
        if (host.FindName("SequenceSceneViewport") is not MachineSceneViewport viewport) return;
        if (minimap)
        {
            // 평면도는 미니맵에서만 쓴다. 다른 단계와 같이 쓰는 보기 설정(Layout.IsObliqueView)은 건드리지 않는다.
            _minimapObliqueBinding = BindingOperations.GetBindingBase(viewport, MachineSceneViewport.IsObliqueViewProperty);
            viewport.IsObliqueView = false;
            viewport.IsHitTestVisible = false;
            viewport.Visibility = Visibility.Visible;
        }
        else
        {
            if (_minimapObliqueBinding is { } binding) BindingOperations.SetBinding(viewport, MachineSceneViewport.IsObliqueViewProperty, binding);
            else viewport.ClearValue(MachineSceneViewport.IsObliqueViewProperty);
            _minimapObliqueBinding = null;
            viewport.ClearValue(UIElement.IsHitTestVisibleProperty);
            viewport.ClearValue(UIElement.VisibilityProperty);
        }
    }

    private void FitMinimapSceneLater(UserControl host) => _shell.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        foreach (var name in new[] { "SequenceScene3DViewport", "SequenceSceneViewport" })
            if (host.FindName(name) is IMachineSceneView { IsVisible: true } viewport)
            {
                viewport.FitToLayout();
                return;
            }
    });

    private void PlaceSequenceMinimap()
    {
        if (_minimap?.Surface is null) return;
        var region = MinimapRegion();
        if (region is not { } area || _shell.DockViewModel?.Navigation.IsSequenceWorkspace != true)
        {
            if (_minimap.Visibility != Visibility.Collapsed) _minimap.Visibility = Visibility.Collapsed;
            return;
        }
        if (_minimap.Visibility != Visibility.Visible) _minimap.Visibility = Visibility.Visible;
        double width = _minimap.IsLarge ? Math.Max(MinimapWidth, Math.Round(area.Width * 0.64)) : MinimapWidth;
        double height = _minimap.IsLarge ? Math.Max(MinimapHeight, Math.Round(area.Height * 0.60)) : MinimapHeight;
        width = Math.Min(width, Math.Max(160, area.Width - 2 * MinimapMargin));
        height = Math.Min(height, Math.Max(120, area.Height - 2 * MinimapMargin));
        double left = area.Right - width - MinimapMargin, top = area.Bottom - height - MinimapMargin;
        if (!_minimap.IsLarge)
        {
            left += _minimapOffset.X;
            top += _minimapOffset.Y;
            // 고른 노드의 연필이 미니맵 밑에 깔리면 미니맵이 왼쪽 아래로 비킨다(사용자가 옮긴 자리는 그대로 둔다).
            if (_minimapOffset == default && SelectedFlowPencilBounds() is { } pencil && pencil.IntersectsWith(new Rect(left, top, width, height)))
                left = area.Left + MinimapMargin;
            left = Math.Max(area.Left + 4, Math.Min(area.Right - width - 4, left));
            top = Math.Max(area.Top + 4, Math.Min(area.Bottom - height - 4, top));
        }
        if (double.IsNaN(_minimap.Width) || Math.Abs(_minimap.Width - width) > 0.5) _minimap.Width = width;
        if (double.IsNaN(_minimap.Height) || Math.Abs(_minimap.Height - height) > 0.5) _minimap.Height = height;
        if (Math.Abs(Canvas.GetLeft(_minimap) - left) > 0.5 || double.IsNaN(Canvas.GetLeft(_minimap))) Canvas.SetLeft(_minimap, Math.Round(left));
        if (Math.Abs(Canvas.GetTop(_minimap) - top) > 0.5 || double.IsNaN(Canvas.GetTop(_minimap))) Canvas.SetTop(_minimap, Math.Round(top));
    }

    /// <summary>흐름도 문서(또는 같은 칸의 스텝 표)가 보이는 영역(덮개 좌표). 둘 다 안 보이면 null.</summary>
    private Rect? MinimapRegion()
    {
        FrameworkElement? target = _shell.SceneDocumentView is { IsVisible: true } document ? document
            : _shell.ActiveDockPanes.FirstOrDefault(pane => pane.Id == "sequence.table")?.Content as FrameworkElement;
        if (target is not { IsVisible: true, ActualWidth: > 40, ActualHeight: > 40 }) return null;
        try { return _shell.ToOverlay(target, new Rect(target.RenderSize)); }
        catch (InvalidOperationException) { return null; }
    }

    private Rect? SelectedFlowPencilBounds()
    {
        if (!_shell.SceneDocumentView.IsVisible) return null;
        _minimapFlow ??= FindVisual<FrameworkElement>(_shell.SceneDocumentView, element => element is ISequenceFlowView);
        if (_minimapFlow is not { IsVisible: true } flow) return null;
        var pencil = FindVisual<Button>(flow, button => button.Name == "FlowEditPencil" && button.IsVisible);
        return pencil is null ? null : _shell.ToOverlay(pencil, new Rect(pencil.RenderSize));
    }

    private FrameworkElement? _minimapFlow;

    private static T? FindVisual<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is T found && match(found)) return found;
            if (current is UIElement { Visibility: not Visibility.Visible }) continue;
            for (int index = System.Windows.Media.VisualTreeHelper.GetChildrenCount(current) - 1; index >= 0; index--)
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(current, index));
        }
        return null;
    }

    /// <summary>LayoutUpdated는 한 번의 배치에도 여러 번 온다. 자리 계산은 한 번으로 모은다.</summary>
    public void QueuePlacement()
    {
        if (_minimapPlacementQueued || _minimap?.Surface is null) return;
        _minimapPlacementQueued = true;
        _shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _minimapPlacementQueued = false;
            PlaceSequenceMinimap();
        });
    }

    private bool _minimapPlacementQueued;
}
