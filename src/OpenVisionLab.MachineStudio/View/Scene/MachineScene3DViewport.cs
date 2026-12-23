using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.Logging;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;
using SharpGL;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>3D 뷰 I/O 태그 칩 하나. Text는 "{신호ID}: ON|OFF"(강제 중이면 뒤에 " · FORCED")다.</summary>
public readonly record struct Scene3DIoTagChip(string Text, bool IsForced);

/// <summary>
/// 역할: 같은 장비 장면을 OpenGL 3D로 돌려 보고 부품을 고르는 컨트롤(편집 없음). 도형·굵은 선·반투명 면, 선택 윤곽, 부품 이름표·상태 글자를 그린다.
/// 흐름: 부품·스냅샷·축/장치 정의·선택 변경 → Scene3DModelBuilder로 모델 재작성 → 그릴 일이 합쳐져 한 번 RenderFrame(SharpGL 문맥·FBO에 그리고 읽어 와 재사용 WriteableBitmap에 복사. 앞 프레임 복사가 안 끝났으면 입력을 먼저 처리하며 기다림) → 같은 원근으로 이름표 자리를 다시 계산(Canvas 겹침 층). 왼쪽 클릭은 CPU 광선 대 상자로 부품을 골라 SelectedItem(2D와 같은 값)에 쓴다. GL 오류는 로그 후 안내와 되돌리기 단추로 바꾼다.
/// 맞춤은 보이는 머리말·도구줄 아래와 바닥 영역 위(8 px 여유)를 화면 픽셀 사각형으로 잡아 그 안에 들어오게 하고, 따라보기(IsFollowing)가 켜져 있으면 스냅샷마다 대상점만 2D와 같은 규칙의 대상 부품 쪽으로 옮긴다. 바닥판 이름표는 판 앞 왼쪽에 둔다. 고를 수 없는 유닛 제품(__unit-piece-*)도 이름표를 달고, 제품 이름표(검사 상태 글자)는 선택 부품 바로 뒤 순위로 놓는다. 모델의 글자 표지(인덱스 테이블 칸 번호 · 로봇 티칭 점 이름)는 맨 뒤 순위로 놓아 겹치면 숨긴다. 순위 1 긴 부품은 가운데 기준점이 막히면 긴 축 양 끝 기준점에서 다시 시도한다.
/// 키보드: 마우스를 누르면 포커스를 받고(가장자리에 Accent.Primary 1.5 px 테두리), 2D와 같은 키(Alt+방향 회전, Ctrl+방향 이동, F 맞춤, Home 기본 시점)로 시점을 조작한다.
/// 상태: 궤도 시점(yaw·pitch·거리·대상점)과 현재 모델·팔레트, 화면에 보이는 WriteableBitmap, 부품 id별로 재사용하는 이름표 요소, 직전 클릭 위치를 소유한다. 선택·축·장치 정의는 바인딩 값을 읽기만 하고 선택은 SetCurrentValue로 쓴다. OpenGL core 문맥은 처음 보일 때 만들고, Unloaded 뒤 60초 동안 다시 붙지 않거나 담고 있던 창이 닫히면 provider까지 해제한다(작업 탭 전환마다 다시 만들지 않기 위함, 2026-12-05). 다시 보일 때 입력이 그대로면 모델을 다시 만들지 않는다. 연속 렌더 루프는 없다.
/// 연관 클래스:
/// - Scene3DModelBuilder / Scene3DModel: 그릴 도형 목록의 생성·보관과 광선 고르기·부품 범위 계산.
/// - Scene3DGlSupport: SharpGL.WPF 수명 우회.
/// - SceneSnapshotStore: 게시 이벤트(UI 스레드가 아닐 수 있음)를 구독해 최신 스냅샷만 읽는다.
/// - SceneDocumentView: 선택·이름 표시 바인딩과 이름표가 피할 요소(머리말·바닥 영역·정체 카드·도구줄)를 넘긴다.
/// </summary>
public sealed class MachineScene3DViewport : Grid, IMachineSceneEditingSurface, IMachineSceneView
{
    // I/O 태그 칩 묶음 상태. 묶음은 항목 id별로 재사용한다.
    private sealed class IoTagGroup
    {
        public StackPanel Panel = null!;
        public string Signature = string.Empty;
        public bool Used;
    }

    private readonly Dictionary<string, IoTagGroup> _ioTagGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Rect> _ioTagGroupRects = new(StringComparer.Ordinal);

    internal const double DefaultYawDegrees = 0.48 * 180 / Math.PI; // spec5:650 기본 보기 yaw 0.48 rad
    internal const double DefaultPitchDegrees = 0.48 * 180 / Math.PI; // spec5:650 기본 보기 고도 0.48 rad
    private const double FieldOfViewDegrees = 35;
    // 기존 장면 배경(밝은 청회색)과 맞춘다. 장면 위 설명 글자가 어두운 글자색이기 때문이다.
    private static readonly float[] ClearColor = [0.941f, 0.953f, 0.969f];
    private static readonly float[] FaceVertices =
    [
        -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1, 1,
        -1, -1, -1, -1, 1, -1, 1, 1, -1, 1, -1, -1,
        1, -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1,
        -1, -1, -1, -1, -1, 1, -1, 1, 1, -1, 1, -1,
        -1, 1, -1, -1, 1, 1, 1, 1, 1, 1, 1, -1,
        -1, -1, -1, 1, -1, -1, 1, -1, 1, -1, -1, 1,
    ];
    private const int CylinderSegments = 24;

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable<LayoutItem>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public static readonly DependencyProperty PlacementRevisionProperty = DependencyProperty.Register(
        nameof(PlacementRevision), typeof(int), typeof(MachineScene3DViewport), new PropertyMetadata(0, OnSceneInputChanged));

    public static readonly DependencyProperty EquipmentTransferSourcesProperty = DependencyProperty.Register(
        nameof(EquipmentTransferSources), typeof(IEnumerable<LayoutItem>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public static readonly DependencyProperty ReferenceUnitFramesProperty = DependencyProperty.Register(
        nameof(ReferenceUnitFrames), typeof(IEnumerable<LayoutItem>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public static readonly DependencyProperty SnapshotSourceProperty = DependencyProperty.Register(
        nameof(SnapshotSource), typeof(SceneSnapshotStore), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSnapshotSourceChanged));

    /// <summary>장비 모양의 치수·축 원점 규칙에 쓰는 축·장치 정의(2D 장면과 같은 바인딩).</summary>
    public static readonly DependencyProperty EquipmentAxesProperty = DependencyProperty.Register(
        nameof(EquipmentAxes), typeof(IEnumerable<VirtualAxisDefinition>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public static readonly DependencyProperty EquipmentDevicesProperty = DependencyProperty.Register(
        nameof(EquipmentDevices), typeof(IEnumerable<DeviceDefinition>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public static readonly DependencyProperty EquipmentUnitsProperty = DependencyProperty.Register(
        nameof(EquipmentUnits), typeof(IEnumerable<MachineUnitDefinition>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    /// <summary>GL 실패 안내의 "되돌아가기" 단추가 실행할 명령(기존 사선 뷰로 전환).</summary>
    public static readonly DependencyProperty FallbackCommandProperty = DependencyProperty.Register(
        nameof(FallbackCommand), typeof(ICommand), typeof(MachineScene3DViewport), new PropertyMetadata(null));

    /// <summary>로봇 팔 경로 ↔ 카메라 기둥 겹침 경고의 "카메라를 옮기기" 단추를 보일지. 카메라 이동이 가능한 화면만 true로 켠다.</summary>
    public static readonly DependencyProperty CanOfferArmFixProperty = DependencyProperty.Register(
        nameof(CanOfferArmFix), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, (viewport, _) => ((MachineScene3DViewport)viewport).UpdateArmOverlays()));

    /// <summary>"카메라를 옮기기" 단추가 실행할 명령. 인자는 Scene3DArmFixRequest다.</summary>
    public static readonly DependencyProperty ArmFixRequestedCommandProperty = DependencyProperty.Register(
        nameof(ArmFixRequestedCommand), typeof(ICommand), typeof(MachineScene3DViewport), new PropertyMetadata(null));

    /// <summary>고른 부품(2D 뷰와 같은 값에 바인딩). 고르면 SetCurrentValue로 쓴다.</summary>
    public static readonly DependencyProperty ArchivedProductPathProperty = DependencyProperty.Register(
        nameof(ArchivedProductPath), typeof(ArchivedProductPath), typeof(MachineScene3DViewport),
        new PropertyMetadata(null, (owner, _) => ((MachineScene3DViewport)owner)._pickLayer.InvalidateVisual()));

    public ArchivedProductPath? ArchivedProductPath
    {
        get => (ArchivedProductPath?)GetValue(ArchivedProductPathProperty);
        set => SetValue(ArchivedProductPathProperty, value);
    }

    public static readonly DependencyProperty EditGuidesProperty = DependencyProperty.Register(
        nameof(EditGuides), typeof(LayoutSceneGuides), typeof(MachineScene3DViewport),
        new PropertyMetadata(null, (owner, _) => ((MachineScene3DViewport)owner)._pickLayer.InvalidateVisual()));

    public LayoutSceneGuides? EditGuides
    {
        get => (LayoutSceneGuides?)GetValue(EditGuidesProperty);
        set => SetValue(EditGuidesProperty, value);
    }

    public static readonly DependencyProperty TeachingMoveProperty = DependencyProperty.Register(
        nameof(TeachingMove), typeof(StudioTeachingMovePreview), typeof(MachineScene3DViewport),
        new PropertyMetadata(null, (owner, _) => ((MachineScene3DViewport)owner)._pickLayer.InvalidateVisual()));

    public StudioTeachingMovePreview? TeachingMove
    {
        get => (StudioTeachingMovePreview?)GetValue(TeachingMoveProperty);
        set => SetValue(TeachingMoveProperty, value);
    }

    public static readonly DependencyProperty TeachingTargetProperty = DependencyProperty.Register(
        nameof(TeachingTarget), typeof(IStudioAxisTargetPreview), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnTeachingTargetChanged));
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(
        nameof(SelectedItem), typeof(LayoutItem), typeof(MachineScene3DViewport), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSceneInputChanged));

    /// <summary>편집(끌어 옮기기) 모드. 2D 뷰와 같은 이름·기본값. 값이 바뀌면 진행 중인 끌기는 취소한다.</summary>
    public static readonly DependencyProperty IsDesignModeProperty = DependencyProperty.Register(
        nameof(IsDesignMode), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(true, OnMoveGateChanged));

    /// <summary>false면 부품 위 눌림은 끌기 없이 선택만 한다(끌면 시점 회전). 값이 바뀌면 진행 중인 끌기는 취소한다.</summary>
    public static readonly DependencyProperty IsPlacementMoveEnabledProperty = DependencyProperty.Register(
        nameof(IsPlacementMoveEnabled), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(true, OnMoveGateChanged));

    /// <summary>시안 08(시뮬레이션 작업공간) 선택 표시: 노란 GL 상자 윤곽을 그리지 않고 1 px 파랑(#197BCB) 사각만 둔다. 편집 뷰(spec 655, #f5b301 윤곽)는 false.</summary>
    public static readonly DependencyProperty UsesSimulationSelectionStyleProperty = DependencyProperty.Register(
        nameof(UsesSimulationSelectionStyle), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnSelectionStyleChanged));

    public bool UsesSimulationSelectionStyle
    {
        get => (bool)GetValue(UsesSimulationSelectionStyleProperty);
        set => SetValue(UsesSimulationSelectionStyleProperty, value);
    }

    /// <summary>
    /// 검증 조건(읽기 전용 관찰) 칸의 표시(2D MachineSceneViewport.UseObservationPresentation과 같은 뜻). 노랑 GL 상자 윤곽 대신 시뮬레이션과 같은 파랑 사각만 둔다.
    /// 마우스 조작(회전 · 이동 · 확대 · 고르기)은 장비 배치와 같고, 시뮬레이션 보기(<see cref="UsesSimulationSelectionStyle"/>)의 조작으로 바꾸지 않는다.
    /// </summary>
    public static readonly DependencyProperty UseObservationPresentationProperty = DependencyProperty.Register(
        nameof(UseObservationPresentation), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnSelectionStyleChanged));

    public bool UseObservationPresentation
    {
        get => (bool)GetValue(UseObservationPresentationProperty);
        set => SetValue(UseObservationPresentationProperty, value);
    }

    // 파랑 1 px 선택 사각(시안 08)을 쓰는 표시: 시뮬레이션 보기와 검증 조건 관찰 칸.
    private bool UsesBlueSelection => UsesSimulationSelectionStyle || UseObservationPresentation;

    /// <summary>이름표가 피할 떠 있는 카드(검증 조건의 실패 원인 카드). 2D 뷰포트의 같은 이름 속성과 같다.</summary>
    public static readonly DependencyProperty LabelObstacleElementProperty = DependencyProperty.Register(
        nameof(LabelObstacleElement), typeof(FrameworkElement), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelObstacleChanged));

    public FrameworkElement? LabelObstacleElement
    {
        get => (FrameworkElement?)GetValue(LabelObstacleElementProperty);
        set => SetValue(LabelObstacleElementProperty, value);
    }

    // 카드는 검증 항목을 고를 때 크기 · 보임이 바뀐다. 그때 이름표를 다시 놓는다.
    private static void OnLabelObstacleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        if (e.OldValue is FrameworkElement old)
        {
            old.SizeChanged -= viewport.OnLabelObstacleLayoutChanged;
            old.IsVisibleChanged -= viewport.OnLabelObstacleVisibilityChanged;
        }
        if (e.NewValue is FrameworkElement element)
        {
            element.SizeChanged += viewport.OnLabelObstacleLayoutChanged;
            element.IsVisibleChanged += viewport.OnLabelObstacleVisibilityChanged;
        }
        viewport.RequestRender();
    }

    private void OnLabelObstacleLayoutChanged(object sender, SizeChangedEventArgs e) => RequestRender();
    private void OnLabelObstacleVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RequestRender();

    public static readonly DependencyProperty UseEquipmentPresentationProperty = DependencyProperty.Register(
        nameof(UseEquipmentPresentation), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnSceneInputChanged));

    public bool UseEquipmentPresentation
    {
        get => (bool)GetValue(UseEquipmentPresentationProperty);
        set => SetValue(UseEquipmentPresentationProperty, value);
    }

    // 주 장면만 앱 테마를 따른다. 보관 장면·독립 미리보기의 기본 모습은 유지한다.
    public static readonly DependencyProperty UseApplicationThemeProperty = DependencyProperty.Register(
        nameof(UseApplicationTheme), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnUseApplicationThemeChanged));

    public bool UseApplicationTheme
    {
        get => (bool)GetValue(UseApplicationThemeProperty);
        set => SetValue(UseApplicationThemeProperty, value);
    }

    private static void OnUseApplicationThemeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        if (!(bool)e.NewValue) viewport.Background = CreateFrozenBrush(Color.FromRgb(0xF0, 0xF3, 0xF7));
        viewport.ObserveApplicationTheme();
        viewport.RefreshApplicationTheme();
        viewport.UpdateActive();
    }

    private static readonly Brush SimulationSelectionBrush = CreateFrozenBrush(SceneGuideMetrics.SimulationSelectionColor);
    private Brush? _selectionBrush;

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void OnSelectionStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        viewport.ApplySelectionRectBrush();
        if (!viewport.IsActive) return;
        if (!viewport._cameraMoved) viewport._needsFit = true;
        viewport.RebuildModel();
    }

    private void ApplySelectionRectBrush()
    {
        if (_selectionBrush is not null) _selectionRect.BorderBrush = UsesBlueSelection ? SimulationSelectionBrush : _selectionBrush;
    }

    /// <summary>선택 사각형 테두리 브러시(시험용). 색상 팔레트를 바꾸면 새 강조색으로 다시 만들어진다.</summary>
    internal Brush? SelectionOutlineBrush => _selectionRect.BorderBrush;

    public bool IsDesignMode
    {
        get => (bool)GetValue(IsDesignModeProperty);
        set => SetValue(IsDesignModeProperty, value);
    }

    public IStudioAxisTargetPreview? TeachingTarget
    {
        get => (IStudioAxisTargetPreview?)GetValue(TeachingTargetProperty);
        set => SetValue(TeachingTargetProperty, value);
    }

    public bool IsArchivedEventScene { get; set; }

    public bool IsPlacementMoveEnabled
    {
        get => (bool)GetValue(IsPlacementMoveEnabledProperty);
        set => SetValue(IsPlacementMoveEnabledProperty, value);
    }

    private static void OnMoveGateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        viewport.CancelMarquee();
        viewport.CancelTransform();
        viewport.SetHandleCursor(null);
        if (viewport._movePhase == MovePhase.Pending) viewport._movePhase = MovePhase.None;
        else viewport.CancelMove();
        if (e.Property == IsDesignModeProperty && viewport.IsActive) viewport.RebuildModel();
        else viewport.RequestRender();
    }

    /// <summary>부품 이름·상태 글자 표시 여부. false여도 고른 부품의 이름표는 남는다.</summary>
    public static readonly DependencyProperty SequenceLabelFocusProperty = DependencyProperty.Register(
        nameof(SequenceLabelFocus), typeof(SequenceSceneLabelFocus), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    public SequenceSceneLabelFocus? SequenceLabelFocus
    {
        get => (SequenceSceneLabelFocus?)GetValue(SequenceLabelFocusProperty);
        set => SetValue(SequenceLabelFocusProperty, value);
    }

    private static readonly DependencyPropertyKey IsCompactLabelAreaPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsCompactLabelArea), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false));
    public static readonly DependencyProperty IsCompactLabelAreaProperty = IsCompactLabelAreaPropertyKey.DependencyProperty;
    public bool IsCompactLabelArea => (bool)GetValue(IsCompactLabelAreaProperty);

    public static readonly DependencyProperty AreLabelsVisibleProperty = DependencyProperty.Register(
        nameof(AreLabelsVisible), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(true, OnLabelInputChanged));

    public static readonly DependencyProperty LabelHeaderElementProperty = DependencyProperty.Register(
        nameof(LabelHeaderElement), typeof(FrameworkElement), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    public static readonly DependencyProperty LabelFooterElementProperty = DependencyProperty.Register(
        nameof(LabelFooterElement), typeof(FrameworkElement), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    public static readonly DependencyProperty IdentityOverlayElementProperty = DependencyProperty.Register(
        nameof(IdentityOverlayElement), typeof(FrameworkElement), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    public static readonly DependencyProperty LabelToolbarElementProperty = DependencyProperty.Register(
        nameof(LabelToolbarElement), typeof(FrameworkElement), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    /// <summary>따라보기 켜짐(2D 뷰의 IsFollowing에서 한 방향으로 받는다). 켜져 있으면 스냅샷마다 궤도 대상점이 대상 부품 가운데로 옮겨진다.</summary>
    public static readonly DependencyProperty IsFollowingProperty = DependencyProperty.Register(
        nameof(IsFollowing), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnFollowInputChanged));

    /// <summary>선택 장치 따라보기(카드와 양방향). 켜져 있으면 모델을 다시 만들 때마다 궤도 대상점이 선택 부품 가운데로 옮겨지고, 끌어 이동하거나 선택이 없어지면 꺼진다.</summary>
    public static readonly DependencyProperty IsSelectionFollowingProperty = DependencyProperty.Register(
        nameof(IsSelectionFollowing), typeof(bool), typeof(MachineScene3DViewport),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectionFollowingChanged));

    public static readonly DependencyProperty ObservationUnitIdProperty = DependencyProperty.Register(
        nameof(ObservationUnitId), typeof(string), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnFollowInputChanged));

    public static readonly DependencyProperty SequenceDefinitionsProperty = DependencyProperty.Register(
        nameof(SequenceDefinitions), typeof(IEnumerable<SequenceDefinition>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnFollowInputChanged));

    // 요소 위치를 못 읽을 때(시험 단독 창 등) 쓰는 맞춤 기준(화면 정규화 좌표 -1..1). 장면 왼쪽 위의 도구줄·제목과 오른쪽 위 카드(영역 높이의 약 14%)를 피해
    // 세로 범위 -0.92..0.72(영역 높이의 82%, 가운데 -0.10), 가로는 양쪽 3% 여유로 둔다. 요소를 읽으면 FitCamera가 화면 픽셀 사각형으로 계산한다.
    private const double FitFillX = 0.97;
    private const double FitFillY = 0.82;
    private const double FitCenterY = -0.10;
    private const double FitMargin = 8;

    private readonly Border _fallbackPanel;
    // 키보드 포커스 표시(가장자리 Accent.Primary 1.5 px). 항상 맨 위 자식이고 마우스 입력은 받지 않는다.
    private readonly Border _focusBorder = new() { BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Image _frame = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, SnapsToDevicePixels = true };
    private WriteableBitmap? _frameBitmap;
    private Scene3DRenderTarget? _target;
    private Scene3DSharedSurface? _sharedSurface;
    private Scene3DSharedSurface? _dragSurface;
    private bool _dragSurfaceUnavailable;
    private SceneNativeDrawable? _nativeDrawable;
    private bool _nativePresentationFailed;
    private string? _loggedRenderSummary;
    // 렌더 픽셀/DIP 배율. DrawMotion · DrawSelectionOutline의 선 굵기가 DIP 기준으로 같아 보이게 DrawScene 시작에서 대입한다.
    private float _lineScale = 1f;
    private Scene3DPalette _palette = Scene3DPalette.Default;
    private Scene3DColor? _themeBackground;
    private OpenGL? _gl;
    private Scene3DGl4Pipeline? _pipeline;
    private INotifyCollectionChanged? _observedCollection;
    private SceneSnapshotStore? _observedSnapshots;
    private Scene3DModel _model = Scene3DModel.Empty;
    private object? _lastSnapshot;
    private int _snapshotQueued;
    // 그릴 요청이 있다 / RenderPending 작업을 올려 두었다 / 오래 기다려 OnFrameRendering을 CompositionTarget.Rendering에 걸어 두었다(RequestRender 참고). UI 스레드 전용이다.
    private bool _frameRenderRequested;
    private bool _renderPosted;
    private bool _frameRenderHooked;
    private bool _overlaysDirty = true;
    private readonly List<Rect?> _overlayBounds = [];
    private bool _glReady;
    // 모션(벨트 흐름 · 센서 파동 · 착지 파동 · 촬영 섬광): 모델은 스냅샷마다만 다시 만들고, 시계 틱은 모델 재구성 없이 다시 그리기만 요청한다. 3D 장면에서 파생된 시각 효과일 뿐 시뮬레이션 상태는 바꾸지 않는다.
    private readonly List<OneShotMotion> _oneShots = [];
    private SimulationSnapshot? _motionPrevSnapshot;
    private bool _motionClockHeld;
    private const int RingSegments = 32;
    private static readonly float[] BeltArrowColor = [0xE8 / 255f, 0xEE / 255f, 0xF2 / 255f];

    // IsFlash: PartId(카메라 부품) 범위 위 섬광, 아니면 (X, Y, Z)에서 반지름 Radius 기준으로 퍼지는 착지 고리.
    private readonly record struct OneShotMotion(bool IsFlash, string PartId, double X, double Y, double Z, double Radius, double StartSeconds);
    private bool _needsFit = true;
    private bool _cameraMoved;
    // 시안 startRun(7330행)은 확대 · 이동 · 시점을 건드리지 않고, drawScene(6677행)은 실행 중에 장면 맞춤 범위를 넓히지 않는다.
    // _runStartView: 실행이 시작될 때의 시점. 실행 중 사용자가 시점을 바꾸지 않았는데(_userViewDuringRun) 시점이 달라졌으면 실행이 끝날 때 이 값으로 되돌린다.
    // _restModel: 실행이 없을 때 마지막으로 만든 장면. 실행 중 자동 맞춤(크기 변경 등)은 이 장면의 맞춤 모서리를 써서 움직이는 제품 · 축 위치로 범위가 바뀌지 않게 한다.
    private CameraView? _runStartView;
    private bool _userViewDuringRun;
    private Scene3DModel? _restModel;
    private LayoutItem[] _scopeItems = [];
    private double _simulationFitDistance;
    private (double X, double Y, double Z) _simulationFitTarget;
    private double _yaw = DefaultYawDegrees;
    private double _pitch = DefaultPitchDegrees;
    private double _distance = 1000;
    private double _fitRadius = 500;
    private double _targetX, _targetY, _targetZ;
    private Point _lastMouse;
    private MouseButton? _dragButton;
    private sealed record TargetDrag(IStudioAxisTargetPreview Owner, Scene3DTeachingTravel Travel, Point Start, Vector Span, double Initial, string Original);
    private TargetDrag? _targetDrag;
    private double? _dragPreview;
    private (string Original, string Last)? _keyboardTarget;
    private bool _dragPans;
    // 왼쪽 단추: 누른 자리에서 끌기 기준 거리를 넘기 전에는 고르기 후보이고, 넘으면 그때부터 회전·이동이다.
    private Point _pressPoint;
    private bool _dragStarted;
    private Point? _lastSelectPoint;
    // 장치 끌어 옮기기(왼쪽 단추): 부품 위 눌림은 Pending, 5 px를 넘으면 Moving(MoveRequested Begin/Update/Commit|Cancel). 끄는 동안은 시점 회전을 하지 않는다.
    private enum MovePhase { None, Pending, Moving }
    private MovePhase _movePhase;
    private double _moveElevation;
    private bool _moveShift;
    private object? _cursorBeforeMove;
    // 사각형 선택(왼쪽 단추, 편집 모드·구독자 있음): 빈 곳 눌림은 Pending, 시스템 최소 끌기 거리를 넘으면 Active(시점 회전 없음). 놓을 때만 MarqueeSelectionRequested를 낸다.
    private enum MarqueePhase { None, Pending, Active }
    private MarqueePhase _marqueePhase;
    private ModifierKeys _marqueeModifiers;
    private Rect? _marqueeBounds;
    private Rectangle _marqueeRect = new();
    // 선택 변형 핸들(크기 조절 4 모서리 + 회전): 편집 모드 · 구독자 있음 · 선택 있음일 때만 보이고 적중한다. 누르면 Transforming이고 TransformRequested Begin/Update/Commit|Cancel을 낸다. 끄는 동안은 시점 회전을 하지 않는다.
    // 핸들 위 눌림은 부품 끌어 옮기기 · 사각형 선택보다 우선이다(변경자 키와 무관, 2D와 같음).
    private bool _transforming;
    private LayoutTransformHandle _transformHandle;
    private double _transformElevation;
    private bool _handleCursorActive;
    private Line _handleLine = new();
    private Rectangle[] _handleSquares = [];
    private Ellipse _handleKnob = new();
    private Rectangle _handleBounds = new();
    private Scene3DBounds? _selectedBounds;
    // 이름표: GL 그림 위의 겹침 층. 요소는 부품 id로 재사용하고 글자가 바뀔 때만 다시 잰다.
    private readonly Canvas _labelCanvas = new() { IsHitTestVisible = false, ClipToBounds = true };
    // 팔 경로 겹침 경고 층: 배경이 없어 빈 곳의 클릭은 장면으로 통과하고 단추만 클릭을 받는다.
    private readonly Canvas _armCanvas = new() { ClipToBounds = true };
    private readonly Dictionary<string, LabelVisual> _labelVisuals = new(StringComparer.Ordinal);
    private readonly List<(string PartId, Rect Bounds, string Text)> _visibleLabels = [];
    private readonly List<LabelCandidate> _labelCandidates = [];
    private readonly List<string> _hiddenLabelIds = [];
    private readonly List<Rect> _labelAvoid = [];
    // 팔 겹침 경고 글자 · 단추의 화면 사각형. UpdateArmOverlays가 채우고 LayoutLabels가 피할 요소로 쓴다(그리는 순서는 팔 층이 먼저).
    private readonly List<Rect> _armTextRects = [];
    private readonly List<(string PartId, Rect Bounds)> _topRects = [];
    // 이름표가 피할 다른 장치 몸체(SceneLabelPlacement.IsBodyObstacle): 화면 볼록 껍질(+4 px)과 그 범위. LayoutLabels가 매 프레임 채운다.
    private readonly List<(string PartId, Point[] Hull, Rect Box)> _bodyHulls = [];
    private readonly List<Rect> _placedLabels = [];
    // 티칭 손잡이 이동선을 따라 예약한 작은 칸. LayoutLabels가 _placedLabels 맨 앞에 먼저 넣으므로(그때 목록은 비어 있다) 앞의 _teachingCells.Count개가 이 칸이다.
    // 이름표 후보 검사는 이 칸도 피하지만, 연결·신호 글자(SceneEditGuides)에는 넘기지 않는다.
    private readonly List<Rect> _teachingCells = [];
    // 연결·신호 글자가 직전에 놓인 자리(글자 문구별). 숫자 상자·손잡이가 움직이는 끌기 중에는 글자가 이 자리에 머문다.
    private readonly Dictionary<string, Rect> _guidePins = [];
    // 놓은 이름표의 지시선(시작 · 끝). 뒤 이름표가 이 선 위에 놓이지 않게 FitsLabel이 본다. UpdateLabels가 매 프레임 비운다.
    private readonly List<(Point From, Point To)> _placedLeaders = [];
    private Brush _selectedTextBrush = Brushes.Black, _unitLabelBrush = Brushes.Gray, _feedLabelBrush = Brushes.Gray, _okLabelBrush = Brushes.Gray, _ngLabelBrush = Brushes.Gray, _pushLabelBrush = Brushes.Gray, _sceneTextBrush = Brushes.Gray, _textBrush = Brushes.Black, _mutedBrush = Brushes.Gray, _onBrush = Brushes.Green, _faultBrush = Brushes.Red, _accentBrush = Brushes.Teal;
    private float[] _accentColor = [0x0E / 255f, 0x9F / 255f, 0x8E / 255f];
    private Color _haloColor = Color.FromRgb(0xF0, 0xF4, 0xF8);
    // A2 S5 · S6 · S7: 축 표시 · 축척 막대 · 선택 사각형은 GL이 아니라 이름표 위에 겹치는 WPF 요소다. 요소는 ResolveLabelBrushes에서 한 번 만들고 매 프레임 위치만 옮긴다.
    private readonly Canvas _guideCanvas = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly GeometryGroup _observationUnitGeometry = new();
    private readonly System.Windows.Shapes.Path _observationUnitOutline = new() { IsHitTestVisible = false, StrokeThickness = 1.5 };
    private readonly Border _highlightOutline = new()
    {
        Visibility = Visibility.Collapsed, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), IsHitTestVisible = false
    };

    public static readonly DependencyProperty HighlightedItemIdProperty = DependencyProperty.Register(
        nameof(HighlightedItemId), typeof(string), typeof(MachineScene3DViewport),
        new PropertyMetadata(null, (viewport, _) => ((MachineScene3DViewport)viewport).UpdateGuides()));

    public string? HighlightedItemId
    {
        get => (string?)GetValue(HighlightedItemIdProperty);
        set => SetValue(HighlightedItemIdProperty, value);
    }
    private readonly Line[] _axisLines = new Line[3];
    private readonly TextBlock[] _axisTexts = new TextBlock[3];
    private Rectangle? _scaleBar;
    private readonly Rectangle[] _scaleTicks = new Rectangle[2];
    internal FrameworkElement? SimulationProgressOverlay { get; set; }
    internal FrameworkElement[] SimulationLabelOverlays { get; set; } = [];

    internal void RefreshSimulationLabels()
    {
        if (UsesSimulationSelectionStyle && IsVisible) RequestRender();
    }

    internal void RefreshSimulationGuide()
    {
        if (UsesSimulationSelectionStyle && IsVisible && ActualHeight > 2) UpdateScaleBar();
    }
    private TextBlock _scaleText = new();
    private Border _selectionRect = new();
    // 시안 r47SelectionMotion: 선택 장치가 바뀔 때만 사각형이 이전 자리에서 이동·확대/축소하고 물결이 퍼진다. 변환·물결 요소는 가이드를 다시 만들어도 재사용한다.
    private readonly ScaleTransform _selectionScale = new();
    private readonly TranslateTransform _selectionShift = new();
    private readonly ScaleTransform _rippleScale = new();
    private Ellipse _selectionRipple = new();
    private string? _lastSelectionId;
    private Rect? _lastSelectionBox;

    // 편집 요청 이벤트: MoveRequested(장치 끌어 옮기기) · MarqueeSelectionRequested · TransformRequested(변형 핸들)를 발생시킨다. 나머지는 아직 발생시키지 않는다(놓기 등이 다음 단계에서 낸다).
#pragma warning disable CS0067
    public event EventHandler<MachineSceneSelectionRequestedEventArgs>? SelectionRequested;
    public event EventHandler<MachineSceneMoveRequestedEventArgs>? MoveRequested;
    public event EventHandler<MachineSceneMarqueeSelectionRequestedEventArgs>? MarqueeSelectionRequested;
    public event EventHandler<MachineSceneTransformRequestedEventArgs>? TransformRequested;
    public event EventHandler<MachineSceneLibraryComponentDropRequestedEventArgs>? LibraryComponentDropRequested;
