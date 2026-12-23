using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

public sealed class MachineSceneSelectionRequestedEventArgs(
    LayoutItem item,
    ModifierKeys modifiers) : EventArgs
{
    public LayoutItem Item { get; } = item;
    public ModifierKeys Modifiers { get; } = modifiers;
}

public enum MachineSceneMoveAction
{
    Begin,
    Update,
    Commit,
    Cancel,
    MoveBy,
    NextLineAnchor,
    PreviousLineAnchor
}

public sealed class MachineSceneMoveRequestedEventArgs(
    MachineSceneMoveAction action,
    Vector delta) : EventArgs
{
    public MachineSceneMoveAction Action { get; } = action;
    public Vector Delta { get; } = delta;
}

public sealed class MachineSceneMarqueeSelectionRequestedEventArgs(
    IReadOnlyList<LayoutItem> items,
    ModifierKeys modifiers) : EventArgs
{
    public IReadOnlyList<LayoutItem> Items { get; } = items;
    public ModifierKeys Modifiers { get; } = modifiers;
}

public sealed class MachineSceneTransformRequestedEventArgs(
    MachineSceneMoveAction action,
    LayoutTransformHandle handle,
    Point worldPoint,
    ModifierKeys modifiers) : EventArgs
{
    public MachineSceneMoveAction Action { get; } = action;
    public LayoutTransformHandle Handle { get; } = handle;
    public Point WorldPoint { get; } = worldPoint;
    public ModifierKeys Modifiers { get; } = modifiers;
}

public sealed class MachineSceneLibraryComponentDropRequestedEventArgs(
    LayoutComponentKind kind,
    Point worldPoint,
    DeviceCardItem? card = null) : EventArgs
{
    public LayoutComponentKind Kind { get; } = kind;
    public Point WorldPoint { get; } = worldPoint;
    // 오른쪽 팔레트 카드를 끌어 놓았을 때만 채워진다(프리셋 · 이름까지 클릭 추가와 같게 추가). 왼쪽 라이브러리 끌기는 null.
    public DeviceCardItem? Card { get; } = card;
}

/// <summary>
/// Lightweight Phase 0 scene renderer. Static project definitions are read from
/// ItemsSource while high-frequency motion is read from immutable snapshots.
/// </summary>
public sealed class MachineSceneViewport : FrameworkElement, IMachineSceneEditingSurface, IMachineSceneView
{
    private const string GripperSignalId = "do.gripper";
    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _gridVisual = new();
    private readonly DrawingVisual _sceneVisual = new();
    // 선택 이동 · 파동(시안 r47SelectionMotion)만 그리는 맨 위 층. 움직이는 동안 이 층만 프레임마다 다시 그린다.
    private readonly DrawingVisual _selectionMotionVisual = new();
    private readonly Dictionary<string, FormattedText> _textCache = new(StringComparer.Ordinal);
    private readonly HashSet<INotifyPropertyChanged> _observedItems = new();
    private INotifyCollectionChanged? _observedCollection;
    private SceneRenderResources? _resources;
    private SimulationSnapshot? _lastSnapshot;
    private readonly List<Scene3DRejectFlight> _sequenceRejectFlights = [];

    public bool UseSequenceRejectPresentation { get; set; }

    // 검증 조건(4단계)처럼 읽기 전용으로 장비 장면을 보는 화면. 장치 코드 이름표, 이름표끼리 겹침 회피, 뷰포트를 꽉 채우는 맞춤,
    // 시뮬레이션과 같은 파랑 선택 윤곽을 켠다. 장비 배치(편집) 화면은 이 값을 켜지 않아 기존 그리기와 같다.
    public bool UseObservationPresentation { get; set; }
    // 한 번의 DrawEquipmentLayout 동안 이미 놓은 이름표 사각형. 다음 이름표가 겹치면 자리를 옮기는 기준이다.
    private readonly List<Rect> _equipmentLabelRects = [];
    // 이름표가 가르지 말아야 할 안내 선분(축 표시 선). 비스듬한 선을 감싸는 상자로 막으면 이름표가 지나치게 멀리 밀려나므로 선분으로 본다(시각 QA P-03).
    private readonly List<(Point A, Point B)> _equipmentLabelLines = [];

    public static readonly DependencyProperty IsReplaySceneProperty = DependencyProperty.Register(nameof(IsReplayScene),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));

    public bool IsReplayScene
    {
        get => (bool)GetValue(IsReplaySceneProperty);
        set => SetValue(IsReplaySceneProperty, value);
    }
    private int _snapshotRenderQueued;
    private volatile bool _wantsSnapshotUpdates;
    private Size _lastVisibleSize;
    private bool _presentationCurrent;
    private PointerGesture _pointerGesture;
    // 회전 · 화면 이동을 이끄는 단추. 그 단추를 놓을 때 끝낸다(왼쪽으로 시작한 회전을 오른쪽 단추가 끝내지 않게).
    private MouseButton _gestureButton = MouseButton.Left;
    private Point _gestureStart;
    private double _gestureElevation;
    private LayoutItem? _pressedItem;
    private (LayoutItem Item, Point Start)? _browsePickToObserve;
    private ModifierKeys _gestureModifiers;
    private SceneViewportProjection? _gestureProjection;
    private SceneViewportProjection? _viewProjection;
    private Rect? _marqueeBounds;
    // 장치 끌기 시작은 시스템 설정과 무관하게 5 px 넘게 움직일 때다(spec5:631).
    private const double DeviceDragStartPixels = 5d;
    internal static bool IsPastDragStart(Vector moved) => moved.Length > DeviceDragStartPixels;
    // Shift로 한 축에 고정해 끄는 동안만 값이 있다: true면 X, false면 Y 안내선(spec5:633).
    private bool? _shiftGuideAlongX;
    // 마지막으로 그린 장면의 시점 · 장치 상자: 선택 윤곽을 같은 좌표로 장치 뒤에 그리려고 남긴다(spec5:655).
    private SceneViewportProjection? _renderedProjection;
    private IReadOnlyList<LayoutRenderItem>? _renderedGeometry;
    private double _zoomFactor = 1d;
    private double _cameraYaw = SceneViewportProjection.DefaultYawDegrees;
    private double _cameraPitch = SceneViewportProjection.DefaultPitchDegrees;
    // 시안 startRun(7330행)은 보기를 건드리지 않고 drawScene(6677행)은 실행 중 장면 범위를 굳힌다. 3D 뷰포트(MachineScene3DViewport)와 같은 규칙:
    // 실행이 시작될 때의 보기를 기억하고, 실행 중 사용자가 보기를 바꾸지 않았는데 달라졌으면 실행이 끝날 때 되돌린다. 실행 중 자동 맞춤은 실행 전 배치(스냅샷 없음)로 계산한다.
    private (SceneViewportProjection? Projection, double Zoom, double Yaw, double Pitch, Size Size)? _runStartView;
    private bool _userViewDuringRun;
    private LayoutItem[] _scopeItems = [];
    private LayoutTransformHandle? _transformHandle;
    private Point? _libraryDropPreviewPoint;
    // 끄는 카드의 종류 · 프리셋 · 카메라 입력 종류: 놓을 자리 상자 크기를 생성부와 같은 표(GetDefaultSize · GetDefaultCameraFov)에서 읽는 데 쓴다.
    private (LayoutComponentKind Kind, string? PresetId, NumericalCameraInputKind? CameraInputKind)? _libraryDropPreviewKind;
    private Rect _labelOverlayBounds = Rect.Empty;
    private Rect _labelHeaderBounds = Rect.Empty;
    private Rect _labelFooterBounds = Rect.Empty;
    private Rect _labelObstacleBounds = Rect.Empty;
    private Rect _identityOverlayBounds = Rect.Empty;
    private FrameworkElement[] _simulationLabelOverlays = [];
    private Rect[] _simulationLabelOverlayBounds = [];
    private string? _followProjectId;
    private long _followRuntimeGeneration;

    public event EventHandler<MachineSceneSelectionRequestedEventArgs>? SelectionRequested;
    public event EventHandler<MachineSceneMoveRequestedEventArgs>? MoveRequested;
    public event EventHandler<MachineSceneMarqueeSelectionRequestedEventArgs>? MarqueeSelectionRequested;
    public event EventHandler<MachineSceneTransformRequestedEventArgs>? TransformRequested;
    public event EventHandler<MachineSceneLibraryComponentDropRequestedEventArgs>?
        LibraryComponentDropRequested;

    public MachineSceneViewport()
    {
        _visuals = new VisualCollection(this) { _gridVisual, _sceneVisual, _selectionMotionVisual };
        AllowDrop = true;
        Focusable = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    public static readonly DependencyProperty ObservationUnitIdProperty = DependencyProperty.Register(nameof(ObservationUnitId),
        typeof(string), typeof(MachineSceneViewport), new PropertyMetadata(null, OnFollowContextChanged));
    public static readonly DependencyProperty SequenceDefinitionsProperty = DependencyProperty.Register(nameof(SequenceDefinitions),
        typeof(IEnumerable<SequenceDefinition>), typeof(MachineSceneViewport), new PropertyMetadata(null, OnFollowContextChanged));
    /// <summary>실행 표지("실행 〈유닛 이름〉 · 스텝 03")의 유닛 이름을 찾는 데만 쓴다.</summary>
    public static readonly DependencyProperty EquipmentUnitsProperty = DependencyProperty.Register(nameof(EquipmentUnits),
        typeof(IEnumerable<OpenVisionLab.Machine.Core.Projects.MachineUnitDefinition>), typeof(MachineSceneViewport), new PropertyMetadata(null));
    public IEnumerable<OpenVisionLab.Machine.Core.Projects.MachineUnitDefinition>? EquipmentUnits
    {
        get => (IEnumerable<OpenVisionLab.Machine.Core.Projects.MachineUnitDefinition>?)GetValue(EquipmentUnitsProperty);
        set => SetValue(EquipmentUnitsProperty, value);
    }
    public static readonly DependencyProperty IsFollowEnabledProperty = DependencyProperty.Register(nameof(IsFollowEnabled),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false, OnFollowContextChanged));
    public static readonly DependencyProperty IsShiftPanEnabledProperty = DependencyProperty.Register(nameof(IsShiftPanEnabled),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));
    public static readonly DependencyProperty IsLineAlignmentActiveProperty = DependencyProperty.Register(nameof(IsLineAlignmentActive),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));
    public bool IsLineAlignmentActive
    {
        get => (bool)GetValue(IsLineAlignmentActiveProperty);
        set => SetValue(IsLineAlignmentActiveProperty, value);
    }

    public static readonly DependencyProperty LinePreviewProperty = DependencyProperty.Register(nameof(LinePreview),
        typeof(LineAlignmentPreview), typeof(MachineSceneViewport), new PropertyMetadata(null, (d, _) => ((MachineSceneViewport)d).InvalidateScene()));
    public LineAlignmentPreview? LinePreview
    {
        get => (LineAlignmentPreview?)GetValue(LinePreviewProperty);
        set => SetValue(LinePreviewProperty, value);
    }

    /// <summary>시뮬레이션 기울인 보기의 이름 글자(라벨 · 축 이름) 표시. 끄면 축척 막대 글자와 고른 장치 이름만 남는다(시안 "이름" 토글). 그리기만 바꾸고 선택 · 끌기 판정에는 관여하지 않는다.</summary>
    public static readonly DependencyProperty AreNamesVisibleProperty = DependencyProperty.Register(nameof(AreNamesVisible),
        typeof(bool), typeof(MachineSceneViewport), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool AreNamesVisible
    {
        get => (bool)GetValue(AreNamesVisibleProperty);
        set => SetValue(AreNamesVisibleProperty, value);
    }

    /// <summary>[보기 설정] → 촬영·감지 범위 표시(장비 배치 그리기만). 끄면 카메라 시야와 센서 감지 영역을 그리지 않는다. 기본 켜짐.</summary>
    public static readonly DependencyProperty AreRegionsVisibleProperty = DependencyProperty.Register(nameof(AreRegionsVisible),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(true, (d, _) => ((MachineSceneViewport)d).InvalidateScene()));
    public bool AreRegionsVisible
    {
        get => (bool)GetValue(AreRegionsVisibleProperty);
        set => SetValue(AreRegionsVisibleProperty, value);
    }

    public static readonly DependencyProperty ShowObservedSequenceConnectionsProperty = DependencyProperty.Register(
        nameof(ShowObservedSequenceConnections), typeof(bool), typeof(MachineSceneViewport),
        new PropertyMetadata(false, (viewport, _) => ((MachineSceneViewport)viewport).InvalidateScene()));
    public bool ShowObservedSequenceConnections
    {
        get => (bool)GetValue(ShowObservedSequenceConnectionsProperty);
        set => SetValue(ShowObservedSequenceConnectionsProperty, value);
    }

    public static readonly DependencyProperty ActiveObservedSequenceRunIdProperty = DependencyProperty.Register(
        nameof(ActiveObservedSequenceRunId), typeof(string), typeof(MachineSceneViewport),
        new PropertyMetadata(null, (viewport, e) =>
        {
            var scene = (MachineSceneViewport)viewport;
            ObservedSequenceConnectionOverlay.Stop(scene);
            if (e.OldValue is null && e.NewValue is not null) scene.BeginRunView();
            else if (e.OldValue is not null && e.NewValue is null) scene.EndRunView();
            scene.InvalidateScene();
        }));
    public string? ActiveObservedSequenceRunId
    {
        get => (string?)GetValue(ActiveObservedSequenceRunIdProperty);
        set => SetValue(ActiveObservedSequenceRunIdProperty, value);
    }
    /// <summary>시뮬레이션 겹침 표시의 고른 장치 이름표 코드(장치 목록 줄과 같은 규칙). 비면 id를 쓴다.</summary>
    public static readonly DependencyProperty ChannelCodeResolverProperty = DependencyProperty.Register(nameof(ChannelCodeResolver),
        typeof(Func<LayoutItem, string>), typeof(MachineSceneViewport), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Func<LayoutItem, string>? ChannelCodeResolver
    {
        get => (Func<LayoutItem, string>?)GetValue(ChannelCodeResolverProperty);
        set => SetValue(ChannelCodeResolverProperty, value);
    }
    public static readonly DependencyProperty IsFollowingProperty = DependencyProperty.Register(nameof(IsFollowing), typeof(bool), typeof(MachineSceneViewport),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnFollowingChanged));
    /// <summary>선택 장치 따라보기. 켜져 있으면 그릴 때마다 선택 장치를 화면 가운데로 옮기고, IsFollowing(실행 스텝 따라보기)과 동시에 켜지지 않는다.</summary>
    public static readonly DependencyProperty IsSelectionFollowingProperty = DependencyProperty.Register(nameof(IsSelectionFollowing), typeof(bool), typeof(MachineSceneViewport),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectionFollowingChanged));
    private static readonly DependencyPropertyKey CanFollowPropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanFollow),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));
    public static readonly DependencyProperty CanFollowProperty = CanFollowPropertyKey.DependencyProperty;

    public string? ObservationUnitId
    {
        get => (string?)GetValue(ObservationUnitIdProperty);
        set => SetValue(ObservationUnitIdProperty, value);
    }
    public IEnumerable<SequenceDefinition>? SequenceDefinitions
    {
        get => (IEnumerable<SequenceDefinition>?)GetValue(SequenceDefinitionsProperty);
        set => SetValue(SequenceDefinitionsProperty, value);
    }
    public bool IsFollowEnabled
    {
        get => (bool)GetValue(IsFollowEnabledProperty);
        set => SetValue(IsFollowEnabledProperty, value);
    }
    public bool IsShiftPanEnabled
    {
        get => (bool)GetValue(IsShiftPanEnabledProperty);
        set => SetValue(IsShiftPanEnabledProperty, value);
    }
    public bool IsFollowing
    {
        get => (bool)GetValue(IsFollowingProperty);
        set => SetValue(IsFollowingProperty, value);
    }
    public bool IsSelectionFollowing
    {
        get => (bool)GetValue(IsSelectionFollowingProperty);
        set => SetValue(IsSelectionFollowingProperty, value);
    }
    public bool CanFollow => (bool)GetValue(CanFollowProperty);

    public static readonly DependencyProperty IdentityOverlayElementProperty = DependencyProperty.Register(nameof(IdentityOverlayElement),
        typeof(FrameworkElement), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));
    private static readonly DependencyPropertyKey IsIdentityOverlayOccludedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsIdentityOverlayOccluded),
        typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));
    public static readonly DependencyProperty IsIdentityOverlayOccludedProperty = IsIdentityOverlayOccludedPropertyKey.DependencyProperty;
    public FrameworkElement? IdentityOverlayElement
    {
        get => (FrameworkElement?)GetValue(IdentityOverlayElementProperty);
        set => SetValue(IdentityOverlayElementProperty, value);
    }
    public bool IsIdentityOverlayOccluded => (bool)GetValue(IsIdentityOverlayOccludedProperty);

    public static readonly DependencyProperty BrowsePickCompletedCommandProperty = DependencyProperty.Register(
        nameof(BrowsePickCompletedCommand), typeof(ICommand), typeof(MachineSceneViewport));

    public ICommand? BrowsePickCompletedCommand
    {
        get => (ICommand?)GetValue(BrowsePickCompletedCommandProperty);
        set => SetValue(BrowsePickCompletedCommandProperty, value);
    }

    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(
            nameof(ItemsSource),
            typeof(IEnumerable<LayoutItem>),
            typeof(MachineSceneViewport),
            new PropertyMetadata(null, OnItemsSourceChanged));

    public static readonly DependencyProperty SnapshotSourceProperty =
        DependencyProperty.Register(
            nameof(SnapshotSource),
            typeof(SceneSnapshotStore),
            typeof(MachineSceneViewport),
            new PropertyMetadata(null, OnSnapshotSourceChanged));

    public static readonly DependencyProperty EquipmentAxesProperty = DependencyProperty.Register(nameof(EquipmentAxes),
        typeof(IEnumerable<VirtualAxisDefinition>), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));
    public static readonly DependencyProperty EquipmentDevicesProperty = DependencyProperty.Register(nameof(EquipmentDevices),
        typeof(IEnumerable<DeviceDefinition>), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));
    public IEnumerable<VirtualAxisDefinition>? EquipmentAxes
    {
        get => (IEnumerable<VirtualAxisDefinition>?)GetValue(EquipmentAxesProperty);
        set => SetValue(EquipmentAxesProperty, value);
    }
    public IEnumerable<DeviceDefinition>? EquipmentDevices
    {
        get => (IEnumerable<DeviceDefinition>?)GetValue(EquipmentDevicesProperty);
        set => SetValue(EquipmentDevicesProperty, value);
    }

    public static readonly DependencyProperty ReferenceUnitFramesProperty = DependencyProperty.Register(nameof(ReferenceUnitFrames),
        typeof(IEnumerable<LayoutItem>), typeof(MachineSceneViewport), new PropertyMetadata(null, (d, _) =>
        {
            var viewport = (MachineSceneViewport)d;
            if (!viewport.IsInspectionCameraScene) viewport.ResetViewProjection();
            viewport.InvalidateScene();
        }));
    public IEnumerable<LayoutItem>? ReferenceUnitFrames
    {
        get => (IEnumerable<LayoutItem>?)GetValue(ReferenceUnitFramesProperty);
        set => SetValue(ReferenceUnitFramesProperty, value);
    }

    public static readonly DependencyProperty SelectedItemProperty =
        DependencyProperty.Register(
            nameof(SelectedItem),
            typeof(LayoutItem),
            typeof(MachineSceneViewport),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedItemChanged));

    public static readonly DependencyProperty IsDesignModeProperty =
        DependencyProperty.Register(
            nameof(IsDesignMode),
            typeof(bool),
            typeof(MachineSceneViewport),
            new PropertyMetadata(true, OnIsDesignModeChanged));

    public static readonly DependencyProperty IsPlacementMoveEnabledProperty = DependencyProperty.Register(
        nameof(IsPlacementMoveEnabled), typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(true, OnIsDesignModeChanged));

    public bool IsPlacementMoveEnabled
    {
        get => (bool)GetValue(IsPlacementMoveEnabledProperty);
        set => SetValue(IsPlacementMoveEnabledProperty, value);
    }

    public static readonly DependencyProperty IsObliqueViewProperty =
        DependencyProperty.Register(
            nameof(IsObliqueView),
            typeof(bool),
            typeof(MachineSceneViewport),
            new PropertyMetadata(true, OnIsObliqueViewChanged));

    public static readonly DependencyProperty UseEquipmentPresentationProperty = DependencyProperty.Register(
        nameof(UseEquipmentPresentation), typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false, OnEquipmentPresentationChanged));
    public static readonly DependencyProperty InspectionCameraIdProperty = DependencyProperty.Register(
        nameof(InspectionCameraId), typeof(string), typeof(MachineSceneViewport), new PropertyMetadata(null, (owner, _) =>
        {
            var viewport = (MachineSceneViewport)owner;
            viewport.ResetViewProjection();
            viewport.InvalidateScene();
        }));
    public string? InspectionCameraId
    {
        get => (string?)GetValue(InspectionCameraIdProperty);
        set => SetValue(InspectionCameraIdProperty, value);
    }
    private bool IsInspectionCameraScene => UseEquipmentPresentation && !string.IsNullOrEmpty(InspectionCameraId);
    private bool IsPresentationSelected(LayoutItem item) => IsInspectionCameraScene
        ? item.Kind == LayoutItemKind.Camera && item.BehaviorBindingId == InspectionCameraId : item.IsSelected;
    public static readonly DependencyProperty LabelHeaderElementProperty = DependencyProperty.Register(
        nameof(LabelHeaderElement), typeof(FrameworkElement), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));
    public static readonly DependencyProperty LabelFooterElementProperty = DependencyProperty.Register(
        nameof(LabelFooterElement), typeof(FrameworkElement), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));
    // 장면 위에 떠 있는 카드(실패 원인 카드 등)가 덮는 자리. 이름표와 선택 이름표가 이 사각형을 피해 놓인다.
    public static readonly DependencyProperty LabelObstacleElementProperty = DependencyProperty.Register(
        nameof(LabelObstacleElement), typeof(FrameworkElement), typeof(MachineSceneViewport), new PropertyMetadata(null, OnEquipmentPresentationChanged));

    public static readonly DependencyProperty EditGuidesProperty = DependencyProperty.Register(
        nameof(EditGuides), typeof(LayoutSceneGuides), typeof(MachineSceneViewport), new PropertyMetadata(null, OnLayoutGroupsChanged));

    public LayoutSceneGuides? EditGuides
    {
        get => (LayoutSceneGuides?)GetValue(EditGuidesProperty);
        set => SetValue(EditGuidesProperty, value);
    }

    public static readonly DependencyProperty LayoutGroupsProperty = DependencyProperty.Register(
        nameof(LayoutGroups), typeof(IReadOnlyList<LayoutGroupDefinition>), typeof(MachineSceneViewport), new PropertyMetadata(null, OnLayoutGroupsChanged));
    public static readonly DependencyProperty ActiveLayoutGroupIdProperty = DependencyProperty.Register(
        nameof(ActiveLayoutGroupId), typeof(string), typeof(MachineSceneViewport), new PropertyMetadata(null, OnLayoutGroupsChanged));

    public IReadOnlyList<LayoutGroupDefinition>? LayoutGroups
    {
        get => (IReadOnlyList<LayoutGroupDefinition>?)GetValue(LayoutGroupsProperty);
        set => SetValue(LayoutGroupsProperty, value);
    }
    public string? ActiveLayoutGroupId
    {
        get => (string?)GetValue(ActiveLayoutGroupIdProperty);
        set => SetValue(ActiveLayoutGroupIdProperty, value);
    }
    private static void OnLayoutGroupsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e) => ((MachineSceneViewport)element).InvalidateScene();

    public bool UseEquipmentPresentation
    {
        get => (bool)GetValue(UseEquipmentPresentationProperty);
        set => SetValue(UseEquipmentPresentationProperty, value);
    }

    public static readonly DependencyProperty UseApplicationThemeProperty = DependencyProperty.Register(
        nameof(UseApplicationTheme), typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false, OnUseApplicationThemeChanged));

    private static readonly DependencyPropertyKey IsApplicationDarkThemePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsApplicationDarkTheme), typeof(bool), typeof(MachineSceneViewport), new PropertyMetadata(false));

    public static readonly DependencyProperty IsApplicationDarkThemeProperty = IsApplicationDarkThemePropertyKey.DependencyProperty;

    public bool UseApplicationTheme
    {
        get => (bool)GetValue(UseApplicationThemeProperty);
        set => SetValue(UseApplicationThemeProperty, value);
    }

    public bool IsApplicationDarkTheme => (bool)GetValue(IsApplicationDarkThemeProperty);

    private static void OnUseApplicationThemeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        viewport.ObserveApplicationTheme();
        viewport.RefreshApplicationTheme();
    }

    // 모드 변경은 앱 테마를 따르는 주 장면만 받는다. 색상 팔레트 변경은 모든 장면이 받는다(시퀀스 편집의 작은 장면 포함):
    // 선택 윤곽(Ovl.teal-600) · 강조색(Accent.Primary · Accent.Soft)을 SceneRenderResources에 한 번 읽어 두므로 다시 읽고 다시 그린다.
    private void ObserveApplicationTheme()
    {
        OvlTheme.ModeChanged -= OnApplicationThemeChanged;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        if (!IsLoaded) return;
        if (UseApplicationTheme) OvlTheme.ModeChanged += OnApplicationThemeChanged;
        OvlTheme.PaletteChanged += OnPaletteChanged;
    }

    private void OnApplicationThemeChanged(object? sender, EventArgs e) => RefreshApplicationTheme();

    private void OnPaletteChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        _resources = SceneRenderResources.Create(this);
        _textCache.Clear();
        DrawGrid();
        InvalidateScene();
    }

    private void RefreshApplicationTheme()
    {
        SetValue(IsApplicationDarkThemePropertyKey, UseApplicationTheme && OvlTheme.Applied == OvlThemeMode.Dark);
        if (!UseApplicationTheme || !IsLoaded) return;
        _resources = SceneRenderResources.Create(this);
        _textCache.Clear();
        DrawGrid();
        InvalidateScene();
    }
    public FrameworkElement? LabelHeaderElement
    {
        get => (FrameworkElement?)GetValue(LabelHeaderElementProperty);
        set => SetValue(LabelHeaderElementProperty, value);
    }
    public FrameworkElement? LabelFooterElement
    {
        get => (FrameworkElement?)GetValue(LabelFooterElementProperty);
        set => SetValue(LabelFooterElementProperty, value);
    }
    public FrameworkElement? LabelObstacleElement
    {
        get => (FrameworkElement?)GetValue(LabelObstacleElementProperty);
        set => SetValue(LabelObstacleElementProperty, value);
    }

    private static void OnEquipmentPresentationChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)element;
        viewport.OnLabelOverlayLayoutUpdated(null, EventArgs.Empty);
        viewport.DrawGrid();
        viewport.InvalidateScene();
    }

    public static readonly DependencyProperty LabelOverlayElementProperty = DependencyProperty.RegisterAttached(
        "LabelOverlayElement", typeof(FrameworkElement), typeof(MachineSceneViewport),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, OnLabelOverlayElementChanged));

    public static FrameworkElement? GetLabelOverlayElement(DependencyObject element) =>
        (FrameworkElement?)element.GetValue(LabelOverlayElementProperty);

    public static void SetLabelOverlayElement(DependencyObject element, FrameworkElement? value) =>
        element.SetValue(LabelOverlayElementProperty, value);

    public IEnumerable<LayoutItem>? ItemsSource
    {
        get => (IEnumerable<LayoutItem>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public SceneSnapshotStore? SnapshotSource
    {
        get => (SceneSnapshotStore?)GetValue(SnapshotSourceProperty);
        set => SetValue(SnapshotSourceProperty, value);
    }

    // 선택한 검증 항목(TC)이 가리키는 장치 id(= LayoutItem.Id). 값이 바뀌어 null이 아니면 그 장치에 빨간 광채 맥동(시안 모션 #34)을 시작한다.
    public static readonly DependencyProperty LinkedDeviceIdProperty = DependencyProperty.Register(
        nameof(LinkedDeviceId), typeof(string), typeof(MachineSceneViewport), new PropertyMetadata(null, OnLinkedDeviceIdChanged));

    public string? LinkedDeviceId
    {
        get => (string?)GetValue(LinkedDeviceIdProperty);
        set => SetValue(LinkedDeviceIdProperty, value);
    }

    private static void OnLinkedDeviceIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        viewport._pulseStartSeconds = e.NewValue is null ? null : SceneMotionClock.Seconds;
        viewport.InvalidateScene();
    }

    public LayoutItem? SelectedItem
    {
        get => (LayoutItem?)GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    public bool IsDesignMode
    {
        get => (bool)GetValue(IsDesignModeProperty);
        set => SetValue(IsDesignModeProperty, value);
    }

    public bool IsObliqueView
    {
        get => (bool)GetValue(IsObliqueViewProperty);
        set => SetValue(IsObliqueViewProperty, value);
    }

    internal double LastFormattedTextPixelsPerDip { get; private set; }
    internal Rect? LastRenderedSelectedLabelBounds { get; private set; }
    internal bool? LastRenderedGripperValue { get; private set; }
    internal string? LastRenderedGripperText { get; private set; }
    internal PickPlaceWorkpieceSnapshot? LastRenderedWorkpiece { get; private set; }
    internal string? LastRenderedWorkpieceText { get; private set; }
    internal WaferHandlerOwnershipState? LastRenderedTransferOwnershipState { get; private set; }
    internal string? LastRenderedTransferOwnershipText { get; private set; }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Left && PressViewButton(e.ChangedButton, e.GetPosition(this))) e.Handled = true;
    }

    // 마우스 처리의 본체(OnMouse* 처리기는 위치만 넘긴다). 시험이 가짜 마우스 없이 같은 경로를 부른다.
    // 장비 배치 3D 뷰포트(MachineScene3DViewport.PressButton)와 같은 배치다: 가운데 끌기는 화면 이동, 오른쪽 끌기는 회전이다.
    // 회전할 수 없는 보기(CanOrbitView 아님: 평면 보기 · 장비 표현)에서는 오른쪽 끌기도 화면 이동이다(예전에는 아무 변화가 없었다).
    internal bool PressViewButton(MouseButton button, Point point)
    {
        if (IsFollowEnabled || button is not (MouseButton.Middle or MouseButton.Right) ||
            _pointerGesture != PointerGesture.None ||
            CreateCurrentProjection() is not { } projection)
        {
            return false;
        }

        StopFollowing();
        Focus();
        _gestureStart = point;
        _gestureProjection = projection;
        _gestureModifiers = ModifierKeys.None;
        _gestureButton = button;
        _pointerGesture = button == MouseButton.Right && CanOrbitView ? PointerGesture.Orbiting : PointerGesture.Panning;
        Cursor = Cursors.ScrollAll;
        CaptureMouse();
        return true;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        UpdateLibraryDrag(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        UpdateLibraryDrag(e);
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        ClearLibraryDropPreview();
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        var item = GetLibraryItem(e.Data);
        var point = e.GetPosition(this);
        ClearLibraryDropPreview();
        if (item is null || !RequestLibraryComponentDrop(item.Kind, point, GetPaletteCard(e.Data)))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    // R159 [장면에서 고르기]. 편집기(LayoutComponentEditorViewModel)가 만든 세션이 있으면 후보 윤곽 · 흐림 · 안내를 그리고 클릭을 세션으로 넘긴다.
    public static readonly DependencyProperty PickSessionProperty = DependencyProperty.Register(
        nameof(PickSession), typeof(ScenePickSession), typeof(MachineSceneViewport), new PropertyMetadata(null, OnPickSessionChanged));

    public ScenePickSession? PickSession
    {
        get => (ScenePickSession?)GetValue(PickSessionProperty);
        set => SetValue(PickSessionProperty, value);
    }

    private System.Windows.Controls.Primitives.Popup? _pickMenu;

    private static void OnPickSessionChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)element;
        if (e.OldValue is ScenePickSession old)
        {
            old.Changed -= viewport.OnPickSessionStateChanged;
            viewport.ClearValue(ToolTipProperty);
        }
        viewport.ClosePickMenu();
        System.Windows.Automation.AutomationProperties.SetHelpText(viewport, (e.NewValue as ScenePickSession)?.Hint ?? string.Empty);
        if (e.NewValue is ScenePickSession session)
        {
            session.Changed += viewport.OnPickSessionStateChanged;
            viewport.Focus();
        }
        viewport.InvalidateScene();
    }

    private void OnPickSessionStateChanged() { if (PickSession?.MenuOptions is null) ClosePickMenu(); InvalidateScene(); }

    private void ClosePickMenu()
    {
        if (_pickMenu is null) return;
        var menu = _pickMenu;
        _pickMenu = null;
        menu.IsOpen = false;
    }

    private Dictionary<string, Rect> GetPickBounds()
    {
        var result = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var authored = GetAuthoredItems();
        if (authored.Length == 0 || ActualWidth < 1 || ActualHeight < 1) return result;
        var geometry = CreateRenderItems(authored, SnapshotSource?.Latest);
        var projection = CreateProjection(geometry);
        foreach (var item in geometry)
        {
            var bounds = GetBoxScreenBounds(item, projection);
            bounds.Inflate(4, 4);
            result[item.Item.Component?.Id ?? item.Item.Id] = bounds;
        }
        return result;
    }

    // 고르기 오버레이와 선택 윤곽이 같은 화면 상자를 쓴다(장비 표현은 바닥~윗면 전체, 평면은 회전 반영 외접 사각).
    private Rect GetBoxScreenBounds(LayoutRenderItem item, SceneViewportProjection projection)
    {
        if (!UseEquipmentPresentation) return GetScreenBounds(item, projection);
        if (IsInspectionCameraScene && item.Item.Kind == LayoutItemKind.Camera)
            return Bounds(GetInspectionCameraAssembly(item, _renderedGeometry ?? []).SelectMany(g => g.GetFootprintCorners().SelectMany(p => new[]
                { projection.ToScreen(p.X, p.Y, g.BaseElevation), projection.ToScreen(p.X, p.Y, g.BaseElevation + g.VerticalHeight) })).ToArray());
        var g = GetEquipmentSceneGeometry(item);
        return Bounds(g.GetFootprintCorners().SelectMany(corner => new[] { projection.ToScreen(corner.X, corner.Y, g.BaseElevation), projection.ToScreen(corner.X, corner.Y, g.BaseElevation + g.VerticalHeight) }).ToArray());
    }

    // 후보를 누르면 저장(신호가 둘 이상이면 목록), 후보가 아니면 안내만 한다. 빈 곳 클릭은 아무 일도 없다.
    // shortcut: 후보 판정은 화면 위 사각 영역(HitTestItem의 면 단위 판정 아님), 겹치면 후보를 먼저 잡는다. 영역이 어긋나 보이면 면 단위 판정으로 바꾼다.
    private bool TryHandlePickClick(Point point)
    {
        if (PickSession is not { } session) return false;
        if (!session.IsValid) { session.Cancel(); return false; }
        ClosePickMenu();
        var hit = PickTarget(session, point);
        if (hit is null) return true;
        var name = GetAuthoredItems().FirstOrDefault(item => (item.Component?.Id ?? item.Id) == hit)?.Name ?? hit;
        if (session.Click(hit, name) == ScenePickClickResult.MenuOpened) ShowPickMenu(session, point);
        return true;
    }

    private string? PickTarget(ScenePickSession session, Point point) =>
        GetPickBounds().Where(pair => pair.Value.Contains(point) && pair.Key != session.SubjectId).Select(pair => pair.Key)
            .OrderByDescending(session.IsCandidate).FirstOrDefault();

    private void ShowPickMenu(ScenePickSession session, Point point)
    {
        if (session.MenuOptions is not { } options) return;
        var panel = new System.Windows.Controls.StackPanel { MinWidth = 160 };
        var title = new System.Windows.Controls.TextBlock { Text = session.MenuTitle, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 6, 8, 4) };
        title.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Ovl.text");
        panel.Children.Add(title);
        System.Windows.Controls.Button? first = null;
        foreach (var option in options)
        {
            var button = new System.Windows.Controls.Button { Content = option.DisplayName, FontSize = 12, MinHeight = 26, Padding = new Thickness(8, 2, 8, 2), HorizontalContentAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(0) };
            button.SetResourceReference(StyleProperty, "Ovl.Button.Small");
            System.Windows.Automation.AutomationProperties.SetName(button, option.DisplayName);
            var value = option.Id;
            button.Click += (_, _) => { ClosePickMenu(); session.Choose(value); };
            panel.Children.Add(button);
            first ??= button;
        }
        var border = new System.Windows.Controls.Border { BorderThickness = new Thickness(1), Child = panel, Padding = new Thickness(0, 0, 0, 4) };
        border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Ovl.panel");
        border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Ovl.line");
        System.Windows.Automation.AutomationProperties.SetName(border, session.MenuTitle);
        // Esc는 목록만 닫는다(고르기는 유지). 바깥 클릭도 StaysOpen=False라 목록만 닫힌다.
        border.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            session.CloseMenu();
            Focus();
        };
        _pickMenu = new System.Windows.Controls.Primitives.Popup
        {
            Child = border, PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, StaysOpen = false,
            HorizontalOffset = Math.Max(0, Math.Min(point.X + 8, ActualWidth - 200)),
            VerticalOffset = Math.Max(0, Math.Min(point.Y + 8, ActualHeight - 40 - 26 * options.Count))
        };
        var popup = _pickMenu;
        // 바깥 클릭으로 닫힌 경우(ClosePickMenu를 거치지 않음)는 목록 상태만 접고 고르기는 유지한다. 닫히면 항상 뷰포트로 포커스가 돌아온다.
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_pickMenu, popup)) { _pickMenu = null; session.CloseMenu(); }
            Focus();
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => first?.Focus());
        popup.IsOpen = true;
    }

    private void DrawPickOverlay(DrawingContext context)
    {
        if (PickSession is not { } session) return;
        if (!session.IsValid) { Dispatcher.BeginInvoke(session.Cancel); return; }
        DrawPickCandidates(this, context, session, GetPickBounds());
    }

    internal static void DrawPickCandidates(FrameworkElement viewport, DrawingContext context, ScenePickSession session,
        IReadOnlyDictionary<string, Rect> bounds)
    {
        // Projected device rectangles overlap. Dim the background once and leave every candidate unobscured.
        var background = new GeometryGroup { FillRule = FillRule.Nonzero };
        var visible = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var (id, rect) in bounds)
        {
            if (rect.IsEmpty) continue;
            var group = id == session.SubjectId || session.IsCandidate(id) ? visible : background;
            group.Children.Add(new RectangleGeometry(rect));
        }
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var accent = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        context.PushOpacity(0.72);
        context.DrawGeometry(ink, null, new CombinedGeometry(GeometryCombineMode.Exclude, background, visible));
        context.Pop();
        var under = new Pen(panel, 5);
        var line = new Pen(accent, 2.5);
        foreach (var id in session.CandidateIds)
        {
            if (!bounds.TryGetValue(id, out var rect) || rect.IsEmpty) continue;
            context.DrawRectangle(null, under, rect);
            context.DrawRectangle(null, line, rect);
        }
        if (session.CurrentComponentId is { } current && bounds.TryGetValue(current, out var currentRect))
            DrawCurrentPickMarker(viewport, context, currentRect);
    }

    internal static void DrawCurrentPickMarker(FrameworkElement viewport, DrawingContext context, Rect rect)
    {
        var visible = new Rect(0, 0, viewport.ActualWidth, viewport.ActualHeight);
        if (!visible.IntersectsWith(rect)) return;
        var panel = viewport.TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        var ink = viewport.TryFindResource("Ovl.ink") as Brush ?? Brushes.Black;
        var accent = viewport.TryFindResource("Ovl.teal-700") as Brush ?? Brushes.Teal;
        var outline = new Pen(accent, 1.5);
        rect.Inflate(5, 5);
        context.DrawRectangle(null, new Pen(panel, 3.5), rect);
        context.DrawRectangle(null, outline, rect);

        var text = new FormattedText(OpenVisionLanguageService.T("Revision.After"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Common.ThemeTypeface.Get(viewport, "Ovl.FontWeight.Strong"), 11, ink, VisualTreeHelper.GetDpi(viewport).PixelsPerDip);
        var width = text.Width + 10;
        var height = text.Height + 4;
        var label = new Rect(Math.Clamp(rect.Left, 0, Math.Max(0, visible.Width - width)),
            Math.Clamp(rect.Top - height, 0, Math.Max(0, visible.Height - height)), width, height);
        context.DrawRoundedRectangle(panel, outline, label, 3, 3);
        context.DrawText(text, label.TopLeft + new Vector(5, 2));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (PressLeftButton(e.GetPosition(this), Keyboard.Modifiers, e.ClickCount)) e.Handled = true;
    }

    /// <summary>
    /// 왼쪽 누름. 장비 배치 3D 뷰포트와 같은 배치다: 빈 곳이나 옮길 수 없는 장치 위 끌기는 시점 회전(<see cref="CanOrbitView"/>가 아니면 화면 이동),
    /// Shift+끌기는 화면 이동, 움직이지 않은 클릭은 그 장치 고르기(빈 곳이면 선택 해제), 두 번 누르기는 기본 시점 맞춤이다.
    /// 장치 끌어 옮기기는 옮기기를 받는 편집 화면(<see cref="CanMovePlacement"/>)에서만 한다.
    /// </summary>
    internal bool PressLeftButton(Point point, ModifierKeys modifiers, int clickCount = 1)
    {
        _browsePickToObserve = null;
        if (_pointerGesture != PointerGesture.None)
        {
            return false;
        }
        Focus();
        if (TryHandlePickClick(point))
        {
            return true;
        }
        if (clickCount == 2 && !IsFollowEnabled && CreateCurrentProjection() is not null)
        {
            ResetCamera();
            return true;
        }
        if (TryStartShiftPan(point, modifiers))
        {
            Cursor = Cursors.ScrollAll;
            CaptureMouse();
            return true;
        }
        var transformHandle = HitTestTransformHandle(point);
        if (transformHandle is not null)
        {
            _gestureStart = point;
            _gestureProjection = CreateCurrentProjection();
            _gestureElevation = GetSelectionReferenceElevation();
            _transformHandle = transformHandle;
            _pointerGesture = PointerGesture.Transforming;
            Cursor = GetTransformCursor(transformHandle.Value);
            TransformRequested?.Invoke(
                this,
                new MachineSceneTransformRequestedEventArgs(
                    MachineSceneMoveAction.Begin,
                    transformHandle.Value,
                    default,
                    modifiers));
            CaptureMouse();
            return true;
        }

        if (TryBeginBrowsePick(point, modifiers))
        {
            if (_pointerGesture == PointerGesture.PendingOrbit) CaptureMouse();
            return true;
        }

        var item = HitTestItem(point, SnapshotSource?.Latest);
        var canMove = CanMovePlacement;
        var selectionModifiers = UseEquipmentPresentation && IsPlacementMoveEnabled ? ModifierKeys.Control | ModifierKeys.Alt : ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt;
        if (item is not null && (modifiers & selectionModifiers) != 0)
        {
            RequestExtendedSelectionAt(point, modifiers);
            bool singleDeviceDrag = UseEquipmentPresentation && canMove
                && (modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) == ModifierKeys.Alt
                && (item.IsSelected || ReferenceEquals(SelectedItem, item))
                && !GetAuthoredItems().Where(candidate => candidate.IsSelected).Skip(1).Any();
            if (!singleDeviceDrag)
            {
                return true;
            }
        }

        _gestureStart = point;
        _gestureModifiers = modifiers;
        _gestureProjection = CreateCurrentProjection();
        _gestureButton = MouseButton.Left;
        if (item is not null && canMove)
        {
            if (!item.IsSelected) SelectSceneItem(item);
            _pressedItem = item;
            _pointerGesture = PointerGesture.PendingMove;
        }
        else if (item is null && !(UseEquipmentPresentation && modifiers == ModifierKeys.None))
        {
            _pointerGesture = PointerGesture.PendingMarquee;
        }
        else
        {
            // 옮기기를 받지 않는 장면(시퀀스 편집 등)의 장치 위 끌기도 시점을 움직인다. 고르기는 움직이지 않고 놓을 때 한다.
            _pressedItem = item;
            _pointerGesture = PointerGesture.PendingOrbit;
        }
        CaptureMouse();
        return true;
    }

    // 장치 끌어 옮기기 · 변형 핸들 · 방향키 옮기기는 편집 화면이 옮기기를 받는 뷰(MoveRequested 구독자 있음)에서만 한다.
    // 시퀀스 편집 · 검증 조건 장면은 옮기기 명령을 연결하지 않으므로 장치 위 끌기도 시점 조작이다(3D 뷰포트 TryPressPart와 같은 규칙).
    private bool CanMovePlacement => IsDesignMode && IsPlacementMoveEnabled && MoveRequested is not null;

    // 시점 회전은 기울인 보기의 일반 투영에서만 된다. 장비 표현(시퀀스 편집 · 검증 조건 · 2D 장비 배치)은 시안 모양의 고정 사투영이라
    // SceneViewportProjection.OrbitAt이 투영을 그대로 돌려준다(예전에는 이 때문에 회전 끌기가 아무 변화 없이 끝났다). 그런 장면과 평면 보기에서는 같은 끌기가 화면 이동이다.
    private bool CanOrbitView => IsObliqueView && !UseEquipmentPresentation;

    public static readonly DependencyProperty SceneItemSelectionCommandProperty = DependencyProperty.Register(
        nameof(SceneItemSelectionCommand), typeof(ICommand), typeof(MachineSceneViewport));

    public ICommand? SceneItemSelectionCommand
    {
        get => (ICommand?)GetValue(SceneItemSelectionCommandProperty);
        set => SetValue(SceneItemSelectionCommandProperty, value);
    }

    private void SelectSceneItem(LayoutItem? item)
    {
        if (item is not null && SceneItemSelectionCommand is { } command && command.CanExecute(item))
            command.Execute(item);
        else
            SetCurrentValue(SelectedItemProperty, item);
    }

    internal bool TryBeginBrowsePick(Point point, ModifierKeys modifiers)
    {
        _browsePickToObserve = null;
        if (IsDesignMode && CreateCurrentProjection() is not { CanMapToWorld: false }) return false;
        var item = HitTestItem(point, SnapshotSource?.Latest);
        // 평면 보기도 끌기를 받는다: 기다리다가 끌기 거리를 넘으면 회전할 수 있는 보기는 회전, 아니면 화면 이동이 된다(MovePointer).
        // 실행 따라보기 장면(IsFollowEnabled)의 평면 보기는 끌기가 없다(사용자 결정 2026-12-03, R40SimulationFollowTests).
        if ((IsObliqueView || !IsFollowEnabled) && (!IsFollowEnabled || item is null) && CreateCurrentProjection() is { } camera)
        {
            _gestureStart = point;
            _gestureProjection = camera;
            _gestureButton = MouseButton.Left;
            _pressedItem = item;
            _pointerGesture = PointerGesture.PendingOrbit;
            Cursor = Cursors.ScrollAll;
        }
        else if (!IsFollowEnabled || item is not null) SelectSceneItem(item);

        if (!IsDesignMode && item is not null && modifiers == ModifierKeys.None && BrowsePickCompletedCommand is not null)
            _browsePickToObserve = (item, point);
        return true;
    }

    internal bool TryCompletePendingBrowsePick(Point point, ModifierKeys modifiers)
    {
        bool pendingOrbit = _pointerGesture == PointerGesture.PendingOrbit;
        var observed = _browsePickToObserve;
        if (!pendingOrbit && observed is null) return false;

        // A click that did not become an orbit/pan selects on release (empty space clears the selection).
        if (pendingOrbit && (!IsFollowEnabled || _pressedItem is not null)) SelectSceneItem(_pressedItem);
        ResetPointerGesture(releaseMouse: true);
        if (observed is { } pick && modifiers == ModifierKeys.None && !PastBrowseDragThreshold(point - pick.Start) &&
            new Rect(RenderSize).Contains(point) && ReferenceEquals(SelectedItem, pick.Item) &&
            BrowsePickCompletedCommand is { } command && command.CanExecute(pick.Item))
        {
            command.Execute(pick.Item);
        }
        return true;
    }

    private static bool PastBrowseDragThreshold(Vector delta) =>
        Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _browsePickToObserve = null;
        CancelOutsideLineDrag(e.GetPosition(this));
    }

    private bool CancelOutsideLineDrag(Point point) =>
        IsLineAlignmentActive && _pointerGesture is PointerGesture.Moving or PointerGesture.PendingMove &&
        _pressedItem?.Kind == LayoutItemKind.Conveyor && !new Rect(RenderSize).Contains(point) && TryHandleEscape();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (PickSession is { } session)
        {
            var text = session.Preview(PickTarget(session, e.GetPosition(this)));
            if (!Equals(ToolTip, text)) ToolTip = text;
        }
        if (MovePointer(e.GetPosition(this), e.LeftButton, e.MiddleButton, e.RightButton)) e.Handled = true;
    }

    internal bool MovePointer(Point point, MouseButtonState left, MouseButtonState middle = MouseButtonState.Released, MouseButtonState right = MouseButtonState.Released)
    {
        if (CancelOutsideLineDrag(point)) return true;
        if (_browsePickToObserve is { } pick && PastBrowseDragThreshold(point - pick.Start))
            _browsePickToObserve = null;

        if (_pointerGesture == PointerGesture.PendingOrbit)
        {
            if (left != MouseButtonState.Pressed || !PastBrowseDragThreshold(point - _gestureStart)) return false;
            _browsePickToObserve = null;
            _pointerGesture = CanOrbitView ? PointerGesture.Orbiting : PointerGesture.Panning;
        }
        if (_pointerGesture is PointerGesture.Orbiting or PointerGesture.Panning)
        {
            var held = _gestureButton switch
            {
                MouseButton.Middle => middle,
                MouseButton.Right => right,
                _ => left
            } == MouseButtonState.Pressed;
            if (!held) return false;
            if (_pointerGesture == PointerGesture.Orbiting) UpdateOrbit(point);
            else UpdatePan(point);
            return true;
        }

        if (_pointerGesture == PointerGesture.None)
        {
            Cursor = HitTestTransformHandle(point) is { } handle
                ? GetTransformCursor(handle)
                : null;
            return false;
        }

        if (left != MouseButtonState.Pressed)
        {
            return false;
        }

        if (_pointerGesture == PointerGesture.Transforming)
        {
            UpdateTransform(point);
            return true;
        }
        if (_pointerGesture == PointerGesture.PendingMove &&
            !IsPastDragStart(point - _gestureStart))
        {
            return false;
        }
        if (_pointerGesture == PointerGesture.PendingMarquee &&
            (!PastBrowseDragThreshold(point - _gestureStart) || UseEquipmentPresentation && _gestureModifiers != ModifierKeys.Control))
        {
            return false;
        }

        if (_pointerGesture == PointerGesture.PendingMove)
        {
            _pointerGesture = PointerGesture.Moving;
            Cursor = Cursors.SizeAll;
            MoveRequested?.Invoke(
                this,
                new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Begin, default));
        }
        else if (_pointerGesture == PointerGesture.PendingMarquee)
        {
            _pointerGesture = PointerGesture.Marquee;
            Cursor = Cursors.Cross;
        }

        if (_pointerGesture == PointerGesture.Moving && _gestureProjection is { Scale: > 0 } projection)
        {
            MoveRequested?.Invoke(
                this,
                new MachineSceneMoveRequestedEventArgs(
                    MachineSceneMoveAction.Update,
                    ComputeMoveDelta(projection, point - _gestureStart)));
        }
        else if (_pointerGesture == PointerGesture.Marquee)
        {
            _marqueeBounds = NormalizeRect(_gestureStart, point);
            InvalidateScene();
        }
        return true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseLeftButton(e.GetPosition(this), Keyboard.Modifiers);
        e.Handled = true;
    }

    internal void ReleaseLeftButton(Point point, ModifierKeys modifiers)
    {
        if (CancelOutsideLineDrag(point)) return;
        if (TryCompletePendingBrowsePick(point, modifiers))
        {
            return;
        }
        // 오른쪽 · 가운데 단추가 이끄는 회전 · 화면 이동은 그 단추를 놓을 때 끝난다.
        if (_pointerGesture is PointerGesture.Orbiting or PointerGesture.Panning && _gestureButton != MouseButton.Left)
        {
            return;
        }

        switch (_pointerGesture)
        {
            case PointerGesture.Panning:
                UpdatePan(point);
                break;
            case PointerGesture.Orbiting:
                UpdateOrbit(point);
                break;
            case PointerGesture.PendingMove:
                if ((_gestureModifiers & ModifierKeys.Alt) == 0) SelectSceneItem(_pressedItem);
                break;
            case PointerGesture.Moving:
                UpdateMove(point);
                MoveRequested?.Invoke(
                    this,
                    new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Commit, default));
                break;
            case PointerGesture.PendingMarquee:
                if ((_gestureModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0
                    && (!UseEquipmentPresentation || !PastBrowseDragThreshold(point - _gestureStart)))
                {
                    SetCurrentValue(SelectedItemProperty, null);
                }
                break;
            case PointerGesture.Marquee:
                _marqueeBounds = NormalizeRect(_gestureStart, point);
                RaiseMarqueeSelection(_marqueeBounds.Value, _gestureModifiers);
                break;
            case PointerGesture.Transforming:
                UpdateTransform(point);
                RaiseTransform(MachineSceneMoveAction.Commit, point);
                break;
        }

        ResetPointerGesture(releaseMouse: true);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Left && ReleaseViewButton(e.ChangedButton, e.GetPosition(this))) e.Handled = true;
    }

    internal bool ReleaseViewButton(MouseButton button, Point point)
    {
        if (button != _gestureButton || _pointerGesture is not (PointerGesture.Orbiting or PointerGesture.Panning))
        {
            return false;
        }

        if (_pointerGesture == PointerGesture.Orbiting) UpdateOrbit(point);
        else UpdatePan(point);
        ResetPointerGesture(releaseMouse: true);
        return true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (WheelZoom(e.GetPosition(this), e.Delta)) e.Handled = true;
    }

    // 휠은 포인터 자리를 중심으로 확대 · 축소한다(장비 배치 3D 뷰포트와 같음).
    internal bool WheelZoom(Point point, int delta)
    {
        if (delta != 0 && new Rect(RenderSize).Contains(point) && CycleLineAnchor(delta < 0)) return true;
        if (_pointerGesture != PointerGesture.None)
        {
            return false;
        }

        var zoomFactor = IsFollowEnabled ? Math.Exp(Math.Clamp(delta, -240, 240) * .002) : Math.Pow(1.12, delta / 120d);
        return ZoomBy(point, zoomFactor);
    }

    private bool CycleLineAnchor(bool next)
    {
        if (LinePreview is not { Choices.Length: > 1 } || PickSession is not null ||
            _pointerGesture is not (PointerGesture.None or PointerGesture.PendingMove or PointerGesture.Moving)) return false;
        MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(
            next ? MachineSceneMoveAction.NextLineAnchor : MachineSceneMoveAction.PreviousLineAnchor, default));
        return true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_pointerGesture == PointerGesture.Moving)
        {
            MoveRequested?.Invoke(
                this,
                new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Cancel, default));
        }
        else if (_pointerGesture == PointerGesture.Transforming)
        {
            RaiseTransform(MachineSceneMoveAction.Cancel, default);
        }
        ResetPointerGesture(releaseMouse: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && TryHandleEscape())
        {
            e.Handled = true;
            return;
        }
        if (!e.Handled && IsKeyboardFocused && _pointerGesture == PointerGesture.None)
        {
            var cameraKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!IsFollowEnabled && Keyboard.Modifiers == ModifierKeys.Alt && OrbitBy(cameraKey switch
            {
                Key.Left => new Vector(-60, 0), Key.Right => new Vector(60, 0),
                Key.Up => new Vector(0, -40), Key.Down => new Vector(0, 40), _ => default
            }))
            {
                e.Handled = true;
                return;
            }
            if (!IsFollowEnabled && Keyboard.Modifiers == ModifierKeys.Control && PanBy(cameraKey switch
            {
                Key.Left => new Vector(-30, 0), Key.Right => new Vector(30, 0),
                Key.Up => new Vector(0, -30), Key.Down => new Vector(0, 30), _ => default
            }))
            {
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.F or Key.Home)
            {
                if (e.Key == Key.Home) ResetCamera();
                else if (IsFollowEnabled) FitSelection();
                else FitToLayout();
                e.Handled = true;
                return;
            }
        }
        if (!e.Handled && RequestKeyboardMove(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
    }

    // spec5:652 Esc 순서: 신호 목록만 닫기 → 고르기 취소(선택 그대로) → 끌기 · 회전 취소 → 선택 해제. 처리했으면 true.
    // 뷰포트 키 입력(OnKeyDown)과 창 단위 Esc(ShellKeyboardCommandBehavior, 뷰포트에 포커스가 없을 때)가 같이 쓴다. 입력란 · 셀렉트 · 모달 양보는 호출한 쪽에서 판단한다.
    internal bool TryHandleEscape()
    {
        _browsePickToObserve = null;
        if (PickSession is { } picking)
        {
            if (_pickMenu is not null) { picking.CloseMenu(); Focus(); }
            else picking.Cancel();
            return true;
        }
        if (_pointerGesture == PointerGesture.None && LinePreview is not null)
        {
            MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Cancel, default));
            return true;
        }
        if (_pointerGesture == PointerGesture.None)
        {
            if (IsFollowEnabled || SelectedItem is null) return false;
            SetCurrentValue(SelectedItemProperty, null);
            return true;
        }

        if (_pointerGesture == PointerGesture.Moving)
        {
            MoveRequested?.Invoke(
                this,
                new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Cancel, default));
        }
        else if (_pointerGesture == PointerGesture.Transforming)
        {
            RaiseTransform(MachineSceneMoveAction.Cancel, default);
        }
        else if (!UseEquipmentPresentation && _pointerGesture is (PointerGesture.Panning or PointerGesture.Orbiting))
        {
            NoteUserView();
            _viewProjection = _gestureProjection;
            _cameraYaw = _viewProjection?.YawDegrees ?? _cameraYaw;
            _cameraPitch = _viewProjection?.PitchDegrees ?? _cameraPitch;
            DrawGrid();
        }
        ResetPointerGesture(releaseMouse: true);
        return true;
    }

    // 끄는 중 Shift: 시작점에서 더 많이 움직인 축(X 또는 Y)으로만 움직인다(spec5:633). 같으면 X.
    private static Vector ConstrainToDominantAxis(Vector delta) =>
        (Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? delta
        : Math.Abs(delta.X) >= Math.Abs(delta.Y) ? new Vector(delta.X, 0) : new Vector(0, delta.Y);

    // 화면 이동량 → 바닥 평면 이동량(Shift 축 고정 → 1/5 mm 반올림). 안내선 축도 여기서 정한다(spec5:632·633).
    private Vector ComputeMoveDelta(SceneViewportProjection projection, Vector screenDelta)
    {
        var delta = ConstrainToDominantAxis(projection.ToWorldDelta(screenDelta));
        var guide = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? (bool?)(delta.Y == 0) : null;
        if (guide != _shiftGuideAlongX)
        {
            _shiftGuideAlongX = guide;
            InvalidateScene();
        }
        var isTopView = !projection.IsObliqueView;
        return new Vector(
            SceneViewportProjection.RoundDragDelta(delta.X, isTopView),
            SceneViewportProjection.RoundDragDelta(delta.Y, isTopView));
    }

    internal bool RequestKeyboardMove(Key key, ModifierKeys modifiers)
    {
        if (IsKeyboardFocused && modifiers == ModifierKeys.None && key is Key.PageDown or Key.PageUp)
            return CycleLineAnchor(key == Key.PageDown);
        if (!IsKeyboardFocused || !CanMovePlacement || _pointerGesture != PointerGesture.None ||
            SelectedItem?.IsSelected != true || SelectedItem.Component is null ||
            (modifiers & ~ModifierKeys.Shift) != ModifierKeys.None)
        {
            return false;
        }

        var multiplier = modifiers.HasFlag(ModifierKeys.Shift) ? 10d : 1d;
        var screen = key switch
        {
            Key.Left => new Vector(-1, 0),
            Key.Right => new Vector(1, 0),
            Key.Up => new Vector(0, -1),
            Key.Down => new Vector(0, 1),
            _ => default
        };
        if (screen == default) return false;
        // Delta는 월드 축 단위 방향 × 배수다. 격자 스냅 값 곱하기는 SceneViewportInteractionWorkflow가 한다.
        var projection = CreateCurrentProjection();
        var origin = projection?.ToScreen(0, 0) ?? default;
        var xAxis = projection?.ToScreen(1, 0) - origin ?? new Vector(1, 0);
        var yAxis = projection?.ToScreen(0, 1) - origin ?? new Vector(0, 1);
        var (axisX, axisY) = SceneViewportInteractionWorkflow.ResolveArrowAxis(screen.X, screen.Y, (xAxis.X, xAxis.Y), (yAxis.X, yAxis.Y));
        var delta = new Vector(axisX * multiplier, axisY * multiplier);
        MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.MoveBy, delta));
        return true;
    }

    internal double ZoomFactor => _zoomFactor;
    internal SceneViewportProjection? CurrentViewProjection => CreateCurrentProjection();
    internal double ViewYawDegrees => CreateCurrentProjection()?.YawDegrees ?? SceneViewportProjection.DefaultYawDegrees;
    internal double ViewPitchDegrees => CreateCurrentProjection()?.PitchDegrees ?? SceneViewportProjection.DefaultPitchDegrees;

    internal bool OrbitBy(Vector delta)
    {
        if (!IsObliqueView || delta == default || !double.IsFinite(delta.X) || !double.IsFinite(delta.Y) || CreateCurrentProjection() is not { } projection) return false;
        NoteUserView();
        StopFollowing();
        _viewProjection = OrbitProjection(projection, delta);
        _cameraYaw = _viewProjection.Value.YawDegrees;
        _cameraPitch = _viewProjection.Value.PitchDegrees;
        DrawGrid();
        InvalidateScene();
        return true;
    }

    private void BeginRunView()
    {
        _runStartView = (_viewProjection, _zoomFactor, _cameraYaw, _cameraPitch, RenderSize);
        _userViewDuringRun = false;
    }

    // 실행 중 보기를 바꾼 것이 사용자 조작(회전 · 이동 · 확대 · 맞춤 · 따라보기 · 보기 전환)이면 그대로 둔다. 자동으로 바뀐 보기만 실행 전 값으로 되돌린다.
    // 크기가 바뀌었으면 그 크기에서 다시 맞춘다(크기 변경은 원래도 맞춤을 다시 한다).
    private void EndRunView()
    {
        if (_runStartView is not { } start) return;
        _runStartView = null;
        if (_userViewDuringRun || (_viewProjection, _zoomFactor, _cameraYaw, _cameraPitch, RenderSize) == start) return;
        if (start.Size != RenderSize) ResetViewProjection();
        else (_viewProjection, _zoomFactor, _cameraYaw, _cameraPitch) = (start.Projection, start.Zoom, start.Yaw, start.Pitch);
        DrawGrid();
        InvalidateScene();
    }

    private void NoteUserView()
    {
        if (_runStartView is not null) _userViewDuringRun = true;
    }

    internal void ResetCamera()
    {
        NoteUserView();
        _cameraYaw = SceneViewportProjection.DefaultYawDegrees;
        _cameraPitch = SceneViewportProjection.DefaultPitchDegrees;
        _viewProjection = null;
        FitToLayout();
    }

    internal bool ZoomAt(Point anchor, int wheelDelta) =>
        ZoomBy(anchor, Math.Pow(IsFollowEnabled ? 1.2 : 1.12, wheelDelta / 120d));

    private bool ZoomBy(Point anchor, double multiplier)
    {
        if (multiplier == 1 || CreateCurrentProjection() is not { } projection)
        {
            return false;
        }

        var targetZoom = Math.Clamp(
            _zoomFactor * multiplier,
            IsFollowEnabled ? 0.4 : 0.25,
            IsFollowEnabled ? 3 : 8);
        var factor = targetZoom / _zoomFactor;
        if (Math.Abs(factor - 1d) < 0.000001d)
        {
            return false;
        }

        NoteUserView();
        StopFollowing();
        _zoomFactor = targetZoom;
        _viewProjection = projection.ZoomAt(anchor, factor);
        DrawGrid();
        InvalidateScene();
        return true;
    }

    internal bool ZoomAtCenter(int wheelDelta) =>
        ZoomAt(new Point(ActualWidth / 2d, ActualHeight / 2d), wheelDelta);

    internal (double Zoom, Vector Pan) GetSimulationView()
    {
        if (CreateCurrentProjection() is not { } projection) return (1, default);
        var fit = CreateFitProjection(CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest));
        var zoom = projection.Scale / fit.Scale;
        var centered = fit.ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), zoom);
        return (zoom, projection.ToScreen(0, 0) - centered.ToScreen(0, 0));
    }

    internal void SetSimulationView(double zoom, Vector pan)
    {
        if (CreateCurrentProjection() is null) return;
        NoteUserView();
        var fit = CreateFitProjection(CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest));
        _zoomFactor = zoom;
        _viewProjection = fit.ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), zoom).Translate(pan);
        DrawGrid();
        InvalidateScene();
    }

    internal bool PanBy(Vector delta)
    {
        if (CreateCurrentProjection() is not { } projection)
        {
            return false;
        }

        if (delta != default) StopFollowing();
        if (delta != default) SetCurrentValue(IsSelectionFollowingProperty, false);
        if (delta != default) NoteUserView();
        _viewProjection = projection.Translate(delta);
        DrawGrid();
        InvalidateScene();
        return true;
    }

    internal bool TryStartShiftPan(Point point, ModifierKeys modifiers)
    {
        // 장비 표현(장비 배치 · 시퀀스 편집 · 검증 조건 장면)은 3D 뷰포트와 같이 Shift+끌기가 늘 화면 이동이다. 옮길 수 있는 장치 위에서는 축 고정 끌기가 우선이다.
        if (!(IsShiftPanEnabled || UseEquipmentPresentation) || IsFollowEnabled && (!IsObliqueView || ItemAt(point) is not null) ||
            (modifiers & ModifierKeys.Shift) == 0 ||
            _pointerGesture != PointerGesture.None || CreateCurrentProjection() is not { } projection) return false;
        if (UseEquipmentPresentation && CanMovePlacement && ItemAt(point) is not null) return false;
        NoteUserView();
        StopFollowing();
        SetCurrentValue(IsSelectionFollowingProperty, false);
        _gestureStart = point;
        _gestureProjection = projection;
        _gestureModifiers = modifiers;
        _gestureButton = MouseButton.Left;
        _pointerGesture = PointerGesture.Panning;
        return true;
    }

    internal void FitToLayout()
    {
        NoteUserView();
        StopFollowing();
        SetCurrentValue(IsSelectionFollowingProperty, false);
        ResetViewProjection();
        DrawGrid();
        InvalidateScene();
    }

    /// <summary>고른 장치(여러 개면 모두)를 감싸는 범위에 맞춘다(spec5:651). 맞출 장치가 없으면 전체 맞춤.</summary>
    internal void FitSelection()
    {
        NoteUserView();
        var selected = ActualWidth < 1 || ActualHeight < 1 ? Array.Empty<LayoutRenderItem>() : CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest)
            .Where(item => item.Item.IsSelected && !(UseEquipmentPresentation && item.Item.Kind is LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece)).ToArray();
        if (selected.Length == 0)
        {
            FitToLayout();
            return;
        }
        StopFollowing();
        SetCurrentValue(IsSelectionFollowingProperty, false);
        ResetViewProjection();
        _viewProjection = UseEquipmentPresentation
            ? SceneViewportProjection.CreateEquipment(selected.Select(GetEquipmentSceneGeometry).ToArray(), ActualWidth, ActualHeight, IsObliqueView)
            : IsFollowEnabled
            ? SceneViewportProjection.CreateSimulation(selected.Select(GetSceneGeometry).ToArray(), ActualWidth, ActualHeight, IsObliqueView, _cameraYaw, _cameraPitch)
            : SceneViewportProjection.Create(selected.Select(GetSceneGeometry).ToArray(), ActualWidth, ActualHeight, IsObliqueView, _cameraYaw, _cameraPitch);
        DrawGrid();
        InvalidateScene();
    }

    /// <summary>선택 장치가 화면 가운데에 오도록 시점을 옮긴다(배율 그대로). 선택이 없거나 장면에 없으면 false.</summary>
    internal bool CenterOnSelection()
    {
        if (CreateCurrentProjection() is not { } projection) return false;
        var geometry = CreateRenderItems((ReferenceUnitFrames ?? []).Concat(GetAuthoredItems()).ToArray(), SnapshotSource?.Latest);
        if (CenterOnSelection(geometry, projection) is null) return false;
        NoteUserView();
        InvalidateScene();
        return true;
    }

    /// <summary>지정한 장치들을 감싸는 범위의 가운데가 화면 가운데에 오도록 시점을 옮긴다(배율 그대로). 장면에 있는 장치가 없으면 false.</summary>
    internal bool CenterOnItems(IReadOnlyCollection<string> itemIds)
    {
        if (CreateCurrentProjection() is not { } projection) return false;
        var geometry = CreateRenderItems((ReferenceUnitFrames ?? []).Concat(GetAuthoredItems()).ToArray(), SnapshotSource?.Latest);
        var points = geometry.Where(part => itemIds.Contains(part.Item.Id)).Select(part => projection.ToScreen(part.X, part.Y, part.BaseElevation + part.VerticalHeight / 2)).ToArray();
        if (points.Length == 0) return false;
        NoteUserView();
        var focus = new Point((points.Min(point => point.X) + points.Max(point => point.X)) / 2, (points.Min(point => point.Y) + points.Max(point => point.Y)) / 2);
        _viewProjection = projection.Translate(new Point(ActualWidth / 2, ActualHeight / 2) - focus);
        DrawGrid();
        InvalidateScene();
        return true;
    }

    private SceneViewportProjection? CenterOnSelection(IReadOnlyList<LayoutRenderItem> geometry, SceneViewportProjection projection)
    {
        if (SelectedItem is not { } selected || geometry.FirstOrDefault(part => part.Item.Id == selected.Id) is not { } target) return null;
        var focus = projection.ToScreen(target.X, target.Y, target.BaseElevation + target.VerticalHeight / 2);
        _viewProjection = projection.Translate(new Point(ActualWidth / 2, ActualHeight / 2) - focus);
        DrawGrid();
        return _viewProjection;
    }

    // 우클릭 메뉴용: 선택은 바꾸지 않고 그 지점의 장치만 찾는다.
    internal LayoutItem? ItemAt(Point point) => HitTestItem(point, SnapshotSource?.Latest);

    internal bool SelectItemAt(Point point)
    {
        var item = HitTestItem(point, SnapshotSource?.Latest);
        SelectSceneItem(item);
        return item is not null;
    }

    internal bool RequestExtendedSelectionAt(Point point, ModifierKeys modifiers)
    {
        var item = HitTestItem(point, SnapshotSource?.Latest);
        if (item is null)
        {
            return false;
        }

        SelectionRequested?.Invoke(
            this,
            new MachineSceneSelectionRequestedEventArgs(item, modifiers));
        return true;
    }

    internal bool RequestSelectionDrag(string itemId, Vector screenDelta)
    {
        if (!IsDesignMode || CreateCurrentProjection() is not { Scale: > 0, CanMapToWorld: true } projection)
        {
            return false;
        }

        var item = GetAuthoredItems().FirstOrDefault(candidate => string.Equals(
            candidate.Id,
            itemId,
            StringComparison.Ordinal));
        if (item is null)
        {
            return false;
        }
        if (!item.IsSelected)
        {
            SetCurrentValue(SelectedItemProperty, item);
        }

        MoveRequested?.Invoke(
            this,
            new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Begin, default));
        MoveRequested?.Invoke(
            this,
            new MachineSceneMoveRequestedEventArgs(
                MachineSceneMoveAction.Update,
                projection.ToWorldDelta(screenDelta)));
        MoveRequested?.Invoke(
            this,
            new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Commit, default));
        return true;
    }

    internal IReadOnlyList<string> RequestMarqueeSelection(Rect bounds, ModifierKeys modifiers)
    {
        if (!IsDesignMode)
        {
            return Array.Empty<string>();
        }

        var selected = GetItemsInMarquee(bounds);
        MarqueeSelectionRequested?.Invoke(
            this,
            new MachineSceneMarqueeSelectionRequestedEventArgs(selected, modifiers));
        return selected.Select(item => item.Id).ToArray();
    }

    internal Point? GetTransformHandleCenter(string itemId, LayoutTransformHandle handle)
    {
        var authoredItems = GetAuthoredItems();
        if (!IsDesignMode || authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var item = geometry.SingleOrDefault(candidate =>
            candidate.Item.IsSelected && string.Equals(candidate.Item.Id, itemId, StringComparison.Ordinal));
        if (item is null || geometry.Count(candidate => candidate.Item.IsSelected) != 1)
        {
            return null;
        }
        return GetTransformHandleCenters(item, CreateProjection(geometry))[handle];
    }

    internal bool RequestSelectionTransform(
        string itemId,
        LayoutTransformHandle handle,
        Point targetScreenPoint,
        ModifierKeys modifiers = ModifierKeys.None)
    {
        if (GetTransformHandleCenter(itemId, handle) is null ||
            CreateCurrentProjection() is not { CanMapToWorld: true } projection)
        {
            return false;
        }

        TransformRequested?.Invoke(
            this,
            new MachineSceneTransformRequestedEventArgs(
                MachineSceneMoveAction.Begin,
                handle,
                default,
                modifiers));
        TransformRequested?.Invoke(
            this,
                new MachineSceneTransformRequestedEventArgs(
                    MachineSceneMoveAction.Update,
                    handle,
                    projection.ToWorld(targetScreenPoint, GetSelectionReferenceElevation()),
                    modifiers));
        TransformRequested?.Invoke(
            this,
            new MachineSceneTransformRequestedEventArgs(
                MachineSceneMoveAction.Commit,
                handle,
                default,
                modifiers));
        return true;
    }

    internal Point? GetSelectionTransformHandleCenter(LayoutTransformHandle handle)
    {
        var authoredItems = GetAuthoredItems();
        if (!IsDesignMode || authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var selected = geometry.Where(item => item.Item.IsSelected).ToArray();
        return selected.Length < 2
            ? null
            : GetSelectionTransformHandleCenters(selected, CreateProjection(geometry))[handle];
    }

    internal bool RequestSelectionTransform(
        LayoutTransformHandle handle,
        Point targetScreenPoint,
        ModifierKeys modifiers = ModifierKeys.None)
    {
        if (GetSelectionTransformHandleCenter(handle) is null ||
            CreateCurrentProjection() is not { CanMapToWorld: true } projection)
        {
            return false;
        }

        TransformRequested?.Invoke(
            this,
            new MachineSceneTransformRequestedEventArgs(
                MachineSceneMoveAction.Begin,
                handle,
                default,
                modifiers));
        TransformRequested?.Invoke(
            this,
                new MachineSceneTransformRequestedEventArgs(
                    MachineSceneMoveAction.Update,
                    handle,
                    projection.ToWorld(targetScreenPoint, GetSelectionReferenceElevation()),
                    modifiers));
        TransformRequested?.Invoke(
            this,
            new MachineSceneTransformRequestedEventArgs(
                MachineSceneMoveAction.Commit,
                handle,
                default,
                modifiers));
        return true;
    }

    internal Point? GetDropWorldPoint(Point screenPoint) =>
        CreateDropProjection() is { CanMapToWorld: true } projection ? GetDropWorldPoint(projection, screenPoint) : null;

    // 컨베이어 · 회전 테이블(preset "table") 윗면 위에 놓으면 그 윗면 높이에서 역투영한다(spec5:759).
    private Point GetDropWorldPoint(SceneViewportProjection projection, Point screenPoint) =>
        projection.ToWorldOnTopFaces(screenPoint, CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest)
            .Where(item => item.Item.Kind == LayoutItemKind.Conveyor
                || (item.Item.Kind == LayoutItemKind.RotaryStage && item.Item.Component?.Preset == "table"))
            .Select(item => UseEquipmentPresentation ? GetEquipmentSceneGeometry(item) : GetSceneGeometry(item)));

    internal bool RequestLibraryComponentDrop(LayoutComponentKind kind, Point screenPoint, DeviceCardItem? card = null)
    {
        if (!IsDesignMode || CreateDropProjection() is not { CanMapToWorld: true } projection)
        {
            return false;
        }

        LibraryComponentDropRequested?.Invoke(
            this,
            new MachineSceneLibraryComponentDropRequestedEventArgs(
                kind,
                GetDropWorldPoint(projection, screenPoint),
                card));
        return true;
    }

    internal bool ShowLibraryDropPreview(Point screenPoint, LayoutComponentKind? kind = null, string? presetId = null, NumericalCameraInputKind? cameraInputKind = null)
    {
        if (!IsDesignMode || CreateDropProjection() is not { CanMapToWorld: true })
        {
            return false;
        }

        _libraryDropPreviewPoint = screenPoint;
        _libraryDropPreviewKind = kind is { } dropKind ? (dropKind, presetId, cameraInputKind) : null;
        InvalidateScene();
        return true;
    }

    /// <summary>장면을 다 그린 뒤(시점 이동 · 확대 · 상태 변화 포함). 시안 v24 3D 스텝 번호 층이 다시 그린다.</summary>
    internal event EventHandler? SceneRendered;

    /// <summary>마지막으로 그린 장면 기준 항목의 화면 경계. 장면 전체를 다시 계산하지 않으므로 매 그림마다 불러도 된다. 그린 적이 없으면 null.</summary>
    internal Rect? GetRenderedItemBounds(string itemId) =>
        _renderedProjection is { } projection && _renderedGeometry?.FirstOrDefault(item => string.Equals(item.Item.Id, itemId, StringComparison.Ordinal)) is { } found
            ? GetScreenBounds(found, projection) : null;

    // 공통 장면 면(IMachineSceneView): 스텝 번호 층 · 확대/맞춤 단추 · 미니맵이 GL 3D 뷰포트와 같은 방법으로 이 뷰포트를 쓴다.
    event EventHandler? IMachineSceneView.SceneRendered { add => SceneRendered += value; remove => SceneRendered -= value; }
    Rect? IMachineSceneView.GetRenderedItemBounds(string itemId) => GetRenderedItemBounds(itemId);
    bool IMachineSceneView.ZoomAtCenter(int wheelDelta) => ZoomAtCenter(wheelDelta);
    void IMachineSceneView.FitToLayout() => FitToLayout();
    bool IMachineSceneView.CenterOnItems(IReadOnlyCollection<string> itemIds) => CenterOnItems(itemIds);

    internal Rect? GetItemScreenBounds(string itemId)
    {
        var authoredItems = GetAuthoredItems();
        if (authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var item = geometry.FirstOrDefault(candidate => string.Equals(
            candidate.Item.Id,
            itemId,
            StringComparison.Ordinal));
        var projection = CreateProjection(geometry);
        return item is null ? null : GetScreenBounds(item, projection);
    }

    internal Point? GetItemCenter(string itemId)
    {
        var authoredItems = GetAuthoredItems();
        if (authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var item = geometry.FirstOrDefault(candidate =>
            string.Equals(candidate.Item.Id, itemId, StringComparison.Ordinal));
        if (item is null)
        {
            return null;
        }

        var projection = CreateProjection(geometry);
        return projection.ToScreen(
            item.X,
            item.Y,
            projection.IsObliqueView ? item.BaseElevation + item.VerticalHeight : 0);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _textCache.Clear();
        DrawGrid();
        InvalidateScene();
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        var items = (e.NewValue as IEnumerable<LayoutItem>)?.ToArray() ?? [];
        var sameScope = items.Length == viewport._scopeItems.Length && items.ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(viewport._scopeItems);
        viewport._scopeItems = items;
        // 실행 중 같은 장치 묶음을 다시 알린 것이면 보기를 그대로 둔다(시안: 실행 중 장면 범위를 굳힘). 범위가 바뀐 것은 사용자 조작으로 보고 실행이 끝나도 되돌리지 않는다.
        var keepRunView = viewport._runStartView is not null && sameScope;
        if (!keepRunView && !viewport.IsInspectionCameraScene)
        {
            viewport.NoteUserView();
            viewport.ResetViewProjection();
        }
        viewport.ObserveCollection(e.NewValue as INotifyCollectionChanged);
        viewport.ObserveItems();
        viewport.InvalidateScene();
    }

    private static void OnSnapshotSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        viewport.StopFollowing();
        if (viewport.IsLoaded)
        {
            viewport.ObserveSnapshotSource(e.NewValue as SceneSnapshotStore);
        }

        viewport.InvalidateScene();
    }

    private static void OnSelectedItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        viewport._browsePickToObserve = null;
        if (e.NewValue is null) viewport.SetCurrentValue(IsSelectionFollowingProperty, false);
        viewport.InvalidateScene();
    }

    private static void OnSelectionFollowingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        if (e.NewValue is true)
        {
            viewport.NoteUserView();
            if (viewport.SelectedItem is null) viewport.SetCurrentValue(IsSelectionFollowingProperty, false);
            else viewport.SetCurrentValue(IsFollowingProperty, false);
        }
        viewport.InvalidateScene();
    }

    private static void OnIsDesignModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        if (viewport.IsDesignMode) viewport.StopFollowing();
        viewport.ClearInterpolation(keepCurrent: true);
        viewport.UpdateSnapshotInterest();
        viewport.InvalidateScene();
    }

    private static void OnIsObliqueViewChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)d;
        viewport.NoteUserView();
        viewport.StopFollowing();
        viewport.ResetViewProjection();
        viewport.DrawGrid();
        viewport.InvalidateScene();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ObserveApplicationTheme();
        SetValue(IsApplicationDarkThemePropertyKey, UseApplicationTheme && OvlTheme.Applied == OvlThemeMode.Dark);
        _resources = SceneRenderResources.Create(this);
        _textCache.Clear();
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged; OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
        LayoutUpdated -= OnLabelOverlayLayoutUpdated; LayoutUpdated += OnLabelOverlayLayoutUpdated;
        ObserveCollection(ItemsSource as INotifyCollectionChanged);
        ObserveItems();
        ObserveSnapshotSource(SnapshotSource);
        UpdateSnapshotInterest();
        OnLabelOverlayLayoutUpdated(null, EventArgs.Empty);
        DrawGrid();
        InvalidateScene();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        OvlTheme.ModeChanged -= OnApplicationThemeChanged;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        _wantsSnapshotUpdates = false;
        StopFollowing();
        StopSelectionMotion();
        _selectionMotionId = null;
        SuspendPresentation();
        SetValue(CanFollowPropertyKey, false);
        LayoutUpdated -= OnLabelOverlayLayoutUpdated;
        _labelOverlayBounds = Rect.Empty;
        _labelHeaderBounds = Rect.Empty;
        _labelFooterBounds = Rect.Empty;
        _labelObstacleBounds = Rect.Empty;
        _identityOverlayBounds = Rect.Empty;
        SetValue(IsIdentityOverlayOccludedPropertyKey, false);
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
        ObserveSnapshotSource(null);
        ObserveCollection(null);
        ClearObservedItems();
    }

    private bool CanPresentScene => IsLoaded && IsVisible && ActualWidth >= 1 && ActualHeight >= 1;

    private void UpdateSnapshotInterest() =>
        _wantsSnapshotUpdates = IsLoaded && (IsVisible || (IsFollowEnabled && !IsDesignMode && ObservationUnitId is not null));

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateSnapshotInterest();
        if (!IsLoaded) return;
        if (!(bool)e.NewValue)
        {
            SuspendPresentation();
            SetValue(IsIdentityOverlayOccludedPropertyKey, false);
            return;
        }
        // SizeChanged can present first if the collapsed viewport needs a new layout pass.
        QueueSnapshotUpdate();
    }

    private void SuspendPresentation()
    {
        ObservedSequenceConnectionOverlay.Stop(this);
        _presentationCurrent = false;
        _lastSnapshot = null;
        _oneShots.Clear();
        _motionPrevSnapshot = null;
        ClearInterpolation(keepCurrent: false);
        if (!_motionClockHeld) return;
        _motionClockHeld = false;
        SceneMotionClock.Release(OnMotionTick);
    }

    private void OnLabelOverlayLayoutUpdated(object? sender, EventArgs e)
    {
        if (!CanPresentScene) return;
        var bounds = GetVisibleOverlayBounds(GetLabelOverlayElement(this));
        var header = UseEquipmentPresentation ? GetVisibleOverlayBounds(LabelHeaderElement) : Rect.Empty;
        var footer = UseEquipmentPresentation ? GetVisibleOverlayBounds(LabelFooterElement) : Rect.Empty;
        var obstacle = UseEquipmentPresentation ? GetVisibleOverlayBounds(LabelObstacleElement) : Rect.Empty;
        if (obstacle.Width < 1 || obstacle.Height < 1) obstacle = Rect.Empty;
        var identity = Rect.Empty;
        if (IsFollowEnabled && IdentityOverlayElement is { } overlay && PresentationSource.FromVisual(this) is { } source
            && ReferenceEquals(source, PresentationSource.FromVisual(overlay)))
        {
            // Hidden retains the same footprint, so geometry-driven visibility can recover without a layout loop.
            identity = overlay.TransformToVisual(this).TransformBounds(new Rect(overlay.RenderSize));
            identity.Intersect(new Rect(RenderSize));
        }
        var simulationBoundsChanged = false;
        if (IsFollowEnabled)
        {
            for (var index = 0; index < _simulationLabelOverlays.Length; index++)
            {
                var overlayBounds = GetVisibleOverlayBounds(_simulationLabelOverlays[index]);
                if (overlayBounds == _simulationLabelOverlayBounds[index]) continue;
                _simulationLabelOverlayBounds[index] = overlayBounds;
                simulationBoundsChanged = true;
            }
        }
        if (!simulationBoundsChanged && bounds == _labelOverlayBounds && header == _labelHeaderBounds &&
            footer == _labelFooterBounds && obstacle == _labelObstacleBounds && identity == _identityOverlayBounds) return;
        _labelOverlayBounds = bounds;
        _labelHeaderBounds = header;
        _labelFooterBounds = footer;
        _labelObstacleBounds = obstacle;
        _identityOverlayBounds = identity;
        InvalidateScene();
    }

    internal void SetSimulationLabelOverlays(FrameworkElement[] overlays)
    {
        _simulationLabelOverlays = overlays;
        _simulationLabelOverlayBounds = new Rect[overlays.Length];
    }

    private Rect GetVisibleOverlayBounds(FrameworkElement? overlay)
    {
        if (overlay is not { IsVisible: true } || PresentationSource.FromVisual(this) is not { } source ||
            !ReferenceEquals(source, PresentationSource.FromVisual(overlay))) return Rect.Empty;
        var bounds = overlay.TransformToVisual(this).TransformBounds(new Rect(overlay.RenderSize));
        bounds.Intersect(new Rect(RenderSize));
        return bounds;
    }

    private static void OnLabelOverlayElementChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is MachineSceneViewport viewport) viewport.OnLabelOverlayLayoutUpdated(null, EventArgs.Empty);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!CanPresentScene) return;
        if (e.NewSize != _lastVisibleSize)
        {
            if (IsInspectionCameraScene && _viewProjection is { } view && _lastVisibleSize.Width > 0 && _lastVisibleSize.Height > 0)
            {
                var geometry = CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest);
                var oldFit = CreateInspectionFitProjection(geometry, _lastVisibleSize.Width, _lastVisibleSize.Height);
                var zoom = view.Scale / oldFit.Scale;
                var centered = oldFit.ZoomAt(new Point(_lastVisibleSize.Width / 2, _lastVisibleSize.Height / 2), zoom);
                var pan = view.ToScreen(0, 0) - centered.ToScreen(0, 0);
                _viewProjection = CreateInspectionFitProjection(geometry, e.NewSize.Width, e.NewSize.Height)
                    .ZoomAt(new Point(e.NewSize.Width / 2, e.NewSize.Height / 2), zoom)
                    .Translate(new Vector(pan.X * e.NewSize.Width / _lastVisibleSize.Width, pan.Y * e.NewSize.Height / _lastVisibleSize.Height));
                _zoomFactor = zoom;
            }
            else ResetViewProjection();
            _lastVisibleSize = e.NewSize;
        }
        DrawGrid();
        InvalidateScene();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnLanguageChanged(sender, e)));
            return;
        }
        if (!IsLoaded) return;
        _textCache.Clear();
        InvalidateScene();
    }

    private static void OnFollowContextChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)element;
        viewport.StopFollowing();
        viewport.UpdateSnapshotInterest();
        viewport.InvalidateScene();
    }

    private static void OnFollowingChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineSceneViewport)element;
        if (e.NewValue is true)
        {
            viewport.NoteUserView();
            viewport.SetCurrentValue(IsSelectionFollowingProperty, false);
            var snapshot = viewport.SnapshotSource?.Latest;
            if (snapshot is null || !viewport.IsFollowEnabled || viewport.IsDesignMode || viewport.ObservationUnitId is null || viewport.GetFollowExecution(snapshot) is null)
            {
                viewport.StopFollowing();
                return;
            }
            viewport._followProjectId = snapshot.ProjectId;
            viewport._followRuntimeGeneration = snapshot.RuntimeGeneration;
            viewport.ResetViewProjection();
            viewport.DrawGrid();
        }
        viewport.InvalidateScene();
    }

    private void StopFollowing() => SetCurrentValue(IsFollowingProperty, false);

    private SequenceExecutionSnapshot? GetFollowExecution(SimulationSnapshot? snapshot) => snapshot?.Sequences.FirstOrDefault(execution =>
        execution.Status == SequenceExecutionStatus.Running
        && (execution.UnitId ?? SequenceDefinitions?.FirstOrDefault(sequence => sequence.Id == execution.SequenceId)?.UnitId) == ObservationUnitId);

    private void RefreshFollowAvailability(SimulationSnapshot? snapshot)
    {
        bool available = IsFollowEnabled && !IsDesignMode && ObservationUnitId is not null && GetFollowExecution(snapshot) is not null;
        SetValue(CanFollowPropertyKey, available);
        if (!available || IsFollowing && (snapshot is null || snapshot.ProjectId != _followProjectId || snapshot.RuntimeGeneration != _followRuntimeGeneration)) StopFollowing();
    }

    private SceneViewportProjection ApplyFollowing(IReadOnlyList<LayoutRenderItem> geometry, SimulationSnapshot snapshot, SceneViewportProjection projection)
    {
        if (GetFollowExecution(snapshot) is not { } execution) return projection;
        string sequenceId = execution.ActiveSequenceId ?? execution.SequenceId;
        string? stepId = execution.CurrentStepId;
        var step = SequenceDefinitions?.FirstOrDefault(sequence => sequence.Id == sequenceId)?.Steps.FirstOrDefault(step => step.Id == stepId);
        string? targetId = step?.WorkpieceComponentId ?? step?.TargetId;
        var target = step?.Action == SequenceStepAction.BranchInspection ? null : geometry.FirstOrDefault(part =>
            !string.IsNullOrEmpty(targetId) && (part.Item.Id == targetId || part.Item.BehaviorBindingId == targetId));
        target ??= geometry.FirstOrDefault(part => part.Item.UnitId == ObservationUnitId && part.Item.Kind == LayoutItemKind.Workpiece
            && snapshot.LayoutComponents.FirstOrDefault(component => component.Id == part.Item.Id)?.IsWorkpiecePresent != false);
        if (target is null) return projection;

        var unit = geometry.Where(part => part.Item.UnitId == ObservationUnitId && part.Item.Kind != LayoutItemKind.MachineFrame).ToArray();
        if (unit.Length == 0) return projection;
        var points = unit.SelectMany(part => GetSceneGeometry(part).GetFootprintCorners().SelectMany(point => new[]
        {
            projection.ToScreen(point.X, point.Y, part.BaseElevation),
            projection.ToScreen(point.X, point.Y, part.BaseElevation + part.VerticalHeight + 28)
        })).ToArray();
        var focus = projection.ToScreen(target.X, target.Y, target.BaseElevation + target.VerticalHeight + 15);
        double left = ActualWidth * 28 / 1000 - points.Min(point => point.X), right = ActualWidth * 972 / 1000 - points.Max(point => point.X);
        double top = ActualHeight * 70 / 600 - points.Min(point => point.Y), bottom = ActualHeight * 530 / 600 - points.Max(point => point.Y);
        double dx = left <= right ? Math.Clamp(ActualWidth / 2 - focus.X, left, right) : (left + right) / 2;
        double dy = top <= bottom ? Math.Clamp(ActualHeight / 2 - focus.Y, top, bottom) : (top + bottom) / 2;
        _viewProjection = projection.Translate(new Vector(dx, dy));
        DrawGrid();
        return _viewProjection.Value;
    }

    // Loaded가 Unloaded 없이 다시 올 수 있어(숨겨진 HwndSource 안 중첩 뷰에서 확인) 구독한 저장소를 직접 기억해 항상 하나만 구독한다.
    private SceneSnapshotStore? _observedSnapshotSource;

    private void ObserveSnapshotSource(SceneSnapshotStore? newSource)
    {
        if (_observedSnapshotSource is not null) _observedSnapshotSource.SnapshotPublished -= OnSnapshotPublished;
        _observedSnapshotSource = newSource;
        if (newSource is not null) newSource.SnapshotPublished += OnSnapshotPublished;
    }

    private void OnSnapshotPublished(object? sender, EventArgs e) => QueueSnapshotUpdate();

    private void QueueSnapshotUpdate()
    {
        // The store can publish off the UI thread. Read visibility only on the dispatcher.
        if (!_wantsSnapshotUpdates || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (Interlocked.Exchange(ref _snapshotRenderQueued, 1) != 0)
        {
            return;
        }

        try
        {
            _ = Dispatcher.InvokeAsync(
                () =>
                {
                    Interlocked.Exchange(ref _snapshotRenderQueued, 0);
                    if (!IsLoaded)
                    {
                        return;
                    }

                    var snapshot = SnapshotSource?.Latest;
                    if (!CanPresentScene)
                    {
                        // The visible Follow control still depends on the hidden viewport's eligibility.
                        RefreshFollowAvailability(snapshot);
                        return;
                    }

                    if (!_presentationCurrent || !ReferenceEquals(snapshot, _lastSnapshot))
                        PresentSnapshot(snapshot);
                },
                System.Windows.Threading.DispatcherPriority.Render);
        }
        catch (InvalidOperationException) when (
            Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _snapshotRenderQueued, 0);
        }
    }

    private void ObserveCollection(INotifyCollectionChanged? collection)
    {
        if (_observedCollection is not null)
        {
            _observedCollection.CollectionChanged -= OnCollectionChanged;
        }

        _observedCollection = collection;
        if (_observedCollection is not null && IsLoaded)
        {
            _observedCollection.CollectionChanged += OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ResetViewProjection();
        ObserveItems();
        InvalidateScene();
    }

    private void ObserveItems()
    {
        ClearObservedItems();
        if (!IsLoaded)
        {
            return;
        }

        foreach (var item in ItemsSource?.OfType<INotifyPropertyChanged>() ?? Array.Empty<INotifyPropertyChanged>())
        {
            if (_observedItems.Add(item))
            {
                item.PropertyChanged += OnItemPropertyChanged;
            }
        }
    }

    private void ClearObservedItems()
    {
        foreach (var item in _observedItems)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
        _observedItems.Clear();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => InvalidateScene();

    private void InvalidateScene()
    {
        if (!IsLoaded) return;
        var snapshot = SnapshotSource?.Latest;
        if (!CanPresentScene)
        {
            RefreshFollowAvailability(snapshot);
            return;
        }

        if (UseEquipmentPresentation) DrawGrid();
        PresentSnapshot(snapshot);
    }

    private void PresentSnapshot(SimulationSnapshot? snapshot)
    {
        if (!ReferenceEquals(snapshot, _lastSnapshot))
        {
            if (UseSequenceRejectPresentation) TrackSequenceRejectFlights(_lastSnapshot, snapshot);
            _lastSnapshot = snapshot;
            TrackInterpolation(snapshot);
            CollectOneShotMotions(snapshot);
        }
        RenderScene(snapshot);
        _presentationCurrent = true;
        UpdateIdentityOverlayOcclusion();
    }

    private void TrackSequenceRejectFlights(SimulationSnapshot? previous, SimulationSnapshot? snapshot)
    {
        if (IsReplayScene || snapshot?.ProjectId is null || previous is null ||
            snapshot.ProjectId != previous.ProjectId || snapshot.RuntimeGeneration != previous.RuntimeGeneration ||
            snapshot.SimulationTime < previous.SimulationTime ||
            !snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running))
        {
            _sequenceRejectFlights.Clear();
            return;
        }
        _sequenceRejectFlights.RemoveAll(flight => (snapshot.SimulationTime - flight.StartTime).TotalSeconds >= 0.6);
        foreach (var exit in snapshot.UnitMaterialExits.Skip(previous.UnitMaterialExits.Count))
        {
            if (exit.Verdict != "NG" || string.IsNullOrEmpty(exit.ExitId)) continue;
            var slot = previous.UnitMaterialSlots.FirstOrDefault(slot => slot.UnitId == exit.UnitId && slot.InstanceId == exit.InstanceId);
            if (slot is { X: { } x, Y: { } y }) _sequenceRejectFlights.Add(new(exit.ExitId, x, y, snapshot.SimulationTime));
        }
    }

    private void UpdateIdentityOverlayOcclusion()
    {
        bool covered = false;
        if (IsFollowEnabled && !_identityOverlayBounds.IsEmpty && _identityOverlayBounds.Width > 0 && _identityOverlayBounds.Height > 0)
        {
            VisualTreeHelper.HitTest(_sceneVisual, null, result =>
            {
                covered |= result is GeometryHitTestResult { IntersectionDetail: not IntersectionDetail.Empty };
                return covered ? HitTestResultBehavior.Stop : HitTestResultBehavior.Continue;
            }, new GeometryHitTestParameters(new RectangleGeometry(_identityOverlayBounds)));
        }
        SetValue(IsIdentityOverlayOccludedPropertyKey, covered);
    }

    private void DrawGrid()
    {
        if (_resources is null || !CanPresentScene)
        {
            return;
        }

        using var context = _gridVisual.RenderOpen();
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (IsObliqueView)
        {
            // 시안 시뮬레이션 장면은 배경 격자 없이 단색 배경이다(dom i=57). 장비 배치는 유닛 바닥판을 장비 도형으로 그린다.
            if (UseEquipmentPresentation || IsFollowEnabled)
            {
                return;
            }
            for (double x = 0; x <= ActualWidth; x += 32d)
            {
                context.DrawLine(_resources.ObliqueGridPen, new Point(x, 0), new Point(x, ActualHeight));
            }

            for (double y = 0; y <= ActualHeight; y += 32d)
            {
                context.DrawLine(_resources.ObliqueGridPen, new Point(0, y), new Point(ActualWidth, y));
            }
            return;
        }

        if (UseEquipmentPresentation) return;
        var projection = CreateCurrentProjection();
        var minorSpacing = projection is { Scale: > 0 }
            ? Math.Clamp(40d * projection.Value.Scale, 16d, 120d)
            : 40d;
        var origin = projection?.ToScreen(0, 0) ?? default;
        var startX = PositiveModulo(origin.X, minorSpacing);
        var startY = PositiveModulo(origin.Y, minorSpacing);
        var majorSpacing = minorSpacing * 5;
        for (double x = startX; x <= ActualWidth; x += minorSpacing)
        {
            var pen = Math.Abs(PositiveModulo(x - origin.X, majorSpacing)) < 0.1
                ? _resources.MajorGridPen
                : _resources.GridPen;
            context.DrawLine(pen, new Point(x, 0), new Point(x, ActualHeight));
        }

        for (double y = startY; y <= ActualHeight; y += minorSpacing)
        {
            var pen = Math.Abs(PositiveModulo(y - origin.Y, majorSpacing)) < 0.1
                ? _resources.MajorGridPen
                : _resources.GridPen;
            context.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
        }

    }

    private void DrawEquipmentFloorGrid(DrawingContext context)
    {
        if (CreateCurrentProjection() is not { } projection) return;
        var corners = CreateRenderItems((ReferenceUnitFrames ?? []).Concat(GetAuthoredItems()).ToArray(), null)
            .SelectMany(item => GetSceneGeometry(item).GetFootprintCorners()).ToArray();
        if (corners.Length == 0) return;
        var spacing = Math.Max(40, Math.Max(corners.Max(point => point.X) - corners.Min(point => point.X),
            corners.Max(point => point.Y) - corners.Min(point => point.Y)) / 48);
        var left = Math.Floor(corners.Min(point => point.X) / spacing) * spacing - spacing;
        var right = Math.Ceiling(corners.Max(point => point.X) / spacing) * spacing + spacing;
        var top = Math.Floor(corners.Min(point => point.Y) / spacing) * spacing - spacing;
        var bottom = Math.Ceiling(corners.Max(point => point.Y) / spacing) * spacing + spacing;
        context.PushOpacity(0.35);
        for (var x = left; x <= right; x += spacing)
            context.DrawLine(_resources!.ObliqueGridPen, projection.ToScreen(x, top), projection.ToScreen(x, bottom));
        for (var y = top; y <= bottom; y += spacing)
            context.DrawLine(_resources!.ObliqueGridPen, projection.ToScreen(left, y), projection.ToScreen(right, y));
        context.Pop();
    }

    // 장면은 DrawingVisual에 직접 그려서 InvalidateVisual로는 다시 그려지지 않는다. 모션 틱은 RenderScene을 다시 부른다.
    // 벨트 흐름 · 센서 파동 · 착지 · 섬광의 시간 · 비율 상수는 3D 뷰와 같이 SceneMotionClock에서 읽는다.
    private bool _motionClockHeld;
    private bool _frameMotion;

    // 일회성 모션: 스냅샷 전이에서 뽑아 SceneMotionClock.Seconds로 시작 시각을 적고, 끝나면 그리기에서 목록에서 뺀다. 장면에서 파생된 시각 효과일 뿐 시뮬레이션 상태는 바꾸지 않는다.
    private static readonly Brush FlashBrush = CreateFrozenBrush(Color.FromArgb(SceneMotionClock.FlashAlpha, 0xFF, 0xFF, 0xFF));
    private readonly List<OneShotMotion> _oneShots = new();
    private SimulationSnapshot? _motionPrevSnapshot;

    // IsFlash: 카메라(Key = 카메라 ID) 몸체 위 섬광, 아니면 World 좌표(레이아웃 평면)에서 퍼지는 착지 링.
    private readonly record struct OneShotMotion(bool IsFlash, string Key, Point World, double StartSeconds);

    // 이벤트 감지(촬영 · 착지, 같은 실행의 TickIndex 증가 조건)는 3D 뷰와 같이 SceneMotionEvents.Detect를 쓴다. 첫 스냅샷도 비교 대상이 없어 건너뛴다.
    private void CollectOneShotMotions(SimulationSnapshot? snapshot)
    {
        var previous = _motionPrevSnapshot;
        _motionPrevSnapshot = snapshot;
        if (snapshot is null || previous is null || IsDesignMode || OvlMotion.IsReduced) return;
        var now = SceneMotionClock.Seconds;
        foreach (var motion in SceneMotionEvents.Detect(previous, snapshot))
            AddOneShot(new OneShotMotion(motion.IsFlash, motion.Key, motion.IsFlash ? default : new Point(motion.X, motion.Y), now));
    }

    private void AddOneShot(OneShotMotion motion)
    {
        if (_oneShots.Count >= SceneMotionClock.MaxOneShotMotions) _oneShots.RemoveAt(0);
        _oneShots.Add(motion);
    }

    // 시안 r42-scene-fx .26s cubic-bezier(.34,1.56,.64,1) 1회 (opacity .25→1, translateY -18px→0). 착지 모션과 같은 시작 시각을 쓴다. 평면 경로 Workpiece 한 개 항목에만 건다.
    private const double SceneFxSeconds = 0.26d;
    // cubic-bezier(x1,y1,x2,y2)에서 x(s)=t인 s를 이분법으로 찾아 y(s)를 돌려준다. 스프링은 y1=1.56이라 1을 넘었다가 돌아온다.
    internal static double CubicBezierY(double x1, double y1, double x2, double y2, double t)
    {
        static double Point(double a, double b, double s) { var u = 1d - s; return (3d * u * u * s * a) + (3d * u * s * s * b) + (s * s * s); }
        double low = 0d, high = 1d;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) / 2d;
            if (Point(x1, x2, mid) < t) low = mid; else high = mid;
        }
        return Point(y1, y2, (low + high) / 2d);
    }

    // 이 제품에 살아 있는 착지 모션(260 ms 안)이 있으면 불투명도와 y 이동(화면 px)을 돌려준다.
    private bool TryGetSceneFx(string id, out double opacity, out double offsetY)
    {
        opacity = 1d;
        offsetY = 0d;
        for (var i = _oneShots.Count - 1; i >= 0; i--)
        {
            var motion = _oneShots[i];
            if (motion.IsFlash || !string.Equals(motion.Key, id, StringComparison.Ordinal)) continue;
            var t = (SceneMotionClock.Seconds - motion.StartSeconds) / SceneFxSeconds;
            if (t < 0d || t >= 1d) return false;
            var eased = CubicBezierY(0.34d, 1.56d, 0.64d, 1d, t);
            opacity = Math.Clamp(0.25d + (0.75d * eased), 0d, 1d);
            offsetY = -18d * (1d - eased);
            return true;
        }
        return false;
    }

    // 평면 장면 그리기 끝에서 부른다. 만료한 모션을 목록에서 빼고, 남은 모션이 있으면 시계가 계속 돌도록 _frameMotion을 켠다.
    // ease-out은 센서 파동과 같이 1-(1-t)^3 근사. 프레임마다 Brush · Pen을 만들지 않고 기존 AxisPen과 얼린 FlashBrush에 불투명도만 건다.
    private void DrawOneShotMotions(DrawingContext context, IReadOnlyList<LayoutRenderItem> geometry, SceneViewportProjection projection)
    {
        if (OvlMotion.IsReduced) { _oneShots.Clear(); return; }
        var now = SceneMotionClock.Seconds;
        _oneShots.RemoveAll(motion => now - motion.StartSeconds >= SceneMotionClock.OneShotSeconds(motion.IsFlash));
        foreach (var motion in _oneShots)
        {
            var elapsed = now - motion.StartSeconds;
            if (motion.IsFlash)
            {
                var camera = geometry.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.Camera && item.Item.BehaviorBindingId == motion.Key);
                if (camera is null) continue;
                var center = projection.ToScreen(camera.X, camera.Y);
                var width = Math.Max(8, camera.Width * projection.Scale);
                var height = Math.Max(8, camera.Height * projection.Scale);
                context.PushTransform(new RotateTransform(camera.RotationDegrees, center.X, center.Y));
                context.PushOpacity(SceneMotionClock.FlashOpacity(elapsed));
                context.DrawRoundedRectangle(FlashBrush, null, new Rect(center.X - (width / 2), center.Y - (height / 2), width, height), 4, 4);
                context.Pop();
                context.Pop();
            }
            else
            {
                var center = projection.ToScreen(motion.World.X, motion.World.Y);
                var (ratio, opacity) = SceneMotionClock.LandWave(elapsed);
                var radius = 12d * ratio;
                context.PushOpacity(opacity);
                context.DrawEllipse(null, _resources!.AxisPen, center, radius, radius);
                context.Pop();
            }
        }
        if (_oneShots.Count > 0) _frameMotion = true;
    }

    // 시안 모션 #34: 검증 항목이 가리키는 장치(LayoutItem.Id == LinkedDeviceId, 없으면 아무것도 안 함)의 윤곽 바깥으로 번지는 빨간 광채를 1.4 s 주기 3번 그린다.
    // shortcut: CSS drop-shadow(blur 8px) 대신 굵기가 다른 반투명 윤곽 3겹으로 근사. 기울인 뷰 · 장비 표현은 투영한 윗면 풋프린트 윤곽을 쓴다.
    private double? _pulseStartSeconds;
    private static readonly Pen[] PulsePens = CreatePulsePens();

    private static Pen[] CreatePulsePens()
    {
        const int layers = 3;
        var brush = CreateFrozenBrush(SceneMotionClock.PulseColor);
        var pens = new Pen[layers];
        for (var i = 0; i < layers; i++)
        {
            pens[i] = new Pen(brush, 2d + (SceneMotionClock.PulseGlowRadius * 2d * (layers - i) / layers)) { LineJoin = PenLineJoin.Round };
            pens[i].Freeze();
        }
        return pens;
    }

    private void DrawPartHighlightPulse(DrawingContext context, IReadOnlyList<LayoutRenderItem> geometry, SceneViewportProjection projection)
    {
        if (_pulseStartSeconds is not { } start) return;
        if (IsDesignMode || OvlMotion.IsReduced) { _pulseStartSeconds = null; return; }
        var elapsed = SceneMotionClock.Seconds - start;
        if (!SceneMotionClock.IsPulseActive(elapsed)) { _pulseStartSeconds = null; return; }
        _frameMotion = true;
        var glow = SceneMotionClock.PulseGlow(elapsed);
        if (glow <= 0d) return;
        foreach (var item in geometry)
        {
            if (!string.Equals(item.Item.Id, LinkedDeviceId, StringComparison.Ordinal)) continue;
            var shape = UseEquipmentPresentation ? GetEquipmentSceneGeometry(item) : GetSceneGeometry(item);
            var corners = shape.GetFootprintCorners().Select(point => projection.ToScreen(point.X, point.Y, shape.BaseElevation + shape.VerticalHeight)).ToArray();
            var outline = CreatePolygon(corners);
            // 바깥 겹은 옅게, 안쪽 겹은 짙게 겹쳐 가장자리에서 바깥으로 번지는 모양을 만든다.
            for (var i = 0; i < PulsePens.Length; i++)
            {
                context.PushOpacity(glow * SceneMotionClock.PulseMaxAlpha * (i + 1d) / PulsePens.Length);
                context.DrawGeometry(null, PulsePens[i], outline);
                context.Pop();
            }
        }
    }

    // 시안 모션 #43: 스냅샷 사이를 렌더 속도로 선형 보간한다. 시뮬레이션 상태는 바꾸지 않고, 그릴 때 직전 스냅샷 값과 섞을 뿐이다.
    private const double InterpMinIntervalSeconds = 0.016d; // 스냅샷 간격 하한(약 60fps) — 더 촘촘해도 보간 구간을 이보다 짧게 잡지 않는다.
    private const double InterpMaxIntervalSeconds = 0.25d;  // 도착 간격이 이보다 길면 멈췄다 재개한 것으로 보고 보간하지 않는다.
    private const double InterpTeleportMaxUnits = 500d;     // 한 스냅샷 사이 이동이 이 값(또는 크기의 3배)을 넘으면 순간이동(이송 · 리셋)으로 보고 보간하지 않는다.
    private const double InterpTeleportSizeFactor = 3d;
    private SimulationSnapshot? _interpPrev;
    private SimulationSnapshot? _interpCurrent;
    private Dictionary<string, LayoutComponentSnapshot>? _interpPrevLayout;
    private Dictionary<string, LayoutComponentSnapshot>? _interpCurrentLayout;
    private long _interpArrivalTicks;
    private double _interpIntervalSeconds = InterpMinIntervalSeconds;
    private double? _interpFrameT; // 한 번 그리는 동안 보간 계수를 고정해 투영 · 항목 위치가 서로 어긋나지 않게 한다.
    private bool _frameInterp;

    private static Dictionary<string, LayoutComponentSnapshot> IndexLayout(SimulationSnapshot snapshot)
    {
        var map = new Dictionary<string, LayoutComponentSnapshot>(StringComparer.Ordinal);
        foreach (var component in snapshot.LayoutComponents) map[component.Id] = component;
        return map;
    }

    // 새 스냅샷이 도착했을 때 한 번 부른다. 같은 프로젝트 · 실행 세대에서 TickIndex가 앞으로 갔고 간격이 짧을 때만 직전 스냅샷을 보관한다.
    private void TrackInterpolation(SimulationSnapshot? snapshot)
    {
        if (ReferenceEquals(snapshot, _interpCurrent)) return;
        var previous = _interpCurrent;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var interval = (now - _interpArrivalTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        _interpCurrent = snapshot;
        _interpCurrentLayout = snapshot is null ? null : IndexLayout(snapshot);
        _interpArrivalTicks = now;
        if (snapshot is null || previous is null || interval > InterpMaxIntervalSeconds
            || snapshot.ProjectId != previous.ProjectId || snapshot.RuntimeGeneration != previous.RuntimeGeneration || snapshot.TickIndex <= previous.TickIndex)
        {
            ClearInterpolation(keepCurrent: true);
            return;
        }
        _interpPrev = previous;
        _interpPrevLayout = IndexLayout(previous);
        _interpIntervalSeconds = Math.Clamp(interval, InterpMinIntervalSeconds, InterpMaxIntervalSeconds);
    }

    private void ClearInterpolation(bool keepCurrent)
    {
        _interpPrev = null;
        _interpPrevLayout = null;
        _interpFrameT = null;
        if (keepCurrent) return;
        _interpCurrent = null;
        _interpCurrentLayout = null;
    }

    // 보간 계수 0..1. 보간하지 않는 조건(축소 모션 · 편집 모드 · 직전 스냅샷 없음 · 실행 중이 아님 · 추적 중인 최신 스냅샷이 아님)이면 1.
    private double InterpolationFactor(SimulationSnapshot? snapshot)
    {
        if (snapshot is null || _interpPrev is null || IsDesignMode || OvlMotion.IsReduced
            || !ReferenceEquals(snapshot, _interpCurrent) || !ReferenceEquals(snapshot, SnapshotSource?.Latest)
            || snapshot.RunMode is not (OpenVisionLab.Machine.Simulation.Engine.SimulationRunMode.RealTime or OpenVisionLab.Machine.Simulation.Engine.SimulationRunMode.FastForward)) return 1d;
        return Math.Clamp((System.Diagnostics.Stopwatch.GetTimestamp() - _interpArrivalTicks) / (double)System.Diagnostics.Stopwatch.Frequency / _interpIntervalSeconds, 0d, 1d);
    }

    // 최신 스냅샷에서 만든 항목에 직전 스냅샷과의 선형 보간을 적용한다. 직전에 없던 항목 · 종류가 바뀐 항목 · 순간이동으로 보이는 이동은 현재 값 그대로 둔다.
    private LayoutRenderItem[] ApplyInterpolation(LayoutRenderItem[] items, double t)
    {
        if (_interpPrevLayout is null || _interpCurrentLayout is null) return items;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (!_interpPrevLayout.TryGetValue(item.Item.Id, out var before) || !_interpCurrentLayout.TryGetValue(item.Item.Id, out var after) || before.Kind != after.Kind) continue;
            var distance = Math.Sqrt(((after.X - before.X) * (after.X - before.X)) + ((after.Y - before.Y) * (after.Y - before.Y)));
            if (distance > InterpTeleportMaxUnits || distance > Math.Max(item.Width, item.Height) * InterpTeleportSizeFactor) continue;
            var rotation = (after.RotationDegrees - before.RotationDegrees) % 360d;
            if (rotation > 180d) rotation -= 360d; else if (rotation < -180d) rotation += 360d;
            items[i] = item with
            {
                X = before.X + ((after.X - before.X) * t),
                Y = before.Y + ((after.Y - before.Y) * t),
                RotationDegrees = before.RotationDegrees + (rotation * t),
                MotionProgress = before.MotionProgress is { } fromProgress && after.MotionProgress is { } toProgress ? fromProgress + ((toProgress - fromProgress) * t) : item.MotionProgress
            };
        }
        return items;
    }

    // 장비 표현의 축 위치. 보간 중이면 직전 스냅샷의 같은 축 위치와 섞고, 아니면 최신 스냅샷 값. 축이 없으면 null.
    private double? InterpolatedAxisPosition(string? id, SimulationSnapshot? snapshot)
    {
        var current = snapshot?.Axes.FirstOrDefault(axis => axis.Id == id)?.Position;
        if (current is not { } to) return null;
        var t = _interpFrameT ?? InterpolationFactor(snapshot);
        if (t >= 1d || _interpPrev?.Axes.FirstOrDefault(axis => axis.Id == id)?.Position is not { } from) return to;
        return from + ((to - from) * t);
    }

    private void RenderScene(SimulationSnapshot? snapshot)
    {
        if (!ShowObservedSequenceConnections || ActiveObservedSequenceRunId is null || !IsVisible)
            ObservedSequenceConnectionOverlay.Stop(this);
        _frameMotion = false;
        _interpFrameT = InterpolationFactor(snapshot);
        _frameInterp = _interpFrameT < 1d;
        // 일시정지(RunMode.Paused)이면 시계를 멈춰 벨트 · 파동이 그 자리에서 선다(시안 r42-fx-held).
        // 편집 모드에서는 이전 실행의 일시정지 상태가 남아 모션 시계가 멈추지 않도록 해제한다.
        SceneMotionClock.IsPaused = !IsDesignMode && snapshot?.RunMode == OpenVisionLab.Machine.Simulation.Engine.SimulationRunMode.Paused;
        try { RenderSceneCore(snapshot); }
        finally { _interpFrameT = null; }
        SceneRendered?.Invoke(this, EventArgs.Empty);
        // 이번에 그린 장면에 움직이는 것(켜진 컨베이어 · 감지 중 센서 · 보간 중인 스냅샷)이 있을 때만 시계를 잡는다.
        var needClock = ((_frameMotion || _frameInterp) && !IsDesignMode) && CanPresentScene && !OvlMotion.IsReduced;
        if (needClock == _motionClockHeld) return;
        _motionClockHeld = needClock;
        if (needClock) SceneMotionClock.Acquire(OnMotionTick);
        else SceneMotionClock.Release(OnMotionTick);
    }

    private void OnMotionTick(object? sender, EventArgs e)
    {
        if (CanPresentScene) RenderScene(SnapshotSource?.Latest);
    }

    private void RenderSceneCore(SimulationSnapshot? snapshot)
    {
        RefreshFollowAvailability(snapshot);
        if (_resources is null || ActualWidth < 1 || ActualHeight < 1)
        {
            return;
        }

        LastFormattedTextPixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        LastRenderedSelectedLabelBounds = null;
        _executionMarks.Clear();
        _equipmentLabelBodies = [];
        _equipmentLabelRects.Clear();
        _equipmentLabelLines.Clear();
        _equipmentGuideRectCount = 0;
        _renderedProjection = null;
        _renderedGeometry = null;
        LastRenderedGripperValue = null;
        LastRenderedGripperText = null;
        LastRenderedWorkpiece = null;
        LastRenderedWorkpieceText = null;
        LastRenderedTransferOwnershipState = null;
        LastRenderedTransferOwnershipText = null;
        var items = ItemsSource?.ToArray() ?? Array.Empty<LayoutItem>();
        using var context = _sceneVisual.RenderOpen();
        if (items.Length == 0 && !(ReferenceUnitFrames?.Any() ?? false))
        {
            DrawLibraryDropPreview(context);
            return;
        }

        var authoredItems = items
            .Where(item => item.Component is not null)
            .OrderBy(item => item.ZIndex)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        if (authoredItems.Length > 0 || ReferenceUnitFrames?.Any() == true)
        {
            DrawAuthoredLayout(context, authoredItems, snapshot);
            DrawExecutionMarks(context, snapshot);
            if (_marqueeBounds is { } marquee)
            {
                context.DrawRectangle(_resources.MarqueeFill, _resources.MarqueePen, marquee);
            }
            DrawShiftGuide(context);
            DrawSelectionOutline(context);
            if (EditGuides?.Dragging != true) DrawRelationLines(context);
            if (EditGuides is { } guides && IsDesignMode && UseEquipmentPresentation && PickSession is null &&
                _renderedProjection is { } plan && _renderedGeometry is { } geometry)
            {
                SceneEditGuides.Draw(this, context, guides, geometry.Select(row => row.Item), (x, y) => plan.ToScreen(x, y), id =>
                {
                    var row = geometry.FirstOrDefault(rendered => rendered.Item.Id == id);
                    if (row is null) return null;
                    var shape = GetSceneGeometry(row);
                    return plan.ToScreen(shape.X, shape.Y, shape.BaseElevation + shape.VerticalHeight);
                }, _equipmentLabelRects, plan: true);
            }
            if (ShowObservedSequenceConnections && snapshot is { ObservedSequenceConnections.IsEmpty: false } &&
                _renderedProjection is { } projection && _renderedGeometry is { } renderedGeometry)
            {
                ObservedSequenceConnectionOverlay.Draw(this, context, snapshot, ActiveObservedSequenceRunId, (id, deviceId, unitId) =>
                {
                    var item = renderedGeometry.FirstOrDefault(item => item.Item.Id == id &&
                        item.Item.BehaviorBindingId == deviceId && item.Item.Component?.UnitId == unitId);
                    if (item is null) return null;
                    var shape = GetSceneGeometry(item);
                    return projection.ToScreen(shape.X, shape.Y, shape.BaseElevation + shape.VerticalHeight);
                });
            }
            else ObservedSequenceConnectionOverlay.Stop(this);
            DrawPickOverlay(context);
            DrawLibraryDropPreview(context);
            DrawLinePreview(context);
            return;
        }

        var axisItems = items.Where(item => item.Kind == LayoutItemKind.Axis).ToArray();
        var deviceItems = items.Where(item => item.Kind == LayoutItemKind.Device).ToArray();
        var railMaximum = Math.Max(0, ActualHeight - 90);
        var railMinimum = Math.Min(160, railMaximum);
        var railY = Math.Clamp(ActualHeight * 0.62, railMinimum, railMaximum);
        var railLeft = 72d;
        var railRight = Math.Max(railLeft + 160, ActualWidth - 72);
        var (worldMinimum, worldMaximum) = ResolveWorldRange(axisItems, deviceItems);
        IReadOnlyDictionary<LayoutItem, double> axisRailYs = CreateLegacyAxisRailYs(axisItems, railY);
        var deviceRailY = axisRailYs.Count == 0 ? railY : axisRailYs.Values.Min();

        foreach (var axisRailY in axisRailYs.Values)
        {
            context.DrawLine(_resources.RailPen, new Point(railLeft, axisRailY), new Point(railRight, axisRailY));
        }
        if (axisRailYs.Count > 0)
        {
            DrawRailTicks(context, railLeft, railRight, axisRailYs.Values.Max(), worldMinimum, worldMaximum);
        }

        foreach (var device in deviceItems)
        {
            DrawDevice(context, device, railLeft, railRight, deviceRailY, worldMinimum, worldMaximum);
        }

        foreach (var axis in axisItems)
        {
            DrawAxis(context, axis, snapshot, railLeft, railRight, axisRailYs[axis], worldMinimum, worldMaximum);
        }
        if (!IsDesignMode && snapshot is not null && axisRailYs.Count > 0)
        {
            var workAreaBottom = Math.Max(96, axisRailYs.Values.Min() - 38);
            var workAreaTop = Math.Max(
                56,
                workAreaBottom - Math.Clamp(ActualHeight * 0.28, 120, 240));
            DrawPickPlaceWorkpieces(
                context,
                snapshot,
                railLeft,
                railRight,
                workAreaTop,
                workAreaBottom,
                worldMinimum,
                worldMaximum);
        }
        DrawLibraryDropPreview(context);
    }

    private void DrawLinePreview(DrawingContext context)
    {
        if (LinePreview?.Candidate is not { Anchor: { } anchor } plan || _resources is null ||
            _renderedProjection is not { IsObliqueView: false } projection) return;

        var outline = new SceneViewportGeometry(plan.X, plan.Y, plan.Item.Width, plan.Item.Height, plan.Item.RotationDegrees);
        var corners = outline.GetFootprintCorners().Select(p => projection.ToScreen(p.X, p.Y)).ToArray();
        var guide = new Pen(_resources.AccentBrush, 2) { DashStyle = new DashStyle([3, 2], 0) };
        DrawPolygon(context, null, guide, corners);

        var axis = anchor.Transform;
        var angle = axis.RotationDegrees % 360 / 180;
        double dx = anchor.Size.Width / 2 * double.CosPi(angle), dy = anchor.Size.Width / 2 * double.SinPi(angle);
        var start = projection.ToScreen(axis.X - dx, axis.Y - dy);
        var end = projection.ToScreen(axis.X + dx, axis.Y + dy);
        context.DrawLine(guide, start, end);
        context.DrawEllipse(_resources.DeviceFill, new Pen(_resources.AccentBrush, 3), plan.RailOffset == 0 ? start : end, 7, 7);
    }

    // Shift로 고정한 축의 안내선: 기준(주 선택) 장치 중심을 지나 ±4000 mm, X #ef4444 · Y #22c55e, 점선 6 4(spec5:633).
    private void DrawShiftGuide(DrawingContext context)
    {
        if (_shiftGuideAlongX is not { } alongX || _pointerGesture != PointerGesture.Moving ||
            _gestureProjection is not { } projection || SelectedItem is not { IsSelected: true } primary) return;
        const double halfLength = 4000d, thickness = 1.5;
        var brush = new SolidColorBrush(alongX ? Color.FromRgb(0xEF, 0x44, 0x44) : Color.FromRgb(0x22, 0xC5, 0x5E)); brush.Freeze();
        // WPF 점선 길이는 선 두께의 배수라서 화면 픽셀 6 4가 되도록 두께로 나눈다.
        var pen = new Pen(brush, thickness) { DashStyle = new DashStyle(new[] { 6d / thickness, 4d / thickness }, 0) }; pen.Freeze();
        var center = primary.Position;
        var along = alongX ? new Vector(halfLength, 0) : new Vector(0, halfLength);
        context.DrawLine(
            pen,
            projection.ToScreen(center.X - along.X, center.Y - along.Y),
            projection.ToScreen(center.X + along.X, center.Y + along.Y));
    }

    // 고른 장치(여러 개면 모두)의 상자 윤곽: 짙은 바탕선 4 px + #f5b301 2 px. 모든 장치를 그린 뒤 맨 위 층에 그려 다른 장치에 가려도 보인다(spec5:655).
    private static readonly Pen SelectionOutlineUnderPen = CreateOutlinePen(Color.FromRgb(0x0b, 0x12, 0x20), 4);
    private static readonly Pen SimulationSelectionOutlinePen = CreateOutlinePen(SceneGuideMetrics.SimulationSelectionColor, 2);
    private static readonly Pen SelectionOutlinePen = CreateOutlinePen(Color.FromRgb(0xf5, 0xb3, 0x01), 2);

    private static Pen CreateOutlinePen(Color color, double thickness, DashStyle? dashStyle = null)
    {
        var brush = new SolidColorBrush(color); brush.Freeze();
        var pen = new Pen(brush, thickness); if (dashStyle is not null) pen.DashStyle = dashStyle; pen.Freeze();
        return pen;
    }

    // 끄는 중 카메라 바닥 FOV 점선 윤곽: #f5b301 두께 2, 점선 길이는 두께의 배수라 화면 6 4 px가 되도록 2로 나눈다.
    private static readonly Pen DropFovPen = CreateOutlinePen(Color.FromRgb(0xf5, 0xb3, 0x01), 2, new DashStyle(new[] { 3d, 2d }, 0));

    private void DrawSelectionOutline(DrawingContext context)
    {
        if (_renderedProjection is not { } projection || _renderedGeometry is not { } geometry) return;
        UpdateSelectionMotion(geometry, projection);
        var sliding = SelectionMotionAt(SelectionMotionElapsedMs) is { SlideActive: true };
        foreach (var item in geometry)
        {
            if (!IsPresentationSelected(item.Item)) continue;
            var bounds = GetBoxScreenBounds(item, projection);
            if (IsInspectionCameraScene)
            {
                bounds.Inflate(2, 2);
                context.DrawRectangle(null, SimulationSelectionOutlinePen, bounds);
                continue;
            }
            if (IsFollowEnabled || UseObservationPresentation)
            {
                bounds.Inflate(2, 2);
                context.DrawRectangle(null, SimulationSelectionOutlinePen, bounds);
                continue;
            }
            bounds.Inflate(3, 3);
            context.DrawRectangle(null, SelectionOutlineUnderPen, bounds);
            context.DrawRectangle(null, SelectionOutlinePen, bounds);
            // 시안 #r47SelectionOverlay: 투영 경계 바깥 2 px에 1 px 청록 사각형, 모서리 반경 4(A2 S7). 새 선택으로 미끄러지는 동안에는 위층(_selectionMotionVisual)이 그린다.
            if (IsObliqueView && UseEquipmentPresentation && _resources is not null && !(sliding && item.Item.Id == _selectionMotionId))
            {
                var overlay = GetBoxScreenBounds(item, projection);
                overlay.Inflate(2, 2);
                context.DrawRoundedRectangle(null, _resources.SceneSelectionPen, overlay, SceneGuideMetrics.SelectionCornerRadius, SceneGuideMetrics.SelectionCornerRadius);
            }
        }
    }

    // 시안 r47SelectionMotion(10295행) · .r47-target-ripple(1616행): 고른 장치(주 선택)가 다른 장치로 바뀌면 선택 상자가 이전 장치의 상자 자리에서 새 장치로
    // 200 ms cubic-bezier(.22,1,.36,1) 동안 옮겨 가고(왼쪽 위 기준 이동 + 크기), 같은 때 상자 가운데에서 지름 48 px · 2 px 청록 원이 320 ms ease-out으로
    // 0.3배 → 1.5배로 커지며 불투명도 .65 → 0으로 사라진다. 원은 상자 안에 붙어 있어 상자와 함께 옮겨 가고 상자 크기 비율만큼 늘어난다.
    // 처음 고를 때 · 선택을 풀었다가 고를 때 · 같은 장치를 다시 그릴 때는 움직이지 않는다. 동작 줄이기(OvlMotion.IsReduced)이면 시작하지 않는다.
    // 청록 상자는 기울인 장비 보기에서만 그리므로(위 DrawSelectionOutline) 상자 이동도 거기서만 보이고, 원은 다른 보기에서도 보인다
    // (시안은 파란 선택 윤곽이 있으면 청록 상자 테두리를 숨기고 이동 · 물결은 그대로 둔다, R345).
    private string? _selectionMotionId;
    private Rect _selectionMotionBox;
    private Rect? _selectionMotionFrom;
    private long _selectionMotionStart;
    private bool _selectionMotionShowsBox;
    private bool _selectionMotionTicking;
    private bool _selectionSlideEndDrawn;

    /// <summary>마지막으로 그린 주 선택 장치의 선택 상자(화면 좌표). 주 선택이 없으면 null.</summary>
    internal Rect? SelectionMotionTargetBox => _selectionMotionId is null ? null : _selectionMotionBox;

    internal readonly record struct SelectionMotionFrame(Rect Box, bool SlideActive, bool ShowsBox, Point RippleCenter, double RippleRadiusX, double RippleRadiusY, double RippleThickness, double RippleOpacity, bool RippleActive);

    private double SelectionMotionElapsedMs => _selectionMotionFrom is null ? double.PositiveInfinity
        : (System.Diagnostics.Stopwatch.GetTimestamp() - _selectionMotionStart) * 1000d / System.Diagnostics.Stopwatch.Frequency;

    private (double SlideMs, KeySpline SlideEase, double RippleMs, KeySpline RippleEase, double Diameter, double ScaleFrom, double ScaleTo, double OpacityFrom) SelectionMotionTiming()
    {
        var (slide, slideEase) = OvlMotion.Timing(this, "Ovl.Motion.r47SelectionMotion.Duration", "Ovl.Ease.r42-smooth", 200, new KeySpline(0.22, 1, 0.36, 1));
        var (ripple, rippleEase) = OvlMotion.Timing(this, "Ovl.Motion.r47-target-ripple.Duration", "Ovl.Ease.ease-out", 320, new KeySpline(0, 0, 0.58, 1));
        double Value(string key, double fallback) => TryFindResource(key) is double value ? value : fallback;
        return (slide.TimeSpan.TotalMilliseconds, slideEase, ripple.TimeSpan.TotalMilliseconds, rippleEase,
            Value("Ovl.Motion.r47-target-ripple.Diameter", 48), Value("Ovl.Motion.r47-target-ripple.ScaleFrom", 0.3),
            Value("Ovl.Motion.r47-target-ripple.ScaleTo", 1.5), Value("Ovl.Motion.r47-target-ripple.OpacityFrom", 0.65));
    }

    // 장면을 그릴 때마다 주 선택 장치의 선택 상자를 기억하고, 주 선택이 다른 장치로 바뀌었으면 이동 · 물결을 시작한다.
    private void UpdateSelectionMotion(IReadOnlyList<LayoutRenderItem> geometry, SceneViewportProjection projection)
    {
        if (IsInspectionCameraScene || SelectedItem is not { } selected)
        {
            // 시안: 선택이 없으면 선택 상자를 지우고 이전 선택을 잊는다(다음 선택은 움직이지 않는다).
            _selectionMotionId = null;
            _selectionMotionFrom = null;
            return;
        }

        // 선택을 바꾸는 도중(장치별 선택 표시가 먼저 바뀌고 주 선택이 뒤에 바뀜)에 그려진 장면은 건너뛴다. 이전 선택을 잊으면 이동이 시작되지 않는다.
        var primary = geometry.FirstOrDefault(item => item.Item.Id == selected.Id && IsPresentationSelected(item.Item));
        if (primary is null) return;

        var box = GetBoxScreenBounds(primary, projection);
        box.Inflate(2, 2);
        if (_selectionMotionId is { } previous && previous != primary.Item.Id && !OvlMotion.IsReduced && CanPresentScene)
        {
            _selectionMotionFrom = _selectionMotionBox;
            _selectionMotionStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _selectionSlideEndDrawn = false;
            StartSelectionMotionTicks();
        }
        _selectionMotionId = primary.Item.Id;
        _selectionMotionBox = box;
        _selectionMotionShowsBox = IsObliqueView && UseEquipmentPresentation && !IsFollowEnabled && !UseObservationPresentation;
    }

    /// <summary>진행 중인 선택 이동 · 물결의 elapsedMs 시점 모습. 진행 중이 아니거나 끝났으면 null(시험이 시간 · 가감속을 확인하는 지점).</summary>
    internal SelectionMotionFrame? SelectionMotionAt(double elapsedMs)
    {
        if (_selectionMotionFrom is not { } from || _selectionMotionId is null || OvlMotion.IsReduced || double.IsNaN(elapsedMs)) return null;
        var timing = SelectionMotionTiming();
        if (elapsedMs < 0 || elapsedMs >= Math.Max(timing.SlideMs, timing.RippleMs)) return null;
        var to = _selectionMotionBox;
        // KeySpline 진행값은 근사라 끝에서 1이 되지 않을 수 있어, 이동 시간이 지나면 새 상자 자리에 정확히 둔다.
        var eased = elapsedMs >= timing.SlideMs ? 1 : timing.SlideEase.GetSplineProgress(Math.Clamp(elapsedMs / timing.SlideMs, 0, 1));
        double Lerp(double a, double b) => a + ((b - a) * eased);
        var box = new Rect(Lerp(from.X, to.X), Lerp(from.Y, to.Y), Math.Max(0, Lerp(from.Width, to.Width)), Math.Max(0, Lerp(from.Height, to.Height)));
        var rippleActive = elapsedMs < timing.RippleMs;
        var ripple = timing.RippleEase.GetSplineProgress(Math.Clamp(elapsedMs / timing.RippleMs, 0, 1));
        var scale = timing.ScaleFrom + ((timing.ScaleTo - timing.ScaleFrom) * ripple);
        // 원은 border-box 48 px에 2 px 테두리라 선 가운데 반지름은 (24 - 1) px이고, 크기 배율이 선 두께에도 걸린다. 상자 크기 비율(이동 중 상자 변환)도 곱한다.
        var stretchX = to.Width > 0 ? box.Width / to.Width : 1;
        var stretchY = to.Height > 0 ? box.Height / to.Height : 1;
        var radius = (timing.Diameter / 2 - 1) * scale;
        return new SelectionMotionFrame(box, elapsedMs < timing.SlideMs, _selectionMotionShowsBox,
            new Point(box.X + box.Width / 2, box.Y + box.Height / 2), radius * stretchX, radius * stretchY, 2 * scale,
            rippleActive ? timing.OpacityFrom * (1 - ripple) : 0, rippleActive);
    }

    private void StartSelectionMotionTicks()
    {
        if (_selectionMotionTicking) return;
        _selectionMotionTicking = true;
        CompositionTarget.Rendering += OnSelectionMotionFrame;
    }

    // 시작 상자 · 시각은 남긴다(끝난 뒤의 SelectionMotionAt은 경과 시간으로 판단한다). 다음 이동이 시작되면 덮어쓴다.
    private void StopSelectionMotion()
    {
        if (_selectionMotionTicking) CompositionTarget.Rendering -= OnSelectionMotionFrame;
        _selectionMotionTicking = false;
        using (_selectionMotionVisual.RenderOpen()) { }
    }

    // 움직이는 동안 위층만 다시 그린다. 상자 이동이 끝나면 장면을 한 번 다시 그려 제자리 청록 상자를 장면 층에 돌려놓는다.
    private void OnSelectionMotionFrame(object? sender, EventArgs e)
    {
        var elapsed = SelectionMotionElapsedMs;
        if (!CanPresentScene || SelectionMotionAt(elapsed) is not { } frame)
        {
            StopSelectionMotion();
            if (!_selectionSlideEndDrawn) { _selectionSlideEndDrawn = true; InvalidateScene(); }
            return;
        }

        if (!frame.SlideActive && !_selectionSlideEndDrawn)
        {
            _selectionSlideEndDrawn = true;
            InvalidateScene();
        }
        using var context = _selectionMotionVisual.RenderOpen();
        if (_resources is null) return;
        if (frame.SlideActive && frame.ShowsBox)
            context.DrawRoundedRectangle(null, _resources.SceneSelectionPen, frame.Box, SceneGuideMetrics.SelectionCornerRadius, SceneGuideMetrics.SelectionCornerRadius);
        if (frame.RippleActive && frame.RippleOpacity > 0)
        {
            context.PushOpacity(frame.RippleOpacity);
            context.DrawEllipse(null, new Pen(_resources.SceneSelectionPen.Brush, frame.RippleThickness), frame.RippleCenter, frame.RippleRadiusX, frame.RippleRadiusY);
            context.Pop();
        }
    }

    // 관계선(spec5:776): 편집 뷰에서 장치 1개를 골랐을 때 그 장치가 한쪽 끝인 연결(장착 · 트리거 입력 · 조명 · 투입 컨베이어)을 맨 위 층에 그린다.
    // 여러 개 선택 · 시뮬레이션 뷰(IsDesignMode 아님) · 장비 표현이 아닌 장면에는 그리지 않는다. 선 아래 짙은 밑선(#0f172a .45, 2.5 px 더 굵게)이고 클릭은 받지 않는다(그리기만).
    // shortcut: 신호 → 장치는 신호 ID를 ChannelIds에 가진 장치 중 배치 부품이 있는 첫 장치. 끝점 해석은 선택 관련 연결만 하며(O(연결 수)), 카메라 자리(EquipmentCameraX)는 연결마다 O(부품 수)다.
    private static readonly (Color Color, double Thickness, double[]? Dash)[] RelationStyles =
    [
        (Color.FromRgb(0xf5, 0xb3, 0x01), 2.2, null),
        (Color.FromRgb(0x14, 0xb8, 0xa6), 2.2, new[] { 6 / 2.2, 4 / 2.2 }),
        (Color.FromRgb(0x38, 0xbd, 0xf8), 2.2, new[] { 2 / 2.2, 4 / 2.2 }),
        (Color.FromRgb(0xcb, 0xd5, 0xe1), 1.4, null)
    ];
    private static readonly Pen[] RelationPens = RelationStyles.Select(style => CreateOutlinePen(style.Color, style.Thickness, style.Dash is null ? null : new DashStyle(style.Dash, 0))).ToArray();
    private static readonly Pen[] RelationLabelPens = RelationStyles.Select(style => CreateOutlinePen(style.Color, 1)).ToArray();
    private static readonly Pen[] RelationUnderPens = RelationStyles.Select(style => CreateOutlinePen(Color.FromArgb(115, 0x0f, 0x17, 0x2a), style.Thickness + 2.5)).ToArray();
    private static readonly Brush RelationLabelFill = CreateFrozenBrush(Color.FromArgb(209, 0x0f, 0x17, 0x2a));
    private static readonly Brush RelationLabelText = CreateFrozenBrush(Colors.White);
    private static readonly Brush[] RelationArrowFills = RelationStyles.Select(style => CreateFrozenBrush(style.Color)).ToArray();


    private static string RelationLabel(SceneRelationKind kind) => kind switch
    {
        SceneRelationKind.Mount => OpenVisionLanguageService.T("V4Line.Mount", "장착", "Mount"),
        SceneRelationKind.TriggerInput => OpenVisionLanguageService.T("V4Line.TriggerInput", "트리거 입력", "Trigger input"),
        SceneRelationKind.Light => OpenVisionLanguageService.T("V4Line.Light", "조명", "Light"),
        _ => OpenVisionLanguageService.T("R24.Field.materialCarrier")
    };

    private void DrawRelationLines(DrawingContext context)
    {
        if (!IsDesignMode || !UseEquipmentPresentation || _renderedProjection is not { } projection || _renderedGeometry is not { } geometry) return;
        LayoutRenderItem? selected = null;
        foreach (var item in geometry)
        {
            if (!item.Item.IsSelected) continue;
            if (selected is not null) return;
            selected = item;
        }
        if (selected?.Item.Component is not { } selectedComponent) return;

        var byId = new Dictionary<string, LayoutRenderItem>(StringComparer.Ordinal);
        var axisComponents = new Dictionary<string, string>(StringComparer.Ordinal);
        var bindingComponents = new Dictionary<string, string>(StringComparer.Ordinal);
        var conveyorIds = new HashSet<string>(StringComparer.Ordinal);
        var cameras = new List<SceneRelationCamera>();
        var feeds = new List<SceneRelationFeed>();
        foreach (var item in geometry)
        {
            if (item.Item.Component is not { } component) continue;
            byId.TryAdd(component.Id, item);
            if (component.BehaviorBindingId is { Length: > 0 } binding) bindingComponents.TryAdd(binding, component.Id);
            if (LayoutComponentAuthoringService.IsMaterialCarrier(component, component.UnitId, EquipmentDevices ?? []))
                conveyorIds.Add(component.Id);
            switch (item.Item.Kind)
            {
                case LayoutItemKind.LinearStage when component.BehaviorBindingId is { Length: > 0 } axisId: axisComponents.TryAdd(axisId, component.Id); break;
                case LayoutItemKind.FeedPosition or LayoutItemKind.ExitPosition:
                    feeds.Add(new SceneRelationFeed(component.Id, component.MaterialConveyorId)); break;
                case LayoutItemKind.Camera when EquipmentDevice(item)?.Camera is { } camera:
                    cameras.Add(new SceneRelationCamera(component.Id, camera.Geometry is { } cameraGeometry ? cameraGeometry.AxisId : camera.NumericalInput?.AxisId,
                        camera.IsHardwareTrigger, camera.TriggerInputChannelId, camera.LightChannelId));
                    break;
            }
        }
        var channelComponents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var device in EquipmentDevices ?? [])
            if (bindingComponents.TryGetValue(device.Id, out var deviceComponent))
                foreach (var channel in device.ChannelIds) channelComponents.TryAdd(channel, deviceComponent);

        var edges = SceneRelationLines.Collect(selectedComponent.Id, cameras, feeds, axisComponents, channelComponents, conveyorIds);
        if (edges.Count == 0) return;
        var authored = GetAuthoredItems();
        var snapshot = SnapshotSource?.Latest;
        SceneViewportGeometry GeometryOf(LayoutRenderItem item) => GetEquipmentSceneGeometry(item, EquipmentAxes, EquipmentDevices, () => authored, snapshot);
        Point TopCenter(LayoutRenderItem item) { var g = GeometryOf(item); return projection.ToScreen(g.X, g.Y, g.BaseElevation + g.VerticalHeight); }

        var drawn = new List<(SceneRelationKind Kind, Point[] Points, Point Anchor, bool AnchorIsTopLeft)>(edges.Count);
        foreach (var edge in edges)
        {
            if (!byId.TryGetValue(edge.SubjectId, out var subject) || !byId.TryGetValue(edge.TargetId, out var target)) continue;
            if (edge.Kind == SceneRelationKind.FeedConveyor && subject.Item.UnitId != target.Item.UnitId) continue;
            if (ReadLocalValue(EditGuidesProperty) != DependencyProperty.UnsetValue &&
                EditGuides?.Links.Any(link => link.ExistingPlanLine && link.SubjectId == edge.SubjectId && link.TargetId == edge.TargetId) != true) continue;
            Point[] points;
            var anchorIsTopLeft = false;
            if (edge.Kind == SceneRelationKind.Mount)
            {
                var cameraBox = GeometryOf(subject);
                var cameraTop = cameraBox.BaseElevation + cameraBox.VerticalHeight;
                if (target.Item.Kind == LayoutItemKind.LinearStage)
                {
                    // 브래킷 줄(R1e): 카메라 윗면 → 팔 → 기둥 → 이송 블록 윗면. 이송 블록 자리는 위 장비 그리기와 같은 식이다.
                    var axisId = target.Item.BehaviorBindingId;
                    var carriageX = target.Item.Component!.Transform.X + (snapshot?.Axes.FirstOrDefault(axis => axis.Id == axisId)?.Position ?? EquipmentAxis(target)?.HomePosition ?? 0) + 30;
                    points = SceneRelationLines.MountBracketPath(cameraBox.X, subject.Y, cameraTop, carriageX, target.Y, 50).Select(p => projection.ToScreen(p.X, p.Y, p.Z)).ToArray();
                    anchorIsTopLeft = true; // 이름표는 기둥 아래쪽(이송 블록 끝점) 오른쪽
                }
                else
                {
                    var end = SceneRelationLines.MountEndpoint(GeometryOf(target), cameraBox.X);
                    points = [projection.ToScreen(cameraBox.X, cameraBox.Y, cameraTop), projection.ToScreen(end.X, end.Y, end.Z)];
                }
            }
            else points = [TopCenter(subject), TopCenter(target)];
            if (points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))) continue;
            var anchor = anchorIsTopLeft ? new Point(points[^1].X + 6, points[^1].Y + 4) : new Point((points[0].X + points[^1].X) / 2, (points[0].Y + points[^1].Y) / 2);
            drawn.Add((edge.Kind, points, anchor, anchorIsTopLeft));
        }
        if (drawn.Count == 0) return;

        foreach (var line in drawn)
        {
            var style = (int)line.Kind;
            for (var i = 1; i < line.Points.Length; i++) context.DrawLine(RelationUnderPens[style], line.Points[i - 1], line.Points[i]);
            for (var i = 1; i < line.Points.Length; i++) context.DrawLine(RelationPens[style], line.Points[i - 1], line.Points[i]);
            if (line.Kind == SceneRelationKind.Mount && line.Points.Length >= 2)
            {
                var tip = line.Points[^1]; var back = line.Points[^2];
                var direction = tip - back;
                if (direction.Length > 0.5)
                {
                    direction.Normalize();
                    var side = new Vector(-direction.Y, direction.X);
                    var arrow = new StreamGeometry();
                    using (var arrowContext = arrow.Open())
                    {
                        arrowContext.BeginFigure(tip, true, true);
                        arrowContext.LineTo(tip - direction * 9 + side * 4.5, true, false);
                        arrowContext.LineTo(tip - direction * 9 - side * 4.5, true, false);
                    }
                    arrow.Freeze();
                    context.DrawGeometry(RelationArrowFills[style], null, arrow);
                }
            }
        }

        // 편집 화면의 장치·신호 이름은 두 시점이 공유하는 SceneEditGuides에서 한 번만 그린다.
        if (EditGuides is not null) return;
        // 이름표: 글자 11 px 흰색, 바탕 #0f172a(.82) + 선 색 테두리. 겹치면 아래로 16 px씩 비킨다(최대 10번).
        var texts = drawn.Select(line => GetText(RelationLabel(line.Kind), 11, RelationLabelText)).ToArray();
        var rects = drawn.Select((line, i) => line.AnchorIsTopLeft
            ? new Rect(line.Anchor.X, line.Anchor.Y, texts[i].Width + 10, texts[i].Height + 4)
            : new Rect(line.Anchor.X - (texts[i].Width + 10) / 2, line.Anchor.Y - (texts[i].Height + 4) / 2, texts[i].Width + 10, texts[i].Height + 4)).ToArray();
        var placed = SceneRelationLines.StackLabels(rects);
        for (var i = 0; i < drawn.Count; i++)
        {
            context.DrawRectangle(RelationLabelFill, RelationLabelPens[(int)drawn[i].Kind], placed[i]);
            context.DrawText(texts[i], new Point(placed[i].X + 5, placed[i].Y + 2));
        }
    }

    private void DrawLibraryDropPreview(DrawingContext context)
    {
        if (_libraryDropPreviewPoint is not { } point)
        {
            return;
        }

        context.DrawEllipse(_resources!.MarqueeFill, _resources.MarqueePen, point, 13, 13);
        context.DrawLine(_resources.SelectionPen, point + new Vector(-8, 0), point + new Vector(8, 0));
        context.DrawLine(_resources.SelectionPen, point + new Vector(0, -8), point + new Vector(0, 8));
        if (CreateDropProjection() is not { CanMapToWorld: true } projection) return;

        var world = GetDropWorldPoint(projection, point);
        if (_libraryDropPreviewKind is { } drop && LayoutComponentAuthoringFactory.GetDefaultSize(drop.Kind, drop.PresetId) is { } size)
        {
            // 상자는 장면과 같은 투영으로 바닥(높이 0)에 그린다. 외곽은 선택 윤곽과 같은 #f5b301(spec5:758).
            var corners = GetDropBoxScreenCorners(projection, world, size.Width, size.Height);
            DrawPolygon(context, null, SelectionOutlineUnderPen, corners);
            DrawPolygon(context, null, SelectionOutlinePen, corners);
            // 카메라는 장치 상자와 같은 중심의 바닥 FOV를 점선 윤곽으로 함께 그린다(채움 없음, spec5:758).
            if (drop.Kind == LayoutComponentKind.Camera && LayoutComponentAuthoringFactory.GetDefaultCameraFov(drop.CameraInputKind) is { } fov)
            {
                DrawPolygon(context, null, DropFovPen, GetDropBoxScreenCorners(projection, world, fov.Width, fov.Height));
            }
        }

        var guide = string.Format(
            CultureInfo.InvariantCulture,
            OpenVisionLanguageService.T("Scene.LibraryDrop.Guide", "X {0} · Y {1} mm · 놓을 자리에서 놓기 · Esc: 취소", "X {0} · Y {1} mm · Release to drop here · Esc: Cancel"),
            world.X.ToString("0", CultureInfo.InvariantCulture),
            world.Y.ToString("0", CultureInfo.InvariantCulture));
        var text = GetText(guide, 12, _resources.TextPrimary, Math.Max(1, ActualWidth - 24));
        var guideRect = new Rect(12, Math.Max(2, ActualHeight - text.Height - 14), text.Width + 12, text.Height + 6);
        context.DrawRoundedRectangle(DropGuideBackground, null, guideRect, 4, 4);
        context.DrawText(text, new Point(guideRect.Left + 6, guideRect.Top + 3));
    }

    private static readonly Brush DropGuideBackground = CreateFrozenBrush(Color.FromArgb(0xCC, 0x0b, 0x12, 0x20));

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color); brush.Freeze();
        return brush;
    }

    // 장치 중심(world) · 크기로 만든 상자 바닥 네 모서리의 화면 좌표. 순서는 왼쪽 위 · 오른쪽 위 · 오른쪽 아래 · 왼쪽 아래(세계 좌표 기준).
    internal static Point[] GetDropBoxScreenCorners(SceneViewportProjection projection, Point world, double width, double height) =>
    [
        projection.ToScreen(world.X - width / 2, world.Y - height / 2),
        projection.ToScreen(world.X + width / 2, world.Y - height / 2),
        projection.ToScreen(world.X + width / 2, world.Y + height / 2),
        projection.ToScreen(world.X - width / 2, world.Y + height / 2)
    ];

    private void DrawAuthoredLayout(
        DrawingContext context,
        IReadOnlyList<LayoutItem> items,
        SimulationSnapshot? snapshot)
    {
        if (_resources is null) return;

        var authoredGeometry = CreateRenderItems((ReferenceUnitFrames ?? []).Concat(items).ToArray(), snapshot);
        var observationGeometry = authoredGeometry.Concat(CreateUnitWorkpieceVisuals(authoredGeometry, snapshot)).ToArray();
        var geometry = GetPresentationGeometry(observationGeometry).ToArray();
        var projection = _pointerGesture is PointerGesture.Panning or PointerGesture.Orbiting
            ? CreateProjection(geometry) : _gestureProjection ?? CreateProjection(geometry);
        if (IsFollowing && _pointerGesture == PointerGesture.None && snapshot is not null)
            projection = ApplyFollowing(observationGeometry, snapshot, projection);
        if (IsSelectionFollowing && _pointerGesture == PointerGesture.None && CenterOnSelection(observationGeometry, projection) is { } centered) projection = centered;
        _renderedProjection = projection;
        _renderedGeometry = geometry;
        if (UseEquipmentPresentation)
        {
            DrawEquipmentLayout(context, geometry, snapshot, projection);
            DrawPartHighlightPulse(context, geometry, projection);
            return;
        }
        if (IsObliqueView)
        {
            DrawObliqueLayout(context, geometry, snapshot, projection);
            // 시뮬레이션: 장비 배치와 같은 이름 글자 · FOV 점선 · 축척 막대를 도형 위에 그리기만 한다(장비 도형 · 판정은 그대로).
            if (IsFollowEnabled) DrawEquipmentLayout(context, geometry, snapshot, projection, annotationsOnly: true);
            DrawPartHighlightPulse(context, geometry, projection);
            return;
        }

        var compactLabels = projection.Scale < 1.15d;
        var showRuntimeState = !IsDesignMode && snapshot is not null;
        var viewerDetails = IsFollowEnabled
            ? GetViewerDetailFaces(geometry, snapshot, projection).ToLookup(face => face.Item.Item.Id)
            : null;

        foreach (var renderItem in geometry)
        {
            if (viewerDetails is not null && HasViewerDetail(renderItem))
            {
                DrawViewerDetailFaces(context, viewerDetails[renderItem.Item.Id]);
                continue;
            }
            var center = projection.ToScreen(renderItem.X, renderItem.Y);
            var width = Math.Max(8, renderItem.Width * projection.Scale);
            var height = Math.Max(8, renderItem.Height * projection.Scale);
            var bounds = new Rect(center.X - (width / 2), center.Y - (height / 2), width, height);
            var selected = renderItem.Item.IsSelected && !IsFollowEnabled;
            var (componentFill, componentOutline) = GetComponentSurfaceStyle(renderItem);

            if (HasCompositeBody(renderItem.Item.Kind)) DrawSchematicBody(context, renderItem, projection);
            double fxOpacity = 1d, fxOffsetY = 0d;
            var sceneFx = showRuntimeState && renderItem.Item.Kind == LayoutItemKind.Workpiece && TryGetSceneFx(renderItem.Item.Id, out fxOpacity, out fxOffsetY);
            if (sceneFx)
            {
                context.PushOpacity(fxOpacity);
                context.PushTransform(new TranslateTransform(0, fxOffsetY));
            }
            context.PushTransform(new RotateTransform(renderItem.RotationDegrees, center.X, center.Y));
            switch (renderItem.Item.Kind)
            {
                case LayoutItemKind.MachineFrame:
                    break;

                case LayoutItemKind.LinearStage:
                    var axis = snapshot?.Axes.FirstOrDefault(item =>
                        string.Equals(item.Id, renderItem.Item.BehaviorBindingId, StringComparison.Ordinal));
                    if (showRuntimeState && axis is not null)
                    {
                        var stageState = compactLabels
                            ? SceneStatusText.Axis(axis.Position, axis.State, rotary: false)
                            : $"{axis.Position:F1} mm  {SceneStatusText.AxisState(axis.State)}";
                        DrawStatusBadge(
                            context,
                            stageState,
                            bounds.Left + 4,
                            bounds.Bottom - 17,
                            9,
                            _resources.TextPrimary);
                    }
                    break;

                case LayoutItemKind.RotaryStage:
                    context.DrawEllipse(
                        componentFill,
                        componentOutline,
                        center,
                        bounds.Width / 2,
                        bounds.Height / 2);
                    context.DrawEllipse(
                        _resources.DeviceFill,
                        _resources.StructurePen,
                        center,
                        Math.Max(4, bounds.Width * 0.16),
                        Math.Max(4, bounds.Height * 0.16));
                    context.DrawLine(
                        _resources.SelectionPen,
                        new Point(center.X, center.Y - (bounds.Height * 0.16)),
                        new Point(center.X, bounds.Top + 5));
                    var rotaryAxis = snapshot?.Axes.FirstOrDefault(item =>
                        string.Equals(item.Id, renderItem.Item.BehaviorBindingId, StringComparison.Ordinal));
                    if (showRuntimeState && rotaryAxis is not null)
                    {
                        var stageState = compactLabels
                            ? SceneStatusText.Axis(rotaryAxis.Position, rotaryAxis.State, rotary: true)
                            : $"{rotaryAxis.Position:F1} deg  {SceneStatusText.AxisState(rotaryAxis.State)}";
                        DrawStatusBadge(
                            context,
                            stageState,
                            bounds.Left + 4,
                            bounds.Bottom - 17,
                            9,
                            _resources.TextPrimary);
                    }
                    break;

                case LayoutItemKind.DigitalIo:
                    context.DrawRoundedRectangle(componentFill, componentOutline, bounds, 2, 2);
                    DrawText(context, renderItem.IsDetected == true ? "ON" : "OFF", bounds.Left + 3, bounds.Top + 3, 10, _resources!.TextPrimary);
                    break;

                case LayoutItemKind.DigitalSensor:
                    var isDetected = renderItem.IsDetected == true;
                    DrawSensorField(context, bounds, center, isDetected);
                    if (showRuntimeState && isDetected && !OvlMotion.IsReduced)
                    {
                        _frameMotion = true;
                        DrawSensorWave(context, center);
                    }
                    context.DrawRoundedRectangle(
                        componentFill,
                        componentOutline,
                        bounds,
                        4,
                        4);
                    context.DrawEllipse(_resources.VisionBrush, _resources.VisionPen, center, 3.5, 3.5);
                    if (showRuntimeState)
                    {
                        var indicatorCenter = new Point(center.X, bounds.Top + Math.Min(8, bounds.Height * 0.18));
                        var indicatorRadius = Math.Max(5, Math.Min(7, bounds.Width * 0.38));
                        context.DrawEllipse(
                            _resources.DeviceFill,
                            isDetected ? _resources.SensorOnPen : _resources.VisionPen,
                            indicatorCenter,
                            indicatorRadius,
                            indicatorRadius);
                        DrawText(
                            context,
                            isDetected ? "1" : "0",
                            indicatorCenter.X - 3,
                            indicatorCenter.Y - 7,
                            9.5,
                            isDetected ? _resources.SensorOnBrush : _resources.VisionBrush);
                    }
                    break;

                case LayoutItemKind.PneumaticCylinder:
                    var cylinderState = renderItem.CylinderState
                        ?? PneumaticCylinderState.Retracted;
                    var motionProgress = Math.Clamp(renderItem.MotionProgress ?? 0d, 0d, 1d);
                    var cylinderActive = cylinderState == PneumaticCylinderState.Extended;
                    var cylinderFaulted = cylinderState == PneumaticCylinderState.Fault;
                    if (showRuntimeState)
                    {
                        var travelStart = bounds.Left + 8;
                        var travelEnd = bounds.Right - 8;
                        var travelY = bounds.Bottom - 7;
                        context.DrawLine(
                            _resources.StructurePen,
                            new Point(travelStart, travelY),
                            new Point(travelEnd, travelY));
                        var marker = new Point(
                            travelStart + ((travelEnd - travelStart) * motionProgress),
                            travelY);
                        context.DrawEllipse(
                            cylinderFaulted ? _resources.FaultBrush : _resources.AccentBrush,
                            null,
                            marker,
                            3.5,
                            3.5);
                        DrawStatusBadge(
                            context,
                            SceneStatusText.Cylinder(cylinderState),
                            bounds.Left + 4,
                            bounds.Top + 3,
                            8.5,
                            cylinderFaulted
                                ? _resources.FaultBrush
                                : cylinderActive ? _resources.SensorOnBrush : _resources.TextPrimary);
                    }
                    break;

                case LayoutItemKind.Conveyor:
                    var conveyorRunning = renderItem.ConveyorRunning == true;
                    var conveyorDirection = renderItem.ConveyorDirection ?? ConveyorDirection.Forward;
                    var arrowDirection = conveyorDirection == ConveyorDirection.Forward ? 1d : -1d;
                    if (showRuntimeState && conveyorRunning)
                    {
                        // 동작 줄이기가 아니면 화살표를 한 간격(너비 .22)씩 .6s마다 흐름 방향으로 밀고, 간격 단위로 되감기며 벨트 폭 밖은 그리지 않는다(모션 없을 때는 -1..1 세 개 그대로).
                        var animateBelt = !OvlMotion.IsReduced;
                        var arrowSpacing = bounds.Width * 0.22;
                        var beltShift = animateBelt ? arrowDirection * SceneMotionClock.BeltPhase() * arrowSpacing : 0d;
                        _frameMotion |= animateBelt;
                        for (var arrowIndex = animateBelt ? -2 : -1; arrowIndex <= (animateBelt ? 2 : 1); arrowIndex++)
                        {
                            var arrowX = center.X + beltShift + (arrowIndex * arrowSpacing);
                            var arrowTailX = arrowX - (6 * arrowDirection);
                            if (animateBelt && (Math.Min(arrowX, arrowTailX) < bounds.Left || Math.Max(arrowX, arrowTailX) > bounds.Right)) continue;
                            context.DrawLine(
                                _resources.AxisPen,
                                new Point(arrowX - (6 * arrowDirection), center.Y - 5),
                                new Point(arrowX, center.Y));
                            context.DrawLine(
                                _resources.AxisPen,
                                new Point(arrowX - (6 * arrowDirection), center.Y + 5),
                                new Point(arrowX, center.Y));
                        }
                    }
                    if (showRuntimeState)
                    {
                        var conveyorState = SceneStatusText.Conveyor(conveyorRunning, conveyorDirection, compactLabels);
                        DrawStatusBadgeAtRight(
                            context,
                            conveyorState,
                            bounds.Right - 4,
                            bounds.Top + 4,
                            9,
                            conveyorRunning ? _resources.AccentBrush : _resources.TextSecondary);
                    }
                    break;

                case LayoutItemKind.Workpiece:
                    var inspectionState = renderItem.InspectionState
                        ?? WorkpieceInspectionState.Pending;
                    var transferState = renderItem.TransferOwnershipState;
                    var transferFaulted = transferState == WaferHandlerOwnershipState.InterlockFault;
                    var inspectionFailed = inspectionState == WorkpieceInspectionState.Failed;
                    var inspectionPassed = inspectionState == WorkpieceInspectionState.Passed;
                    context.DrawRoundedRectangle(
                        transferFaulted || inspectionFailed ? _resources!.FaultFill : inspectionPassed || transferState is not null ? _resources!.DeviceFill : _resources!.ProductPendingFill,
                        selected
                            ? _resources.SelectionPen
                            : transferFaulted || inspectionFailed
                                ? _resources.FaultPen
                                : transferState == WaferHandlerOwnershipState.Handler
                                    ? _resources.SensorOnPen
                                    : transferState == WaferHandlerOwnershipState.Destination
                                        ? _resources.AxisPen
                                : inspectionPassed ? _resources.SensorOnPen : _resources.ProductPendingPen,
                        bounds,
                        4,
                        4);
                    if (showRuntimeState)
                    {
                        if (transferState is not null)
                        {
                            var transferCode = SceneStatusText.Transfer(transferState.Value);
                            var transferBrush = transferState switch
                            {
                                WaferHandlerOwnershipState.Handler => _resources.SensorOnBrush,
                                WaferHandlerOwnershipState.Destination => _resources.AccentBrush,
                                WaferHandlerOwnershipState.InterlockFault => _resources.FaultBrush,
                                _ => _resources.TextSecondary
                            };
                            LastRenderedTransferOwnershipState = transferState;
                            LastRenderedTransferOwnershipText = transferCode;
                            DrawStatusBadge(
                                context,
                                transferCode,
                                bounds.Left + 3,
                                bounds.Top + 3,
                                8,
                                transferBrush);
                        }
                        var inspectionCode = SceneStatusText.Inspection(inspectionState);
                        DrawStatusBadge(
                            context,
                            inspectionCode,
                            bounds.Left + 3,
                            bounds.Bottom - 15,
                            8,
                            inspectionFailed
                                ? _resources.FaultBrush
                                : inspectionPassed ? _resources.SensorOnBrush : _resources.TextSecondary);
                    }
                    break;

                case LayoutItemKind.FeedPosition:
                case LayoutItemKind.ExitPosition:
                    context.DrawRoundedRectangle(_resources!.ConveyorComponentFill, selected ? _resources.SelectionPen : _resources.AxisPen, bounds, 3, 3);
                    DrawStatusBadge(context, renderItem.Item.Kind == LayoutItemKind.FeedPosition ? "⇥" : "⇤", bounds.Left + 4, bounds.Top + 3, 14, _resources.TextPrimary);
                    break;

                case LayoutItemKind.Robot:
                    // 2D 평면·빗면 경로: 로봇은 바닥 원과 팔 선으로 그린다(3D 장면과 장비 경로는 따로 그린다).
                    context.DrawEllipse(componentFill, componentOutline, center, bounds.Width / 2, bounds.Height / 2);
                    context.DrawLine(_resources.StructurePen, center, new Point(bounds.Right, center.Y));
                    break;

                case LayoutItemKind.Camera:
                    break;
            }
            context.Pop();
            if (sceneFx)
            {
                context.Pop();
                context.Pop();
            }
        }

        if (showRuntimeState) DrawOneShotMotions(context, geometry, projection);
        DrawPartHighlightPulse(context, geometry, projection);

        foreach (var item in geometry.Where(item => item.Item.IsSelected))
        {
            if (UseEquipmentPresentation)
            {
                var pen = new Pen(_resources!.AccentBrush, 2 * Math.Min(ActualWidth / 1000d, ActualHeight / 600d)) { DashStyle = new DashStyle([5, 3], 0) };
                var footprint = GetSceneGeometry(item) with { Width = item.Width + 12, Height = item.Height + 12 };
                DrawPolygon(context, null, pen, footprint.GetFootprintCorners().Select(point => projection.ToScreen(point.X, point.Y, item.BaseElevation + item.VerticalHeight)).ToArray());
            }
            DrawSelectedComponentLabel(context, item, projection);
        }

        if (IsFollowEnabled && geometry.Length > 0) DrawScaleBar(context, projection);

        if (!IsDesignMode || !IsPlacementMoveEnabled || UseEquipmentPresentation)
        {
            return;
        }

        var selectedItems = geometry.Where(item => item.Item.IsSelected).ToArray();
        if (selectedItems is [var transformItem])
        {
            DrawTransformHandles(context, transformItem, projection);
        }
        else if (selectedItems.Length > 1)
        {
            DrawSelectionTransformHandles(context, selectedItems, projection);
        }
    }

    private VirtualAxisDefinition? EquipmentAxis(LayoutRenderItem item) => EquipmentAxis(item, EquipmentAxes);
    internal static VirtualAxisDefinition? EquipmentAxis(LayoutRenderItem item, IEnumerable<VirtualAxisDefinition>? axes) => axes?.FirstOrDefault(axis => axis.Id == item.Item.BehaviorBindingId);
    private DeviceDefinition? EquipmentDevice(LayoutRenderItem item) => EquipmentDevice(item, EquipmentDevices);
    internal static DeviceDefinition? EquipmentDevice(LayoutRenderItem item, IEnumerable<DeviceDefinition>? devices) => devices?.FirstOrDefault(device => device.Id == item.Item.BehaviorBindingId);

    internal static Rect SensorDetectionBounds(LayoutRenderItem sensor, double? detectionCenterY) => detectionCenterY is { } centerY
        ? new Rect(sensor.X - sensor.Width / 2, centerY - sensor.Height / 2, sensor.Width, sensor.Height)
        : Bounds(GetSceneGeometry(sensor).GetFootprintCorners());

    private double EquipmentCameraX(LayoutRenderItem item) => EquipmentCameraFieldPosition(item, EquipmentAxes, EquipmentDevices, GetAuthoredItems(), SnapshotSource?.Latest).X;

    internal static (double X, double Y) EquipmentCameraFieldPosition(LayoutRenderItem item, IEnumerable<VirtualAxisDefinition>? axes,
        IEnumerable<DeviceDefinition>? devices, IReadOnlyList<LayoutItem> authoredItems, SimulationSnapshot? snapshot)
    {
        // 3D FieldY와 촬영 입력 해석이 같은 장착 좌표를 쓴다.
        var camera = EquipmentDevice(item, devices)?.Camera;
        if (camera is null || item.Item.Component is not { } cameraPart) return (item.X, camera?.Geometry?.CenterY ?? 0);
        var components = authoredItems.Where(part => part.Component is not null).Select(part => part.Component!).ToArray();
        return LayoutMountResolver.ResolveCameraPosition(components, LayoutMountResolver.AxisPositions(axes ?? [], snapshot?.Axes ?? []), cameraPart, camera, item.X);
    }

    private SceneViewportGeometry GetEquipmentSceneGeometry(LayoutRenderItem item) => GetEquipmentSceneGeometry(item, EquipmentAxes, EquipmentDevices, GetAuthoredItems, SnapshotSource?.Latest);

    internal static SceneViewportGeometry GetEquipmentSceneGeometry(LayoutRenderItem item, IEnumerable<VirtualAxisDefinition>? axes, IEnumerable<DeviceDefinition>? devices, Func<IReadOnlyList<LayoutItem>> authoredItems, SimulationSnapshot? snapshot) => item.Item.Kind switch
    {
        LayoutItemKind.Conveyor => new(item.X, item.Y, item.Width, item.Height, 0, 0, 80),
        LayoutItemKind.LinearStage => new(item.Item.Component!.Transform.X + (EquipmentAxis(item, axes)?.SoftLimitMax ?? item.Width) / 2 + 30, item.Y,
            (EquipmentAxis(item, axes)?.SoftLimitMax ?? item.Width) + 80, 36, 0, 0, 50),
        LayoutItemKind.DigitalSensor => new(item.X, item.Y + 9, 18, 18, 0, 0, 104),
        LayoutItemKind.PneumaticCylinder => new(item.X, item.Y, 48, 60, 0, 78, 34),
        LayoutItemKind.Camera => new(EquipmentCameraFieldPosition(item, axes, devices, authoredItems(), snapshot).X, item.Y, 40, 40, 0, item.BaseElevation + item.VerticalHeight - 36, 36),
        LayoutItemKind.DigitalIo => new(item.X, item.Y, 24, 24, 0, 0, 150),
        LayoutItemKind.FeedPosition => new(item.X, item.Y, item.Width, 120, 0, 80, 4),
        LayoutItemKind.ExitPosition when item.Item.Component?.MaterialRoute == "NG" => new(item.X, item.Y, item.Width, 64, 0, 0, 46),
        LayoutItemKind.ExitPosition => new(item.X, item.Y, item.Width, 120, 0, 80, 4),
        _ => GetSceneGeometry(item)
    };

    /// <summary>그룹 멤버 풋프린트(중심 좌표 · 폭 · 높이 · 회전)를 모두 덮는 레이아웃 평면 축 정렬 사각형에 margin을 더한 외곽. 멤버가 없으면 Rect.Empty.</summary>
    internal static Rect GroupOutlineBounds(IEnumerable<(double X, double Y, double Width, double Height, double Rotation)> footprints, double margin)
    {
        var corners = footprints.SelectMany(f => new SceneViewportGeometry(f.X, f.Y, f.Width, f.Height, f.Rotation).GetFootprintCorners()).ToArray();
        if (corners.Length == 0) return Rect.Empty;
        var left = corners.Min(point => point.X) - margin;
        var top = corners.Min(point => point.Y) - margin;
        return new Rect(left, top, corners.Max(point => point.X) + margin - left, corners.Max(point => point.Y) + margin - top);
    }

    // annotationsOnly: 시뮬레이션 기울인 보기에서 이미 그린 도형 위에 글자 · 점선 · 안내만 덧그린다(바닥판 · 격자 · 장치 상자는 건너뜀).
    private void DrawEquipmentLayout(DrawingContext context, IReadOnlyList<LayoutRenderItem> items, SimulationSnapshot? snapshot, SceneViewportProjection projection, bool annotationsOnly = false)
    {
        var pixelScale = IsInspectionCameraScene ? 1 : Math.Min(ActualWidth / 1000, ActualHeight / 600);
        _equipmentLabelRects.Clear();
        _equipmentLabelLines.Clear();
        _equipmentGuideRectCount = 0;
        _equipmentLabelBodies = GetEquipmentLabelBodies(items, projection);
        var model = items.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.Workpiece);
        if (model is not null && snapshot is not null)
        {
            var samples = snapshot.LayoutComponents.Where(component => component.Id.StartsWith("__manual-sample-", StringComparison.Ordinal) && component.IsWorkpiecePresent == true)
                .Select(component =>
                {
                    var visual = new LayoutComponentDefinition { Id = component.Id, Name = component.WorkpieceInstanceId ?? component.Name, Kind = LayoutComponentKind.Workpiece,
                        UnitId = model.Item.UnitId, Transform = new Transform2D { X = component.X, Y = component.Y }, Size = new Size2D { Width = component.Width, Height = component.Height },
                        VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = Math.Abs(component.Y) <= 66 ? 80 : 0, Height = model.VerticalHeight } };
                    return CreateRenderItems(new[] { new LayoutItem(visual, 1, false) }, snapshot)[0];
                });
            items = items.Concat(samples).ToArray();
        }
        // 축 표시 원점: 선택 장치가 속한 유닛(없으면 첫 유닛) 바닥판의 뒤 왼쪽 모서리.
        var selectedUnitId = items.FirstOrDefault(item => IsPresentationSelected(item.Item))?.Item.UnitId;
        (double X, double Y)? guideOrigin = null;
        var guideOriginIsSelectedUnit = false;
        var unitPlates = new List<(string? UnitId, double Left, double Right, double Back, double Front)>();
        foreach (var group in items.Where(item => item.Item.Kind is not (LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece)).GroupBy(item => item.Item.UnitId))
        {
            var footprints = group.SelectMany(item => GetEquipmentSceneGeometry(item).GetFootprintCorners()).ToArray();
            if (footprints.Length == 0) continue;
            var left = footprints.Min(point => point.X) - 50;
            var right = footprints.Max(point => point.X) + 50;
            var back = footprints.Min(point => point.Y) - 50;
            var front = footprints.Max(point => point.Y) + 50;
            if (guideOrigin is null || !guideOriginIsSelectedUnit && group.Key == selectedUnitId)
            {
                guideOrigin = (left, back);
                guideOriginIsSelectedUnit = group.Key == selectedUnitId;
            }
            unitPlates.Add((group.Key, left, right, back, front));
        }
        // 시각 QA P-03 · X-05 · P-09 · S-05: 이름표를 놓기 전에 축 표시 · 축척 막대 · 머리말 · 바닥(범례 · 선택 카드) · 떠 있는 카드 자리를 먼저 막아 둔다.
        ReserveEquipmentGuideAreas(projection, IsObliqueView ? guideOrigin : null);
        foreach (var (unitId, left, right, back, front) in unitPlates)
        {
            if (!annotationsOnly)
            {
                Flat(left, back, right, front, 0, "#E3EAF1", "#B7C4CF");
                for (var x = Math.Ceiling(left / 100) * 100; x <= right; x += 100) Segment(x, back, x, front, 0, "#C3CED8", .6);
                for (var y = Math.Ceiling(back / 100) * 100; y <= front; y += 100) Segment(left, y, right, y, 0, "#C3CED8", .6);
            }
            var unit = items.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.MachineFrame && item.Item.UnitId == unitId);
            if (unit is not null) Label(left + 10, front - 12, 0, unit.Item.Id.StartsWith("__unit-base-", StringComparison.Ordinal) && unit.Item.Name.EndsWith(" 받침대", StringComparison.Ordinal) ? unit.Item.Name[..^4] : unit.Item.Name, _resources!.TextSecondary.ToString(), 12, false, false, _resources.SceneUnitLabelBrush);
        }
        var multiSelected = items.Count(item => item.Item.IsSelected) > 1;
        var zonesDrawn = false;
        var rejectBins = UseSequenceRejectPresentation && IsObliqueView && !annotationsOnly
            ? Scene3DModelBuilder.BuildSequenceRejectBins(items, EquipmentDevices) : [];
        DrawSequenceRejectBins(context, projection, rejectBins, behind: true);
        foreach (var item in items.Where(item => item.Item.Kind != LayoutItemKind.MachineFrame).OrderBy(Layer).ThenBy(item => item.Y).ThenBy(item => item.X))
        {
            if (item.Item.Kind == LayoutItemKind.Workpiece && (snapshot?.LayoutComponents.FirstOrDefault(component => component.Id == item.Item.Id)?.IsWorkpiecePresent == false
                || EquipmentDevice(item)?.Workpiece?.InitiallyPresent == false && IsDesignMode)) continue;
            if (!zonesDrawn && Layer(item) >= 3 && !annotationsOnly)
            {
                DrawSensorZones();
                zonesDrawn = true;
            }
            var g = GetEquipmentSceneGeometry(item);
            var x0 = g.X - g.Width / 2; var x1 = g.X + g.Width / 2;
            var y0 = g.Y - g.Height / 2; var y1 = g.Y + g.Height / 2;
            var top = g.BaseElevation + g.VerticalHeight;
            // 시안 r42-scene-fx(.r42-drop): 새로 놓인 제품은 260 ms 스프링으로 화면 18 px 위에서 내려오며 불투명도 .25→1(평면 경로와 같은 TryGetSceneFx).
            // 낙하 중에는 다음 프레임을 요청해(_frameMotion) 움직임이 이어진다. 동작 줄이기면 이벤트를 모으지 않아 낙하가 없다.
            double dropOpacity = 1d, dropOffsetY = 0d;
            var dropFx = item.Item.Kind == LayoutItemKind.Workpiece && snapshot is not null && !IsDesignMode && !annotationsOnly
                && TryGetSceneFx(item.Item.Id, out dropOpacity, out dropOffsetY);
            if (dropFx)
            {
                context.PushOpacity(dropOpacity);
                context.PushTransform(new TranslateTransform(0, dropOffsetY));
                _frameMotion = true;
            }
            switch (item.Item.Kind)
            {
                case LayoutItemKind.Conveyor:
                    foreach (var x in new[] { x0 + Math.Min(30, g.Width / 8), x1 - Math.Min(42, g.Width / 7) })
                        Box(x, y0 + 12, x + 12, y1 - 12, 0, 60, "#7A8B97");
                    Box(x0, y0, x1, y1, 60, 80, "#A9BECD");
                    for (var x = x0; x < x1; x += 40) Segment(x, y0 + 5, x, y1 - 5, 80.5, "#D9E3EA");
                    break;
                case LayoutItemKind.LinearStage:
                case LayoutItemKind.RotaryStage:
                    if (rejectBins.Any(bin => bin.TableId == item.Item.Id) &&
                        EquipmentDevices?.FirstOrDefault(device => device.IndexTable?.RotaryStageComponentId == item.Item.Id)?.IndexTable is { } table)
                    {
                        DrawIndexTable(item, table);
                        break;
                    }
                    var axisOrigin = item.Item.Component!.Transform.X;
                    var axisPosition = InterpolatedAxisPosition(item.Item.BehaviorBindingId, SnapshotSource?.Latest) ?? EquipmentAxis(item)?.HomePosition ?? 0;
                    Box(axisOrigin, item.Y - 14, axisOrigin + (EquipmentAxis(item)?.SoftLimitMax ?? item.Width) + 60, item.Y + 14, 0, 26, "#3F566A");
                    Box(axisOrigin + axisPosition, item.Y - 18, axisOrigin + axisPosition + 60, item.Y + 18, 26, 50, "#6DC5D6");
                    break;
                case LayoutItemKind.DigitalSensor:
                    Box(item.X - 8, item.Y, item.X + 8, item.Y + 16, 60, 100, item.IsDetected == true ? "#FFD977" : "#8D7A45");
                    var zone = SensorDetectionBounds(item, EquipmentDevice(item)?.Sensor?.DetectionCenterY);
                    Segment(item.X, item.Y, item.X, zone.Top, 92, item.IsDetected == true ? "#FFD977" : "#8D7A45", 1, item.IsDetected == true ? null : "3 3");
                    break;
                case LayoutItemKind.PneumaticCylinder:
                    Box(item.X - 20, item.Y - 30, item.X + 20, item.Y + 30, 82, 110, "#70D9C5");
                    var tip = item.Y + 30 + (item.MotionProgress ?? 0) * (EquipmentDevice(item)?.Cylinder?.Stroke ?? g.Height);
                    Box(item.X - 5, item.Y + 30, item.X + 5, tip, 90, 98, "#C7D3D8");
                    Box(item.X - 26, tip, item.X + 26, tip + 6, 84, 106, "#E2C46F");
                    break;
                case LayoutItemKind.Camera:
                    var camera = EquipmentDevice(item)?.Camera;
                    var cameraX = EquipmentCameraX(item);
                    var cameraColor = camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "#B48FF0" : "#92A4ED";
                    var mountedAxisId = camera?.Geometry is { } mountGeometry ? mountGeometry.AxisId : camera?.NumericalInput?.AxisId;
                    var mountingAxis = items.FirstOrDefault(part => part.Item.Kind == LayoutItemKind.LinearStage && part.Item.BehaviorBindingId == mountedAxisId);
                    if (mountingAxis is not null)
                    {
                        var carriageX = mountingAxis.Item.Component!.Transform.X + (InterpolatedAxisPosition(mountedAxisId, SnapshotSource?.Latest) ?? EquipmentAxis(mountingAxis)?.HomePosition ?? 0) + 30;
                        Box(carriageX - 6, mountingAxis.Y - 6, carriageX + 6, mountingAxis.Y + 6, 50, top + 10, "#8393A0");
                        // X · Y가 모두 어긋나면 3D 뷰(Scene3DModel R5ZU1)처럼 캐리지에서 머리까지 곧은 팔 하나다. 예전에는 두 점을 감싸는 상자를 채워
                        // 멀리 걸린 카메라(LargeInspection120 버퍼 트레이 적재 등)가 칸을 가로지르는 넓은 판으로 보였다(시각 QA P-09).
                        if (Math.Abs(cameraX - carriageX) > 0.5 && Math.Abs(item.Y - mountingAxis.Y) > 0.5) Bar(carriageX, mountingAxis.Y, cameraX, item.Y, 4, top + 4, top + 10, "#3F566A");
                        else Box(Math.Min(carriageX, cameraX) - 4, Math.Min(mountingAxis.Y, item.Y) - 4, Math.Max(carriageX, cameraX) + 4, Math.Max(mountingAxis.Y, item.Y) + 4, top + 4, top + 10, "#3F566A");
                    }
                    else
                    {
                        var poleY = item.Y + (item.Y >= 0 ? 95 : -95);
                        Box(cameraX - 5, poleY - 5, cameraX + 5, poleY + 5, 0, top + 10, "#8393A0");
                        Box(cameraX - 4, Math.Min(poleY, item.Y), cameraX + 4, Math.Max(poleY, item.Y), top + 4, top + 10, "#3F566A");
                    }
                    Box(cameraX - 18, item.Y - 18, cameraX + 18, item.Y + 18, top - 34, top, cameraColor);
                    break;
                case LayoutItemKind.DigitalIo:
                    Box(item.X - 5, item.Y - 5, item.X + 5, item.Y + 5, 0, 110, "#768E9F");
                    Box(item.X - 10, item.Y - 10, item.X + 10, item.Y + 10, 110, 128, "#3F8F5A");
                    var on = snapshot?.Signals.FirstOrDefault(signal => signal.Id == item.Item.BehaviorBindingId)?.Value == true;
                    Box(item.X - 10, item.Y - 10, item.X + 10, item.Y + 10, 128, 146, on ? "#FF6B5E" : "#6A3A36");
                    break;
                case LayoutItemKind.FeedPosition or LayoutItemKind.ExitPosition when MaterialFlowRuntimeProviders.IsAvailable && item.Item.Component?.MaterialSlots is not null:
                    var materialBrush = item.Item.Kind == LayoutItemKind.FeedPosition ? _resources!.SceneFeedBrush
                        : item.Item.Component?.MaterialRoute == "NG" ? _resources!.FaultBrush : _resources!.SceneOkBrush;
                    if (!annotationsOnly) Flat(x0, y0, x1, y1, top, null, materialBrush.ToString(), "5 4", 1.2);
                    var materialText = item.Item.CurrentName;
                    if (snapshot?.MaterialPositions.FirstOrDefault(candidate => candidate.Id == item.Item.Id) is { } materialPosition)
                        materialText += " · " + SceneStatusText.MaterialPosition(materialPosition);
                    Label(item.X, y0 - 14, top + 2, materialText, materialBrush.ToString(), 11, sceneBrush: materialBrush, owner: item);
                    break;
                case LayoutItemKind.FeedPosition:
                    if (!annotationsOnly) Flat(x0, -56, x1, 56, 80.8, null, "#C9B46A", "5 4", 1.2);
                    Label(item.X, y0 - 14, 82, OpenVisionLanguageService.T("R24.Feed"), _resources!.TextSecondary.ToString(), 11, sceneBrush: _resources.SceneFeedBrush, owner: item); break;
                case LayoutItemKind.ExitPosition:
                    if (rejectBins.Length > 0 && Scene3DModelBuilder.IsRejectBin(item)) break;
                    if (item.Item.Component?.MaterialRoute == "NG") Box(x0, y0, x1, y1, 0, 46, "#C79AA8");
                    else if (!annotationsOnly) Flat(x0, -56, x1, 56, 80.8, null, "#7BD88F", "5 4", 1.2);
                    Label(item.X, item.Item.Component?.MaterialRoute == "NG" ? item.Y + 44 : -70, item.Item.Component?.MaterialRoute == "NG" ? 50 : 82, item.Item.Component?.MaterialRoute == "NG" ? "NG " + OpenVisionLanguageService.T("R24.Box") : "OK " + OpenVisionLanguageService.T("R24.ExitArrow"), item.Item.Component?.MaterialRoute == "NG" ? _resources!.FaultBrush.ToString() : _resources!.SensorOnBrush.ToString(), 11,
                        sceneBrush: item.Item.Component?.MaterialRoute == "NG" ? _resources.SceneNgBrush : _resources.SceneOkBrush, owner: item);
                    break;
                default:
                    Box(x0, y0, x1, y1, g.BaseElevation, top, item.Item.Kind == LayoutItemKind.Workpiece ? _resources!.ProductPendingBrush.Color.ToString() : "#7F9FAE"); break;
            }
            if (dropFx)
            {
                context.Pop();
                context.Pop();
            }
            if (!IsObliqueView && item.Item.IsSelected) Flat(x0 - 6, y0 - 6, x1 + 6, y1 + 6, top, null, _resources!.AccentBrush.ToString(), "5 3", 2);
            // spec5:418 이동 대상이 2개 이상이면 각 장치에 초록 점선 상자.
            if (multiSelected && item.Item.IsSelected && !annotationsOnly) Flat(x0 - 4, y0 - 4, x1 + 4, y1 + 4, top, null, "#188b77", "4 4", 1.6);
        }
        // spec5:418 선택 장치가 속한 그룹 전체 외곽(장치 범위 + 25 mm). 활성 그룹은 강조색 두께 2, 아니면 #a6b9c3 두께 1.
        foreach (var layoutGroup in annotationsOnly ? Array.Empty<LayoutGroupDefinition>() : LayoutGroups ?? Array.Empty<LayoutGroupDefinition>())
        {
            if (!items.Any(item => item.Item.IsSelected && layoutGroup.Members.Contains(item.Item.Id))) continue;
            var members = items.Where(item => layoutGroup.Members.Contains(item.Item.Id)).ToArray();
            var outline = GroupOutlineBounds(members.Select(item => GetEquipmentSceneGeometry(item)).Select(g => (g.X, g.Y, g.Width, g.Height, g.RotationDegrees)), 25);
            if (outline.IsEmpty) continue;
            var active = layoutGroup.Id == ActiveLayoutGroupId;
            Flat(outline.Left, outline.Top, outline.Right, outline.Bottom, 0, null, active ? _resources!.AccentBrush.ToString() : "#a6b9c3", "6 5", active ? 2 : 1);
        }
        if (!zonesDrawn && !annotationsOnly) DrawSensorZones();
        DrawSequenceRejectBins(context, projection, rejectBins, behind: false);
        DrawSequenceRejectLabelsAndFlights(context, projection, rejectBins, snapshot);
        foreach (var item in items.Where(item => item.Item.Kind == LayoutItemKind.Camera && AreRegionsVisible))
        {
            var camera = EquipmentDevice(item)?.Camera;
            var (cameraX, fovY) = EquipmentCameraFieldPosition(item, EquipmentAxes, EquipmentDevices, GetAuthoredItems(), SnapshotSource?.Latest);
            var inspectionSelected = IsInspectionCameraScene && IsPresentationSelected(item.Item);
            var cameraColor = inspectionSelected ? "#2563EB" : camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "#B48FF0" : "#92A4ED";
            var fovWidth = camera?.Geometry?.FieldOfViewWidth ?? camera?.NumericalInput?.FieldOfView ?? 120;
            var fovHeight = camera?.Geometry?.FieldOfViewHeight ?? camera?.NumericalInput?.FieldOfViewHeight ?? fovWidth;
            var floor = inspectionSelected ? 82 : 81.5;
            Flat(cameraX - fovWidth / 2, fovY - fovHeight / 2, cameraX + fovWidth / 2, fovY + fovHeight / 2, floor,
                inspectionSelected ? "#242563EB" : null, cameraColor, inspectionSelected ? null : "6 4", inspectionSelected ? 1.8 : 1.2);
            if (IsObliqueView)
            {
                var rayY = inspectionSelected ? fovY : item.Y;
                var rayTop = inspectionSelected ? item.VerticalHeight * .28 + 85 : item.BaseElevation + item.VerticalHeight - 34;
                SpatialSegment(cameraX, rayY, rayTop, cameraX - fovWidth / 2, fovY - fovHeight / 2, floor, cameraColor, inspectionSelected ? 1.1 : .6, "2 4");
                SpatialSegment(cameraX, rayY, rayTop, cameraX + fovWidth / 2, fovY + fovHeight / 2, floor, cameraColor, inspectionSelected ? 1.1 : .6, "2 4");
                if (inspectionSelected)
                {
                    SpatialSegment(cameraX, rayY, rayTop, cameraX + fovWidth / 2, fovY - fovHeight / 2, floor, cameraColor, 1.1, "2 4");
                    SpatialSegment(cameraX, rayY, rayTop, cameraX - fovWidth / 2, fovY + fovHeight / 2, floor, cameraColor, 1.1, "2 4");
                }
            }
        }
        if (IsObliqueView)
        {
            DrawPusherDirectionLabels();
            DrawObliqueGuides(context, projection, guideOrigin, annotationsOnly && !AreNamesVisible);
        }
        // 시뮬레이션 덧그리기에서는 OnRender가 고른 장치 이름을 따로 그린다(중복 방지).
        if (!annotationsOnly) foreach (var item in items.Where(item => IsPresentationSelected(item.Item) && item.Item.Kind != LayoutItemKind.Workpiece)) DrawSelectedComponentLabel(context, item, projection);

        // 푸셔(같은 유닛에 회전 테이블 · 로봇이 없을 때)가 앞쪽(+Y)으로 미는 방향 끝에 NG 박스가 있으면 그 사이 바닥에 방향 글을 단다(A2 S4). 앞쪽은 AddCylinder가 그리는 Y 방향이다.
        void DrawPusherDirectionLabels()
        {
            foreach (var pusher in items.Where(item => item.Item.Kind == LayoutItemKind.PneumaticCylinder))
            {
                var unit = items.Where(part => part.Item.UnitId == pusher.Item.UnitId).ToArray();
                if (unit.Any(part => part.Item.Kind is LayoutItemKind.RotaryStage or LayoutItemKind.Robot)) continue;
                var target = unit.Where(part => part.Item.Kind == LayoutItemKind.ExitPosition && part.Item.Component?.MaterialRoute == "NG"
                        && Math.Abs(part.X - pusher.X) <= 40 && part.Y - part.Height / 2 > pusher.Y + 30)
                    .OrderBy(part => part.Y).FirstOrDefault();
                if (target is null) continue;
                var name = string.IsNullOrWhiteSpace(target.Item.Name) ? "NG " + OpenVisionLanguageService.T("R24.Box") : target.Item.Name;
                var text = string.Format(OpenVisionLanguageService.T("Scene.View3DPusherDirectionTo", "푸셔 미는 방향 ▶ {0}", "Pusher push direction ▶ {0}"), name);
                Label(pusher.X + 50, (pusher.Y + 30 + target.Y - target.Height / 2) / 2, 1, text, string.Empty, 11, sceneBrush: _resources!.ScenePushBrush, owner: pusher);
            }
        }

        static int Layer(LayoutRenderItem item) => item.Item.Kind switch { LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage or LayoutItemKind.DigitalIo => 0, LayoutItemKind.Conveyor => 1, LayoutItemKind.ExitPosition when item.Item.Component?.MaterialRoute == "NG" => 4, LayoutItemKind.PneumaticCylinder or LayoutItemKind.FeedPosition or LayoutItemKind.ExitPosition => 2, LayoutItemKind.Workpiece => 3, LayoutItemKind.DigitalSensor => 4, LayoutItemKind.Camera => 5, _ => 6 };
        void DrawIndexTable(LayoutRenderItem item, IndexTableDefinition table)
        {
            Disc(30, 0, 60, "#55707C", "#405864");
            Disc(table.DiscRadius, 60, 80, "#9AA5AE", "#687985");
            Disc(15, 80, 84, "#55707C", "#405864");
            var rotation = item.RotationDegrees * Math.PI / 180;
            for (int station = 0; station < table.StationCount; station++)
            {
                var angle = rotation + station * 2 * Math.PI / table.StationCount;
                var x = item.X + table.Radius * Math.Cos(angle);
                var y = item.Y + table.Radius * Math.Sin(angle);
                Flat(x - 20, y - 20, x + 20, y + 20, 80.5, "#6B7A86", "#5E6B76");
            }

            void Disc(double radius, double floor, double rim, string top, string side)
            {
                var perimeter = Enumerable.Range(0, 40).Select(index =>
                {
                    var angle = index * 2 * Math.PI / 40;
                    return new Point(item.X + radius * Math.Cos(angle), item.Y + radius * Math.Sin(angle));
                }).ToArray();
                foreach (var (a, b) in perimeter.Zip(perimeter.Skip(1).Append(perimeter[0]))
                    .OrderBy(edge => projection.Depth((edge.First.X + edge.Second.X) / 2, (edge.First.Y + edge.Second.Y) / 2, (floor + rim) / 2)))
                    Polygon([projection.ToScreen(a.X, a.Y, floor), projection.ToScreen(b.X, b.Y, floor),
                        projection.ToScreen(b.X, b.Y, rim), projection.ToScreen(a.X, a.Y, rim)], side, side);
                Polygon(perimeter.Select(point => projection.ToScreen(point.X, point.Y, rim)).ToArray(), top, side);
            }
        }
        void DrawSensorZones()
        {
            if (!AreRegionsVisible) return;
            foreach (var sensor in items.Where(item => item.Item.Kind == LayoutItemKind.DigitalSensor))
            {
                var zone = SensorDetectionBounds(sensor, EquipmentDevice(sensor)?.Sensor?.DetectionCenterY);
                Flat(zone.Left, zone.Top, zone.Right, zone.Bottom, 81, sensor.IsDetected == true ? "#80FFD977" : null, "#E8C45F", sensor.IsDetected == true ? null : "3 3");
            }
        }
        static Brush Fill(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Pen Stroke(string color, double width, string? dash = null)
        {
            var pen = new Pen(Fill(color), width * pixelScale);
            if (dash is not null) pen.DashStyle = new DashStyle(dash.Split(' ').Select(value => double.Parse(value, CultureInfo.InvariantCulture) / width), 0);
            return pen;
        }
        void Polygon(Point[] points, string? color, string stroke, double width = 1, string? dash = null) =>
            DrawPolygon(context, color is null ? null : Fill(color), Stroke(stroke, width, dash), points);
        void Flat(double left, double back, double right, double front, double z, string? color, string stroke, string? dash = null, double width = 1) =>
            Polygon([projection.ToScreen(left, back, z), projection.ToScreen(right, back, z), projection.ToScreen(right, front, z), projection.ToScreen(left, front, z)], color, stroke, width, dash);
        void Box(double left, double back, double right, double front, double bottom, double upper, string color)
        {
            if (annotationsOnly) return;
            var rgb = (Color)ColorConverter.ConvertFromString(color);
            string Shade(double factor) => Color.FromRgb((byte)Math.Round(rgb.R * factor), (byte)Math.Round(rgb.G * factor), (byte)Math.Round(rgb.B * factor)).ToString();
            if (IsObliqueView)
            {
                Polygon([projection.ToScreen(left, front, bottom), projection.ToScreen(right, front, bottom), projection.ToScreen(right, front, upper), projection.ToScreen(left, front, upper)], Shade(.82), "#6B7C89", .6);
                Polygon([projection.ToScreen(right, front, bottom), projection.ToScreen(right, back, bottom), projection.ToScreen(right, back, upper), projection.ToScreen(right, front, upper)], Shade(.68), "#6B7C89", .6);
            }
            Flat(left, back, right, front, upper, color, "#6B7C89", null, .6);
        }
        // (ax, ay) → (bx, by) 방향으로 놓인 폭 2 × halfWidth의 비스듬한 막대. 옆면 네 개를 그린 뒤 윗면을 덮는다(Box와 같은 색 규칙).
        void Bar(double ax, double ay, double bx, double by, double halfWidth, double bottom, double upper, string color)
        {
            if (annotationsOnly) return;
            double dx = bx - ax, dy = by - ay, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) return;
            double nx = -dy / length * halfWidth, ny = dx / length * halfWidth;
            (double X, double Y)[] footprint = [(ax + nx, ay + ny), (bx + nx, by + ny), (bx - nx, by - ny), (ax - nx, ay - ny)];
            var rgb = (Color)ColorConverter.ConvertFromString(color);
            string Shade(double factor) => Color.FromRgb((byte)Math.Round(rgb.R * factor), (byte)Math.Round(rgb.G * factor), (byte)Math.Round(rgb.B * factor)).ToString();
            if (IsObliqueView)
            {
                // 원판(Disc)과 같은 순서: Depth 오름차순으로 그린다.
                foreach (var side in Enumerable.Range(0, 4).OrderBy(index =>
                {
                    var (x0, y0) = footprint[index];
                    var (x1, y1) = footprint[(index + 1) % 4];
                    return projection.Depth((x0 + x1) / 2, (y0 + y1) / 2, (bottom + upper) / 2);
                }))
                {
                    var (x0, y0) = footprint[side];
                    var (x1, y1) = footprint[(side + 1) % 4];
                    Polygon([projection.ToScreen(x0, y0, bottom), projection.ToScreen(x1, y1, bottom), projection.ToScreen(x1, y1, upper), projection.ToScreen(x0, y0, upper)], Shade(side % 2 == 0 ? .82 : .68), "#6B7C89", .6);
                }
            }
            Polygon(footprint.Select(corner => projection.ToScreen(corner.X, corner.Y, upper)).ToArray(), color, "#6B7C89", .6);
        }
        void Segment(double ax, double ay, double bx, double by, double z, string color, double width = 1, string? dash = null) { if (!annotationsOnly) context.DrawLine(Stroke(color, width, dash), projection.ToScreen(ax, ay, z), projection.ToScreen(bx, by, z)); }
        void SpatialSegment(double ax, double ay, double az, double bx, double by, double bz, string color, double width, string? dash) => context.DrawLine(Stroke(color, width, dash), projection.ToScreen(ax, ay, az), projection.ToScreen(bx, by, bz));
        // owner: 글자가 속한 장치(자기 몸체는 피하지 않는다). 이미 놓은 글자 · 다른 장치 몸체와 겹치면 ReserveEquipmentLabel이 위 · 아래로 옮기고, 옮겼으면 지시선을 긋는다.
        void Label(double x, double y, double z, string text, string color, double size, bool bold = false, bool centered = true, Brush? sceneBrush = null, LayoutRenderItem? owner = null)
        {
            var point = projection.ToScreen(x, y, z);
            if (annotationsOnly && !AreNamesVisible) return;
            if (UseObservationPresentation && !AreNamesVisible) return;
            if (IsObliqueView && sceneBrush is not null)
            {
                // 기울인 보기: 시안 글자는 화면 배율과 무관한 고정 크기, 상자 없이 후광만(A2 S1 · S3).
                var plain = GetText(text, size, sceneBrush);
                var wanted = new Point(point.X - (centered ? plain.Width / 2 : 0), point.Y - plain.Baseline);
                var labelOrigin = ReserveEquipmentLabel(wanted, new Size(plain.Width, plain.Height), owner, point);
                // 기준점이 범례 · 카드 같은 안내 자리 밑에 가려졌으면 지시선은 그 자리를 가로질러 가려진 점을 가리키므로 긋지 않는다(시각 QA P-09).
                if (!AnchorHiddenByGuide(point)) DrawEquipmentLabelLeader(context, point, new Rect(labelOrigin, new Size(plain.Width, plain.Height)), wanted);
                DrawHaloText(context, text, size, sceneBrush, labelOrigin);
                return;
            }
            var formatted = GetText(text, size * pixelScale, Fill(color), semiBold: bold);
            var plainOrigin = new Point(point.X - (centered ? formatted.Width / 2 : 0), point.Y - formatted.Baseline);
            var placedOrigin = ReserveEquipmentLabel(plainOrigin, new Size(formatted.Width, formatted.Height), owner, point);
            if (!AnchorHiddenByGuide(point)) DrawEquipmentLabelLeader(context, point, new Rect(placedOrigin, new Size(formatted.Width, formatted.Height)), plainOrigin);
            context.DrawText(formatted, placedOrigin);
        }
    }

    // 기울인 보기 안내(A2 S5 · S6): 바닥판 뒤 왼쪽 모서리 원점에서 +X · +Y · +Z 방향 화면 길이 선(확대해도 같음)과, 왼쪽 아래 축척 막대. 값 · 선택 규칙은 SceneGuideMetrics.
    internal FrameworkElement? SimulationProgressOverlay { get; set; }

    internal void RefreshSimulationGuide()
    {
        if (IsFollowEnabled && IsVisible) InvalidateScene();
    }

    private void DrawObliqueGuides(DrawingContext context, SceneViewportProjection projection, (double X, double Y)? axisOrigin, bool hideAxisNames = false)
    {
        if (_resources is null) return;
        const double probe = SceneGuideMetrics.AxisProbeLengthMm;
        if (axisOrigin is { } floor)
        {
            var origin = projection.ToScreen(floor.X, floor.Y, 0);
            Point[] probes = [projection.ToScreen(floor.X + probe, floor.Y, 0), projection.ToScreen(floor.X, floor.Y + probe, 0), projection.ToScreen(floor.X, floor.Y, probe)];
            for (var index = 0; index < 3; index++)
            {
                if (!SceneGuideMetrics.TryGetAxisGuide(origin, probes[index], out var end, out var labelCenter)) continue;
                context.DrawLine(_resources.SceneAxisPens[index], origin, end);
                if (hideAxisNames) continue;
                var label = GetText(SceneGuideMetrics.AxisNames[index], SceneGuideMetrics.AxisFontSize, _resources.SceneAxisBrushes[index], bold: true);
                context.DrawText(label,new Point(labelCenter.X - label.Width / 2, labelCenter.Y - label.Height / 2));
            }
        }

        DrawScaleBar(context, projection);
    }

    private void DrawScaleBar(DrawingContext context, SceneViewportProjection projection)
    {
        if (GetScaleBarLayout(projection) is not { } scale) return;
        context.DrawRectangle(_resources!.SceneTextBrush, null, new Rect(scale.X, scale.BarTop, scale.Length, SceneGuideMetrics.ScaleBarHeight));
        // 시안 막대는 양 끝에 세로 눈금이 있다(그림 13 실측). 눈금은 막대 중심에 맞추고 글자는 눈금 위에 둔다.
        var tickTop = scale.BarTop + (SceneGuideMetrics.ScaleBarHeight - SceneGuideMetrics.ScaleTickHeight) / 2;
        context.DrawRectangle(_resources.SceneTextBrush, null, new Rect(scale.X, tickTop, SceneGuideMetrics.ScaleTickWidth, SceneGuideMetrics.ScaleTickHeight));
        context.DrawRectangle(_resources.SceneTextBrush, null, new Rect(scale.X + scale.Length - SceneGuideMetrics.ScaleTickWidth, tickTop, SceneGuideMetrics.ScaleTickWidth, SceneGuideMetrics.ScaleTickHeight));
        context.DrawText(scale.Text, scale.TextBounds.TopLeft);
    }

    // 이름표가 피할 안내 · 겹침 요소 자리를 이름표보다 먼저 _equipmentLabelRects에 넣는다(시각 QA P-03 · X-05 · P-09 · S-05).
    // 축 표시(선은 선분으로 _equipmentLabelLines에, 글자는 상자로), 축척 막대(눈금 · 글자 포함), 머리말, 바닥 영역(패널이면 보이는 자식만: 범례 줄 · 선택 카드), 떠 있는 카드(시뮬레이션 진행 · 목록 · 도구 · 이름 카드).
    // ReserveEquipmentLabel · 선택 이름표 · 실행 표시 글자가 모두 이 목록을 보므로 따로 검사하지 않아도 된다.
    private void ReserveEquipmentGuideAreas(SceneViewportProjection projection, (double X, double Y)? axisOrigin)
    {
        if (axisOrigin is { } floor)
        {
            const double probe = SceneGuideMetrics.AxisProbeLengthMm;
            var origin = projection.ToScreen(floor.X, floor.Y, 0);
            ReserveAxis(projection.ToScreen(floor.X + probe, floor.Y, 0));
            ReserveAxis(projection.ToScreen(floor.X, floor.Y + probe, 0));
            ReserveAxis(projection.ToScreen(floor.X, floor.Y, probe));

            void ReserveAxis(Point tip)
            {
                if (!SceneGuideMetrics.TryGetAxisGuide(origin, tip, out var end, out var labelCenter)) return;
                _equipmentLabelLines.Add((origin, end));
                _equipmentLabelRects.Add(new Rect(labelCenter.X - SceneGuideMetrics.AxisLabelBoxWidth / 2, labelCenter.Y - SceneGuideMetrics.AxisLabelBoxHeight / 2,
                    SceneGuideMetrics.AxisLabelBoxWidth, SceneGuideMetrics.AxisLabelBoxHeight));
            }
        }

        if (IsObliqueView && GetScaleBarLayout(projection) is { } scale)
            _equipmentLabelRects.Add(SceneGuideMetrics.ScaleBarBounds(scale.X, scale.BarTop, scale.Length, scale.TextBounds));
        if (!_labelHeaderBounds.IsEmpty) _equipmentLabelRects.Add(_labelHeaderBounds);
        if (UseEquipmentPresentation && LabelFooterElement is System.Windows.Controls.Panel footerPanel)
        {
            foreach (var part in footerPanel.Children.OfType<FrameworkElement>())
                if (GetVisibleOverlayBounds(part) is { IsEmpty: false } partBounds) _equipmentLabelRects.Add(partBounds);
        }
        else if (!_labelFooterBounds.IsEmpty) _equipmentLabelRects.Add(_labelFooterBounds);
        if (!_labelOverlayBounds.IsEmpty) _equipmentLabelRects.Add(_labelOverlayBounds);
        if (IsFollowEnabled)
        {
            foreach (var overlay in _simulationLabelOverlayBounds) if (!overlay.IsEmpty) _equipmentLabelRects.Add(overlay);
            if (!_identityOverlayBounds.IsEmpty) _equipmentLabelRects.Add(_identityOverlayBounds);
        }

        // 여기까지(_equipmentLabelRects 앞쪽)가 안내 · 겹침 요소 자리다. 옮긴 이름표의 지시선이 이 자리를 가로지르지 않게 ReserveEquipmentLabel이 본다.
        _equipmentGuideRectCount = _equipmentLabelRects.Count;
    }

    private int _equipmentGuideRectCount;

    // 기준점이 안내 · 겹침 요소 자리(축척 막대 · 범례 · 카드 등, _equipmentLabelRects 앞쪽) 안에 있는지.
    private bool AnchorHiddenByGuide(Point anchor)
    {
        for (var index = 0; index < _equipmentGuideRectCount && index < _equipmentLabelRects.Count; index++)
            if (_equipmentLabelRects[index].Contains(anchor)) return true;
        return false;
    }

    // 기준점에서 옮긴 이름표까지의 지시선(DrawEquipmentLabelLeader와 같은 끝점)이 안내 · 겹침 요소 자리를 가로지르는지. 기준점이 이미 그 자리 안이면(범례 밑 바닥판 모서리 등) 그 자리는 보지 않는다.
    private bool LeaderCrossesGuide(Point anchor, Rect placed)
    {
        var end = new Point(Math.Clamp(anchor.X, placed.Left, placed.Right), Math.Clamp(anchor.Y, placed.Top, placed.Bottom));
        if ((end - anchor).Length <= 1) return false;
        for (var index = 0; index < _equipmentGuideRectCount && index < _equipmentLabelRects.Count; index++)
        {
            var guide = _equipmentLabelRects[index];
            if (!guide.Contains(anchor) && SceneLabelPlacement.SegmentIntersectsRect(anchor, end, guide)) return true;
        }

        return false;
    }

    // 축척 막대 자리 · 길이 · 글자. 그리기(DrawScaleBar)와 이름표 자리 막기(ReserveEquipmentGuideAreas)가 같은 값을 쓴다. 그릴 수 없으면 null.
    private (double X, double BarTop, double Length, FormattedText Text, Rect TextBounds)? GetScaleBarLayout(SceneViewportProjection projection)
    {
        if (_resources is null) return null;
        // mm당 화면 픽셀은 월드 X 1 mm의 투영 길이다.
        var pixelsPerMm = (projection.ToScreen(100, 0, 0) - projection.ToScreen(0, 0, 0)).Length / 100;
        if (!double.IsFinite(pixelsPerMm) || pixelsPerMm <= 0) return null;
        var mm = SceneGuideMetrics.PickScaleBarMm(pixelsPerMm);
        var length = mm * pixelsPerMm;
        var (x, barTop) = SceneGuideMetrics.ScaleBarPosition(this, IsFollowEnabled ? SimulationProgressOverlay : null, length);
        // 좁은 칸에서 아래 범례가 두 줄로 접히면 막대 · 눈금이 범례 글자를 가른다(시안 v24 시퀀스 3D 칸). 겹칠 때만 범례 위로 올린다.
        // 아래 요소가 패널이면 막대와 가로로 겹치는 자식(범례 줄)만 본다. 오른쪽 선택 카드 높이까지 올라가지 않게 한다.
        if (UseEquipmentPresentation && LabelFooterElement is { } footerElement)
        {
            var parts = footerElement is System.Windows.Controls.Panel panel ? panel.Children.OfType<FrameworkElement>().ToArray() : [footerElement];
            double? footerTop = null;
            foreach (var part in parts)
                if (GetVisibleOverlayBounds(part) is { IsEmpty: false } bounds && x < bounds.Right && x + length > bounds.Left)
                    footerTop = Math.Min(footerTop ?? double.MaxValue, bounds.Top);
            if (footerTop is { } top && barTop + SceneGuideMetrics.ScaleTickHeight / 2 > top - 4)
                barTop = Math.Max(26, top - 6 - SceneGuideMetrics.ScaleTickHeight / 2 - SceneGuideMetrics.ScaleBarHeight / 2);
        }
        var scaleText = GetText(IsFollowEnabled ? SceneGuideMetrics.SimulationScaleBarText(mm) : SceneGuideMetrics.ScaleBarText(mm), SceneGuideMetrics.ScaleFontSize, _resources.SceneTextBrush);
        var textTop = barTop + (SceneGuideMetrics.ScaleBarHeight - SceneGuideMetrics.ScaleTickHeight) / 2 - scaleText.Height - 2;
        return (x, barTop, length, scaleText, new Rect(x + (length - scaleText.Width) / 2, textTop, scaleText.Width, scaleText.Height));
    }

    private void DrawObliqueLayout(
        DrawingContext context,
        IReadOnlyList<LayoutRenderItem> items,
        SimulationSnapshot? snapshot,
        SceneViewportProjection projection)
    {
        var showRuntimeState = !IsDesignMode && snapshot is not null;
        // ponytail: depth-sorted box faces; use a z-buffer if intersecting authored geometry becomes supported.
        var schematic = GetOrderedSchematicFaces(items, projection);
        if (IsFollowEnabled)
            schematic = schematic.Where(body => !HasViewerDetail(body.Item))
                .Concat(GetViewerDetailFaces(items, snapshot, projection))
                .OrderBy(body => body.Item.Item.Kind == LayoutItemKind.MachineFrame ? (projection.PitchDegrees < 0 ? 1 : -1) : 0)
                .ThenBy(body => body.Face.Depth);
        foreach (var body in schematic)
        {
            // 시안 r42-scene-fx(.r42-drop): 새로 놓인 제품의 면은 260 ms 동안 화면 위 18 px에서 내려오며 불투명도 .25→1(평면 경로와 같은 TryGetSceneFx).
            double dropOpacity = 1d, dropOffsetY = 0d;
            var dropFx = showRuntimeState && body.Item.Item.Kind == LayoutItemKind.Workpiece && TryGetSceneFx(body.Item.Item.Id, out dropOpacity, out dropOffsetY);
            if (dropFx)
            {
                context.PushOpacity(dropOpacity);
                context.PushTransform(new TranslateTransform(0, dropOffsetY));
                _frameMotion = true;
            }
            if (IsFollowEnabled && HasViewerDetail(body.Item)) DrawViewerDetailFace(context, body.Fill, body.Face);
            else
            {
                var (_, stateOutline) = GetComponentSurfaceStyle(body.Item);
                var outline = HasCompositeBody(body.Item.Item.Kind)
                    ? body.Item.Item.IsSelected && !UseEquipmentPresentation && !IsFollowEnabled ? _resources!.SelectionPen : _resources!.SchematicOutlinePen : stateOutline;
                DrawPolygon(context, body.Face.Horizontal ? body.Fill : _resources!.SideFill(body.Fill), outline, body.Face.Points);
            }
            if (dropFx)
            {
                context.Pop();
                context.Pop();
            }
        }
        foreach (var item in items.OrderBy(item => projection.Depth(item.X, item.Y, item.BaseElevation + item.VerticalHeight / 2)))
        {
            var topBounds = GetTopFaceScreenBounds(item, projection);
            if (item.IsVerticalEnvelopeEstimated)
            {
                if (IsFollowEnabled && !UseEquipmentPresentation)
                {
                    var face = GetSchematicVolumes(item).SelectMany(volume => GetVolumeFaces(volume.Geometry, projection))
                        .OrderByDescending(candidate => candidate.Horizontal)
                        .ThenByDescending(candidate => Bounds(candidate.Points).Width * Bounds(candidate.Points).Height).First();
                    var anchor = new Point(face.Points.Average(point => point.X), face.Points.Average(point => point.Y));
                    var text = OpenVisionLanguageService.T("Scene.SchematicEstimateShort", "추정", "EST");
                    var formatted = GetText(text, 12, _resources!.TextPrimary);
                    DrawStatusBadge(context, text, anchor.X - (formatted.Width + 8) / 2, anchor.Y - (formatted.Height + 2) / 2, 12, _resources.TextPrimary);
                }
                else
                {
                    DrawStatusBadgeAtRight(
                        context,
                        OpenVisionLanguageService.T("Scene.SchematicEstimateShort", "추정", "EST"),
                        topBounds.Right - 3,
                        topBounds.Top + 2,
                        8,
                        _resources!.TextSecondary);
                }
            }

            if (showRuntimeState)
            {
                DrawObliqueRuntimeStatus(context, item, snapshot!, topBounds);
            }
        }

        foreach (var item in items.Where(item => item.Item.IsSelected)) DrawSelectedComponentLabel(context, item, projection);

        if (!IsDesignMode || !IsPlacementMoveEnabled || UseEquipmentPresentation)
        {
            return;
        }

        var selectedItems = items.Where(item => item.Item.IsSelected).ToArray();
        if (selectedItems is [var transformItem])
        {
            DrawTransformHandles(context, transformItem, projection);
        }
        else if (selectedItems.Length > 1)
        {
            DrawSelectionTransformHandles(context, selectedItems, projection);
        }
    }

    private void DrawSequenceRejectBins(DrawingContext context, SceneViewportProjection projection,
        IEnumerable<SequenceRejectBinDrawing> bins, bool behind)
    {
        foreach (var bin in bins.Where(bin => bin.Behind == behind))
        {
            var faces = bin.Shapes.SelectMany(shape => GetVolumeFaces(new SceneViewportGeometry(shape.X, shape.Y,
                shape.SizeX, shape.SizeY, shape.RotationDegrees, shape.Elevation - shape.SizeZ / 2, shape.SizeZ), projection)
                .Select(face => (Fill: ViewerDetailBrush(shape.Color), Face: face)));
            foreach (var (fill, face) in faces.OrderBy(body => body.Face.Depth))
                DrawViewerDetailFace(context, fill, face);
            foreach (var quad in bin.Interior)
                if (quad.Corners is { } corners)
                    DrawPolygon(context, ViewerDetailBrush(quad.Color), _resources!.SchematicOutlinePen,
                        corners.Select(point => projection.ToScreen(point.X, point.Y, point.Z)).ToArray());
        }
    }

    private void DrawSequenceRejectLabelsAndFlights(DrawingContext context, SceneViewportProjection projection,
        IReadOnlyList<SequenceRejectBinDrawing> bins, SimulationSnapshot? snapshot)
    {
        foreach (var drawing in bins)
        {
            var exit = drawing.Exit;
            var bin = drawing.Bin;
            if (exit.X != bin.X || exit.Y != bin.Y)
            {
                var marker = new SceneViewportGeometry(exit.X, exit.Y, exit.Width, exit.Height, exit.RotationDegrees);
                DrawPolygon(context, null, _resources!.SchematicOutlinePen,
                    marker.GetFootprintCorners().Select(point => projection.ToScreen(point.X, point.Y, 80.8)).ToArray());
            }
            var label = projection.ToScreen(drawing.Label.X, drawing.Label.Y, drawing.Label.Z);
            var rim = projection.ToScreen(bin.X, bin.Y, bin.BaseElevation + 46);
            if (label != rim) context.DrawLine(_resources!.SchematicOutlinePen, rim, label);
            var text = GetText(exit.Item.Name, 11, _resources!.FaultBrush);
            context.DrawText(text, new Point(label.X - text.Width / 2, label.Y - text.Height));
        }
        if (IsReplayScene || snapshot is null) return;
        foreach (var flight in _sequenceRejectFlights)
        {
            var bin = bins.FirstOrDefault(drawing => drawing.Exit.Item.Id == flight.ExitId);
            if (bin is null || Scene3DModelBuilder.SampleSequenceRejectFlight(flight, bin, snapshot.SimulationTime) is not { } sample) continue;
            var volume = new SceneViewportGeometry(sample.Center.X, sample.Center.Y, 40, 24, 0, sample.Center.Z - 12, 24);
            context.PushOpacity(sample.Opacity);
            foreach (var face in GetVolumeFaces(volume, projection).OrderBy(face => face.Depth))
                DrawViewerDetailFace(context, _resources!.FaultBrush, face);
            context.Pop();
        }
    }

    private static bool HasCompositeBody(LayoutItemKind kind) => kind is LayoutItemKind.MachineFrame
        or LayoutItemKind.LinearStage or LayoutItemKind.PneumaticCylinder or LayoutItemKind.Conveyor or LayoutItemKind.Camera
        or LayoutItemKind.FeedPosition or LayoutItemKind.ExitPosition;

    private bool HasViewerDetail(LayoutRenderItem item) =>
        Scene3DModelBuilder.HasViewerDetail(item, item.Item.Kind == LayoutItemKind.Camera ? EquipmentDevice(item)?.Camera : null);

    private IEnumerable<(LayoutRenderItem Item, Brush Fill, (Point[] Points, double Depth, bool Horizontal) Face)> GetViewerDetailFaces(
        IReadOnlyList<LayoutRenderItem> items, SimulationSnapshot? snapshot, SceneViewportProjection projection)
    {
        var (shapes, quads) = Scene3DModelBuilder.BuildViewerDetails(items, snapshot, EquipmentAxes, EquipmentDevices);
        var parts = items.Where(HasViewerDetail).ToDictionary(item => item.Item.Id, StringComparer.Ordinal);
        foreach (var shape in shapes.OrderBy(shape => shape.Elevation + shape.SizeZ / 2))
        {
            if (shape.IsPickOnly || !parts.TryGetValue(shape.PartId, out var item)) continue;
            var volume = new SceneViewportGeometry(shape.X, shape.Y, shape.SizeX, shape.SizeY,
                shape.RotationDegrees, shape.Elevation - shape.SizeZ / 2, shape.SizeZ);
            var fill = ViewerDetailBrush(shape.Color);
            foreach (var face in GetVolumeFaces(volume, projection))
                yield return (item, fill, face);
        }
        foreach (var quad in quads)
        {
            if (quad.Corners is not { } corners) continue;
            if (!parts.TryGetValue(quad.PartId, out var item) &&
                (!quad.PartId.EndsWith(":slide", StringComparison.Ordinal) ||
                 !parts.TryGetValue(quad.PartId[..^6], out item))) continue;
            var points = corners.Select(point => projection.ToScreen(point.X, point.Y, point.Z)).ToArray();
            if (!projection.IsObliqueView && Math.Abs(Vector.CrossProduct(points[1] - points[0], points[3] - points[0])) < 0.01) continue;
            var depth = projection.Depth(corners.Average(point => point.X), corners.Average(point => point.Y), corners.Average(point => point.Z));
            yield return (item, ViewerDetailBrush(quad.Color), (points, depth, true));
        }
    }

    private static Brush ViewerDetailBrush(Scene3DColor color)
    {
        var brush = new SolidColorBrush(Color.FromScRgb(1, SrgbToLinear(color.R), SrgbToLinear(color.G), SrgbToLinear(color.B)));
        brush.Freeze();
        return brush;

        static float SrgbToLinear(float component) =>
            component <= 0.04045f ? component / 12.92f : MathF.Pow((component + 0.055f) / 1.055f, 2.4f);
    }

    private void DrawViewerDetailFaces(DrawingContext context,
        IEnumerable<(LayoutRenderItem Item, Brush Fill, (Point[] Points, double Depth, bool Horizontal) Face)> faces)
    {
        foreach (var face in faces) DrawViewerDetailFace(context, face.Fill, face.Face);
    }

    private void DrawViewerDetailFace(DrawingContext context, Brush fill, (Point[] Points, double Depth, bool Horizontal) face) =>
        DrawPolygon(context, face.Horizontal ? fill : _resources!.SideFill(fill), _resources!.SchematicOutlinePen, face.Points);

    private IEnumerable<(LayoutRenderItem Item, Brush Fill, (Point[] Points, double Depth, bool Horizontal) Face)> GetOrderedSchematicFaces(
        IReadOnlyList<LayoutRenderItem> items, SceneViewportProjection projection)
    {
        var volumes = items.SelectMany(item => GetSchematicVolumes(item).Select(volume => (Item: item, volume.Geometry, volume.Fill))).ToArray();
        var frames = volumes.Where(volume => volume.Item.Item.Kind == LayoutItemKind.MachineFrame).ToArray();
        var components = volumes.Where(volume => volume.Item.Item.Kind != LayoutItemKind.MachineFrame).ToArray();
        // A floor entirely below the parts cannot occlude them from above. Face-centroid depth alone loses this ordering on a wide table.
        bool separatedFloor = frames.Length > 0 && components.Length > 0
            && frames.Max(volume => volume.Geometry.BaseElevation + volume.Geometry.VerticalHeight) <= components.Min(volume => volume.Geometry.BaseElevation);
        bool floorInFront = projection.PitchDegrees < 0;
        return volumes.SelectMany(volume => GetVolumeFaces(volume.Geometry, projection).Select(face => (volume.Item, volume.Fill, Face: face)))
            .OrderBy(body => separatedFloor && (body.Item.Item.Kind == LayoutItemKind.MachineFrame) == floorInFront ? 1 : 0)
            .ThenBy(body => body.Face.Depth);
    }

    private IEnumerable<(SceneViewportGeometry Geometry, Brush Fill)> GetSchematicVolumes(LayoutRenderItem item)
    {
        var (fill, _) = GetComponentSurfaceStyle(item);
        var materials = _resources!;
        // Reference body proportions scale inside the existing authored envelope.
        switch (item.Item.Kind)
        {
            case LayoutItemKind.MachineFrame:
                foreach (var x in new[] { 10d, 320d })
                foreach (var y in new[] { 10d, 130d })
                    yield return Volume(x / 340, y / 155, 10d / 340, 10d / 155, 0, 80d / 92, materials.FrameSupportFill);
                yield return Volume(0, 0, 1, 1, 77d / 92, 15d / 92, fill);
                break;
            case LayoutItemKind.LinearStage:
                yield return Volume(0, 4d / 38, 1, 30d / 38, 0, 12d / 33, materials.AxisBaseFill);
                yield return Volume(0, 0, 30d / 90, 1, 13d / 33, 20d / 33, fill);
                break;
            case LayoutItemKind.PneumaticCylinder:
                yield return Volume(0, 0, 38d / 58, 1, 0, 25d / 28, fill);
                yield return Volume(38d / 58, 11d / 32, 12d / 58, 8d / 32, 9d / 28, 7d / 28, materials.CylinderRodFill);
                yield return Volume(50d / 58, 2d / 32, 8d / 58, 27d / 32, 3d / 28, 25d / 28, materials.CylinderJawFill);
                break;
            case LayoutItemKind.Camera:
                yield return Volume(40d / 52, 55d / 67, 12d / 52, 12d / 67, 0, 1, materials.CameraPostFill);
                yield return Volume(5d / 52, 10d / 67, 47d / 52, 57d / 67, 110d / 125, 10d / 125, materials.CameraPlateFill);
                yield return Volume(0, 0, 35d / 52, 35d / 67, 70d / 125, 38d / 125, fill);
                break;
            case LayoutItemKind.Conveyor:
                yield return Volume(0, 0, 1, 1, 0, 13d / 18, materials.ConveyorBaseFill);
                for (var index = 0; index < 9; index++)
                    yield return Volume((3d + index * 24) / 205, 1d / 55, 6d / 205, 53d / 55, 14d / 18, 4d / 18, materials.ConveyorRollerFill);
                break;
            default:
                yield return (GetSceneGeometry(item), fill);
                break;
        }

        (SceneViewportGeometry Geometry, Brush Fill) Volume(double x, double y, double width, double depth, double bottom, double height, Brush brush)
        {
            var center = RotatePoint(new Point(item.X + ((x + width / 2 - 0.5) * item.Width),
                item.Y + ((y + depth / 2 - 0.5) * item.Height)), new Point(item.X, item.Y), item.RotationDegrees);
            return (new SceneViewportGeometry(center.X, center.Y, width * item.Width, depth * item.Height,
                item.RotationDegrees, item.BaseElevation + bottom * item.VerticalHeight, height * item.VerticalHeight), brush);
        }
    }

    private void DrawSchematicBody(DrawingContext context, LayoutRenderItem item, SceneViewportProjection projection)
    {
        var (_, stateOutline) = GetComponentSurfaceStyle(item);
        var outline = HasCompositeBody(item.Item.Kind)
            ? item.Item.IsSelected && !IsFollowEnabled ? _resources!.SelectionPen : _resources!.SchematicOutlinePen : stateOutline;
        foreach (var (volume, fill) in GetSchematicVolumes(item))
        {
            foreach (var face in GetVolumeFaces(volume, projection).OrderBy(face => face.Depth))
                DrawPolygon(context, face.Horizontal ? fill : _resources!.SideFill(fill), outline, face.Points);
        }
    }

    private static IEnumerable<(Point[] Points, double Depth, bool Horizontal)> GetVolumeFaces(SceneViewportGeometry volume, SceneViewportProjection projection)
    {
        var footprint = volume.GetFootprintCorners();
        var bottom = footprint.Select(point => projection.ToScreen(point.X, point.Y, volume.BaseElevation)).ToArray();
        var top = footprint.Select(point => projection.ToScreen(point.X, point.Y, volume.BaseElevation + volume.VerticalHeight)).ToArray();
        if (!projection.IsObliqueView)
        {
            yield return (top, 0, true);
            yield break;
        }
        var yaw = projection.YawDegrees * Math.PI / 180;
        var pitch = projection.PitchDegrees * Math.PI / 180;
        var eyeX = Math.Sin(yaw) * Math.Cos(pitch);
        var eyeY = Math.Cos(yaw) * Math.Cos(pitch);
        for (int index = 0; index < 4; index++)
        {
            int next = (index + 1) % 4;
            var edge = footprint[next] - footprint[index];
            if (edge.Y * eyeX - edge.X * eyeY <= 0.000001) continue;
            double depth = projection.Depth((footprint[index].X + footprint[next].X) / 2,
                (footprint[index].Y + footprint[next].Y) / 2, volume.BaseElevation + volume.VerticalHeight / 2);
            yield return ([bottom[index], bottom[next], top[next], top[index]], depth, false);
        }
        if (Math.Sin(pitch) > 0.000001)
            yield return (top, projection.Depth(volume.X, volume.Y, volume.BaseElevation + volume.VerticalHeight), true);
        else if (Math.Sin(pitch) < -0.000001)
            yield return (bottom, projection.Depth(volume.X, volume.Y, volume.BaseElevation), true);
    }

    private (Brush Fill, Pen Outline) GetComponentSurfaceStyle(
        LayoutRenderItem item)
    {
        var selected = item.Item.IsSelected && !UseEquipmentPresentation && !IsFollowEnabled;
        var surface = item.Item.Kind switch
        {
            LayoutItemKind.MachineFrame => (_resources!.SchematicFrameFill, selected ? _resources.SelectionPen : _resources.FramePen),
            LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage => (_resources!.AxisComponentFill, selected ? _resources.SelectionPen : _resources.AxisPen),
            LayoutItemKind.DigitalIo => (_resources!.DigitalIoComponentFill, selected ? _resources.SelectionPen : !IsDesignMode && item.IsDetected == true ? _resources.SensorOnPen : _resources.SchematicOutlinePen),
            LayoutItemKind.DigitalSensor when item.IsDetected == true => (_resources!.SensorOnFill, selected ? _resources.SelectionPen : _resources.SensorOnPen),
            LayoutItemKind.DigitalSensor => (_resources!.SensorComponentFill, selected ? _resources.SelectionPen : _resources.VisionPen),
            LayoutItemKind.PneumaticCylinder when item.CylinderState == PneumaticCylinderState.Fault => (_resources!.FaultFill, selected ? _resources.SelectionPen : _resources.FaultPen),
            LayoutItemKind.PneumaticCylinder when item.CylinderState == PneumaticCylinderState.Extended => (_resources!.SensorOnFill, selected ? _resources.SelectionPen : _resources.SensorOnPen),
            LayoutItemKind.PneumaticCylinder => (_resources!.CylinderComponentFill, selected ? _resources.SelectionPen : _resources.AxisPen),
            LayoutItemKind.Conveyor when item.ConveyorRunning == true => (_resources!.ConveyorComponentFill, selected ? _resources.SelectionPen : _resources.AxisPen),
            LayoutItemKind.Conveyor => (_resources!.ConveyorComponentFill, selected ? _resources.SelectionPen : _resources.AxisPen),
            LayoutItemKind.Workpiece when item.InspectionState == WorkpieceInspectionState.Failed ||
                                         item.TransferOwnershipState == WaferHandlerOwnershipState.InterlockFault => (_resources!.FaultFill, selected ? _resources.SelectionPen : _resources.FaultPen),
            LayoutItemKind.Workpiece when item.InspectionState == WorkpieceInspectionState.Passed => (_resources!.SensorOnFill, selected ? _resources.SelectionPen : _resources.SensorOnPen),
            LayoutItemKind.Workpiece => (_resources!.ProductPendingFill, selected ? _resources.SelectionPen : _resources.ProductPendingPen),
            LayoutItemKind.Camera => (_resources!.CameraComponentFill, selected ? _resources.SelectionPen : _resources.VisionPen),
            _ => (_resources!.DeviceFill, selected ? _resources.SelectionPen : _resources.StructurePen)
        };
        return selected && item.Item.Kind is not (LayoutItemKind.Workpiece or LayoutItemKind.MachineFrame)
            && item.CylinderState != PneumaticCylinderState.Fault
            ? (_resources!.SelectedComponentFill, surface.Item2) : surface;
    }

    private void DrawObliqueRuntimeStatus(
        DrawingContext context,
        LayoutRenderItem item,
        SimulationSnapshot snapshot,
        Rect bounds)
    {
        string? status = null;
        Brush statusBrush = _resources!.TextPrimary;
        switch (item.Item.Kind)
        {
            case LayoutItemKind.FeedPosition:
            case LayoutItemKind.ExitPosition:
                if (snapshot.MaterialPositions.FirstOrDefault(candidate => candidate.Id == item.Item.Id) is { } position)
                    status = SceneStatusText.MaterialPosition(position);
                break;
            case LayoutItemKind.LinearStage:
            case LayoutItemKind.RotaryStage:
                var axis = snapshot.Axes.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, item.Item.BehaviorBindingId, StringComparison.Ordinal));
                if (axis is not null) status = SceneStatusText.Axis(axis.Position, axis.State, item.Item.Kind == LayoutItemKind.RotaryStage);
                break;
            case LayoutItemKind.DigitalIo:
            case LayoutItemKind.DigitalSensor:
                status = item.IsDetected == true ? "ON" : "OFF";
                statusBrush = item.IsDetected == true ? _resources.SensorOnBrush : _resources.TextSecondary;
                break;
            case LayoutItemKind.PneumaticCylinder:
                var cylinderState = item.CylinderState ?? PneumaticCylinderState.Retracted;
                status = SceneStatusText.Cylinder(cylinderState);
                statusBrush = cylinderState == PneumaticCylinderState.Fault
                    ? _resources.FaultBrush
                    : cylinderState == PneumaticCylinderState.Extended ? _resources.SensorOnBrush : _resources.TextPrimary;
                break;
            case LayoutItemKind.Conveyor:
                var direction = item.ConveyorDirection ?? ConveyorDirection.Forward;
                status = SceneStatusText.Conveyor(item.ConveyorRunning == true, direction);
                statusBrush = item.ConveyorRunning == true ? _resources.AccentBrush : _resources.TextSecondary;
                break;
            case LayoutItemKind.Workpiece:
                var transferState = item.TransferOwnershipState;
                if (transferState is not null)
                {
                    var transferCode = SceneStatusText.Transfer(transferState.Value);
                    LastRenderedTransferOwnershipState = transferState;
                    LastRenderedTransferOwnershipText = transferCode;
                    DrawStatusBadge(context, transferCode, bounds.Left + 3, bounds.Top + 2, 8,
                        transferState == WaferHandlerOwnershipState.InterlockFault ? _resources.FaultBrush : _resources.TextSecondary);
                }
                var inspectionState = item.InspectionState ?? WorkpieceInspectionState.Pending;
                status = SceneStatusText.Inspection(inspectionState);
                statusBrush = inspectionState == WorkpieceInspectionState.Failed
                    ? _resources.FaultBrush
                    : inspectionState == WorkpieceInspectionState.Passed ? _resources.SensorOnBrush : _resources.TextSecondary;
                break;
        }

        if (!string.IsNullOrEmpty(status))
        {
            DrawStatusBadge(context, status, bounds.Left + 3, bounds.Bottom - 15, 8, statusBrush);
        }
    }

    private static void DrawPolygon(
        DrawingContext context,
        Brush? fill,
        Pen outline,
        IReadOnlyList<Point> points) => context.DrawGeometry(fill, outline, CreatePolygon(points));

    private static StreamGeometry CreatePolygon(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            geometryContext.BeginFigure(points[0], true, true);
            geometryContext.PolyLineTo(points.Skip(1).ToArray(), true, true);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Rect Bounds(IReadOnlyList<Point> points)
    {
        var left = points.Min(point => point.X);
        var top = points.Min(point => point.Y);
        var right = points.Max(point => point.X);
        var bottom = points.Max(point => point.Y);
        return new Rect(left, top, right - left, bottom - top);
    }

    private void DrawTransformHandles(
        DrawingContext context,
        LayoutRenderItem item,
        SceneViewportProjection projection)
    {
        var handles = GetTransformHandleCenters(item, projection);
        var topCenter = GetRotatedLocalPoint(item, projection, 0d, -item.Height / 2d);
        DrawTransformHandleSet(context, handles, topCenter);
    }

    private void DrawSelectionTransformHandles(
        DrawingContext context,
        IReadOnlyList<LayoutRenderItem> items,
        SceneViewportProjection projection)
    {
        var bounds = GetSelectionScreenBounds(items, projection);
        context.DrawRectangle(null, _resources!.SelectionPen, bounds);
        var handles = GetSelectionTransformHandleCenters(items, projection);
        DrawTransformHandleSet(
            context,
            handles,
            new Point(bounds.Left + (bounds.Width / 2d), bounds.Top));
    }

    private void DrawTransformHandleSet(
        DrawingContext context,
        IReadOnlyDictionary<LayoutTransformHandle, Point> handles,
        Point topCenter)
    {
        context.DrawLine(
            _resources!.SelectionPen,
            topCenter,
            handles[LayoutTransformHandle.Rotation]);
        foreach (var handle in Enum.GetValues<LayoutTransformHandle>())
        {
            var center = handles[handle];
            if (handle == LayoutTransformHandle.Rotation)
            {
                context.DrawEllipse(_resources.DeviceFill, _resources.SelectionPen, center, 5, 5);
            }
            else
            {
                context.DrawRectangle(
                    _resources.DeviceFill,
                    _resources.SelectionPen,
                    new Rect(center.X - 4, center.Y - 4, 8, 8));
            }
        }
    }

    private IEnumerable<LayoutRenderItem> CreateUnitWorkpieceVisuals(IReadOnlyList<LayoutRenderItem> geometry, SimulationSnapshot? snapshot) =>
        CreateUnitWorkpieceVisuals(geometry, snapshot, IsDesignMode, useRejectChuteHeight: IsFollowEnabled, units: EquipmentUnits);

    internal static IEnumerable<LayoutRenderItem> CreateUnitWorkpieceVisuals(IReadOnlyList<LayoutRenderItem> geometry, SimulationSnapshot? snapshot, bool isDesignMode, bool useRejectChuteHeight = false,
        IEnumerable<OpenVisionLab.Machine.Core.Projects.MachineUnitDefinition>? units = null)
    {
        if (isDesignMode)
        {
            foreach (var unit in units ?? [])
            {
                if (unit.FixedJigEnabled != true || !geometry.Any(part => part.Item.UnitId == unit.Id)
                    || geometry.Any(part => part.Item.UnitId == unit.Id && part.Item.Kind == LayoutItemKind.Conveyor)) continue;
                var frame = geometry.FirstOrDefault(part => part.Item.UnitId == unit.Id && part.Item.Kind == LayoutItemKind.MachineFrame
                    && !part.Item.Id.StartsWith("__unit-base-", StringComparison.Ordinal));
                var stage = string.IsNullOrEmpty(unit.FixedJigAxisId) ? null : geometry.FirstOrDefault(part => part.Item.UnitId == unit.Id
                    && part.Item.Kind == LayoutItemKind.LinearStage && part.Item.BehaviorBindingId == unit.FixedJigAxisId);
                if (!string.IsNullOrEmpty(unit.FixedJigAxisId) && stage is null) continue;
                double x = stage is null ? unit.FixedProductX ?? frame?.X ?? unit.BaseOrigin?.X ?? 0
                    : stage.X + (unit.FixedProductX ?? 0);
                double y = stage is null ? unit.FixedProductY ?? frame?.Y ?? unit.BaseOrigin?.Y ?? 0
                    : stage.Y + (unit.FixedProductY ?? 0);
                var support = stage ?? frame;
                var reference = new LayoutComponentDefinition
                {
                    Id = "__fixed-jig-reference-" + unit.Id, Name = "FIX-" + unit.Id, UnitId = unit.Id, Kind = LayoutComponentKind.Workpiece,
                    Transform = new Transform2D { X = x, Y = y },
                    Size = new Size2D { Width = UnitCarrierAnchorRuntimeConfiguration.PieceLength, Height = UnitCarrierAnchorRuntimeConfiguration.PieceWidth },
                    VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = Math.Max(20, support is null ? 20 : support.BaseElevation + support.VerticalHeight + 2), Height = 8 }
                };
                yield return CreateRenderItems([new LayoutItem(reference, 1, false)], null, true)[0] with
                {
                    IsJigReference = true
                };
            }
            yield break;
        }
        if (snapshot is null) yield break;
        var physicalInstances = new HashSet<string>(StringComparer.Ordinal);
        foreach (var body in snapshot.LayoutComponents.Where(part => part.RetainedFeedUnitId is not null && part.IsWorkpiecePresent == true))
        {
            var holder = snapshot.Robots.FirstOrDefault(robot => robot.HeldInstanceId == body.WorkpieceInstanceId);
            var support = geometry.FirstOrDefault(part => part.Item.Id == body.CarrierComponentId)
                ?? (holder is null ? null : geometry.FirstOrDefault(part => part.Item.Kind == LayoutItemKind.Robot && part.Item.BehaviorBindingId == holder.DeviceId));
            if (support is null) continue;
            if (body.WorkpieceInstanceId is { } instanceId) physicalInstances.Add(instanceId);
            var inspection = body.InspectionState ?? (snapshot.UnitMaterialExits.LastOrDefault(exit => exit.InstanceId == body.WorkpieceInstanceId)?.Verdict switch
            {
                "OK" => WorkpieceInspectionState.Passed,
                "NG" => WorkpieceInspectionState.Failed,
                _ => WorkpieceInspectionState.Pending
            });
            var part = new LayoutComponentDefinition
            {
                Id = body.Id, Name = body.WorkpieceInstanceId ?? body.Name, UnitId = body.RetainedFeedUnitId,
                Kind = LayoutComponentKind.Workpiece, Transform = new() { X = body.X, Y = body.Y, RotationDegrees = body.RotationDegrees },
                Size = new() { Width = body.Width, Height = body.Height },
                VerticalEnvelope = new() { BaseElevation = Math.Max(20, support.BaseElevation + support.VerticalHeight + 2), Height = 8 }
            };
            yield return CreateRenderItems([new LayoutItem(part, 1, false)], null, isDesignMode)[0] with { InspectionState = inspection };
        }
        var parts = geometry.Where(part => part.Item.Kind is LayoutItemKind.Conveyor or LayoutItemKind.MachineFrame)
            .Select(part => (Definition: part.Item.Component,
                Pose: new LayoutComponentSnapshot(part.Item.Id, part.Item.Name,
                    part.Item.Kind == LayoutItemKind.Conveyor ? LayoutComponentKind.Conveyor : LayoutComponentKind.MachineFrame,
                    part.X, part.Y, part.RotationDegrees, part.Width, part.Height, part.IsDetected, null),
                part.BaseElevation, part.VerticalHeight)).ToArray();
        foreach (var (slot, component) in UnitWorkpieceScenePoseResolver.Resolve(parts,
                     snapshot.UnitMaterialSlots.Where(slot => slot.InstanceId is null || !physicalInstances.Contains(slot.InstanceId)).ToArray()))
        {
            var visual = CreateRenderItems(new[] { new LayoutItem(component, 1, false) }, null, isDesignMode)[0];
            if (useRejectChuteHeight && slot.Verdict == "NG" && Scene3DModelBuilder.RejectChuteProductHeight(geometry, slot.UnitId, visual.X, visual.Y) is { } height)
                visual = visual with { BaseElevation = height };
            yield return visual with
            {
                InspectionState = slot.Verdict switch { "OK" => WorkpieceInspectionState.Passed, "NG" => WorkpieceInspectionState.Failed, _ => WorkpieceInspectionState.Pending },
                IsJigReference = slot.State != "Moving"
            };
        }
    }

    private LayoutRenderItem[] CreateRenderItems(IReadOnlyList<LayoutItem> items, SimulationSnapshot? snapshot)
    {
        var result = CreateRenderItems(items, snapshot, IsDesignMode);
        if (snapshot is null) return result;
        var t = _interpFrameT ?? InterpolationFactor(snapshot);
        return t < 1d ? ApplyInterpolation(result, t) : result;
    }

    internal static LayoutRenderItem[] CreateRenderItems(
        IReadOnlyList<LayoutItem> items,
        SimulationSnapshot? snapshot,
        bool isDesignMode)
    {
        var runtimeById = !isDesignMode && snapshot is not null
            ? snapshot.LayoutComponents.ToDictionary(item => item.Id, StringComparer.Ordinal)
            : new Dictionary<string, LayoutComponentSnapshot>(StringComparer.Ordinal);
        return items.Select(item =>
        {
            runtimeById.TryGetValue(item.Id, out var runtime);
            var verticalEnvelope = item.Component?.VerticalEnvelope;
            var hasExplicitVerticalEnvelope = verticalEnvelope is not null &&
                double.IsFinite(verticalEnvelope.BaseElevation) &&
                double.IsFinite(verticalEnvelope.Height) &&
                verticalEnvelope.Height > 0;
            var width = runtime?.Width ?? item.Width;
            var height = runtime?.Height ?? item.Height;
            return new LayoutRenderItem(
                item,
                runtime?.X ?? item.CurrentX,
                runtime?.Y ?? item.CurrentY,
                width,
                height,
                runtime?.RotationDegrees ?? item.RotationDegrees,
                hasExplicitVerticalEnvelope ? verticalEnvelope!.BaseElevation : 0,
                hasExplicitVerticalEnvelope
                    ? verticalEnvelope!.Height
                    : LayoutVerticalEnvelope.GetSchematicHeight(width, height),
                !hasExplicitVerticalEnvelope,
                item.Kind == LayoutItemKind.DigitalIo
                    ? snapshot?.Signals.FirstOrDefault(signal => signal.Id == item.BehaviorBindingId)?.Value == true
                    : runtime?.IsDetected,
                runtime?.CylinderState,
                runtime?.MotionProgress,
                runtime?.ConveyorRunning,
                runtime?.ConveyorDirection,
                runtime?.WorkpieceType,
                runtime?.InspectionState,
                runtime?.TransferOwnershipState);
        }).ToArray();
    }

    private LayoutItem? HitTestItem(Point point, SimulationSnapshot? snapshot)
    {
        LayoutItem? authoredItem = HitTestAuthoredItem(point, snapshot);
        return authoredItem ?? HitTestLegacyItem(point, snapshot);
    }

    // 작은 장치(센서·카메라·실린더·I/O)를 컨베이어 같은 큰 장치보다 먼저 고른다.
    public static int HitPriority(LayoutItemKind kind) => kind is LayoutItemKind.Camera or LayoutItemKind.DigitalIo ? 5 : kind is LayoutItemKind.DigitalSensor or LayoutItemKind.PneumaticCylinder ? 4 : 2;

    private LayoutItem? HitTestAuthoredItem(Point point, SimulationSnapshot? snapshot)
    {
        var authoredItems = GetAuthoredItems();
        if (authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var geometry = CreateRenderItems(authoredItems, snapshot);
        var projection = CreateProjection(geometry);
        if (UseEquipmentPresentation)
        {
            foreach (var item in geometry.OrderByDescending(item => HitPriority(item.Item.Kind)))
            {
                var g = GetEquipmentSceneGeometry(item);
                var corners = g.GetFootprintCorners().SelectMany(corner => new[] { projection.ToScreen(corner.X, corner.Y, g.BaseElevation), projection.ToScreen(corner.X, corner.Y, g.BaseElevation + g.VerticalHeight) }).ToArray();
                var bounds = Bounds(corners);
                bounds.Inflate(4 * Math.Min(ActualWidth / 1000, ActualHeight / 600), 4 * Math.Min(ActualWidth / 1000, ActualHeight / 600));
                if (bounds.Contains(point)) return item.Item;
            }
            return null;
        }
        if (IsFollowEnabled && _resources is not null)
        {
            foreach (var detail in GetViewerDetailFaces(geometry, snapshot, projection).OrderByDescending(detail => detail.Face.Depth))
                if (CreatePolygon(detail.Face.Points).FillContains(point)) return detail.Item.Item;
        }
        if (IsObliqueView && _resources is not null)
        {
            var faces = GetOrderedSchematicFaces(geometry, projection).Where(entry => !IsFollowEnabled || !HasViewerDetail(entry.Item)).Reverse();
            foreach (var entry in faces)
            {
                var shape = CreatePolygon(entry.Face.Points);
                if (shape.FillContains(point) || shape.StrokeContains(_resources.SelectionPen, point)) return entry.Item.Item;
            }
            return null;
        }
        foreach (var renderItem in geometry.Reverse())
        {
            if (IsFollowEnabled && HasViewerDetail(renderItem)) continue;
            if (HasCompositeBody(renderItem.Item.Kind) && _resources is not null)
            {
                if (GetSchematicVolumes(renderItem).Any(volume => GetVolumeFaces(volume.Geometry, projection).Any(face => ContainsFace(face.Points))))
                    return renderItem.Item;
                continue;

                bool ContainsFace(Point[] face)
                {
                    var shape = CreatePolygon(face);
                    return shape.FillContains(point) || shape.StrokeContains(_resources.SelectionPen, point);
                }
            }
            if (IsObliqueView)
            {
                var obliqueBounds = GetScreenBounds(renderItem, projection);
                obliqueBounds.Inflate(3, 3);
                if (obliqueBounds.Contains(point))
                {
                    return renderItem.Item;
                }
                continue;
            }

            var center = projection.ToScreen(renderItem.X, renderItem.Y);
            var width = Math.Max(8, renderItem.Width * projection.Scale);
            var height = Math.Max(8, renderItem.Height * projection.Scale);
            var bounds = new Rect(
                center.X - (width / 2),
                center.Y - (height / 2),
                width,
                height);
            bounds.Inflate(3, 3);
            if (bounds.Contains(RotatePoint(point, center, -renderItem.RotationDegrees)))
            {
                return renderItem.Item;
            }
        }

        return null;
    }

    private LayoutItem? HitTestLegacyItem(Point point, SimulationSnapshot? snapshot)
    {
        var items = ItemsSource?.ToArray() ?? Array.Empty<LayoutItem>();
        if (items.Any(item => item.Component is not null) || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var axisItems = items.Where(item => item.Kind == LayoutItemKind.Axis).ToArray();
        var deviceItems = items.Where(item => item.Kind == LayoutItemKind.Device).ToArray();
        var railMaximum = Math.Max(0, ActualHeight - 90);
        var railMinimum = Math.Min(160, railMaximum);
        var railY = Math.Clamp(ActualHeight * 0.62, railMinimum, railMaximum);
        var railLeft = 72d;
        var railRight = Math.Max(railLeft + 160, ActualWidth - 72);
        var (worldMinimum, worldMaximum) = ResolveWorldRange(axisItems, deviceItems);
        IReadOnlyDictionary<LayoutItem, double> axisRailYs = CreateLegacyAxisRailYs(axisItems, railY);

        foreach (var axis in axisItems.Reverse())
        {
            var state = snapshot?.Axes.FirstOrDefault(candidate => candidate.Id == axis.Id);
            var position = state?.Position ?? (axis.Model as VirtualAxisDefinition)?.HomePosition ?? axis.Position.X;
            var x = WorldToScreen(position, railLeft, railRight, worldMinimum, worldMaximum);
            if (new Rect(x - 44, axisRailYs[axis] - 24, 88, 48).Contains(point))
            {
                return axis;
            }
        }

        var deviceRailY = axisRailYs.Count == 0 ? railY : axisRailYs.Values.Min();
        foreach (var device in deviceItems.Reverse())
        {
            var x = WorldToScreen(device.Position.X, railLeft, railRight, worldMinimum, worldMaximum);
            var isCamera = device.Model is DeviceDefinition { Kind: DeviceKind.Camera };
            var y = Math.Max(68, deviceRailY - (isCamera ? 170 : 105));
            if (new Rect(x - 46, y, 92, 42).Contains(point))
            {
                return device;
            }
        }

        return null;
    }

    private LayoutTransformHandle? HitTestTransformHandle(Point point)
    {
        if (!CanMovePlacement || TransformRequested is null || CreateCurrentProjection() is not { CanMapToWorld: true })
        {
            return null;
        }

        var authoredItems = GetAuthoredItems();
        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var selected = geometry.Where(item => item.Item.IsSelected).ToArray();
        if (selected.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        var projection = CreateProjection(geometry);
        var handles = selected.Length == 1
            ? GetTransformHandleCenters(selected[0], projection)
            : GetSelectionTransformHandleCenters(selected, projection);
        foreach (var handle in Enum.GetValues<LayoutTransformHandle>().Reverse())
        {
            if ((handles[handle] - point).Length <= 9d)
            {
                return handle;
            }
        }
        return null;
    }

    private static IReadOnlyDictionary<LayoutTransformHandle, Point>
        GetSelectionTransformHandleCenters(
            IReadOnlyList<LayoutRenderItem> items,
            SceneViewportProjection projection)
    {
        var bounds = GetSelectionScreenBounds(items, projection);
        var topCenter = new Point(bounds.Left + (bounds.Width / 2d), bounds.Top);
        return new Dictionary<LayoutTransformHandle, Point>
        {
            [LayoutTransformHandle.TopLeft] = bounds.TopLeft,
            [LayoutTransformHandle.TopRight] = bounds.TopRight,
            [LayoutTransformHandle.BottomRight] = bounds.BottomRight,
            [LayoutTransformHandle.BottomLeft] = bounds.BottomLeft,
            [LayoutTransformHandle.Rotation] = topCenter + new Vector(0, -24d)
        };
    }

    private static Rect GetSelectionScreenBounds(
        IReadOnlyList<LayoutRenderItem> items,
        SceneViewportProjection projection)
    {
        if (projection.IsObliqueView)
        {
            var firstFootprint = GetSceneGeometry(items[0]).GetFootprintCorners()
                .Select(point => projection.ToScreen(point.X, point.Y))
                .ToArray();
            var planBounds = Bounds(firstFootprint);
            foreach (var item in items.Skip(1))
            {
                var footprint = GetSceneGeometry(item).GetFootprintCorners()
                    .Select(point => projection.ToScreen(point.X, point.Y))
                    .ToArray();
                planBounds.Union(Bounds(footprint));
            }
            return planBounds;
        }

        var bounds = GetScreenBounds(items[0], projection);
        foreach (var item in items.Skip(1))
        {
            bounds.Union(GetScreenBounds(item, projection));
        }
        return bounds;
    }

    private static IReadOnlyDictionary<LayoutTransformHandle, Point> GetTransformHandleCenters(
        LayoutRenderItem item,
        SceneViewportProjection projection)
    {
        var topLeft = GetRotatedLocalPoint(item, projection, -item.Width / 2d, -item.Height / 2d);
        var topRight = GetRotatedLocalPoint(item, projection, item.Width / 2d, -item.Height / 2d);
        var bottomRight = GetRotatedLocalPoint(item, projection, item.Width / 2d, item.Height / 2d);
        var bottomLeft = GetRotatedLocalPoint(item, projection, -item.Width / 2d, item.Height / 2d);
        var topCenter = GetRotatedLocalPoint(item, projection, 0d, -item.Height / 2d);
        if (projection.IsObliqueView)
        {
            var center = projection.ToScreen(
                item.X,
                item.Y,
                item.BaseElevation + item.VerticalHeight);
            var obliqueOutward = topCenter - center;
            if (obliqueOutward.Length > 0)
            {
                obliqueOutward.Normalize();
            }
            return new Dictionary<LayoutTransformHandle, Point>
            {
                [LayoutTransformHandle.TopLeft] = topLeft,
                [LayoutTransformHandle.TopRight] = topRight,
                [LayoutTransformHandle.BottomRight] = bottomRight,
                [LayoutTransformHandle.BottomLeft] = bottomLeft,
                [LayoutTransformHandle.Rotation] = topCenter + (obliqueOutward * 24d)
            };
        }

        var rotationRadians = (item.RotationDegrees - 90d) * Math.PI / 180d;
        var outward = new Vector(Math.Cos(rotationRadians), Math.Sin(rotationRadians));
        return new Dictionary<LayoutTransformHandle, Point>
        {
            [LayoutTransformHandle.TopLeft] = topLeft,
            [LayoutTransformHandle.TopRight] = topRight,
            [LayoutTransformHandle.BottomRight] = bottomRight,
            [LayoutTransformHandle.BottomLeft] = bottomLeft,
            [LayoutTransformHandle.Rotation] = topCenter + (outward * 24d)
        };
    }

    private static Point GetRotatedLocalPoint(
        LayoutRenderItem item,
        SceneViewportProjection projection,
        double localX,
        double localY)
    {
        if (projection.IsObliqueView)
        {
            var radians = item.RotationDegrees * Math.PI / 180d;
            var worldX = item.X + (localX * Math.Cos(radians)) - (localY * Math.Sin(radians));
            var worldY = item.Y + (localX * Math.Sin(radians)) + (localY * Math.Cos(radians));
            return projection.ToScreen(worldX, worldY, item.BaseElevation + item.VerticalHeight);
        }

        var center = projection.ToScreen(item.X, item.Y);
        var point = new Point(
            center.X + (localX * projection.Scale),
            center.Y + (localY * projection.Scale));
        return RotatePoint(point, center, item.RotationDegrees);
    }

    private void UpdateMove(Point point)
    {
        if (_gestureProjection is not { Scale: > 0 } projection)
        {
            return;
        }

        MoveRequested?.Invoke(
            this,
            new MachineSceneMoveRequestedEventArgs(
                MachineSceneMoveAction.Update,
                ComputeMoveDelta(projection, point - _gestureStart)));
    }

    private void RaiseMarqueeSelection(Rect bounds, ModifierKeys modifiers)
    {
        var items = GetItemsInMarquee(bounds);
        MarqueeSelectionRequested?.Invoke(
            this,
            new MachineSceneMarqueeSelectionRequestedEventArgs(items, modifiers));
    }

    private LayoutItem[] GetItemsInMarquee(Rect bounds)
    {
        var authoredItems = GetAuthoredItems();
        if (authoredItems.Length == 0 || ActualWidth < 1 || ActualHeight < 1)
        {
            return Array.Empty<LayoutItem>();
        }

        var geometry = CreateRenderItems(authoredItems, SnapshotSource?.Latest);
        var projection = CreateProjection(geometry);
        return geometry
            .Where(item => UseEquipmentPresentation
                ? bounds.IntersectsWith(GetScreenBounds(item, projection))
                : bounds.Contains(GetScreenBounds(item, projection)))
            .Select(item => item.Item)
            .ToArray();
    }

    private SceneViewportProjection? CreateCurrentProjection()
    {
        var authoredItems = GetAuthoredItems();
        if ((authoredItems.Length == 0 && !(ReferenceUnitFrames?.Any() ?? false)) || ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }
        return CreateProjection(CreateRenderItems(authoredItems, SnapshotSource?.Latest));
    }

    private SceneViewportProjection? CreateDropProjection()
    {
        if (ActualWidth < 1 || ActualHeight < 1)
        {
            return null;
        }

        return CreateCurrentProjection()
            ?? _viewProjection
            ?? SceneViewportProjection.CreateEmpty(ActualWidth, ActualHeight, IsObliqueView, _cameraYaw, _cameraPitch);
    }

    private void UpdateLibraryDrag(DragEventArgs e)
    {
        var item = GetLibraryItem(e.Data);
        if (!IsDesignMode || item is null || !ShowLibraryDropPreview(e.GetPosition(this), item.Kind, GetPaletteCard(e.Data)?.Spec.PresetId ?? item.PresetId, GetPaletteCard(e.Data)?.Spec.CameraInputKind ?? item.CameraInputKind))
        {
            e.Effects = DragDropEffects.None;
            ClearLibraryDropPreview();
        }
        else
        {
            e.Effects = DragDropEffects.Copy;
        }
        e.Handled = true;
    }

    private void ClearLibraryDropPreview()
    {
        if (_libraryDropPreviewPoint is null)
        {
            return;
        }
        _libraryDropPreviewPoint = null;
        _libraryDropPreviewKind = null;
        InvalidateScene();
    }

    private static ComponentLibraryItem? GetLibraryItem(IDataObject data) =>
        data.GetDataPresent(typeof(ComponentLibraryItem))
            ? data.GetData(typeof(ComponentLibraryItem)) as ComponentLibraryItem
            : GetPaletteCard(data)?.Item;

    private static DeviceCardItem? GetPaletteCard(IDataObject data) =>
        data.GetDataPresent(typeof(DeviceCardItem))
            ? data.GetData(typeof(DeviceCardItem)) as DeviceCardItem
            : null;

    private IEnumerable<LayoutRenderItem> GetPresentationGeometry(IEnumerable<LayoutRenderItem> geometry)
    {
        if (!IsFollowEnabled || UseEquipmentPresentation) return geometry;
        var authored = GetAuthoredItems();
        var emptyFrameIds = (ReferenceUnitFrames ?? []).Where(frame => !authored.Any(item => item.UnitId == frame.UnitId))
            .Select(frame => frame.Id).ToHashSet(StringComparer.Ordinal);
        return geometry.Where(item => !emptyFrameIds.Contains(item.Item.Id) || authored.Contains(item.Item));
    }

    // 실행 중 자동 맞춤(크기 변경 등으로 보기를 다시 잡을 때)은 실행 전 배치(스냅샷 없음)로 범위를 잡는다. 검사 카메라 장면은 축 · 실린더 위치를 따라 맞추므로 그대로 둔다.
    private SceneViewportProjection CreateProjection(IReadOnlyList<LayoutRenderItem> geometry) =>
        _viewProjection ??= CreateFitProjection(_runStartView is not null && !IsInspectionCameraScene
            ? GetPresentationGeometry(CreateRenderItems((ReferenceUnitFrames ?? []).Concat(GetAuthoredItems()).ToArray(), null)).ToArray()
            : geometry);

    private SceneViewportProjection CreateFitProjection(IReadOnlyList<LayoutRenderItem> geometry) =>
        IsInspectionCameraScene ? CreateInspectionFitProjection(geometry, ActualWidth, ActualHeight) : UseEquipmentPresentation && UseObservationPresentation
            ? SceneViewportProjection.CreateEquipmentFill(geometry.Where(item => item.Item.Kind is not (LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece)).Select(GetEquipmentSceneGeometry).ToArray(), ActualWidth, ActualHeight, IsObliqueView) : UseEquipmentPresentation
            ? SceneViewportProjection.CreateEquipment(geometry.Where(item => item.Item.Kind is not (LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece)).Select(GetEquipmentSceneGeometry).ToArray(), ActualWidth, ActualHeight, IsObliqueView)
            : IsFollowEnabled
            ? SceneViewportProjection.CreateSimulation(
                GetPresentationGeometry(geometry.Concat(CreateRenderItems((ReferenceUnitFrames ?? []).ToArray(), null))).Select(GetSceneGeometry).ToArray(),
                ActualWidth, ActualHeight, IsObliqueView, _cameraYaw, _cameraPitch)
            : SceneViewportProjection.Create(
            geometry.Concat(CreateRenderItems((ReferenceUnitFrames ?? []).ToArray(), null)).Select(GetSceneGeometry).ToArray(),
            ActualWidth,
            ActualHeight,
            IsObliqueView, _cameraYaw, _cameraPitch);

    private SceneViewportProjection CreateInspectionFitProjection(IReadOnlyList<LayoutRenderItem> source, double width, double height)
    {
        var geometry = GetPresentationGeometry(source).ToArray();
        var camera = geometry.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.Camera && item.Item.BehaviorBindingId == InspectionCameraId);
        if (camera is null) return SceneViewportProjection.CreateEquipment(geometry.Select(GetEquipmentSceneGeometry).ToArray(), width, height, IsObliqueView);
        var context = geometry.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.PneumaticCylinder && item.Item.UnitId == camera.Item.UnitId);
        var bounds = GetInspectionCameraAssembly(camera, geometry);
        if (context is not null)
        {
            var tip = context.Y + 30 + (context.MotionProgress ?? 0) * (EquipmentDevice(context)?.Cylinder?.Stroke ?? context.Height);
            bounds = bounds.Concat(new SceneViewportGeometry[] { new(context.X, context.Y, 40, 60, 0, 82, 28),
                new(context.X, (context.Y + 30 + tip) / 2, 10, tip - context.Y - 30, 0, 90, 8), new(context.X, tip + 3, 52, 6, 0, 84, 22) }).ToArray();
        }
        return SceneViewportProjection.CreateEquipmentFocus(bounds, width, height, IsObliqueView);
    }

    private SceneViewportGeometry[] GetInspectionCameraAssembly(LayoutRenderItem item, IReadOnlyList<LayoutRenderItem> items)
    {
        var head = GetEquipmentSceneGeometry(item);
        var camera = EquipmentDevice(item)?.Camera;
        var axisId = camera?.Geometry is { } geometry ? geometry.AxisId : camera?.NumericalInput?.AxisId;
        var axis = items.FirstOrDefault(part => part.Item.Kind == LayoutItemKind.LinearStage && part.Item.BehaviorBindingId == axisId);
        double x = head.X, y = item.Y, top = item.BaseElevation + item.VerticalHeight;
        if (axis is not null)
        {
            double carriageX = axis.Item.Component!.Transform.X + (InterpolatedAxisPosition(axisId, SnapshotSource?.Latest) ?? EquipmentAxis(axis)?.HomePosition ?? 0) + 30;
            return [new(x, y, 36, 36, 0, top - 34, 34), new(carriageX, axis.Y, 12, 12, 0, 50, Math.Max(1, top - 40)),
                new((carriageX + x) / 2, (axis.Y + y) / 2, Math.Abs(carriageX - x) + 8, Math.Abs(axis.Y - y) + 8, 0, top + 4, 6)];
        }
        double poleY = y + (y >= 0 ? 95 : -95);
        return [new(x, y, 36, 36, 0, top - 34, 34), new(x, poleY, 10, 10, 0, 0, top + 10),
            new(x, (poleY + y) / 2, 8, Math.Abs(poleY - y), 0, top + 4, 6)];
    }

    private SceneViewportProjection OrbitProjection(SceneViewportProjection projection, Vector delta)
    {
        var geometry = GetPresentationGeometry(CreateRenderItems((ReferenceUnitFrames ?? []).Concat(GetAuthoredItems()).ToArray(), SnapshotSource?.Latest)).Select(GetSceneGeometry).ToArray();
        if (geometry.Length == 0) return projection.OrbitAt(default, 0, delta);
        double x = (geometry.Min(item => item.X - item.Width / 2) + geometry.Max(item => item.X + item.Width / 2)) / 2;
        double y = (geometry.Min(item => item.Y - item.Height / 2) + geometry.Max(item => item.Y + item.Height / 2)) / 2;
        double height = (geometry.Min(item => item.BaseElevation) + geometry.Max(item => item.BaseElevation + item.VerticalHeight)) / 2;
        return projection.OrbitAt(new Point(x, y), height, delta);
    }

    private void UpdateOrbit(Point point)
    {
        NoteUserView();
        StopFollowing();
        if (_gestureProjection is not { } projection) return;
        _viewProjection = OrbitProjection(projection, point - _gestureStart);
        _cameraYaw = _viewProjection.Value.YawDegrees;
        _cameraPitch = _viewProjection.Value.PitchDegrees;
        DrawGrid();
        InvalidateScene();
    }

    private void UpdatePan(Point point)
    {
        NoteUserView();
        StopFollowing();
        SetCurrentValue(IsSelectionFollowingProperty, false);
        if (_gestureProjection is not { } projection)
        {
            return;
        }

        _viewProjection = projection.Translate(point - _gestureStart);
        DrawGrid();
        InvalidateScene();
    }

    private void UpdateTransform(Point point)
    {
        if (_gestureProjection is not { } projection)
        {
            return;
        }
        RaiseTransform(
            MachineSceneMoveAction.Update,
            projection.ToWorld(point, _gestureElevation),
            Keyboard.Modifiers);
    }

    private void RaiseTransform(
        MachineSceneMoveAction action,
        Point worldPoint,
        ModifierKeys modifiers = ModifierKeys.None)
    {
        if (_transformHandle is not { } handle)
        {
            return;
        }
        TransformRequested?.Invoke(
            this,
            new MachineSceneTransformRequestedEventArgs(action, handle, worldPoint, modifiers));
    }

    private static Cursor GetTransformCursor(LayoutTransformHandle handle) => handle switch
    {
        LayoutTransformHandle.TopLeft or LayoutTransformHandle.BottomRight => Cursors.SizeNWSE,
        LayoutTransformHandle.TopRight or LayoutTransformHandle.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Hand
    };

    private void ResetViewProjection()
    {
        _viewProjection = null;
        _zoomFactor = 1d;
    }

    private static double PositiveModulo(double value, double divisor) =>
        ((value % divisor) + divisor) % divisor;

    private static Rect GetScreenBounds(LayoutRenderItem item, SceneViewportProjection projection)
    {
        if (projection.IsObliqueView)
        {
            return Bounds(GetProjectedVolumePoints(item, projection));
        }

        var center = projection.ToScreen(item.X, item.Y);
        var width = Math.Max(8, item.Width * projection.Scale);
        var height = Math.Max(8, item.Height * projection.Scale);
        var radians = item.RotationDegrees * Math.PI / 180d;
        var cosine = Math.Abs(Math.Cos(radians));
        var sine = Math.Abs(Math.Sin(radians));
        var rotatedWidth = (width * cosine) + (height * sine);
        var rotatedHeight = (width * sine) + (height * cosine);
        return new Rect(
            center.X - (rotatedWidth / 2),
            center.Y - (rotatedHeight / 2),
            rotatedWidth,
            rotatedHeight);
    }

    private static Rect GetTopFaceScreenBounds(LayoutRenderItem item, SceneViewportProjection projection) =>
        projection.IsObliqueView
            ? Bounds(GetSceneGeometry(item).GetFootprintCorners().Select(point =>
                projection.ToScreen(point.X, point.Y, item.BaseElevation + item.VerticalHeight)).ToArray())
            : GetScreenBounds(item, projection);

    private static Point[] GetProjectedVolumePoints(LayoutRenderItem item, SceneViewportProjection projection)
    {
        var geometry = GetSceneGeometry(item);
        return geometry.GetFootprintCorners().SelectMany(point => new[]
        {
            projection.ToScreen(point.X, point.Y, item.BaseElevation),
            projection.ToScreen(point.X, point.Y, item.BaseElevation + item.VerticalHeight)
        }).ToArray();
    }

    private static SceneViewportGeometry GetSceneGeometry(LayoutRenderItem item) => new(
        item.X,
        item.Y,
        item.Width,
        item.Height,
        item.RotationDegrees,
        item.BaseElevation,
        item.VerticalHeight);

    private double GetSelectionReferenceElevation()
    {
        var selected = CreateRenderItems(GetAuthoredItems(), SnapshotSource?.Latest)
            .Where(item => item.Item.IsSelected)
            .ToArray();
        return selected.Length == 1 ? selected[0].BaseElevation + selected[0].VerticalHeight : 0;
    }

    private static Rect NormalizeRect(Point first, Point second) => new(
        new Point(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y)),
        new Point(Math.Max(first.X, second.X), Math.Max(first.Y, second.Y)));

    private void ResetPointerGesture(bool releaseMouse)
    {
        _pointerGesture = PointerGesture.None;
        _gestureButton = MouseButton.Left;
        _pressedItem = null;
        _browsePickToObserve = null;
        _gestureProjection = null;
        _gestureModifiers = ModifierKeys.None;
        _gestureElevation = 0;
        _marqueeBounds = null;
        _shiftGuideAlongX = null;
        _transformHandle = null;
        Cursor = null;
        if (releaseMouse && IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        InvalidateScene();
    }

    private LayoutItem[] GetAuthoredItems() => ItemsSource?
        .Where(item => item.Component is not null)
        .OrderBy(item => item.ZIndex)
        .ThenBy(item => item.Id, StringComparer.Ordinal)
        .ToArray() ?? Array.Empty<LayoutItem>();

    private static Point RotatePoint(Point point, Point center, double degrees)
    {
        var radians = degrees * Math.PI / 180d;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var x = point.X - center.X;
        var y = point.Y - center.Y;
        return new Point(
            center.X + (x * cosine) - (y * sine),
            center.Y + (x * sine) + (y * cosine));
    }

    private void DrawEquipmentImage(
        DrawingContext context,
        LayoutItemKind kind,
        Rect bounds,
        double opacity)
    {
        if (_resources is null || !_resources.EquipmentImages.TryGetValue(kind, out var image))
        {
            return;
        }

        var padding = kind == LayoutItemKind.MachineFrame ? 5d : 3d;
        var availableWidth = Math.Max(1, bounds.Width - (padding * 2));
        var availableHeight = Math.Max(1, bounds.Height - (padding * 2));
        var scale = Math.Min(availableWidth / image.Width, availableHeight / image.Height);
        var imageWidth = image.Width * scale;
        var imageHeight = image.Height * scale;
        var destination = new Rect(
            bounds.Left + ((bounds.Width - imageWidth) / 2),
            bounds.Top + ((bounds.Height - imageHeight) / 2),
            imageWidth,
            imageHeight);
        context.PushOpacity(opacity);
        context.DrawImage(image, destination);
        context.Pop();
    }

    private void DrawSensorField(DrawingContext context, Rect bounds, Point center, bool isDetected)
    {
        var field = new StreamGeometry();
        using (var geometry = field.Open())
        {
            geometry.BeginFigure(new Point(bounds.Right, center.Y - 7), true, true);
            geometry.LineTo(new Point(bounds.Right + 22, center.Y - 15), true, false);
            geometry.LineTo(new Point(bounds.Right + 22, center.Y + 15), true, false);
            geometry.LineTo(new Point(bounds.Right, center.Y + 7), true, false);
        }
        field.Freeze();
        context.DrawGeometry(
            isDetected ? _resources!.SensorOnFieldFill : _resources!.VisionFieldFill,
            isDetected ? _resources.SensorOnDashPen : _resources.VisionDashPen,
            field);
    }

    // 기준 반지름 15 px = 감지 영역 부채꼴 끝단의 반높이(±15)라서, 파동이 .5→1.4배가 되면 부채꼴 길이(22 px) 안쪽까지 퍼진다.
    // ease-out은 시안 cubic-bezier(0,0,.58,1) 대신 1-(1-t)^3으로 근사한다. 프레임마다 Brush · Pen을 만들지 않으려고 기존 SensorOnPen에 불투명도만 건다.
    private void DrawSensorWave(DrawingContext context, Point center)
    {
        var (ratio, opacity) = SceneMotionClock.SensorWave();
        var radius = 15d * ratio;
        context.PushOpacity(opacity);
        context.DrawEllipse(null, _resources!.SensorOnPen, center, radius, radius);
        context.Pop();
    }

    private void DrawSelectedComponentLabel(DrawingContext context, LayoutRenderItem item, SceneViewportProjection projection)
    {
        if (UseEquipmentPresentation || IsFollowEnabled)
        {
            // 시뮬레이션은 시안 "이름" 토글이 꺼지면 장면 글자를 모두 숨긴다(spec5:431).
            if (IsFollowEnabled && !AreNamesVisible) return;
            DrawEquipmentSelectedComponentLabel(context, item, projection);
            return;
        }
        var bounds = GetTopFaceScreenBounds(item, projection);
        var text = $"{item.Item.Name} {item.Item.Id}";
        var formatted = GetText(text, 11, _resources!.AccentBrush, Math.Max(1, ActualWidth - 12));
        var width = formatted.Width + 8;
        var x = Math.Clamp(bounds.Left + 3, 2, Math.Max(2, ActualWidth - width - 2));
        var y = Math.Clamp(bounds.Top - (IsDesignMode ? 44 : 20), 2, Math.Max(2, ActualHeight - formatted.Height - 4));
        if (_labelOverlayBounds.IntersectsWith(new Rect(x, y, width, formatted.Height + 2)))
        {
            if (_labelOverlayBounds.Left > 12)
            {
                formatted = GetText(text, 11, _resources.AccentBrush, _labelOverlayBounds.Left - 12);
                width = formatted.Width + 8;
                x = Math.Min(x, Math.Max(2, _labelOverlayBounds.Left - width - 2));
                y = Math.Min(y, Math.Max(2, ActualHeight - formatted.Height - 4));
            }
            else if (_labelOverlayBounds.Top > formatted.Height + 4)
            {
                y = _labelOverlayBounds.Top - formatted.Height - 4;
            }
            else
            {
                y = _labelOverlayBounds.Bottom + 2;
            }
        }
        var badge = new Rect(x, y, width, formatted.Height + 2);
        LastRenderedSelectedLabelBounds = badge;
        context.DrawRoundedRectangle(_resources.StatusBadgeFill, null, badge, 3, 3);
        context.DrawText(formatted, new Point(x + 4, y + 1));
    }

    private void DrawEquipmentSelectedComponentLabel(DrawingContext context, LayoutRenderItem item, SceneViewportProjection projection)
    {
        var pixelScale = Math.Min(ActualWidth / 1000, ActualHeight / 600);
        var geometry = GetEquipmentSceneGeometry(item);
        var point = projection.ToScreen(geometry.X, geometry.Y, geometry.BaseElevation + geometry.VerticalHeight + 22);
        // 이름 뒤에는 화면 태그(CV-01 · CAM-01 등)만 붙인다. 부품 ID(camera-1 등)는 내부 키라 쓰지 않는다(2026-12-03 사용자 지시).
        var code = ChannelCodeResolver is { } resolveCode ? resolveCode(item.Item) ?? string.Empty : string.Empty;
        var labelText = code.Length > 0 ? $"{item.Item.CurrentName} · {code}" : item.Item.CurrentName;
        // 기울인 보기: 시안 이름표는 13/600 Ovl.n9, 화면 배율과 무관, 강조색 없이 후광만(A2 S2).
        var formatted = IsObliqueView || IsFollowEnabled
            ? GetText(labelText, 13, _resources!.SceneSelectedTextBrush, Math.Max(1, ActualWidth - 8), semiBold: true)
            : GetText(labelText, 13 * pixelScale, _resources!.AccentBrush, Math.Max(1, ActualWidth - 8), semiBold: true);
        var top = _labelHeaderBounds.IsEmpty ? 4 : Math.Max(4, _labelHeaderBounds.Bottom + 4);
        var bottom = _labelFooterBounds.IsEmpty ? ActualHeight - 4 : Math.Min(ActualHeight - 4, _labelFooterBounds.Top - 4);
        var labelSize = new Size(formatted.Width, formatted.Height);
        var origin = IsInspectionCameraScene
            ? new Point(Math.Clamp(GetBoxScreenBounds(item, projection).Left, 4, Math.Max(4, ActualWidth - formatted.Width - 4)),
                Math.Clamp(GetBoxScreenBounds(item, projection).Top - formatted.Height - 6, top, Math.Max(top, bottom - formatted.Height))) : UseObservationPresentation && IsObliqueView
            ? SceneGuideMetrics.PlaceSimulationLabel(GetBoxScreenBounds(item, projection), labelSize,
                new Rect(4, top, Math.Max(0, ActualWidth - 8), Math.Max(0, bottom - top)), GetObservationLabelObstacles(item, projection)).TopLeft : IsFollowEnabled
            ? SceneGuideMetrics.PlaceSimulationLabel(GetBoxScreenBounds(item, projection), labelSize,
                new Rect(4, top, Math.Max(0, ActualWidth - 8), Math.Max(0, bottom - top)), _simulationLabelOverlayBounds).TopLeft
            : IsObliqueView && UseEquipmentPresentation
            ? PlaceEquipmentSelectedLabel(item, point, labelSize, formatted.Baseline, new Rect(4, top, Math.Max(0, ActualWidth - 8), Math.Max(0, bottom - top)))
            : new Point(Math.Clamp(point.X - formatted.Width / 2, 4, Math.Max(4, ActualWidth - formatted.Width - 4)),
                Math.Clamp(point.Y - formatted.Baseline, top, Math.Max(top, bottom - formatted.Height)));
        LastRenderedSelectedLabelBounds = new Rect(origin, labelSize);
        if (IsObliqueView || IsFollowEnabled)
        {
            // 시안 r1dSelLabel: 위 가운데 자리에서 옮겨졌으면(세로가 다르거나 가로 14 px 넘게) 장치 윗면 가운데에서 이름표까지 선(글자색 · 0.8)을 긋는다.
            var preferred = new Point(point.X - labelSize.Width / 2, point.Y - formatted.Baseline);
            if (IsObliqueView && UseEquipmentPresentation && !UseObservationPresentation && !IsInspectionCameraScene
                && (Math.Abs(origin.Y - preferred.Y) > 1 || Math.Abs(origin.X - preferred.X) > 14))
            {
                var surface = projection.ToScreen(geometry.X, geometry.Y, geometry.BaseElevation + geometry.VerticalHeight);
                var end = new Point(Math.Clamp(surface.X, origin.X, origin.X + labelSize.Width), origin.Y > preferred.Y ? origin.Y : origin.Y + labelSize.Height);
                context.DrawLine(new Pen(_resources.SceneSelectedTextBrush, 0.8), surface, end);
            }
            _equipmentLabelRects.Add(new Rect(origin, labelSize));
            DrawHaloText(context, labelText, 13, _resources.SceneSelectedTextBrush, origin, semiBold: true);
            return;
        }
        if (EditGuides is not null) _equipmentLabelRects.Add(new Rect(origin, labelSize));
        var outline = new Pen(_resources!.DeviceFill, 3 * pixelScale);
        context.DrawGeometry(null, outline, formatted.BuildGeometry(origin));
        context.DrawText(formatted, origin);
    }

    // 시안 r1dSelLabel(R1d · R335 · R447): 기울인 장비 보기의 선택 이름표. point = 장치 윗면 가운데 위 22 mm 화면 점(글자 기준선 자리).
    // 후보: 가운데 → 오른쪽으로 펼침(왼쪽 끝 = 기준 − 12) → 왼쪽으로 펼침(오른쪽 끝 = 기준 + 12) → 22 px 위 → 44 px 위, 그다음 가로 12 · 70 · 130 · 190 px ×
    // 세로 0 · −22 · 22 · 44 · −44 · 66 px 자리(오른쪽 펼침 · 왼쪽 펼침)를 가까운 순으로 본다. 장면 밖(머리말 · 바닥 영역 포함) · 떠 있는 카드 · 이미 놓은 글자 ·
    // 다른 장치 몸체와 겹치면 다음 후보, 다 막히면 가운데 자리다.
    private Point PlaceEquipmentSelectedLabel(LayoutRenderItem item, Point point, Size size, double baseline, Rect available)
    {
        var y = point.Y - baseline;
        var candidates = new List<Point>
        {
            new(point.X - size.Width / 2, y),
            new(point.X - 12, y),
            new(point.X + 12 - size.Width, y),
            new(point.X - size.Width / 2, y - 22),
            new(point.X - size.Width / 2, y - 44)
        };
        var extra = new List<(Point Origin, double Distance)>();
        foreach (var dx in new[] { 12d, 70, 130, 190 })
            foreach (var dy in new[] { 0d, -22, 22, 44, -44, 66 })
            {
                extra.Add((new Point(point.X + dx, y + dy), dx + Math.Abs(dy)));
                extra.Add((new Point(point.X - dx - size.Width, y + dy), dx + Math.Abs(dy)));
            }
        candidates.AddRange(extra.OrderBy(entry => entry.Distance).Select(entry => entry.Origin));
        foreach (var origin in candidates)
        {
            var rect = new Rect(origin, size);
            if (!available.Contains(rect) || _labelOverlayBounds.IntersectsWith(rect) || _labelObstacleBounds.IntersectsWith(rect)) continue;
            var padded = rect;
            padded.Inflate(2, 2);
            if (_equipmentLabelRects.Any(placed => placed.IntersectsWith(padded)) || CrossesEquipmentLabelLine(rect) || HitsEquipmentBody(rect, item)) continue;
            return origin;
        }
        return new Point(Math.Clamp(candidates[0].X, available.Left, Math.Max(available.Left, available.Right - size.Width)),
            Math.Clamp(candidates[0].Y, available.Top, Math.Max(available.Top, available.Bottom - size.Height)));
    }

    // 이름표가 피할 다른 장치 몸체(SceneLabelPlacement.IsBodyObstacle): 장비 표현 도형 범위 8꼭짓점의 볼록 껍질(+4 px). DrawEquipmentLayout 첫머리에 채운다.
    private List<(LayoutRenderItem Item, Point[] Hull, Rect Box)> _equipmentLabelBodies = [];

    private List<(LayoutRenderItem Item, Point[] Hull, Rect Box)> GetEquipmentLabelBodies(IReadOnlyList<LayoutRenderItem> items, SceneViewportProjection projection)
    {
        var bodies = new List<(LayoutRenderItem Item, Point[] Hull, Rect Box)>();
        foreach (var item in items)
        {
            if (!SceneLabelPlacement.IsBodyObstacle(item.Item.Kind)) continue;
            var g = GetEquipmentSceneGeometry(item);
            var corners = g.GetFootprintCorners().SelectMany(corner => new[] { projection.ToScreen(corner.X, corner.Y, g.BaseElevation), projection.ToScreen(corner.X, corner.Y, g.BaseElevation + g.VerticalHeight) }).ToArray();
            var hull = SceneLabelPlacement.Inflate(SceneLabelPlacement.ConvexHull(corners), SceneLabelPlacement.BodyMargin);
            if (hull.Length > 0) bodies.Add((item, hull, Bounds(hull)));
        }
        return bodies;
    }

    private bool HitsEquipmentBody(Rect rect, LayoutRenderItem? owner)
    {
        foreach (var (item, hull, box) in _equipmentLabelBodies)
            if (!ReferenceEquals(item, owner) && item.Item.Id != owner?.Item.Id && box.IntersectsWith(rect) && SceneLabelPlacement.Intersects(rect, hull)) return true;
        return false;
    }

    // 안내 선분(_equipmentLabelLines, 축 표시 선)이 이름표 범위(±1 px)를 지나가는지.
    private bool CrossesEquipmentLabelLine(Rect rect)
    {
        rect.Inflate(1, 1);
        foreach (var (a, b) in _equipmentLabelLines) if (SceneLabelPlacement.SegmentIntersectsRect(a, b, rect)) return true;
        return false;
    }

    // 이미 놓은 이름표 · 안내 자리 · 다른 장치 몸체와 겹치면 시안 sceneNameOverlay처럼 18 px씩 위 · 아래로 번갈아(위 먼저) 옮겨 빈 자리를 찾는다.
    // 가까운 위 · 아래(±54 px)가 막히면 같은 줄의 옆 자리를 먼저 보고, 그다음 남은 위 · 아래 자리를 본다(EquipmentLabelShifts, 장면 밖 자리는 건너뜀).
    // 몸체까지 피하는 자리가 없으면 이름표만 피하는 자리, 그래도 없으면 원래 자리에 둔다(숨기지 않음).
    // anchor(이름표 기준점)를 주면, 옮긴 이름표의 지시선이 축척 막대 · 범례 같은 안내 자리를 가로지르는 후보는 먼저 건너뛴다(시각 QA P-09). 그런 자리만 남으면 지시선 검사 없이 다시 본다.
    private Point ReserveEquipmentLabel(Point origin, Size size, LayoutRenderItem? owner = null, Point? anchor = null)
    {
        var wanted = origin;
        // 떠 있는 카드가 덮는 자리에 걸치면 먼저 카드 왼쪽으로 옮긴 뒤 겹침 회피를 시작한다.
        if (!_labelObstacleBounds.IsEmpty && new Rect(origin, size).IntersectsWith(_labelObstacleBounds))
            origin.X = Math.Max(2, _labelObstacleBounds.Left - size.Width - 4);
        foreach (var (avoidBodies, avoidLeader) in ReservePasses)
        {
            if (avoidLeader && anchor is null) continue;
            foreach (var (dx, dy) in EquipmentLabelShifts)
            {
                var rect = new Rect(origin.X + dx, origin.Y + dy, size.Width, size.Height);
                if ((dx != 0 || dy != 0) && (rect.Top < 2 || rect.Bottom > ActualHeight - 2 || rect.Left < 2 || rect.Right > ActualWidth - 2)) continue;
                var padded = rect;
                padded.Inflate(2, 1);
                if (_equipmentLabelRects.Any(placed => placed.IntersectsWith(padded)) || CrossesEquipmentLabelLine(rect)) continue;
                if (avoidBodies && HitsEquipmentBody(rect, owner)) continue;
                if (avoidLeader && (rect.TopLeft - wanted).Length > 5 && LeaderCrossesGuide(anchor!.Value, rect)) continue;
                _equipmentLabelRects.Add(rect);
                return rect.TopLeft;
            }
        }
        _equipmentLabelRects.Add(new Rect(origin, size));
        return origin;
    }

    // ReserveEquipmentLabel 회차: (몸체 피함 · 지시선 검사) → (몸체 피함) → (몸체 겹침 허용 · 지시선 검사) → (몸체 겹침 허용). anchor가 없으면 지시선 검사 회차는 건너뛰어 예전 두 회차와 같다.
    private static readonly (bool AvoidBodies, bool AvoidLeader)[] ReservePasses = [(true, true), (true, false), (false, true), (false, false)];

    // ReserveEquipmentLabel 후보 순서: 제자리 → 위 · 아래 18 px씩 ±54 px → 같은 줄 오른쪽 · 왼쪽 24 px씩 ±240 px → 위 · 아래 ±72 ~ ±216 px(예전 24번의 나머지).
    // 축척 막대 · 축 표시를 피하게 하면서(시각 QA X-05 · S-05) 유닛 이름이 장면 맨 위까지 올라가 긴 지시선이 장면을 가로지르지 않게, 가까운 위 · 아래가 막히면 옆을 먼저 본다.
    private static readonly (double Dx, double Dy)[] EquipmentLabelShifts = CreateEquipmentLabelShifts();

    private static (double Dx, double Dy)[] CreateEquipmentLabelShifts()
    {
        var shifts = new List<(double, double)> { (0, 0) };
        for (var step = 1; step <= 3; step++) shifts.AddRange([(0, -18 * step), (0, 18 * step)]);
        for (var step = 1; step <= 10; step++) shifts.AddRange([(24 * step, 0), (-24 * step, 0)]);
        for (var step = 4; step <= 12; step++) shifts.AddRange([(0, -18 * step), (0, 18 * step)]);
        return shifts.ToArray();
    }

    // 시안 sceneNameOverlay: 이름표가 원래 자리에서 5 px 넘게 옮겨졌으면 기준점에서 이름표까지 가는 선(#7c92a4 · 0.7)을 긋는다. 선 끝은 이름표 범위에서 기준점에 가장 가까운 점이다.
    private static readonly Pen EquipmentLabelLeaderPen = CreateOutlinePen(Color.FromRgb(0x7C, 0x92, 0xA4), 0.7);

    private static void DrawEquipmentLabelLeader(DrawingContext context, Point anchor, Rect placed, Point wanted)
    {
        if ((placed.TopLeft - wanted).Length <= 5) return;
        var end = new Point(Math.Clamp(anchor.X, placed.Left, placed.Right), Math.Clamp(anchor.Y, placed.Top, placed.Bottom));
        if ((end - anchor).Length > 1) context.DrawLine(EquipmentLabelLeaderPen, anchor, end);
    }

    // 실행 중 장면 표시(SceneExecutionMarks, 시안 executionSceneMarks): 실행 중인 유닛마다 지금 스텝 대상 장치(없으면 그 유닛의 놓인 제품) 윗면 위 15 mm에
    // 점선 원(r 16)과 "실행 U-01 · 스텝 03"(따라보기 중이면 " · 따라보기")을 그린다. 글자는 원 위 → 아래 → 오른쪽 → 왼쪽 중 이미 놓은 글자 · 장치 몸체와
    // 겹치지 않는 첫 자리(r386Fix)이고, 다 막히면 글자만 피하는 자리, 그래도 막히면 원 위다. 이름 표시를 끄면 원만 그린다(시안: 장면 글자를 모두 숨김).
    private readonly List<(string UnitId, Point Center, Rect TextBounds, string Text)> _executionMarks = [];
    private (Color Halo, Color Fill, Brush RingFill, Pen RingPen, Brush Text, Pen HaloPen)? _executionMarkPaint;

    /// <summary>마지막 그리기의 실행 표시(유닛 id · 원 중심 · 글자 범위 · 글자). 글자를 숨겼으면 범위는 비고 글자는 빈 문자열이다.</summary>
    internal IReadOnlyList<(string UnitId, Point Center, Rect TextBounds, string Text)> LastRenderedExecutionMarks => _executionMarks;

    private void DrawExecutionMarks(DrawingContext context, SimulationSnapshot? snapshot)
    {
        // 시안 curRun(): 진행 중인 실행이 있을 때만. 1사이클이 끝난 뒤 마지막 스냅샷의 시퀀스가 Running으로 남아 있어도 표시하지 않는다.
        if (snapshot is null || ActiveObservedSequenceRunId is null || _renderedProjection is not { } projection || _renderedGeometry is not { } geometry) return;
        var targets = SceneExecutionMarks.GetTargets(snapshot, SequenceDefinitions);
        if (targets.Count == 0) return;
        var paint = GetExecutionMarkPaint();
        // 몸체 목록은 이번 그리기에서 장비 표현(DrawEquipmentLayout)을 거쳤을 때만 있다. 평면 도식 경로에서는 글자끼리만 피한다.
        var bodies = _equipmentLabelBodies;
        foreach (var target in targets)
        {
            var item = target.TargetId is { } targetId ? geometry.FirstOrDefault(part => part.Item.Id == targetId || part.Item.BehaviorBindingId == targetId) : null;
            item ??= geometry.FirstOrDefault(part => part.Item.UnitId == target.UnitId && part.Item.Kind == LayoutItemKind.Workpiece
                && snapshot.LayoutComponents.FirstOrDefault(component => component.Id == part.Item.Id)?.IsWorkpiecePresent != false);
            if (item is null) continue;
            var g = UseEquipmentPresentation ? GetEquipmentSceneGeometry(item) : GetSceneGeometry(item);
            double x = g.X, y = g.Y, top = g.BaseElevation + g.VerticalHeight;
            // 장비 표현의 축은 움직이는 캐리지(축 원점 + 현재 위치 … + 60, 높이 26~50) 위에 둔다(시안 activeSceneTarget p.x + pos).
            if (UseEquipmentPresentation && item.Item.Kind == LayoutItemKind.LinearStage && item.Item.Component is { } component
                && (InterpolatedAxisPosition(item.Item.BehaviorBindingId, snapshot) ?? EquipmentAxis(item)?.HomePosition) is { } axisPosition)
                (x, y, top) = (component.Transform.X + axisPosition + 30, item.Y, 50);
            var center = projection.ToScreen(x, y, top + SceneExecutionMarks.TargetLiftMm);
            if (center.X < 0 || center.Y < 0 || center.X > ActualWidth || center.Y > ActualHeight) continue;
            context.DrawEllipse(paint.RingFill, paint.RingPen, center, SceneExecutionMarks.RingRadius, SceneExecutionMarks.RingRadius);
            if (!AreNamesVisible)
            {
                _executionMarks.Add((target.UnitId, center, Rect.Empty, string.Empty));
                continue;
            }

            var text = SceneExecutionMarks.Text(SceneExecutionMarks.UnitLabel(EquipmentUnits, SequenceDefinitions, target.UnitId), target.StepNumber, IsFollowing && ObservationUnitId == target.UnitId);
            var formatted = GetText(text, SceneExecutionMarks.FontSize, paint.Text, bold: true);
            var size = new Size(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
            var near = SceneExecutionMarks.TextCandidates(center, size, formatted.Baseline);
            bool Fits(Rect rect, bool avoidBodies)
            {
                if (rect.Left < 0 || rect.Top < 0 || rect.Right > ActualWidth || rect.Bottom > ActualHeight) return false;
                if (_labelOverlayBounds.IntersectsWith(rect) || _labelHeaderBounds.IntersectsWith(rect) || _labelFooterBounds.IntersectsWith(rect)) return false;
                var padded = rect;
                padded.Inflate(2, 2);
                if (_equipmentLabelRects.Any(placed => placed.IntersectsWith(padded))) return false;
                if (LastRenderedSelectedLabelBounds is { } selected && selected.IntersectsWith(padded)) return false;
                return !avoidBodies || !bodies.Any(body => body.Box.IntersectsWith(rect) && SceneLabelPlacement.Intersects(rect, body.Hull));
            }
            var placed = near.Where(rect => Fits(rect, true)).Cast<Rect?>().FirstOrDefault() ?? near.Where(rect => Fits(rect, false)).Cast<Rect?>().FirstOrDefault() ?? near[0];
            _equipmentLabelRects.Add(placed);
            context.DrawGeometry(null, paint.HaloPen, formatted.BuildGeometry(placed.TopLeft));
            context.DrawText(formatted, placed.TopLeft);
            _executionMarks.Add((target.UnitId, center, placed, text));
        }
    }

    // 원 채움 Ovl.n2 · 불투명도 .22, 원 선 #1e6bb7 2.5 px 점선 5 3, 글자 후광 Ovl.n0 3 px(둥근 이음), 글자색은 어두운 후광이면 밝힌다. 테마가 바뀔 때만 다시 만든다.
    private (Color Halo, Color Fill, Brush RingFill, Pen RingPen, Brush Text, Pen HaloPen) GetExecutionMarkPaint()
    {
        var halo = TryFindResource(SceneExecutionMarks.HaloTokenKey) is SolidColorBrush haloBrush ? haloBrush.Color : Colors.White;
        var fill = TryFindResource(SceneExecutionMarks.FillTokenKey) is SolidColorBrush fillBrush ? fillBrush.Color : Color.FromRgb(0xF1, 0xF5, 0xF9);
        if (_executionMarkPaint is { } cached && cached.Halo == halo && cached.Fill == fill) return cached;
        var ringFill = new SolidColorBrush(fill) { Opacity = SceneExecutionMarks.FillOpacity };
        ringFill.Freeze();
        var ringPen = CreateOutlinePen(SceneExecutionMarks.RingColor, SceneExecutionMarks.RingStrokeThickness,
            new DashStyle(SceneExecutionMarks.RingDash.Select(length => length / SceneExecutionMarks.RingStrokeThickness), 0));
        var text = CreateFrozenBrush(SceneExecutionMarks.ResolveTextColor(halo));
        var haloPen = new Pen(CreateFrozenBrush(halo), SceneExecutionMarks.HaloThickness) { LineJoin = PenLineJoin.Round };
        haloPen.Freeze();
        var paint = (halo, fill, (Brush)ringFill, ringPen, text, haloPen);
        _executionMarkPaint = paint;
        return paint;
    }

    // 선택 이름표가 피할 사각형: 이미 놓은 이름표와 선택 장치가 아닌 장치 상자(카메라 · 센서 등). 컨베이어 위에 얹힌 장치를 가리지 않게 한다.
    private IReadOnlyList<Rect> GetObservationLabelObstacles(LayoutRenderItem selected, SceneViewportProjection projection)
    {
        var obstacles = new List<Rect>(_equipmentLabelRects);
        if (!_labelOverlayBounds.IsEmpty) obstacles.Add(_labelOverlayBounds);
        if (!_labelObstacleBounds.IsEmpty) obstacles.Add(_labelObstacleBounds);
        foreach (var other in _renderedGeometry ?? [])
        {
            if (ReferenceEquals(other, selected)) continue;
            if (other.Item.Kind is not (LayoutItemKind.Camera or LayoutItemKind.DigitalSensor or LayoutItemKind.PneumaticCylinder or LayoutItemKind.DigitalIo)) continue;
            obstacles.Add(GetBoxScreenBounds(other, projection));
        }
        // 카메라 기둥 · 팔(머리 제외)도 피한다. 고른 카메라 자신의 팔, 다른 카메라의 기둥이 이름표 글자 사이를 갈랐다(시각 QA X-05).
        if (_renderedGeometry is { } rendered)
            foreach (var camera in rendered.Where(part => part.Item.Kind == LayoutItemKind.Camera))
                foreach (var part in GetInspectionCameraAssembly(camera, rendered).Skip(1))
                {
                    var corners = part.GetFootprintCorners().SelectMany(corner => new[] { projection.ToScreen(corner.X, corner.Y, part.BaseElevation), projection.ToScreen(corner.X, corner.Y, part.BaseElevation + part.VerticalHeight) }).ToArray();
                    if (corners.Length > 0) obstacles.Add(Bounds(corners));
                }
        return obstacles;
    }

    private void DrawStatusBadge(
        DrawingContext context,
        string text,
        double x,
        double y,
        double fontSize,
        Brush brush)
    {
        var formatted = GetText(text, fontSize, brush);
        var badge = new Rect(x, y, formatted.Width + 8, formatted.Height + 2);
        context.DrawRoundedRectangle(_resources!.StatusBadgeFill, null, badge, 3, 3);
        context.DrawText(formatted, new Point(x + 4, y + 1));
    }

    private void DrawStatusBadgeAtRight(
        DrawingContext context,
        string text,
        double right,
        double y,
        double fontSize,
        Brush brush)
    {
        var formatted = GetText(text, fontSize, brush);
        DrawStatusBadge(context, text, right - formatted.Width - 8, y, fontSize, brush);
    }

    private void DrawAxis(
        DrawingContext context,
        LayoutItem item,
        SimulationSnapshot? snapshot,
        double railLeft,
        double railRight,
        double railY,
        double worldMinimum,
        double worldMaximum)
    {
        var state = snapshot?.Axes.FirstOrDefault(axis => axis.Id == item.Id);
        var position = state?.Position ?? (item.Model as VirtualAxisDefinition)?.HomePosition ?? item.Position.X;
        var x = WorldToScreen(position, railLeft, railRight, worldMinimum, worldMaximum);
        var stage = new Rect(x - 44, railY - 24, 88, 48);
        context.DrawRoundedRectangle(
            _resources!.AxisFill,
            item.IsSelected ? _resources.SelectionPen : _resources.AxisPen,
            stage,
            5,
            5);
        context.DrawEllipse(_resources.AccentBrush, null, new Point(x, railY), 5, 5);

        DrawText(context, item.Name, stage.Left + 8, stage.Top + 7, 11.5, _resources.TextPrimary);
        var status = state is null
            ? $"{position:F3} mm"
            : $"{state.Position:F3} mm  ·  {state.State.ToString().ToUpperInvariant()}";
        DrawText(context, status, stage.Left + 8, stage.Top + 26, 10, _resources.TextSecondary);

        if (!IsDesignMode &&
            string.Equals(item.Id, "x", StringComparison.Ordinal) &&
            snapshot?.Signals.FirstOrDefault(signal =>
                string.Equals(signal.Id, GripperSignalId, StringComparison.Ordinal)) is { } gripper)
        {
            LastRenderedGripperValue = gripper.Value;
            LastRenderedGripperText = gripper.Value
                ? OpenVisionLanguageService.T("Scene.GripperClosed")
                : OpenVisionLanguageService.T("Scene.GripperOpen");
            DrawStatusBadge(
                context,
                LastRenderedGripperText,
                stage.Left,
                stage.Bottom + 4,
                9,
                gripper.Value ? _resources.SensorOnBrush : _resources.TextSecondary);
        }
    }

    private void DrawDevice(
        DrawingContext context,
        LayoutItem item,
        double railLeft,
        double railRight,
        double railY,
        double worldMinimum,
        double worldMaximum)
    {
        var x = WorldToScreen(item.Position.X, railLeft, railRight, worldMinimum, worldMaximum);
        var isCamera = item.Model is DeviceDefinition { Kind: DeviceKind.Camera };
        var y = Math.Max(68, railY - (isCamera ? 170 : 105));
        if (isCamera)
        {
            var fieldOfView = new StreamGeometry();
            using (var geometry = fieldOfView.Open())
            {
                geometry.BeginFigure(new Point(x - 18, y + 32), true, true);
                geometry.LineTo(new Point(x - 74, railY - 26), true, false);
                geometry.LineTo(new Point(x + 74, railY - 26), true, false);
                geometry.LineTo(new Point(x + 18, y + 32), true, false);
            }
            fieldOfView.Freeze();
            context.DrawGeometry(_resources!.VisionFieldFill, _resources.VisionDashPen, fieldOfView);
        }

        var body = new Rect(x - 46, y, 92, 42);
        context.DrawRoundedRectangle(_resources!.DeviceFill, _resources.VisionPen, body, 5, 5);
        DrawText(context, item.Name, body.Left + 8, body.Top + 7, 11.5, _resources.TextPrimary);
        DrawText(context, isCamera ? "VIRTUAL CAMERA" : "VIRTUAL DEVICE", body.Left + 8, body.Top + 25, 9.5, _resources.VisionBrush);
    }

    private void DrawPickPlaceWorkpieces(
        DrawingContext context,
        SimulationSnapshot snapshot,
        double left,
        double right,
        double top,
        double bottom,
        double worldMinimum,
        double worldMaximum)
    {
        foreach (var workpiece in snapshot.Workpieces)
        {
            var center = new Point(
                WorldToScreen(workpiece.X, left, right, worldMinimum, worldMaximum),
                WorldToScreen(workpiece.Y, bottom, top, worldMinimum, worldMaximum));
            var bounds = new Rect(center.X - 22, center.Y - 22, 44, 44);
            var pen = workpiece.State switch
            {
                PickPlaceWorkpieceState.Attached => _resources!.SensorOnPen,
                PickPlaceWorkpieceState.Placed => _resources!.AxisPen,
                _ => _resources!.StructurePen
            };
            var brush = workpiece.State == PickPlaceWorkpieceState.Attached
                ? _resources!.SensorOnBrush
                : workpiece.State == PickPlaceWorkpieceState.Placed
                    ? _resources!.AccentBrush
                    : _resources!.TextSecondary;
            var stateText = OpenVisionLanguageService.T(workpiece.State switch
            {
                PickPlaceWorkpieceState.Attached => "Scene.WorkpieceAttached",
                PickPlaceWorkpieceState.Placed => "Scene.WorkpiecePlaced",
                _ => "Scene.WorkpieceAvailable"
            });

            context.DrawRoundedRectangle(_resources!.DeviceFill, pen, bounds, 7, 7);
            DrawEquipmentImage(context, LayoutItemKind.Workpiece, bounds, 0.96);

            LastRenderedWorkpiece = workpiece;
            LastRenderedWorkpieceText = stateText;
            var label = $"{workpiece.Id.ToUpperInvariant()} · {stateText}";
            var formatted = GetText(label, 9, brush);
            var labelX = Math.Clamp(
                center.X - ((formatted.Width + 8) / 2),
                4,
                Math.Max(4, ActualWidth - formatted.Width - 12));
            DrawStatusBadge(context, label, labelX, bounds.Bottom + 4, 9, brush);
        }
    }

    private void DrawRailTicks(
        DrawingContext context,
        double railLeft,
        double railRight,
        double railY,
        double worldMinimum,
        double worldMaximum)
    {
        const int divisions = 6;
        for (var i = 0; i <= divisions; i++)
        {
            var ratio = (double)i / divisions;
            var x = railLeft + ((railRight - railLeft) * ratio);
            context.DrawLine(_resources!.MajorGridPen, new Point(x, railY + 28), new Point(x, railY + 36));
            var value = worldMinimum + ((worldMaximum - worldMinimum) * ratio);
            DrawText(context, value.ToString("F0", CultureInfo.InvariantCulture), x - 8, railY + 40, 9.5, _resources!.TextSecondary);
        }
    }

    private static (double Minimum, double Maximum) ResolveWorldRange(
        IEnumerable<LayoutItem> axes,
        IEnumerable<LayoutItem> devices)
    {
        var axisDefinitions = axes.Select(item => item.Model).OfType<VirtualAxisDefinition>().ToArray();
        var minimum = axisDefinitions.Select(axis => axis.SoftLimitMin ?? 0).DefaultIfEmpty(0).Min();
        var maximum = axisDefinitions.Select(axis => axis.SoftLimitMax ?? 300).DefaultIfEmpty(300).Max();
        foreach (var device in devices)
        {
            minimum = Math.Min(minimum, device.Position.X);
            maximum = Math.Max(maximum, device.Position.X);
        }

        return maximum - minimum < 1 ? (minimum, minimum + 300) : (minimum, maximum);
    }

    private static IReadOnlyDictionary<LayoutItem, double> CreateLegacyAxisRailYs(
        IReadOnlyList<LayoutItem> axes,
        double bottomRailY)
    {
        if (axes.Count == 0)
        {
            return new Dictionary<LayoutItem, double>();
        }

        LayoutItem[] ordered = axes
            .OrderBy(item => item.Position.Y)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length == 1)
        {
            return new Dictionary<LayoutItem, double> { [ordered[0]] = bottomRailY };
        }

        var spacing = Math.Min(96d, Math.Max(0d, bottomRailY - 110d) / (ordered.Length - 1));
        var topRailY = bottomRailY - (spacing * (ordered.Length - 1));
        return ordered
            .Select((item, index) => (item, RailY: topRailY + (spacing * index)))
            .ToDictionary(pair => pair.item, pair => pair.RailY);
    }

    private static double WorldToScreen(
        double value,
        double screenMinimum,
        double screenMaximum,
        double worldMinimum,
        double worldMaximum)
    {
        var ratio = Math.Clamp((value - worldMinimum) / (worldMaximum - worldMinimum), 0, 1);
        return screenMinimum + ((screenMaximum - screenMinimum) * ratio);
    }

    private enum PointerGesture
    {
        None,
        PendingMove,
        Moving,
        PendingMarquee,
        Marquee,
        Panning,
        PendingOrbit,
        Orbiting,
        Transforming
    }

    internal sealed record LayoutRenderItem(
        LayoutItem Item,
        double X,
        double Y,
        double Width,
        double Height,
        double RotationDegrees,
        double BaseElevation,
        double VerticalHeight,
        bool IsVerticalEnvelopeEstimated,
        bool? IsDetected,
        PneumaticCylinderState? CylinderState,
        double? MotionProgress,
        bool? ConveyorRunning,
        ConveyorDirection? ConveyorDirection,
        string? WorkpieceType,
        WorkpieceInspectionState? InspectionState,
        WaferHandlerOwnershipState? TransferOwnershipState,
        bool IsJigReference = false);

    private void DrawCenteredText(DrawingContext context, string text, double fontSize, Brush brush)
    {
        var formatted = GetText(text, fontSize, brush);
        context.DrawText(formatted, new Point((ActualWidth - formatted.Width) / 2, (ActualHeight - formatted.Height) / 2));
    }

    private void DrawText(DrawingContext context, string text, double x, double y, double fontSize, Brush brush)
    {
        context.DrawText(GetText(text, fontSize, brush), new Point(x, y));
    }

    // 시안 장면 글자는 상자 없이 밝은 후광만 둔다. DrawingContext에는 글자 외곽선 효과가 없어 같은 글을 후광색으로 8방향 1 px씩 밀어 먼저 그린다.
    private static readonly (double X, double Y)[] HaloOffsets = [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)];

    private void DrawHaloText(DrawingContext context, string text, double fontSize, Brush brush, Point origin, bool semiBold = false)
    {
        var halo = GetText(text, fontSize, _resources!.SceneHaloBrush, null, semiBold);
        foreach (var (dx, dy) in HaloOffsets) context.DrawText(halo, new Point(origin.X + dx, origin.Y + dy));
        context.DrawText(GetText(text, fontSize, brush, null, semiBold), origin);
    }

    private FormattedText GetText(string text, double fontSize, Brush brush, double? maxWidth = null, bool semiBold = false, bool bold = false)
    {
        var cacheKey = $"{fontSize:F1}|{brush.GetHashCode()}|{maxWidth}|{semiBold}|{bold}|{text}";
        if (_textCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(TryFindResource("Ovl.Font.Base") as FontFamily ?? new FontFamily("Malgun Gothic"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            fontSize,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        LastFormattedTextPixelsPerDip = formatted.PixelsPerDip;
        if (maxWidth is { } width) formatted.MaxTextWidth = width;
        if (semiBold) formatted.SetFontWeight(FontWeights.SemiBold);
        if (bold) formatted.SetFontWeight(FontWeights.Bold);
        _textCache[cacheKey] = formatted;
        return formatted;
    }

    private sealed class SceneRenderResources
    {
        private readonly Dictionary<Brush, Brush> _sideFills = new();

        internal Brush SideFill(Brush fill)
        {
            if (fill is not SolidColorBrush solid) return fill;
            if (_sideFills.TryGetValue(fill, out var cached)) return cached;
            var color = solid.Color;
            var shaded = new SolidColorBrush(Color.FromArgb(color.A, (byte)(color.R * .76), (byte)(color.G * .76), (byte)(color.B * .76)));
            shaded.Freeze();
            _sideFills.Add(fill, shaded);
            return shaded;
        }

        private SceneRenderResources(FrameworkElement owner)
        {
            TextPrimary = ResolveBrush(owner, "Text.Primary", "#F3F6F9");
            TextSecondary = ResolveBrush(owner, "Text.Secondary", "#AAB5C0");
            AccentBrush = ResolveBrush(owner, "Accent.Primary", "#3A8DFF");
            VisionBrush = ResolveBrush(owner, "State.Vision", "#3BC9DB");
            SensorOnBrush = ResolveBrush(owner, "State.Running", "#2CCB78");
            FaultBrush = ResolveBrush(owner, "State.Fault", "#FF5D5D");
            AxisFill = ResolveBrush(owner, "Accent.Soft", "#17375A");
            DeviceFill = ResolveBrush(owner, "Surface.Raised", "#202833");
            SchematicFrameFill = ResolveBrush(owner, "Scene.Component.Frame", "#314F5E");
            AxisComponentFill = ResolveBrush(owner, "Scene.Component.Axis", "#6DC5D6");
            CylinderComponentFill = ResolveBrush(owner, "Scene.Component.Cylinder", "#70D9C5");
            SensorComponentFill = ResolveBrush(owner, "Scene.Component.Sensor", "#F0C76F");
            ProductPendingBrush = ResolveBrush(owner, "Ovl.x-product-pending", "#82808E");
            ProductPendingFill = ProductPendingBrush.Clone();
            ProductPendingFill.Opacity = 0.24;
            ProductPendingFill.Freeze();
            ProductPendingPen = CreatePen(ProductPendingBrush, 1.8);
            DigitalIoComponentFill = ResolveBrush(owner, "Scene.Component.DigitalIo", "#E4AA9D");
            CameraComponentFill = ResolveBrush(owner, "Scene.Component.Camera", "#92A4ED");
            ConveyorComponentFill = ResolveBrush(owner, "Scene.Component.Conveyor", "#88A7B6");
            FrameSupportFill = ResolveBrush(owner, "Scene.Component.FrameSupport", "#537687");
            AxisBaseFill = ResolveBrush(owner, "Scene.Component.AxisBase", "#476978");
            CylinderRodFill = ResolveBrush(owner, "Scene.Component.CylinderRod", "#BACBD3");
            CylinderJawFill = ResolveBrush(owner, "Scene.Component.CylinderJaw", "#EAC77D");
            CameraPostFill = ResolveBrush(owner, "Scene.Component.CameraPost", "#688A9B");
            CameraPlateFill = ResolveBrush(owner, "Scene.Component.CameraPlate", "#9CB7C4");
            ConveyorBaseFill = ResolveBrush(owner, "Scene.Component.ConveyorBase", "#375362");
            ConveyorRollerFill = ResolveBrush(owner, "Scene.Component.ConveyorRoller", "#9EB1B9");
            SelectedComponentFill = ResolveBrush(owner, "Scene.Component.Selected", "#B9FFF0");
            // 시안 장면 글자·안내선(A2 S1~S7). 토큰 이름과 기본색은 GL 뷰포트와 SceneGuideMetrics를 같이 쓴다.
            SolidColorBrush ResolveToken(SceneGuideMetrics.BrushToken token) => ResolveBrush(owner, token.Key, token.Fallback.ToString());
            SceneHaloBrush = ResolveToken(SceneGuideMetrics.Halo);
            SceneSelectedTextBrush = ResolveToken(SceneGuideMetrics.SelectedText);
            SceneUnitLabelBrush = ResolveToken(SceneGuideMetrics.UnitLabel);
            SceneFeedBrush = ResolveToken(SceneGuideMetrics.FeedLabel);
            SceneOkBrush = ResolveToken(SceneGuideMetrics.OkLabel);
            SceneNgBrush = ResolveToken(SceneGuideMetrics.NgLabel);
            ScenePushBrush = ResolveToken(SceneGuideMetrics.PushLabel);
            SceneTextBrush = ResolveToken(SceneGuideMetrics.ScaleText);
            SceneAxisBrushes = SceneGuideMetrics.Axis.Select(ResolveToken).ToArray();
            SceneAxisPens = SceneAxisBrushes.Select(brush => CreatePen(brush, SceneGuideMetrics.AxisThickness)).ToArray();
            SceneSelectionPen = CreatePen(ResolveToken(SceneGuideMetrics.Selection), 1);
            var grid = ResolveBrush(owner, "Scene.Grid", "#27313D");
            var obliqueGrid = ResolveBrush(owner, "Scene.ObliqueGrid", "#25414E");
            var gridMajor = ResolveBrush(owner, "Scene.GridMajor", "#344252");
            var border = ResolveBrush(owner, "Border.Default", "#354251");

            VisionFieldFill = VisionBrush.Clone();
            VisionFieldFill.Opacity = 0.10;
            VisionFieldFill.Freeze();

            FrameFill = DeviceFill.Clone();
            FrameFill.Opacity = 0.28;
            FrameFill.Freeze();

            SensorOnFill = SensorOnBrush.Clone();
            SensorOnFill.Opacity = 0.24;
            SensorOnFill.Freeze();

            SensorOnFieldFill = SensorOnBrush.Clone();
            SensorOnFieldFill.Opacity = 0.12;
            SensorOnFieldFill.Freeze();

            FaultFill = FaultBrush.Clone();
            FaultFill.Opacity = 0.18;
            FaultFill.Freeze();

            StatusBadgeFill = DeviceFill.Clone();
            StatusBadgeFill.Opacity = 0.90;
            StatusBadgeFill.Freeze();

            MarqueeFill = AccentBrush.Clone();
            MarqueeFill.Opacity = 0.12;
            MarqueeFill.Freeze();

            EquipmentImages = new Dictionary<LayoutItemKind, ImageSource>
            {
                [LayoutItemKind.MachineFrame] = LoadEquipmentImage(
                    "machine-frame.png",
                    new Int32Rect(102, 175, 1332, 720)),
                [LayoutItemKind.LinearStage] = LoadEquipmentImage(
                    "linear-stage.png",
                    new Int32Rect(79, 255, 1611, 347)),
                [LayoutItemKind.DigitalSensor] = LoadEquipmentImage(
                    "digital-sensor.png",
                    new Int32Rect(347, 146, 312, 1281)),
                [LayoutItemKind.PneumaticCylinder] = LoadEquipmentImage(
                    "pneumatic-cylinder.png",
                    new Int32Rect(26, 363, 1492, 303)),
                [LayoutItemKind.Conveyor] = LoadEquipmentImage(
                    "conveyor.png",
                    new Int32Rect(72, 238, 1630, 445)),
                [LayoutItemKind.Workpiece] = LoadEquipmentImage(
                    "workpiece.png",
                    new Int32Rect(266, 218, 722, 803))
            };

            GridPen = CreatePen(grid, 0.5);
            ObliqueGridPen = CreatePen(obliqueGrid, 0.7);
            MajorGridPen = CreatePen(gridMajor, 0.8);
            RailPen = CreatePen(border, 6);
            StructurePen = CreatePen(border, 2);
            SchematicOutlinePen = CreatePen(ResolveBrush(owner, "Scene.Component.Outline", "#06141C"), 1);
            SchematicDetailPen = CreatePen(TextSecondary, 1.1);
            AxisPen = CreatePen(AccentBrush, 1.5);
            VisionPen = CreatePen(VisionBrush, 1.4);
            FramePen = CreatePen(border, 1.2, new DashStyle(new[] { 7d, 4d }, 0));
            SensorOnPen = CreatePen(SensorOnBrush, 1.8);
            FaultPen = CreatePen(FaultBrush, 1.8);
            SelectionPen = CreatePen(AccentBrush, 2.5);
            MarqueePen = CreatePen(AccentBrush, 1, new DashStyle(new[] { 4d, 3d }, 0));
            VisionDashPen = CreatePen(VisionBrush, 1, new DashStyle(new[] { 5d, 4d }, 0));
            SensorOnDashPen = CreatePen(SensorOnBrush, 1, new DashStyle(new[] { 5d, 4d }, 0));
        }

        public SolidColorBrush TextPrimary { get; }
        public SolidColorBrush TextSecondary { get; }
        public SolidColorBrush AccentBrush { get; }
        public SolidColorBrush VisionBrush { get; }
        public SolidColorBrush SensorOnBrush { get; }
        public SolidColorBrush FaultBrush { get; }
        public SolidColorBrush AxisFill { get; }
        public SolidColorBrush DeviceFill { get; }
        public SolidColorBrush SchematicFrameFill { get; }
        public SolidColorBrush AxisComponentFill { get; }
        public SolidColorBrush CylinderComponentFill { get; }
        public SolidColorBrush SensorComponentFill { get; }
        // 판정 전 제품: 범례 견본 · 3D 제품 상자와 같은 키(Ovl.x-product-pending). 채움은 OK · NG 채움과 같은 옅은 칠, 윤곽은 같은 굵기다.
        public SolidColorBrush ProductPendingBrush { get; }
        public SolidColorBrush ProductPendingFill { get; }
        public Pen ProductPendingPen { get; }
        public SolidColorBrush DigitalIoComponentFill { get; }
        public SolidColorBrush CameraComponentFill { get; }
        public SolidColorBrush ConveyorComponentFill { get; }
        public SolidColorBrush FrameSupportFill { get; }
        public SolidColorBrush AxisBaseFill { get; }
        public SolidColorBrush CylinderRodFill { get; }
        public SolidColorBrush CylinderJawFill { get; }
        public SolidColorBrush CameraPostFill { get; }
        public SolidColorBrush CameraPlateFill { get; }
        public SolidColorBrush ConveyorBaseFill { get; }
        public SolidColorBrush ConveyorRollerFill { get; }
        public SolidColorBrush SelectedComponentFill { get; }
        public SolidColorBrush SceneHaloBrush { get; }
        public SolidColorBrush SceneSelectedTextBrush { get; }
        public SolidColorBrush SceneUnitLabelBrush { get; }
        public SolidColorBrush SceneFeedBrush { get; }
        public SolidColorBrush SceneOkBrush { get; }
        public SolidColorBrush SceneNgBrush { get; }
        public SolidColorBrush ScenePushBrush { get; }
        public SolidColorBrush SceneTextBrush { get; }
        public SolidColorBrush[] SceneAxisBrushes { get; }
        public Pen[] SceneAxisPens { get; }
        public Pen SceneSelectionPen { get; }
        public SolidColorBrush VisionFieldFill { get; }
        public SolidColorBrush FrameFill { get; }
        public SolidColorBrush SensorOnFill { get; }
        public SolidColorBrush SensorOnFieldFill { get; }
        public SolidColorBrush FaultFill { get; }
        public SolidColorBrush StatusBadgeFill { get; }
        public SolidColorBrush MarqueeFill { get; }
        public IReadOnlyDictionary<LayoutItemKind, ImageSource> EquipmentImages { get; }
        public Pen GridPen { get; }
        public Pen ObliqueGridPen { get; }
        public Pen MajorGridPen { get; }
        public Pen RailPen { get; }
        public Pen StructurePen { get; }
        public Pen SchematicOutlinePen { get; }
        public Pen SchematicDetailPen { get; }
        public Pen AxisPen { get; }
        public Pen VisionPen { get; }
        public Pen FramePen { get; }
        public Pen SensorOnPen { get; }
        public Pen FaultPen { get; }
        public Pen SelectionPen { get; }
        public Pen MarqueePen { get; }
        public Pen VisionDashPen { get; }
        public Pen SensorOnDashPen { get; }

        public static SceneRenderResources Create(FrameworkElement owner) => new(owner);

        private static SolidColorBrush ResolveBrush(FrameworkElement owner, string key, string fallback)
        {
            var source = owner.TryFindResource(key) as SolidColorBrush;
            var brush = source?.Clone() ?? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
            brush.Freeze();
            return brush;
        }

        private static ImageSource LoadEquipmentImage(string fileName, Int32Rect crop)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(
                $"pack://application:,,,/OpenVisionLab.MachineStudio;component/Assets/Equipment/{fileName}",
                UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            var cropped = new CroppedBitmap(bitmap, crop);
            cropped.Freeze();
            return cropped;
        }

        private static Pen CreatePen(Brush brush, double thickness, DashStyle? dashStyle = null)
        {
            var pen = new Pen(brush, thickness) { DashStyle = dashStyle ?? DashStyles.Solid };
            pen.Freeze();
            return pen;
        }
    }
}
