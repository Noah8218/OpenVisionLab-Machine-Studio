using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Xml.Linq;
using AvalonDock.Layout;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.Docking;
using OpenVisionLab.Wpf.MessageDialogs;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class ShellWindow : MachineFluentWindow
{
    private static readonly DependencyPropertyKey SequenceDockDisplayHeightPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(SequenceDockDisplayHeight), typeof(GridLength), typeof(ShellWindow),
            new PropertyMetadata(new GridLength(258)));
    public static readonly DependencyProperty SequenceDockDisplayHeightProperty = SequenceDockDisplayHeightPropertyKey.DependencyProperty;
    public GridLength SequenceDockDisplayHeight => (GridLength)GetValue(SequenceDockDisplayHeightProperty);

    private static readonly DependencyPropertyKey EquipmentDockDisplayHeightPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(EquipmentDockDisplayHeight), typeof(GridLength), typeof(ShellWindow),
            new PropertyMetadata(new GridLength(258)));
    public static readonly DependencyProperty EquipmentDockDisplayHeightProperty = EquipmentDockDisplayHeightPropertyKey.DependencyProperty;
    public GridLength EquipmentDockDisplayHeight => (GridLength)GetValue(EquipmentDockDisplayHeightProperty);

    private static readonly DependencyProperty EquipmentRightDockVisualWidthProperty = DependencyProperty.Register(
        "EquipmentRightDockVisualWidth", typeof(double), typeof(ShellWindow),
        new PropertyMetadata(0d, (owner, args) => ((ShellWindow)owner).UpdateEquipmentRightDockVisual((double)args.NewValue)));

    public static readonly DependencyProperty IsCompactLayoutProperty =
        DependencyProperty.RegisterAttached(
            "IsCompactLayout",
            typeof(bool),
            typeof(ShellWindow),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsNarrowLayoutProperty =
        DependencyProperty.RegisterAttached(
            "IsNarrowLayout",
            typeof(bool),
            typeof(ShellWindow),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsEquipmentInspectorOpenProperty = DependencyProperty.RegisterAttached(
        "IsEquipmentInspectorOpen", typeof(bool), typeof(ShellWindow),
        new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static readonly DependencyProperty IsLeftPanelOpenProperty = DependencyProperty.RegisterAttached(
        "IsLeftPanelOpen", typeof(bool), typeof(ShellWindow), new PropertyMetadata(true, OnEquipmentInspectorOpenChanged));

    public static bool GetIsLeftPanelOpen(DependencyObject element) => (bool)element.GetValue(IsLeftPanelOpenProperty);
    public static void SetIsLeftPanelOpen(DependencyObject element, bool value) => element.SetValue(IsLeftPanelOpenProperty, value);

    public static readonly DependencyProperty IsEquipmentPaletteOpenProperty = DependencyProperty.RegisterAttached(
        "IsEquipmentPaletteOpen", typeof(bool), typeof(ShellWindow), new PropertyMetadata(true, OnEquipmentInspectorOpenChanged));

    public static bool GetIsEquipmentPaletteOpen(DependencyObject element) => (bool)element.GetValue(IsEquipmentPaletteOpenProperty);
    public static void SetIsEquipmentPaletteOpen(DependencyObject element, bool value) => element.SetValue(IsEquipmentPaletteOpenProperty, value);

    public static readonly DependencyProperty IsEquipmentWorkspaceProperty =DependencyProperty.Register(
        "IsEquipmentWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsEquipmentWorkspace(DependencyObject element) => (bool)element.GetValue(IsEquipmentWorkspaceProperty);
    public static void SetIsEquipmentWorkspace(DependencyObject element, bool value) => element.SetValue(IsEquipmentWorkspaceProperty, value);

    public static readonly DependencyProperty IsSequenceWorkspaceProperty = DependencyProperty.Register(
        "IsSequenceWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsSequenceWorkspace(DependencyObject element) => (bool)element.GetValue(IsSequenceWorkspaceProperty);
    public static void SetIsSequenceWorkspace(DependencyObject element, bool value) => element.SetValue(IsSequenceWorkspaceProperty, value);

    public static readonly DependencyProperty IsInspectionWorkspaceProperty = DependencyProperty.Register(
        "IsInspectionWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsInspectionWorkspace(DependencyObject element) => (bool)element.GetValue(IsInspectionWorkspaceProperty);
    public static void SetIsInspectionWorkspace(DependencyObject element, bool value) => element.SetValue(IsInspectionWorkspaceProperty, value);

    public static readonly DependencyProperty IsResultsWorkspaceProperty = DependencyProperty.Register(
        "IsResultsWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsResultsWorkspace(DependencyObject element) => (bool)element.GetValue(IsResultsWorkspaceProperty);
    public static void SetIsResultsWorkspace(DependencyObject element, bool value) => element.SetValue(IsResultsWorkspaceProperty, value);

    public static readonly DependencyProperty IsSimulationOverviewWorkspaceProperty = DependencyProperty.Register(
        "IsSimulationOverviewWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsSimulationOverviewWorkspace(DependencyObject element) => (bool)element.GetValue(IsSimulationOverviewWorkspaceProperty);
    public static void SetIsSimulationOverviewWorkspace(DependencyObject element, bool value) => element.SetValue(IsSimulationOverviewWorkspaceProperty, value);

    public static readonly DependencyProperty IsExperimentWorkspaceProperty = DependencyProperty.Register(
        "IsExperimentWorkspace", typeof(bool), typeof(ShellWindow), new PropertyMetadata(false, OnEquipmentInspectorOpenChanged));

    public static bool GetIsExperimentWorkspace(DependencyObject element) => (bool)element.GetValue(IsExperimentWorkspaceProperty);
    public static void SetIsExperimentWorkspace(DependencyObject element, bool value) => element.SetValue(IsExperimentWorkspaceProperty, value);

    // 시안 4단계: 왼쪽 검증 목록이 하단 도크 행까지 내려온다. 검증 탐색기 바깥 Border가 이 여백(아래쪽 음수)을 받아 늘어난다.
    public static readonly DependencyProperty ExperimentExplorerExtensionProperty = DependencyProperty.RegisterAttached(
        "ExperimentExplorerExtension", typeof(Thickness), typeof(ShellWindow),
        new FrameworkPropertyMetadata(new Thickness(0), FrameworkPropertyMetadataOptions.Inherits));

    public static Thickness GetExperimentExplorerExtension(DependencyObject element) => (Thickness)element.GetValue(ExperimentExplorerExtensionProperty);
    public static void SetExperimentExplorerExtension(DependencyObject element, Thickness value) => element.SetValue(ExperimentExplorerExtensionProperty, value);

    public static readonly DependencyProperty IsResultsListExpandedProperty = DependencyProperty.RegisterAttached(
        "IsResultsListExpanded", typeof(bool), typeof(ShellWindow), new PropertyMetadata(true, OnEquipmentInspectorOpenChanged));

    public static bool GetIsResultsListExpanded(DependencyObject element) => (bool)element.GetValue(IsResultsListExpandedProperty);
    public static void SetIsResultsListExpanded(DependencyObject element, bool value) => element.SetValue(IsResultsListExpandedProperty, value);

    private static readonly DependencyPropertyKey IsShortViewportPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsShortViewport), typeof(bool), typeof(ShellWindow), new PropertyMetadata(false));
    public static readonly DependencyProperty IsShortViewportProperty = IsShortViewportPropertyKey.DependencyProperty;
    public bool IsShortViewport => (bool)GetValue(IsShortViewportProperty);

    private readonly Dictionary<(int Workspace, int ExecutionTab), double> _preferredLeftWidths = new();
    private (int Workspace, int ExecutionTab) _lastLeftWidthOwner;
    private double _lastLeftWorkspaceWidth;
    private bool _wasEquipmentWorkspace;
    private bool _wasSequenceWorkspace;
    private bool _wasAlignedWorkspace;
    private bool _wasResultsWorkspace;
    private double _equipmentLeftInset;
    private double _experimentLeftInset;
    private const double ExperimentExplorerWidth = 280;
    private bool _closeApproved;
    private bool _closeResolutionRunning;
    private bool _workspaceWidthsInitialized;
    private bool _isNarrowLayout;
    private readonly Size _nominalMinimumSize;
    private readonly Size _nominalMaximumSize;
    private Rect _monitorWorkArea = Rect.Empty;
    private DpiScale _monitorDpi;
    private bool _dockingInitialized;
    private bool _changingDockWorkspace;
    private string? _activeDockWorkspace;
    private MainViewModel? _dockViewModel;
    private IReadOnlyList<DockPane> _activeDockPanes = [];
    // 시퀀스 편집 모듈의 미니맵 담당(SequenceMinimapController)이 지금 단계, 칸, 화면 모델을 읽는다.
    internal string? ActiveDockWorkspace => _activeDockWorkspace;
    internal IReadOnlyList<DockPane> ActiveDockPanes => _activeDockPanes;
    internal MainViewModel? DockViewModel => _dockViewModel;
    private ISequenceMinimap? _sequenceMinimap;
    /// <summary>2. 시퀀스 편집의 3D 미니맵. 시퀀스 편집 모듈이 없으면 null.</summary>
    internal ISequenceMinimap? SequenceMinimap => _sequenceMinimap ??= OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.CreateMinimap(this);
    internal bool IsSequenceSceneMinimap => _sequenceMinimap?.IsActive == true;
    private Mmi.MmiOperatorLayoutView? _inspectionResponsiveView;
    private LayoutAnchorable? _inspectionResponsiveTool;
    private bool _inspectionInline;
    private bool _inspectionCustomized;
    private string? _inspectionExpectedLayout;
    private (LayoutAnchorablePane Pane, GridLength Height)? _inspectionExpandedDockHeight;
    private DispatcherOperation? _inspectionHeightUpdate;

    public ShellWindow()
    {
        InitializeComponent();
        _nominalMinimumSize = new Size(MinWidth, MinHeight);
        _nominalMaximumSize = new Size(MaxWidth, MaxHeight);
        InitializeWorkspaceDocking();
        InitializeEquipmentLink();
        InitializeEquipmentStepMode();
        InitializeToastPlacement();
        SourceInitialized += (_, _) => RefreshMonitorWorkArea();
        Loaded += (_, _) => RefreshMonitorWorkArea(force: true);
        LocationChanged += (_, _) => RefreshMonitorWorkArea();
        StateChanged += (_, _) => RefreshMonitorWorkArea(force: true);
        DpiChanged += (_, args) => RefreshMonitorWorkArea(args.NewDpi);
        // 토스트 절 7: 보이게 될 때마다 시안 r85Fade(투명 → 불투명, 이동 없음)를 한 번 재생한다.
        ShellToast.IsVisibleChanged += (_, e) => { if (e.NewValue is true) OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(ShellToast, "r85Fade"); };
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is MainViewModel previous) previous._mainWpfInteractionHost.DetachShell(this, previous);
            if (args.NewValue is MainViewModel current) current._mainWpfInteractionHost.AttachShell(this, current);
        };
        DataContextChanged += (_, args) => RecipeGalleryHost.Content = (args.NewValue as MainViewModel)?.RecipeGallery?.CreateView();
        DataContextChanged += (_, args) => LessonPanelHost.Child = (args.NewValue as MainViewModel)?.Lessons?.CreatePanel();
        DataContextChanged += (_, args) => AttachInspectionTrials(args.OldValue as MainViewModel, args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachImageSetDialogs(args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachTableNgDialogs(args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachSimulationDialogs(args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachBulkMoveBlur(args.OldValue as MainViewModel, args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachDockPlacement(args.OldValue as MainViewModel, args.NewValue as MainViewModel);
        DataContextChanged += (_, args) => AttachWorkspaceDocking(args.NewValue as MainViewModel);
        ShellRoot.SizeChanged += (_, args) => { SetValue(IsShortViewportPropertyKey, args.NewSize.Height <= 820); ShellToast.MaxWidth = args.NewSize.Width * 0.7; }; // 시안 토스트 max-width 70vw
        Loaded += (_, _) => UpdateAdaptiveLayout(ActualWidth);
        SizeChanged += (_, args) => UpdateAdaptiveLayout(args.NewSize.Width);
        WorkspaceRowsGrid.IsVisibleChanged += OnWorkspaceVisibilityChanged;
        WorkspaceColumnsGrid.SizeChanged += (_, _) => UpdateAdaptiveLayout(ActualWidth);
        BottomEventJournalView.SizeChanged += (_, _) => SyncLeftToolRegionExtent();
        // 아래 도크 내용은 앱 시작 중 처음 보일 때 만들어질 수 있으므로(EventJournalView) 만든 뒤에 단추를 찾는다.
        BottomEventJournalView.WhenContentCreated(() =>
        {
            if (BottomEventJournalView.FindPart("BottomOpenCloseButton") is System.Windows.Controls.Primitives.ToggleButton drawer)
                // 명령 없이 양방향 바인딩으로 여닫는 단계(시뮬레이션 · 실험 · 결과 등)에서도 사용자가 누른 값을 모든 단계의 공통 열림값으로 남긴다(시안 dockPref).
                drawer.Click += (_, _) =>
                {
                    if (drawer.Command is null && (DataContext as MainViewModel)?.Navigation is { } navigation)
                        navigation.RememberDockExpansion();
                };
        });
        BottomWorkspaceSplitter.SizeChanged += (_, _) => SyncLeftToolRegionExtent();
        SequenceBottomResizeThumb.SizeChanged += (_, _) => SyncLeftToolRegionExtent();
        // 모달 창이 열려 있는 동안 셸 dim 층을 켠다. 정적 이벤트라 창이 닫힐 때 해제한다.
        void SyncModalBackdrop(object? sender, EventArgs e)
        {
            var spec = DialogBackdropState.DevSpecOpen;
            var open = spec || DialogBackdropState.IsOpen && !OwnedWindows.OfType<BeltPlacementDialog>().Any();
            ShellModalBackdrop.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            ShellModalBackdrop.Background = (System.Windows.Media.Brush)FindResource(spec ? "Ovl.DevSpec.Backdrop" : "Ovl.Dialog.Backdrop");
            // 시안 dialog::backdrop blur(3px) = 3 ÷ 1.15(ShellScale) ≈ 2.6 DIP. 효과는 모달이 열린 동안에만 둔다. 개발 명세서 덮개는 흐림이 없다.
            ShellRoot.Effect = open && !spec ? new System.Windows.Media.Effects.BlurEffect { Radius = 2.6, KernelType = System.Windows.Media.Effects.KernelType.Gaussian, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance } : null;
        }
        DialogBackdropState.Changed += SyncModalBackdrop;
        Closed += (_, _) => DialogBackdropState.Changed -= SyncModalBackdrop;
        SyncModalBackdrop(null, EventArgs.Empty);
    }

    private void InitializeWorkspaceDocking()
    {
        // Move the existing controls once. The workspace host owns placement, never editor or engine lifetime.
        foreach (var view in new FrameworkElement[] { LeftToolRegionView, SceneDocumentView, RightToolRegionView, BottomEventJournalView, EquipmentLibraryPaletteView })
        {
            if (view.Parent is Panel parent) parent.Children.Remove(view);
            view.ClearValue(StyleProperty);
            view.Width = double.NaN;
            view.Height = double.NaN;
            view.MinWidth = 0;
            view.MaxWidth = double.PositiveInfinity;
            view.MaxHeight = double.PositiveInfinity;
            view.Margin = new Thickness(0);
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.VerticalAlignment = VerticalAlignment.Stretch;
            view.Visibility = Visibility.Visible;
        }
        foreach (var row in WorkspaceRowsGrid.RowDefinitions.Skip(3))
        {
            row.MinHeight = 0;
            row.MaxHeight = 0;
            row.Height = new GridLength(0);
        }
        foreach (var legacy in new UIElement[] { EvidenceDockTargets, BottomWorkspaceSplitter, SequenceBottomResizeThumb, DockCollapsedRightStrip, DockRightResizeThumb, ClosedDockOpenButton })
            legacy.Visibility = Visibility.Collapsed;
        _dockingInitialized = true;
        // 시안 v24: 2. 시퀀스 편집의 3D · 장치별 트랙은 혼자 있어도 탭을 보인다(탭이 끌어 붙이는 손잡이다).
        // 칸이 하나만 남아도 탭 줄을 보이는 칸: 시퀀스 편집 3D · 트랙, 장비 배치 [속성 | 장치 추가](E02).
        OpenVisionLab.Wpf.Docking.DockAlwaysTabbedConverter.IsAlwaysTabbed = id => id is "sequence.scene" or "sequence.tracks" or "equipment.inspector" or "equipment.library";
        WorkspaceDockHost.PaneVisibilityChanged += OnDockPaneVisibilityChanged;
        WorkspaceDockHost.LayoutPlacementChanged += OnDockLayoutPlacementChanged;
        WorkspaceDockHost.Manager.ContentFloated += (_, _) => MarkInspectionLayoutCustomized();
        WorkspaceDockHost.Manager.ContentDocked += (_, _) => MarkInspectionLayoutCustomized();
        OvlTheme.ModeChanged += OnDockThemeChanged;
        OnDockThemeChanged(null, EventArgs.Empty);
        UpdateDockChromeLabels();
    }

    private void AttachWorkspaceDocking(MainViewModel? viewModel)
    {
        SaveWorkspaceDockLayout();
        if (_dockViewModel is { } previous)
        {
            previous.Navigation.LanguageChanged -= OnDockLanguageChanged;
            previous.Navigation.DockPaneRequested = null;
            previous.Navigation.ResetDockLayoutRequested = null;
            DetachWorkspaceMemory(previous);
            previous.EquipmentDeviceAdded -= OnEquipmentDeviceAdded;
            previous.ReviewBeltPlacement = null;
        }
        _dockViewModel = viewModel;
        _activeDockWorkspace = null;
        foreach (var view in new FrameworkElement[] { LeftToolRegionView, SceneDocumentView, RightToolRegionView, BottomEventJournalView, EquipmentLibraryPaletteView })
            view.DataContext = viewModel;
        if (viewModel is null) return;
        viewModel.Navigation.DockPaneRequested = ToggleWorkspaceDockPane;
        viewModel.Navigation.ResetDockLayoutRequested = ResetWorkspaceDockLayout;
        viewModel.WorkspaceMemory.CaptureView = SceneDocumentView.CaptureWorkspaceView;
        viewModel.WorkspaceMemory.RestoreView = SceneDocumentView.ApplyBookmark;
        viewModel.WorkspaceMemory.CapturePanels = CaptureNamedPanels;
        viewModel.WorkspaceMemory.RestorePanels = RestoreNamedPanels;
        viewModel.WorkspaceMemory.Confirm = (message, accept, cancel) => WpfMessageDialog.Show(this, new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Workspace.Memory.Menu"),
            Message = message, Kind = WpfMessageDialogKind.Question, DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = accept, SecondaryButtonText = cancel
        }) == WpfMessageDialogResult.Yes;
        viewModel.Navigation.LanguageChanged += OnDockLanguageChanged;
        viewModel.EquipmentDeviceAdded += OnEquipmentDeviceAdded;
        viewModel.ReviewBeltPlacement = review => new OpenVisionLab.MachineStudio.View.Dialogs.BeltPlacementDialog(
            review, ShellScale.GetScale(ActualWidth, ActualHeight)) { Owner = this }.ShowDialog() == true;
        SwitchDockWorkspace();
    }

    // 시안 v24 E04: 라이브러리에서 장치를 넣으면 같은 열이 그 장치의 [속성]으로 바뀐다(속성 탭이 닫혀 있으면 연다).
    private void OnEquipmentDeviceAdded(object? sender, string componentId)
    {
        if (_activeDockWorkspace != "equipment" || _dockViewModel is not { } main) return;
        var command = main.Navigation.RevealAddedDeviceCommand;
        if (command.CanExecute(null)) command.Execute(null);
        WorkspaceDockHost.ActivatePane("equipment.inspector");
    }

    /// <summary>
    /// 시안 v24 S07 · E05 [장치 추가](활동 막대): 1. 장비 배치로 옮겨 [속성 | 장치 추가] 열의 [장치 추가] 탭(라이브러리)을 연다.
    /// 위쪽 도구 막대의 [+ 장치 추가] 대화상자(V08)는 그대로다(E27).
    /// </summary>
    internal void OpenDeviceLibrary()
    {
        if (_dockViewModel?.Navigation.TryOpenDeviceLibrary() != true) return;
        WorkspaceDockHost.ActivatePane("equipment.library");
    }

    /// <summary>
    /// 3. 비전 설정 영상 머리 [이미지 소스 수정]: 카메라 속성 칸(inspection.camera)을 보이게 하고 촬영 구성 펼침을 연다.
    /// 카메라 카드는 v24에서 왼쪽 목록이 아니라 이 칸에 있으므로 목록은 열지 않는다.
    /// </summary>
    internal void ShowInspectionCameraSource()
    {
        if (_activeDockWorkspace != "inspection" ||
            _activeDockPanes.FirstOrDefault(pane => pane.Id == "inspection.camera")?.Content is not Project.InspectionCameraPropertiesView camera) return;
        if (!WorkspaceDockHost.IsPaneVisible("inspection.camera")) WorkspaceDockHost.SetPaneVisible("inspection.camera", true);
        WorkspaceDockHost.ActivatePane("inspection.camera");
        RefreshDockPaneMenu();
        camera.UpdateLayout();
        camera.ShowCameraSource();
    }

    private void SwitchDockWorkspace()
    {
        if (_dockViewModel is not { } main || _changingDockWorkspace) return;
        var navigation = main.Navigation;
        var workspace = navigation.DockWorkspace;
        if (_activeDockWorkspace == workspace) return;
        SaveWorkspaceDockLayout();
        _changingDockWorkspace = true;
        try
        {
            var panes = new List<DockPane>
            {
                new(workspace + ".document", workspace == "sequence" ? SequenceFlowTitle() : DockWorkspaceTitle(workspace),
                    SceneDocumentView, DockPaneKind.Document, CanClose: false)
            };
            if (workspace is "equipment" or "sequence" or "inspection" or "results")
                panes.Add(new(workspace + ".explorer", OpenVisionLab.OpenVisionLanguageService.T(workspace switch
                {
                    "sequence" => "Shell.Sequence", "inspection" => "Workspace.Execution", "results" => "Workspace.Results", _ => "Workspace.Equipment"
                }), LeftToolRegionView, Side: DockSide.Left, Size: navigation.WorkspaceLeftWidth ?? (workspace == "results" ? 248 : CompactExplorerWidth(workspace)),
                    // 시안 v24 B 구조: 목록 열림은 단계마다 따로(장비 배치 열림 · 시퀀스 편집 · 비전 설정 닫힘이 기본).
                    IsVisible: workspace is "equipment" or "sequence" or "inspection" ? navigation.IsLeftPanelOpenFor(workspace) : navigation.IsLeftPanelOpen));
            // 시안 R99 시뮬레이션 뷰는 왼쪽 탐색기를 숨긴다. 사용자 결정(2026-12-01)으로 패널은 두되 기본은 접힘이며,
            // 보기·창 메뉴의 창 목록이나 저장한 배치로만 열린다(IsLeftPanelOpen과 묶지 않는다).
            if (workspace == "simulation")
                panes.Add(new("simulation.explorer", SimulationExplorerTitle(), LeftToolRegionView, Side: DockSide.Left, Size: 280, IsVisible: false));
            if (workspace == "sequence")
                panes.Add(new(workspace + ".inspector", OpenVisionLab.OpenVisionLanguageService.T("Shell.Properties"), RightToolRegionView,
                    // 시안 v24(10차): 시퀀스 편집은 속성 열을 기본으로 닫고 고른 자리의 편집 칸에서 고친다.
                    Size: navigation.WorkspaceInspectorWidth ?? 350, IsVisible: navigation.IsInspectorOpenFor(workspace), Group: "inspector"));
            if (workspace == "equipment")
            {
                // 시안 v24(U141 "오른쪽에 있는 것도 왼쪽에 몰아 연속적으로 동선", E01 · E02 · E05): 열 순서는 목록 | [속성 | 장치 추가] | 장면이다.
                // 속성과 라이브러리는 목록 바로 오른쪽 안쪽 열의 같은 묶음(탭)이라 같은 폭을 쓰고, 장면 오른쪽에 빈 열이 남지 않는다.
                // [속성] 탭은 열의 기본 탭이라 단계에 들어올 때 늘 연다(예전 오른쪽 속성 열을 닫아 둔 값은 쓰지 않는다).
                panes.Add(new("equipment.inspector", OpenVisionLab.OpenVisionLanguageService.T("Shell.Properties"), RightToolRegionView, Side: DockSide.Left,
                    Size: navigation.WorkspaceInspectorWidth ?? EquipmentPropsColumnWidth, IsVisible: true, Group: EquipmentPropsGroup, CanClose: false, Column: EquipmentPropsGroup));
                panes.Add(new("equipment.library", EquipmentLibraryTitle(), EquipmentLibraryPaletteView, Side: DockSide.Left,
                    Size: navigation.WorkspaceInspectorWidth ?? EquipmentPropsColumnWidth, IsVisible: navigation.IsEquipmentPaletteOpen, Group: EquipmentPropsGroup, Column: EquipmentPropsGroup));
            }
            if (BottomEventJournalView.View is not null) panes.Add(new(workspace + ".evidence", OpenVisionLab.OpenVisionLanguageService.T("Diagnostics.Title"), BottomEventJournalView,
                Side: navigation.IsDockRight ? DockSide.Right : DockSide.Bottom, Size: navigation.IsDockRight ? navigation.DockRightWidth : navigation.DockBottomHeight ?? 258,
                IsVisible: navigation.IsEvidenceExpanded));
            panes.AddRange(StudioWorkspaceDockPanes.Collect(SceneDocumentView, workspace).Select(pane => pane with { Title = StudioWorkspaceDockPanes.GetTitle(pane.Id) ?? pane.Title }));
            _activeDockPanes = panes;
            _activeDockWorkspace = workspace;
            // 시안 v24(13차): 칸 경계 손잡이 줄은 칸이 넷인 2. 시퀀스 편집에서 보인다.
            WorkspaceDockHost.ShowsResizeGrips = workspace == "sequence";
            // 작업 모드별 배치 저장을 끄면 저장된 배치를 읽지 않아 모드를 바꿀 때마다 기본 배치로 연다.
            var savedDockLayout = navigation.RestoreDockLayout(workspace, main.Settings.LayoutPerMode, out var discardedSequenceLayout);
            // 저장한 배치는 칸의 위치 · 크기에만 쓰고, 하단 패널 열림은 탐색 상태(단계가 같이 쓰는 값, 시안 dockPref)를 따른다.
            // 배치에 남은 열림 상태를 그대로 두면 아래 동기화가 다른 단계에서 고른 값을 덮어쓴다.
            var evidenceOpen = navigation.IsEvidenceExpanded;
            // 배치는 전환 한 번에 한 번만 대입한다(2026-12-05 탭 전환 측정: 예전에는 기본 배치 · 호스트가 기억한 배치 · 저장한 배치를 차례로 세 번 대입했다).
            // 저장한 배치가 없거나 복원하지 못하면 호스트가 이 단계에서 마지막으로 본 배치, 그것도 없으면 기본 배치를 쓴다.
            WorkspaceDockHost.SetWorkspace(workspace, panes, savedDockLayout);
            if (discardedSequenceLayout)
            {
                WorkspaceDockHost.SetPaneVisible("sequence.explorer", false);
                WorkspaceDockHost.SetPaneVisible("sequence.inspector", false);
            }
            // 장비 배치 열의 [속성]은 늘 있는 기본 탭이다(E02). 저장한 배치가 숨겨 두었어도 다시 두고, 기본 배치면 앞에 온다.
            if (workspace == "equipment")
            {
                if (!WorkspaceDockHost.IsPaneVisible("equipment.inspector")) WorkspaceDockHost.SetPaneVisible("equipment.inspector", true);
                // [스텝] 모드에서 속성 열과 함께 숨긴 [스텝 추가] 탭도 [속성] 옆에 되돌린다(ShellWindow.EquipmentStepMode).
                RestoreStepAddTabOnEquipmentEntry();
                if (savedDockLayout is null) WorkspaceDockHost.ActivatePane("equipment.inspector");
            }
            WorkspaceDockHost.SetPaneVisible(workspace + ".evidence", evidenceOpen);
            // 시뮬레이션 [단계 목록] · 장치 칸도 같다: 저장한 배치에 남은 표시 상태가 아니라 탐색 상태(기본 닫힘, 사용자 결정 2026-12-05)를 따른다.
            // 예전 배치는 두 칸을 함께 열어 둔 채 저장되어 있을 수 있다.
            if (workspace == "simulation")
            {
                WorkspaceDockHost.SetPaneVisible("simulation.steps", navigation.IsSimulationStepListOpen);
                WorkspaceDockHost.SetPaneVisible("simulation.devices", navigation.IsSimulationDevicesOpen);
                WorkspaceDockHost.SetPaneVisible("simulation.condition-history", navigation.IsSimulationConditionHistoryOpen);
            }
            // 단계 목록은 실행 기록과 같은 아래쪽 칸을 쓰므로, 칸은 먼저 추가된 실행 기록의 기본 높이로 만들어진다.
            // 저장한 배치가 없을 때만 사용자가 정한 목록 높이로 맞춘다(저장한 배치가 있으면 그 칸 높이를 그대로 쓴다).
            if (workspace == "simulation" && savedDockLayout is null)
                WorkspaceDockHost.SetPaneSize("simulation.steps", navigation.SimulationStepListHeight);
            // 실험·데이터(조건·이상 모드)로 바로 들어오면 아래 도크를 접는다(시안 ws==='exp'에는 아래 도크가 없다, G0742). 관찰로 돌아오면 ShellNavigationViewModel이 다시 연다.
            if (workspace == "experiment" && navigation.IsExperimentFaultConditionMode)
                WorkspaceDockHost.SetPaneVisible("experiment.evidence", false);
            if (workspace == "inspection")
            {
                _inspectionResponsiveTool = WorkspaceDockHost.Manager.Layout.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(p => p.ContentId == "inspection.properties");
                if (_inspectionResponsiveView is not null)
                {
                    _inspectionResponsiveView.ResponsiveSettingsFloatRequested -= OnInspectionSettingsFloat;
                    _inspectionResponsiveView.InspectionSettingsWidthChanged -= OnInspectionSettingsWidthChanged;
                }
                _inspectionResponsiveView = StudioWorkspaceDockPanes.InspectionView(SceneDocumentView);
                _inspectionResponsiveView.ResponsiveSettingsFloatRequested += OnInspectionSettingsFloat;
                _inspectionResponsiveView.InspectionSettingsWidthChanged += OnInspectionSettingsWidthChanged;
                var saved = navigation.ReadDockLayout(workspace);
                var current = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
                _inspectionCustomized = saved?.Contains("StudioInspectionCustomized=\"true\"", StringComparison.Ordinal) == true
                    || current != DefaultInspectionLayoutSignature(panes);
                _inspectionExpectedLayout = current;
            }
            SynchronizeNavigationWithDockPanes();
            if (workspace == "simulation") ApplySimulationPaneVisibility(navigation);
            RefreshDockPaneMenu();
        }
        finally { _changingDockWorkspace = false; }
        UpdateInspectionResponsiveLayout();
        ApplyDockMaximize();
        // 시안 v24(13차) 3D 미니맵: 다른 단계에서는 숨기고, 2. 시퀀스 편집으로 돌아오면 저장한 상태를 다시 건다.
        if (workspace == "sequence") SequenceMinimap?.ApplyPreference();
        else _sequenceMinimap?.QueuePlacement();
        // 시안 v26 R10: 칸을 새로 만든 뒤 [장치 추가] 탭 제목 · 누름 처리를 1단계 [스텝] 모드에 맞춘다.
        UpdateEquipmentStepTab();
        // 시안 v24 S04: 좁은 창에서 장비 배치 두 열을 접이 탭으로 접는다(ShellWindow.NarrowFolding).
        ApplyNarrowEquipmentFolding();
    }

    private static void DetachWorkspaceMemory(MainViewModel main)
    {
        main.WorkspaceMemory.CaptureView = null;
        main.WorkspaceMemory.RestoreView = null;
        main.WorkspaceMemory.CapturePanels = null;
        main.WorkspaceMemory.RestorePanels = null;
        main.WorkspaceMemory.Confirm = null;
    }

    private string? CaptureNamedPanels(string workspace)
    {
        if (_changingDockWorkspace || _activeDockWorkspace != workspace || WorkspaceDockHost.WorkspaceId != workspace) return null;
        var layout = WithoutDockMaximize(workspace, WorkspaceDockHost.SaveLayout());
        return ShellNavigationViewModel.HasRequiredDockPane(workspace, layout) ? layout : null;
    }

    private bool RestoreNamedPanels(string workspace, string layout)
    {
        if (_changingDockWorkspace || _activeDockWorkspace != workspace || WorkspaceDockHost.WorkspaceId != workspace
            || !ShellNavigationViewModel.HasRequiredDockPane(workspace, layout)) return false;
        // 다른 화면의 문서나 닫힌 주 문서로 현재 작업 영역을 바꾸지 않는다. 세부 배치와 실패 복구는 기존 도킹 호스트가 처리한다.
        try
        {
            using var input = System.Xml.XmlReader.Create(new System.IO.StringReader(layout),
                new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
            var xml = XDocument.Load(input);
            var document = workspace + ".document";
            if (xml.Root?.Name != "LayoutRoot" || xml.Descendants("LayoutDocument").Count(item => (string?)item.Attribute("ContentId") == document) != 1
                || xml.Descendants("HostClosedDocuments").Elements("Pane").Any(item => (string?)item.Attribute("Id") == document)) return false;
        }
        catch (System.Xml.XmlException) { return false; }

        _changingDockWorkspace = true;
        try
        {
            if (!WorkspaceDockHost.RestoreLayout(layout)) return false;
            if (workspace == "inspection")
            {
                _inspectionResponsiveTool = WorkspaceDockHost.Manager.Layout.Descendents().OfType<LayoutAnchorable>()
                    .FirstOrDefault(pane => pane.ContentId == "inspection.properties");
                _inspectionCustomized = true;
                _inspectionExpectedLayout = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
            }
            OnDockLanguageChanged(null, EventArgs.Empty);
            SynchronizeNavigationWithDockPanes();
            RefreshDockPaneMenu();
        }
        finally { _changingDockWorkspace = false; }
        UpdateInspectionResponsiveLayout();
        ApplyNarrowEquipmentFolding();
        return true;
    }

    private void SaveWorkspaceDockLayout()
    {
        RestoreInspectionDockHeight();
        SetInspectionSettingsInline(false);
        if (_activeDockWorkspace is { } workspace && _dockViewModel is { } main)
        {
            var layout = workspace == "simulation" && _simulationSceneLayout is not null
                ? _simulationSceneLayout : WorkspaceDockHost.SaveLayout();
            if (workspace == "inspection" && _inspectionCustomized)
            {
                var xml = XDocument.Parse(layout); xml.Root!.SetAttributeValue("StudioInspectionCustomized", "true"); layout = xml.ToString(SaveOptions.DisableFormatting);
            }
            main.Navigation.RememberDockLayout(workspace, WithoutDockMaximize(workspace, layout));
        }
    }

    private void ResetWorkspaceDockLayout()
    {
        if (_activeDockWorkspace is null) return;
        _changingDockWorkspace = true;
        try
        {
            RestoreInspectionDockHeight();
            SetInspectionSettingsInline(false);
            // [기본 배치]는 미니맵도 끈다(시안 13차). 칸을 다시 만들기 전에 표면을 3D 칸으로 되돌린다.
            if (_activeDockWorkspace == "sequence") _sequenceMinimap?.Exit(showPane: false);
            ForgetDockMaximize(_activeDockWorkspace);
            if (_activeDockWorkspace == "inspection") _inspectionCustomized = false;
            _activeDockPanes = _activeDockPanes.Select(DefaultDockPane).ToArray();
            // 칸 정의를 기본값으로 바꾸고 기본 배치로 되돌린다(배치 대입 한 번).
            WorkspaceDockHost.ResetLayout(_activeDockPanes);
            if (_activeDockWorkspace == "inspection")
                _inspectionResponsiveTool = WorkspaceDockHost.Manager.Layout.Descendents().OfType<LayoutAnchorable>().First(p => p.ContentId == "inspection.properties");
            OnDockLanguageChanged(null, EventArgs.Empty);
            _dockViewModel?.Navigation.RememberDockLayout(_activeDockWorkspace, null);
            SynchronizeNavigationWithDockPanes();
            RefreshDockPaneMenu();
            if (_activeDockWorkspace == "inspection") _inspectionExpectedLayout = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
        }
        finally { _changingDockWorkspace = false; }
        UpdateInspectionResponsiveLayout();
    }

    /// <summary>시안 v24 장비 배치의 [속성 | 장치 추가] 안쪽 열(목록과 장면 사이) 묶음 이름과 기본 폭.</summary>
    private const string EquipmentPropsGroup = ShellNavigationViewModel.EquipmentPropsGroup;
    private const double EquipmentPropsColumnWidth = 350;

    /// <summary>
    /// 목록 칸 기본 폭: 280, 창이 1400 이하이면 장비 배치 · 비전 설정은 240(시안 #dkZone-left의 1280 캡처 값).
    /// 장비 배치는 목록 | 속성(350) | 장면 순이라 1280 창에서 280을 쓰면 장면이 시안 최소 620보다 좁아진다(v24 E01).
    /// </summary>
    private double CompactExplorerWidth(string workspace)
    {
        var width = ActualWidth > 0 ? ActualWidth : double.IsNaN(Width) ? double.MaxValue : Width;
        return workspace is "equipment" or "inspection" && width <= 1400 ? 240 : 280;
    }

    private static string EquipmentLibraryTitle() => OpenVisionLab.OpenVisionLanguageService.T("Shell.ActivityBar.AddDevice");

    private DockPane DefaultDockPane(DockPane pane)
    {
        if (pane.Kind == DockPaneKind.Document) return pane;
        // 시안 v24 장비 배치: 목록 · [속성 | 장치 추가] 열은 왼쪽, 둘 다 기본으로 열림(탭은 [속성]이 앞).
        if (pane.Id is "equipment.inspector" or "equipment.library")
            return pane with { Side = DockSide.Left, Size = EquipmentPropsColumnWidth, IsVisible = true };
        var defaults = pane.Id.Split('.').Last() switch
        {
            "explorer" => (DockSide.Left, pane.Id == "results.explorer" ? 248d : CompactExplorerWidth(pane.Id.Split('.')[0]), pane.Id != "simulation.explorer"),
            "inspector" => (DockSide.Right, 350d, false),
            "library" => (DockSide.Right, 248d, true),
            "evidence" => (DockSide.Bottom, 258d, pane.Id == "experiment.evidence"),
            "steps" => (DockSide.Bottom, 180d, false),
            "devices" => (DockSide.Right, 360d, false),
            "condition-history" => (DockSide.Bottom, 310d, false),
            "properties" => (DockSide.Right, 350d, true),
            "conditions" => (DockSide.Bottom, 300d, false),
            "summary" => (DockSide.Right, 360d, false),
            _ => (pane.Side, pane.Size, pane.IsVisible)
        };
        return pane with { Side = defaults.Item1, Size = defaults.Item2, IsVisible = defaults.Item3 };
    }

    private void ToggleWorkspaceDockPane(string id)
    {
        if (_activeDockWorkspace is null) return;
        var resolved = id.Contains('.') ? id : _activeDockWorkspace + "." + id;
        if (!_activeDockPanes.Any(pane => pane.Id == resolved && pane.Kind == DockPaneKind.Tool)) return;
        if (_dockViewModel is not { } main) return;
        if (_activeDockWorkspace == "inspection") MarkInspectionLayoutCustomized();
        var change = main.Navigation.RequestDockPaneChange(_activeDockWorkspace, resolved, WorkspaceDockHost.IsPaneVisible(resolved));
        if (change == DockPaneChange.None) return;
        if (change == DockPaneChange.Activate)
        {
            WorkspaceDockHost.ActivatePane(resolved);
            return;
        }
        var visible = change == DockPaneChange.Show;
        WorkspaceDockHost.SetPaneVisible(resolved, visible);
        if (visible) WorkspaceDockHost.ActivatePane(resolved);
        RefreshDockPaneMenu();
    }

    internal void RefreshDockPaneMenu() => _dockViewModel?.Navigation.SetDockPaneMenuItems(
        _activeDockPanes.Where(pane => pane.Kind == DockPaneKind.Tool).Select(pane =>
            (pane.Id, pane.Title, _inspectionInline && pane.Id == "inspection.properties" || WorkspaceDockHost.IsPaneVisible(pane.Id), pane.Id.Split('.').Last() switch
            {
                "explorer" => "Ctrl+Alt+1", "inspector" => "Ctrl+Alt+2", "library" => "Ctrl+Alt+3", "evidence" => "Ctrl+Alt+4", _ => ""
            })));

    private void OnDockPaneVisibilityChanged(object? sender, DockPaneVisibilityChangedEventArgs e)
    {
        if (_changingDockWorkspace) return;
        _sequenceMinimap?.OnPaneShown(e.Id, e.IsVisible);
        MarkInspectionLayoutCustomized();
        _changingDockWorkspace = true;
        try
        {
            SynchronizeNavigationWithDockPanes();
            RefreshDockPaneMenu();
        }
        finally { _changingDockWorkspace = false; }
        // 코드가 바꾼 칸 표시는 위에서 걸러지므로 여기 오는 것은 사용자의 닫기(X) · 창 메뉴 조작이다.
        _dockViewModel?.Navigation.RememberPaneVisibility(_activeDockWorkspace, e.Id, e.IsVisible);
        // 도크 머리의 숨기기 · 창 메뉴로 다시 보이게 된 칸에도 크게 보이기 상태를 맞춘다.
        ApplyDockMaximize();
    }

    private void SynchronizeNavigationWithDockPanes()
    {
        if (_dockViewModel is not { } main || _activeDockWorkspace is not { } workspace) return;
        var navigation = main.Navigation;
        var hasExplorer = _activeDockPanes.Any(pane => pane.Id == workspace + ".explorer");
        navigation.SynchronizeDockPanes(workspace, WorkspaceDockHost.IsPaneVisible, hasExplorer, _stepAddHiddenWithColumn, _inspectionInline);
        // 편집 중인 배치가 닫기를 거부하면 속성 칸을 다시 연다.
        if (workspace is "equipment" or "sequence" && navigation.IsInspectorOpen && !WorkspaceDockHost.IsPaneVisible(workspace + ".inspector"))
            WorkspaceDockHost.SetPaneVisible(workspace + ".inspector", true);
        SynchronizeEvidenceDockSide();
    }

    private string? _simulationSceneLayout;
    private string? _simulationActivePane;
    private bool _simulationExplorerBeforeFullscreen;
    private readonly Dictionary<string, double> _foldedSimulationPaneSizes = new(StringComparer.Ordinal);

    private void ApplySimulationPaneVisibility(ShellNavigationViewModel navigation)
    {
        if (navigation.IsSceneFullscreen && _simulationSceneLayout is null)
        {
            _simulationSceneLayout = WorkspaceDockHost.SaveLayout();
            _simulationActivePane = WorkspaceDockHost.Manager.Layout.ActiveContent?.ContentId;
            _simulationExplorerBeforeFullscreen = WorkspaceDockHost.IsPaneVisible("simulation.explorer");
        }

        var sceneOnly = navigation.IsSceneFullscreen;
        var bottomVisible = !sceneOnly && !navigation.IsSimulationBottomFolded;
        SetSimulationPaneVisibility("simulation.devices", !sceneOnly && navigation.IsSimulationDevicesOpen);
        SetSimulationPaneVisibility("simulation.steps", bottomVisible && navigation.IsSimulationStepListOpen);
        SetSimulationPaneVisibility("simulation.evidence", bottomVisible && navigation.IsEvidenceExpanded);
        SetSimulationPaneVisibility("simulation.condition-history", bottomVisible && navigation.IsSimulationConditionHistoryOpen);
        if (sceneOnly) SetSimulationPaneVisibility("simulation.explorer", false);
        else if (_simulationSceneLayout is not null)
        {
            SetSimulationPaneVisibility("simulation.explorer", _simulationExplorerBeforeFullscreen);
            if (_simulationActivePane is { } id && WorkspaceDockHost.IsPaneVisible(id)) WorkspaceDockHost.ActivatePane(id);
            _simulationSceneLayout = null;
            _simulationActivePane = null;
        }
    }

    private void SetSimulationPaneVisibility(string id, bool visible)
    {
        if (WorkspaceDockHost.IsPaneVisible(id) == visible) return;
        if (!visible && EvidencePane(id) is { } pane && WorkspaceDockHost.GetPaneSide(id) is { } side)
        {
            var vertical = side is DockSide.Bottom or DockSide.Top;
            var content = _activeDockPanes.First(item => item.Id == id).Content as FrameworkElement;
            var size = vertical ? content?.ActualHeight : content?.ActualWidth;
            var dockLength = vertical ? pane.DockHeight : pane.Parent is LayoutAnchorablePaneGroup group ? group.DockWidth : pane.DockWidth;
            if (dockLength.IsAbsolute) size = dockLength.Value;
            if (size is > 0) _foldedSimulationPaneSizes[id] = size.Value;
        }
        WorkspaceDockHost.SetPaneVisible(id, visible);
        if (visible && _foldedSimulationPaneSizes.Remove(id, out var remembered)) WorkspaceDockHost.SetPaneSize(id, remembered);
    }

    private void OnDockLayoutPlacementChanged(object? sender, EventArgs e)
    {
        if (_changingDockWorkspace) return;
        if (_activeDockWorkspace == "inspection" && _inspectionExpectedLayout is not null
            && InspectionLayoutSignature(WorkspaceDockHost.SaveLayout()) != _inspectionExpectedLayout) MarkInspectionLayoutCustomized();
        _changingDockWorkspace = true;
        try { SynchronizeEvidenceDockSide(); }
        finally { _changingDockWorkspace = false; }
    }

    private void SynchronizeEvidenceDockSide()
    {
        if (_dockViewModel is { } main && _activeDockWorkspace is { } workspace &&
            WorkspaceDockHost.GetPaneSide(workspace + ".evidence") is { } side)
            main.Navigation.PlaceEvidenceDockCommand.Execute(side == DockSide.Right ? "right" : "bottom");
    }

    private string? _inspectionDefaultSignatureKey;
    private string? _inspectionDefaultSignature;

    /// <summary>
    /// 3. 비전 설정 기본 배치의 서명. 기본 칸 구성(위치 · 크기 · 열림 · 묶음 · 열)이 지난번과 같으면 만든 값을 다시 쓴다.
    /// 서명을 얻으려면 임시 도킹 호스트를 만들어야 해서 진입마다 5~30 ms가 들었다(2026-12-05 측정).
    /// </summary>
    private string DefaultInspectionLayoutSignature(IEnumerable<DockPane> panes)
    {
        var defaults = panes.Select(DefaultDockPane).ToArray();
        var key = string.Join("|", defaults.Select(p => FormattableString.Invariant($"{p.Id}:{p.Kind}:{p.Side}:{p.Size}:{p.IsVisible}:{p.Group}:{p.CanClose}:{p.Column}:{p.Weight}")));
        if (key == _inspectionDefaultSignatureKey && _inspectionDefaultSignature is not null) return _inspectionDefaultSignature;
        using var host = new DockWorkspaceHost();
        host.SetWorkspace("inspection", defaults.Select(p => p with { Content = new object() }));
        _inspectionDefaultSignature = InspectionLayoutSignature(host.SaveLayout());
        _inspectionDefaultSignatureKey = key;
        return _inspectionDefaultSignature;
    }

    private static string InspectionLayoutSignature(string layout)
    {
        var xml = XDocument.Parse(layout);
        foreach (var sides in xml.Descendants("HostPaneSides"))
            sides.ReplaceNodes(sides.Elements().OrderBy(e => (string?)e.Attribute("Id"), StringComparer.Ordinal).ToArray());
        var ignored = new HashSet<string>(StringComparer.Ordinal) { "ActualWidth", "ActualHeight", "LastActivationTimeStamp", "IsLastFocusedDocument", "IsActive", "IsSelected", "SelectedContentIndex", "Title", "Id", "PreviousContainerId", "PreviousContainerIndex", "StudioInspectionCustomized" };
        foreach (var element in xml.Root!.DescendantsAndSelf())
        {
            var name = (string?)element.Attribute("Name");
            if (element.Name.LocalName == "LayoutAnchorablePane" && element.Parent?.Elements().Count() == 1)
            {
                if (name?.StartsWith("host:Left:", StringComparison.Ordinal) == true || name?.StartsWith("host:Right:", StringComparison.Ordinal) == true) element.Attribute("DockHeight")?.Remove();
                if (name?.StartsWith("host:Top:", StringComparison.Ordinal) == true || name?.StartsWith("host:Bottom:", StringComparison.Ordinal) == true) element.Attribute("DockWidth")?.Remove();
            }
            foreach (var attribute in element.Attributes().Where(a => ignored.Contains(a.Name.LocalName)).ToArray()) attribute.Remove();
            var attributes = element.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToArray();
            element.RemoveAttributes(); foreach (var attribute in attributes) element.Add(attribute);
        }
        return xml.ToString(SaveOptions.DisableFormatting);
    }

    private void MarkInspectionLayoutCustomized()
    {
        if (_changingDockWorkspace || _activeDockWorkspace != "inspection") return;
        _inspectionCustomized = true;
        SetInspectionSettingsInline(false);
        _inspectionExpectedLayout = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
    }

    private void OnInspectionSettingsFloat(object? sender, EventArgs args)
    {
        RestoreInspectionDockHeight();
        MarkInspectionLayoutCustomized();
        _inspectionResponsiveTool?.Float();
    }

    private void OnInspectionSettingsWidthChanged(object? sender, EventArgs args) => QueueInspectionSettingsHeight();

    private void QueueInspectionSettingsHeight()
    {
        if (_activeDockWorkspace != "inspection" || _inspectionHeightUpdate is { Status: DispatcherOperationStatus.Pending }) return;
        _inspectionHeightUpdate = Dispatcher.InvokeAsync(UpdateInspectionSettingsHeight, DispatcherPriority.Loaded);
    }

    private void UpdateInspectionSettingsHeight()
    {
        if (_activeDockWorkspace != "inspection" || _inspectionResponsiveView is not { } view) return;
        view.UpdateInlineInspectionSettingsHeight();
        if (_dockViewModel?.Navigation.IsInspectionSettingsSectionExpanded != false || _inspectionInline
            || _inspectionResponsiveTool is not { IsVisible: true, IsFloating: false, Parent: LayoutAnchorablePane pane }
            || pane.Parent is not LayoutAnchorablePaneGroup { Orientation: Orientation.Vertical } group
            || !group.Descendents().OfType<LayoutAnchorable>().Any(item => item.ContentId == "inspection.camera" && item.IsVisible))
        {
            RestoreInspectionDockHeight();
            return;
        }

        double height = Math.Ceiling(view.MeasureCollapsedInspectionSettings());
        if (height <= 0) return;
        if (_inspectionExpandedDockHeight is { Pane: var previous } && previous != pane) RestoreInspectionDockHeight();
        _inspectionExpandedDockHeight ??= (pane, pane.DockHeight);
        SetInspectionDockHeight(pane, new GridLength(Math.Max(height, pane.DockMinHeight)));
    }

    private void RestoreInspectionDockHeight()
    {
        if (_inspectionExpandedDockHeight is not { } previous) return;
        _inspectionExpandedDockHeight = null;
        SetInspectionDockHeight(previous.Pane, previous.Height);
    }

    private void SetInspectionDockHeight(LayoutAnchorablePane pane, GridLength height)
    {
        if (pane.DockHeight == height) return;
        bool changing = _changingDockWorkspace;
        _changingDockWorkspace = true;
        try
        {
            pane.DockHeight = height;
            WorkspaceDockHost.Manager.UpdateLayout();
            _inspectionExpectedLayout = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
        }
        finally { _changingDockWorkspace = changing; }
    }

    private void UpdateInspectionResponsiveLayout()
    {
        if (_changingDockWorkspace || _activeDockWorkspace != "inspection") return;
        if (!_inspectionCustomized && InspectionLayoutSignature(WorkspaceDockHost.SaveLayout()) != _inspectionExpectedLayout)
            MarkInspectionLayoutCustomized();
        SetInspectionSettingsInline(!_inspectionCustomized && ActualWidth <= 1400 &&
            (_inspectionInline || WorkspaceDockHost.IsPaneVisible("inspection.properties")));
        QueueInspectionSettingsHeight();
    }

    private void SetInspectionSettingsInline(bool inline)
    {
        if (_inspectionInline == inline || _inspectionResponsiveView is null || _inspectionResponsiveTool is not { } tool) return;
        bool changing = _changingDockWorkspace; _changingDockWorkspace = true;
        var focus = Keyboard.FocusedElement;
        try
        {
            if (inline)
            {
                RestoreInspectionDockHeight();
                var content = tool.Content; tool.Content = null; tool.Hide();
                WorkspaceDockHost.Manager.UpdateLayout();
                _inspectionResponsiveView.SetResponsiveSettingsContent(content);
                _inspectionResponsiveView.UpdateLayout();
            }
            else
            {
                _inspectionResponsiveView.SetResponsiveSettingsContent(null);
                _inspectionResponsiveView.UpdateLayout();
                // 도킹 호스트가 칸에 넣는 내용(뷰를 품은 자리)을 되돌린다. 뷰 자체를 넣으면 자리에 붙어 있는 뷰를 두 곳에 넣게 된다.
                tool.Content = WorkspaceDockHost.GetPaneContent("inspection.properties") ?? _activeDockPanes.First(p => p.Id == "inspection.properties").Content;
                tool.Show();
            }
            _inspectionInline = inline;
            _inspectionExpectedLayout = InspectionLayoutSignature(WorkspaceDockHost.SaveLayout());
            RefreshDockPaneMenu();
            if (focus is UIElement element && element.IsVisible) Keyboard.Focus(element);
        }
        finally { _changingDockWorkspace = changing; }
    }

    private void OnDockThemeChanged(object? sender, EventArgs e) => WorkspaceDockHost.SetTheme(OvlTheme.Applied == OvlThemeMode.Dark);

    private static string DockWorkspaceTitle(string workspace) => OpenVisionLab.OpenVisionLanguageService.T(workspace switch
    {
        "sequence" => "Shell.Sequence", "simulation" => "Shell.Simulation", "inspection" => "Workspace.Execution",
        "experiment" => "Experiment.Workspace", "results" => "Workspace.Results", _ => "Workspace.Equipment"
    });

    // 시안 v24: 2. 시퀀스 편집의 문서 칸은 흐름도다(스텝 표는 옆 문서 탭). 탭 이름이 단계 이름과 같으면 무엇을 끄는지 알 수 없다.
    private static string SequenceFlowTitle() => OpenVisionLab.OpenVisionLanguageService.T("Seq.Pane.Flow");

    // 시뮬레이션 왼쪽 탐색기는 LeftToolRegionView의 "유닛 관찰" 목록을 보인다. 오른쪽 "시뮬레이션"(장치 활동) 창과 이름이 겹치지 않게 그 제목을 쓴다.
    private static string SimulationExplorerTitle() => OpenVisionLab.OpenVisionLanguageService.T("SimObservation.ObserveUnit");

    private void OnDockLanguageChanged(object? sender, EventArgs e)
    {
        UpdateDockChromeLabels();
        _activeDockPanes = _activeDockPanes.Select(pane => pane with { Title = pane.Id.Split('.').Last() switch
        {
            "explorer" when pane.Id == "simulation.explorer" => SimulationExplorerTitle(),
            "document" when pane.Id == "sequence.document" => SequenceFlowTitle(),
            "document" or "explorer" => DockWorkspaceTitle(pane.Id.Split('.')[0]),
            "inspector" => OpenVisionLab.OpenVisionLanguageService.T("Shell.Properties"),
            "library" => EquipmentLibraryTitle(),
            "evidence" => OpenVisionLab.OpenVisionLanguageService.T("Diagnostics.Title"),
            _ => StudioWorkspaceDockPanes.GetTitle(pane.Id) ?? pane.Title
        }}).ToArray();
        foreach (var item in WorkspaceDockHost.Manager.Layout.Descendents().OfType<AvalonDock.Layout.LayoutContent>())
            if (_activeDockPanes.FirstOrDefault(pane => pane.Id == item.ContentId) is { } pane) item.Title = pane.Title;
        RefreshDockPaneMenu();
    }

    private void UpdateDockChromeLabels() => WorkspaceDockHost.SetChromeLabels(
        OpenVisionLab.OpenVisionLanguageService.T("Docking.Hide"), OpenVisionLab.OpenVisionLanguageService.T("Docking.AutoHide"), OpenVisionLab.OpenVisionLanguageService.T("Docking.Close"));

    private void ApplyNavigationDockChange(string? propertyName)
    {
        if (_changingDockWorkspace || _dockViewModel is not { } main) return;
        // 단계와 실행 탭을 차례로 바꾸는 이동(예: 1. 장비 배치 → 2. 시퀀스 편집은 시뮬레이션 단계를 거친다)은 중간 작업 영역의 배치를
        // 만들었다 버리지 않도록, 이동이 끝난 뒤 오는 DockWorkspace 알림에서 한 번만 전환한다.
        if (propertyName is nameof(ShellNavigationViewModel.SelectedWorkspaceIndex) or nameof(ShellNavigationViewModel.SelectedDocumentTabIndex)
                or nameof(ShellNavigationViewModel.SelectedExecutionTabIndex) or nameof(ShellNavigationViewModel.DockWorkspace)
            && !main.Navigation.IsDockWorkspaceChanging)
            SwitchDockWorkspace();
        if (_activeDockWorkspace != main.Navigation.DockWorkspace) return;
        var navigation = main.Navigation;
        if (_activeDockWorkspace == "inspection" && propertyName == nameof(ShellNavigationViewModel.IsInspectionSettingsSectionExpanded))
        {
            QueueInspectionSettingsHeight();
            return;
        }
        var id = _activeDockWorkspace;
        if (id == "inspection" && propertyName == nameof(ShellNavigationViewModel.IsInspectionSettingsPanelOpen) && _inspectionInline)
        {
            if (navigation.IsInspectionSettingsVisible) return;
            MarkInspectionLayoutCustomized();
        }
        _changingDockWorkspace = true;
        try
        {
            if (propertyName == nameof(ShellNavigationViewModel.IsLeftPanelOpen) && id != "simulation") WorkspaceDockHost.SetPaneVisible(id + ".explorer", navigation.IsLeftPanelOpen);
            if (propertyName == nameof(ShellNavigationViewModel.IsResultsListExpanded)) WorkspaceDockHost.SetPaneVisible("results.explorer", navigation.IsResultsListExpanded);
            if (propertyName == nameof(ShellNavigationViewModel.IsInspectorOpen)) WorkspaceDockHost.SetPaneVisible(id + ".inspector", navigation.IsInspectorOpen);
            if (propertyName == nameof(ShellNavigationViewModel.IsEquipmentPaletteOpen)) WorkspaceDockHost.SetPaneVisible("equipment.library", navigation.IsEquipmentPaletteOpen);
            if (propertyName == nameof(ShellNavigationViewModel.IsEvidenceExpanded) && id != "simulation")
                WorkspaceDockHost.SetPaneVisible(id + ".evidence", navigation.IsEvidenceExpanded);
            if (propertyName == nameof(ShellNavigationViewModel.IsDockRight))
            {
                WorkspaceDockHost.MovePane(id + ".evidence", navigation.IsDockRight ? DockSide.Right : DockSide.Bottom);
                // 시안 r47DockPosition: 접힌 채 옮기면 접힌 머리 줄만 옮겨지고, 다음에 펼칠 때 그 자리에 열린다. MovePane은 숨은 칸을 보이게 하므로 다시 숨긴다.
                if (!navigation.IsEvidenceExpanded) WorkspaceDockHost.SetPaneVisible(id + ".evidence", false);
            }
            if (propertyName == nameof(ShellNavigationViewModel.IsInspectionSettingsPanelOpen)) WorkspaceDockHost.SetPaneVisible("inspection.properties", navigation.IsInspectionSettingsVisible);
            // 단계 목록은 도크로 옮길 때 높이 바인딩이 빠진다. [적용]한 높이를 도크 칸에 직접 넣는다.
            if (propertyName == nameof(ShellNavigationViewModel.SimulationStepListHeight) && id == "simulation")
                WorkspaceDockHost.SetPaneSize("simulation.steps", navigation.SimulationStepListHeight);
            // [단계 목록] · 장치 칸은 따로 열고 닫는다(사용자 결정 2026-12-05).
            if (id == "simulation" && propertyName is nameof(ShellNavigationViewModel.IsSimulationStepListOpen)
                or nameof(ShellNavigationViewModel.IsSimulationDevicesOpen) or nameof(ShellNavigationViewModel.IsEvidenceExpanded)
                or nameof(ShellNavigationViewModel.IsSimulationBottomFolded) or nameof(ShellNavigationViewModel.IsSceneFullscreen)
                or nameof(ShellNavigationViewModel.IsSimulationConditionHistoryOpen))
                ApplySimulationPaneVisibility(navigation);
            if (id == "simulation" && propertyName == nameof(ShellNavigationViewModel.IsSimulationConditionHistoryOpen)
                && WorkspaceDockHost.IsPaneVisible("simulation.condition-history"))
                WorkspaceDockHost.ActivatePane("simulation.condition-history");
            RefreshDockPaneMenu();
        }
        finally { _changingDockWorkspace = false; }
        if (propertyName is nameof(ShellNavigationViewModel.IsDockMaximized) or nameof(ShellNavigationViewModel.IsEvidenceExpanded) or nameof(ShellNavigationViewModel.IsDockRight))
            ApplyDockMaximize(userToggled: propertyName == nameof(ShellNavigationViewModel.IsDockMaximized));
    }

    // 시안: 토스트에 마우스를 올리거나 포커스가 있는 동안 자동 숨김을 멈추고, 벗어나면 처음부터 다시 잰다.
    private void ShellToast_PauseTimer(object sender, MouseEventArgs e) => (DataContext as MainViewModel)?.PauseToast();

    private void ShellToast_ResumeTimer(object sender, MouseEventArgs e)
    {
        if (!ShellToast.IsKeyboardFocusWithin) (DataContext as MainViewModel)?.ResumeToast();
    }

    // 시안 73: 선택 이동 대화상자는 셸 안 겹침(ZIndex 115)이라 모달 창이 아니다. 대화상자 카드는 흐리지 않도록 겹침 층(ZIndex 100 이상) 아래 내용만 흐린다. 값은 SyncModalBackdrop과 같은 2.6 DIP.
    private void AttachBulkMoveBlur(MainViewModel? oldVm, MainViewModel? newVm)
    {
        if (oldVm is not null) oldVm.PropertyChanged -= OnBulkMoveOpenChanged;
        if (newVm is not null) newVm.PropertyChanged += OnBulkMoveOpenChanged;
    }

    private void OnBulkMoveOpenChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsBulkMoveEditorOpen) || sender is not MainViewModel vm) return;
        var effect = vm.IsBulkMoveEditorOpen ? new System.Windows.Media.Effects.BlurEffect { Radius = 2.6, KernelType = System.Windows.Media.Effects.KernelType.Gaussian, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance } : null;
        foreach (UIElement child in ShellRoot.Children)
            if (Panel.GetZIndex(child) < 100) child.Effect = effect;
    }

    private void ShellToast_FocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) (DataContext as MainViewModel)?.PauseToast();
        else if (!ShellToast.IsMouseOver) (DataContext as MainViewModel)?.ResumeToast();
    }

    private static void OnEquipmentInspectorOpenChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var window = (ShellWindow)sender;
        if (window._workspaceWidthsInitialized) window.UpdateAdaptiveLayout(window.ActualWidth);
    }

    public static bool GetIsCompactLayout(DependencyObject element) =>
        (bool)element.GetValue(IsCompactLayoutProperty);

    public static void SetIsCompactLayout(DependencyObject element, bool value) =>
        element.SetValue(IsCompactLayoutProperty, value);

    public static bool GetIsNarrowLayout(DependencyObject element) =>
        (bool)element.GetValue(IsNarrowLayoutProperty);

    public static void SetIsNarrowLayout(DependencyObject element, bool value) =>
        element.SetValue(IsNarrowLayoutProperty, value);

    public static bool GetIsEquipmentInspectorOpen(DependencyObject element) =>
        (bool)element.GetValue(IsEquipmentInspectorOpenProperty);

    public static void SetIsEquipmentInspectorOpen(DependencyObject element, bool value) =>
        element.SetValue(IsEquipmentInspectorOpenProperty, value);

    private void OnWorkspaceVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (WorkspaceRowsGrid.IsVisible && IsActive && Keyboard.FocusedElement is not UIElement { IsVisible: true })
                    Focus();
            }));
        }
    }

    private void RefreshMonitorWorkArea(DpiScale? dpi = null, bool force = false)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var area = WindowWorkArea.MonitorPixels(handle);
        var currentDpi = dpi ?? VisualTreeHelper.GetDpi(this);
        if (!force && area == _monitorWorkArea && currentDpi.Equals(_monitorDpi)) return;
        _monitorWorkArea = area;
        _monitorDpi = currentDpi;
        FitToMonitorWorkArea(area, currentDpi);
    }

    internal void FitToMonitorWorkArea(Rect pixelBounds, DpiScale dpi)
    {
        var available = WindowWorkArea.LogicalSize(pixelBounds, dpi);
        var limitWidth = available.Width < _nominalMinimumSize.Width;
        var limitHeight = available.Height < _nominalMinimumSize.Height;
        SetCurrentValue(MaxWidthProperty, limitWidth ? available.Width : _nominalMaximumSize.Width);
        SetCurrentValue(MaxHeightProperty, limitHeight ? available.Height : _nominalMaximumSize.Height);
        SetCurrentValue(MinWidthProperty, Math.Min(_nominalMinimumSize.Width, available.Width));
        SetCurrentValue(MinHeightProperty, Math.Min(_nominalMinimumSize.Height, available.Height));

        if ((!limitWidth && !limitHeight) || !IsLoaded || WindowState != WindowState.Normal) return;
        var origin = PointToScreen(new Point());
        var size = new Size(ActualWidth * dpi.DpiScaleX, ActualHeight * dpi.DpiScaleY);
        var position = WindowWorkArea.ClampOrigin(origin, size, pixelBounds);
        if (limitWidth && double.IsFinite(Left) && Math.Abs(position.X - origin.X) > .5)
            SetCurrentValue(LeftProperty, Left + (position.X - origin.X) / dpi.DpiScaleX);
        if (limitHeight && double.IsFinite(Top) && Math.Abs(position.Y - origin.Y) > .5)
            SetCurrentValue(TopProperty, Top + (position.Y - origin.Y) / dpi.DpiScaleY);
    }

    private void UpdateAdaptiveLayout(double width)
    {
        var compact = width <= 1400;
        var narrow = width <= 1000;
        if (_dockingInitialized)
        {
            CommonWorkspaceToolbar.Height = width >= 1600 ? 40 : double.NaN;
            CommonWorkspaceToolbar.RowDefinitions[0].Height = width >= 1600 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            Grid.SetColumnSpan(WorkspaceTabsRegion, 2);
            SetIsCompactLayout(this, compact);
            SetIsNarrowLayout(this, narrow);
            UpdateInspectionResponsiveLayout();
            ApplyNarrowEquipmentFolding();
            return;
        }
        var equipmentWorkspace = GetIsEquipmentWorkspace(this);
        var sequenceWorkspace = GetIsSequenceWorkspace(this);
        var resultsWorkspace = GetIsResultsWorkspace(this);
        var alignedWorkspace = equipmentWorkspace || sequenceWorkspace || GetIsInspectionWorkspace(this) || resultsWorkspace;
        var singleWorkspaceBar = width >= 1600;
        var docked = GetIsEquipmentInspectorOpen(this);
        // 장비 배치에서 인스펙터가 닫히면 4번 열은 장치 라이브러리 팔레트(248, 접으면 30 띠)가 쓴다.
        var paletteShown = equipmentWorkspace && !docked;
        var paletteWidth = GetPaletteColumnWidth(GetIsEquipmentPaletteOpen(this));
        // 하단 패널(분리자 포함)은 라이브러리 왼쪽 가장자리에서 끝나고, 라이브러리는 그 아래 칸까지 이어진다.
        var bottomInset = new Thickness(0, 0, GetBottomPanelRightInset(paletteShown, GetIsEquipmentPaletteOpen(this)), 0);
        BottomEventJournalView.Margin = bottomInset;
        BottomWorkspaceSplitter.Margin = bottomInset;
        EquipmentLibraryPaletteView.Width = paletteWidth;
        // 시안 '공정 라인' 줄(34)은 가운데 열과 라이브러리 열 위에 걸치고, 라이브러리는 그 줄 아래에서 시작한다(1단계 장비 화면 한정: paletteShown은 장비 작업공간에서만 참).
        const double pipelineBarHeight = 34;
        SceneDocumentView.EquipmentUnitPipelineBar.Margin = new Thickness(0, 0, paletteShown ? -paletteWidth : 0, 0);
        EquipmentLibraryPaletteView.Margin = new Thickness(0, paletteShown ? pipelineBarHeight : 0, 0, 0);
        var splitterWidth = equipmentWorkspace || sequenceWorkspace ? 5 : 4;
        var navigation = (DataContext as MainViewModel)?.Navigation;
        var customizableNavigation = equipmentWorkspace || sequenceWorkspace || resultsWorkspace || GetIsInspectionWorkspace(this);
        var swapped = navigation?.AreWorkspaceSidePanesSwapped == true ||
            (resultsWorkspace || GetIsInspectionWorkspace(this)) && navigation?.IsWorkspaceToolPaneAlternate == true;
        WorkspaceColumnsGrid.FlowDirection = swapped ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        EquipmentLibraryPaletteView.HorizontalAlignment = swapped ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        if (swapped && paletteShown)
            SceneDocumentView.EquipmentUnitPipelineBar.Margin = new Thickness(-paletteWidth, 0, 0, 0);
        var leftWidthOwner = (navigation?.SelectedWorkspaceIndex ?? -1, navigation?.SelectedExecutionTabIndex ?? 0);
        if (_workspaceWidthsInitialized && LeftWorkspaceColumn.Width.Value != _lastLeftWorkspaceWidth)
            _preferredLeftWidths[_lastLeftWidthOwner] = LeftWorkspaceColumn.Width.Value;

        if (!_workspaceWidthsInitialized || leftWidthOwner != _lastLeftWidthOwner || compact != GetIsCompactLayout(this) || narrow != _isNarrowLayout || equipmentWorkspace != _wasEquipmentWorkspace || sequenceWorkspace != _wasSequenceWorkspace || alignedWorkspace != _wasAlignedWorkspace || resultsWorkspace != _wasResultsWorkspace)
        {
            // R40 results #left is 248 px (220 px under 1500 px). Equipment follows the mockup #dkZone-left: 280 px (240 px under 1400 px). Capture (inspection) uses the same 280/240 (view-28 line 38: left 320 / 1.15).
            var defaultLeftWidth = sequenceWorkspace ? compact ? 238 : 320 / SianZoom
                : narrow ? 185
                : resultsWorkspace ? compact ? 220 : 248
                : equipmentWorkspace || GetIsInspectionWorkspace(this) ? compact ? 240 : 280
                : alignedWorkspace ? compact ? 210 : 230
                : compact ? 215 : 240;
            LeftWorkspaceColumn.Width = new GridLength(customizableNavigation ? navigation?.WorkspaceLeftWidth ?? defaultLeftWidth
                : _preferredLeftWidths.GetValueOrDefault(leftWidthOwner, defaultLeftWidth));
            _workspaceWidthsInitialized = true;
            _isNarrowLayout = narrow;
        }
        _lastLeftWidthOwner = leftWidthOwner;
        _lastLeftWorkspaceWidth = LeftWorkspaceColumn.Width.Value;

        // R40 ui.rightW: 350 px, or 360 px when the window is narrower than 1500 px.
        var inspectorDefaultWidth = compact ? 360d : 350d;
        // Outside equipment only the process workspace docks this column; R40 renderRight keeps it at Math.max(410, rightW).
        const double processInspectorDefaultWidth = 410;
        if (!RightWorkspaceSplitter.IsDragging && !paletteShown && (equipmentWorkspace || sequenceWorkspace))
            RightWorkspaceColumn.Width = new GridLength(navigation?.WorkspaceInspectorWidth ??
                (equipmentWorkspace ? inspectorDefaultWidth : processInspectorDefaultWidth));
        _wasEquipmentWorkspace = equipmentWorkspace;
        _wasSequenceWorkspace = sequenceWorkspace;
        _wasAlignedWorkspace = alignedWorkspace;
        _wasResultsWorkspace = resultsWorkspace;

        CommonWorkspaceToolbar.Height = singleWorkspaceBar ? 40 : double.NaN; // ShellRoot LayoutTransform이 이미 배율을 곱함, 시안 46 = 40 × 1.15
        CommonWorkspaceToolbar.RowDefinitions[0].Height = singleWorkspaceBar ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetColumnSpan(WorkspaceTabsRegion, 2);

        SetIsCompactLayout(this, compact);
        SetIsNarrowLayout(this, narrow);

        // Use the shell's available width. Measuring the grid itself feeds any overflow back into the next layout.
        var availableWidth = width / ShellScale.GetScale(width, ActualHeight);
        const double leftMinWidth = 185;
        const double inspectorMinWidth = 300;
        const double equipmentLeftGap = 4.35;
        var leftGap = sequenceWorkspace && compact ? 5 : equipmentWorkspace || sequenceWorkspace ? equipmentLeftGap : alignedWorkspace ? 0 : splitterWidth;
        var rightGap = docked ? splitterWidth : 0;
        var minimumRight = paletteShown ? paletteWidth : docked ? inspectorMinWidth : 0;
        // R40 hides #left in the process, simulation and experiment workspaces; their targets are chosen in each
        // view's heading, and the simulation units are listed in the observation panel on the right.
        var sideSpace = availableWidth - CenterWorkspaceColumn.MinWidth - rightGap;
        var hideNavigation = sideSpace < leftMinWidth + leftGap + minimumRight ||
            GetIsSimulationOverviewWorkspace(this) || GetIsExperimentWorkspace(this)
            || resultsWorkspace && !GetIsResultsListExpanded(this)
            || !GetIsLeftPanelOpen(this); // Width는 그대로 두고 Min/MaxWidth만 0으로 눌러서, 다시 열면 끌어 둔 폭이 돌아온다.
        var inspectorMaxWidth = Math.Clamp(sideSpace - (hideNavigation ? 0 : leftMinWidth + leftGap), inspectorMinWidth, 520);
        var rightWidth = paletteShown ? paletteWidth : docked ? Math.Clamp(RightWorkspaceColumn.Width.Value, inspectorMinWidth, inspectorMaxWidth) : 0;
        var navigationSpace = sideSpace - rightWidth - leftGap;
        RightWorkspaceColumn.MinWidth = minimumRight;
        RightWorkspaceColumn.MaxWidth = paletteShown ? paletteWidth : docked ? inspectorMaxWidth : 0;
        if (paletteShown) RightWorkspaceColumn.Width = new GridLength(paletteWidth);
        RightWorkspaceSplitterColumn.Width = new GridLength(rightGap);
        RightWorkspaceSplitter.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        LeftWorkspaceColumn.MinWidth = hideNavigation ? 0 : leftMinWidth;
        LeftWorkspaceColumn.MaxWidth = hideNavigation ? 0 : Math.Clamp(navigationSpace, leftMinWidth, 420);
        // 시안 1·2단계: 왼쪽 패널과 가운데 열 사이 4.35 DIP(= 5 px) 간격(#dkResize-left 5 px, 시안 20번 center x=327). 분리자는 보이지 않는다.
        LeftWorkspaceSplitterColumn.Width = new GridLength(hideNavigation ? 0 : leftGap);
        if (!hideNavigation && (resultsWorkspace || GetIsInspectionWorkspace(this)) && navigation?.WorkspaceLeftWidth is not null)
            LeftWorkspaceSplitterColumn.Width = new GridLength(5);
        LeftWorkspaceSplitter.Visibility = hideNavigation || LeftWorkspaceSplitterColumn.Width.Value == 0 ? Visibility.Collapsed : Visibility.Visible;
        LeftToolRegionView.Visibility = hideNavigation ? Visibility.Collapsed : Visibility.Visible;
        // 시안 1단계: 하단 패널은 왼쪽 패널 오른쪽부터 시작하고, 왼쪽 패널은 하단 패널 행까지 내려온다.
        var leftInset = (equipmentWorkspace || sequenceWorkspace) && !hideNavigation ? Math.Clamp(LeftWorkspaceColumn.Width.Value, LeftWorkspaceColumn.MinWidth, LeftWorkspaceColumn.MaxWidth) + leftGap : 0d;
        _equipmentLeftInset = leftInset;
        // 4단계는 가운데 영역 안의 검증 탐색기가 폭 280(ExperimentWorkspaceView 첫 열)이라 도크는 그 오른쪽 + 간격부터 시작한다.
        _experimentLeftInset = GetIsExperimentWorkspace(this) && navigation is { IsLeftPanelOpen: true, IsSceneFullscreen: false }
            ? (navigation.WorkspaceLeftWidth ?? ExperimentExplorerWidth) + equipmentLeftGap : 0d;
        if (_experimentLeftInset > 0) leftInset = _experimentLeftInset;
        var mirrorBottom = swapped || _experimentLeftInset > 0 && navigation?.IsWorkspaceToolPaneAlternate == true;
        var bottomMargin = mirrorBottom ? new Thickness(bottomInset.Right, 0, leftInset, 0) : new Thickness(leftInset, 0, bottomInset.Right, 0);
        BottomEventJournalView.Margin = bottomMargin;
        BottomWorkspaceSplitter.Margin = bottomMargin;
        SequenceBottomResizeThumb.Margin = bottomMargin;
        UpdateSequenceDockHeight();
        UpdateEquipmentDockHeight();
        var dockReserved = ApplyDockPlacement(bottomMargin);
        // 공정 라인 줄은 우측 도크 위까지 덮는다(시안 #r43ScopeBar margin-right −(w+5)).
        if (dockReserved > 0) SceneDocumentView.EquipmentUnitPipelineBar.Margin = new Thickness(swapped && paletteShown ? -paletteWidth : 0, 0, -dockReserved, 0);
        SyncLeftToolRegionExtent();
    }

    // 하단 패널 행(분리자 포함) 높이만큼 왼쪽 패널 아래쪽을 늘려 시안처럼 도크 행까지 내려오게 한다. 장비 1단계가 아니면 0.
    private bool SidePanesSwapped => WorkspaceColumnsGrid.FlowDirection == FlowDirection.RightToLeft;

    private double DockRightInset() => SidePanesSwapped
        ? LeftWorkspaceColumn.ActualWidth + LeftWorkspaceSplitterColumn.ActualWidth
        : RightWorkspaceColumn.ActualWidth + RightWorkspaceSplitterColumn.ActualWidth;

    private Thickness SceneDockReservation(double width) => SidePanesSwapped
        ? new Thickness(width, 0, 0, 0)
        : new Thickness(0, 0, width, 0);

    private const string EvidenceDockDragFormat = "OpenVisionLab.EvidenceDock";

    private void AttachEvidenceDockDrag(UIElement handle, bool requireAlt)
    {
        handle.QueryContinueDrag += EvidenceDock_QueryContinueDrag;
        Point? pressed = null;
        handle.PreviewMouseLeftButtonDown += (_, e) =>
            pressed = !requireAlt || Keyboard.Modifiers == ModifierKeys.Alt ? e.GetPosition(this) : null;
        handle.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        handle.PreviewMouseMove += (_, e) =>
        {
            if (pressed is not Point origin || e.LeftButton != MouseButtonState.Pressed) return;
            if (TryBeginEvidenceDockDrag(handle, e, origin)) pressed = null;
        };
    }

    private bool TryBeginEvidenceDockDrag(UIElement handle, MouseEventArgs e, Point origin)
    {
        if ((DataContext as MainViewModel)?.Navigation is not { } navigation ||
            !navigation.PlaceEvidenceDockCommand.CanExecute(null)) return false;

        var point = e.GetPosition(this);
        if (Math.Abs(point.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return false;

        e.Handled = true;
        Mouse.Capture(null);
        var rightInset = DockRightInset();
        EvidenceDockRightTarget.Margin = new Thickness(16, 16, 16 + rightInset, 16);
        EvidenceDockTargets.Visibility = Visibility.Visible;
        try
        {
            DragDrop.DoDragDrop(handle, new DataObject(EvidenceDockDragFormat, true), DragDropEffects.Move);
        }
        finally
        {
            EvidenceDockTargets.Visibility = Visibility.Collapsed;
        }
        return true;
    }

    private static void EvidenceDock_QueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (!e.EscapePressed) return;
        e.Action = DragAction.Cancel;
        e.Handled = true;
    }

    private void EvidenceDockTarget_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(EvidenceDockDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void EvidenceDockTarget_Drop(object sender, DragEventArgs e)
    {
        EvidenceDockTarget_DragOver(sender, e);
        if (e.Effects != DragDropEffects.Move || (DataContext as MainViewModel)?.Navigation is not { } navigation) return;
        var position = ReferenceEquals(sender, EvidenceDockRightTarget) ? "right" : "bottom";
        if (navigation.PlaceEvidenceDockCommand.CanExecute(position)) navigation.PlaceEvidenceDockCommand.Execute(position);
    }

    private void LeftWorkspaceSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!e.Canceled && (DataContext as MainViewModel)?.Navigation is { } navigation)
            navigation.WorkspaceLeftWidth = LeftWorkspaceColumn.ActualWidth;
    }

    private void LeftWorkspaceSplitter_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((DataContext as MainViewModel)?.Navigation is not { } navigation ||
            e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        navigation.WorkspaceLeftWidth = Math.Clamp(e.Key switch
        {
            Key.Left => LeftWorkspaceColumn.ActualWidth + (SidePanesSwapped ? 16 : -16),
            Key.Right => LeftWorkspaceColumn.ActualWidth + (SidePanesSwapped ? -16 : 16),
            Key.Home => LeftWorkspaceColumn.MinWidth,
            _ => LeftWorkspaceColumn.MaxWidth,
        }, LeftWorkspaceColumn.MinWidth, LeftWorkspaceColumn.MaxWidth);
        e.Handled = true;
    }

    private void RightWorkspaceSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!e.Canceled && (DataContext as MainViewModel)?.Navigation is { CanMoveEvidenceDock: true } navigation)
            navigation.WorkspaceInspectorWidth = RightWorkspaceColumn.Width.Value;
    }

    private void RightWorkspaceSplitter_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((DataContext as MainViewModel)?.Navigation is not { CanMoveEvidenceDock: true } navigation ||
            e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;

        var step = SidePanesSwapped ? -16 : 16;
        navigation.WorkspaceInspectorWidth = Math.Clamp(e.Key switch
        {
            Key.Left => RightWorkspaceColumn.ActualWidth + step,
            Key.Right => RightWorkspaceColumn.ActualWidth - step,
            Key.Home => RightWorkspaceColumn.MinWidth,
            _ => RightWorkspaceColumn.MaxWidth,
        }, RightWorkspaceColumn.MinWidth, RightWorkspaceColumn.MaxWidth);
        e.Handled = true;
    }

    private System.ComponentModel.INotifyPropertyChanged? _dockPlacementSource;
    private bool _dockPlacedRight;
    private bool? _equipmentRightDockExpanded;
    private double _equipmentRightDockEndpoint;
    private AnimationClock? _equipmentRightDockClock;
    private IInputElement? _equipmentRightDockReturnFocus;
    private AnimationClock? _equipmentDockHeightClock;
    private double _equipmentDockRequestedHeight = 258;
    private double? _equipmentDockDragStartHeight;

    private void AttachDockPlacement(MainViewModel? previous, MainViewModel? viewModel)
    {
        StopEquipmentDockHeightTransition();
        _equipmentDockRequestedHeight = 258;
        _equipmentDockDragStartHeight = null;
        UpdateEquipmentDockHeight();
        if (_dockPlacementSource is not null) _dockPlacementSource.PropertyChanged -= OnDockPlacementChanged;
        if (previous is not null) previous.DockSequence.PropertyChanged -= OnEquipmentDockStepCountChanged;
        _dockPlacementSource = viewModel?.Navigation;
        if (_dockPlacementSource is not null) _dockPlacementSource.PropertyChanged += OnDockPlacementChanged;
        if (viewModel is not null) viewModel.DockSequence.PropertyChanged += OnEquipmentDockStepCountChanged;
    }

    private void OnDockPlacementChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_dockingInitialized)
        {
            ApplyNavigationDockChange(e.PropertyName);
            return;
        }
        if (e.PropertyName == nameof(ShellNavigationViewModel.IsEvidenceExpanded) && sender is ShellNavigationViewModel navigation)
            TransitionEquipmentDockHeight(navigation);
        else if (e.PropertyName is nameof(ShellNavigationViewModel.IsEquipmentWorkspace) or nameof(ShellNavigationViewModel.IsDockRight) or nameof(ShellNavigationViewModel.IsDockMaximized))
            StopEquipmentDockHeightTransition();

        if (e.PropertyName is nameof(ShellNavigationViewModel.IsDockOnRight) or nameof(ShellNavigationViewModel.IsDockCollapsedRight) or nameof(ShellNavigationViewModel.DockRightWidth)
            || e.PropertyName == nameof(ShellNavigationViewModel.IsDockMaximized) && _dockPlacedRight)
            UpdateAdaptiveLayout(ActualWidth);
        else if (e.PropertyName == nameof(ShellNavigationViewModel.DockBottomHeight))
        {
            UpdateSequenceDockHeight();
            UpdateEquipmentDockHeight();
        }
        else if (e.PropertyName is nameof(ShellNavigationViewModel.WorkspaceLeftWidth)
                 or nameof(ShellNavigationViewModel.WorkspaceInspectorWidth)
                 or nameof(ShellNavigationViewModel.AreWorkspaceSidePanesSwapped)
                 or nameof(ShellNavigationViewModel.IsWorkspaceToolPaneAlternate))
        {
            _workspaceWidthsInitialized = false;
            UpdateAdaptiveLayout(ActualWidth);
        }
        else if (e.PropertyName == nameof(ShellNavigationViewModel.SelectedEquipmentEvidenceTabIndex))
        {
            StopEquipmentDockHeightTransition();
            UpdateEquipmentDockHeight();
        }
    }

    private void OnEquipmentDockStepCountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DockSequenceLaneViewModel.StepCount) && CanResizeEquipmentDock())
            UpdateEquipmentDockHeight();
    }

    private void TransitionEquipmentDockHeight(ShellNavigationViewModel navigation)
    {
        if (!navigation.IsEquipmentWorkspace || navigation.IsDockRight || navigation.IsDockMaximized ||
            !BottomEventJournalView.IsVisible || SequenceBottomResizeThumb.IsDragging || OvlMotion.IsReduced)
        {
            StopEquipmentDockHeightTransition();
            return;
        }

        var from = _equipmentDockHeightClock is null ? BottomWorkspaceRow.ActualHeight : BottomWorkspaceRow.MinHeight;
        double collapsedHeight = navigation.IsEquipmentTimingChartTabActive ? 34 : 36;
        var to = navigation.IsEvidenceExpanded ? EquipmentDockDisplayHeight.Value : collapsedHeight;
        if (from <= 0 || Math.Abs(from - to) < 0.5)
        {
            StopEquipmentDockHeightTransition();
            return;
        }

        var (duration, spline) = OvlMotion.Timing(BottomEventJournalView, "Ovl.Motion.Ms220", "Ovl.Ease.r47-dock", 220, new KeySpline(0.16, 1, 0.3, 1));
        var motion = new DoubleAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), spline));
        StopEquipmentDockHeightTransition();
        _equipmentDockHeightClock = motion.CreateClock();
        _equipmentDockHeightClock.Completed += OnEquipmentDockHeightCompleted;
        BottomEventJournalView.SetCurrentValue(ClipToBoundsProperty, true);
        // 동일 높이로 양쪽 한계를 이동하고, 끝나면 RowDefinition.Style이 정한 높이로 돌아간다.
        BottomWorkspaceRow.ApplyAnimationClock(RowDefinition.MinHeightProperty, _equipmentDockHeightClock);
        BottomWorkspaceRow.ApplyAnimationClock(RowDefinition.MaxHeightProperty, _equipmentDockHeightClock);
    }

    private void OnEquipmentDockHeightCompleted(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _equipmentDockHeightClock)) StopEquipmentDockHeightTransition();
    }

    private void StopEquipmentDockHeightTransition()
    {
        if (_equipmentDockHeightClock is not { } clock) return;
        clock.Completed -= OnEquipmentDockHeightCompleted;
        _equipmentDockHeightClock = null;
        BottomWorkspaceRow.ApplyAnimationClock(RowDefinition.MinHeightProperty, null);
        BottomWorkspaceRow.ApplyAnimationClock(RowDefinition.MaxHeightProperty, null);
        BottomEventJournalView.ClearValue(ClipToBoundsProperty);
    }

    // 시안 줌 1.15: 시안 px 값을 XAML DIP로 바꾼다.
    private const double SianZoom = 1.15;

    // 시안 r47 우측 배치: w = min(rightWidth, max(250, 가운데 폭 − 360)). 가운데 영역은 w+5만큼 줄고, 도크는 인스펙터 왼쪽 가장자리에 붙는다.
    private double ApplyDockPlacement(Thickness bottomMargin)
    {
        var navigation = (DataContext as MainViewModel)?.Navigation;
        if (navigation is { IsEquipmentWorkspace: true, IsDockRight: true })
            return ApplyEquipmentRightDockPlacement(navigation);
        if (_equipmentRightDockExpanded.HasValue)
        {
            _equipmentRightDockExpanded = null;
            StopEquipmentRightDockMotion();
            _equipmentRightDockReturnFocus = null;
            BottomEventJournalView.ClearValue(VisibilityProperty);
            BottomEventJournalView.ClearValue(ClipToBoundsProperty);
            DockCollapsedRightStrip.Width = 36.52;
        }
        var right = navigation?.IsDockOnRight == true;
        DockRightResizeThumb.Visibility = right && navigation?.IsDockMaximized == false ? Visibility.Visible : Visibility.Collapsed;
        var reserved = 0d;
        if (right)
        {
            var centerSian = CenterWorkspaceColumn.ActualWidth * SianZoom;
            var width = Math.Min(_rightDockDragWidth ?? navigation!.DockRightWidth, SequenceRightDockMaximumWidth());
            if (navigation!.IsDockMaximized) width = Math.Max(ShellNavigationViewModel.MinDockRightWidth, centerSian * 0.8);
            var widthDip = width / SianZoom;
            // 가운데 열 오른쪽 끝 = 인스펙터 열 + 오른쪽 분리자 폭.
            var rightEdge = DockRightInset();
            // 위쪽 = 공정 라인 줄 아래(34, 최소 시안 36 px).
            var top = Math.Max(34d, 36d / SianZoom);
            BottomEventJournalView.SetValue(Grid.RowProperty, 2);
            BottomEventJournalView.HorizontalAlignment = HorizontalAlignment.Right;
            BottomEventJournalView.VerticalAlignment = VerticalAlignment.Stretch;
            BottomEventJournalView.Width = widthDip;
            BottomEventJournalView.Margin = new Thickness(0, top, rightEdge, 0);
            Panel.SetZIndex(BottomEventJournalView, 6);
            DockRightResizeThumb.Margin = new Thickness(0, top, rightEdge + widthDip - 2.5, 0);
            reserved = widthDip + 5 / SianZoom;
        }
        else if (_dockPlacedRight)
        {
            // 우측에 둔 적이 있을 때만 되돌린다(시험처럼 다른 부모로 옮겨 쓰는 경우 Grid.Row를 건드리지 않는다).
            BottomEventJournalView.SetValue(Grid.RowProperty, 4);
            BottomEventJournalView.HorizontalAlignment = HorizontalAlignment.Stretch;
            BottomEventJournalView.VerticalAlignment = VerticalAlignment.Stretch;
            BottomEventJournalView.Width = double.NaN;
            BottomEventJournalView.Margin = bottomMargin;
            Panel.SetZIndex(BottomEventJournalView, 0);
        }
        // R47 접힘: 폭 42 시안 px 띠만 남기고 장면은 띠 폭 + 5만큼 비운다.
        var collapsedRight = navigation?.IsDockCollapsedRight == true;
        DockCollapsedRightStrip.Visibility = collapsedRight ? Visibility.Visible : Visibility.Collapsed;
        if (collapsedRight)
        {
            var rightEdge = DockRightInset();
            DockCollapsedRightStrip.Margin = new Thickness(0, Math.Max(34d, 36d / SianZoom), rightEdge, 0);
            reserved = DockCollapsedRightStrip.Width + 5 / SianZoom;
        }
        _dockPlacedRight = right;
        SceneDocumentView.Margin = SceneDockReservation(reserved);
        return reserved;
    }

    private const double EquipmentRightCollapsedWidth = 42;
    private const double EquipmentRightDockGap = 5;

    private double ApplyEquipmentRightDockPlacement(ShellNavigationViewModel navigation)
    {
        var expanded = navigation.IsEvidenceExpanded;
        var target = !expanded ? EquipmentRightCollapsedWidth : navigation.IsDockMaximized
            ? Math.Max(250, CenterWorkspaceColumn.ActualWidth * 0.8)
            : Math.Min(_rightDockDragWidth ?? navigation.DockRightWidth, EquipmentRightDockMaximumWidth());
        var wasExpanded = _equipmentRightDockExpanded;
        var from = (double)GetValue(EquipmentRightDockVisualWidthProperty);
        _equipmentRightDockExpanded = expanded;
        _dockPlacedRight = true;
        if (wasExpanded != expanded || Math.Abs(target - _equipmentRightDockEndpoint) >= .1)
        {
            var focused = Keyboard.FocusedElement;
            if (wasExpanded == true && !expanded && BottomEventJournalView.IsKeyboardFocusWithin
                || wasExpanded == false && expanded && DockCollapsedRightStrip.IsKeyboardFocused)
                _equipmentRightDockReturnFocus = focused;
            _equipmentRightDockEndpoint = target;
            StopEquipmentRightDockMotion();
            if (wasExpanded.HasValue && wasExpanded != expanded && from > 0 && !OvlMotion.IsReduced &&
                !DockRightResizeThumb.IsDragging && Math.Abs(target - from) >= .5)
            {
                var (duration, ease) = OvlMotion.Timing(BottomEventJournalView, "Ovl.Motion.Ms220", "Ovl.Ease.r47-dock",
                    220, new KeySpline(.16, 1, .3, 1));
                var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
                animation.KeyFrames.Add(new SplineDoubleKeyFrame(target, KeyTime.FromPercent(1), ease));
                _equipmentRightDockClock = animation.CreateClock();
                _equipmentRightDockClock.Completed += EquipmentRightDockMotionCompleted;
                SetValue(EquipmentRightDockVisualWidthProperty, from);
                ApplyAnimationClock(EquipmentRightDockVisualWidthProperty, _equipmentRightDockClock);
            }
            else SetValue(EquipmentRightDockVisualWidthProperty, target);
        }

        var width = (double)GetValue(EquipmentRightDockVisualWidthProperty);
        UpdateEquipmentRightDockVisual(width);
        return width + EquipmentRightDockGap;
    }

    private double EquipmentRightDockMaximumWidth() => Math.Max(250, Math.Min(520, CenterWorkspaceColumn.ActualWidth - 360));

    private void UpdateEquipmentRightDockVisual(double width)
    {
        if (_equipmentRightDockExpanded is not { } expanded) return;
        var inMotion = _equipmentRightDockClock is not null;
        var showPanel = expanded || inMotion;
        var restoreFocus = (expanded || !inMotion) && _equipmentRightDockReturnFocus is { } prior
            && (Keyboard.FocusedElement is null || ReferenceEquals(Keyboard.FocusedElement, prior));
        var top = Math.Max(36, SceneDocumentView.EquipmentUnitPipelineBar.ActualHeight);
        var right = DockRightInset();
        BottomEventJournalView.SetValue(Grid.RowProperty, 2);
        BottomEventJournalView.HorizontalAlignment = HorizontalAlignment.Right;
        BottomEventJournalView.VerticalAlignment = VerticalAlignment.Stretch;
        BottomEventJournalView.Width = width;
        BottomEventJournalView.Margin = new Thickness(0, top, right, 0);
        BottomEventJournalView.ClipToBounds = inMotion;
        BottomEventJournalView.Visibility = showPanel ? Visibility.Visible : Visibility.Collapsed;
        Panel.SetZIndex(BottomEventJournalView, 6);
        if (restoreFocus && expanded) BottomEventJournalView.EnsureContent();
        if (restoreFocus && expanded && BottomEventJournalView.FindPart("BottomOpenCloseButton") is UIElement openButton)
        {
            _equipmentRightDockReturnFocus = null;
            openButton.Focus();
        }
        DockCollapsedRightStrip.Width = EquipmentRightCollapsedWidth;
        DockCollapsedRightStrip.Margin = new Thickness(0, top, right, 0);
        DockCollapsedRightStrip.Visibility = showPanel ? Visibility.Collapsed : Visibility.Visible;
        DockRightResizeThumb.Margin = new Thickness(0, top, right + width - DockRightResizeThumb.Width * .5, 0);
        DockRightResizeThumb.Visibility = expanded && (DataContext as MainViewModel)?.Navigation.IsDockMaximized == false ? Visibility.Visible : Visibility.Collapsed;
        var reservation = width + EquipmentRightDockGap;
        SceneDocumentView.Margin = SceneDockReservation(reservation);
        SceneDocumentView.EquipmentUnitPipelineBar.Margin = new Thickness(0, 0, -reservation, 0);
        if (!inMotion && _equipmentRightDockReturnFocus is not null)
        {
            _equipmentRightDockReturnFocus = null;
            if (restoreFocus && !expanded) DockCollapsedRightStrip.Focus();
        }
    }

    private void EquipmentRightDockMotionCompleted(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _equipmentRightDockClock)) return;
        StopEquipmentRightDockMotion();
        SetValue(EquipmentRightDockVisualWidthProperty, _equipmentRightDockEndpoint);
    }

    private void StopEquipmentRightDockMotion()
    {
        if (_equipmentRightDockClock is not { } clock) return;
        clock.Completed -= EquipmentRightDockMotionCompleted;
        _equipmentRightDockClock = null;
        BeginAnimation(EquipmentRightDockVisualWidthProperty, null);
    }

    private double? _rightDockDragWidth;

    private double SequenceRightDockMaximumWidth() =>
        Math.Clamp(CenterWorkspaceColumn.ActualWidth * SianZoom - 360, ShellNavigationViewModel.MinDockRightWidth, ShellNavigationViewModel.MaxDockRightWidth);

    private double CurrentRightDockWidth(ShellNavigationViewModel navigation) =>
        navigation.IsEquipmentWorkspace ? (double)GetValue(EquipmentRightDockVisualWidthProperty)
            : BottomEventJournalView.ActualWidth * SianZoom;

    private double RightDockMaximumWidth(ShellNavigationViewModel navigation) =>
        navigation.IsEquipmentWorkspace ? EquipmentRightDockMaximumWidth() : SequenceRightDockMaximumWidth();

    private void DockRightResizeThumb_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        if ((DataContext as MainViewModel)?.Navigation is { IsDockOnRight: true } navigation)
            _rightDockDragWidth = CurrentRightDockWidth(navigation);
    }

    private void DockRightResizeThumb_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (_rightDockDragWidth is not double width ||
            (DataContext as MainViewModel)?.Navigation is not { IsDockOnRight: true } navigation) return;
        _rightDockDragWidth = Math.Clamp(width - e.HorizontalChange * (navigation.IsEquipmentWorkspace ? 1 : SianZoom),
            ShellNavigationViewModel.MinDockRightWidth, RightDockMaximumWidth(navigation));
        UpdateAdaptiveLayout(ActualWidth);
    }

    private void DockRightResizeThumb_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (_rightDockDragWidth is not double width) return;
        _rightDockDragWidth = null;
        if (!e.Canceled && (DataContext as MainViewModel)?.Navigation is { IsDockOnRight: true } navigation)
            navigation.DockRightWidth = width;
        UpdateAdaptiveLayout(ActualWidth);
    }

    private void DockRightResizeThumb_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DockRightResizeThumb.IsDragging)
            DockRightResizeThumb.CancelDrag();
        else if ((DataContext as MainViewModel)?.Navigation is { IsDockOnRight: true } navigation &&
                 e.Key is Key.Left or Key.Right or Key.Home or Key.End)
        {
            var max = RightDockMaximumWidth(navigation);
            navigation.DockRightWidth = Math.Clamp(e.Key switch
            {
                Key.Home => ShellNavigationViewModel.MinDockRightWidth,
                Key.End => max,
                _ => CurrentRightDockWidth(navigation) + (e.Key == Key.Left ? 16 : -16),
            }, ShellNavigationViewModel.MinDockRightWidth, max);
        }
        else return;
        e.Handled = true;
    }

    private double? _sequenceDockDragHeight;

    private void SequenceBottomResizeThumb_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        if ((DataContext as MainViewModel)?.Navigation is { IsSequenceWorkspace: true })
            _sequenceDockDragHeight = SequenceDockDisplayHeight.Value;
        else if (CanResizeEquipmentDock())
        {
            _equipmentDockDragStartHeight = EquipmentDockDisplayHeight.Value;
            ResizeEquipmentDock(0);
        }
    }

    private void SequenceBottomResizeThumb_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (_sequenceDockDragHeight is double height)
        {
            _sequenceDockDragHeight = Math.Clamp(height - e.VerticalChange, 180, SequenceDockMaximumHeight());
            UpdateSequenceDockHeight();
        }
        else if (_equipmentDockDragStartHeight is not null && CanResizeEquipmentDock())
            ResizeEquipmentDock(-e.VerticalChange);
    }

    private void SequenceBottomResizeThumb_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var navigation = (DataContext as MainViewModel)?.Navigation;
        if (_sequenceDockDragHeight is double sequenceHeight)
        {
            _sequenceDockDragHeight = null;
            if (!e.Canceled && navigation is { IsSequenceWorkspace: true })
                navigation.DockBottomHeight = sequenceHeight;
            UpdateSequenceDockHeight();
        }
        if (_equipmentDockDragStartHeight is not null)
        {
            _equipmentDockDragStartHeight = null;
            if (!e.Canceled && navigation is { IsEquipmentWorkspace: true })
                navigation.DockBottomHeight = EquipmentDockDisplayHeight.Value;
            UpdateEquipmentDockHeight();
        }
    }

    private void SequenceBottomResizeThumb_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SequenceBottomResizeThumb.IsDragging)
            SequenceBottomResizeThumb.CancelDrag();
        else if ((DataContext as MainViewModel)?.Navigation is { } navigation &&
                 e.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            if (navigation.IsSequenceWorkspace)
            {
                var max = SequenceDockMaximumHeight();
                navigation.DockBottomHeight = Math.Clamp(e.Key switch
                {
                    Key.Home => 180,
                    Key.End => max,
                    _ => SequenceDockDisplayHeight.Value + (e.Key == Key.Up ? 16 : -16),
                }, 180, max);
            }
            else if (CanResizeEquipmentDock())
            {
                ResizeEquipmentDock(e.Key switch { Key.Up => 10, Key.Down => -10, Key.Home => -440, _ => 440 });
                navigation.DockBottomHeight = EquipmentDockDisplayHeight.Value;
            }
            else return;
        }
        else return;
        e.Handled = true;
    }

    private bool CanResizeEquipmentDock() => (DataContext as MainViewModel)?.Navigation is
        { IsEquipmentWorkspace: true, IsDockRight: false, IsEquipmentSequenceSelected: true, IsDockMaximized: false };

    private void ResizeEquipmentDock(double change)
    {
        var current = _equipmentDockHeightClock is null ? EquipmentDockDisplayHeight.Value : BottomWorkspaceRow.MinHeight;
        StopEquipmentDockHeightTransition();
        var (min, max) = EquipmentDockHeightBounds();
        _equipmentDockRequestedHeight = Math.Clamp(current + change, min, max);
        SetValue(EquipmentDockDisplayHeightPropertyKey, new GridLength(_equipmentDockRequestedHeight));
    }

    private void UpdateEquipmentDockHeight()
    {
        var (min, max) = EquipmentDockHeightBounds();
        var navigation = (DataContext as MainViewModel)?.Navigation;
        var height = _equipmentDockDragStartHeight is not null ? _equipmentDockRequestedHeight
            : navigation is { IsEquipmentWorkspace: true } ? navigation.DockBottomHeight ?? 258
            : 258;
        SetValue(EquipmentDockDisplayHeightPropertyKey, new GridLength(Math.Clamp(height, min, max)));
    }

    private (double Min, double Max) EquipmentDockHeightBounds()
    {
        // 시안 기본 스텝 도크 최소 높이 258, 스텝이 30개를 넘는 밀집 모드는 218. 손잡이 최대는 440과 가운데 높이의 55% 중 작은 값이다.
        var main = DataContext as MainViewModel;
        var min = main?.Navigation.IsEquipmentSequenceTabActive == true ? main.DockSequence.StepCount > 30 ? 218 : 258 : 180;
        var available = WorkspaceRowsGrid.ActualHeight - WorkspaceRowsGrid.RowDefinitions[0].ActualHeight
            - WorkspaceRowsGrid.RowDefinitions[1].ActualHeight;
        return (min, available > 0 ? Math.Max(min, Math.Min(440, available * 0.55)) : 440);
    }

    private void UpdateSequenceDockHeight()
    {
        if ((DataContext as MainViewModel)?.Navigation is not { IsSequenceWorkspace: true } navigation) return;
        var height = _sequenceDockDragHeight ?? navigation.DockBottomHeight ?? 258;
        SetValue(SequenceDockDisplayHeightPropertyKey, new GridLength(Math.Clamp(height, 180, SequenceDockMaximumHeight())));
    }

    private double SequenceDockMaximumHeight()
    {
        var available = WorkspaceRowsGrid.ActualHeight - WorkspaceRowsGrid.RowDefinitions[0].ActualHeight
            - WorkspaceRowsGrid.RowDefinitions[1].ActualHeight - 5;
        return available > 0 ? Math.Clamp(available * 0.55, 180, 440) : 440;
    }

    private void SyncLeftToolRegionExtent()
    {
        if (_dockingInitialized) return;
        var dockExtent = Grid.GetRow(BottomEventJournalView) == 4
            ? BottomEventJournalView.ActualHeight + WorkspaceRowsGrid.RowDefinitions[3].ActualHeight
            : 0;
        LeftToolRegionView.Margin = new Thickness(0, 0, 0, _equipmentLeftInset > 0 ? -dockExtent : 0);
        SetExperimentExplorerExtension(this, new Thickness(0, 0, 0, _experimentLeftInset > 0 ? -dockExtent : 0));
    }

    // spec5:691~692: 장치 라이브러리 열 폭은 펼침 248 · 접힘 30 px.
    internal static double GetPaletteColumnWidth(bool paletteOpen) => paletteOpen ? 248d : 30d;

    // 하단 패널의 오른쪽 여백 = 보이는 라이브러리의 폭. 라이브러리가 없으면(인스펙터가 열렸거나 장비 배치가 아니면) 0.
    internal static double GetBottomPanelRightInset(bool paletteShown, bool paletteOpen) =>
        paletteShown ? GetPaletteColumnWidth(paletteOpen) : 0d;

    internal ShellLayoutMetrics CaptureLayoutMetrics() =>
        new(
            ActualWidth,
            ActualHeight,
            ShellRoot.RowDefinitions[0].ActualHeight,
            ShellRoot.RowDefinitions[1].ActualHeight,
            0d, // 실행 단추 묶음은 제목 줄로 옮겨 별도 띠가 없다.
            ShellRoot.RowDefinitions[3].ActualHeight,
            LeftWorkspaceColumn.ActualWidth,
            CenterWorkspaceColumn.ActualWidth,
            RightToolRegionView.ActualWidth,
            BottomWorkspaceRow.ActualHeight,
            WorkspaceColumnsGrid.ActualWidth,
            WorkspaceRowsGrid.ActualHeight);

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeApproved || DataContext is not IShellCloseHost closeHost)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_closeResolutionRunning)
        {
            return;
        }

        _closeResolutionRunning = true;
        try
        {
            if (await closeHost.RequestCloseAsync())
            {
                _closeApproved = true;
                Close();
            }
        }
        catch (Exception exception)
        {
            closeHost.PresentCloseFailure(exception);
        }
        finally
        {
            _closeResolutionRunning = false;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveWorkspaceDockLayout();
        OvlTheme.ModeChanged -= OnDockThemeChanged;
        WorkspaceDockHost.PaneVisibilityChanged -= OnDockPaneVisibilityChanged;
        WorkspaceDockHost.LayoutPlacementChanged -= OnDockLayoutPlacementChanged;
        if (_dockViewModel is { } main)
        {
            main.Navigation.LanguageChanged -= OnDockLanguageChanged;
            DetachWorkspaceMemory(main);
        }
        WorkspaceDockHost.Dispose();
        if (DataContext is MainViewModel current) current._mainWpfInteractionHost.DetachShell(this, current);
        if (DataContext is IDisposable disposable)
        {
            disposable.Dispose();
        }

        base.OnClosed(e);
    }
}