#pragma warning restore CS0067

    public MachineScene3DViewport()
    {
        Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF3, 0xF7));
        ClipToBounds = true;
        Focusable = true;
        _pickLayer = new PickOverlayLayer(DrawPickOverlay);
        RenderOptions.SetBitmapScalingMode(_frame, BitmapScalingMode.NearestNeighbor);

        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), MaxWidth = 420 };
        message.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        message.Text = OpenVisionLanguageService.T("Scene.View3DPreviewFailed", "3D 미리보기를 표시할 수 없습니다. 그래픽 드라이버나 OpenGL 지원을 확인해 주세요.", "The 3D preview cannot be shown. Check the graphics driver or OpenGL support.");
        var back = new Button { HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4) };
        back.Content = OpenVisionLanguageService.T("Scene.View3DPreviewBack", "기존 3D 뷰로 돌아가기", "Back to the standard 3D view");
        back.SetBinding(Button.CommandProperty, new Binding(nameof(FallbackCommand)) { Source = this });
        _fallbackPanel = new Border
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(20),
            Child = new StackPanel { Children = { message, back } }
        };
        Children.Add(_fallbackPanel);
        Children.Add(_focusBorder);
        IsKeyboardFocusedChanged += (_, _) =>
        {
            if (!IsKeyboardFocused) _keyboardTarget = null;
            _focusBorder.BorderBrush = _accentBrush;
            _focusBorder.Visibility = IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        };

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateActive();
        SizeChanged += (_, _) =>
        {
            SetValue(IsCompactLabelAreaPropertyKey, ActualWidth < 720 || ActualHeight < 420);
            // 시점을 건드리지 않았다면 창 크기에 맞춰 다시 맞춘다.
            if (!_cameraMoved && _model.Shapes.Count > 0) FitCamera(restRange: ActiveObservedSequenceRunId is not null);
            RequestRender();
        };
    }

    public IEnumerable<LayoutItem>? ItemsSource
    {
        get => (IEnumerable<LayoutItem>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public int PlacementRevision
    {
        get => (int)GetValue(PlacementRevisionProperty);
        set => SetValue(PlacementRevisionProperty, value);
    }

    public IEnumerable<LayoutItem>? ReferenceUnitFrames
    {
        get => (IEnumerable<LayoutItem>?)GetValue(ReferenceUnitFramesProperty);
        set => SetValue(ReferenceUnitFramesProperty, value);
    }

    public SceneSnapshotStore? SnapshotSource
    {
        get => (SceneSnapshotStore?)GetValue(SnapshotSourceProperty);
        set => SetValue(SnapshotSourceProperty, value);
    }

    // 선택한 검증 항목(TC)이 가리키는 장치 id(= LayoutItem.Id = 3D 부품 id). 값이 바뀌어 null이 아니면 그 부품에 빨간 윤곽 맥동(시안 모션 #34)을 시작한다.
    public static readonly DependencyProperty LinkedDeviceIdProperty = DependencyProperty.Register(
        nameof(LinkedDeviceId), typeof(string), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLinkedDeviceIdChanged));

    public string? LinkedDeviceId
    {
        get => (string?)GetValue(LinkedDeviceIdProperty);
        set => SetValue(LinkedDeviceIdProperty, value);
    }

    private double? _pulseStartSeconds;

    private static void OnLinkedDeviceIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        // 보이지 않는 동안에는 시계도 GL도 쓰지 않는다. 그때 고른 항목은 맥동하지 않는다.
        viewport._pulseStartSeconds = e.NewValue is null || !viewport.IsActive ? null : SceneMotionClock.Seconds;
        viewport.SyncMotionClock();
        viewport.RequestRender();
    }

    // 맥동은 동작 줄이기에서 없고, 4.2 s(1.4 s × 3)가 지나면 끝난다.
    private bool IsPulseRunning => _pulseStartSeconds is { } start && !OvlMotion.IsReduced && SceneMotionClock.IsPulseActive(SceneMotionClock.Seconds - start);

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

    public IEnumerable<LayoutItem>? EquipmentTransferSources
    {
        get => (IEnumerable<LayoutItem>?)GetValue(EquipmentTransferSourcesProperty);
        set => SetValue(EquipmentTransferSourcesProperty, value);
    }

    public IEnumerable<MachineUnitDefinition>? EquipmentUnits
    {
        get => (IEnumerable<MachineUnitDefinition>?)GetValue(EquipmentUnitsProperty);
        set => SetValue(EquipmentUnitsProperty, value);
    }

    public ICommand? FallbackCommand
    {
        get => (ICommand?)GetValue(FallbackCommandProperty);
        set => SetValue(FallbackCommandProperty, value);
    }

    public bool CanOfferArmFix
    {
        get => (bool)GetValue(CanOfferArmFixProperty);
        set => SetValue(CanOfferArmFixProperty, value);
    }

    /// <summary>왼쪽 클릭으로 부품을 고를 때 실행할 명령. 인자는 Scene3DPick(Alt = 한 장치, Ctrl = 선택에 넣기 · 빼기). 없으면 SelectedItem에 직접 쓴다.</summary>
    public static readonly DependencyProperty PickCommandProperty = DependencyProperty.Register(
        nameof(PickCommand), typeof(ICommand), typeof(MachineScene3DViewport), new PropertyMetadata(null));

    /// <summary>배치 그룹 목록과 활성 그룹(2D 뷰와 같은 값에 바인딩). 고른 장치가 속한 그룹의 바닥 외곽을 그린다.</summary>
    public static readonly DependencyProperty LayoutGroupsProperty = DependencyProperty.Register(
        nameof(LayoutGroups), typeof(IReadOnlyList<LayoutGroupDefinition>), typeof(MachineScene3DViewport), new PropertyMetadata(null, (viewport, _) => ((MachineScene3DViewport)viewport).UpdateArmOverlays()));

    public static readonly DependencyProperty ActiveLayoutGroupIdProperty = DependencyProperty.Register(
        nameof(ActiveLayoutGroupId), typeof(string), typeof(MachineScene3DViewport), new PropertyMetadata(null, (viewport, _) => ((MachineScene3DViewport)viewport).UpdateArmOverlays()));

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

    public ICommand? PickCommand
    {
        get => (ICommand?)GetValue(PickCommandProperty);
        set => SetValue(PickCommandProperty, value);
    }

    public ICommand? ArmFixRequestedCommand
    {
        get => (ICommand?)GetValue(ArmFixRequestedCommandProperty);
        set => SetValue(ArmFixRequestedCommandProperty, value);
    }

    public LayoutItem? SelectedItem
    {
        get => (LayoutItem?)GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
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

    public bool AreLabelsVisible
    {
        get => (bool)GetValue(AreLabelsVisibleProperty);
        set => SetValue(AreLabelsVisibleProperty, value);
    }

    // 시안의 장비 배치 화면 이름표는 이름만 보인다. 스냅샷의 영문 상태 글자(IDLE, RETRACTED, OFF)는 장비 배치 화면에서만 숨긴다.
    private bool HideStatusText => UseEquipmentPresentation && !UsesSimulationSelectionStyle;

    private bool HideEquipmentText => UseEquipmentPresentation && !AreLabelsVisible;

    /// <summary>장치 위에 채널 코드(DI/DO/AX/CAM) 태그를 보일지 여부. 기본 꺼짐.</summary>
    public static readonly DependencyProperty AreIoTagsVisibleProperty = DependencyProperty.Register(
        nameof(AreIoTagsVisible), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnLabelInputChanged));

    /// <summary>배치 항목의 채널 코드를 돌려주는 함수(채널이 없으면 빈 글). 태그가 켜져 있을 때만 쓴다.</summary>
    public static readonly DependencyProperty ChannelCodeResolverProperty = DependencyProperty.Register(
        nameof(ChannelCodeResolver), typeof(Func<LayoutItem, string>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    public bool AreIoTagsVisible
    {
        get => (bool)GetValue(AreIoTagsVisibleProperty);
        set => SetValue(AreIoTagsVisibleProperty, value);
    }

    /// <summary>[보기 설정] → 촬영·감지 범위 표시. 끄면 카메라 시야와 센서 감지 영역을 그리지 않는다. 기본 켜짐.</summary>
    public static readonly DependencyProperty AreRegionsVisibleProperty = DependencyProperty.Register(
        nameof(AreRegionsVisible), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(true, OnSceneInputChanged));

    public bool AreRegionsVisible
    {
        get => (bool)GetValue(AreRegionsVisibleProperty);
        set => SetValue(AreRegionsVisibleProperty, value);
    }

    /// <summary>제품 이름표 번호 R〈실행 번호〉-WP〈순번〉의 실행 번호(MainViewModel.SceneProductRunNumber, 시각 QA S-03). null이면 "WP001"만 보인다. 바뀌면 모델을 다시 만든다.</summary>
    public static readonly DependencyProperty ProductRunNumberProperty = DependencyProperty.Register(
        nameof(ProductRunNumber), typeof(int?), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnSceneInputChanged));

    public int? ProductRunNumber
    {
        get => (int?)GetValue(ProductRunNumberProperty);
        set => SetValue(ProductRunNumberProperty, value);
    }

    public static readonly DependencyProperty ShowObservedSequenceConnectionsProperty = DependencyProperty.Register(
        nameof(ShowObservedSequenceConnections), typeof(bool), typeof(MachineScene3DViewport), new PropertyMetadata(false, OnLabelInputChanged));
    public bool ShowObservedSequenceConnections
    {
        get => (bool)GetValue(ShowObservedSequenceConnectionsProperty);
        set => SetValue(ShowObservedSequenceConnectionsProperty, value);
    }

    public static readonly DependencyProperty ActiveObservedSequenceRunIdProperty = DependencyProperty.Register(
        nameof(ActiveObservedSequenceRunId), typeof(string), typeof(MachineScene3DViewport), new PropertyMetadata(null, (viewport, e) =>
        {
            var scene = (MachineScene3DViewport)viewport;
            ObservedSequenceConnectionOverlay.Stop(scene);
            scene._pickLayer.InvalidateVisual();
            if (e.OldValue is null && e.NewValue is not null) scene.BeginRunView();
            else if (e.OldValue is not null && e.NewValue is null) scene.EndRunView();
            // 실행 표시(SceneExecutionMarks)는 실행이 있을 때만 보이므로 실행이 끝나면 다시 그려 지운다.
            scene.RequestRender();
        }));
    public string? ActiveObservedSequenceRunId
    {
        get => (string?)GetValue(ActiveObservedSequenceRunIdProperty);
        set => SetValue(ActiveObservedSequenceRunIdProperty, value);
    }

    private bool _hadObservedSequenceOverlay;
    private bool HasObservedSequenceOverlay => ShowObservedSequenceConnections && AreIoTagsVisible &&
        SnapshotSource?.Latest is { ObservedSequenceConnections.IsEmpty: false };

    public Func<LayoutItem, string>? ChannelCodeResolver
    {
        get => (Func<LayoutItem, string>?)GetValue(ChannelCodeResolverProperty);
        set => SetValue(ChannelCodeResolverProperty, value);
    }

    /// <summary>장치의 I/O 신호 칩 목록을 돌려주는 함수(신호가 없으면 빈 목록). 태그가 켜져 있을 때만 쓴다.</summary>
    public static readonly DependencyProperty IoTagChipResolverProperty = DependencyProperty.Register(
        nameof(IoTagChipResolver), typeof(Func<LayoutItem, IReadOnlyList<Scene3DIoTagChip>>), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnLabelInputChanged));

    /// <summary>신호 값·강제 상태가 바뀔 때마다 올라가는 값. 칩 글자를 다시 읽어 그리게 하는 신호로만 쓴다.</summary>
    public static readonly DependencyProperty IoTagRevisionProperty = DependencyProperty.Register(
        nameof(IoTagRevision), typeof(int), typeof(MachineScene3DViewport), new PropertyMetadata(0, OnLabelInputChanged));

    public Func<LayoutItem, IReadOnlyList<Scene3DIoTagChip>>? IoTagChipResolver
    {
        get => (Func<LayoutItem, IReadOnlyList<Scene3DIoTagChip>>?)GetValue(IoTagChipResolverProperty);
        set => SetValue(IoTagChipResolverProperty, value);
    }

    public int IoTagRevision
    {
        get => (int)GetValue(IoTagRevisionProperty);
        set => SetValue(IoTagRevisionProperty, value);
    }

    // 스펙 R5R9: I/O 점 블록 태그 묶음의 오른쪽 이동(px). 스펙 R5ZU9: 선택 이름표 글자 크기.
    private const double IoBlockTagOffsetPx = 60;
    private const double SelectedLabelFontSize = 13;
    // 고르지 않은 장치 이름표(사용자 결정 D3 = c, 2026-12-05): 12 px Medium. 고른 이름표는 13 px SemiBold 그대로다.
    private const double UnselectedLabelFontSize = 12;
    // 시안: 칩 묶음은 부품 윗면 기준점 위 42 px에 두고, 묶음이 4개를 넘으면 선택 항목의 묶음만 그린다.
    private const double IoTagGroupRisePx = 42;
    private const double IoTagGroupMaxWidth = 185;
    private const int IoTagGroupLimit = 4;

    // I/O 태그 칩: 항목 id → 칩 목록(4개 제한 적용 전 전체). 꺼져 있거나 신호가 없는 장치는 넣지 않는다.
    internal Dictionary<string, IReadOnlyList<Scene3DIoTagChip>> GetIoTagChips()
    {
        var chips = new Dictionary<string, IReadOnlyList<Scene3DIoTagChip>>();
        if (!AreIoTagsVisible || IoTagChipResolver is not { } resolve) return chips;
        foreach (var item in ItemsSource ?? Array.Empty<LayoutItem>())
            if (resolve(item) is { Count: > 0 } list) chips[item.Id] = list;
        return chips;
    }

    // 마지막 렌더에서 그린 칩 묶음의 3D 뷰 좌표 사각형(항목 id별).
    internal IReadOnlyDictionary<string, Rect> IoTagGroupRects => _ioTagGroupRects;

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

    public FrameworkElement? IdentityOverlayElement
    {
        get => (FrameworkElement?)GetValue(IdentityOverlayElementProperty);
        set => SetValue(IdentityOverlayElementProperty, value);
    }

    public FrameworkElement? LabelToolbarElement
    {
        get => (FrameworkElement?)GetValue(LabelToolbarElementProperty);
        set => SetValue(LabelToolbarElementProperty, value);
    }

    internal bool IsFailed { get; private set; }

    /// <summary>마지막 이름표 자리 계산에 걸린 시간(밀리초).</summary>
    internal double LastLabelLayoutMilliseconds { get; private set; }

    /// <summary>마지막 이름표 자리 계산에서 빈 자리를 못 찾아 숨긴 이름표 수(선택 이름표는 ①에 강제로 두므로 세지 않는다).</summary>
    internal int HiddenLabelCount { get; private set; }

    /// <summary>마지막 이름표 자리 계산에서 숨긴 부품 id(HiddenLabelCount와 같은 대상).</summary>
    internal IReadOnlyList<string> HiddenLabelIds => _hiddenLabelIds;

    /// <summary>마지막 그림에서 놓인 이름표(부품 id, 컨트롤 좌표 사각형, 글자).</summary>
    internal IReadOnlyList<(string PartId, Rect Bounds, string Text)> VisibleLabels => _visibleLabels;

    /// <summary>부품 3D 범위 8꼭짓점을 지금 시점으로 옮긴 화면 사각형(뷰포트 좌표). 부품이 없으면 null.</summary>
    internal Rect? GetPartScreenBox(string partId) => TryGetScreenBox(partId, GetCameraFrame(), out var box) ? box : null;

    /// <summary>한 프레임을 다 그린 뒤(<see cref="TryRenderNow"/> 성공 직후). 공통 장면 면의 같은 이름 이벤트다.</summary>
    internal event EventHandler? SceneRendered;

    // 공통 장면 면(IMachineSceneView): 시퀀스 편집 · 검증 조건 칸의 스텝 번호 층 · 확대/맞춤 단추 · 미니맵이 2D 뷰포트와 같은 방법으로 쓴다.
    event EventHandler? IMachineSceneView.SceneRendered { add => SceneRendered += value; remove => SceneRendered -= value; }

    // 그린 프레임이 없거나 GL이 실패해 안내 판이 보이는 동안에는 위치를 내지 않는다(번호가 빈 판 위에 뜨지 않게).
    Rect? IMachineSceneView.GetRenderedItemBounds(string itemId) => IsFailed || !HasPresentedFrame ? null : GetPartScreenBox(itemId);

    bool IMachineSceneView.ZoomAtCenter(int wheelDelta)
    {
        ZoomBy(wheelDelta);
        return true;
    }

    // 장비 배치의 [맞춤] · 두 번 누르기와 같다: 기본 각도로 되돌리고 장면 전체를 맞춘다.
    void IMachineSceneView.FitToLayout() => ResetCamera();

    // 궤도 대상점만 장치들 범위의 가운데로 옮긴다(yaw · pitch · 거리는 그대로). 2D CenterOnItems와 같은 의미다.
    bool IMachineSceneView.CenterOnItems(IReadOnlyCollection<string> itemIds)
    {
        var boxes = itemIds.Select(id => _model.GetPartBounds(id)).OfType<Scene3DBounds>().ToArray();
        if (boxes.Length == 0) return false;
        NoteUserView();
        _cameraMoved = true;
        _needsFit = false;
        // GL 좌표는 (X, 고도, 레이아웃 Y)다.
        (_targetX, _targetY, _targetZ) = ((boxes.Min(box => box.MinX) + boxes.Max(box => box.MaxX)) / 2,
            (boxes.Min(box => box.MinZ) + boxes.Max(box => box.MaxZ)) / 2, (boxes.Min(box => box.MinY) + boxes.Max(box => box.MaxY)) / 2);
        RequestRender();
        return true;
    }

    /// <summary>부품 3D 범위 8꼭짓점을 지금 시점으로 옮긴 점들(뷰포트 좌표). 부품이 없으면 빈 배열.</summary>
    internal Point[] GetPartScreenCorners(string partId)
    {
        if (_model.GetPartBounds(partId) is not { } b) return [];
        var camera = GetCameraFrame();
        var corners = new List<Point>(8);
        foreach (var x in new[] { b.MinX, b.MaxX })
            foreach (var y in new[] { b.MinY, b.MaxY })
                foreach (var z in new[] { b.MinZ, b.MaxZ })
                    if (TryProject(x, y, z, camera, out var point, out _)) corners.Add(point);
        return corners.ToArray();
    }

    /// <summary>
    /// 이름표가 다른 장치 몸체를 피하는지(기본 켬). 같은 장면에서 이전 규칙(몸체 겹침 허용)과 나란히 비교 캡처를 만들 때만 시험이 끈다.
    /// </summary>
    internal bool AvoidsDeviceBodies { get; set; } = true;

    /// <summary>명시적으로 촬영한 마지막 장면. 실시간 표시는 이 비트맵을 만들거나 사용하지 않는다.</summary>
    internal WriteableBitmap? FrameBitmap => _frameBitmap;

    internal bool HasPresentedFrame => _nativeDrawable is { SwapCount: > 0 } && !_nativePresentationFailed
        || _frame.Source is D3DImage { IsFrontBufferAvailable: true, PixelWidth: > 0 };

    internal event EventHandler? NativeDrawableFailed;

    internal void SetNativeDrawable(SceneNativeDrawable? drawable)
    {
        if (ReferenceEquals(_nativeDrawable, drawable)) return;
        if (_nativeDrawable is not null)
        {
            _nativeDrawable.ChildCreated -= OnNativeDrawableCreated;
            _nativeDrawable.SizeChanged -= OnNativeDrawableSizeChanged;
        }
        ReleaseGlContext();
        _nativeDrawable = drawable;
        _nativePresentationFailed = false;
        if (drawable is not null)
        {
            drawable.ChildCreated += OnNativeDrawableCreated;
            drawable.SizeChanged += OnNativeDrawableSizeChanged;
        }
        RefreshApplicationTheme();
        if (IsActive) UpdateActive();
    }

    private void OnNativeDrawableCreated(object? sender, EventArgs args)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(sender, _nativeDrawable) && _gl is null && IsActive) UpdateActive();
        }, DispatcherPriority.Render);
    }

    private void OnNativeDrawableSizeChanged(object sender, SizeChangedEventArgs args) => RequestRender();

    internal bool IsGlReady => _glReady;

    internal Scene3DModel Model => _model;
    internal bool IntersectsSceneLabel(Rect bounds) => _placedLabels.Any(label => label.IntersectsWith(bounds));

    internal double ViewYawDegrees => _yaw;

    internal double ViewPitchDegrees => _pitch;

    internal double ViewDistance => _distance;

    internal int RenderCount { get; private set; }

    internal double LastDrawMilliseconds { get; private set; }

    /// <summary>마지막 프레임에서 부품 모델(Blender)로 그린 삼각형 수. 측정 기록용이다.</summary>
    internal int LastMeshTriangleCount { get; private set; }

    /// <summary>GL 제출부터 WPF 표면에 넘기는 구간의 UI 시간. 화면 표시 시각은 포함하지 않는다.</summary>
    internal double LastFrameMilliseconds { get; private set; }

    internal string? AntiAliasMode { get; private set; }

    internal string? GlRenderer { get; private set; }

    /// <summary>그릴 수 있으면 요청한 시점의 GPU 표면을 즉시 게시한다.</summary>
    internal bool TryRenderNow() => TryRender(Duration.Forever);

    /// <summary>증거용으로 요청한 프레임의 장면 픽셀을 CPU에 한 번 읽는다.</summary>
    internal WriteableBitmap? CaptureFrameNow() => TryRender(Duration.Forever, capture: true) ? _frameBitmap : null;

    private bool CanRender => _gl is not null && _glReady && !IsFailed && !_nativePresentationFailed
        && IsLoaded && IsVisible && ActualWidth >= 2 && ActualHeight >= 2;

    // lockTimeout 안에 앞 프레임 복사가 끝나지 않으면 그리지 않고 false를 돌려주며, 요청(_frameRenderRequested)을 남긴다.
    private bool TryRender(Duration lockTimeout, bool capture = false)
    {
        if (!CanRender) return false;
        // 이번 그리기가 지금까지 쌓인 요청을 채운다. 그리는 동안(이름표 배치 등) 들어온 요청은 다음 그리기로 넘어간다.
        _frameRenderRequested = false;
        try
        {
            if (!RenderFrame(_gl!, lockTimeout, capture))
            {
                _frameRenderRequested = true;
                return false;
            }
            RenderCount++;
        }
        catch (Exception exception)
        {
            Fail("Render", exception);
            return false;
        }

        // 공유 표면을 게시하고 이름표를 놓은 뒤에 알린다. 겹침 층(스텝 번호)도 같은 갱신에 참여한다.
        // 처리기 예외가 GL 실패(Fail)로 잡히지 않도록 try 밖에서 낸다.
        SceneRendered?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // 장치 픽셀/DIP 배율. 앱 셸이 확대 변환(1.15배 등)을 쓰므로 루트까지의 변환과 모니터 DPI를 함께 곱한다.
    private (double X, double Y) PixelScale()
    {
        try
        {
            if (PresentationSource.FromVisual(this) is { RootVisual: Visual root, CompositionTarget: { } composition })
            {
                var transform = TransformToVisual(root);
                var toDevice = composition.TransformToDevice;
                var x = transform.Transform(new Point(1, 0)) - transform.Transform(new Point(0, 0));
                var y = transform.Transform(new Point(0, 1)) - transform.Transform(new Point(0, 0));
                var scaleX = x.Length * toDevice.M11;
                var scaleY = y.Length * toDevice.M22;
                if (scaleX > 0 && scaleY > 0) return (scaleX, scaleY);
            }
        }
        catch (InvalidOperationException)
        {
            // 시각 트리에서 막 빠진 경우 DPI 값으로 대신한다.
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1);
    }

    private static readonly Duration NoWait = new(TimeSpan.Zero);
    // 앞 프레임 복사를 기다릴 때 한 번에 기다리는 시간. 복사가 끝나면 바로 풀리고, 끝나지 않으면 이 시간 뒤 입력 처리에 차례를 넘긴다.
    private static readonly Duration CopyWaitSlice = new(TimeSpan.FromMilliseconds(2));

    private bool RenderFrame(OpenGL gl, Duration lockTimeout, bool capture)
    {
        lock (gl)
        {
            Scene3DGlSupport.MakeCurrent(gl);
            var frameStarted = Stopwatch.GetTimestamp();
            var (scaleX, scaleY) = PixelScale();
            var target = _target ??= new Scene3DRenderTarget();
            var native = _nativeDrawable;
            var size = native?.DrawableSize() ?? ((int)Math.Max(1, Math.Round(ActualWidth * scaleX)), (int)Math.Max(1, Math.Round(ActualHeight * scaleY)));
            if (size.Item1 < 2 || size.Item2 < 2) return false;
            target.Ensure(gl, size.Item1, size.Item2);
            Scene3DSharedSurface? shared = null;
            if (native is null)
            {
                if (PresentationSource.FromVisual(this) is not HwndSource { Handle: not 0 } source) return false;
                if (_sharedSurface is { } existing && existing.Monitor != Scene3DSharedSurface.MonitorFor(source.Handle))
                    ReleaseSharedSurface();
                if (_sharedSurface is null)
                {
                    _sharedSurface = new Scene3DSharedSurface(source.Handle, target);
                    _sharedSurface.FrontBufferAvailable += OnFrontBufferAvailable;
                }
                shared = _sharedSurface;
                if (!shared.TryLock(lockTimeout))
                {
                    // WPF가 이전 화면을 복사 중일 때만 이동용 표면 하나를 재사용한다.
                    if (_movePhase != MovePhase.Moving || !shared.Image.IsFrontBufferAvailable ||
                        !TrySwapDragSurface(source.Handle, target, shared)) return false;
                    shared = _sharedSurface!;
                }
            }
            try
            {
                target.Bind(gl);
                Scene3DGlSupport.RequireNoError(gl, "framebuffer preparation");
                var started = Stopwatch.GetTimestamp();
                DrawScene(gl, target.RenderWidth, target.RenderHeight, (float)(target.RenderWidth / ActualWidth));
                gl.Flush();
                Scene3DGlSupport.RequireNoError(gl, "scene submission");
                LastDrawMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (native is not null)
                {
                    target.ResolveToDrawable();
                    Scene3DGlSupport.RequireNoError(gl, "native drawable resolve");
                    native.Swap(gl);
                }
                else shared!.Publish(gl);
                if (capture)
                {
                    var bitmap = target.EnsureBitmap(_frameBitmap, ActualWidth, ActualHeight);
                    bitmap.Lock();
                    try { target.ReadFrame(gl, bitmap); }
                    finally { bitmap.Unlock(); }
                    Scene3DGlSupport.RequireNoError(gl, "requested bitmap capture");
                    _frameBitmap = bitmap;
                }
            }
            finally
            {
                shared?.Unlock();
            }

            if (shared is not null && !ReferenceEquals(_frame.Source, shared.Image)) _frame.Source = shared.Image;
            _lastFrameSize = RenderSize;
            _lastFrameTheme = OvlTheme.Applied;

            // 슈퍼샘플은 WPF가 축소하고, 그 외에는 1:1이라 최근접으로 둔다. 바뀔 때만 다시 설정한다.
            var scaling = target.SupersampleFactor == 2 ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor;
            if (RenderOptions.GetBitmapScalingMode(_frame) != scaling) RenderOptions.SetBitmapScalingMode(_frame, scaling);
            AntiAliasMode = target.ModeText;
            // 덤프·현장에서 실제로 어떤 경로(MSAA · SSAA · 없음)와 크기로 그렸는지 남긴다. 값이 바뀔 때만 한 줄.
            var route = native is null ? $"D3DImage monitor 0x{shared!.Monitor:X}" : $"SwapBuffers HWND 0x{native.ChildHandle:X} interval {native.SwapInterval}";
            var summary = $"{route} {target.ModeText} FBO {target.RenderWidth}x{target.RenderHeight} control {ActualWidth:0.#}x{ActualHeight:0.#} scale {scaleX:0.###}x{scaleY:0.###} gl {GlRenderer}";
            if (summary != _loggedRenderSummary)
            {
                _loggedRenderSummary = summary;
                new ConsoleLogger().Log($"[Scene3D] {summary}");
            }
            LastFrameMilliseconds = Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds;
        }

        bool canReuseOverlays = _nativeDrawable is not null && IsLiveSimulationScene;
        bool overlayBoundsChanged = canReuseOverlays && HaveOverlayBoundsChanged();
        if (!canReuseOverlays || _overlaysDirty || overlayBoundsChanged)
        {
            _overlaysDirty = false;
            UpdateArmOverlays();
            // 안내를 먼저 놓아야 이름표가 같은 프레임에서 축척 · 선택 표시를 피한다.
            UpdateGuides();
            UpdateLabels();
        }
        else LastLabelLayoutMilliseconds = 0;
        bool showObserved = HasObservedSequenceOverlay;
        if (PickSession is not null || TeachingTarget is not null || showObserved || _hadObservedSequenceOverlay || EditGuides is not null || ArchivedProductPath is not null) _pickLayer.InvalidateVisual();
        _hadObservedSequenceOverlay = showObserved;
        return true;
    }

    private bool TrySwapDragSurface(nint window, Scene3DRenderTarget target, Scene3DSharedSurface current)
    {
        if (_dragSurfaceUnavailable) return false;
        try
        {
            _dragSurface ??= new Scene3DSharedSurface(window, target);
        }
        catch (Exception ex) when (ex is Win32Exception or System.Runtime.InteropServices.COMException
            or InvalidOperationException or NotSupportedException)
        {
            _dragSurfaceUnavailable = true;
            new ConsoleLogger().Log($"[Scene3D] Drag buffer unavailable, using one surface: {ex.Message}");
            return false;
        }

        if (!_dragSurface.TryLock(NoWait)) return false;
        current.FrontBufferAvailable -= OnFrontBufferAvailable;
        _sharedSurface = _dragSurface;
        _dragSurface = current;
        _sharedSurface.FrontBufferAvailable += OnFrontBufferAvailable;
        return true;
    }

    private void OnFrontBufferAvailable(object? sender, EventArgs args)
    {
        if (IsActive) RequestRender();
        else _renderStale = true;
    }

    private void ReleaseSharedSurface()
    {
        if (_sharedSurface is not { } shared) return;
        _sharedSurface = null;
        shared.FrontBufferAvailable -= OnFrontBufferAvailable;
        _frame.Source = null;
        _dragSurfaceUnavailable = false;
        var spare = _dragSurface;
        _dragSurface = null;
        try { shared.Dispose(); }
        finally { spare?.Dispose(); }
    }

    private readonly record struct CameraView(double Yaw, double Pitch, double Distance, double X, double Y, double Z, bool Moved, Size Size);

    private CameraView CaptureView() => new(_yaw, _pitch, _distance, _targetX, _targetY, _targetZ, _cameraMoved, RenderSize);

    private void BeginRunView()
    {
        _runStartView = CaptureView();
        _userViewDuringRun = false;
    }

    // 실행 중 시점을 바꾼 것이 사용자 조작(회전 · 이동 · 확대 · 맞춤 · 따라보기)이면 그대로 둔다. 자동으로 바뀐 시점만 실행 전 값으로 되돌린다.
    // 창 크기가 바뀌었고 실행 전 시점이 자동 맞춤이었으면 그 크기에서 실행 전 장면 범위로 다시 맞춘다.
    private void EndRunView()
    {
        if (_runStartView is not { } start) return;
        _runStartView = null;
        if (_userViewDuringRun || CaptureView() == start) return;
        if (!start.Moved && start.Size != RenderSize)
        {
            _cameraMoved = false;
            FitCamera(restRange: true);
        }
        else
        {
            (_yaw, _pitch, _distance, _targetX, _targetY, _targetZ, _cameraMoved) = (start.Yaw, start.Pitch, start.Distance, start.X, start.Y, start.Z, start.Moved);
        }
        _needsFit = false;
        RequestRender();
    }

    private void NoteUserView()
    {
        if (_runStartView is not null) _userViewDuringRun = true;
    }

    internal void ResetCamera()
    {
        NoteUserView();
        _cameraMoved = false;
        _yaw = DefaultYawDegrees;
        _pitch = DefaultPitchDegrees;
        FitCamera();
        RequestRender();
    }

    internal void OrbitBy(double deltaX, double deltaY)
    {
        NoteUserView();
        _cameraMoved = true;
        _yaw = ((_yaw + deltaX * 0.35) % 360 + 360) % 360;
        _pitch = Math.Clamp(_pitch - deltaY * 0.35, -80, 85);
        RequestRender();
    }

    internal void ZoomBy(int wheelDelta)
    {
        NoteUserView();
        _cameraMoved = true;
        if (UsesSimulationSelectionStyle)
        {
            SetSimulationZoom(SimulationZoom * Math.Pow(1.2, wheelDelta / 120d));
            return;
        }
        _distance = Math.Clamp(_distance * Math.Pow(0.9, wheelDelta / 120d), _fitRadius * 0.15, _fitRadius * 12);
        RequestRender();
    }

    internal double SimulationZoom => _simulationFitDistance > 0 && _distance > 0 ? _simulationFitDistance / _distance : 1;

    internal (double Zoom, Vector Pan) GetSimulationView()
    {
        var (x, y, z) = _simulationFitTarget;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        return (SimulationZoom, ProjectToScreen(x, z, y) is { } point ? point - center : default);
    }

    internal void SetSimulationView(double zoom, Vector pan)
    {
        NoteUserView();
        if (_simulationFitDistance <= 0) return;
        (_targetX, _targetY, _targetZ) = _simulationFitTarget;
        SetSimulationZoom(zoom);
        TranslateCamera(pan.X, pan.Y);
    }

    internal void SetSimulationZoom(double zoom)
    {
        NoteUserView();
        if (_simulationFitDistance <= 0) return;
        _cameraMoved = true;
        _distance = _simulationFitDistance / Math.Clamp(zoom, 0.4, 3);
        RequestRender();
    }

    internal void FitSimulationCamera(bool selectionOnly = false)
    {
        NoteUserView();
        _cameraMoved = false;
        SetCurrentValue(IsSelectionFollowingProperty, false);
        FitCamera(selectionOnly ? _selectedBounds : null);
        RequestRender();
    }

    internal void FitEquipmentCamera(bool selectionOnly)
    {
        NoteUserView();
        var selected = selectionOnly
            ? GetSelectedItems().Select(item => _model.GetPartBounds(item.Id)).OfType<Scene3DBounds>().ToArray()
            : [];
        Scene3DBounds? bounds = selected.Length == 0 ? null : new Scene3DBounds(
            selected.Min(box => box.MinX), selected.Min(box => box.MinY), selected.Min(box => box.MinZ),
            selected.Max(box => box.MaxX), selected.Max(box => box.MaxY), selected.Max(box => box.MaxZ));
        _cameraMoved = bounds.HasValue;
        FitCamera(bounds);
        RequestRender();
    }

    /// <summary>[3D 포커스 맞춤]: 한 유닛 장치(받침대 제외)를 감싸는 범위에 맞춘다. 장면에 그 유닛 장치가 없으면 false.</summary>
    internal bool FitEquipmentCameraToUnit(string unitId)
    {
        NoteUserView();
        var boxes = _model.Parts.Where(part => part.UnitId == unitId && part.Kind != LayoutItemKind.MachineFrame)
            .Select(part => _model.GetPartBounds(part.Id)).OfType<Scene3DBounds>().ToArray();
        if (boxes.Length == 0) return false;
        _cameraMoved = true;
        FitCamera(new Scene3DBounds(boxes.Min(box => box.MinX), boxes.Min(box => box.MinY), boxes.Min(box => box.MinZ),
            boxes.Max(box => box.MaxX), boxes.Max(box => box.MaxY), boxes.Max(box => box.MaxZ)));
        RequestRender();
        return true;
    }

    /// <summary>[이 공정 시점 기억]에 남길 궤도 값(yaw·pitch 도, 거리, 대상점 GL 좌표).</summary>
    internal (double Yaw, double Pitch, double Distance, double X, double Y, double Z) GetCameraView() => (_yaw, _pitch, _distance, _targetX, _targetY, _targetZ);

    internal bool HasMovedCamera => _cameraMoved;

    /// <summary>기억한 궤도 값을 그대로 쓴다. 크기 변경 때 다시 맞추지 않도록 사용자가 옮긴 시점으로 표시한다.</summary>
    internal void SetCameraView(double yaw, double pitch, double distance, double x, double y, double z, bool moved = true)
    {
        NoteUserView();
        _cameraMoved = moved;
        _needsFit = false;
        _yaw = (yaw % 360 + 360) % 360;
        _pitch = Math.Clamp(pitch, -80, 85);
        _distance = Math.Max(distance, 1);
        (_targetX, _targetY, _targetZ) = (x, y, z);
        RequestRender();
    }

    private static void OnLabelInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MachineScene3DViewport)d).RequestRender();

    private static void OnSceneInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        // 관찰 범위(항목 묶음)가 바뀌면 시점을 다시 맞춘다. 같은 묶음의 변경(컬렉션 알림)은 시점을 건드리지 않는다.
        if (e.Property == ItemsSourceProperty)
        {
            var items = (e.NewValue as IEnumerable<LayoutItem>)?.ToArray() ?? [];
            var sameScope = items.Length == viewport._scopeItems.Length && items.ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(viewport._scopeItems);
            viewport._scopeItems = items;
            // 실행 중 같은 장치 묶음을 다시 알린 것(범위 그대로)이면 시안처럼 굳힌 장면 범위 · 시점을 그대로 둔다.
            if (viewport._runStartView is null || !sameScope)
            {
                viewport._needsFit = true;
                viewport._cameraMoved = false;
                viewport._restModel = null; // 관찰 범위가 바뀌면 실행 전 범위도 새 범위로 다시 잡는다(실행 중이면 지금 장면).
                viewport.NoteUserView(); // 실행 중 범위를 바꾼 것(유닛 선택 등)은 실행이 끝나도 되돌리지 않는다.
            }
        }

        if (e.Property == SelectedItemProperty && e.NewValue is null) viewport.SetCurrentValue(IsSelectionFollowingProperty, false);
        if (!viewport.IsActive) return;
        if (e.Property == ItemsSourceProperty) viewport.ObserveCollection(e.NewValue as INotifyCollectionChanged);
        viewport.RebuildModel();
    }

    private static void OnSnapshotSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        if (!viewport.IsActive) return;
        viewport.ObserveSnapshots((SceneSnapshotStore?)e.NewValue);
        viewport.RebuildModel();
    }

    // 개요에서 장치 보기를 준비해도 렌더 대상과 구독은 화면이 보일 때만 만든다.
    private bool IsActive => IsLoaded && IsVisible;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        HookHostWindow();
        ObserveApplicationTheme();
        RefreshApplicationTheme();
        UpdateActive();
    }

    // 모드 변경(바탕색)은 앱 테마를 따르는 주 장면만 받는다. 색상 팔레트 변경은 모든 장면이 받는다: 선택 사각형(Ovl.teal-600) ·
    // 강조색(Accent.Primary)을 ResolveLabelBrushes에서 한 번 읽어 두므로, 팔레트가 바뀌면 다시 읽고 장면을 다시 그려야 한다.
    private void ObserveApplicationTheme()
    {
        OvlTheme.ModeChanged -= OnApplicationThemeChanged;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        if (!IsLoaded) return;
        if (UseApplicationTheme) OvlTheme.ModeChanged += OnApplicationThemeChanged;
        OvlTheme.PaletteChanged += OnPaletteChanged;
    }

    private void OnApplicationThemeChanged(object? sender, EventArgs e)
    {
        RefreshApplicationTheme();
        UpdateActive();
    }

    // 보이는 장면은 UpdateActive가 ResolveLabelBrushes(이름표 · 안내 요소를 새 색으로 다시 만듦)와 RebuildModel을 부른다.
    // 보이지 않는 장면은 UpdateActive가 바로 돌아가고, 다시 활성화될 때 ResolveLabelBrushes가 새 색을 읽는다.
    private void OnPaletteChanged(object? sender, EventArgs e) => UpdateActive();

    private void RefreshApplicationTheme()
    {
        if (!UseApplicationTheme) { _themeBackground = null; return; }
        var dark = OvlTheme.Applied == OvlThemeMode.Dark;
        var color = dark
            ? TryFindResource("Ovl.Color.bg") is Color value ? value : Color.FromRgb(0x0B, 0x12, 0x20)
            : Color.FromRgb(0xF0, 0xF3, 0xF7);
        _themeBackground = dark ? new Scene3DColor(color.R / 255f, color.G / 255f, color.B / 255f) : null;
        // Keep the overlay hittable even where it draws over empty scene pixels.
        Background = CreateFrozenBrush(_nativeDrawable is null ? color : Color.FromArgb(1, 0, 0, 0));
        if (UseApplicationTheme)
            foreach (var label in _labelVisuals.Values) label.Applied = false;
    }

    private void UpdateActive()
    {
        if (!IsActive)
        {
            if (_wasActive) _inputsWhenInactive = CaptureSceneInputs();
            _wasActive = false;
            _renderStale |= _frameRenderRequested;
            StopFrameRender();
            StopMotion();
            ObserveSnapshots(null);
            ObserveCollection(null);
            return;
        }

        var reactivated = !_wasActive;
        _wasActive = true;
        CancelGlRelease();
        var palette = CreatePalette() with { Background = _themeBackground };
        ResolveLabelBrushes();
        ObserveSnapshots(SnapshotSource);
        ObserveCollection(ItemsSource as INotifyCollectionChanged);
        var created = false;
        if (!_glReady && !IsFailed)
        {
            CreateGlContext();
            created = true;
        }
        // 작업 탭을 오갈 때(2026-12-05 탭 전환 측정): 문맥을 그대로 두었고 보이지 않는 동안 장면 입력이 바뀌지 않았으면
        // 모델을 다시 만들지 않는다. 마지막 프레임이 그대로 보이고, 다시 그리기는 크기 · 이름표 입력이 바뀐 경우에만 요청한다.
        if (reactivated && !created && !_modelStale && palette == _palette && _lastFrameTheme == OvlTheme.Applied
            && ReferenceEquals(SnapshotSource?.Latest, _lastSnapshot) && _inputsWhenInactive is { } before && before.SequenceEqual(CaptureSceneInputs(), ReferenceEqualityComparer.Instance))
        {
            UpdateMotion(SnapshotSource?.Latest);
            if (_renderStale || !HasPresentedFrame || RenderSize != _lastFrameSize) RequestRender();
            _renderStale = false;
            return;
        }

        _palette = palette;
        _modelStale = false;
        _renderStale = false;
        RebuildModel();
    }

    private static readonly object InputSeparator = new();

    // 모델을 만드는 목록 입력의 항목 참조. 같은 목록 객체의 내용이 보이지 않는 동안 바뀌었는지 가린다(속성 자체가 바뀐 것은 OnPropertyChanged가 잡는다).
    private object[] CaptureSceneInputs()
    {
        var inputs = new List<object>();
        foreach (var list in new System.Collections.IEnumerable?[] { ItemsSource, ReferenceUnitFrames, EquipmentAxes, EquipmentDevices, EquipmentTransferSources, EquipmentUnits })
        {
            if (list is not null) foreach (var item in list) if (item is not null) inputs.Add(item);
            inputs.Add(InputSeparator);
        }
        return [.. inputs];
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // 보이지 않는 동안 이 뷰포트의 입력 속성이 바뀌면, 다시 보일 때 모델을 다시 만든다.
        if (!_wasActive && e.Property.OwnerType == typeof(MachineScene3DViewport)) _modelStale = true;
    }

    // C1(2026-12-05 탭 전환 측정): 작업 탭을 바꾸면 이 뷰포트는 화면에서 떨어졌다가 다시 붙는다. 그때마다 GL 문맥을 새로 만들고
    // 모델을 다시 만들면 전환마다 15~65 ms(첫 그리기가 느린 경우 수백 ms)가 들었다. 그래서 Unloaded에서는 문맥 · 렌더 대상 · 마지막 프레임을
    // 두고, 붙지 않은 채 GlRetainTime이 지나거나 담고 있던 창이 닫히면 해제한다. 그동안 GPU 메모리(프레임 버퍼 하나)가 남는다.
    private static readonly TimeSpan GlRetainTime = TimeSpan.FromSeconds(60);
    private DispatcherTimer? _glReleaseTimer;
    private Window? _hostWindow;
    private bool _hostWindowClosed;
    private bool _wasActive;
    // 보이지 않는 동안 모델 입력(속성 · 스냅샷 공급원 · 표시 방식)이 바뀌었다. 처음에는 만들어야 하므로 true다.
    private bool _modelStale = true;
    // 보이지 않는 동안 다시 그리기 요청(이름표 입력 등)이 있었다.
    private bool _renderStale;
    private object[]? _inputsWhenInactive;
    private Size _lastFrameSize;
    private OvlThemeMode? _lastFrameTheme;

    private void HookHostWindow()
    {
        var window = Window.GetWindow((FrameworkElement?)_nativeDrawable ?? this);
        if (ReferenceEquals(window, _hostWindow))
        {
            if (window is not null)
            {
                window.LocationChanged -= OnHostWindowLocationChanged;
                window.LocationChanged += OnHostWindowLocationChanged;
            }
            return;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow.LocationChanged -= OnHostWindowLocationChanged;
        }
        _hostWindow = window;
        _hostWindowClosed = false;
        if (_hostWindow is not null)
        {
            _hostWindow.Closed += OnHostWindowClosed;
            _hostWindow.LocationChanged += OnHostWindowLocationChanged;
        }
    }

    private void OnHostWindowLocationChanged(object? sender, EventArgs e)
    {
        if (_sharedSurface is { } shared && PresentationSource.FromVisual(this) is HwndSource source
            && shared.Monitor != Scene3DSharedSurface.MonitorFor(source.Handle)) RequestRender();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RequestRender();
    }

    private void OnHostWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Closed -= OnHostWindowClosed;
            window.LocationChanged -= OnHostWindowLocationChanged;
        }
        if (ReferenceEquals(sender, _hostWindow)) _hostWindow = null;
        _hostWindowClosed = true;
        // 창이 닫히면 문맥을 바로 놓는다. 아직 붙어 있으면 뒤따르는 Unloaded에서 놓고, Unloaded가 오지 않는 종료 경로도 한 번 더 확인한다.
        if (!IsLoaded) ReleaseGlContext();
        else if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_hostWindowClosed && (!IsLoaded || PresentationSource.FromVisual(this) is null or { IsDisposed: true })) ReleaseGlContext();
            }));
    }

    private void ScheduleGlRelease()
    {
        if (_gl is null) return;
        if (_hostWindowClosed || Dispatcher.HasShutdownStarted)
        {
            ReleaseGlContext();
            return;
        }
        _glReleaseTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = GlRetainTime };
        _glReleaseTimer.Tick -= OnGlReleaseTimer;
        _glReleaseTimer.Tick += OnGlReleaseTimer;
        _glReleaseTimer.Stop();
        _glReleaseTimer.Start();
    }

    private void CancelGlRelease() => _glReleaseTimer?.Stop();

    private void OnGlReleaseTimer(object? sender, EventArgs e)
    {
        CancelGlRelease();
        if (!IsLoaded) ReleaseGlContext();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        OvlTheme.ModeChanged -= OnApplicationThemeChanged;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        if (_hostWindow is not null) _hostWindow.LocationChanged -= OnHostWindowLocationChanged;
        if (_wasActive) _inputsWhenInactive = CaptureSceneInputs();
        _wasActive = false;
        // 정적 CompositionTarget.Rendering이 떨어진 뷰포트를 붙잡지 않게 바로 푼다.
        _renderStale |= _frameRenderRequested;
        StopFrameRender();
        StopMotion();
        ObserveSnapshots(null);
        ObserveCollection(null);
        ScheduleGlRelease();
    }

    private void ReleaseGlContext()
    {
        CancelGlRelease();
        var gl = _gl;
        if (gl is null) return;
        // 다시 붙을 때 문맥을 새로 만들므로 모델도 다시 만든다.
        _modelStale = true;
        StopFrameRender();
        _gl = null;
        _glReady = false;
        Children.Remove(_frame);
        Children.Remove(_guideCanvas);
        Children.Remove(_labelCanvas);
        Children.Remove(_pickLayer);
        Children.Remove(_armCanvas);
        _frame.Source = null;
        _frameBitmap = null;
        var target = _target;
        var pipeline = _pipeline;
        _target = null;
        _pipeline = null;

        try { Scene3DGlSupport.MakeCurrent(gl); }
        catch (Exception error) { new ConsoleLogger().Log($"[Scene3D] context activation during release failed: {error.Message}"); }
        try { ReleaseSharedSurface(); }
        catch (Exception error) { new ConsoleLogger().Log($"[Scene3D] shared surface release failed: {error.Message}"); }

        if (Scene3DGlSupport.Release(gl, target, pipeline) is { } failure)
            new ConsoleLogger().Log($"[Scene3D] context release failed: {failure}");
    }

    // The large line map has no drawable yet. Prepare only context-bound resources for its first unit.
    internal void PrepareUnitView()
    {
        if (!IsLoaded || IsVisible || _gl is not null || IsFailed || _nativeDrawable is not null || _hostWindowClosed) return;
        try
        {
            _gl = Scene3DGlSupport.CreateCoreContext(out var renderer);
            GlRenderer = renderer;
            _pipeline = new Scene3DGl4Pipeline(_gl);
        }
        catch (Exception error)
        {
            // A later visible activation must still get the normal initialization and fallback path.
            ReleaseGlContext();
            new ConsoleLogger().Log($"[Scene3D] Unit preview preparation skipped: {error.Message}");
        }
    }

    private void CreateGlContext()
    {
        try
        {
            if (_nativeDrawable is { ChildHandle: 0 }) return;
            if (_gl is null)
            {
                _gl = Scene3DGlSupport.CreateCoreContext(out var renderer, _nativeDrawable?.ChildHandle ?? 0);
                _nativeDrawable?.ConfigureSwap();
                GlRenderer = renderer;
            }
            _glReady = true;
            Children.Insert(0, _frame);
            Children.Insert(1, _guideCanvas);
            Children.Insert(2, _labelCanvas);
            Children.Insert(3, _pickLayer);
            Children.Insert(4, _armCanvas);
        }
        catch (Exception exception)
        {
            Fail("CreateContext", exception);
        }
    }

    private void Fail(string stage, Exception exception)
    {
        if (IsFailed) return;
        if (_nativeDrawable is not null)
        {
            _nativePresentationFailed = true;
            StopFrameRender();
            new ConsoleLogger().Log($"[Scene3D] native {stage} failed; falling back to WPF GPU presentation: {exception}");
            NativeDrawableFailed?.Invoke(this, EventArgs.Empty);
            return;
        }
        IsFailed = true;
        StopFrameRender();
        new ConsoleLogger().Log($"[Scene3D] {stage} failed: {exception}");
        void Show()
        {
            _frame.Visibility = Visibility.Collapsed;
            _fallbackPanel.Visibility = Visibility.Visible;
        }

        // OpenGLDraw 안에서 호출될 수 있어 시각 트리 변경은 한 박자 뒤에 한다.
        _ = Dispatcher.BeginInvoke(Show, DispatcherPriority.Render);
    }

    private void ObserveCollection(INotifyCollectionChanged? collection)
    {
        if (_observedCollection is not null) _observedCollection.CollectionChanged -= OnCollectionChanged;
        _observedCollection = collection;
        if (collection is not null) collection.CollectionChanged += OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildModel();

    private void ObserveSnapshots(SceneSnapshotStore? source)
    {
        if (_observedSnapshots is not null) _observedSnapshots.SnapshotPublished -= OnSnapshotPublished;
        _observedSnapshots = source;
        if (source is not null) source.SnapshotPublished += OnSnapshotPublished;
    }

    // 게시 스레드는 UI 스레드가 아닐 수 있다. 최신 하나만 UI 스레드에서 읽도록 합친다(MachineSceneViewport와 같은 방식).
    private void OnSnapshotPublished(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Interlocked.Exchange(ref _snapshotQueued, 1) != 0) return;
        try
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                Interlocked.Exchange(ref _snapshotQueued, 0);
                if (IsActive && !ReferenceEquals(SnapshotSource?.Latest, _lastSnapshot)) RebuildModel();
            }, DispatcherPriority.Render);
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _snapshotQueued, 0);
        }
    }

    private void RebuildModel()
    {
        var snapshot = SnapshotSource?.Latest;
        _lastSnapshot = snapshot;
        var selectedId = SelectedItem?.Id;
        var transferSources = UseEquipmentPresentation && !UsesSimulationSelectionStyle ? EquipmentTransferSources : null;
        _model = Scene3DModelBuilder.BuildWithTransferSources(ItemsSource, ReferenceUnitFrames, snapshot, transferSources,
            _palette, EquipmentAxes, EquipmentDevices, selectedId, EquipmentUnits, viewerDetails: UsesSimulationSelectionStyle || UseEquipmentPresentation, showRegions: AreRegionsVisible,
            productRunNumber: ProductRunNumber, isDesignMode: IsDesignMode);
        _selectedBounds = selectedId is null ? null : _model.GetPartBounds(selectedId);
        if (ActiveObservedSequenceRunId is null) _restModel = _model;
        if (_needsFit && _model.Shapes.Count > 0)
        {
            _needsFit = false;
            FitCamera(restRange: ActiveObservedSequenceRunId is not null);
        }

        UpdateMotion(snapshot);
        ApplyFollowing(snapshot);
        if (IsSelectionFollowing) CenterTargetOnSelection();
        RequestRender();
    }

    // 스냅샷마다: 일시정지 반영, 직전 스냅샷과 비교해 일회성 모션 추가(이벤트 감지는 2D와 같은 SceneMotionEvents), 시계 요청 갱신.
    private void UpdateMotion(SimulationSnapshot? snapshot)
    {
        if (IsArchivedEventScene) return;
        SceneMotionClock.IsPaused = snapshot?.RunMode == OpenVisionLab.Machine.Simulation.Engine.SimulationRunMode.Paused;
        var previous = _motionPrevSnapshot;
        _motionPrevSnapshot = snapshot;
        if (OvlMotion.IsReduced) _oneShots.Clear();
        else
        {
            var now = SceneMotionClock.Seconds;
            foreach (var motion in SceneMotionEvents.Detect(previous, snapshot))
            {
                if (motion.IsFlash)
                {
                    var cameraPart = ItemsSource?.FirstOrDefault(item => item.Kind == LayoutItemKind.Camera && item.BehaviorBindingId == motion.Key);
                    if (cameraPart is not null) AddOneShot(new OneShotMotion(true, cameraPart.Id, 0, 0, 0, 0, now));
                }
                else if (_model.GetPartBounds(motion.Key) is { } bounds)
                    AddOneShot(new OneShotMotion(false, motion.Key, bounds.CenterX, bounds.CenterY, bounds.MinZ + 0.5, Math.Max(12, Math.Max(bounds.MaxX - bounds.MinX, bounds.MaxY - bounds.MinY) * 0.4), now));
            }
        }

        SyncMotionClock();
    }

    private void AddOneShot(OneShotMotion motion)
    {
        if (_oneShots.Count >= SceneMotionClock.MaxOneShotMotions) _oneShots.RemoveAt(0);
        _oneShots.Add(motion);
    }

    // 시안 r42-scene-fx(.r42-drop): 작업물 등장 1회 260ms 스프링 cubic-bezier(.34,1.56,.64,1), 불투명도 .25→1, 위 18px→0(2D와 같은 곡선).
    private const double SceneFxSeconds = 0.26d;
    private const double SceneFxDropPixels = 18d;

    // 화면 18 px 위에 해당하는 고도(mm). 직교 투영이라 고도 1 mm는 화면에서 높이 · 반높이 비율 × cos(pitch) px로 보인다. 보기가 바뀌어도 화면에서는 늘 18 px만큼 떨어진다.
    private double DropLiftMillimeters(in CameraFrame camera)
    {
        var pixelsPerMm = ActualHeight / 2 / camera.HalfV * camera.UpY;
        return double.IsFinite(pixelsPerMm) && pixelsPerMm > 1e-6 ? SceneFxDropPixels / pixelsPerMm : SceneFxDropPixels;
    }

    // 착지 파동(!IsFlash)과 같은 시작 시각을 쓴다. lift는 위로 띄울 고도(mm, dropMillimeters × (1 − 곡선 값))다.
    private bool TryGetSceneFx(string partId, double now, double dropMillimeters, out double opacity, out double lift)
    {
        opacity = 1d;
        lift = 0d;
        if (OvlMotion.IsReduced) return false;
        for (var index = _oneShots.Count - 1; index >= 0; index--)
        {
            var motion = _oneShots[index];
            if (motion.IsFlash || motion.PartId != partId) continue;
            var t = (now - motion.StartSeconds) / SceneFxSeconds;
            if (t < 0d || t >= 1d) return false;
            var eased = MachineSceneViewport.CubicBezierY(0.34d, 1.56d, 0.64d, 1d, t);
            opacity = Math.Clamp(0.25d + 0.75d * eased, 0d, 1d);
            lift = dropMillimeters * (1d - eased);
            return true;
        }

        return false;
    }

    // 움직이는 것(켜진 컨베이어 · 감지 중 센서 · 살아 있는 일회성)이 있을 때만 시계를 잡는다. 없으면 CPU를 쓰지 않도록 놓는다.
    private void SyncMotionClock()
    {
        var need = !IsArchivedEventScene && IsLoaded && !OvlMotion.IsReduced && (_model.Motions.Count > 0 || _oneShots.Count > 0 || IsPulseRunning);
        if (need == _motionClockHeld) return;
        _motionClockHeld = need;
        if (need) SceneMotionClock.Acquire(OnMotionTick);
        else SceneMotionClock.Release(OnMotionTick);
    }

    // 틱은 모델을 다시 만들지 않고 만료한 일회성 모션만 치운 뒤 다시 그리기를 요청한다(이미 대기 중이면 합쳐진다). 마지막 프레임을 그린 뒤에 시계를 놓는다.
    private void OnMotionTick(object? sender, EventArgs e)
    {
        var now = SceneMotionClock.Seconds;
        _oneShots.RemoveAll(motion => now - motion.StartSeconds >= SceneMotionClock.OneShotSeconds(motion.IsFlash));
        RequestRender(refreshOverlays: _nativeDrawable is null || !IsLiveSimulationScene);
        SyncMotionClock();
    }

    private void StopMotion()
    {
        ObservedSequenceConnectionOverlay.Stop(this);
        _oneShots.Clear();
        _pulseStartSeconds = null;
        _motionPrevSnapshot = null;
        if (!_motionClockHeld) return;
        _motionClockHeld = false;
        SceneMotionClock.Release(OnMotionTick);
    }

    private static void OnSelectionFollowingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        if (e.NewValue is true && viewport.SelectedItem is null) viewport.SetCurrentValue(IsSelectionFollowingProperty, false);
        else if (e.NewValue is true && viewport.IsActive && viewport.CenterTargetOnSelection()) viewport.RequestRender();
    }

    /// <summary>선택 부품을 화면 가운데로 보낸다(궤도 대상점만 옮기고 yaw·pitch·거리는 그대로). 선택 부품 범위가 없으면 false.</summary>
    internal bool CenterOnSelection()
    {
        if (!CenterTargetOnSelection()) return false;
        RequestRender();
        return true;
    }

    private bool CenterTargetOnSelection()
    {
        NoteUserView();
        if (_selectedBounds is not { } box) return false;
        _cameraMoved = true;
        (_targetX, _targetY, _targetZ) = (box.CenterX, box.CenterZ, box.CenterY);
        return true;
    }

    private static void OnFollowInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)d;
        if (!viewport.IsActive) return;
        if (viewport.ApplyFollowing(viewport.SnapshotSource?.Latest) || e.Property == ObservationUnitIdProperty) viewport.RequestRender();
    }

    /// <summary>궤도 대상점(레이아웃 X, Y, 고도).</summary>
    internal (double X, double Y, double Z) OrbitTarget => (_targetX, _targetZ, _targetY);

    // shortcut: VP:1240-1262 따라보기 대상 규칙 복사본(GetFollowExecution, ApplyFollowing). 2D 규칙이 공용으로 나오면 그것을 부른다.
    // 실행 중이고 관찰 유닛인 실행의 현재 단계 부품(없거나 BranchInspection이면 관찰 유닛의 있는 작업물) 범위 가운데로 대상점만 옮긴다(yaw·pitch·거리 그대로).
    // 사용자가 끌어 이동해도 다음 스냅샷에서 다시 대상으로 간다.
    private bool ApplyFollowing(SimulationSnapshot? snapshot)
    {
        if (!IsFollowing || snapshot is null || ObservationUnitId is null) return false;
        var execution = snapshot.Sequences.FirstOrDefault(candidate => candidate.Status == SequenceExecutionStatus.Running
            && (candidate.UnitId ?? SequenceDefinitions?.FirstOrDefault(sequence => sequence.Id == candidate.SequenceId)?.UnitId) == ObservationUnitId);
        if (execution is null) return false;
        var sequenceId = execution.ActiveSequenceId ?? execution.SequenceId;
        var step = SequenceDefinitions?.FirstOrDefault(sequence => sequence.Id == sequenceId)?.Steps.FirstOrDefault(candidate => candidate.Id == execution.CurrentStepId);
        var targetId = step?.WorkpieceComponentId ?? step?.TargetId;
        Scene3DBounds? target = null;
        if (step?.Action != SequenceStepAction.BranchInspection && !string.IsNullOrEmpty(targetId))
        {
            var partId = _model.Parts.FirstOrDefault(part => part.Id == targetId)?.Id ?? ItemsSource?.FirstOrDefault(item => item.BehaviorBindingId == targetId)?.Id;
            target = partId is null ? null : _model.GetPartBounds(partId);
        }

        target ??= _model.Parts.Where(part => part.UnitId == ObservationUnitId && part.Kind == LayoutItemKind.Workpiece
            && snapshot.LayoutComponents.FirstOrDefault(component => component.Id == part.Id)?.IsWorkpiecePresent != false).Select(part => _model.GetPartBounds(part.Id)).FirstOrDefault(bounds => bounds is not null);
        if (target is not { } box) return false;
        NoteUserView(); // 따라보기는 사용자가 켠 것이라 실행이 끝나도 따라간 시점을 되돌리지 않는다.
        (_targetX, _targetY, _targetZ) = (box.CenterX, box.CenterZ, box.CenterY);
        return true;
    }

    // 기존 사선 뷰와 같은 브러시 키(MachineSceneViewport.SceneRenderResources)를 읽는다. 못 찾으면 Scene3DPalette.Default의 색을 쓴다.
    private Scene3DPalette CreatePalette()
    {
        var fallback = Scene3DPalette.Default;
        Scene3DColor Read(string key, Scene3DColor defaultColor) => TryFindResource(key) is SolidColorBrush brush
            ? new Scene3DColor(brush.Color.R / 255f, brush.Color.G / 255f, brush.Color.B / 255f)
            : defaultColor;

        var raised = Read("Surface.Raised", fallback.Workpiece);
        return new Scene3DPalette(
            Read("Scene.Component.Frame", fallback.Frame), Read("Scene.Component.FrameSupport", fallback.FrameSupport),
            Read("Scene.Component.Axis", fallback.Axis), Read("Scene.Component.Cylinder", fallback.Cylinder),
            Read("Scene.Component.Sensor", fallback.Sensor), Read("Scene.Component.DigitalIo", fallback.DigitalIo),
            Read("Scene.Component.Camera", fallback.Camera), Read("Scene.Component.ConveyorBase", fallback.ConveyorBase),
            // 판정 전 제품 색은 범례 견본과 같은 키(Ovl.x-product-pending)를 읽는다.
            Read("Scene.Component.ConveyorRoller", fallback.ConveyorRoller), Read("Ovl.x-product-pending", fallback.Workpiece), raised,
            Read("State.Running", fallback.On), Read("State.Fault", fallback.Fault))
        {
            Floor = Read("Ovl.scene-floor", fallback.Floor),
            FloorGrid = Read("Ovl.scene-grid", fallback.FloorGrid)
        };
    }

    // 장치 도형 모서리(바닥판 · 바닥 격자 제외)만으로 맞춘다: 화면 중앙에 오도록 대상점을 투영 범위의 가운데로 옮기고, 모든 모서리가 영역의 FitFill 안에 들어오는 거리를 구한다.
    // 맞춤 사각형을 화면 픽셀로 잡는다: 위 = 보이는 머리말·도구줄·제목/안내 문구 카드(IdentityOverlayElement) 아래 끝 중 큰 값 + 8, 아래 = 보이는 바닥 영역 위 끝 - 8(없으면 높이 - 8), 좌우 8 px.
    // 요소를 하나도 못 읽거나 사각형이 너무 작으면 상수 기준을 쓴다. 영역 비율·가운데는 NDC(-1..1)로 돌려준다.
    private (double FillX, double FillY, double CenterX, double CenterY) GetFitFrame()
    {
        var fallback = (FitFillX, FitFillY, 0d, FitCenterY);
        if (ActualWidth < 2 || ActualHeight < 2) return fallback;
        double top = FitMargin, bottom = ActualHeight - FitMargin;
        var read = false;
        foreach (var element in new[] { LabelHeaderElement, UsesSimulationSelectionStyle ? null : LabelToolbarElement, IdentityOverlayElement })
        {
            if (TryGetElementBounds(element) is not { } bounds) continue;
            (top, read) = (Math.Max(top, bounds.Bottom + FitMargin), true);
        }

        if (TryGetElementBounds(LabelFooterElement) is { } footer) (bottom, read) = (footer.Top - FitMargin, true);
        double left = FitMargin, right = ActualWidth - FitMargin;
        if (!read || right - left < 50 || bottom - top < 50) return fallback;
        return ((right - left) / ActualWidth, (bottom - top) / ActualHeight, (left + right) / ActualWidth - 1, 1 - (top + bottom) / ActualHeight);
    }

    // 같은 2560×1392 장면의 컨베이어 폭 929→1120 px: 1.8×929/1120 ≈ 1.5.
    private const double SimulationViewDistanceFactor = 1.5;
    private const double PreviewViewDistanceFactor = 1.8;
    private const double EquipmentViewDistanceFactor = 1.15;
    private const double EquipmentSelectionFitMaxZoom = 3;

    private void FitCamera(Scene3DBounds? selected = null, bool restRange = false)
    {
        var (fitFillX, fitFillY, fitCenterX, fitCenterY) = GetFitFrame();
        // restRange: 실행 중 자동 맞춤(크기 변경 · 범위 변경 뒤 맞춤)과 실행이 끝나 되돌릴 때는 실행 전 장면(_restModel) 범위를 쓴다. 실행 중 제품 · 축 위치는 범위에 넣지 않는다.
        // 사용자가 누른 맞춤(F · [맞춤] · Home)은 지금 장면으로 맞춘다.
        var source = restRange && _restModel is { Shapes.Count: > 0 } rest ? rest : _model;
        // 장치 도형 모서리만으로 맞춘다(바닥판 · 바닥 격자는 잘려도 된다).
        var corners = selected is { } box
            ? (from x in new[] { box.MinX, box.MaxX }
               from y in new[] { box.MinY, box.MaxY }
               from z in new[] { box.MinZ, box.MaxZ }
               select (X: x, Y: y, Z: z)).ToArray()
            : source.FitCorners;
        var bounds = corners.Count == 0 ? source.Bounds : new Scene3DBounds(corners.Min(point => point.X), corners.Min(point => point.Y), corners.Min(point => point.Z), corners.Max(point => point.X), corners.Max(point => point.Y), corners.Max(point => point.Z));
        _fitRadius = bounds.Radius;
        var aspect = ActualHeight >= 2 ? Math.Max(0.2, ActualWidth / ActualHeight) : 1.6;
        var tanVertical = Math.Tan(FieldOfViewDegrees * Math.PI / 360);
        var (sinYaw, cosYaw, sinPitch, cosPitch) = (Math.Sin(_yaw * Math.PI / 180), Math.Cos(_yaw * Math.PI / 180), Math.Sin(_pitch * Math.PI / 180), Math.Cos(_pitch * Math.PI / 180));
        // 레이아웃 (X, Y, 고도)는 GL (X, 고도, Y)로 놓는다. 화면 오른쪽·위쪽·눈 쪽 단위 벡터는 GL 좌표다.
        var (rightX, rightZ) = (cosYaw, -sinYaw);
        var (upX, upY, upZ) = (-sinYaw * sinPitch, cosPitch, -cosYaw * sinPitch);
        (_targetX, _targetY, _targetZ) = (bounds.CenterX, bounds.CenterZ, bounds.CenterY);
        _distance = Math.Max(_fitRadius * 4, 1);
        if (selected is null) (_simulationFitDistance, _simulationFitTarget) = (_distance, (_targetX, _targetY, _targetZ));
        if (corners.Count == 0) return;
        // 직교 투영이라 화면 범위는 거리와 무관하다. 모서리의 화면축 성분(mm) 범위가 맞춤 사각형 [center - fill, center + fill] (ndc)에 들어가는 반높이 H를 닫힌 식으로 구한다.
        double minRight = double.MaxValue, maxRight = double.MinValue, minUp = double.MaxValue, maxUp = double.MinValue;
        foreach (var (x, y, z) in corners)
        {
            double dx = x - _targetX, dy = z - _targetY, dz = y - _targetZ;
            var right = dx * rightX + dz * rightZ;
            var up = dx * upX + dy * upY + dz * upZ;
            minRight = Math.Min(minRight, right);
            maxRight = Math.Max(maxRight, right);
            minUp = Math.Min(minUp, up);
            maxUp = Math.Max(maxUp, up);
        }

        var halfHeight = Math.Max((maxUp - minUp) / (2 * fitFillY), (maxRight - minRight) / (2 * fitFillX * aspect));
        if (UseEquipmentPresentation && selected.HasValue)
            halfHeight = Math.Max(halfHeight, _simulationFitDistance * tanVertical / (EquipmentViewDistanceFactor * EquipmentSelectionFitMaxZoom));
        // 범위 가운데가 사각형 가운데(오른쪽 center * H * aspect, 위쪽 center * H)에 오도록 대상점을 화면 평면에서 옮긴다.
        double shiftRight = (minRight + maxRight) / 2 - fitCenterX * halfHeight * aspect, shiftUp = (minUp + maxUp) / 2 - fitCenterY * halfHeight;
        _targetX += rightX * shiftRight + upX * shiftUp;
        _targetY += upY * shiftUp;
        _targetZ += rightZ * shiftRight + upZ * shiftUp;
        _distance = Math.Max(halfHeight / tanVertical, _fitRadius * 0.5);
        // 시안 기본 보기는 장치 도형을 프레임에 꽉 채우지 않고 여백을 둔다(out9 그림 차이). 직교 범위 여유값이다.
        _distance *= UseEquipmentPresentation ? EquipmentViewDistanceFactor : UsesSimulationSelectionStyle ? SimulationViewDistanceFactor : PreviewViewDistanceFactor;
        if (selected is null)
        {
            if (UsesSimulationSelectionStyle) KeepSimulationGeometryInView(source);
            (_simulationFitDistance, _simulationFitTarget) = (_distance, (_targetX, _targetY, _targetZ));
        }
    }

    private void KeepSimulationGeometryInView(Scene3DModel source)
    {
        if (ActualWidth <= 2 * FitMargin || ActualHeight <= 2 * FitMargin || source.VisibleFitCorners.Count == 0) return;
        var camera = GetCameraFrame();
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
        foreach (var (x, y, z) in source.VisibleFitCorners)
        {
            double dx = x - _targetX, dy = z - _targetY, dz = y - _targetZ;
            var alongRight = dx * camera.RightX + dz * camera.RightZ;
            var alongUp = dx * camera.UpX + dy * camera.UpY + dz * camera.UpZ;
            (left, right) = (Math.Min(left, alongRight), Math.Max(right, alongRight));
            (bottom, top) = (Math.Min(bottom, alongUp), Math.Max(top, alongUp));
        }

        // Keep the usual scale and composition when they fit. Include the machine frame
        // and physical supports in the clipping limit even if they did not set the preferred fit.
        var halfWidth = camera.HalfH * (1 - 2 * FitMargin / ActualWidth);
        var halfHeight = camera.HalfV * (1 - 2 * FitMargin / ActualHeight);
        var scale = Math.Max(1, Math.Max((right - left) / (2 * halfWidth), (top - bottom) / (2 * halfHeight)));
        _distance *= scale;
        var shiftRight = Math.Max(right - halfWidth * scale, Math.Min(0, left + halfWidth * scale));
        var shiftUp = Math.Max(top - halfHeight * scale, Math.Min(0, bottom + halfHeight * scale));
        _targetX += camera.RightX * shiftRight + camera.UpX * shiftUp;
        _targetY += camera.UpY * shiftUp;
        _targetZ += camera.RightZ * shiftRight + camera.UpZ * shiftUp;
    }

    // 시점 · 모델 · 이름표 · 모션 변경은 한 작업으로 합친다. 공유 표면이 잠겨 있으면 입력에 차례를 넘겨 다시 시도한다.
    private static readonly TimeSpan CopyWaitLimit = TimeSpan.FromSeconds(1);
    private long _copyWaitStarted;

    private bool IsLiveSimulationScene => UsesSimulationSelectionStyle
        && _lastSnapshot is SimulationSnapshot { RunMode: SimulationRunMode.RealTime };

    private void RequestRender() => RequestRender(refreshOverlays: true);

    private void RequestRender(bool refreshOverlays)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            try
            {
                _ = Dispatcher.BeginInvoke(new Action(() => RequestRender(refreshOverlays)), DispatcherPriority.Render);
            }
            catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
            }
            return;
        }

        // 보이지 않는 동안의 요청은 그릴 수 없으므로 다시 보일 때 한 번 그린다(UpdateActive).
        if (!IsActive)
        {
            _renderStale = true;
            return;
        }
        if (IsFailed || Dispatcher.HasShutdownStarted) return;
        _overlaysDirty |= refreshOverlays;
        _frameRenderRequested = true;
        if (_renderPosted || _frameRenderHooked || _sharedSurface?.Image.IsFrontBufferAvailable == false) return;
        _copyWaitStarted = 0;
        // Give already queued pointer input a turn before updating the native drawable.
        var priority = !IsLiveSimulationScene ? DispatcherPriority.Render
            : _nativeDrawable is not null ? DispatcherPriority.Background : DispatcherPriority.Input;
        PostPendingRender(priority);
    }

    private void PostPendingRender(DispatcherPriority priority)
    {
        _renderPosted = true;
        try
        {
            _ = Dispatcher.InvokeAsync(RenderPending, priority);
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            _renderPosted = false;
        }
    }

    private void RenderPending()
    {
        _renderPosted = false;
        if (!_frameRenderRequested || _frameRenderHooked) return;
        if (_sharedSurface?.Image.IsFrontBufferAvailable == false) return;
        // 그릴 수 없는 상태(숨김 · 크기 0 · GL 없음)의 요청은 예전처럼 버린다. 다시 보일 때 UpdateActive가 요청한다.
        if (!CanRender)
        {
            _frameRenderRequested = false;
            return;
        }

        if (TryRender(_copyWaitStarted == 0 ? NoWait : CopyWaitSlice) || !_frameRenderRequested)
        {
            _copyWaitStarted = 0;
            return;
        }

        if (_copyWaitStarted == 0) _copyWaitStarted = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_copyWaitStarted) < CopyWaitLimit)
        {
            PostPendingRender(DispatcherPriority.Background);
            return;
        }

        HookFrameRender();
    }

    private void HookFrameRender()
    {
        _frameRenderHooked = true;
        CompositionTarget.Rendering += OnFrameRendering;
    }

    private void OnFrameRendering(object? sender, EventArgs e)
    {
        if (_sharedSurface?.Image.IsFrontBufferAvailable == false)
        {
            StopFrameRender();
            return;
        }
        if (_frameRenderRequested && CanRender) TryRender(NoWait);
        else _frameRenderRequested = false;
        if (_frameRenderRequested) return;
        _copyWaitStarted = 0;
        StopFrameRender();
    }

    // 걸어 둔 요청을 버린다. 이미 올린 RenderPending 작업은 요청이 없으면 아무것도 하지 않는다.
    private void StopFrameRender()
    {
        _frameRenderRequested = false;
        if (!_frameRenderHooked) return;
        _frameRenderHooked = false;
        CompositionTarget.Rendering -= OnFrameRendering;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (UsesSimulationSelectionStyle && e.ChangedButton != MouseButton.Left) return;
        if (!UsesSimulationSelectionStyle && e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && !IsTargetHit(e.GetPosition(this)))
        {
            ResetCamera();
            return;
        }

        if (_dragButton is not null) return;
        // 장면에서 고르기 중인 왼쪽 클릭은 세션이 받는다(카메라 궤도 · 선택 · 끌기로 넘기지 않는다).
        if (e.ChangedButton == MouseButton.Left && TryHandlePickClick(e.GetPosition(this)))
        {
            e.Handled = true;
            return;
        }

        PressButton(e.ChangedButton, e.GetPosition(this));
        if (_dragButton is not null && !CaptureMouse()) CancelTargetDrag();
    }

    // 2D MachineSceneViewport.OnKeyDown과 같은 키: Alt+방향 궤도 회전, Ctrl+방향 화면 이동, F 맞춤(맞춤 단추와 같이 ResetCamera), Home 기본 시점.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && HandleEscape()) e.Handled = true;
        if (e.Handled || !IsKeyboardFocused || _dragButton is not null) return;
        if (HandleTargetKey(e.Key, Keyboard.Modifiers)
            || HandleCameraKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)
            || RequestKeyboardMove(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    private bool HandleTargetKey(Key key, ModifierKeys modifiers)
    {
        if (ActiveTravel is null || TeachingTarget is not { } target || (modifiers & ~ModifierKeys.Shift) != 0) return false;
        if (key == Key.Enter && _keyboardTarget is not null)
        {
            _keyboardTarget = null;
            return true;
        }

        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return false;
        // 목표 입력이 잘못되어도 방향키가 장비 배치 이동으로 넘어가면 안 된다.
        var original = _keyboardTarget is { } prior && prior.Last == target.AxisTargetPositionText
            ? prior.Original : target.AxisTargetPositionText;
        double step = modifiers == ModifierKeys.Shift ? 1 : 0.1;
        if (target.TryNudgeTarget(key is Key.Left or Key.Down ? -step : step))
            _keyboardTarget = (original, target.AxisTargetPositionText);
        return true;
    }

    internal bool HandleCameraKey(Key key, ModifierKeys modifiers)
    {
        if (!UsesSimulationSelectionStyle && modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            OrbitBy(key switch { Key.Left => -60, Key.Right => 60, _ => 0 }, key switch { Key.Up => -40, Key.Down => 40, _ => 0 });
            return true;
        }

        if (!UsesSimulationSelectionStyle && modifiers == ModifierKeys.Control && key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            PanBy(key switch { Key.Left => -30, Key.Right => 30, _ => 0 }, key switch { Key.Up => -30, Key.Down => 30, _ => 0 });
            return true;
        }

        if (modifiers != ModifierKeys.None || key is not (Key.F or Key.Home)) return false;
        if (key == Key.Home) ResetCamera();
        else if (UsesSimulationSelectionStyle) FitSimulationCamera(selectionOnly: true);
        else if (UseEquipmentPresentation) FitEquipmentCamera(selectionOnly: true);
        else ResetCamera();
        return true;
    }

    private bool RequestKeyboardMove(Key key, ModifierKeys modifiers)
    {
        if (UsesSimulationSelectionStyle || !IsDesignMode || !IsPlacementMoveEnabled || MoveRequested is null
            || SelectedItem?.IsSelected != true || SelectedItem.Component is null
            || (modifiers & ~ModifierKeys.Shift) != ModifierKeys.None) return false;

        var screen = key switch
        {
            Key.Left => new Vector(-1, 0),
            Key.Right => new Vector(1, 0),
            Key.Up => new Vector(0, -1),
            Key.Down => new Vector(0, 1),
            _ => default
        };
        if (screen == default) return false;
        var (x, y, z) = OrbitTarget;
        if (ProjectToScreen(x, y, z) is not { } origin
            || ProjectToScreen(x + 1, y, z) is not { } xPoint
            || ProjectToScreen(x, y + 1, z) is not { } yPoint) return false;
        var xAxis = xPoint - origin;
        var yAxis = yPoint - origin;
        var (axisX, axisY) = SceneViewportInteractionWorkflow.ResolveArrowAxis(screen.X, screen.Y, (xAxis.X, xAxis.Y), (yAxis.X, yAxis.Y));
        var multiplier = (modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
        MoveRequested.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.MoveBy, new Vector(axisX * multiplier, axisY * multiplier)));
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        MoveMouse(e.GetPosition(this), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        if (_dragButton is null)
        {
            UpdateTransformHandleHover(e.GetPosition(this));
            UpdateHoverToolTip(e.GetPosition(this));
        }
    }

    // R5Z64: I/O 점 블록(DigitalIo)에 올리면 "신호 점을 묶은 장치" 풀이를 보인다. I/O 장치가 없으면 광선 검사를 하지 않는다.
    private void UpdateHoverToolTip(Point point)
    {
        string? text = null;
        if (PickSession is { } session) text = session.Preview(PickTarget(session, point));
        else if (IsTargetHit(point)) text = OpenVisionLanguageService.T("Teaching.TargetGripHelp");
        else if (ItemsSource?.Any(item => item.Component?.Kind == LayoutComponentKind.DigitalIo) == true
            && ItemAt(point)?.Component?.Kind == LayoutComponentKind.DigitalIo)
            text = OpenVisionLanguageService.T("Scene3D.IoPointTip", "조명 · 트리거 입력 · 타워램프처럼 입력 · 출력 신호 점을 묶은 장치", "A device that groups input/output signal points, such as a light, trigger input, or tower lamp");
        if (!Equals(ToolTip, text)) ToolTip = text;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != _dragButton) return;
        ReleaseButton(e.ChangedButton, e.GetPosition(this));
        ReleaseMouseCapture();
    }

    // 마우스 처리의 본체. 시험이 가짜 마우스 없이 같은 경로를 부를 수 있게 이벤트 처리기와 나눴다.
    // 가운데 단추는 바로 이동, 오른쪽은 바로 회전이고, 왼쪽은 끌기 기준 거리를 넘기 전까지 고르기 후보다.
    internal void PressButton(MouseButton button, Point point) => PressButton(button, point, Keyboard.Modifiers);

    internal void PressButton(MouseButton button, Point point, ModifierKeys modifiers)
    {
        _keyboardTarget = null;
        if (button == MouseButton.Left && IsTargetHit(point)
            && TeachingTarget is { TargetFraction: double fraction } owner && _model.TeachingTravel is { } travel
            && ProjectTravel(travel) is { } track)
        {
            _dragButton = button;
            _targetDrag = new(owner, travel, point, track.Span, travel.Min + fraction * (travel.Max - travel.Min), owner.AxisTargetPositionText);
            _pickLayer.InvalidateVisual();
            return;
        }
        if (UsesSimulationSelectionStyle)
        {
            if (button != MouseButton.Left || SelectAt(point)) return;
            SetCurrentValue(IsFollowingProperty, false);
            SetCurrentValue(IsSelectionFollowingProperty, false);
        }

        _dragButton = button;
        _dragPans = button == MouseButton.Middle || UsesSimulationSelectionStyle && (modifiers & ModifierKeys.Shift) != 0;
        _dragStarted = button != MouseButton.Left;
        _pressPoint = point;
        _lastMouse = point;
        _transforming = button == MouseButton.Left && TryPressTransform(point, modifiers);
        if (_transforming)
        {
            _dragStarted = true;
            _movePhase = MovePhase.None;
            _marqueePhase = MarqueePhase.None;
            return;
        }

        SetHandleCursor(null);
        _movePhase = button == MouseButton.Left && TryPressPart(point, modifiers) ? MovePhase.Pending : MovePhase.None;
        _marqueePhase = button == MouseButton.Left && _movePhase == MovePhase.None && TryPressMarquee(point, modifiers) ? MarqueePhase.Pending : MarqueePhase.None;
        _marqueeModifiers = modifiers;
    }

    // 장비 배치에서는 Ctrl+빈 곳 끌기로 사각형을 고른다. 빈 곳 끌기는 회전, Shift+끌기는 화면 이동이다.
    private bool TryPressMarquee(Point point, ModifierKeys modifiers) =>
        MarqueeSelectionRequested is not null && IsDesignMode
        && (UseEquipmentPresentation ? modifiers == ModifierKeys.Control : modifiers != ModifierKeys.Shift)
        && ItemAt(point) is null;

    // 끌어 옮길 부품 위 눌림이면 true. 구독자가 없으면(아직 편집 화면이 연결되지 않은 뷰) 부품 위 끌기도 기존처럼 시점 회전이다.
    private bool TryPressPart(Point point, ModifierKeys modifiers)
    {
        var selectionModifiers = UseEquipmentPresentation ? ModifierKeys.Control : ModifierKeys.Shift | ModifierKeys.Control | ModifierKeys.Alt;
        if (MoveRequested is null || !IsDesignMode || !IsPlacementMoveEnabled || (modifiers & selectionModifiers) != 0) return false;
        if (ItemAt(point) is not { } item) return false;
        bool singleDevice = (modifiers & ModifierKeys.Alt) != 0;
        if (singleDevice || !item.IsSelected && !ReferenceEquals(SelectedItem, item)) ApplyPick(item, modifiers);
        if (singleDevice && ((!ReferenceEquals(SelectedItem, item) && !item.IsSelected)
            || ItemsSource?.Where(candidate => candidate.IsSelected).Skip(1).Any() == true)) return false;
        _moveElevation = PartTopElevation(item.Id);
        return true;
    }

    // 부품 윗면의 레이아웃 고도(모델에 없으면 0). 끌기 델타를 이 고도의 수평면에서 잰다.
    internal double PartTopElevation(string partId) => _model.GetPartBounds(partId)?.MaxZ ?? 0;

    internal void MoveMouse(Point point, bool shift)
    {
        if (_dragButton is null) return;
        if (_targetDrag is { } drag)
        {
            if (_dragPreview is null && !MachineSceneViewport.IsPastDragStart(point - drag.Start)) return;
            double travelDelta = Vector.Multiply(point - drag.Start, drag.Span) / drag.Span.LengthSquared * (drag.Travel.Max - drag.Travel.Min);
            _dragPreview = Math.Clamp(Math.Round(drag.Initial + Math.Round(travelDelta, 1), 6), drag.Travel.Min, drag.Travel.Max);
            _pickLayer.InvalidateVisual();
            return;
        }
        if (_transforming)
        {
            UpdateTransform(point);
            return;
        }

        _moveShift = shift;
        if (_movePhase == MovePhase.Pending)
        {
            if (!MachineSceneViewport.IsPastDragStart(point - _pressPoint)) return;
            _movePhase = MovePhase.Moving;
            _dragStarted = true;
            _cursorBeforeMove = ReadLocalValue(CursorProperty);
            Cursor = Cursors.SizeAll;
            MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Begin, default));
        }

        if (_movePhase == MovePhase.Moving)
        {
            UpdateMove(point, shift);
            return;
        }

        if (_marqueePhase != MarqueePhase.None)
        {
            if (_marqueePhase == MarqueePhase.Pending)
            {
                var moved = point - _pressPoint;
                if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _marqueePhase = MarqueePhase.Active;
                _dragStarted = true;
                _cursorBeforeMove = ReadLocalValue(CursorProperty);
                Cursor = Cursors.Cross;
            }

            ShowMarquee(point);
            return;
        }

        if (!_dragStarted)
        {
            var offset = point - _pressPoint;
            if (Math.Abs(offset.X) <= SystemParameters.MinimumHorizontalDragDistance && Math.Abs(offset.Y) <= SystemParameters.MinimumVerticalDragDistance) return;
            _dragStarted = true;
            if (!UsesSimulationSelectionStyle)
            {
                _dragPans = shift;
                _lastMouse = point;
                return;
            }
        }

        var delta = point - _lastMouse;
        _lastMouse = point;
        if (_dragPans) PanBy(delta.X, delta.Y);
        else if (UsesSimulationSelectionStyle)
        {
            NoteUserView();
            _cameraMoved = true;
            _yaw += delta.X * .006 * 180 / Math.PI;
            _pitch = Math.Clamp(_pitch + delta.Y * .004 * 180 / Math.PI, .2 * 180 / Math.PI, 1.1 * 180 / Math.PI);
            RequestRender();
        }
        else
        {
            // 장비 배치 · 시퀀스 편집 · 검증 조건의 끌기 회전도 시뮬레이션 보기와 같은 방향 · 비율이다(사용자 지적 2026-12-05 "세 칸 모두 시뮬레이션과 같은 조작"):
            // 가로 1 px = 0.006 rad, 세로 1 px = 0.004 rad, 아래로 끌면 더 위에서 내려다본다. 편집 화면은 바닥 아래 · 바로 위 시점이 필요해 고도 범위만 넓게(-80° ~ 85°) 둔다.
            // 키보드 회전(Alt+방향키)은 OrbitBy를 그대로 쓴다.
            NoteUserView();
            _cameraMoved = true;
            _yaw = ((_yaw + delta.X * .006 * 180 / Math.PI) % 360 + 360) % 360;
            _pitch = Math.Clamp(_pitch + delta.Y * .004 * 180 / Math.PI, -80, 85);
            RequestRender();
        }
    }

    internal void ReleaseButton(MouseButton button, Point point)
    {
        if (button != _dragButton) return;
        if (_targetDrag is { } drag)
        {
            MoveMouse(point, false);
            var value = _dragPreview;
            CancelTargetDrag();
            if (TeachingTarget == drag.Owner && drag.Original == drag.Owner.AxisTargetPositionText && ActiveTravel == drag.Travel
                && new Rect(RenderSize).Contains(point)
                && value is double target && Math.Abs(target - drag.Initial) > 0.000001)
                drag.Owner.TrySetTargetText(target.ToString("0.######", CultureInfo.InvariantCulture));
            return;
        }
        _dragButton = null;
        if (_transforming)
        {
            _transforming = false;
            _dragStarted = false;
            var world = UpdateTransform(point);
            TransformRequested?.Invoke(this, new MachineSceneTransformRequestedEventArgs(MachineSceneMoveAction.Commit, _transformHandle, world ?? default, ModifierKeys.None));
            SetHandleCursor(null);
            return;
        }

        var wasMoving = _movePhase == MovePhase.Moving;
        var pickedSingleOnPress = _movePhase == MovePhase.Pending && (_marqueeModifiers & ModifierKeys.Alt) != 0;
        _movePhase = MovePhase.None;
        var marquee = _marqueePhase;
        _marqueePhase = MarqueePhase.None;
        if (marquee == MarqueePhase.Active)
        {
            var bounds = NormalizeRect(_pressPoint, point);
            HideMarquee();
            RestoreCursor();
            MarqueeSelectionRequested?.Invoke(this, new MachineSceneMarqueeSelectionRequestedEventArgs(GetItemsInMarquee(bounds), _marqueeModifiers));
        }
        else if (marquee == MarqueePhase.Pending)
        {
            // 안 움직인 빈 곳 클릭: 2D와 같이 Ctrl/Shift가 없을 때만 선택을 해제한다.
            if ((_marqueeModifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0) ApplyPick(null);
        }
        else if (wasMoving)
        {
            UpdateMove(point, _moveShift);
            MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Commit, default));
            RestoreCursor();
        }
        else if (button == MouseButton.Left && !_dragStarted && !pickedSingleOnPress) SelectAt(point);
        _dragStarted = false;
    }

    // 시작점 대비 같은 고도 평면의 이동량(Shift면 더 많이 움직인 축만, 같으면 X)을 1 mm로 반올림해 Update로 낸다. 한쪽 평면점이 없으면 이번 이동은 무시한다.
    private void UpdateMove(Point point, bool shift)
    {
        if (ScreenToLayoutPlane(point, _moveElevation) is not { } now || ScreenToLayoutPlane(_pressPoint, _moveElevation) is not { } start) return;
        var delta = now - start;
        if (shift) delta = Math.Abs(delta.X) >= Math.Abs(delta.Y) ? new Vector(delta.X, 0) : new Vector(0, delta.Y);
        delta = new Vector(SceneViewportProjection.RoundDragDelta(delta.X, false), SceneViewportProjection.RoundDragDelta(delta.Y, false));
        MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Update, delta));
    }

    private void RestoreCursor()
    {
        if (_cursorBeforeMove == DependencyProperty.UnsetValue) ClearValue(CursorProperty);
        else SetCurrentValue(CursorProperty, _cursorBeforeMove);
    }

    // 끄는 중이면 Cancel을 내고 제스처를 끝낸다(캡처 해제 포함). 끄는 중이 아니면 false.
    internal bool CancelMove()
    {
        if (_movePhase != MovePhase.Moving) return false;
        _movePhase = MovePhase.None;
        _dragButton = null;
        _dragStarted = false;
        MoveRequested?.Invoke(this, new MachineSceneMoveRequestedEventArgs(MachineSceneMoveAction.Cancel, default));
        RestoreCursor();
        ReleaseMouseCapture();
        return true;
    }

    // 사각형 선택 중(누름 대기 포함)이면 이벤트 없이 사각형을 지우고 제스처를 끝낸다(캡처 해제 포함). 아니면 false.
    internal bool CancelMarquee()
    {
        if (_marqueePhase == MarqueePhase.None) return false;
        var wasActive = _marqueePhase == MarqueePhase.Active;
        _marqueePhase = MarqueePhase.None;
        _dragButton = null;
        _dragStarted = false;
        HideMarquee();
        if (wasActive) RestoreCursor();
        ReleaseMouseCapture();
        return true;
    }

    private void ShowMarquee(Point point)
    {
        var bounds = NormalizeRect(_pressPoint, point);
        _marqueeBounds = bounds;
        Canvas.SetLeft(_marqueeRect, bounds.Left);
        Canvas.SetTop(_marqueeRect, bounds.Top);
        _marqueeRect.Width = bounds.Width;
        _marqueeRect.Height = bounds.Height;
        _marqueeRect.Visibility = Visibility.Visible;
    }

    private void HideMarquee()
    {
        _marqueeBounds = null;
        _marqueeRect.Visibility = Visibility.Collapsed;
    }

    /// <summary>화면에 보이는 사각형 선택 영역(컨트롤 좌표). 사각형 선택 중이 아니면 null.</summary>
    internal Rect? MarqueeScreenBounds => _marqueeBounds;

    private static Rect NormalizeRect(Point first, Point second) => new(
        new Point(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y)),
        new Point(Math.Max(first.X, second.X), Math.Max(first.Y, second.Y)));

    // 장비 배치에서는 영역에 일부 겹치는 장치도 고른다. 눈 뒤 꼭짓점이 있는 부품은 뺀다.
    private IReadOnlyList<LayoutItem> GetItemsInMarquee(Rect bounds)
    {
        if (ItemsSource is null) return [];
        var itemsById = new Dictionary<string, LayoutItem>(StringComparer.Ordinal);
        foreach (var item in ItemsSource)
            if (item.Component is not null) itemsById.TryAdd(item.Id, item);
        var camera = GetCameraFrame();
        var selected = new List<LayoutItem>();
        foreach (var part in _model.Parts)
            if (part.IsSelectable && itemsById.TryGetValue(part.Id, out var item) && TryGetScreenBox(part.Id, camera, out var box) && (UseEquipmentPresentation ? bounds.IntersectsWith(box) : bounds.Contains(box)))
                selected.Add(item);
        return selected;
    }

    // Esc: 고르기 중이면 신호 목록만 닫거나(열려 있으면) 고르기를 취소한다(선택은 그대로, 2D TryHandleEscape와 같은 순서).
    // 선택·배치 제스처를 먼저 취소한다. 화면 회전·이동은 현재 시점을 유지한 채 끌기를 끝낸다.
    internal bool HandleEscape()
    {
        if (_targetDrag is not null)
        {
            CancelTargetDrag();
            ReleaseMouseCapture();
            return true;
        }
        if (_keyboardTarget is { } edit)
        {
            _keyboardTarget = null;
            if (ActiveTravel is not null && TeachingTarget is { } target && target.AxisTargetPositionText == edit.Last)
                target.TrySetTargetText(edit.Original);
            return true;
        }
        if (PickSession is { } picking)
        {
            if (_pickMenu is not null) { picking.CloseMenu(); Focus(); }
            else picking.Cancel();
            return true;
        }

        if (UsesSimulationSelectionStyle && _dragButton is not null)
        {
            _dragButton = null;
            _dragStarted = false;
            ReleaseMouseCapture();
            return true;
        }
        if (CancelTransform() || CancelMarquee() || CancelMove()) return true;
        if (UseEquipmentPresentation && _dragButton is not null)
        {
            _movePhase = MovePhase.None;
            _dragButton = null;
            _dragStarted = false;
            ReleaseMouseCapture();
            return true;
        }
        if (!UseEquipmentPresentation || UsesSimulationSelectionStyle || SelectedItem is null) return false;
        SetCurrentValue(SelectedItemProperty, null);
        return true;
    }

    // 창 단위 Esc(ShellKeyboardCommandBehavior)가 2D 뷰포트와 같은 이름으로 부른다.
    internal bool TryHandleEscape() => HandleEscape();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelTargetDrag();
        CancelTransform();
        CancelMarquee();
        CancelMove();
        if (UsesSimulationSelectionStyle)
        {
            _dragButton = null;
            _dragStarted = false;
        }
    }

    private const double HandleHitRadius = 9;
    private const double HandleKnobOffset = 24;

    // Centers는 LayoutTransformHandle 열거 순서(TopLeft, TopRight, BottomRight, BottomLeft, Rotation). Elevation은 끌기 점을 평면에 되돌릴 기준 고도(단일 선택이면 윗면 고도, 다중이면 0).
    private sealed record TransformHandleSet(Point[] Centers, Point TopCenter, double Elevation, bool IsMulti);

    // 선택 부품: ItemsSource의 IsSelected 항목(2D의 item.Item.IsSelected와 같은 기준). 하나도 없으면 SelectedItem 하나.
    private List<LayoutItem> GetSelectedItems()
    {
        var selected = ItemsSource?.Where(item => item.IsSelected).ToList() ?? [];
        if (selected.Count == 0 && SelectedItem is { } current) selected.Add(current);
        return selected;
    }

    // 핸들이 보일 수 있는 조건(편집 모드 · 배치 이동 허용 · 구독자 · 선택)과 눈 앞 투영이 모두 되면 핸들 중심을 돌려준다.
    // 단일 선택: 부품 윗면 4 모서리(회전 · 크기 반영, 2D의 로컬 (±W/2, ±H/2))와 위쪽 변 중심 (0, -H/2)에서 윗면 중심 → 위쪽 변 중심 방향으로 24 px 바깥. 다중 선택: 선택 부품 화면 경계의 합집합 사각형.
    private TransformHandleSet? GetTransformHandleSet(CameraFrame camera)
    {
        if (TransformRequested is null || !IsDesignMode || !IsPlacementMoveEnabled || ActualWidth < 2 || ActualHeight < 2) return null;
        var selected = GetSelectedItems();
        if (selected.Count == 0) return null;
        if (selected.Count == 1)
        {
            var item = selected[0];
            var elevation = PartTopElevation(item.Id);
            var radians = item.RotationDegrees * Math.PI / 180;
            var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));
            bool Project(double localX, double localY, out Point point) =>
                TryProject(item.CurrentX + localX * cos - localY * sin, item.CurrentY + localX * sin + localY * cos, elevation, camera, out point, out _);
            double halfWidth = item.Width / 2, halfHeight = item.Height / 2;
            if (!(Project(-halfWidth, -halfHeight, out var topLeft) && Project(halfWidth, -halfHeight, out var topRight)
                && Project(halfWidth, halfHeight, out var bottomRight) && Project(-halfWidth, halfHeight, out var bottomLeft)
                && Project(0, -halfHeight, out var topCenter) && Project(0, 0, out var center))) return null;
            var outward = topCenter - center;
            if (outward.Length > 0) outward.Normalize();
            return new TransformHandleSet([topLeft, topRight, bottomRight, bottomLeft, topCenter + outward * HandleKnobOffset], topCenter, elevation, false);
        }

        Rect? union = null;
        foreach (var item in selected)
        {
            if (_model.GetPartBounds(item.Id) is null) continue;
            if (!TryGetScreenBox(item.Id, camera, out var box)) return null;
            union = union is { } current ? Rect.Union(current, box) : box;
        }

        if (union is not { } bounds) return null;
        var top = new Point(bounds.Left + bounds.Width / 2, bounds.Top);
        return new TransformHandleSet([bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft, top + new Vector(0, -HandleKnobOffset)], top, 0, true);
    }

    // 점에서 9 px 이내인 핸들(회전이 가장 먼저, 열거 역순). 없으면 false.
    private bool TryHitTransformHandle(Point point, out LayoutTransformHandle handle, out double elevation)
    {
        handle = default;
        elevation = 0;
        if (GetTransformHandleSet(GetCameraFrame()) is not { } set) return false;
        for (var index = set.Centers.Length - 1; index >= 0; index--)
        {
            if ((set.Centers[index] - point).Length > HandleHitRadius) continue;
            handle = (LayoutTransformHandle)index;
            elevation = set.Elevation;
            return true;
        }

        return false;
    }

    /// <summary>변형 핸들 중심(컨트롤 좌표). 핸들이 보이지 않는 상태(편집 꺼짐 · 구독자 없음 · 선택 없음 · 눈 뒤)면 null.</summary>
    internal Point? TryGetTransformHandleCenter(LayoutTransformHandle handle) =>
        GetTransformHandleSet(GetCameraFrame()) is { } set ? set.Centers[(int)handle] : null;

    private bool TryPressTransform(Point point, ModifierKeys modifiers)
    {
        if (!TryHitTransformHandle(point, out var handle, out var elevation)) return false;
        _transformHandle = handle;
        _transformElevation = elevation;
        SetHandleCursor(handle);
        TransformRequested?.Invoke(this, new MachineSceneTransformRequestedEventArgs(MachineSceneMoveAction.Begin, handle, default, modifiers));
        return true;
    }

    // 점을 기준 고도 평면에 되돌려 Update로 낸다(수정 키는 그때의 Keyboard.Modifiers). 평면점이 없으면 이번 이동은 건너뛰고 null.
    private Point? UpdateTransform(Point point)
    {
        if (ScreenToLayoutPlane(point, _transformElevation) is not { } world) return null;
        TransformRequested?.Invoke(this, new MachineSceneTransformRequestedEventArgs(MachineSceneMoveAction.Update, _transformHandle, world, Keyboard.Modifiers));
        return world;
    }

    // 변형 중이면 Cancel을 내고 제스처를 끝낸다(커서 복구 · 캡처 해제 포함). 아니면 false.
    internal bool CancelTransform()
    {
        if (!_transforming) return false;
        _transforming = false;
        _dragButton = null;
        _dragStarted = false;
        TransformRequested?.Invoke(this, new MachineSceneTransformRequestedEventArgs(MachineSceneMoveAction.Cancel, _transformHandle, default, ModifierKeys.None));
        SetHandleCursor(null);
        ReleaseMouseCapture();
        return true;
    }

    private static Cursor GetTransformCursor(LayoutTransformHandle handle) => handle switch
    {
        LayoutTransformHandle.TopLeft or LayoutTransformHandle.BottomRight => Cursors.SizeNWSE,
        LayoutTransformHandle.TopRight or LayoutTransformHandle.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Hand
    };

    // 핸들 커서를 켜고 끈다. 켤 때 원래 커서 값을 기억하고 끌 때 되돌린다(이동 · 사각형 선택과 같은 _cursorBeforeMove, 둘은 동시에 일어나지 않는다).
    private void SetHandleCursor(LayoutTransformHandle? handle, bool overTarget = false)
    {
        if (!overTarget && handle is null)
        {
            if (!_handleCursorActive) return;
            _handleCursorActive = false;
            RestoreCursor();
            return;
        }

        if (!_handleCursorActive)
        {
            _handleCursorActive = true;
            _cursorBeforeMove = ReadLocalValue(CursorProperty);
        }

        Cursor = handle is { } value ? GetTransformCursor(value) : Cursors.Hand;
    }

    // 제스처가 없을 때 마우스가 핸들 위면 그 방향 커서, 벗어나면 되돌린다.
    internal void UpdateTransformHandleHover(Point point)
    {
        if (_dragButton is not null) return;
        if (IsTargetHit(point)) SetHandleCursor(null, overTarget: true);
        else SetHandleCursor(TryHitTransformHandle(point, out var handle, out _) ? handle : null);
    }

    // 클릭 위치의 광선이 맞은 모든 부품(고를 수 없는 것 포함)을 (PickRank, 거리) 순으로 돌려준다.
    internal IReadOnlyList<string> HitTestParts(Point point) => PickParts(point).Select(hit => hit.Part.Id).ToArray();

    private IReadOnlyList<(Scene3DPart Part, double T)> PickParts(Point point)
    {
        if (ActualWidth < 2 || ActualHeight < 2) return [];
        var (eyeX, eyeY, eyeZ, gx, gy, gz) = GetPointRay(point);
        // GL (X, 고도, Y) 방향을 레이아웃 (X, Y, 고도)로 바꿔 모델에 넘긴다.
        return _model.Pick(eyeX, eyeZ, eyeY, gx, gz, gy);
    }

    // 화면 점의 광선(GL 좌표 (X, 고도, Y)의 눈 위치와 길이 1 방향). 호출 전에 컨트롤 크기가 2 이상임을 확인한다.
    private (double EyeX, double EyeY, double EyeZ, double DirX, double DirY, double DirZ) GetPointRay(Point point)
    {
        var camera = GetCameraFrame();
        double ndcX = 2 * point.X / ActualWidth - 1, ndcY = 1 - 2 * point.Y / ActualHeight;
        // 직교 투영이라 광선은 모두 평행(방향 = forward)이고 원점만 화면 위치만큼 오른쪽·위쪽으로 옮긴다.
        double sx = ndcX * camera.HalfH, sy = ndcY * camera.HalfV;
        return (camera.EyeX + sx * camera.RightX + sy * camera.UpX, camera.EyeY + sy * camera.UpY, camera.EyeZ + sx * camera.RightZ + sy * camera.UpZ,
            camera.ForwardX, camera.ForwardY, camera.ForwardZ);
    }

    /// <summary>
    /// 화면 점의 광선이 레이아웃 고도 elevation의 수평면과 만나는 점의 레이아웃 (x, y)를 돌려준다.
    /// 편집 끌기·핸들이 화면 점을 월드 평면 점으로 바꾸는 공용 입구다. 직교 광선은 평행하므로 평면과 평행(pitch 0)일 때만 null이다.
    /// </summary>
    internal Point? ScreenToLayoutPlane(Point screen, double elevation)
    {
        if (ActualWidth < 2 || ActualHeight < 2) return null;
        var (eyeX, eyeY, eyeZ, gx, gy, gz) = GetPointRay(screen);
        if (Math.Abs(gy) <= 1e-9) return null;
        // GL의 Y축이 레이아웃 고도이고 GL Z가 레이아웃 Y다. 직교에서는 원점이 평면 아래여도 직선의 교점이 투영의 역이므로 t의 부호를 보지 않는다.
        var t = (elevation - eyeY) / gy;
        return new Point(eyeX + t * gx, eyeZ + t * gz);
    }

    // 우클릭 메뉴용: 선택은 바꾸지 않고 그 지점에서 가장 앞에 맞은 선택 가능한 장치만 찾는다.
    internal LayoutItem? ItemAt(Point point)
    {
        var id = PickParts(point).FirstOrDefault(hit => hit.Part.IsSelectable).Part?.Id;
        return id is null ? null : ItemsSource?.FirstOrDefault(candidate => candidate.Id == id && candidate.Component is not null);
    }

    /// <summary>
    /// 지점을 골라 SelectedItem에 쓴다. 직전 클릭과 4 px 안이고 지금 선택이 맞은 목록에 있으면 그다음(끝이면 처음), 아니면 첫 번째다.
    /// 빈 곳이면 선택을 해제한다. 고른 부품이 있으면 true.
    /// </summary>
    internal bool SelectAt(Point point)
    {
        var rayHits = PickParts(point).Where(hit => hit.Part.IsSelectable).ToArray();
        var hits = PromoteNearSmallParts(rayHits.Select(hit => (hit.Part.Id, hit.Part.PickRank)).ToArray(), GetSmallPartScreenBoxes(rayHits), point, SmallPartPickTolerance).ToArray();
        string? next = null;
        if (hits.Length > 0)
        {
            next = hits[0];
            var index = SelectedItem is { } current ? Array.IndexOf(hits, current.Id) : -1;
            if (!UsesSimulationSelectionStyle && index >= 0 && _lastSelectPoint is { } last && (point - last).Length <= 4) next = hits[(index + 1) % hits.Length];
        }

        _lastSelectPoint = point;
        var item = next is null ? null : ItemsSource?.FirstOrDefault(candidate => candidate.Id == next && candidate.Component is not null);
        if (item is not null || !UsesSimulationSelectionStyle) ApplyPick(item);
        return item is not null;
    }

    private void ApplyPick(LayoutItem? item)
    {
        var modifiers = UsesSimulationSelectionStyle ? ModifierKeys.Alt : Keyboard.Modifiers;
        ApplyPick(item, modifiers);
    }

    private void ApplyPick(LayoutItem? item, ModifierKeys modifiers)
    {
        var pick = new Scene3DPick(item, (modifiers & ModifierKeys.Alt) != 0, (modifiers & ModifierKeys.Control) != 0);
        if (PickCommand is { } command && command.CanExecute(pick)) command.Execute(pick);
        else SetCurrentValue(SelectedItemProperty, item);
    }

    // 몇 픽셀짜리 작은 장치(센서 · 카메라 · I/O)가 광선에 안 맞아 아래 컨베이어가 잡히는 것을 막는 클릭 허용 반경(px).
    private const double SmallPartPickTolerance = 6;

    // 광선에 안 맞은 PickRank 0 선택 가능 부품의 화면 경계 상자(8 꼭짓점 투영). 눈 뒤 꼭짓점이 있으면 뺀다.
    private IReadOnlyList<(string Id, Rect Box)> GetSmallPartScreenBoxes(IReadOnlyList<(Scene3DPart Part, double T)> rayHits)
    {
        var camera = GetCameraFrame();
        var boxes = new List<(string, Rect)>();
        foreach (var part in _model.Parts)
        {
            if (part.PickRank != 0 || !part.IsSelectable || rayHits.Any(hit => hit.Part.Id == part.Id)) continue;
            if (TryGetScreenBox(part.Id, camera, out var box)) boxes.Add((part.Id, box));
        }

        return boxes;
    }

    // 부품 범위 상자 8 꼭짓점을 투영한 화면 경계 상자(컨트롤 좌표). 범위가 없거나 눈 뒤 꼭짓점이 있으면 false.
    private bool TryGetScreenBox(string partId, in CameraFrame camera, out Rect box)
    {
        box = default;
        if (_model.GetPartBounds(partId) is not { } b) return false;
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        var visible = true;
        foreach (var x in new[] { b.MinX, b.MaxX })
            foreach (var y in new[] { b.MinY, b.MaxY })
                foreach (var z in new[] { b.MinZ, b.MaxZ })
                {
                    if (!TryProject(x, y, z, camera, out var p, out _)) { visible = false; continue; }
                    (left, top, right, bottom) = (Math.Min(left, p.X), Math.Min(top, p.Y), Math.Max(right, p.X), Math.Max(bottom, p.Y));
                }

        if (visible) box = new Rect(left, top, right - left, bottom - top);
        return visible;
    }

    /// <summary>
    /// 광선이 맞은 후보(순서대로, PickRank 포함)의 맨 앞이 순위 0이 아니면, 클릭에서 tolerance px 안에 경계 상자가 있는 순위 0 부품(광선에 안 맞은 것)을
    /// 클릭에 가까운 순으로 맨 앞에 놓는다. 맞은 후보가 없거나 맨 앞이 이미 순위 0이면 순서를 바꾸지 않는다.
    /// </summary>
    internal static IReadOnlyList<string> PromoteNearSmallParts(IReadOnlyList<(string Id, int Rank)> hits, IReadOnlyList<(string Id, Rect Box)> smallBoxes, Point click, double tolerance)
    {
        var ids = hits.Select(hit => hit.Id).ToArray();
        if (hits.Count == 0 || hits[0].Rank == 0) return ids;
        var near = smallBoxes
            .Select(small => (small.Id, Distance: Math.Sqrt(Math.Pow(Math.Max(Math.Max(small.Box.Left - click.X, click.X - small.Box.Right), 0), 2) + Math.Pow(Math.Max(Math.Max(small.Box.Top - click.Y, click.Y - small.Box.Bottom), 0), 2))))
            .Where(small => small.Distance <= tolerance && !ids.Contains(small.Id))
            .OrderBy(small => small.Distance)
            .Select(small => small.Id);
        return near.Concat(ids).ToArray();
    }

    /// <summary>3D 클릭이 고른 장치. SingleDevice = Alt, Toggle = Ctrl.</summary>
    public readonly record struct Scene3DPick(LayoutItem? Item, bool SingleDevice, bool Toggle);

    private readonly record struct CameraFrame(double EyeX, double EyeY, double EyeZ, double ForwardX, double ForwardY, double ForwardZ, double RightX, double RightZ, double UpX, double UpY, double UpZ, double HalfV, double HalfH);

    // 눈은 줌(_distance)과 무관하게 장면 바깥에 둔다. 직교 투영이라 눈 거리는 화면 크기에 영향이 없다.
    private double EyeDistance => _distance + _fitRadius * 4;

    // 그리기(DrawScene의 LookAt·Ortho)와 같은 시점. GL 좌표(X, 고도, Y)다. HalfV·HalfH는 직교 범위의 반높이·반너비(mm)다.
    private CameraFrame GetCameraFrame()
    {
        var (sinYaw, cosYaw, sinPitch, cosPitch) = (Math.Sin(_yaw * Math.PI / 180), Math.Cos(_yaw * Math.PI / 180), Math.Sin(_pitch * Math.PI / 180), Math.Cos(_pitch * Math.PI / 180));
        double towardX = sinYaw * cosPitch, towardY = sinPitch, towardZ = cosYaw * cosPitch;
        var halfV = _distance * Math.Tan(FieldOfViewDegrees * Math.PI / 360);
        var eyeDistance = EyeDistance;
        return new CameraFrame(_targetX + eyeDistance * towardX, _targetY + eyeDistance * towardY, _targetZ + eyeDistance * towardZ, -towardX, -towardY, -towardZ,
            cosYaw, -sinYaw, -sinYaw * sinPitch, cosPitch, -cosYaw * sinPitch, halfV, halfV * Math.Max(0.2, ActualWidth / Math.Max(1, ActualHeight)));
    }

    // 레이아웃 좌표(X, Y, 고도)를 컨트롤 좌표로 투영한다. 눈 뒤면 null이다. depth는 눈에서 forward 방향 성분(라벨 정렬용)이다.
    private bool TryProject(double x, double y, double z, in CameraFrame camera, out Point point, out double depth)
    {
        double dx = x - camera.EyeX, dy = z - camera.EyeY, dz = y - camera.EyeZ;
        depth = dx * camera.ForwardX + dy * camera.ForwardY + dz * camera.ForwardZ;
        point = default;
        // 직교 투영이라 눈 앞뒤 구분이 없다(얕은 pitch의 바닥 교점은 눈 뒤일 수 있고 그래도 같은 화면 점이다).
        if (ActualWidth < 2 || ActualHeight < 2) return false;
        var ndcX = (dx * camera.RightX + dz * camera.RightZ) / camera.HalfH;
        var ndcY = (dx * camera.UpX + dy * camera.UpY + dz * camera.UpZ) / camera.HalfV;
        point = new Point((ndcX + 1) / 2 * ActualWidth, (1 - ndcY) / 2 * ActualHeight);
        return true;
    }

    /// <summary>레이아웃 좌표(X, Y, 고도)를 컨트롤 좌표로 옮긴다(그리기와 같은 원근). 눈 뒤면 null.</summary>
    internal Point? ProjectToScreen(double x, double y, double z) => TryProject(x, y, z, GetCameraFrame(), out var point, out _) ? point : null;

    // ---- 장면에서 고르기(2D MachineSceneViewport의 PickSession과 같은 의미) ----
    // 편집기(LayoutComponentEditorViewModel)가 만든 세션이 있으면 후보 윤곽 · 흐림을 겹침 층에 그리고 왼쪽 클릭을 세션으로 넘긴다.
    public static readonly DependencyProperty PickSessionProperty = DependencyProperty.Register(
        nameof(PickSession), typeof(ScenePickSession), typeof(MachineScene3DViewport), new PropertyMetadata(null, OnPickSessionChanged));

    public ScenePickSession? PickSession
    {
        get => (ScenePickSession?)GetValue(PickSessionProperty);
        set => SetValue(PickSessionProperty, value);
    }

    // GL 그림 위(이름표 위, 팔 경고 아래)에 후보 윤곽을 그리는 층. 클릭은 통과시킨다.
    private sealed class PickOverlayLayer : FrameworkElement
    {
        private readonly Action<DrawingContext> _draw;

        public PickOverlayLayer(Action<DrawingContext> draw)
        {
            _draw = draw;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext drawingContext) => _draw(drawingContext);
    }

    private readonly PickOverlayLayer _pickLayer;
    private System.Windows.Controls.Primitives.Popup? _pickMenu;

    private static void OnPickSessionChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var viewport = (MachineScene3DViewport)element;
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

        viewport._pickLayer.InvalidateVisual();
    }

    private void OnPickSessionStateChanged()
    {
        if (PickSession?.MenuOptions is null) ClosePickMenu();
        _pickLayer.InvalidateVisual();
    }

    private void ClosePickMenu()
    {
        if (_pickMenu is null) return;
        var menu = _pickMenu;
        _pickMenu = null;
        menu.IsOpen = false;
    }

    // 항목 범위 상자 8 꼭짓점의 화면 외접 사각형을 4 px 부풀린 고르기 영역(2D GetPickBounds와 같은 의미). 눈 뒤 꼭짓점은 건너뛰고 하나도 안 보이면 항목을 뺀다.
    private Dictionary<string, Rect> GetPickBounds()
    {
        var result = new Dictionary<string, Rect>(StringComparer.Ordinal);
        if (ItemsSource is null || ActualWidth < 2 || ActualHeight < 2) return result;
        var camera = GetCameraFrame();
        foreach (var item in ItemsSource)
        {
            if (_model.GetPartBounds(item.Id) is not { } b) continue;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            for (var corner = 0; corner < 8; corner++)
            {
                if (!TryProject((corner & 1) == 0 ? b.MinX : b.MaxX, (corner & 2) == 0 ? b.MinY : b.MaxY, (corner & 4) == 0 ? b.MinZ : b.MaxZ, camera, out var p, out _)) continue;
                (left, top, right, bottom) = (Math.Min(left, p.X), Math.Min(top, p.Y), Math.Max(right, p.X), Math.Max(bottom, p.Y));
            }

            if (left > right) continue;
            var bounds = new Rect(left, top, right - left, bottom - top);
            bounds.Inflate(4, 4);
            result[item.Component?.Id ?? item.Id] = bounds;
        }

        return result;
    }

    // 후보를 누르면 저장(신호가 둘 이상이면 목록), 후보가 아니면 안내만 한다. 빈 곳 클릭은 아무 일도 없다. 고르기 중이면 true(클릭을 삼킨다).
    // shortcut: 후보 판정은 화면 위 사각 영역(부품 면 단위 판정 아님), 겹치면 후보를 먼저 잡는다. 영역이 어긋나 보이면 광선 판정으로 바꾼다.
    internal bool TryHandlePickClick(Point point)
    {
        if (PickSession is not { } session) return false;
        if (!session.IsValid) { session.Cancel(); return false; }
        ClosePickMenu();
        var hit = PickTarget(session, point);
        if (hit is null) return true;
        var name = ItemsSource?.FirstOrDefault(item => (item.Component?.Id ?? item.Id) == hit)?.Name ?? hit;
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
        popup.Opened += (_, _) => Dispatcher.InvokeAsync(() => { first?.Focus(); }, DispatcherPriority.Input);
        popup.IsOpen = true;
    }

    private static void OnTeachingTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var scene = (MachineScene3DViewport)d;
        scene._keyboardTarget = null;
        if (scene.Cursor == Cursors.Hand)
        {
            scene.SetHandleCursor(null);
            scene.ToolTip = null;
        }
        if (e.OldValue is IStudioAxisTargetPreview oldTarget)
            PropertyChangedEventManager.RemoveHandler(oldTarget, scene.OnTargetPositionChanged, string.Empty);
        if (e.NewValue is IStudioAxisTargetPreview newTarget)
            PropertyChangedEventManager.AddHandler(newTarget, scene.OnTargetPositionChanged, string.Empty);
        if (scene._targetDrag is not null) scene.HandleEscape();
        scene._pickLayer.InvalidateVisual();
        scene.RequestRender();
    }

    private void OnTargetPositionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(IStudioAxisTargetPreview.TargetFraction) or nameof(IStudioAxisTargetPreview.AxisId))
            _pickLayer.InvalidateVisual();
    }

    private void CancelTargetDrag()
    {
        if (_targetDrag is null) return;
        _targetDrag = null;
        _dragButton = null;
        _dragPreview = null;
        _pickLayer.InvalidateVisual();
    }

    private Scene3DTeachingTravel? ActiveTravel =>
        IsDesignMode && UseEquipmentPresentation && !UsesSimulationSelectionStyle && PickSession is null
        && _model.TeachingTravel is { } travel && SelectedItem?.Id == travel.PartId
        && TeachingTarget?.AxisId == travel.AxisId ? travel : null;

    private (Point Start, Vector Span)? ProjectTravel(Scene3DTeachingTravel travel)
    {
        Point? Project(double value) => ProjectToScreen(travel.X + travel.DirectionX * value, travel.Y + travel.DirectionY * value, travel.Z);
        if (Project(travel.Min) is not { } start || Project(travel.Max) is not { } end || (end - start).Length < 32) return null;
        return (start, end - start);
    }

    internal Point? TeachingGripCenter => ActiveTravel is { } travel && TeachingTarget?.TargetFraction is double fraction
        && ProjectTravel(travel) is { } track
        ? track.Start + track.Span * (_dragPreview is double target ? (target - travel.Min) / (travel.Max - travel.Min) : fraction)
        : null;

    private bool IsTargetHit(Point point) => TeachingGripCenter is { } grip && (point - grip).Length <= 16;

    internal Rect? TeachingTargetLabelBounds { get; private set; }

    /// <summary>마지막으로 그린 연결·신호 글자 상자. 연결 표시가 없거나 자리를 못 찾으면 비어 있다.</summary>
    internal IReadOnlyList<Rect> EditGuideLabelBounds { get; private set; } = [];

    private void DrawTeachingTarget(DrawingContext context)
    {
        TeachingTargetLabelBounds = null;
        if (TeachingGripCenter is not { } grip || ActiveTravel is not { } travel || ProjectTravel(travel) is not { } track) return;
        var face = new SolidColorBrush(_haloColor);
        var outline = new Pen(_accentBrush, 2);
        var end = track.Start + track.Span;
        context.DrawLine(new Pen(face, 4), track.Start, end);
        context.DrawLine(new Pen(_accentBrush, 2) { DashStyle = DashStyles.Dash }, track.Start, end);
        context.DrawEllipse(face, outline, grip, 16, 16);
        var unit = track.Span / track.Span.Length;
        var normal = new Vector(-unit.Y, unit.X);
        context.DrawLine(outline, grip - unit * 10, grip + unit * 10);
        foreach (int side in new[] { -1, 1 })
        {
            var tip = grip + side * unit * 10;
            context.DrawLine(outline, tip, tip - side * unit * 5 + normal * 5);
            context.DrawLine(outline, tip, tip - side * unit * 5 - normal * 5);
        }
    }

    // 목표 숫자 상자는 손잡이 아래(21 px)와 위 두 자리 중 이미 놓은 이름표와 겹치지 않는 쪽에 둔다(아래 우선).
    // 끄는 중(_dragPreview가 있음)에는 두 자리가 다 막혀도 숫자를 그려야 하므로 컨트롤 안에 드는 자리에 그대로 둔다. 끌지 않을 때만 두 자리가 모두 막히면 그리지 않는다(null).
    // 고른 자리는 연결 글자(SceneEditGuides)가 피하게 먼저 넘기므로 연결 글자와는 겹치지 않는다.
    private (FormattedText Text, Rect Bounds)? ChooseTeachingTargetLabel(IReadOnlyList<Rect> occupied)
    {
        if (TeachingGripCenter is not { } grip || ActiveTravel is not { } travel) return null;
        var value = (_dragPreview ?? travel.Min + TeachingTarget!.TargetFraction!.Value * (travel.Max - travel.Min)).ToString("0.######", CultureInfo.CurrentCulture);
        var text = new FormattedText($"◇ {value} mm", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 13, _textBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var below = new Rect(grip.X - text.Width / 2 - 7, grip.Y + 21, text.Width + 14, text.Height + 6);
        below.X = Math.Clamp(below.X, 0, Math.Max(0, ActualWidth - below.Width));
        var above = below;
        above.Y = grip.Y - 21 - below.Height;
        var control = new Rect(0, 0, ActualWidth, ActualHeight);
        bool Free(Rect candidate) => control.Contains(candidate) && !occupied.Any(other => other.IntersectsWith(candidate));
        if (Free(below)) return (text, below);
        if (Free(above)) return (text, above);
        return _dragPreview is null ? null : (text, control.Contains(below) ? below : above);
    }

    // A hollow dot is the existing step target, the arrow points to the draft. Neither accepts input.
    private void DrawTeachingMove(DrawingContext context, List<Rect> occupied)
    {
        if (TeachingMove is not { } move || ActiveTravel is not { } travel || move.AxisId != travel.AxisId ||
            _targetDrag is not null || !double.IsFinite(move.Before) || !double.IsFinite(move.After) ||
            Math.Min(move.Before, move.After) < travel.Min || Math.Max(move.Before, move.After) > travel.Max ||
            ProjectTravel(travel) is not { } track || travel.Max <= travel.Min) return;

        Point At(double value) => track.Start + track.Span * ((value - travel.Min) / (travel.Max - travel.Min));
        var start = At(move.Before);
        var end = At(move.After);
        var direction = end - start;
        if (direction.Length < 1) return;
        direction.Normalize();
        var side = new Vector(-direction.Y, direction.X);
        var accent = new Pen(_accentBrush, 2);
        var halo = new SolidColorBrush(_haloColor);
        var delta = new Vector(-track.Span.Y, track.Span.X) * (20 / track.Span.Length);
        var bounds = new Rect(RenderSize);
        bounds.Inflate(-6, -6);
        bool Fits(Vector shift)
        {
            var box = new Rect(start + shift, end + shift);
            if (!bounds.Contains(box)) return false;
            box.Inflate(6, 6);
            return !occupied.Any(other => box.IntersectsWith(other));
        }

        if (!Fits(delta)) delta = -delta;
        if (!Fits(delta)) return;
        var reserved = new Rect(start + delta, end + delta);
        reserved.Inflate(6, 6);
        occupied.Add(reserved);
        var guide = new Pen(_mutedBrush, 1) { DashStyle = DashStyles.Dot };
        context.DrawLine(guide, start, start + delta);
        context.DrawLine(guide, end, end + delta);
        start += delta;
        end += delta;
        context.DrawLine(new Pen(halo, 5), start, end);
        context.DrawLine(accent, start, end);
        context.DrawEllipse(halo, new Pen(_mutedBrush, 1.5), start, 4, 4);
        double head = Math.Min(7, (end - start).Length / 2);
        context.DrawLine(accent, end, end - direction * head + side * 4);
        context.DrawLine(accent, end, end - direction * head - side * 4);
    }

    private void DrawPickOverlay(DrawingContext context)
    {
        DrawTeachingTarget(context);
        if (IsArchivedEventScene) ArchivedProductPath?.Draw(this, context);
        // 이동선 예약 칸(_teachingCells)은 이름표 후보 검사용이라 연결 글자에는 넘기지 않는다. 손잡이 자리만 따로 비운다.
        var placed = new List<Rect>(_placedLabels.Skip(_teachingCells.Count));
        if (TeachingGripCenter is { } gripCenter && ActiveTravel is not null) placed.Add(new Rect(gripCenter.X - 16, gripCenter.Y - 16, 32, 32));
        TeachingTargetLabelBounds = null;
        var targetLabel = ChooseTeachingTargetLabel(placed);
        if (targetLabel is { } chosen) placed.Add(chosen.Bounds);
        DrawTeachingMove(context, placed);
        EditGuideLabelBounds = [];
        if (EditGuides is { } guides && IsDesignMode && UseEquipmentPresentation && PickSession is null && ItemsSource is { } items)
        {
            (Point Head, Point Mount)? ProjectMount(LayoutSceneLink link)
            {
                if (_model.CameraMounts is not { } mounts || !mounts.TryGetValue(link.SubjectId, out var match) ||
                    match.StageId != link.TargetId) return null;
                if (ProjectToScreen(match.HeadX, match.HeadY, match.HeadZ) is { } head &&
                    ProjectToScreen(match.CarriageX, match.CarriageY, match.CarriageZ) is { } mount)
                    return (head, mount);
                return null;
            }

            EditGuideLabelBounds = SceneEditGuides.Draw(this, context, guides, items, (x, y) => ProjectToScreen(x, y, 0),
                id => _model.GetPartBounds(id) is { } box ? ProjectToScreen(box.CenterX, box.CenterY, box.MaxZ) : null, placed, plan: false,
                pins: _guidePins, reusePins: _dragPreview is not null, preferClear: BuildGuidePreferClear(), bodyHulls: _bodyHulls,
                projectMount: _model.CameraMounts is null ? null : ProjectMount);
        }
        else _guidePins.Clear();
        if (targetLabel is { } number)
        {
            TeachingTargetLabelBounds = number.Bounds;
            context.DrawRoundedRectangle(new SolidColorBrush(_haloColor), new Pen(_accentBrush, 2), number.Bounds, 4, 4);
            context.DrawText(number.Text, number.Bounds.TopLeft + new Vector(7, 3));
        }
        if (HasObservedSequenceOverlay && SnapshotSource?.Latest is { } snapshot)
        {
            ObservedSequenceConnectionOverlay.Draw(this, context, snapshot, IsArchivedEventScene ? null : ActiveObservedSequenceRunId, (id, deviceId, unitId) =>
            {
                if (ItemsSource?.Any(item => item.Id == id && item.BehaviorBindingId == deviceId && item.Component?.UnitId == unitId) != true)
                    return null;
                return _model.GetPartBounds(id) is { } bounds ? ProjectToScreen(bounds.CenterX, bounds.CenterY, bounds.MaxZ) : null;
            });
        }
        else ObservedSequenceConnectionOverlay.Stop(this);
        if (PickSession is not { } session) return;
        if (!session.IsValid) { _ = Dispatcher.InvokeAsync(session.Cancel); return; }
        MachineSceneViewport.DrawPickCandidates(this, context, session, GetPickBounds());
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_targetDrag is not null) { e.Handled = true; return; }
        if (UsesSimulationSelectionStyle)
        {
            if (_dragButton is not null) return;
            var oldZoom = SimulationZoom;
            SetCurrentValue(IsFollowingProperty, false);
            SetSimulationZoom(oldZoom * Math.Exp(Math.Clamp(e.Delta, -240, 240) * .002));
            var delta = (e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2)) * (1 - SimulationZoom / oldZoom);
            if (delta != default) PanBy(delta.X, delta.Y);
        }
        else
        {
            // 시뮬레이션 보기와 같이 포인터 아래 점이 제자리에 남도록 확대 · 축소한다(직교 투영이라 화면 배율은 궤도 거리에 반비례).
            var oldDistance = _distance;
            ZoomBy(e.Delta);
            var delta = (e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2)) * (1 - oldDistance / _distance);
            if (delta != default) PanBy(delta.X, delta.Y);
        }
        e.Handled = true;
    }

    private void PanBy(double deltaX, double deltaY)
    {
        NoteUserView();
        if (ActualHeight < 2) return;
        _cameraMoved = true;
        SetCurrentValue(IsSelectionFollowingProperty, false);
        TranslateCamera(deltaX, deltaY);
        RequestRender();
    }

    private void TranslateCamera(double deltaX, double deltaY)
    {
        if (ActualHeight < 2) return;
        var scale = 2 * _distance * Math.Tan(FieldOfViewDegrees * Math.PI / 360) / ActualHeight;
        var (sinYaw, cosYaw, sinPitch, cosPitch) = (Math.Sin(_yaw * Math.PI / 180), Math.Cos(_yaw * Math.PI / 180), Math.Sin(_pitch * Math.PI / 180), Math.Cos(_pitch * Math.PI / 180));
        _targetX += -cosYaw * deltaX * scale + -sinYaw * sinPitch * deltaY * scale;
        _targetZ += sinYaw * deltaX * scale + -cosYaw * sinPitch * deltaY * scale;
        _targetY += cosPitch * deltaY * scale;
    }

    // 이름표 요소 하나(부품 id별로 재사용). 글자가 바뀔 때만 다시 잰다.
    private sealed class LabelVisual
    {
        public Border Box = null!;
        public SceneLabelHalo Halo = null!;
        public Line Leader = null!;
        // 몸체 기준 자리(시안 R446)로 옮겼을 때 몸체 가장자리 쪽 지시선 끝 점(시안 R5F5 r=3).
        public Ellipse LeaderDot = null!;
        public Run NameRun = null!;
        public Run NoteRun = null!;
        public Run StatusRun = null!;
        public string Name = string.Empty;
        public string Code = string.Empty;
        public string? Note;
        public string? Status;
        public bool StatusHidden;
        public bool Material;
        public Scene3DStatusTone Tone;
        public bool Selected;
        public bool Alarm;
        public bool Applied;
        public bool Used;
        public bool Shown;
        public string Text = string.Empty;
        public Size Size;
    }

    // OwnerId: 이름표가 속한 장치 id(부품은 자기 id, 글자 표지는 표지가 달린 장치 id). 자기 장치 몸체는 피하지 않는다.
    private readonly record struct LabelCandidate(Scene3DPart Part, Point Anchor, double Depth, bool IsSelected, string OwnerId);

    // 이름표 색은 테마 브러시(Surface.Raised 0.9 불투명 · Border.Default · Text.* · State.* · Accent.Primary)에서 읽는다. 못 찾으면 밝은 테마 기본색.
    private void ResolveLabelBrushes()
    {
        Color Read(string key, byte r, byte g, byte b) => TryFindResource(key) is SolidColorBrush brush ? brush.Color : Color.FromRgb(r, g, b);
        Brush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        // 시안 이름표는 상자 없이 글자 + 밝은 후광이다(A2 S1~S4). 후광 · 선택 글자 · 종류별 글자색은 Ovl.* 토큰에서 읽는다.
        Color ReadToken(SceneGuideMetrics.BrushToken token) => Read(token.Key, token.Fallback.R, token.Fallback.G, token.Fallback.B);
        _haloColor = ReadToken(SceneGuideMetrics.Halo);
        _selectedTextBrush = Freeze(ReadToken(SceneGuideMetrics.SelectedText));
        _unitLabelBrush = Freeze(ReadToken(SceneGuideMetrics.UnitLabel));
        _feedLabelBrush = Freeze(ReadToken(SceneGuideMetrics.FeedLabel));
        _okLabelBrush = Freeze(ReadToken(SceneGuideMetrics.OkLabel));
        _ngLabelBrush = Freeze(ReadToken(SceneGuideMetrics.NgLabel));
        _pushLabelBrush = Freeze(ReadToken(SceneGuideMetrics.PushLabel));
        _sceneTextBrush = Freeze(ReadToken(SceneGuideMetrics.ScaleText));
        _textBrush = Freeze(Read("Text.Primary", 0x1F, 0x29, 0x33));
        _mutedBrush = Freeze(Read("Text.Secondary", 0x5F, 0x6B, 0x7A));
        _onBrush = Freeze(Read("State.Running", 0x2F, 0xB3, 0x6D));
        _faultBrush = Freeze(Read("State.Fault", 0xD6, 0x45, 0x45));
        var accent = Read("Accent.Primary", 0x0E, 0x9F, 0x8E);
        _accentBrush = Freeze(accent);
        _focusBorder.BorderBrush = _accentBrush;
        _accentColor = [accent.R / 255f, accent.G / 255f, accent.B / 255f];
        // 실행 표시: 원 채움 Ovl.n2 · 불투명도 .22, 글자 후광 Ovl.n0, 글자색은 어두운 후광이면 밝힌다(SceneExecutionMarks.ResolveTextColor).
        _executionHaloColor = Read(SceneExecutionMarks.HaloTokenKey, 0xFF, 0xFF, 0xFF);
        var ringFill = new SolidColorBrush(Read(SceneExecutionMarks.FillTokenKey, 0xF1, 0xF5, 0xF9)) { Opacity = SceneExecutionMarks.FillOpacity };
        ringFill.Freeze();
        _executionRingFill = ringFill;
        _executionTextBrush = Freeze(SceneExecutionMarks.ResolveTextColor(_executionHaloColor));
        // 브러시가 바뀌었으니 이름표 요소는 새로 만든다(드문 경우: 활성화 때만).
        _labelCanvas.Children.Clear();
        _labelVisuals.Clear();
        _executionMarkVisuals.Clear();
        _ioTagGroups.Clear();
        BuildGuideVisuals(
            SceneGuideMetrics.Axis.Select(token => Freeze(ReadToken(token))).ToArray(),
            Freeze(ReadToken(SceneGuideMetrics.ScaleText)), Freeze(ReadToken(SceneGuideMetrics.Selection)), Freeze(Read("Surface.Raised", 0x20, 0x28, 0x33)));
    }

    private void BuildGuideVisuals(Brush[] axis, Brush scale, Brush selection, Brush handleFill)
    {
        _guideCanvas.Children.Clear();
        _highlightOutline.SetResourceReference(Border.BorderBrushProperty, "Ovl.cta-bg");
        _guideCanvas.Children.Add(_highlightOutline);
        for (var index = 0; index < 3; index++)
        {
            _axisLines[index] = new Line { Stroke = axis[index], StrokeThickness = SceneGuideMetrics.AxisThickness, Visibility = Visibility.Collapsed };
            _axisTexts[index] = new TextBlock { Text = SceneGuideMetrics.AxisNames[index], Foreground = axis[index], FontSize = SceneGuideMetrics.AxisFontSize, FontWeight = FontWeights.Bold, Visibility = Visibility.Collapsed };
            _guideCanvas.Children.Add(_axisLines[index]);
            _guideCanvas.Children.Add(_axisTexts[index]);
        }

        _scaleBar = new Rectangle { Height = SceneGuideMetrics.ScaleBarHeight, Fill = scale, Visibility = Visibility.Collapsed };
        _scaleText = new TextBlock { Foreground = scale, FontSize = SceneGuideMetrics.ScaleFontSize, Visibility = Visibility.Collapsed };
        _selectionBrush = selection;
        _selectionRect = new Border { BorderBrush = UsesBlueSelection ? SimulationSelectionBrush : selection, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(SceneGuideMetrics.SelectionCornerRadius), Visibility = Visibility.Collapsed };
        _guideCanvas.Children.Add(_scaleBar);
        for (var index = 0; index < _scaleTicks.Length; index++)
        {
            var tick = new Rectangle { Width = SceneGuideMetrics.ScaleTickWidth, Height = SceneGuideMetrics.ScaleTickHeight, Fill = scale, Visibility = Visibility.Collapsed };
            _scaleTicks[index] = tick;
            _guideCanvas.Children.Add(tick);
        }
        _guideCanvas.Children.Add(_scaleText);
        _observationUnitOutline.Stroke = _accentBrush;
        _observationUnitOutline.Data = _observationUnitGeometry;
        _guideCanvas.Children.Add(_observationUnitOutline);
        _guideCanvas.Children.Add(_selectionRect);
        _selectionRect.RenderTransformOrigin = new Point(0, 0);
        _selectionRect.RenderTransform = new TransformGroup { Children = { _selectionScale, _selectionShift } };
        _selectionRipple = new Ellipse { Width = SelectionRippleSize, Height = SelectionRippleSize, Stroke = selection, StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _rippleScale };
        _guideCanvas.Children.Add(_selectionRipple);

        // 사각형 선택 영역: 2D 뷰와 같은 강조색 점선 테두리 + 12% 반투명 채움. 위치는 ShowMarquee가 옮긴다.
        var marqueeFill = _accentBrush.Clone();
        marqueeFill.Opacity = 0.12;
        marqueeFill.Freeze();
        _marqueeRect = new Rectangle { Stroke = _accentBrush, StrokeThickness = 1, StrokeDashArray = [4, 3], Fill = marqueeFill, Visibility = Visibility.Collapsed };
        _guideCanvas.Children.Add(_marqueeRect);

        // 선택 변형 핸들(2D DrawTransformHandleSet과 같은 모양): 다중 선택 경계 윤곽, 위쪽 변 중심 → 회전 핸들 선, 모서리 8x8 사각형 4개, 지름 10 회전 원. 선택 윤곽 색 테두리 + 배경색 채움. 위치는 UpdateTransformHandles가 옮긴다.
        _handleBounds = new Rectangle { Stroke = selection, StrokeThickness = 1, Visibility = Visibility.Collapsed };
        _handleLine = new Line { Stroke = selection, StrokeThickness = 1, Visibility = Visibility.Collapsed };
        _handleSquares = Enumerable.Range(0, 4).Select(_ => new Rectangle { Width = 8, Height = 8, Stroke = selection, StrokeThickness = 1, Fill = handleFill, Visibility = Visibility.Collapsed }).ToArray();
        _handleKnob = new Ellipse { Width = 10, Height = 10, Stroke = selection, StrokeThickness = 1, Fill = handleFill, Visibility = Visibility.Collapsed };
        _guideCanvas.Children.Add(_handleBounds);
        _guideCanvas.Children.Add(_handleLine);
        foreach (var square in _handleSquares) _guideCanvas.Children.Add(square);
        _guideCanvas.Children.Add(_handleKnob);
    }

    private void UpdateTransformHandles(CameraFrame camera)
    {
        var set = GetTransformHandleSet(camera);
        var visibility = set is null ? Visibility.Collapsed : Visibility.Visible;
        _handleLine.Visibility = _handleKnob.Visibility = visibility;
        foreach (var square in _handleSquares) square.Visibility = visibility;
        _handleBounds.Visibility = set is { IsMulti: true } ? Visibility.Visible : Visibility.Collapsed;
        if (set is null) return;
        (_handleLine.X1, _handleLine.Y1, _handleLine.X2, _handleLine.Y2) = (set.TopCenter.X, set.TopCenter.Y, set.Centers[4].X, set.Centers[4].Y);
        for (var index = 0; index < 4; index++)
        {
            Canvas.SetLeft(_handleSquares[index], set.Centers[index].X - 4);
            Canvas.SetTop(_handleSquares[index], set.Centers[index].Y - 4);
        }

        Canvas.SetLeft(_handleKnob, set.Centers[4].X - 5);
        Canvas.SetTop(_handleKnob, set.Centers[4].Y - 5);
        var bounds = new Rect(set.Centers[0], set.Centers[2]);
        Canvas.SetLeft(_handleBounds, bounds.Left);
        Canvas.SetTop(_handleBounds, bounds.Top);
        _handleBounds.Width = bounds.Width;
        _handleBounds.Height = bounds.Height;
    }

    // 유닛 바닥판(선택 장치의 유닛, 없으면 첫 유닛)의 뒤 왼쪽 모서리를 원점으로 +X · +Y · +Z 방향을 화면 길이 48 px 선으로 그린다. 길이는 화면 기준이라 확대해도 같다.
    private void UpdateAxisGuide(in CameraFrame camera)
    {
        var unitId = SelectedItem?.UnitId;
        Scene3DPart? plate = null;
        foreach (var part in _model.Parts)
        {
            if (part.Kind != LayoutItemKind.MachineFrame || !part.Id.StartsWith("__unit-plate-", StringComparison.Ordinal)) continue;
            if (plate is null || part.UnitId == unitId) plate = part;
            if (part.UnitId == unitId) break;
        }

        var bounds = default(Scene3DBounds);
        var origin = default(Point);
        var shown = false;
        if (plate is not null && _model.GetPartBounds(plate.Id) is { } found)
        {
            bounds = found;
            shown = !UsesSimulationSelectionStyle && TryProject(bounds.MinX, bounds.MinY, bounds.MaxZ, camera, out origin, out _);
        }

        const double probe = SceneGuideMetrics.AxisProbeLengthMm;
        for (var index = 0; index < 3; index++)
        {
            var tip = default(Point);
            var end = default(Point);
            var labelCenter = default(Point);
            var visible = shown && TryProject(bounds.MinX + (index == 0 ? probe : 0), bounds.MinY + (index == 1 ? probe : 0), bounds.MaxZ + (index == 2 ? probe : 0), camera, out tip, out _)
                && SceneGuideMetrics.TryGetAxisGuide(origin, tip, out end, out labelCenter);
            _axisLines[index].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            _axisTexts[index].Visibility = visible && !HideEquipmentText ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            (_axisLines[index].X1, _axisLines[index].Y1, _axisLines[index].X2, _axisLines[index].Y2) = (origin.X, origin.Y, end.X, end.Y);
            // 글자(대략 18 x 14)는 선 끝 바깥쪽에 둔다.
            Canvas.SetLeft(_axisTexts[index], labelCenter.X - 9);
            Canvas.SetTop(_axisTexts[index], labelCenter.Y - 7);
        }
    }

    // 장면 왼쪽 아래: 눈-목표 거리에서의 화면 배율로 막대 길이를 구하고, 길이가 157 px에 가장 가까운 눈금(10~10000 mm)을 고른다.
    private void UpdateScaleBar()
    {
        if (_scaleBar is null) return;
        var pixelsPerMm = ActualHeight / 2 / (Math.Tan(FieldOfViewDegrees * Math.PI / 360) * _distance);
        if (UsesSimulationSelectionStyle)
        {
            var camera = GetCameraFrame();
            pixelsPerMm *= Math.Sqrt(camera.RightX * camera.RightX + camera.UpX * camera.UpX);
        }
        if (!double.IsFinite(pixelsPerMm) || pixelsPerMm <= 0) return;

        var mm = SceneGuideMetrics.PickScaleBarMm(pixelsPerMm);
        var length = mm * pixelsPerMm;
        var (x, y) = SceneGuideMetrics.ScaleBarPosition(this, UsesSimulationSelectionStyle ? SimulationProgressOverlay : null, length);
        _scaleBar.Width = length;
        _scaleText.Text = UsesSimulationSelectionStyle ? SceneGuideMetrics.SimulationScaleBarText(mm) : SceneGuideMetrics.ScaleBarText(mm);
        // 처음에는 Collapsed라 Measure 결과가 0이 된다. 글자 위치(막대 위 · 가운데)를 첫 그리기부터 맞추려면 먼저 보이게 해야 한다.
        _scaleBar.Visibility = _scaleText.Visibility = Visibility.Visible;
        _scaleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // 시퀀스 편집 칸처럼 바닥 요소(LabelFooterElement: 왼쪽 범례 · 오른쪽 선택 카드)가 장면 안에 겹쳐 있으면, 막대와 글자를 실제로 겹치는 자식(범례)의 위로만 올린다.
        // 바닥 묶음 전체 높이로 올리면 오른쪽 선택 카드 줄만큼 더 떠서 장면 이름표와 부딪혔다. 장비 배치의 바닥 영역은 장면 밖 행이라 자리가 그대로다.
        if (!UsesSimulationSelectionStyle && LabelFooterElement is { } footerElement)
        {
            var blockers = footerElement is Panel panel
                ? panel.Children.OfType<FrameworkElement>().Select(TryGetElementBounds).OfType<Rect>().ToList()
                : TryGetElementBounds(footerElement) is { } whole ? [whole] : [];
            for (var pass = 0; pass < blockers.Count; pass++)
            {
                var barTop = y - _scaleText.DesiredSize.Height - 2;
                var barBottom = y + SceneGuideMetrics.ScaleBarHeight;
                var hit = blockers.FirstOrDefault(rect => x < rect.Right && x + length > rect.Left && barTop < rect.Bottom && barBottom > rect.Top);
                if (hit.IsEmpty || hit == default) break;
                y = Math.Max(_scaleText.DesiredSize.Height + 4, hit.Top - SceneGuideMetrics.ScaleBarCardGap - SceneGuideMetrics.ScaleBarHeight);
            }
        }
        Canvas.SetLeft(_scaleBar, x);
        Canvas.SetTop(_scaleBar, y);
        Canvas.SetLeft(_scaleText, x + (length - _scaleText.DesiredSize.Width) / 2);
        Canvas.SetTop(_scaleText, y - _scaleText.DesiredSize.Height - (UsesSimulationSelectionStyle ? 7 : 2));
        for (var index = 0; index < _scaleTicks.Length; index++)
        {
            var tick = _scaleTicks[index];
            tick.Visibility = UsesSimulationSelectionStyle ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(tick, x + (index == 0 ? 0 : length - SceneGuideMetrics.ScaleTickWidth));
            Canvas.SetTop(tick, y + (SceneGuideMetrics.ScaleBarHeight - SceneGuideMetrics.ScaleTickHeight) / 2);
        }
        _scaleBar.Visibility = _scaleText.Visibility = Visibility.Visible;
    }

    // 선택 장치 범위 상자 8 꼭짓점을 화면에 투영한 경계에 1 px 사각형을 겹친다. 꼭짓점 하나라도 눈 뒤면 숨긴다.
    private void UpdateSelectionRect(in CameraFrame camera)
    {
        UpdateObservationUnitOutline(camera);
        var shown = false;
        var hasBounds = false;
        if (SelectedItem is { } item && _model.GetPartBounds(item.Id) is { } bounds)
        {
            hasBounds = true;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            shown = true;
            for (var corner = 0; corner < 8 && shown; corner++)
            {
                shown = TryProject((corner & 1) == 0 ? bounds.MinX : bounds.MaxX, (corner & 2) == 0 ? bounds.MinY : bounds.MaxY, (corner & 4) == 0 ? bounds.MinZ : bounds.MaxZ, camera, out var point, out _);
                (left, top, right, bottom) = (Math.Min(left, point.X), Math.Min(top, point.Y), Math.Max(right, point.X), Math.Max(bottom, point.Y));
            }

            if (shown)
            {
                Canvas.SetLeft(_selectionRect, left - 2);
                Canvas.SetTop(_selectionRect, top - 2);
                _selectionRect.Width = right - left + 4;
                _selectionRect.Height = bottom - top + 4;
                var box = new Rect(left - 2, top - 2, right - left + 4, bottom - top + 4);
                var id = SelectedItem!.Id;
                if (_lastSelectionBox is { } previous && box.Width > 0 && box.Height > 0 && ShouldPlaySelectionMotion(_lastSelectionId, id, OvlMotion.IsReduced)) PlaySelectionMotion(previous, box);
                (_lastSelectionId, _lastSelectionBox) = (id, box);
            }
        }

        // 선택이 없거나 범위가 없으면 기억을 비운다. 투영만 실패한 경우(범위는 있음)는 유지해 다시 보일 때 이전 자리에서 시작한다.
        if (!hasBounds) (_lastSelectionId, _lastSelectionBox) = (null, null);
        _selectionRect.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateObservationUnitOutline(in CameraFrame camera)
    {
        var boxes = _observationUnitGeometry.Children;
        var count = 0;
        if (UsesSimulationSelectionStyle && SelectedItem is null && ObservationUnitId is { } unitId)
        {
            foreach (var part in _model.Parts)
            {
                if (part.UnitId != unitId || !part.IsSelectable || part.Kind is LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece
                    || !TryGetScreenBox(part.Id, camera, out var box)) continue;
                var rect = Rect.Inflate(box, 2, 2);
                if (count == boxes.Count) boxes.Add(new RectangleGeometry(rect, 2, 2));
                else ((RectangleGeometry)boxes[count]).Rect = rect;
                count++;
            }
        }
        while (boxes.Count > count) boxes.RemoveAt(boxes.Count - 1);
    }

    private const double SelectionRippleSize = 48;

    // 모션 시작 조건: 이전 선택 id가 있고 새 id와 다르며 모션 줄이기가 아닐 때(카메라 이동 등 같은 장치의 위치 변화는 제외).
    internal static bool ShouldPlaySelectionMotion(string? lastId, string newId, bool reduced) => lastId is not null && lastId != newId && !reduced;

    private void PlaySelectionMotion(Rect previous, Rect next)
    {
        var smooth = new KeySpline(0.22, 1, 0.36, 1);
        var move = TimeSpan.FromMilliseconds(200);
        static DoubleAnimationUsingKeyFrames Spline(double from, double to, TimeSpan duration, KeySpline spline) => new()
        {
            KeyFrames = { new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)), new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), spline) },
        };

        _selectionShift.BeginAnimation(TranslateTransform.XProperty, Spline(previous.X - next.X, 0, move, smooth));
        _selectionShift.BeginAnimation(TranslateTransform.YProperty, Spline(previous.Y - next.Y, 0, move, smooth));
        _selectionScale.BeginAnimation(ScaleTransform.ScaleXProperty, Spline(previous.Width / next.Width, 1, move, smooth));
        _selectionScale.BeginAnimation(ScaleTransform.ScaleYProperty, Spline(previous.Height / next.Height, 1, move, smooth));

        // 물결: 새 사각형 중심에서 320ms ease-out(cubic-bezier(0,0,.58,1))로 퍼지며 사라진다.
        var ripple = TimeSpan.FromMilliseconds(320);
        var easeOut = new KeySpline(0, 0, 0.58, 1);
        Canvas.SetLeft(_selectionRipple, next.X + next.Width / 2 - SelectionRippleSize / 2);
        Canvas.SetTop(_selectionRipple, next.Y + next.Height / 2 - SelectionRippleSize / 2);
        _selectionRipple.Visibility = Visibility.Visible;
        _rippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, Spline(0.3, 1.5, ripple, easeOut));
        _rippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, Spline(0.3, 1.5, ripple, easeOut));
        var fade = Spline(0.65, 0, ripple, easeOut);
        var rippleElement = _selectionRipple;
        fade.Completed += (_, _) => { if (ReferenceEquals(rippleElement, _selectionRipple)) rippleElement.Visibility = Visibility.Collapsed; };
        _selectionRipple.BeginAnimation(OpacityProperty, fade);
    }

    private void UpdateGuides()
    {
        if (_scaleBar is null || ActualWidth < 2 || ActualHeight < 2) return;
        var camera = GetCameraFrame();
        UpdateAxisGuide(camera);
        UpdateScaleBar();
        UpdateSelectionRect(camera);
        UpdateTransformHandles(camera);
        UpdateHighlightOutline(camera);
    }

    private void UpdateHighlightOutline(in CameraFrame camera)
    {
        _highlightOutline.Visibility = Visibility.Collapsed;
        if (HighlightedItemId is not { } id || !TryGetScreenBox(id, camera, out var box)) return;
        var viewport = new Rect(0, 0, ActualWidth, ActualHeight);
        if (box.IsEmpty || !viewport.Contains(box)) return;

        box.Inflate(3, 3);
        _highlightOutline.Width = box.Width;
        _highlightOutline.Height = box.Height;
        Canvas.SetLeft(_highlightOutline, box.Left);
        Canvas.SetTop(_highlightOutline, box.Top);
        _highlightOutline.Visibility = Visibility.Visible;
    }

    private LabelVisual GetLabelVisual(string partId)
    {
        if (_labelVisuals.TryGetValue(partId, out var existing)) return existing;
        var nameRun = new Run { FontSize = UnselectedLabelFontSize, FontWeight = FontWeights.Medium, Foreground = _textBrush };
        var noteRun = new Run { FontSize = UnselectedLabelFontSize, Foreground = _mutedBrush };
        var statusRun = new Run { FontSize = UnselectedLabelFontSize, FontWeight = FontWeights.Bold };
        var text = new TextBlock { FontSize = UnselectedLabelFontSize, IsHitTestVisible = false };
        text.Inlines.Add(nameRun);
        text.Inlines.Add(noteRun);
        text.Inlines.Add(statusRun);
        // 상자 대신 글자 둘레에 단색 후광을 둔다. 시안(stroke 3px · paint-order:stroke)과 같게 글자 윤곽을 굵은 펜으로 글자 뒤에 그린다.
        // 예전 번짐 그림자(BlurRadius 3)는 가장자리가 옅어 컨베이어 위 글자가 묻혔다. 후광은 측정 크기에 영향을 주지 않는다.
        var halo = new SceneLabelHalo(text, _haloColor, LabelHaloThickness);
        var stack = new Grid { IsHitTestVisible = false };
        stack.Children.Add(halo);
        stack.Children.Add(text);
        // Collapsed 요소는 Measure가 크기 0을 돌려줘 겹침 검사가 빈 사각형으로 되므로, 이름표 상자는 숨길 때도 Hidden(크기는 그대로 측정)으로 둔다.
        var box = new Border { Child = stack, Padding = new Thickness(4, 1, 4, 1), Visibility = Visibility.Hidden, IsHitTestVisible = false };
        var leader = new Line { Stroke = _mutedBrush, StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var dot = new Ellipse { Width = 6, Height = 6, Fill = BodyLeaderBrush, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _labelCanvas.Children.Add(leader);
        _labelCanvas.Children.Add(dot);
        _labelCanvas.Children.Add(box);
        return _labelVisuals[partId] = new LabelVisual { Box = box, Halo = halo, Leader = leader, LeaderDot = dot, NameRun = nameRun, NoteRun = noteRun, StatusRun = statusRun };
    }

    // 시안 R5F5 지시선: stroke #108e9c · 1.5 px · 점선 3 2, 몸체 쪽 끝 점 r=3 같은 색.
    private static readonly Brush BodyLeaderBrush = FreezeArmBrush(0x108E9C);
    private static readonly DoubleCollection BodyLeaderDash = CreateBodyLeaderDash();

    private static DoubleCollection CreateBodyLeaderDash()
    {
        // WPF 점선 길이는 선 두께 배수다(3 px · 2 px ÷ 1.5).
        var dash = new DoubleCollection { 2, 4d / 3 };
        dash.Freeze();
        return dash;
    }

    // 시안 장면 글자 txt(): stroke-width 3. 펜은 윤곽 양쪽으로 반씩 퍼지므로 글자 밖으로 1.5px 후광이 남는다.
    private const double LabelHaloThickness = 3;

    private Brush GetLabelBrush(Scene3DPart part) =>
        part.Id.EndsWith(Scene3DModelBuilder.PusherDirectionMarkerSuffix, StringComparison.Ordinal) ? _pushLabelBrush
        : part.Kind switch
        {
            LayoutItemKind.FeedPosition => _feedLabelBrush,
            LayoutItemKind.ExitPosition => part.IsNgExit ? _ngLabelBrush : _okLabelBrush,
            LayoutItemKind.MachineFrame => _unitLabelBrush,
            // 시안 txt()의 기본 글자색은 --scene-text(#47637d)다. 본문용 Text.Primary는 장면 위에서 너무 진해 시안과 달랐다.
            _ => _sceneTextBrush
        };

    private void ApplyLabelText(LabelVisual visual, Scene3DPart part, bool selected, string code, bool alarm)
    {
        if (!selected) code = string.Empty;
        var largePresentation = UseEquipmentPresentation || UsesSimulationSelectionStyle;
        var fontSize = largePresentation ? selected ? 18 : 14 : selected ? SelectedLabelFontSize : UnselectedLabelFontSize;
        bool material = !selected && _lastSnapshot is SimulationSnapshot snapshot && snapshot.MaterialPositions.Any(position =>
            position.Id == part.Id || IsProduct(part) && position.UnitId == part.UnitId);
        if (visual.Applied && visual.NameRun.FontSize == fontSize && visual.Selected == selected && visual.Alarm == alarm && visual.Code == code && visual.Tone == part.Tone && visual.Name == part.Name && visual.Status == part.Status && visual.Note == part.Note && visual.StatusHidden == HideStatusText && visual.Material == material) return;
        visual.Material = material;
        visual.Alarm = alarm;
        (visual.Applied, visual.Selected, visual.Code, visual.Tone, visual.Name, visual.Status, visual.Note, visual.StatusHidden) = (true, selected, code, part.Tone, part.Name, part.Status, part.Note, HideStatusText);
        // 선택 이름표는 "{이름} · {화면 태그}"만(시안 "검사 컨베이어 · CV-01"). 태그는 장치 목록 줄과 같은 ChannelCodeResolver 값이고, 태그가 없는 종류(프레임 · 조명 · 옛 형식 등)는
        // 부품 ID를 쓰지 않고 이름만 보인다(사용자 지시 2026-12-03). 테두리는 강조색 1.5 px다. 그 밖에는 이름 + 상태(굵게, 톤 색). 고정 글자(Note)는 이름 뒤 상태 앞에 둔다.
        var name = alarm ? $"{OpenVisionLanguageService.T("Runtime.Alarm")} · {part.Name}" : part.Name;
        visual.NameRun.Text = selected && code.Length > 0 ? $"{name} · {code}" : name;
        visual.NoteRun.Text = string.IsNullOrEmpty(part.Note) ? string.Empty : " " + part.Note;
        visual.StatusRun.Text = !selected && !HideStatusText && !string.IsNullOrEmpty(part.Status) ? " " + part.Status : string.Empty;
        visual.StatusRun.Foreground = part.Tone switch
        {
            Scene3DStatusTone.On => _onBrush,
            Scene3DStatusTone.Fault => _faultBrush,
            Scene3DStatusTone.Accent => _accentBrush,
            Scene3DStatusTone.Muted => _mutedBrush,
            _ => _textBrush
        };
        // 시안(A2 S2 · S3): 고른 이름표는 13/SemiBold Ovl.n9이고 투입 · OK 배출 · NG 배출 · 푸셔 방향 · 유닛 이름만 종류색이다. 테두리는 없다.
        // 고르지 않은 장치 이름표는 12/Medium이다(사용자 결정 D3 = c, 2026-12-05. 예전 11/400). 큰 표시(장비 배치 · 시뮬레이션 14/18)의 굵기는 그대로 둔다.
        visual.NameRun.Foreground = alarm ? _faultBrush : selected ? _selectedTextBrush : GetLabelBrush(part);
        visual.NameRun.FontWeight = selected ? FontWeights.SemiBold : largePresentation ? FontWeights.Normal : FontWeights.Medium;
        visual.NameRun.FontSize = fontSize;
        visual.NoteRun.FontSize = visual.StatusRun.FontSize = fontSize;
        visual.Text = visual.NameRun.Text + visual.NoteRun.Text + visual.StatusRun.Text;
        visual.Box.MinWidth = 0;
        visual.Size = MeasureFresh(visual.Box);
        if ((material || selected) && visual.Halo.GetRenderedBounds() is { IsEmpty: false } painted)
        {
            // 재료 상태/칸 주석과 선택 이름표는 실제 그리는 윤곽·후광과 FormattedText 폭이 상자 안에 완전히 들어오도록 예약한다.
            var padding = visual.Box.Padding;
            var contentRight = selected ? Math.Max(painted.Right, MeasureLabelTextWidth(visual)) : painted.Right;
            visual.Size = new Size(Math.Max(visual.Size.Width, Math.Ceiling(padding.Left + contentRight + padding.Right)),
                Math.Max(visual.Size.Height, Math.Ceiling(padding.Top + painted.Bottom + padding.Bottom)));
            if (selected) visual.Box.MinWidth = visual.Size.Width;
        }
        visual.Halo.InvalidateVisual();
    }

    private double MeasureLabelTextWidth(LabelVisual visual)
    {
        if (visual.Box.Child is not Panel panel || panel.Children.Count < 2 || panel.Children[1] is not TextBlock textBlock) return 0;
        var runs = textBlock.Inlines.OfType<Run>().Where(run => !string.IsNullOrEmpty(run.Text)).ToArray();
        if (runs.Length == 0) return 0;
        var formatted = new FormattedText(string.Concat(runs.Select(run => run.Text)), CultureInfo.CurrentUICulture, textBlock.FlowDirection,
            new Typeface(textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight, textBlock.FontStretch),
            textBlock.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var start = 0;
        foreach (var run in runs)
        {
            formatted.SetFontSize(run.FontSize, start, run.Text.Length);
            formatted.SetFontWeight(run.FontWeight, start, run.Text.Length);
            start += run.Text.Length;
        }

        return formatted.Width;
    }

    // 글자 · 글자 크기를 바꾼 직후 상자를 바로 Measure하면 WPF는 무효화된 TextBlock 위의 Border · Grid가 아직 유효하다고 보고 예전 측정값을 돌려준다
    // (자식의 크기 변화는 다음 레이아웃 단계에서야 부모에 전해진다). 그래서 장치를 고르면(14 → 18 px, " · CV-01" 추가) 겹침 검사가 예전 폭으로 이뤄져
    // 뒤 이름표가 선택 이름표 뒷부분 위에 놓였다(시각 QA N-01). 상자 · 묶음 · 자식을 모두 무효화한 뒤 잰다.
    private static Size MeasureFresh(Border box)
    {
        box.InvalidateMeasure();
        if (box.Child is Panel panel)
        {
            panel.InvalidateMeasure();
            foreach (UIElement child in panel.Children) child.InvalidateMeasure();
        }

        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return box.DesiredSize;
    }

    private static readonly Brush ArmRedBrush = FreezeArmBrush(0xB3261E), ArmDashBrush = FreezeArmBrush(0xD9534F), ArmWhiteBrush = FreezeArmBrush(0xFFFFFF);

    private static Brush FreezeArmBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush GroupIdleBrush = FreezeArmBrush(0xA6B9C3);

    /// <summary>그룹 멤버 범위 전체에 margin을 더한 바닥 사각형(축 정렬). 멤버가 없으면 null.</summary>
    internal static (double MinX, double MinY, double MaxX, double MaxY)? GroupOutlineRect(IEnumerable<Scene3DBounds> members, double margin)
    {
        var list = members.ToArray();
        return list.Length == 0 ? null : (list.Min(b => b.MinX) - margin, list.Min(b => b.MinY) - margin, list.Max(b => b.MaxX) + margin, list.Max(b => b.MaxY) + margin);
    }

    // spec5:418 · 시안 layoutOverlay: 고른 장치가 속한 그룹 전체의 바닥 점선 외곽(장치 범위 + 25 mm). 활성 그룹은 강조색 두께 2, 아니면 #a6b9c3 두께 1.
    private void DrawGroupOutline(in CameraFrame camera)
    {
        if (SelectedItem is not { } selected || LayoutGroups?.FirstOrDefault(g => g.Members.Contains(selected.Id)) is not { } group) return;
        if (GroupOutlineRect(group.Members.Select(id => _model.GetPartBounds(id)).OfType<Scene3DBounds>(), 25) is not { } r) return;
        if (!TryProject(r.MinX, r.MinY, 0, camera, out var a, out _) || !TryProject(r.MaxX, r.MinY, 0, camera, out var b, out _)
            || !TryProject(r.MaxX, r.MaxY, 0, camera, out var c, out _) || !TryProject(r.MinX, r.MaxY, 0, camera, out var d, out _)) return;
        var active = group.Id == ActiveLayoutGroupId;
        var thickness = active ? 2.0 : 1.0;
        _armCanvas.Children.Add(new Polygon
        {
            Points = [a, b, c, d], Fill = null, IsHitTestVisible = false, StrokeThickness = thickness,
            Stroke = active ? TryFindResource("Accent.Primary") as Brush ?? FreezeArmBrush(0x3A8DFF) : GroupIdleBrush,
            StrokeDashArray = [6 / thickness, 5 / thickness]
        });
    }

    // 로봇 팔 경로 ↔ 카메라 기둥 겹침 경고: 장면이 그대로여도 회전 · 확대로 투영이 바뀌므로 이름표와 같이 그린 뒤마다 다시 놓는다(겹침은 보통 0~몇 건이라 매번 새로 만들어도 가볍다).
    private void UpdateArmOverlays()
    {
        _armCanvas.Children.Clear();
        _armTextRects.Clear();
        if (ActualWidth < 2 || ActualHeight < 2) return;
        var camera = GetCameraFrame();
        DrawGroupOutline(camera);
        if (_model.ArmOverlaps.Count == 0) return;
        var control = new Rect(0, 0, ActualWidth, ActualHeight);
        // 같은 카메라에 겹친 로봇이 둘 이상이면(R5X7) 글자는 한 번만 그리고 단추는 같은 제안을 건너뛴 채 아래로 쌓아 서로 가리지 않게 한다.
        var stacked = new Dictionary<string, int>();
        var offered = new HashSet<(string, bool, double)>();
        var textShown = new HashSet<string>();
        foreach (var overlap in _model.ArmOverlaps)
        {
            double left = overlap.HeadX - 9, right = overlap.HeadX + 9, back = Math.Min(overlap.PostY, overlap.HeadY) - 5, front = Math.Max(overlap.PostY, overlap.HeadY) + 5;
            if (TryProject(left, back, overlap.HeadTop, camera, out var a, out _) && TryProject(right, back, overlap.HeadTop, camera, out var b, out _)
                && TryProject(right, front, overlap.HeadTop, camera, out var c, out _) && TryProject(left, front, overlap.HeadTop, camera, out var d, out _))
            {
                _armCanvas.Children.Add(new Polygon { Points = [a, b, c, d], Stroke = ArmDashBrush, StrokeThickness = 1.4, StrokeDashArray = [4, 3], Fill = null, IsHitTestVisible = false });
            }

            if (!TryProject(overlap.HeadX, overlap.HeadY, overlap.HeadCenterZ, camera, out var head, out _)) continue;
            var anchor = new Point(head.X, head.Y - 48);
            if (!control.Contains(anchor)) continue;
            int stack = stacked.GetValueOrDefault(overlap.CameraId);
            var text = new TextBlock { Text = string.Format(OpenVisionLanguageService.T("Scene.View3DArmOverlap", "로봇 팔 경로가 {0} 기둥과 겹침", "Robot arm path overlaps {0} post"), overlap.CameraName), FontSize = 11, Foreground = ArmRedBrush, IsHitTestVisible = false };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (textShown.Add(overlap.CameraId))
            {
                Canvas.SetLeft(text, anchor.X - text.DesiredSize.Width / 2);
                Canvas.SetTop(text, anchor.Y - text.DesiredSize.Height);
                _armCanvas.Children.Add(text);
                _armTextRects.Add(new Rect(anchor.X - text.DesiredSize.Width / 2, anchor.Y - text.DesiredSize.Height, text.DesiredSize.Width, text.DesiredSize.Height));
            }

            if (overlap.Fix is not { } fix || !CanOfferArmFix || !offered.Add((overlap.CameraId, fix.IsX, fix.Value))) continue;
            stacked[overlap.CameraId] = stack + 1;
            var label = string.Format(OpenVisionLanguageService.T("Scene.View3DArmFixButton", "카메라를 {0} {1} mm로 옮기기", "Move camera to {0} {1} mm"), fix.IsX ? "X" : "Y", (Math.Round(fix.Value * 10) / 10 + 0d).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
            // 글자 폭은 재지 않고 시안 규칙대로 한글 11 · 그 밖 6.6 px로 어림한다.
            var button = new Border
            {
                Width = label.Sum(ch => ch is >= '가' and <= '힣' ? 11d : 6.6) + 14,
                Height = 19,
                Background = ArmWhiteBrush,
                BorderBrush = ArmRedBrush,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(3),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontSize = 11, Foreground = ArmRedBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }
            };
            var request = new Scene3DArmFixRequest(overlap.CameraId, overlap.CameraName, fix.IsX, fix.From, fix.Value);
            // 눌림을 여기서 끝내야 장면의 고르기 · 회전(OnMouseDown)으로 넘어가지 않는다.
            button.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (ArmFixRequestedCommand is { } command && command.CanExecute(request)) command.Execute(request);
            };
            Canvas.SetLeft(button, anchor.X - button.Width / 2);
            double buttonTop = anchor.Y + 5 + stack * (button.Height + 3);
            Canvas.SetTop(button, buttonTop);
            _armCanvas.Children.Add(button);
            _armTextRects.Add(new Rect(anchor.X - button.Width / 2, buttonTop, button.Width, button.Height));
        }
    }

    // 매 프레임 그린 뒤 이름표 자리를 다시 계산한다(요소 생성·측정 없이 위치만 옮긴다).
    private void UpdateLabels()
    {
        var started = Stopwatch.GetTimestamp();
        _visibleLabels.Clear();
        _placedLabels.Clear();
        _teachingCells.Clear();
        _placedLeaders.Clear();
        _supportBoxes.Clear();
        _bodyHulls.Clear();
        HiddenLabelCount = 0;
        _hiddenLabelIds.Clear();
        foreach (var visual in _labelVisuals.Values) visual.Used = false;
        _executionMarksLaidOut = false;
        LayoutLabels();
        foreach (var visual in _labelVisuals.Values)
        {
            if (visual.Used || !visual.Shown) continue;
            visual.Shown = false;
            visual.Box.Visibility = Visibility.Hidden;
            visual.Leader.Visibility = Visibility.Collapsed;
            visual.LeaderDot.Visibility = Visibility.Collapsed;
        }

        // 이름표를 그리지 않은 프레임(이름 끔 · 부품 없음)에도 실행 표시 원은 갱신한다.
        if (!_executionMarksLaidOut) UpdateExecutionMarks();
        MoveExecutionTextsOffLabels();
        UpdateIoTagChips();
        LastLabelLayoutMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    // 실행 중 장면 표시(SceneExecutionMarks) 요소 하나(유닛 id별로 재사용). 원은 항상, 글자는 이름 표시가 켜졌을 때만 보인다.
    private sealed class ExecutionMarkVisual
    {
        public Ellipse Ring = null!;
        public Border Box = null!;
        public TextBlock Text = null!;
        public SceneLabelHalo Halo = null!;
        public bool Used;
    }

    private readonly Dictionary<string, ExecutionMarkVisual> _executionMarkVisuals = new(StringComparer.Ordinal);
    private readonly List<(string UnitId, Point Center, Rect TextBounds, string Text)> _executionMarks = [];
    // 글자를 놓은 실행 표시마다 다시 놓을 때 쓸 값(_executionMarks 번호 · 글자 상자 · 원 중심 · 글자 크기 · 기준선 · 대상 몸체). MoveExecutionTextsOffLabels가 쓴다.
    private readonly List<(int Index, Border Box, Point Center, Size Size, double Baseline, Rect Body)> _executionTextPlacements = [];
    private Brush _executionRingFill = Brushes.Transparent, _executionTextBrush = Brushes.Black;
    private Color _executionHaloColor = Colors.White;

    /// <summary>마지막 프레임의 실행 표시(유닛 id · 원 중심 · 글자 범위 · 글자). 글자를 숨겼으면 범위는 비고 글자는 빈 문자열이다.</summary>
    internal IReadOnlyList<(string UnitId, Point Center, Rect TextBounds, string Text)> VisibleExecutionMarks => _executionMarks;

    private bool _executionMarksLaidOut;

    // 시안 executionSceneMarks: 실행 중인 유닛마다 지금 스텝 대상 장치(없으면 그 유닛 제품) 윗면 위 15 mm에 원을 두고, 글자는 원 위 → 아래 → 오른쪽 → 왼쪽 중
    // 이름표 · 피할 요소 · 장치 몸체와 겹치지 않는 첫 자리(r386Fix)에 둔다. 다 막히면 대상 몸체 바깥 위 · 오른쪽 · 왼쪽 · 아래, 그래도 막히면 이름표만 피하는 자리, 마지막은 원 위다.
    // 시안처럼(선택 이름표 다음, 장치 이름 표시 전에 xf.labels에 들어감) LayoutLabels가 선택 이름표를 놓은 직후 부르고, 뒤의 이름표들은 이 글자를 피한다.
    private void UpdateExecutionMarks()
    {
        _executionMarksLaidOut = true;
        _executionMarks.Clear();
        _executionTextPlacements.Clear();
        foreach (var mark in _executionMarkVisuals.Values) mark.Used = false;
        // 시안 curRun(): 진행 중인 실행이 있을 때만. 1사이클이 끝난 뒤 마지막 스냅샷의 시퀀스가 Running으로 남아 있어도 표시하지 않는다.
        if (!IsArchivedEventScene && ActiveObservedSequenceRunId is not null && ActualWidth >= 2 && ActualHeight >= 2)
        {
            var camera = GetCameraFrame();
            var control = new Rect(0, 0, ActualWidth, ActualHeight);
            foreach (var target in SceneExecutionMarks.GetTargets(_lastSnapshot as SimulationSnapshot, SequenceDefinitions))
            {
                if (GetExecutionAnchor(target, camera) is not { } found || !control.Contains(found.Center)) continue;
                var center = found.Center;
                var visual = GetExecutionMarkVisual(target.UnitId);
                var text = SceneExecutionMarks.Text(SceneExecutionMarks.UnitLabel(EquipmentUnits, SequenceDefinitions, target.UnitId), target.StepNumber, IsFollowing && ObservationUnitId == target.UnitId);
                if (visual.Text.Text != text)
                {
                    visual.Text.Text = text;
                    MeasureFresh(visual.Box);
                    visual.Halo.InvalidateVisual();
                }

                Canvas.SetLeft(visual.Ring, center.X - SceneExecutionMarks.RingRadius);
                Canvas.SetTop(visual.Ring, center.Y - SceneExecutionMarks.RingRadius);
                visual.Ring.Visibility = Visibility.Visible;
                visual.Used = true;
                // 시안: 이름 표시를 끄면 장면 글자를 모두 숨긴다(원은 남는다).
                if (!AreLabelsVisible)
                {
                    visual.Box.Visibility = Visibility.Hidden;
                    _executionMarks.Add((target.UnitId, center, Rect.Empty, string.Empty));
                    continue;
                }

                var size = visual.Box.DesiredSize;
                var baseline = visual.Text.FontFamily.Baseline * visual.Text.FontSize;
                var near = SceneExecutionMarks.TextCandidates(center, size, baseline);
                var own = found.Body;
                var rect = FindExecutionTextRect(center, size, baseline, own, control) ?? near[0];
                _executionTextPlacements.Add((_executionMarks.Count, visual.Box, center, size, baseline, own));
                Canvas.SetLeft(visual.Box, rect.X);
                Canvas.SetTop(visual.Box, rect.Y);
                visual.Box.Visibility = Visibility.Visible;
                _placedLabels.Add(rect);
                // 점선 원도 놓인 자리로 남겨 뒤에 놓는 장치 · 제품 이름표가 원을 덮지 않게 한다(시각 QA S-02). 글자 자리를 고른 뒤에 넣어 원 둘레 글자 후보는 그대로다.
                _placedLabels.Add(new Rect(center.X - SceneExecutionMarks.RingRadius, center.Y - SceneExecutionMarks.RingRadius, SceneExecutionMarks.RingRadius * 2, SceneExecutionMarks.RingRadius * 2));
                _executionMarks.Add((target.UnitId, center, rect, text));
            }
        }

        foreach (var mark in _executionMarkVisuals.Values)
        {
            if (mark.Used) continue;
            mark.Ring.Visibility = Visibility.Collapsed;
            mark.Box.Visibility = Visibility.Hidden;
        }
    }

    // 원 위 → 아래 → 오른쪽 → 왼쪽, 대상 몸체 바깥 위 · 오른쪽 · 왼쪽 · 아래 중 이름표 · 피할 요소 · 장치 몸체를 피하는 첫 자리.
    // 없으면 원 둘레에서(outsideWithoutBodies면 몸체 바깥 자리까지) 이름표 · 피할 요소만 피하는 자리, 그것도 없으면 null이다.
    private Rect? FindExecutionTextRect(Point center, Size size, double baseline, Rect own, Rect control, bool outsideWithoutBodies = false)
    {
        var near = SceneExecutionMarks.TextCandidates(center, size, baseline);
        Rect[] outside = own.IsEmpty ? [] :
        [
            new Rect(center.X - size.Width / 2, own.Top - 8 - baseline, size.Width, size.Height),
            new Rect(own.Right + 6, center.Y + 4 - baseline, size.Width, size.Height),
            new Rect(own.Left - 6 - size.Width, center.Y + 4 - baseline, size.Width, size.Height),
            new Rect(center.X - size.Width / 2, own.Bottom + 16 - baseline, size.Width, size.Height)
        ];
        return near.Concat(outside).Where(candidate => FitsExecutionText(candidate, control, bodies: true)).Cast<Rect?>().FirstOrDefault()
            ?? (outsideWithoutBodies ? near.Concat(outside) : near).Where(candidate => FitsExecutionText(candidate, control, bodies: false)).Cast<Rect?>().FirstOrDefault();
    }

    // 자리가 다 막혀 기준 자리(①)에 그대로 놓이는 우선 이름표(제품 · 푸셔 방향 안내 · 경고 표식)는 실행 표시보다 뒤에 놓이므로 실행 표시 글자를 덮을 수 있다
    // (2026-12-05 scene-perf2: 1사이클 실행의 스텝 15 글자를 __unit-piece-U-01 제품 이름표 · cylinder-1 푸셔 방향 안내가 덮음. 수정 전 렌더 경로에서도 같았다).
    // 이름표를 다 놓은 뒤 실행 표시 글자가 이름표와 겹치면 놓인 이름표를 모두 피하는 자리로 옮긴다. 이름표와 겹치지 않은 글자는 그대로다.
    // 다시 찾을 때는 자기 원(처음 놓을 때는 아직 없던 자리)을 빼고, 몸체를 피하는 자리가 없으면 몸체 바깥 자리도 이름표만 피해 본다.
    private void MoveExecutionTextsOffLabels()
    {
        if (_executionTextPlacements.Count == 0 || _visibleLabels.Count == 0) return;
        var control = new Rect(0, 0, ActualWidth, ActualHeight);
        foreach (var (index, box, center, size, baseline, own) in _executionTextPlacements)
        {
            var mark = _executionMarks[index];
            if (!_visibleLabels.Any(label => label.Bounds.IntersectsWith(mark.TextBounds))) continue;
            var ring = new Rect(center.X - SceneExecutionMarks.RingRadius, center.Y - SceneExecutionMarks.RingRadius, SceneExecutionMarks.RingRadius * 2, SceneExecutionMarks.RingRadius * 2);
            _placedLabels.Remove(mark.TextBounds);
            var ringPlaced = _placedLabels.Remove(ring);
            var found = FindExecutionTextRect(center, size, baseline, own, control, outsideWithoutBodies: true);
            if (ringPlaced) _placedLabels.Add(ring);
            if (found is not { } moved)
            {
                _placedLabels.Add(mark.TextBounds);
                continue;
            }

            Canvas.SetLeft(box, moved.X);
            Canvas.SetTop(box, moved.Y);
            _placedLabels.Add(moved);
            _executionMarks[index] = (mark.UnitId, mark.Center, moved, mark.Text);
        }
    }

    private bool FitsExecutionText(Rect rect, Rect control, bool bodies)
    {
        if (!control.Contains(rect)) return false;
        foreach (var placed in _placedLabels)
        {
            var padded = placed;
            padded.Inflate(2, 2);
            if (padded.IntersectsWith(rect)) return false;
        }

        foreach (var avoid in _labelAvoid) if (avoid.IntersectsWith(rect)) return false;
        return !bodies || !HitsOtherBody(rect, string.Empty);
    }

    // 대상 장치(스텝 대상 id 또는 그 id에 묶인 배치 부품)의 윗면 가운데 위 15 mm. 축은 움직이는 캐리지(가장 높은 받침 아닌 상자) 위다.
    // 대상이 없으면 그 유닛의 놓인 제품 위다. Body는 대상의 화면 범위(글자 자리 대안용)다.
    private (Point Center, Rect Body)? GetExecutionAnchor(SceneExecutionTarget target, in CameraFrame camera)
    {
        string? partId = null;
        if (target.TargetId is { } targetId)
            partId = _model.Parts.FirstOrDefault(part => part.Id == targetId)?.Id ?? ItemsSource?.FirstOrDefault(item => item.BehaviorBindingId == targetId)?.Id;
        var bounds = partId is null ? null : _model.GetPartBounds(partId);
        if (bounds is null)
        {
            partId = _model.Parts.Where(part => part.UnitId == target.UnitId && part.Kind == LayoutItemKind.Workpiece
                    && (_lastSnapshot as SimulationSnapshot)?.LayoutComponents.FirstOrDefault(component => component.Id == part.Id)?.IsWorkpiecePresent != false)
                .Select(part => part.Id).FirstOrDefault(id => _model.GetPartBounds(id) is not null);
            bounds = partId is null ? null : _model.GetPartBounds(partId);
        }

        if (partId is null || bounds is not { } box) return null;
        double x = box.CenterX, y = box.CenterY;
        if (_model.Parts.FirstOrDefault(part => part.Id == partId)?.Kind is LayoutItemKind.LinearStage or LayoutItemKind.Axis
            && _model.Shapes.Where(shape => shape.PartId == partId && !shape.IsSupport && !shape.IsPickOnly).MaxBy(shape => shape.Elevation + shape.SizeZ / 2) is { } carriage)
            (x, y) = (carriage.X, carriage.Y);
        if (!TryProject(x, y, box.MaxZ + SceneExecutionMarks.TargetLiftMm, camera, out var center, out _)) return null;
        return (center, TryGetScreenBox(partId, camera, out var body) ? body : Rect.Empty);
    }

    private ExecutionMarkVisual GetExecutionMarkVisual(string unitId)
    {
        if (_executionMarkVisuals.TryGetValue(unitId, out var existing)) return existing;
        var ringStroke = new SolidColorBrush(SceneExecutionMarks.RingColor);
        ringStroke.Freeze();
        var dash = new DoubleCollection(SceneExecutionMarks.RingDash.Select(length => length / SceneExecutionMarks.RingStrokeThickness));
        dash.Freeze();
        var ring = new Ellipse
        {
            Width = SceneExecutionMarks.RingRadius * 2, Height = SceneExecutionMarks.RingRadius * 2,
            Fill = _executionRingFill, Stroke = ringStroke, StrokeThickness = SceneExecutionMarks.RingStrokeThickness, StrokeDashArray = dash,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        var text = new TextBlock { FontSize = SceneExecutionMarks.FontSize, FontWeight = FontWeights.Bold, Foreground = _executionTextBrush, IsHitTestVisible = false };
        text.Inlines.Add(new Run());
        var halo = new SceneLabelHalo(text, _executionHaloColor, SceneExecutionMarks.HaloThickness);
        var stack = new Grid { IsHitTestVisible = false };
        stack.Children.Add(halo);
        stack.Children.Add(text);
        var box = new Border { Child = stack, Visibility = Visibility.Hidden, IsHitTestVisible = false };
        _labelCanvas.Children.Add(ring);
        _labelCanvas.Children.Add(box);
        return _executionMarkVisuals[unitId] = new ExecutionMarkVisual { Ring = ring, Box = box, Text = text, Halo = halo };
    }

    // 시안의 I/O 태그: 장치마다 신호 칩 묶음을 세로로 쌓는다. 이름표와 겹침 회피를 하지 않는다(시안도 겹침 처리가 없다).
    // 묶음 왼쪽 위 = 부품 윗면 가운데 화면 점(I/O 점 블록은 +60 px)의 위 42 px. 3D 뷰 안으로 자른다.
    private void UpdateIoTagChips()
    {
        foreach (var group in _ioTagGroups.Values) group.Used = false;
        _ioTagGroupRects.Clear();
        if (AreIoTagsVisible && _model.Parts.Count > 0 && ActualWidth >= 2 && ActualHeight >= 2)
        {
            var all = GetIoTagChips();
            var drawn = new List<LayoutItem>();
            foreach (var item in ItemsSource ?? Array.Empty<LayoutItem>()) if (all.ContainsKey(item.Id)) drawn.Add(item);
            // 묶음이 4개를 넘으면 선택 항목의 묶음만, 선택이 없으면 항목 순서대로 앞 4개만.
            if (drawn.Count > IoTagGroupLimit)
            {
                drawn = SelectedItem is { } selected
                    ? drawn.Where(item => item.Id == selected.Id).ToList()
                    : drawn.Take(IoTagGroupLimit).ToList();
            }

            var camera = GetCameraFrame();
            foreach (var item in drawn)
            {
                if (_model.GetPartBounds(item.Id) is not { } bounds || !TryProject(bounds.CenterX, bounds.CenterY, bounds.MaxZ, camera, out var anchor, out _)) continue;
                var group = GetIoTagGroup(item.Id, all[item.Id]);
                var width = group.Panel.DesiredSize.Width;
                var x = anchor.X + (item.Kind == LayoutItemKind.DigitalIo ? IoBlockTagOffsetPx : 0);
                var y = anchor.Y - IoTagGroupRisePx;
                // 뷰가 작아 범위가 뒤집히면 왼쪽·위 한계를 우선한다.
                x = Math.Max(4, Math.Min(x, ActualWidth - IoTagGroupMaxWidth));
                y = Math.Max(38, Math.Min(y, ActualHeight - 85));
                Canvas.SetLeft(group.Panel, x);
                Canvas.SetTop(group.Panel, y);
                group.Panel.Visibility = Visibility.Visible;
                group.Used = true;
                _ioTagGroupRects[item.Id] = new Rect(x, y, width, group.Panel.DesiredSize.Height);
            }
        }

        foreach (var group in _ioTagGroups.Values)
            if (!group.Used) group.Panel.Visibility = Visibility.Collapsed;
    }

    // 칩 글·강제 여부가 그대로면 요소를 재사용하고, 바뀌면 묶음 안 칩을 다시 만든다(칩 수는 장치당 한두 개).
    private IoTagGroup GetIoTagGroup(string itemId, IReadOnlyList<Scene3DIoTagChip> chips)
    {
        if (!_ioTagGroups.TryGetValue(itemId, out var group))
        {
            group = new IoTagGroup { Panel = new StackPanel { Orientation = Orientation.Vertical, MaxWidth = IoTagGroupMaxWidth, IsHitTestVisible = false } };
            _labelCanvas.Children.Add(group.Panel);
            _ioTagGroups[itemId] = group;
        }

        var signature = string.Join('\n', chips.Select(chip => (chip.IsForced ? "F|" : "N|") + chip.Text));
        if (group.Signature == signature && group.Panel.Children.Count == chips.Count) return group;
        group.Signature = signature;
        group.Panel.Children.Clear();
        for (var index = 0; index < chips.Count; index++)
        {
            var chip = BuildIoTagChip(chips[index]);
            // 칩 사이 간격 2 px.
            if (index > 0) chip.Margin = new Thickness(0, 2, 0, 0);
            group.Panel.Children.Add(chip);
        }

        group.Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return group;
    }

    // 칩 모양은 시안 그대로: 고정폭 11(시안 Consolas, 글꼴은 테마 토큰 Ovl.Font.Mono), 안쪽 여백 3·5, 최소 높이 23, 줄바꿈 없음, 테두리 1 px 모서리 4 px, 그림자 0 1 3. 강제 중이면 배경 Ovl.panel, 테두리 #D5A452.
    private Border BuildIoTagChip(Scene3DIoTagChip chip)
    {
        Brush Themed(string key, Color fallback)
        {
            if (TryFindResource(key) is Brush found) return found;
            var brush = new SolidColorBrush(fallback);
            brush.Freeze();
            return brush;
        }

        Brush forcedBorder = new SolidColorBrush(Color.FromRgb(0xD5, 0xA4, 0x52));
        forcedBorder.Freeze();
        var text = new TextBlock
        {
            Text = chip.Text,
            FontSize = 11,
            Foreground = _textBrush,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false
        };
        // I/O 태그 글자는 고정폭이 필요한 자리다(시안 Consolas 11). 이름을 직접 쓰지 않고 테마 고정폭 글꼴 토큰을 따른다.
        text.SetResourceReference(TextBlock.FontFamilyProperty, "Ovl.Font.Mono");
        return new Border
        {
            Background = chip.IsForced ? Themed("Ovl.panel", Color.FromRgb(0xFF, 0xFF, 0xFF)) : Themed("Ovl.overlay", Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)),
            BorderBrush = chip.IsForced ? forcedBorder : Themed("Ovl.line2", Color.FromRgb(0xD1, 0xD9, 0xE0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 3, 5, 3),
            MinHeight = 23,
            IsHitTestVisible = false,
            // 시안 box-shadow rgba(26,53,68,.1): 아래로 1 px, 번짐 3 px.
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromArgb(0x1A, 0x1A, 0x35, 0x44), Direction = 270, ShadowDepth = 1, BlurRadius = 3 },
            Child = text
        };
    }

    // 순서: 선택 부품 → 제품(Workpiece) → PickRank 0 → 1 → 2, 같은 순위는 눈에 가까운 것 먼저. 기준점 = 부품 범위 윗면 가운데.
    // 후보(p2g) ① 위 가운데 ② 오른쪽으로 펼침 ③ 왼쪽으로 펼침 ④ ①을 22 px 위 ⑤ ②를 22 px 위 ⑥ ③을 22 px 위 ⑦ ①을 44 px 위 ⑧ ② 44 px 위 ⑨ ③ 44 px 위
    // ⑩ 기준점 아래(위 끝 = 기준점 + 6) 가운데 ⑪ ①을 66 px 위. ④ 이후 위쪽 후보는 지시선, ⑩은 지시선 없음. 이미 놓은 이름표 · 피할 요소 · 컨트롤 밖 ·
    // 다른 PickRank 0 부품 윗면(+10 px)과 겹치면 다음 후보로 가고, 순위 1 부품은 가운데 후보가 다 막히면 긴 축 양 끝 윗면 기준점에서 같은 후보를 다시 시도하며(p2m 2), 그래도 다 막히면 선택 부품은 ①에 두고 나머지(작은 장치 · 고정 글자 이름표 포함)는 숨기며 숨긴 수를 HiddenLabelCount에 남긴다.
    // 먼저 다른 장치 몸체(운반 장치 · 바닥판 · 제품 · 투입 자리 제외, SceneLabelPlacement.IsBodyObstacle)도 막힌 자리로 보고 ①~⑪(선택 이름표는 이어서 시안 R447 옆 자리) →
    // 긴 축 양 끝 → 자기 몸체 아래 · 위 · 오른쪽 · 왼쪽(시안 R446) 순으로 찾는다.
    // 몸체를 피하는 자리가 하나도 없을 때만 위의 예전 규칙(몸체 겹침 허용)으로 돌아가므로, 몸체 회피 때문에 숨는 이름표는 없다.
    private void LayoutLabels()
    {
        if (_model.Parts.Count == 0 || ActualWidth < 2 || ActualHeight < 2) return;
        var selectedId = SelectedItem?.Id;
        if (!AreLabelsVisible && !AreIoTagsVisible && selectedId is null && !HideEquipmentText) return;
        var selectedCode = SelectedItem is { } selectedItem && ChannelCodeResolver is { } resolveCode ? resolveCode(selectedItem) : string.Empty;
        var camera = GetCameraFrame();
        var control = new Rect(0, 0, ActualWidth, ActualHeight);
        // 끄는 동안 안내가 따라 움직이지 않도록 손잡이와 목표 숫자가 지나는 자리를 미리 비운다.
        if (ActiveTravel is { } travel && ProjectTravel(travel) is { } track)
        {
            AddTeachingCells(track.Start, track.Start + track.Span);
            _placedLabels.AddRange(_teachingCells);
        }
        _labelAvoid.Clear();
        AddAvoidRect(LabelHeaderElement);
        AddAvoidRect(LabelFooterElement);
        AddAvoidRect(IdentityOverlayElement);
        AddAvoidRect(LabelToolbarElement);
        AddAvoidRect(LabelObstacleElement);
        if (UsesSimulationSelectionStyle)
            foreach (var overlay in SimulationLabelOverlays) AddAvoidRect(overlay);
        _coveringAvoidCount = _labelAvoid.Count;
        _labelAvoid.AddRange(_armTextRects);
        _selectionEdgesAvoided = false;
        AddGuideAvoidRects();
        CollectSupportBoxes(UsesSimulationSelectionStyle, camera);
        var context = IsCompactLabelArea ? SequenceLabelFocus : null;
        var focus = context is { ShowAll: false } ? context : null;
        _labelCandidates.Clear();
        _topRects.Clear();
        _bodyHulls.Clear();
        foreach (var part in _model.Parts)
        {
            if (_model.GetPartBounds(part.Id) is not { } bounds) continue;
            if (part.PickRank == 0 && part.IsSelectable) AddTopRect(part.Id, bounds, camera);
            if (AvoidsDeviceBodies && part.IsSelectable && SceneLabelPlacement.IsBodyObstacle(part.Kind) && TryGetScreenHull(bounds, camera, out var hull, out var hullBox))
                _bodyHulls.Add((part.Id, hull, hullBox));
            // 스텝 번호와 편집 연필은 장치 위쪽에 그린다. 먼저 번호와 몸체를 피해 이름을 양옆에 둔다.
            if (context is not null && part.IsSelectable && TryGetScreenBox(part.Id, camera, out var body))
            {
                _softAvoid.Add(new Rect(body.Left - 6, body.Top - 38, body.Width + 12, body.Height + 44));
                _softAvoidActive = true;
            }
            var isSelected = part.Id == selectedId;
            if (focus is not null && !isSelected && part.Tone != Scene3DStatusTone.Fault &&
                !focus.PartIds.Contains(part.Id) && !(IsProduct(part) && (focus.UnitId is null || part.UnitId == focus.UnitId)))
                continue;
            // 실제 제품은 현재 유닛·벨트 잔류·버퍼·트레이 어느 소유 상태든 고를 수 없어도 이름표를 단다.
            // 시안 08(시뮬레이션 장면)은 고른 장치 이름표만 달고 센서·카메라·축 같은 장치 이름표는 달지 않는다(바닥판 · 투입/배출 · 제품 표지는 그대로).
            if (!isSelected && UsesSimulationSelectionStyle && part.Kind is LayoutItemKind.Axis or LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage or LayoutItemKind.DigitalSensor
                or LayoutItemKind.PneumaticCylinder or LayoutItemKind.Conveyor or LayoutItemKind.Camera or LayoutItemKind.DigitalIo or LayoutItemKind.Robot) continue;
            if (HideEquipmentText || !isSelected && !(AreLabelsVisible && (part.IsSelectable || part.Id.StartsWith("__unit-plate-", StringComparison.Ordinal) || IsProduct(part)))) continue;
            // 바닥판(MachineFrame 부품) 이름표는 장비 경로처럼 판 앞 왼쪽(minX + 10, maxY - 12)에 두고 오른쪽 위로 펼친다. 나머지는 윗면 가운데다.
            var isPlate = part.Kind == LayoutItemKind.MachineFrame;
            var anchorX = isPlate ? bounds.MinX + 10 : bounds.CenterX;
            var anchorY = isPlate ? bounds.MaxY - 12 : bounds.CenterY;
            if (!TryProject(anchorX, anchorY, bounds.MaxZ, camera, out var anchor, out var depth)) continue;
            if (!control.Contains(anchor))
            {
                // 고른 장치는 윗면 가운데가 컨트롤 밖이어도 몸체 일부가 보이면 이름표를 단다(확대해 큰 축이 한쪽으로 잘린 경우). 기준점을 보이는 부분 안쪽으로 당긴다.
                if (!isSelected || !TryGetScreenBox(part.Id, camera, out var visible)) continue;
                visible.Intersect(control);
                if (visible.IsEmpty) continue;
                anchor = new Point(Math.Clamp(anchor.X, visible.Left, visible.Right), Math.Clamp(anchor.Y, visible.Top, visible.Bottom));
            }
            _labelCandidates.Add(new LabelCandidate(part, anchor, depth, isSelected, part.Id));
        }

        // 글자 표지(인덱스 테이블 칸 번호)는 순위 3으로 모든 부품 이름표 뒤에 놓고, 겹치면 숨기되 HiddenLabelCount에는 세지 않는다.
        // 고른 장치에 따라 켜지는 표지(치수 이름표 · 푸셔 선택 글자, R495)는 이름표 보기를 꺼도 보인다. 푸셔 선택 글자는 경고 표식처럼 순위 0이라 자리가 없어도 숨기지 않고, 치수 이름표는 순위 3이라 자리가 없으면 숨는다.
        foreach (var marker in _model.Markers)
        {
            // 전체 이름에서도 푸셔의 방향 설명은 해당 작업에만 표시한다. 경고와 선택 표시는 유지한다.
            bool direction = marker.Key.EndsWith(Scene3DModelBuilder.PusherDirectionMarkerSuffix, StringComparison.Ordinal);
            if (context is not null && (!context.ShowAll || direction) && !IsWarningMarkerKey(marker.Key)
                && !Scene3DModelBuilder.IsSelectionMarkerKey(marker.Key) && !context.PartIds.Contains(marker.PartId)
                && marker.PartId != selectedId) continue;
            if (HideEquipmentText ? !IsWarningMarkerKey(marker.Key) : !AreLabelsVisible && !Scene3DModelBuilder.IsSelectionMarkerKey(marker.Key)) continue;
            if (!TryProject(marker.X, marker.Y, marker.Z, camera, out var anchor, out var depth) || !control.Contains(anchor)) continue;
            // 경고 표식(오프셋 범위 밖 · 컨베이어 없음)은 순위 0으로 앞에 놓고, 자리가 없어도 숨기지 않는다(아래 선택 이름표와 같은 처리).
            _labelCandidates.Add(new LabelCandidate(new Scene3DPart(marker.Key, marker.Text, LayoutItemKind.RotaryStage, null, IsPriorityMarkerKey(marker.Key) ? 0 : 3, false), anchor, depth, false, marker.PartId));
        }

        // 제품(유닛 제품 · 작성 작업물)은 검사 상태(PASS/FAIL)를 읽어야 하므로 선택 부품 바로 뒤, 다른 모든 부품 앞에 둔다.
        _labelCandidates.Sort(static (left, right) => left.IsSelected != right.IsSelected ? right.IsSelected.CompareTo(left.IsSelected)
            : IsProduct(left.Part) != IsProduct(right.Part) ? IsProduct(right.Part).CompareTo(IsProduct(left.Part))
            : left.Part.PickRank != right.Part.PickRank ? left.Part.PickRank.CompareTo(right.Part.PickRank) : left.Depth.CompareTo(right.Depth));
        List<int>? crowded = null;
        foreach (var candidate in _labelCandidates)
        {
            // 실행 표시 글자는 선택 이름표 다음, 나머지 이름표 전에 자리를 잡는다(시안 순서).
            if (!_executionMarksLaidOut && !candidate.IsSelected) UpdateExecutionMarks();
            // 장비 배치 화면: 선택 이름표를 놓은 뒤에만 선택 사각형 테두리를 피할 요소로 더한다(선택 이름표 자리는 그대로, 다른 이름표가 테두리에 걸치지 않게, 시각 QA E-08).
            if (!_selectionEdgesAvoided && !candidate.IsSelected) AddSelectionEdgeAvoidRects();
            var visual = GetLabelVisual(candidate.Part.Id);
            bool alarm = context?.AlarmPartId == candidate.Part.Id;
            ApplyLabelText(visual, candidate.Part, candidate.IsSelected, selectedCode, alarm);
            bool peripheral = IsCompactLabelArea && SelectedItem?.UnitId is { Length: > 0 } selectedUnit &&
                candidate.Part.UnitId is { Length: > 0 } unit && selectedUnit != unit &&
                !candidate.IsSelected && !alarm && candidate.Part.Tone == Scene3DStatusTone.Normal &&
                !IsProduct(candidate.Part) && !IsPriorityMarkerKey(candidate.Part.Id);
            visual.Box.Opacity = peripheral ? 0.78 : 1;
            visual.Leader.Opacity = peripheral ? 0.55 : 1;
            var plate = candidate.Part.Kind == LayoutItemKind.MachineFrame;
            var anchor = candidate.Anchor;
            var ownBox = TryGetScreenBox(candidate.OwnerId, camera, out var ownerBox) ? ownerBox : Rect.Empty;
            var simulationSelected = UsesSimulationSelectionStyle && candidate.IsSelected && TryGetScreenBox(candidate.Part.Id, camera, out _);
            var labelControl = control;
            if (candidate.IsSelected)
            {
                var marginX = visual.Size.Width + 2 * SelectedLabelEdgeMargin <= ActualWidth ? SelectedLabelEdgeMargin
                    : simulationSelected && visual.Size.Width + 8 <= ActualWidth ? 4 : 0;
                var marginY = visual.Size.Height + 2 * SelectedLabelEdgeMargin <= ActualHeight ? SelectedLabelEdgeMargin
                    : simulationSelected && visual.Size.Height + 8 <= ActualHeight ? 4 : 0;
                labelControl = new Rect(marginX, marginY, Math.Max(0, ActualWidth - 2 * marginX), Math.Max(0, ActualHeight - 2 * marginY));
            }
            // 축척 막대 · 축 표시 · 선택 테두리 · 손잡이(_softAvoid)는 약한 조건이다: 첫 회차는 그것도 피해 몸체를 피하는 자리(가운데 → 양 끝 → 자기 몸체)만 보고,
            // 없으면 그 조건을 풀고 예전 순서 전체를 다시 본다(시각 QA S-02 · S-09 · E-08). 이 조건 때문에 이름표가 숨거나 몸체 위로 가지 않게 한다.
            var (option, rect) = (-1, default(Rect));
            var softStrict = _softAvoidActive;
            // 장비 배치 화면의 제품 이름표는 첫 회차에 노랑 선택 윤곽(선택 범위 상자 모서리)도 피한다(시각 QA N-03). 제품 이름표만 그렇게 해 다른 장치 이름표 자리는 예전과 같다.
            var outlineStrict = _outlineLines.Count > 0 && IsProduct(candidate.Part);
            var priority = context is not null || candidate.IsSelected || IsProduct(candidate.Part) || candidate.Part.Id.EndsWith(Scene3DModelBuilder.PusherDirectionMarkerSuffix, StringComparison.Ordinal);
            // 고른 장치가 아닌 우선 이름표(제품 · 푸셔 방향)는 기준점에서 먼 옆 자리를 쓰지 않는다(시각 QA S-02). 고른 장치 이름표의 옆 자리 규칙(시안 R447)은 그대로다.
            var maxSideGap = context is not null || candidate.IsSelected ? double.PositiveInfinity : SceneLabelPlacement.MaxPriorityLabelGap;
            for (var round = softStrict || outlineStrict ? 0 : 1; round < 2 && option < 0; round++)
            {
                _softAvoidActive = round == 0 && softStrict;
                _outlineAvoidActive = round == 0 && outlineStrict;
                anchor = candidate.Anchor;
                (option, rect) = simulationSelected
                    ? TryPlaceSimulationLabel(ownBox, visual.Size, candidate.Part.Id, labelControl, out anchor)
                    : TryPlaceLabel(candidate.Anchor, visual.Size, plate, candidate.Part.Id, labelControl, candidate.OwnerId, priority, maxSideGap);
                // 긴 부품(순위 1: 컨베이어 · 축 · 회전 테이블 · 로봇)은 가운데가 다 막히면 긴 축 양 끝 윗면 기준점에서 같은 후보를 다시 시도한다(p2m 2).
                // 다른 장치 몸체를 피하는 자리(가운데 → 양 끝 → 자기 몸체 아래 · 위 · 옆)를 먼저 찾고, 없으면 몸체 겹침을 허용하는 예전 자리(가운데 → 양 끝)로 돌아간다.
                if (option < 0 && candidate.Part.PickRank == 1) (option, rect) = TryPlaceAtLongAxisEnds(candidate, visual.Size, plate, labelControl, camera, avoidBodies: true, ref anchor);
                if (option < 0) (option, rect) = TryPlaceAtOwnBody(ownBox, visual.Size, candidate.Part.Id, labelControl, candidate.OwnerId);
                // 세로로 긴 시퀀스 창은 좌우가 막혀도 스텝 번호 위쪽에 여백이 남는다.
                if (option < 0 && round == 0 && context is not null)
                {
                    anchor = candidate.Anchor;
                    rect = GetLabelRect(10, anchor, visual.Size);
                    while (rect.Top >= 22)
                    {
                        rect.Offset(0, -22);
                        if (!FitsLabel(rect, candidate.Part.Id, labelControl) || HitsOtherBody(rect, candidate.OwnerId)
                            || LeaderCrossesPlaced(anchor, new Point(anchor.X, rect.Bottom))) continue;
                        option = 10;
                        break;
                    }
                }
                if (round == 0) continue;
                if (option < 0) (option, rect) = TryPlaceLabel(anchor, visual.Size, plate, candidate.Part.Id, labelControl, null);
                if (option < 0 && candidate.Part.PickRank == 1) (option, rect) = TryPlaceAtLongAxisEnds(candidate, visual.Size, plate, labelControl, camera, avoidBodies: false, ref anchor);
            }

            _softAvoidActive = softStrict;
            _outlineAvoidActive = false;

            if (option < 0)
            {
                if (context is not null && candidate.Part.Id.EndsWith(Scene3DModelBuilder.PusherDirectionMarkerSuffix, StringComparison.Ordinal))
                    continue;
                // 제품 이름표는 검사 상태를 읽어야 하므로(위 정렬 주석) 11곳이 다 막혀도 숨기지 않고 선택 이름표처럼 ①(가운데) 자리에 남긴다. 제품은 선택 다음 순위라 다른 이름표와는 겹치지 않는다.
                if (!alarm && !candidate.IsSelected && !IsPriorityMarkerKey(candidate.Part.Id) && !IsProduct(candidate.Part)
                    && !candidate.Part.Id.StartsWith("__unit-piece-", StringComparison.Ordinal))
                {
                    if (candidate.Part.PickRank < 3)
                    {
                        HiddenLabelCount++;
                        _hiddenLabelIds.Add(candidate.Part.Id);
                    }

                    continue;
                }

                (option, rect) = (0, GetLabelRect(0, candidate.Anchor, visual.Size));
                // 기준점이 가장자리로 당겨진 고른 장치 이름표는 컨트롤 안쪽 여백 안에 들도록 민다.
                if (candidate.IsSelected && !labelControl.Contains(rect))
                {
                    var dx = rect.Width <= labelControl.Width ? Math.Clamp(rect.X, labelControl.Left, labelControl.Right - rect.Width) - rect.X : 0;
                    var dy = rect.Height <= labelControl.Height ? Math.Clamp(rect.Y, labelControl.Top, labelControl.Bottom - rect.Height) - rect.Y : 0;
                    rect.Offset(dx, dy);
                }
                if (OccupiedLabelArea(rect, _teachingCells) is { IsEmpty: false } nearTravel && TryPlaceBeside(rect, nearTravel, labelControl) is { } free)
                    rect = free;
                // 먼저 옮기면 뒤의 센서 이름표가 놓일 자리를 잃는다. 선택한 장치는 그대로 둔다.
                if (!candidate.IsSelected && !OccupiedLabelArea(rect, _placedLabels).IsEmpty)
                    (crowded ??= []).Add(_visibleLabels.Count);
            }

            Canvas.SetLeft(visual.Box, rect.X);
            Canvas.SetTop(visual.Box, rect.Y);
            visual.Box.Visibility = Visibility.Visible;
            // 기준점 후보 ④ 이후(⑩ 제외)는 기준점에서 이름표 아래 가운데까지 실선, 선택 이름표 옆 자리(시안 R447)는 기준점에서 이름표의 가장 가까운 점까지 실선(가로 14 px 이하 · 같은 줄이면 없음),
            // 몸체 기준 후보(시안 R446)는 몸체 가장자리에서 점선 + 점(시안 R5F5).
            var bodyLeader = option is >= BodyOptionBase and < SideOptionBase ? SceneLabelPlacement.BodyLeader(ownBox, rect) : null;
            var sideLeader = option >= SideOptionBase && (SideOffsets[option - SideOptionBase].Dy != 0 || SideOffsets[option - SideOptionBase].Dx > 14);
            var leader = simulationSelected || option is >= 3 and < LabelOptionCount and not 9 || bodyLeader is not null || sideLeader;
            if (simulationSelected)
            {
                var body = new Point(Math.Clamp(rect.Left + rect.Width / 2, ownBox.Left, ownBox.Right), Math.Clamp(rect.Top + rect.Height / 2, ownBox.Top, ownBox.Bottom));
                var end = new Point(Math.Clamp(body.X, rect.Left, rect.Right), Math.Clamp(body.Y, rect.Top, rect.Bottom));
                if (rect.Bottom <= ownBox.Top - 8)
                {
                    end = new Point(Math.Clamp(ownBox.Left + ownBox.Width / 2 + 12, rect.Left + 4, rect.Right - 4), rect.Bottom + 1);
                    body = new Point(Math.Clamp(end.X - 12, ownBox.Left, ownBox.Right), ownBox.Top);
                }
                (visual.Leader.X1, visual.Leader.Y1, visual.Leader.X2, visual.Leader.Y2) = (body.X, body.Y, end.X, end.Y);
                visual.Leader.Stroke = _accentBrush;
                visual.Leader.StrokeThickness = 0.8;
                visual.Leader.StrokeDashArray = null;
            }
            else if (bodyLeader is { } ends)
            {
                (visual.Leader.X1, visual.Leader.Y1, visual.Leader.X2, visual.Leader.Y2) = (ends.Body.X, ends.Body.Y, ends.Label.X, ends.Label.Y);
                visual.Leader.Stroke = BodyLeaderBrush;
                visual.Leader.StrokeThickness = 1.5;
                visual.Leader.StrokeDashArray = BodyLeaderDash;
                Canvas.SetLeft(visual.LeaderDot, ends.Body.X - 3);
                Canvas.SetTop(visual.LeaderDot, ends.Body.Y - 3);
            }
            else if (leader)
            {
                var end = sideLeader ? new Point(Math.Clamp(anchor.X, rect.Left, rect.Right), Math.Clamp(anchor.Y, rect.Top, rect.Bottom)) : new Point(rect.X + rect.Width / 2, rect.Bottom);
                (visual.Leader.X1, visual.Leader.Y1, visual.Leader.X2, visual.Leader.Y2) = (anchor.X, anchor.Y, end.X, end.Y);
                visual.Leader.Stroke = _mutedBrush;
                visual.Leader.StrokeThickness = 1;
                visual.Leader.StrokeDashArray = null;
            }

            // 시각 QA N-02(2026-12-05): 기준점(바닥판 앞 모서리 등)이 진행 카드 · 머리말 같은 떠 있는 요소 밑에 가려졌으면, 지시선이 축척 막대를 가로질러
            // 카드 속으로 들어가 보인다. 가려진 점을 가리키는 선이므로 긋지 않고 이름표만 둔다(2D 뷰의 AnchorHiddenByGuide와 같은 규칙). 고른 장치 지시선은 그대로다.
            if (leader && !simulationSelected && IsCoveredByOverlay(new Point(visual.Leader.X1, visual.Leader.Y1))) leader = false;
            visual.Leader.Visibility = leader ? Visibility.Visible : Visibility.Collapsed;
            visual.LeaderDot.Visibility = leader && bodyLeader is not null ? Visibility.Visible : Visibility.Collapsed;
            visual.Used = visual.Shown = true;
            // 고른 장치 이름표(18 px · SemiBold)는 글자 윤곽 · 후광이 측정 상자보다 1~2 px 밖으로 나온다. 뒤 이름표가 그 바로 밑에 붙어 한 덩어리로 읽히지 않게
            // 둘레에 여유를 더 둔다(시각 QA S-02: "투입"이 선택 이름표에 붙음). 고른 이름표 자신의 자리는 바뀌지 않는다.
            double clearance = candidate.IsSelected ? SelectedLabelClearance + (IsCompactLabelArea ? 4 : 0)
                : IsCompactLabelArea && selectedId is not null ? 1 : 0;
            _placedLabels.Add(clearance > 0 ? Rect.Inflate(rect, clearance, clearance) : rect);
            // 뒤에 놓는 이름표가 이 지시선 위에 앉지 않게 선분을 남긴다(시각 QA S-02: 치수 이름표 지시선이 다른 글자를 세로로 가름).
            if (leader) _placedLeaders.Add((new Point(visual.Leader.X1, visual.Leader.Y1), new Point(visual.Leader.X2, visual.Leader.Y2)));
            _visibleLabels.Add((candidate.Part.Id, rect, visual.Text));
        }

        if (crowded is null) return;
        foreach (var index in crowded)
        {
            var (id, bounds, text) = _visibleLabels[index];
            var occupied = OccupiedLabelArea(bounds, _placedLabels);
            if (TryPlaceBeside(bounds, occupied, control) is not { } moved) continue;
            var box = _labelVisuals[id].Box;
            Canvas.SetLeft(box, moved.X);
            Canvas.SetTop(box, moved.Y);
            _placedLabels.Remove(bounds);
            _placedLabels.Add(moved);
            _visibleLabels[index] = (id, moved, text);
        }
    }

    // 약하게 피할 안내 요소(_softAvoid · _softAvoidLines). 이름표는 먼저 이것도 피하는 자리를 찾고, 그런 자리가 없으면 LayoutLabels가 조건을 풀어 예전 규칙으로 놓는다.
    // 그래서 이 요소 때문에 이름표가 숨거나 다른 장치 몸체 위로 가는 일은 없다(예전보다 숨는 이름표가 늘지 않음). 필드 목록을 비워 다시 쓴다.
    private bool _selectionEdgesAvoided;
    private bool _softAvoidActive;
    private readonly List<Rect> _softAvoid = [];
    private readonly List<(Point From, Point To)> _softAvoidLines = [];
    // 노랑 선택 윤곽(GL DrawSelectionOutline) 12 모서리의 화면 선분. 장비 배치 화면에서 제품 이름표 첫 회차만 피한다(_outlineAvoidActive).
    private bool _outlineAvoidActive;
    private readonly List<(Point From, Point To)> _outlineLines = [];
    private const double SelectedLabelClearance = 4;
    private const double SelectedLabelEdgeMargin = 6;

    // 시각 QA S-02 · S-09 · E-08: 축척 막대(눈금 · 글자 포함)와 축 표시(+X · +Y · +Z 선과 글자)를 약하게 피할 요소로 넣는다.
    // 자리는 같은 프레임에서 먼저 실행한 UpdateGuides가 정한 값이다. 축 선은 비스듬해 감싸는 상자 대신 선분으로 넣는다.
    private void AddGuideAvoidRects()
    {
        _softAvoid.Clear();
        _softAvoidLines.Clear();
        _outlineLines.Clear();
        _outlineAvoidActive = false;
        if (_scaleBar is { Visibility: Visibility.Visible } && _scaleBar.Width > 0)
            _softAvoid.Add(SceneGuideMetrics.ScaleBarBounds(Canvas.GetLeft(_scaleBar), Canvas.GetTop(_scaleBar), _scaleBar.Width,
                new Rect(Canvas.GetLeft(_scaleText), Canvas.GetTop(_scaleText), _scaleText.DesiredSize.Width, _scaleText.DesiredSize.Height)));
        for (var index = 0; index < _axisLines.Length; index++)
        {
            var line = _axisLines[index];
            if (line is null || line.Visibility != Visibility.Visible) continue;
            _softAvoidLines.Add((new Point(line.X1, line.Y1), new Point(line.X2, line.Y2)));
            if (_axisTexts[index].Visibility == Visibility.Visible)
                _softAvoid.Add(new Rect(Canvas.GetLeft(_axisTexts[index]), Canvas.GetTop(_axisTexts[index]), SceneGuideMetrics.AxisLabelBoxWidth, SceneGuideMetrics.AxisLabelBoxHeight));
        }

        _softAvoidActive = _softAvoid.Count > 0 || _softAvoidLines.Count > 0;
    }

    // 장비 배치 화면: 선택 이름표를 놓은 뒤에만 선택 사각형(1 px 테두리) 네 변(±2 px 띠)과 변형 손잡이(사각형 4개 · 회전 원 · 손잡이 선)를 약하게 피할 요소에 더한다.
    // 선택 이름표 자리는 예전과 같고, 다른 이름표는 먼저 테두리 · 손잡이를 피한다(시각 QA E-08). 사각형 안쪽은 비워 두어 그 안 장치 이름표는 그대로 놓인다. 시뮬레이션 화면은 넣지 않는다.
    private void AddSelectionEdgeAvoidRects()
    {
        _selectionEdgesAvoided = true;
        if (UsesSimulationSelectionStyle) return;
        if (_selectionRect.Visibility == Visibility.Visible)
            SceneGuideMetrics.AddOutlineEdges(_softAvoid, new Rect(Canvas.GetLeft(_selectionRect), Canvas.GetTop(_selectionRect), _selectionRect.Width, _selectionRect.Height), 2);
        // 노랑 선택 윤곽(GL DrawSelectionOutline, 선택 범위 상자 모서리 12개)은 모든 이름표의 약한 조건으로 넣지 않는다. 넣으면 컨베이어 가장자리 센서 이름표가 다른 장치 몸체 위로 밀려나
        // 몸체 회피 규칙(SceneLabelPlacementTests)이 깨진다. 대신 화면 선분만 모아 두고 제품 이름표 첫 회차만 피한다(LayoutLabels, 시각 QA N-03).
        if (_selectedBounds is { } outline)
        {
            var camera = GetCameraFrame();
            Span<Point> corners = stackalloc Point[8];
            var projected = true;
            for (var corner = 0; corner < 8 && projected; corner++)
                projected = TryProject((corner & 1) == 0 ? outline.MinX : outline.MaxX, (corner & 2) == 0 ? outline.MinY : outline.MaxY, (corner & 4) == 0 ? outline.MinZ : outline.MaxZ,
                    camera, out corners[corner], out _);
            if (projected)
                for (var corner = 0; corner < 8; corner++)
                    for (var bit = 1; bit < 8; bit <<= 1)
                        if ((corner & bit) == 0) _outlineLines.Add((corners[corner], corners[corner | bit]));
        }

        if (_handleKnob.Visibility == Visibility.Visible)
        {
            foreach (var square in _handleSquares)
                _softAvoid.Add(new Rect(Canvas.GetLeft(square) - 2, Canvas.GetTop(square) - 2, square.Width + 4, square.Height + 4));
            _softAvoid.Add(new Rect(Canvas.GetLeft(_handleKnob) - 2, Canvas.GetTop(_handleKnob) - 2, _handleKnob.Width + 4, _handleKnob.Height + 4));
            _softAvoidLines.Add((new Point(_handleLine.X1, _handleLine.Y1), new Point(_handleLine.X2, _handleLine.Y2)));
        }

        _softAvoidActive = _softAvoid.Count > 0 || _softAvoidLines.Count > 0;
    }

    // 시뮬레이션 화면의 우선 이름표(선택 · 제품 · 푸셔 방향)가 피할 받침 도형(카메라 기둥 · 팔 등)의 화면 범위. 시뮬레이션 화면에서만 채우고, 필드 목록을 비워 다시 쓴다(시각 QA S-02).
    private readonly List<Rect> _supportBoxes = [];

    private void CollectSupportBoxes(bool needed, in CameraFrame camera)
    {
        _supportBoxes.Clear();
        if (!needed) return;
        foreach (var bounds in _model.SupportBounds)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            var visible = true;
            for (var corner = 0; corner < 8 && visible; corner++)
            {
                visible = TryProject((corner & 1) == 0 ? bounds.MinX : bounds.MaxX, (corner & 2) == 0 ? bounds.MinY : bounds.MaxY, (corner & 4) == 0 ? bounds.MinZ : bounds.MaxZ, camera, out var point, out _);
                (left, top, right, bottom) = (Math.Min(left, point.X), Math.Min(top, point.Y), Math.Max(right, point.X), Math.Max(bottom, point.Y));
            }

            if (visible) _supportBoxes.Add(new Rect(left, top, right - left, bottom - top));
        }
    }

    private bool HitsSupport(Rect rect)
    {
        foreach (var box in _supportBoxes) if (box.IntersectsWith(rect)) return true;
        return false;
    }

    // 지시선(기준점 → 이름표)이 이미 놓은 이름표를 가로지르는지. 선 끝이 닿는 자기 이름표는 아직 _placedLabels에 없다.
    private bool LeaderCrossesPlaced(Point from, Point to)
    {
        foreach (var placed in _placedLabels)
        {
            var padded = placed;
            padded.Inflate(1, 1);
            if (SceneLabelPlacement.SegmentIntersectsRect(from, to, padded)) return true;
        }

        return false;
    }

    // 몸체 기준 후보(시안 R446: 자기 몸체 아래 → 위 → 오른쪽 → 왼쪽)의 번호는 BodyOptionBase부터, 선택 이름표의 옆 자리(시안 R447)는 SideOptionBase부터다.
    private const int BodyOptionBase = 100;
    private const int SideOptionBase = 200;

    private (int Option, Rect Rect) TryPlaceSimulationLabel(Rect body, Size size, string partId, Rect control, out Point anchor)
    {
        anchor = new Point(body.Left + body.Width / 2, body.Top);
        var preferred = SceneGuideMetrics.PlaceSimulationLabel(body, size, control, _labelAvoid);
        if (preferred.Bottom <= body.Top) preferred.Y = Math.Max(control.Top, body.Top - size.Height - 12);
        // 첫 회차는 받침(카메라 기둥 · 팔, _supportBoxes)도 피하고(시각 QA S-02), 그런 자리가 없으면 예전 규칙(받침 겹침 허용)으로 한 번 더 본다.
        for (var pass = 0; pass < 2; pass++)
        {
            var avoidSupports = pass == 0;
            if (!avoidSupports && _supportBoxes.Count == 0) break;
            if (FitsLabel(preferred, partId, control) && !HitsOtherBody(preferred, partId) && !(avoidSupports && HitsSupport(preferred))) return (0, preferred);

            // 가운데가 머리·기둥에 막히면 기존의 가까운 옆 후보(같은 거리면 오른쪽)를 먼저 본다.
            for (var index = 0; index < SideOffsets.Length; index++)
            {
                var (dx, dy, right) = SideOffsets[index];
                var rect = new Rect(right ? anchor.X + dx : anchor.X - dx - size.Width, anchor.Y - 12 - size.Height + dy, size.Width, size.Height);
                if (FitsLabel(rect, partId, control) && !HitsOtherBody(rect, partId) && !(avoidSupports && HitsSupport(rect))) return (SideOptionBase + index, rect);
            }
        }

        return TryPlaceLabel(anchor, size, false, partId, control, partId, selected: true);
    }

    // 시안 r1dSelLabel R447: 선택 이름표는 ①~⑤가 막히면 가로 12 · 70 · 130 · 190 px × 세로 0 · −22 · 22 · 44 · −44 · 66 px 자리(기준점 오른쪽으로 펼침 · 왼쪽으로 펼침)를
    // 가까운 순(가로 + |세로|)으로 본다. (가로, 세로, 오른쪽 펼침 여부)이며 같은 거리면 오른쪽 펼침이 먼저다.
    private static readonly (double Dx, double Dy, bool Right)[] SideOffsets =
        new[] { 12d, 70, 130, 190 }.SelectMany(dx => new[] { 0d, -22, 22, 44, -44, 66 }.SelectMany(dy => new[] { (dx, dy, true), (dx, dy, false) }))
            .OrderBy(entry => entry.dx + Math.Abs(entry.dy)).ToArray();

    // 기준점 하나에서 후보 ①~⑪을 차례로 시도해 처음 맞는 (번호, 사각형)을 돌려준다. 없으면 번호 -1이다.
    // avoidOwnerId가 있으면 다른 장치 몸체(_bodyHulls)와 겹치는 자리도 막힌 자리로 보고, selected면 ①~⑪ 뒤에 선택 이름표 옆 자리(SideOffsets)도 본다.
    // maxSideGap: 옆 자리가 기준점에서 이보다 멀면 건너뛴다(고른 장치가 아닌 우선 이름표, SceneLabelPlacement.MaxPriorityLabelGap).
    private (int Option, Rect Rect) TryPlaceLabel(Point anchor, Size size, bool plate, string partId, Rect control, string? avoidOwnerId, bool selected = false,
        double maxSideGap = double.PositiveInfinity)
    {
        // 시뮬레이션 화면의 우선 이름표(선택 · 제품 · 푸셔 방향)는 먼저 받침(카메라 기둥 · 팔, _supportBoxes)을 피하는 자리를 ①~⑪ → 옆 자리 순으로 찾고,
        // 없으면 예전 규칙(받침 겹침 허용)으로 같은 순서를 한 번 더 본다(시각 QA S-02). _supportBoxes는 시뮬레이션 화면에서만 채워지므로 장비 배치 화면은 예전과 같다.
        var sides = selected && avoidOwnerId is not null && AvoidsDeviceBodies;
        var top = anchor.Y - 4 - size.Height;
        for (var pass = selected && _supportBoxes.Count > 0 ? 0 : 1; pass < 2; pass++)
        {
            for (var index = 0; index < LabelOptionCount; index++)
            {
                // 바닥판은 오른쪽으로 펼치는 ②를 먼저 시도한다(그다음 ① ③ ④ …).
                var tried = plate && index < 2 ? 1 - index : index;
                var rect = GetLabelRect(tried, anchor, size);
                if (FitsLabel(rect, partId, control) && (avoidOwnerId is null || !HitsOtherBody(rect, avoidOwnerId)) && (pass == 1 || !HitsSupport(rect))
                    // 지시선이 붙는 후보(④~⑨ · ⑪)는 그 선이 이미 놓은 이름표를 가로지르면 다음 후보로 간다(시각 QA S-02).
                    && (tried is < 3 or 9 || !LeaderCrossesPlaced(anchor, new Point(rect.X + rect.Width / 2, rect.Bottom)))) return (tried, rect);
            }

            if (!sides) continue;
            for (var index = 0; index < SideOffsets.Length; index++)
            {
                var (dx, dy, right) = SideOffsets[index];
                var rect = new Rect(right ? anchor.X + dx : anchor.X - dx - size.Width, top + dy, size.Width, size.Height);
                if (SceneLabelPlacement.DistanceToRect(anchor, rect) > maxSideGap) continue;
                if (FitsLabel(rect, partId, control) && !HitsOtherBody(rect, avoidOwnerId!) && (pass == 1 || !HitsSupport(rect))) return (SideOptionBase + index, rect);
            }
        }

        return (-1, default);
    }

    // 자기 몸체 기준 후보 4곳(시안 R446)에서 다른 장치 몸체와 이름표를 피하는 첫 자리. 없으면 번호 -1이다.
    private (int Option, Rect Rect) TryPlaceAtOwnBody(Rect ownBox, Size size, string partId, Rect control, string ownerId)
    {
        if (ownBox.IsEmpty || !AvoidsDeviceBodies) return (-1, default);
        var bodyCandidates = SceneLabelPlacement.BodyCandidates(ownBox, size);
        for (var index = 0; index < bodyCandidates.Length; index++)
            if (FitsLabel(bodyCandidates[index], partId, control) && !HitsOtherBody(bodyCandidates[index], ownerId)) return (BodyOptionBase + index, bodyCandidates[index]);
        return (-1, default);
    }

    // 긴 부품의 긴 축 양 끝 윗면 기준점에서 같은 후보를 시도한다. 맞는 자리를 찾으면 anchor를 그 끝으로 바꾼다.
    private (int Option, Rect Rect) TryPlaceAtLongAxisEnds(in LabelCandidate candidate, Size size, bool plate, Rect control, in CameraFrame camera, bool avoidBodies, ref Point anchor)
    {
        var viewport = new Rect(0, 0, ActualWidth, ActualHeight);
        foreach (var (endX, endY, endZ) in _model.GetLongAxisEnds(candidate.Part.Id))
        {
            if (!TryProject(endX, endY, endZ, camera, out var endAnchor, out _) || !viewport.Contains(endAnchor)) continue;
            var placed = avoidBodies
                ? TryPlaceLabel(endAnchor, size, plate, candidate.Part.Id, control, candidate.OwnerId, candidate.IsSelected)
                : TryPlaceLabel(endAnchor, size, plate, candidate.Part.Id, control, null);
            if (placed.Option < 0) continue;
            anchor = endAnchor;
            return placed;
        }

        return (-1, default);
    }

    // 다른 장치 몸체(볼록 껍질 + 4 px)와 겹치는지. 자기 장치(ownerId)의 몸체는 보지 않는다.
    private bool HitsOtherBody(Rect rect, string ownerId)
    {
        foreach (var (id, hull, box) in _bodyHulls)
            if (id != ownerId && box.IntersectsWith(rect) && SceneLabelPlacement.Intersects(rect, hull)) return true;
        return false;
    }

    // 부품 범위 8꼭짓점을 화면으로 옮겨 볼록 껍질(+4 px)과 그 범위를 만든다.
    private bool TryGetScreenHull(Scene3DBounds bounds, in CameraFrame camera, out Point[] hull, out Rect box)
    {
        hull = [];
        box = Rect.Empty;
        var corners = new Point[8];
        var count = 0;
        foreach (var x in new[] { bounds.MinX, bounds.MaxX })
            foreach (var y in new[] { bounds.MinY, bounds.MaxY })
                foreach (var z in new[] { bounds.MinZ, bounds.MaxZ })
                {
                    if (!TryProject(x, y, z, camera, out var point, out _)) return false;
                    corners[count++] = point;
                }

        hull = SceneLabelPlacement.Inflate(SceneLabelPlacement.ConvexHull(corners), SceneLabelPlacement.BodyMargin);
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var point in hull) (left, top, right, bottom) = (Math.Min(left, point.X), Math.Min(top, point.Y), Math.Max(right, point.X), Math.Max(bottom, point.Y));
        box = new Rect(left, top, right - left, bottom - top);
        return true;
    }

    private static bool IsProduct(Scene3DPart part) => part.Kind == LayoutItemKind.Workpiece;

    // 경고 표식은 이름을 꺼도 보인다. 푸셔 방향 안내는 이름을 켰을 때 우선 배치한다.
    internal static bool IsWarningMarkerKey(string key) =>
        key.EndsWith(":offset-warning", StringComparison.Ordinal) || key.EndsWith(":no-conveyor", StringComparison.Ordinal)
        || key.EndsWith(Scene3DModelBuilder.PusherSelectionMarkerSuffix, StringComparison.Ordinal);

    private static bool IsPriorityMarkerKey(string key) =>
        IsWarningMarkerKey(key) || key.EndsWith(Scene3DModelBuilder.PusherDirectionMarkerSuffix, StringComparison.Ordinal);

    private const int LabelOptionCount = 11;

    // option 0~10은 위 주석의 ①~⑪이다(0 가운데, 1 오른쪽 펼침, 2 왼쪽 펼침이 위 0 px 줄, 3~5 22 px, 6~8 44 px 줄, 9 아래, 10 66 px 가운데).
    private static Rect GetLabelRect(int option, Point anchor, Size size)
    {
        if (option == 9) return new Rect(anchor.X - size.Width / 2, anchor.Y + 6, size.Width, size.Height);
        var top = anchor.Y - 4 - size.Height - (option == 10 ? 66 : option / 3 * 22);
        var column = option == 10 ? 0 : option % 3;
        return column switch
        {
            1 => new Rect(anchor.X - 12, top, size.Width, size.Height),
            2 => new Rect(anchor.X + 12 - size.Width, top, size.Width, size.Height),
            _ => new Rect(anchor.X - size.Width / 2, top, size.Width, size.Height)
        };
    }

    // 이동선을 이 길이(px)마다 잘라 칸 하나로 예약한다. 축 정렬인 선에서는 칸을 이어 붙인 범위가 선 전체의 경계 사각형과 같다.
    private const double TeachingCellStep = 24;
    // 손잡이(반지름 16)와 목표 숫자 상자(손잡이 아래 21~45 px)가 지나는 범위: 좌우 60, 위 19, 아래 34를 더한다.
    // 아래 상자가 컨트롤 밖으로 나가는 자리는 숫자 상자가 손잡이 위로 가므로 아래 대신 위쪽을 28 px 더 비운다(ChooseTeachingTargetLabel과 같은 규칙).
    private const double TeachingNumberBelowReach = 53;

    private void AddTeachingCells(Point start, Point end)
    {
        _teachingCells.Clear();
        int count = (int)Math.Clamp(Math.Ceiling((end - start).Length / TeachingCellStep), 1, 1_000_000);
        // 컨트롤을 좌우 60 · 위아래 53 넓힌 범위와 만나지 않는 칸은 어떤 후보와도 겹칠 수 없으므로 만들지 않는다.
        // 이동선이 아주 길거나 크게 확대된 경우에도 칸 수가 화면 크기에 비례하도록, 이동선과 그 범위가 겹치는 구간의 칸 번호만 돈다.
        var reach = new Rect(-60, -TeachingNumberBelowReach, ActualWidth + 120, ActualHeight + 2 * TeachingNumberBelowReach);
        if (!TryClipLine(start, end, reach, out var enter, out var leave)) return;
        int first = Math.Clamp((int)Math.Floor(enter * count) + 1, 1, count), last = Math.Clamp((int)Math.Ceiling(leave * count), 1, count);
        for (int index = first; index <= last; index++)
        {
            var previous = start + (end - start) * (index - 1) / count;
            var next = start + (end - start) * index / count;
            var cell = new Rect(previous, next);
            cell.Inflate(60, 19);
            if (Math.Max(previous.Y, next.Y) + TeachingNumberBelowReach > ActualHeight)
            {
                cell.Y -= 28;
                cell.Height += 28;
            }
            else cell.Height += 34;
            if (cell.IntersectsWith(reach)) _teachingCells.Add(cell);
        }
    }

    // 선분 start→end가 사각형 안에 있는 매개변수 구간(0~1)을 구한다(Liang–Barsky). 만나지 않으면 false.
    private static bool TryClipLine(Point start, Point end, Rect box, out double enter, out double leave)
    {
        (enter, leave) = (0, 1);
        var delta = end - start;
        foreach (var (p, q) in new[] { (-delta.X, start.X - box.Left), (delta.X, box.Right - start.X), (-delta.Y, start.Y - box.Top), (delta.Y, box.Bottom - start.Y) })
        {
            if (p == 0)
            {
                if (q < 0) return false;
                continue;
            }

            double t = q / p;
            if (p < 0) enter = Math.Max(enter, t);
            else leave = Math.Min(leave, t);
            if (enter > leave) return false;
        }

        return true;
    }

    // 이동선 예약 칸(_teachingCells) 중 좌우 화면 밖으로 나간 칸은 목표 숫자 상자가 화면 안쪽 가장자리(폭 약 98 px)로 밀려 그려지므로,
    // 연결 글자가 그 가장자리 띠도 미리 피해 끌기 중 숫자 상자와 부딪혀 튀지 않게 한다. 이름표 배치(_placedLabels)에는 쓰지 않는다.
    private IReadOnlyList<Rect> BuildGuidePreferClear()
    {
        if (_teachingCells.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return _teachingCells;
        const double clampedNumberBandWidth = 98;
        List<Rect>? expanded = null;
        foreach (var cell in _teachingCells)
        {
            if (cell.Bottom < 0 || cell.Top > ActualHeight) continue;
            Rect? edgeBand = null;
            if (cell.Left < 0 && cell.Right < clampedNumberBandWidth)
                edgeBand = new Rect(0, cell.Top, Math.Min(clampedNumberBandWidth, ActualWidth), cell.Height);
            else if (cell.Right > ActualWidth && cell.Left > ActualWidth - clampedNumberBandWidth)
                edgeBand = new Rect(Math.Max(0, ActualWidth - clampedNumberBandWidth), cell.Top, Math.Min(clampedNumberBandWidth, ActualWidth), cell.Height);
            if (edgeBand is null) continue;
            expanded ??= new List<Rect>(_teachingCells);
            expanded.Add(edgeBand.Value);
        }

        return expanded ?? (IReadOnlyList<Rect>)_teachingCells;
    }

    private static Rect OccupiedLabelArea(Rect label, List<Rect> cells)
    {
        var near = Rect.Empty;
        foreach (var cell in cells)
            if (cell.IntersectsWith(label)) near.Union(cell);
        return near;
    }

    private Rect? TryPlaceBeside(Rect label, Rect occupied, Rect control)
    {
        if (label.Width > control.Width) return null;
        double x = Math.Clamp(label.X, control.Left, control.Right - label.Width);
        double above = occupied.Top - label.Height - 5, below = occupied.Bottom + 5;
        bool preferBelow = Math.Abs(label.Y - below) <= Math.Abs(label.Y - above);
        while (above >= control.Top || below + label.Height <= control.Bottom)
        {
            var first = new Rect(new Point(x, preferBelow ? below : above), label.Size);
            var second = new Rect(new Point(x, preferBelow ? above : below), label.Size);
            if (FitsExecutionText(first, control, bodies: false)) return first;
            if (FitsExecutionText(second, control, bodies: false)) return second;
            above -= label.Height + 5;
            below += label.Height + 5;
        }
        return null;
    }

    private bool FitsLabel(Rect rect, string partId, Rect control)
    {
        if (rect.Left < control.Left || rect.Top < control.Top || rect.Right > control.Right || rect.Bottom > control.Bottom) return false;
        foreach (var placed in _placedLabels)
        {
            var padded = placed;
            padded.Inflate(2, 2);
            if (padded.IntersectsWith(rect)) return false;
        }

        foreach (var avoid in _labelAvoid) if (avoid.IntersectsWith(rect)) return false;
        foreach (var (id, top) in _topRects) if (id != partId && top.IntersectsWith(rect)) return false;
        foreach (var (from, to) in _placedLeaders) if (SceneLabelPlacement.SegmentIntersectsRect(from, to, rect)) return false;
        if (_outlineAvoidActive)
            foreach (var (from, to) in _outlineLines) if (SceneLabelPlacement.SegmentIntersectsRect(from, to, rect)) return false;
        if (!_softAvoidActive) return true;
        foreach (var avoid in _softAvoid) if (avoid.IntersectsWith(rect)) return false;
        foreach (var (from, to) in _softAvoidLines) if (SceneLabelPlacement.SegmentIntersectsRect(from, to, rect)) return false;
        return true;
    }

    // _labelAvoid 앞쪽에서 떠 있는 요소(머리말 · 바닥 · 이름 카드 · 도구 막대 · 시뮬레이션 카드)의 개수. 뒤쪽은 카메라 팔 글자 자리다.
    private int _coveringAvoidCount;

    private bool IsCoveredByOverlay(Point point)
    {
        for (var index = 0; index < _coveringAvoidCount && index < _labelAvoid.Count; index++)
            if (_labelAvoid[index].Contains(point)) return true;
        return false;
    }

    // 보이는 겹침 피할 요소의 범위를 3D 뷰 좌표로 바꾼다. 네이티브 보기에서는 같은 Shell의 요소도 포함한다.
    private void AddAvoidRect(FrameworkElement? element)
    {
        if (TryGetElementBounds(element) is { } bounds) _labelAvoid.Add(bounds);
    }

    private bool HaveOverlayBoundsChanged()
    {
        // A float, dock or card can move without changing the scene or camera.
        int index = 0;
        bool changed = false;
        Compare(LabelHeaderElement);
        Compare(LabelFooterElement);
        Compare(IdentityOverlayElement);
        Compare(LabelToolbarElement);
        Compare(LabelObstacleElement);
        Compare(SimulationProgressOverlay);
        foreach (var overlay in SimulationLabelOverlays) Compare(overlay);
        if (index == _overlayBounds.Count) return changed;
        _overlayBounds.RemoveRange(index, _overlayBounds.Count - index);
        return true;

        void Compare(FrameworkElement? element)
        {
            var bounds = TryGetElementBounds(element);
            if (index == _overlayBounds.Count)
            {
                _overlayBounds.Add(bounds);
                changed = true;
            }
            else if (_overlayBounds[index] != bounds)
            {
                _overlayBounds[index] = bounds;
                changed = true;
            }
            index++;
        }
    }

    private Rect? TryGetElementBounds(FrameworkElement? element)
    {
        if (element is null || !element.IsVisible || element.RenderSize.IsEmpty) return null;
        if (PresentationSource.FromVisual(element) is not { } source || PresentationSource.FromVisual(this) is not { } viewSource) return null;
        Visual reference = this;
        if (!ReferenceEquals(source, viewSource))
        {
            if (_nativeDrawable is null || !ReferenceEquals(source, PresentationSource.FromVisual(_nativeDrawable))) return null;
            // This placeholder occupies the viewport's original DIP rectangle in the shell.
            // Transform within the shell to avoid rounding through Win32 screen pixels.
            reference = _nativeDrawable;
        }
        try
        {
            var bounds = element.TransformToVisual(reference).TransformBounds(new Rect(element.RenderSize));
            bounds.Intersect(new Rect(RenderSize));
            return !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 ? bounds : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // 작은 장치 몸체를 가리지 않도록 PickRank 0 부품의 윗면 화면 사각형(+10 px)을 모아 둔다.
    private void AddTopRect(string partId, Scene3DBounds bounds, in CameraFrame camera)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var (x, y) in new[] { (bounds.MinX, bounds.MinY), (bounds.MaxX, bounds.MinY), (bounds.MaxX, bounds.MaxY), (bounds.MinX, bounds.MaxY) })
        {
            if (!TryProject(x, y, bounds.MaxZ, camera, out var point, out _)) return;
            (left, top, right, bottom) = (Math.Min(left, point.X), Math.Min(top, point.Y), Math.Max(right, point.X), Math.Max(bottom, point.Y));
        }

        _topRects.Add((partId, new Rect(left - 10, top - 10, right - left + 20, bottom - top + 20)));
    }

    private void DrawScene(OpenGL gl, int width, int height, float lineScale)
    {
        var pipeline = _pipeline ??= new Scene3DGl4Pipeline(gl);
        _lineScale = lineScale;
        gl.Viewport(0, 0, width, height);
        var clear = _themeBackground ?? new Scene3DColor(ClearColor[0], ClearColor[1], ClearColor[2]);
        gl.ClearColor(clear.R, clear.G, clear.B, 1f);
        gl.Clear(OpenGL.GL_COLOR_BUFFER_BIT | OpenGL.GL_DEPTH_BUFFER_BIT);
        gl.Enable(OpenGL.GL_DEPTH_TEST);
        pipeline.BeginFrame(CreateWorldToClip(width, height), width, height);

        foreach (var line in _model.Lines)
            pipeline.Line(ScenePoint(line.X0, line.Z0, line.Y0), ScenePoint(line.X1, line.Z1, line.Y1),
                Paint(line.Color), Math.Max(1f, line.Width * lineScale));
        pipeline.Flush();

        // Keep the original depth and draw order of filled shapes and their translucent edges.
        gl.Enable(OpenGL.GL_BLEND);
        gl.BlendFunc(OpenGL.GL_SRC_ALPHA, OpenGL.GL_ONE_MINUS_SRC_ALPHA);
        var fxNow = SceneMotionClock.Seconds;
        var fxDrop = _oneShots.Count > 0 ? DropLiftMillimeters(GetCameraFrame()) : 0d;
        foreach (var shape in _model.Shapes)
        {
            if (shape.IsPickOnly || shape.IsModelCovered) continue;
            var fxOpacity = 1d;
            var fxLift = 0d;
            if (_oneShots.Count > 0) TryGetSceneFx(shape.PartId, fxNow, fxDrop, out fxOpacity, out fxLift);
            var alpha = (float)fxOpacity;
            var theta = -shape.RotationDegrees * Math.PI / 180;
            var pose = new ShapeTransform(shape.X, shape.Elevation + fxLift, shape.Y,
                shape.SizeX, shape.SizeZ, shape.SizeY, Math.Cos(theta), Math.Sin(theta));

            gl.Enable(OpenGL.GL_POLYGON_OFFSET_FILL);
            gl.PolygonOffset(1f, 1f);
            if (shape.Kind == Scene3DShapeKind.Cylinder)
                DrawCylinderShaded(pipeline, pose, shape.Color, alpha);
            else
                DrawShadedBox(pipeline, pose, shape.Color, alpha);
            pipeline.Flush();
            gl.Disable(OpenGL.GL_POLYGON_OFFSET_FILL);

            if (shape.Kind != Scene3DShapeKind.Cylinder)
            {
                DrawBoxEdges(pipeline, pose, new Vector4(0x70 / 255f, 0x88 / 255f, 0x9A / 255f, 0.5f * alpha),
                    Math.Max(1f, lineScale));
                pipeline.Flush();
            }
        }

        // 부품 모델(Blender)은 상자와 같은 깊이 시험 · 다각형 오프셋으로 그린다. 작업물 등장 효과(불투명도 · 들어올림)는 부품 id로 같은 값을 쓴다.
        LastMeshTriangleCount = 0;
        if (_model.Meshes.Count > 0)
        {
            gl.Enable(OpenGL.GL_POLYGON_OFFSET_FILL);
            gl.PolygonOffset(1f, 1f);
            var meshes = pipeline.Meshes;
            Func<string, (float Alpha, float Lift)>? effect = _oneShots.Count == 0 ? null : partId =>
                TryGetSceneFx(partId, fxNow, fxDrop, out var opacity, out var lift) ? ((float)opacity, (float)lift) : (1f, 0f);
            meshes.Draw(CreateWorldToClip(width, height), _model.Meshes, effect);
            LastMeshTriangleCount = meshes.Triangles;
            gl.Disable(OpenGL.GL_POLYGON_OFFSET_FILL);
        }

        // Translucent regions test depth and leave it unchanged.
        if (_model.Quads.Count > 0)
        {
            gl.DepthMask(0);
            foreach (var quad in _model.Quads)
            {
                if (quad.Corners is [var a, var b, var c, var d])
                {
                    pipeline.Flush();
                    gl.DepthMask(1);
                    pipeline.Quad(ScenePoint(a.X, a.Z, a.Y), ScenePoint(b.X, b.Z, b.Y),
                        ScenePoint(c.X, c.Z, c.Y), ScenePoint(d.X, d.Z, d.Y), Paint(quad.Color, quad.Alpha));
                    pipeline.Flush();
                    gl.DepthMask(0);
                    continue;
                }
                double centerX = (quad.X0 + quad.X1) / 2, centerY = (quad.Y0 + quad.Y1) / 2;
                double halfX = (quad.X1 - quad.X0) / 2, halfY = (quad.Y1 - quad.Y0) / 2;
                double cosine = Math.Cos(quad.RotationDegrees * Math.PI / 180);
                double sine = Math.Sin(quad.RotationDegrees * Math.PI / 180);
                Vector3 Corner(double x, double y) =>
                    ScenePoint(centerX + x * cosine - y * sine, quad.Z, centerY + x * sine + y * cosine);
                pipeline.Quad(Corner(-halfX, -halfY), Corner(halfX, -halfY),
                    Corner(halfX, halfY), Corner(-halfX, halfY), Paint(quad.Color, quad.Alpha));
            }
            pipeline.Flush();
            gl.DepthMask(1);
        }

        // Camera overlap boxes remain visible through the opaque equipment.
        if (_model.OverlayBoxes.Count > 0)
        {
            gl.Disable(OpenGL.GL_DEPTH_TEST);
            foreach (var overlay in _model.OverlayBoxes)
            {
                var pose = new ShapeTransform(overlay.X, overlay.Elevation, overlay.Y,
                    overlay.SizeX, overlay.SizeZ, overlay.SizeY, 1, 0);
                DrawSolidBox(pipeline, pose, Paint(overlay.Color, overlay.Alpha));
            }
            pipeline.Flush();
            gl.Enable(OpenGL.GL_DEPTH_TEST);
        }
        gl.Disable(OpenGL.GL_BLEND);

        DrawMotion(gl, pipeline);
        if (_selectedBounds is { } selected && !UsesBlueSelection)
            DrawSelectionOutline(gl, pipeline, selected);
        pipeline.Flush();
    }

    private Matrix4x4 CreateWorldToClip(int width, int height)
    {
        var yaw = _yaw * Math.PI / 180;
        var pitch = _pitch * Math.PI / 180;
        var eyeDistance = EyeDistance;
        var target = ScenePoint(_targetX, _targetY, _targetZ);
        var eye = ScenePoint(_targetX + eyeDistance * Math.Sin(yaw) * Math.Cos(pitch),
            _targetY + eyeDistance * Math.Sin(pitch), _targetZ + eyeDistance * Math.Cos(yaw) * Math.Cos(pitch));
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);

        var halfHeight = _distance * Math.Tan(FieldOfViewDegrees * Math.PI / 360);
        var halfWidth = halfHeight * width / height;
        const double near = 0.5;
        var far = eyeDistance + _fitRadius * 8;
        // OpenGL clip depth is [-1,+1]. The single Y flip puts readback row zero at the top.
        var projection = new Matrix4x4(
            (float)(1d / halfWidth), 0, 0, 0,
            0, (float)(-1d / halfHeight), 0, 0,
            0, 0, (float)(-2d / (far - near)), 0,
            0, 0, (float)(-(far + near) / (far - near)), 1);
        return view * projection;
    }

    private static Vector3 ScenePoint(double x, double elevation, double y) =>
        new((float)x, (float)elevation, (float)y);

    private static Vector4 Paint(Scene3DColor color, float alpha = 1, float shade = 1) =>
        new(color.R * shade, color.G * shade, color.B * shade, alpha);

    private readonly record struct ShapeTransform(double X, double Elevation, double Y,
        double SizeX, double SizeZ, double SizeY, double Cos, double Sin)
    {
        internal Vector3 Point(double x, double elevation, double y) =>
            ScenePoint(X + x * SizeX * Cos + y * SizeY * Sin, Elevation + elevation * SizeZ,
                Y - x * SizeX * Sin + y * SizeY * Cos);

        internal static ShapeTransform FromBounds(Scene3DBounds bounds) =>
            new(bounds.CenterX, bounds.CenterZ, bounds.CenterY, bounds.MaxX - bounds.MinX,
                bounds.MaxZ - bounds.MinZ, bounds.MaxY - bounds.MinY, 1, 0);
    }

    private static void DrawShadedBox(Scene3DGl4Pipeline pipeline, ShapeTransform pose, Scene3DColor color, float alpha)
    {
        // Local face order is +Z, -Z, +X, -X, +Y, -Y in GL coordinates.
        var xShade = Math.Abs(pose.Cos) >= Math.Abs(pose.Sin) ? 0.90f : 0.79f;
        var zShade = Math.Abs(pose.Sin) >= Math.Abs(pose.Cos) ? 0.90f : 0.79f;
        ReadOnlySpan<float> shade = [zShade, zShade, xShade, xShade, 1f, 0.79f];
        for (var face = 0; face < shade.Length; face++)
            DrawBoxFace(pipeline, pose, face, Paint(color, alpha, shade[face]));
    }

    private static void DrawSolidBox(Scene3DGl4Pipeline pipeline, ShapeTransform pose, Vector4 color)
    {
        for (var face = 0; face < 6; face++)
            DrawBoxFace(pipeline, pose, face, color);
    }

    private static void DrawBoxFace(Scene3DGl4Pipeline pipeline, ShapeTransform pose, int face, Vector4 color)
    {
        Vector3 Corner(int corner)
        {
            var index = face * 12 + corner * 3;
            return pose.Point(FaceVertices[index] * 0.5, FaceVertices[index + 1] * 0.5, FaceVertices[index + 2] * 0.5);
        }
        pipeline.Quad(Corner(0), Corner(1), Corner(2), Corner(3), color);
    }

    private static void DrawCylinderShaded(Scene3DGl4Pipeline pipeline, ShapeTransform pose, Scene3DColor color, float alpha)
    {
        for (var segment = 0; segment < CylinderSegments; segment++)
        {
            var a0 = 2 * Math.PI * segment / CylinderSegments;
            var a1 = 2 * Math.PI * (segment + 1) / CylinderSegments;
            var mid = (a0 + a1) / 2;
            var shade = (float)(0.79 + 0.11 * Math.Abs(Math.Cos(mid) * pose.Cos + Math.Sin(mid) * pose.Sin));
            var x0 = Math.Cos(a0) * 0.5;
            var y0 = Math.Sin(a0) * 0.5;
            var x1 = Math.Cos(a1) * 0.5;
            var y1 = Math.Sin(a1) * 0.5;
            pipeline.Quad(pose.Point(x0, -0.5, y0), pose.Point(x0, 0.5, y0),
                pose.Point(x1, 0.5, y1), pose.Point(x1, -0.5, y1), Paint(color, alpha, shade));
        }

        DrawCap(0.5, 1);
        DrawCap(-0.5, 0.79f);

        void DrawCap(double elevation, float shade)
        {
            var center = pose.Point(0, elevation, 0);
            var colorAtCap = Paint(color, alpha, shade);
            var previous = pose.Point(0.5, elevation, 0);
            for (var segment = 1; segment <= CylinderSegments; segment++)
            {
                var angle = 2 * Math.PI * segment / CylinderSegments;
                var next = pose.Point(Math.Cos(angle) * 0.5, elevation, Math.Sin(angle) * 0.5);
                pipeline.Triangle(center, previous, next, colorAtCap);
                previous = next;
            }
        }
    }

    private void DrawMotion(OpenGL gl, Scene3DGl4Pipeline pipeline)
    {
        var pulsing = IsPulseRunning;
        if (IsArchivedEventScene || OvlMotion.IsReduced || (_model.Motions.Count == 0 && _oneShots.Count == 0 && !pulsing)) return;
        var now = SceneMotionClock.Seconds;
        gl.Enable(OpenGL.GL_BLEND);
        gl.BlendFunc(OpenGL.GL_SRC_ALPHA, OpenGL.GL_ONE_MINUS_SRC_ALPHA);
        gl.DepthMask(0);
        var motionWidth = Math.Max(1f, 2f * _lineScale);
        var beltPhase = SceneMotionClock.BeltPhase();
        var (sensorRatio, sensorOpacity) = SceneMotionClock.SensorWave();
        foreach (var source in _model.Motions)
        {
            if (source.IsConveyor) DrawBeltArrows(pipeline, source, beltPhase, motionWidth);
            else DrawRing(pipeline, source.X, source.Y, source.Z, source.Width * sensorRatio,
                Paint(_palette.On, (float)sensorOpacity), motionWidth);
        }

        foreach (var motion in _oneShots)
        {
            if (motion.IsFlash || now - motion.StartSeconds >= SceneMotionClock.LandWaveSeconds) continue;
            var (ratio, opacity) = SceneMotionClock.LandWave(now - motion.StartSeconds);
            DrawRing(pipeline, motion.X, motion.Y, motion.Z, motion.Radius * ratio,
                new Vector4(_accentColor[0], _accentColor[1], _accentColor[2], (float)opacity), motionWidth);
        }
        pipeline.Flush();

        gl.Disable(OpenGL.GL_DEPTH_TEST);
        foreach (var motion in _oneShots)
        {
            var elapsed = now - motion.StartSeconds;
            if (!motion.IsFlash || elapsed >= SceneMotionClock.FlashSeconds || _model.GetPartBounds(motion.PartId) is not { } box) continue;
            var opacity = (float)(SceneMotionClock.FlashAlpha / 255d * SceneMotionClock.FlashOpacity(elapsed));
            DrawSolidBox(pipeline, ShapeTransform.FromBounds(box), new Vector4(1, 1, 1, opacity));
        }

        if (pulsing && LinkedDeviceId is { } linkedId && _model.GetPartBounds(linkedId) is { } pulseBox)
        {
            var glow = SceneMotionClock.PulseGlow(now - _pulseStartSeconds!.Value);
            var color = SceneMotionClock.PulseColor;
            var pose = ShapeTransform.FromBounds(pulseBox);
            var opacity = (float)(glow * SceneMotionClock.PulseMaxAlpha);
            var stroke = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, opacity);
            DrawBoxEdges(pipeline, pose, stroke with { W = opacity * 0.35f }, Math.Max(1f, 7f * _lineScale));
            DrawBoxEdges(pipeline, pose, stroke, Math.Max(1f, 3.5f * _lineScale));
        }
        pipeline.Flush();

        gl.Enable(OpenGL.GL_DEPTH_TEST);
        gl.DepthMask(1);
        gl.Disable(OpenGL.GL_BLEND);
    }

    private static void DrawBoxEdges(Scene3DGl4Pipeline pipeline, ShapeTransform pose, Vector4 color, float width)
    {
        Vector3 Corner(int id) => pose.Point((id & 1) != 0 ? 0.5 : -0.5,
            (id & 4) != 0 ? 0.5 : -0.5, (id & 2) != 0 ? 0.5 : -0.5);
        for (var corner = 0; corner < 8; corner++)
        for (var bit = 1; bit < 8; bit <<= 1)
            if ((corner & bit) == 0)
                pipeline.Line(Corner(corner), Corner(corner | bit), color, width);
    }

    private static void DrawBeltArrows(Scene3DGl4Pipeline pipeline, Scene3DMotionSource belt, double phase, float width)
    {
        var spacing = belt.Width * 0.22;
        var shift = belt.Direction * phase * spacing;
        var halfHeight = Math.Min(belt.Height * 0.3, 12);
        var length = halfHeight * 1.2;
        var radians = belt.RotationDegrees * Math.PI / 180d;
        double cosine = Math.Cos(radians), sine = Math.Sin(radians);
        Vector3 Vertex(double x, double y) =>
            ScenePoint(belt.X + x * cosine - y * sine, belt.Z, belt.Y + x * sine + y * cosine);
        var color = new Vector4(BeltArrowColor[0], BeltArrowColor[1], BeltArrowColor[2], 0.85f);
        for (var index = -2; index <= 2; index++)
        {
            var head = shift + index * spacing;
            var tail = head - length * belt.Direction;
            if (Math.Min(head, tail) < -belt.Width / 2 || Math.Max(head, tail) > belt.Width / 2) continue;
            var point = Vertex(head, 0);
            pipeline.Line(Vertex(tail, -halfHeight), point, color, width);
            pipeline.Line(Vertex(tail, halfHeight), point, color, width);
        }
    }

    private static void DrawRing(Scene3DGl4Pipeline pipeline, double x, double y, double z, double radius,
        Vector4 color, float width)
    {
        var first = ScenePoint(x + radius, z, y);
        var previous = first;
        for (var segment = 1; segment < RingSegments; segment++)
        {
            var angle = 2 * Math.PI * segment / RingSegments;
            var next = ScenePoint(x + radius * Math.Cos(angle), z, y + radius * Math.Sin(angle));
            pipeline.Line(previous, next, color, width);
            previous = next;
        }
        pipeline.Line(previous, first, color, width);
    }

    private void DrawSelectionOutline(OpenGL gl, Scene3DGl4Pipeline pipeline, Scene3DBounds box)
    {
        gl.Disable(OpenGL.GL_DEPTH_TEST);
        var pose = ShapeTransform.FromBounds(box);
        DrawBoxEdges(pipeline, pose, new Vector4(0x06 / 255f, 0x14 / 255f, 0x1C / 255f, 1), Math.Max(1f, 4f * _lineScale));
        DrawBoxEdges(pipeline, pose, new Vector4(0xF5 / 255f, 0xB3 / 255f, 0x01 / 255f, 1), Math.Max(1f, 2f * _lineScale));
        pipeline.Flush();
        gl.Enable(OpenGL.GL_DEPTH_TEST);
    }
}
