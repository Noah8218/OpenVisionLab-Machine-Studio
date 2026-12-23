using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record LayoutPropertyOption(string Id, string DisplayName, bool IsEnabled = true)
{
    // 선택 상자 항목 · 값의 접근성 이름은 항목의 ToString이다. record 기본값은 "LayoutPropertyOption { Id = … }"라 화면 글을 돌려준다(역할 검증 2회차).
    internal Func<string?>? Preview { get; init; }
    public string? PreviewText => Preview?.Invoke();
    public override string ToString() => DisplayName;
}

internal readonly record struct LayoutPlacementDraft(
    string Name,
    double PositionX,
    double PositionDepth,
    double BaseElevation,
    double RotationDegrees,
    double FootprintWidth,
    double FootprintDepth,
    double VerticalHeight,
    bool ApplyVerticalHeight,
    string? UnitId = null,
    bool ApplyUnitAssignment = false);

/// <summary>
/// Adapts one selected authored component and its explicit behavior binding for
/// the Design inspector. Runtime state remains owned by the simulation engine.
/// </summary>
public sealed class LayoutComponentEditorViewModel : ViewModelBase, IDisposable
{
    private readonly MachineProjectDocument _project;
    private readonly LayoutItem _item;
    private readonly LayoutComponentDefinition _component;
    private readonly Action _definitionChanged;
    private readonly Func<bool> _canEditDefinition;
    private bool _disposed;
    private readonly Func<LayoutItem, LayoutPlacementDraft, bool> _applyPlacementDraft;
    private readonly Func<LayoutItem, VirtualAxisDefinition, double, double, double, double, bool> _applyAxisDriveDraft;
    private string _draftName = string.Empty;
    private string _draftXText = string.Empty;
    private string? _draftConveyorStartText;
    private string _draftDepthText = string.Empty;
    private string _draftBaseElevationText = string.Empty;
    private string _draftRotationText = string.Empty;
    private string _draftFootprintWidthText = string.Empty;
    private string _draftFootprintDepthText = string.Empty;
    private string _draftVerticalHeightText = string.Empty;
    private string _placementDraftError = string.Empty;
    private string _baselineName = string.Empty;
    private double _baselineX;
    private double _baselineDepth;
    private double _baselineBaseElevation;
    private double _baselineRotationDegrees;
    private double _baselineFootprintWidth;
    private double _baselineFootprintDepth;
    private double _baselineVerticalHeight;
    private bool _baselineHasExplicitVerticalEnvelope;
    private bool _hasValidationErrors;
    private string _validationMessage = string.Empty;
    private readonly RelayCommand _applyPlacementDraftCommand;
    private readonly RelayCommand _discardPlacementDraftCommand;
    private VirtualAxisDefinition? _axis;
    private readonly RelayCommand _applyAxisDriveDraftCommand;
    private readonly RelayCommand _discardAxisDriveDraftCommand;
    private double _baselineAxisMin;
    private double _baselineAxisMax;
    private double _baselineAxisHome;
    private double _baselineAxisSpeed;
    private string _draftAxisMinText = string.Empty;
    private string _draftAxisMaxText = string.Empty;
    private string _draftAxisHomeText = string.Empty;
    private string _draftAxisSpeedText = string.Empty;
    private string _axisDriveDraftError = string.Empty;
    private readonly Func<Action, bool>? _applySettingsDraft;
    private readonly RelayCommand _applySettingsDraftCommand;
    private readonly RelayCommand _applyCalculatedFovCommand;
    private readonly RelayCommand _applyEquipmentPlacementDraftCommand;
    private readonly RelayCommand _discardSettingsDraftCommand;
    private readonly RelayCommand _discardInspectorDraftCommand;
    private IReadOnlyList<EquipmentInspectorFieldRow> _settingsRows = [];
    private IReadOnlyList<EquipmentInspectorField> _outlineFields = [];
    private IReadOnlyList<EquipmentInspectorField> _advancedOutlineFields = [];
    private List<EquipmentInspectorField> _ioFields = [];
    private string _settingsBaseline = string.Empty;
    private string _settingsDraftError = string.Empty;
    private readonly Dictionary<string, string> _placementErrors = new(StringComparer.Ordinal);
    private string _draftUnitId = string.Empty;
    private string _baselineUnitId = string.Empty;
    private string _cameraSlotBaseline = string.Empty;
    private string _ngSlotBaseline = string.Empty;
    private Func<string, string?>? _tableNgRepickDisabledReason;
    private Func<string, bool>? _tableNgRepick;
    private readonly MachineLayoutDefinition _layoutDefinition;
    private ScenePickSession? _pick;
    private OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor? _teaching;
    private readonly Func<OpenVisionLab.MachineStudio.Extensibility.StudioAxisTeachingTarget, OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor?>? _createAxisTeaching;

    internal LayoutEditHistory? EditHistory { get; init; }
    internal Func<bool>? IsDragPreview { get; init; }

    internal LayoutComponentEditorViewModel(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        LayoutItem item,
        Action definitionChanged,
        Func<bool> canEditDefinition,
        Func<LayoutItem, LayoutPlacementDraft, bool> applyPlacementDraft,
        Func<LayoutItem, VirtualAxisDefinition, double, double, double, double, bool> applyAxisDriveDraft,
        Func<Action, bool>? applySettingsDraft = null,
        Func<string, bool>? useForNg = null,
        Func<OpenVisionLab.MachineStudio.Extensibility.StudioAxisTeachingTarget, OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor?>? axisTeaching = null)
    {
        _createAxisTeaching = axisTeaching;
        UseForNgCommand = new RelayCommand(_ => useForNg?.Invoke(item.Component!.Id), _ => !_disposed && useForNg is not null, useCommandManagerRequery: false);
        _showUseForNg = useForNg is not null && item.Component is { Kind: LayoutComponentKind.PneumaticCylinder, MountedOnComponentId: null, Preset: not ("gripper" or "vacuum") };
        _project = project ?? throw new ArgumentNullException(nameof(project));
        ArgumentNullException.ThrowIfNull(layout);
        _layoutDefinition = layout;
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _component = item.Component ?? throw new ArgumentException(
            "A layout component is required.",
            nameof(item));
        _definitionChanged = definitionChanged ?? throw new ArgumentNullException(nameof(definitionChanged));
        _canEditDefinition = canEditDefinition ?? throw new ArgumentNullException(nameof(canEditDefinition));
        _applyPlacementDraft = applyPlacementDraft ?? throw new ArgumentNullException(nameof(applyPlacementDraft));
        _applyAxisDriveDraft = applyAxisDriveDraft ?? throw new ArgumentNullException(nameof(applyAxisDriveDraft));
        _applySettingsDraft = applySettingsDraft;
        _axis = _component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
            ? project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, _component.BehaviorBindingId, StringComparison.Ordinal))
            : null;

        UnitOptions = BuildUnitOptions(project);

        DiscardPlacementDraft();
        _applyPlacementDraftCommand = new RelayCommand(_ => TryApplyPlacementDraft(), _ => HasPendingPlacementDraft || HasPlacementValidationErrors, useCommandManagerRequery: false);
        _discardPlacementDraftCommand = new RelayCommand(_ => DiscardPlacementDraft(), _ => HasPendingPlacementDraft || HasPlacementValidationErrors, useCommandManagerRequery: false);
        _applyAxisDriveDraftCommand = new RelayCommand(_ => TryApplyAxisDriveDraft(), _ => HasPendingAxisDriveDraft, useCommandManagerRequery: false);
        _discardAxisDriveDraftCommand = new RelayCommand(_ => DiscardAxisDriveDraft(), _ => HasPendingAxisDriveDraft, useCommandManagerRequery: false);
        DiscardAxisDriveDraft();
        _applyEquipmentPlacementDraftCommand = new RelayCommand(_ => TryApplyInspectorDraft(), _ => CanApplySettings());
        _applySettingsDraftCommand = new RelayCommand(_ => TryApplySettingsDraft(), _ => CanApplySettings(), useCommandManagerRequery: true);
        _applyCalculatedFovCommand = new RelayCommand(_ => ApplyCalculatedFov(), _ => CanApplyCalculatedFov());
        _discardSettingsDraftCommand = new RelayCommand(_ => DiscardSettingsDraft(), _ => HasPendingSettingsDraft || SettingsDraftError.Length > 0, useCommandManagerRequery: false);
        _discardInspectorDraftCommand = new RelayCommand(_ => DiscardInspectorDraft(), _ => HasPendingInspectorDraft || HasPlacementValidationErrors || SettingsDraftError.Length > 0, useCommandManagerRequery: true);
        PickCommand = new RelayCommand(id => TogglePick(id as string ?? string.Empty), id => id is string field && CanPickRelation(field), useCommandManagerRequery: true);
        DiscardSettingsDraft();
        _item.PropertyChanged += OnItemPropertyChanged;
        Validate();
        RefreshFieldProblems();
    }

    private readonly bool _showUseForNg;
    /// <summary>R5Z40: 장착 없는 실린더(푸셔)에만 [NG 배출에 쓰기]를 보인다. 실행 중 잠금 알림은 처리기가 낸다.</summary>
    public bool ShowUseForNg => _showUseForNg;
    public ICommand UseForNgCommand { get; }
    public string UseForNgLabel => OpenVisionLanguageService.T("Equipment.UseForNg");

    /// <summary>R5Y5: 같은 유닛에 집기 도구가 진공 흡착인 로봇이 있으면 그 로봇 부품(진공 흡착 장치에만 값이 있다). 생성기(GripToolDevice)와 같은 판정이다. 읽을 때마다 현재 프로젝트 값으로 다시 구한다.</summary>
    private LayoutComponentDefinition? GripToolRobot => _component is { Kind: LayoutComponentKind.PneumaticCylinder, Preset: "vacuum" }
        ? _layoutDefinition.Components.FirstOrDefault(robot => robot.Kind == LayoutComponentKind.Robot && robot.UnitId == _component.UnitId
            && _project.Devices.FirstOrDefault(device => device.Id == robot.BehaviorBindingId)?.Robot is { IsVacuum: true })
        : null;
    public bool ShowGripToolNote => GripToolRobot is not null;
    public string GripToolNoteText => GripToolRobot is { } robot
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5Y5.UsedAsGripTool"), $"{robot.Id} {robot.Name}")
        : string.Empty;

    public string Id => _component.Id;
    /// <summary>머리 장치 번호 툴팁. 배출 위치면 번호 풀이를 번호 뒤에 잇는다.</summary>
    public string IdToolTip => _component.Kind == LayoutComponentKind.ExitPosition ? Id + "\n" + OpenVisionLanguageService.T("R5ZM3.ExitIdTip") : Id;
    public string KindText => OpenVisionLanguageService.T(
        $"Properties.Value.{_component.Kind}",
        _component.Kind.ToString(),
        _component.Kind.ToString());
    public string PaneTitle => string.IsNullOrWhiteSpace(Name) ? KindText : Name;
    private bool IsHeightMapCamera => _component.Kind == LayoutComponentKind.Camera &&
        _project.Devices.FirstOrDefault(device => device.Id == BehaviorBindingId)?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D;
    public string InspectorKindText => OpenVisionLanguageService.T(_component.Kind switch
    {
        LayoutComponentKind.Camera => IsHeightMapCamera ? "Equipment.OutlineCamera3D" : "Equipment.OutlineCamera2D",
        LayoutComponentKind.DigitalSensor => "Properties.Sensor",
        LayoutComponentKind.PneumaticCylinder => "Properties.Cylinder",
        _ => $"Properties.Value.{_component.Kind}"
    });
    public string InspectorSymbol => _component.Kind switch
    {
        LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage => "↔",
        LayoutComponentKind.Conveyor => "▭", LayoutComponentKind.DigitalSensor => "◉",
        LayoutComponentKind.Camera => IsHeightMapCamera ? "▤" : "▣",
        LayoutComponentKind.PneumaticCylinder => "⇨", LayoutComponentKind.DigitalIo => "◧",
        LayoutComponentKind.FeedPosition => "⇥", LayoutComponentKind.ExitPosition => "⇤",
        LayoutComponentKind.Workpiece => "◆", _ => "▦"
    };
    public string InspectorSymbolColor => _component.Kind switch
    {
        LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage => "#6DC5D6",
        LayoutComponentKind.Conveyor => "#7F9FAE", LayoutComponentKind.DigitalSensor => "#F0C76F",
        LayoutComponentKind.Camera => IsHeightMapCamera ? "#B48FF0" : "#92A4ED",
        LayoutComponentKind.PneumaticCylinder => "#70D9C5", LayoutComponentKind.DigitalIo => "#E4AA9D",
        LayoutComponentKind.FeedPosition => "#C9B46A", LayoutComponentKind.ExitPosition => "#D39A70", LayoutComponentKind.Workpiece => "#E4EDF2", _ => "#6FD8C4"
    };
    public string KindDescription => OpenVisionLanguageService.T(_component.Kind == LayoutComponentKind.Workpiece
        ? "R24.ProductDescription" : "R24.Description." + (_component.Kind == LayoutComponentKind.Camera ? IsHeightMapCamera ? "Camera3D" : "Camera2D" : _component.Kind.ToString()));
    public string InspectorPaneTitle => ShowWorkpieceProperties ? OpenVisionLanguageService.T("R24.ProductModel") : PaneTitle;
    /// <summary>
    /// 시안 v26 L02: 속성 머리는 목록 행과 같은 순서로 "이름 · 태그"(CAM-01 · AX-01 · EX-01 등 화면 태그, 부품 ID는 쓰지 않음)를 보인다.
    /// 태그는 장비 목록 · 장면 이름표와 같은 DeviceDisplayTag.ForLayout에서 부품 ID로 찾는다.
    /// </summary>
    public string InspectorTagText => DeviceDisplayTag.ForLayout(_project, _layoutDefinition).GetValueOrDefault(_component.Id, string.Empty);
    /// <summary>시안 v26 L02: 머리 둘째 줄 "종류 · 유닛". 유닛 이름이 없으면 종류만.</summary>
    public string InspectorKindUnitText =>
        _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == _component.UnitId)?.Name is { Length: > 0 } unitName
            ? $"{InspectorKindText} · {unitName}" : InspectorKindText;
    public string ProductReference2DText => LinkedDevice?.Properties.GetValueOrDefault("reference2D") ?? OpenVisionLanguageService.T("R24.ReferenceUnspecified");
    public string ProductReference3DText => LinkedDevice?.Properties.GetValueOrDefault("reference3D") ?? OpenVisionLanguageService.T("R24.ReferenceUnspecified");

    public string Name
    {
        get => _item.CurrentName;
        set
        {
            if (!CanUpdateDefinition(nameof(Name))) return;
            if (string.Equals(_item.CurrentName, value, StringComparison.Ordinal))
            {
                return;
            }

            _item.CurrentName = value;
            Validate();
        }
    }

    public double X
    {
        get => _item.CurrentX;
        set { if (CanUpdateDefinition(nameof(X))) _item.SetCurrentX(value, snapToGrid: false); }
    }

    public double Y
    {
        get => _item.CurrentY;
        set { if (CanUpdateDefinition(nameof(Y))) _item.SetCurrentY(value, snapToGrid: false); }
    }

    public double RotationDegrees
    {
        get => _item.CurrentRotationDegrees;
        set { if (CanUpdateDefinition(nameof(RotationDegrees))) _item.CurrentRotationDegrees = value; }
    }

    public double Width
    {
        get => _item.CurrentWidth;
        set { if (CanUpdateDefinition(nameof(Width))) _item.CurrentWidth = value; }
    }

    public double Height
    {
        get => _item.CurrentHeight;
        set { if (CanUpdateDefinition(nameof(Height))) _item.CurrentHeight = value; }
    }

    public double VerticalBaseElevation
    {
        get => _item.CurrentVerticalBaseElevation;
        set { if (CanUpdateDefinition(nameof(VerticalBaseElevation))) _item.CurrentVerticalBaseElevation = value; }
    }

    public double VerticalHeight
    {
        get => _item.CurrentVerticalHeight;
        set { if (CanUpdateDefinition(nameof(VerticalHeight))) _item.CurrentVerticalHeight = value; }
    }

    public bool IsVerticalEnvelopeEstimated => !_item.HasExplicitVerticalEnvelope;

    public string? BehaviorBindingId
    {
        get => _item.CurrentBehaviorBindingId;
        set
        {
            if (!CanUpdateDefinition(nameof(BehaviorBindingId))) return;

            if (string.Equals(_item.CurrentBehaviorBindingId, value, StringComparison.Ordinal))
            {
                return;
            }

            if (HasPendingAxisDriveDraft)
            {
                AxisDriveDraftError = OpenVisionLanguageService.T("Equipment.AxisDriveDraftResolveFirst", "구동 변경을 적용하거나 버린 뒤 축 연결을 바꾸세요.", "Apply or discard drive changes before changing the axis binding.");
                OnPropertyChanged(nameof(BehaviorBindingId));
                return;
            }

            _item.CurrentBehaviorBindingId = value;
            _axis = _component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
                ? _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, value, StringComparison.Ordinal))
                : null;
            DiscardAxisDriveDraft();
            OnPropertyChanged(string.Empty);
            Validate();
        }
    }

    public string UnitId
    {
        get => _item.CurrentUnitId ?? string.Empty;
        set { if (CanUpdateDefinition(nameof(UnitId))) _item.CurrentUnitId = value; }
    }

    public string DraftUnitId
    {
        get => _draftUnitId;
        set { if (SetProperty(ref _draftUnitId, value ?? string.Empty)) OnPlacementDraftChanged("unit"); }
    }

    public bool ShowDigitalIoProperties => _component.Kind == LayoutComponentKind.DigitalIo;
    public bool ShowFeedPositionProperties => _component.Kind == LayoutComponentKind.FeedPosition;
    public bool ShowNoManualCommand => _component.Kind is not (LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.Conveyor or LayoutComponentKind.DigitalSensor or LayoutComponentKind.Camera or LayoutComponentKind.DigitalIo or LayoutComponentKind.FeedPosition);
    public bool ShowCameraProperties => _component.Kind == LayoutComponentKind.Camera;
    public CameraExitSummary? CameraExits { get; private set; }

    internal void RefreshCameraExits()
    {
        if (!ShowCameraProperties || _disposed) return;
        var summary = CameraExitSummary.Read(_project, _layoutDefinition, _component);
        if (CameraExits == summary) return;
        CameraExits = summary;
        OnPropertyChanged(nameof(CameraExits));
    }

    public CameraSideDiagramModel? CameraSideDiagram => LinkedDevice is { Camera: not null } device ? CameraSideDiagramModel.Build(device, _project) : null;
    public string CameraCaptureSummary
    {
        get
        {
            if (!ShowCameraProperties || LinkedDevice?.Camera is not { } camera) return string.Empty;
            // 장착 축은 [장착] 선택 상자와 같은 축 화면 이름(AxisOptionName: 활성 배치의 스테이지 부품 이름 우선, 이름이 없으면 "이름 없는 장치")이다.
            var axis = _project.Axes.FirstOrDefault(candidate => candidate.Id == camera.Geometry?.AxisId);
            var mount = axis is null ? OpenVisionLanguageService.T("Equipment.Camera.FixedMount", "고정", "Fixed") : AxisOptionName(_project, axis.Id);
            return $"{OpenVisionLanguageService.T("Equipment.Camera.MountSummary", "장착", "Mount")}: {mount} · {OpenVisionLanguageService.T("Equipment.Camera.SpotSummary", "촬영 위치", "Capture spots")}: {camera.CaptureSpotCount}";
        }
    }
    public void NotifyCameraCaptureChanged() => OnPropertyChanged(nameof(CameraCaptureSummary));
    public string CameraSourceSummary
    {
        get
        {
            if (!ShowCameraProperties || LinkedDevice?.Camera is not { } camera) return string.Empty;
            var source = camera.Generator is not null ? OpenVisionLanguageService.T("Equipment.Camera.Source.Generated", "촬영마다 생성", "Generated per capture")
                : camera.ImageSetId is not null ? OpenVisionLanguageService.T("Equipment.Camera.Source.ImageSet", "이미지 세트", "Image set")
                : camera.SingleImageSource is not null ? OpenVisionLanguageService.T("Equipment.Camera.Source.File", "파일 이미지", "Image file")
                : OpenVisionLanguageService.T("Equipment.Camera.Source.Scene", "가상 장면", "Virtual scene");
            var format = camera.SingleImageSource?.PixelFormat is { Length: > 0 } stored ? stored : IsHeightMapCamera ? "HeightMapFloat32LE" : OpenVisionLanguageService.T("Equipment.Camera.PixelRuntime", "촬영 시 결정", "Determined at capture");
            return $"{OpenVisionLanguageService.T("Equipment.Camera.SourceSummary", "원본", "Source")}: {source} · {OpenVisionLanguageService.T("Equipment.Camera.PixelSummary", "픽셀 형식", "Pixel format")}: {format}";
        }
    }
    public string CameraQualitySummary
    {
        get
        {
            if (!ShowCameraProperties || LinkedDevice?.Camera is not { } camera || IsHeightMapCamera) return string.Empty;
            var (pixelX, pixelY) = CameraJudgeRuleViewModel.PixelSizeMm(camera);
            var area = camera.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? CameraJudgeRuleViewModel.DefaultAreaMm2;
            var minimum = CameraJudgeRuleViewModel.MinimumDetectableAreaMm2(camera);
            var warning = area < minimum ? " · " + OpenVisionLanguageService.T("Equipment.Camera.BelowResolution", "기준이 분해능 추정 최소보다 작음", "Limit is below the estimated resolution minimum") : string.Empty;
            return $"{OpenVisionLanguageService.T("Equipment.Camera.QualitySummary", "불량 면적 기준", "Defect area limit")}: {area:0.##} mm² · {pixelX:0.##} × {pixelY:0.##} mm/px · {OpenVisionLanguageService.T("Equipment.Camera.MinimumArea", "9픽셀 최소 검출 면적", "9-pixel minimum detectable area")}: {minimum:0.##} mm²{warning}";
        }
    }
    // R5ZD3: 카메라 트리거 입력 · 조명을 바꿀 때, 같은 유닛 시퀀스에서 그 촬영 뒤에 있는 트리거 대기 · 조명 ON 스텝을 촬영 바로 앞(대기 → 조명 → 촬영)으로 옮긴다.
    // 적용 update 안에서 하므로 연결 변경과 한 편집이다(변경 전 시퀀스 조각은 PendingSequenceBefore가 기록에 넘긴다).
    // shortcut: 선형 시퀀스만 옮긴다(SequenceDefinitionEditor.Move 제한). 비선형이면 옮기지 않고 알림만 낸다. 연결 뒤에 스텝을 넣는 순서는 보지 않는다.
    private void MoveGateStepsBeforeCapture(string cameraDeviceId, string? trigger, string? light)
    {
        var editor = new SequenceDefinitionEditor();
        var moved = new List<string>();
        var failed = false;
        foreach (var sequence in _project.Sequences.Where(candidate => candidate.UnitId == _component.UnitId))
        {
            var capture = sequence.Steps.FirstOrDefault(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == cameraDeviceId);
            if (capture is null) continue;
            foreach (var (action, channel) in new[] { (SequenceStepAction.WaitSignal, trigger), (SequenceStepAction.SetSignal, light) })
            {
                var gate = channel is null ? null : sequence.Steps.FirstOrDefault(step => step.Action == action && step.TargetId == channel && step.Parameter == "true");
                if (gate is null || sequence.Steps.IndexOf(gate) < sequence.Steps.IndexOf(capture)) continue;
                var result = SequenceDefinitionEditor.IsStrictLinear(sequence)
                    ? editor.Move(sequence, gate.Id, sequence.Steps.IndexOf(capture) - sequence.Steps.IndexOf(gate)) : null;
                if (result is { IsAccepted: true }) moved.Add(gate.Name); else failed = true;
            }
        }
        if (moved.Count > 0) _pendingPairNotice = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZD3.Moved"), string.Join(", ", moved));
        else if (failed) _pendingPairNotice = OpenVisionLanguageService.T("R5ZD3.NotMoved");
    }

    // spec5:777: 트리거 입력은 장치 입력, 조명 출력은 I/O 점 블록에서 고른다. 배치된 장치는 카메라와 같은 유닛이어야 한다.
    private static bool IsSignalDevice(DeviceDefinition device, ChannelKind kind) => kind == ChannelKind.DigitalInput || device.Kind == DeviceKind.IoBlock;
    private IEnumerable<ChannelDefinition> CameraSignalChannels(ChannelKind kind, string? cameraUnitId)
    {
        var placedDevices = _project.Layouts.SelectMany(layout => layout.Components);
        return _project.Devices.Where(device => IsSignalDevice(device, kind))
            .SelectMany(device => device.ChannelIds.Select(id => (ChannelId: id, DeviceId: device.Id)))
            .DistinctBy(binding => binding.ChannelId, StringComparer.Ordinal)
            .Where(binding => string.IsNullOrEmpty(cameraUnitId) ||
                placedDevices.FirstOrDefault(part => part.BehaviorBindingId == binding.DeviceId)?.UnitId is not { } signalUnitId ||
                signalUnitId == cameraUnitId)
            .Select(binding => _project.Channels.FirstOrDefault(channel => channel.Id == binding.ChannelId && channel.Kind == kind))
            .OfType<ChannelDefinition>();
    }

    // 카메라 트리거 입력 · 조명 콤보의 항목 이름. 채널을 가진 신호 장치에 이 방향 채널이 하나뿐이고, 활성 배치에 그 장치에 묶인 이름 있는 부품이 하나면
    // 장비 배치에서 바꾼 그 부품 이름(ScreenNames 규칙, 예: 조명 부품 "상면 조명")을 쓴다. 그 밖에는 지금처럼 채널 정의 이름이다(채널이 여럿인 I/O는 채널 이름이 서로 구분해 준다).
    private string CameraSignalOptionName(ChannelDefinition channel, ChannelKind kind)
    {
        var owner = _project.Devices.FirstOrDefault(device => IsSignalDevice(device, kind) && device.ChannelIds.Contains(channel.Id));
        if (owner is not null
            && owner.ChannelIds.Count(id => _project.Channels.Any(candidate => candidate.Id == id && candidate.Kind == kind)) == 1
            && ScreenNames.BoundPartName(ScreenNames.ActiveLayout(_project), owner.Id) is { } partName)
            return partName;
        // 채널 이름이 없거나 채널 ID와 같으면 채널 ID 대신 BuildChannelOptions와 같은 "장치 이름 · 채널 태그"(없으면 태그 · "이름 없는 장치")를 쓴다.
        if (!string.IsNullOrWhiteSpace(channel.Name) && channel.Name != channel.Id) return ScreenNames.ChannelName(_project, channel.Id);
        return ScreenNames.TryTarget(_project, channel.Id) ?? ScreenLabel(null, DeviceDisplayTag.ForChannels(_project).GetValueOrDefault(channel.Id));
    }
    public bool IsCameraMounted => LinkedDevice?.Camera?.Geometry?.AxisId is not null;

    public string DraftName
    {
        get => _draftName;
        set
        {
            if (!SetProperty(ref _draftName, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(DisplayDraftName));
            OnPlacementDraftChanged("name");
        }
    }

    public string DisplayDraftName
    {
        get => IsNameDraft ? DraftName : ScreenNames.ExampleLabel(_project, "Part", _component.Id, DraftName);
        set { if (value != DisplayDraftName) DraftName = value; }
    }

    public string DraftXText
    {
        get => _draftXText;
        set => SetDraftXText(value ?? string.Empty);
    }

    public string DraftDepthText
    {
        get => _draftDepthText;
        set { if (SetProperty(ref _draftDepthText, value ?? string.Empty)) OnPlacementDraftChanged("y"); }
    }

    public string DraftBaseElevationText
    {
        get => _draftBaseElevationText;
        set { if (SetProperty(ref _draftBaseElevationText, value ?? string.Empty)) OnPlacementDraftChanged("z"); }
    }

    public string DraftRotationText
    {
        get => _draftRotationText;
        set { if (SetProperty(ref _draftRotationText, value ?? string.Empty)) OnPlacementDraftChanged(); }
    }

    public string DraftFootprintWidthText
    {
        get => _draftFootprintWidthText;
        set { if (SetProperty(ref _draftFootprintWidthText, value ?? string.Empty)) OnPlacementDraftChanged("length"); }
    }

    public string DraftFootprintDepthText
    {
        get => _draftFootprintDepthText;
        set { if (SetProperty(ref _draftFootprintDepthText, value ?? string.Empty)) OnPlacementDraftChanged("depth"); }
    }

    public string DraftVerticalHeightText
    {
        get => _draftVerticalHeightText;
        set { if (SetProperty(ref _draftVerticalHeightText, value ?? string.Empty)) OnPlacementDraftChanged("height"); }
    }

    public string DraftEquipmentXText
    {
        get => _draftConveyorStartText ?? (
            _component.Kind == LayoutComponentKind.Conveyor && double.TryParse(DraftXText, NumberStyles.Float, CultureInfo.CurrentCulture, out var center)
                ? FormatCoordinate(center - _baselineFootprintWidth / 2) : DraftXText);
        set
        {
            if (_component.Kind != LayoutComponentKind.Conveyor)
            {
                DraftXText = value;
                return;
            }

            var input = value ?? string.Empty;
            var centerText = NumericExpression.TryEvaluate(input, out var start)
                ? FormatCoordinate(start + _baselineFootprintWidth / 2)
                : input;
            SetDraftXText(centerText, input);
        }
    }

    private void SetDraftXText(string centerText, string? conveyorStartText = null)
    {
        if (_draftXText == centerText && _draftConveyorStartText == conveyorStartText) return;
        _draftConveyorStartText = conveyorStartText;
        SetProperty(ref _draftXText, centerText, nameof(DraftXText));
        OnPlacementDraftChanged("x");
        OnPropertyChanged(nameof(DraftEquipmentXText));
    }

    public string DraftInstallationHeightText
    {
        get => double.TryParse(DraftBaseElevationText, NumberStyles.Float, CultureInfo.CurrentCulture, out var baseHeight)
            ? FormatCoordinate(baseHeight + _baselineVerticalHeight) : DraftBaseElevationText;
        set
        {
            DraftBaseElevationText = double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var top)
                && double.IsFinite(top) ? FormatCoordinate(top - _baselineVerticalHeight) : value;
            OnPropertyChanged(nameof(DraftInstallationHeightText));
        }
    }

    public bool HasPendingPlacementDraft =>
        DraftUnitId != _baselineUnitId ||
        !string.Equals(DraftName, _baselineName, StringComparison.Ordinal) ||
        !string.Equals(DraftXText, FormatCoordinate(_baselineX), StringComparison.Ordinal) ||
        (_draftConveyorStartText is { } start && start != FormatCoordinate(_baselineX - _baselineFootprintWidth / 2)) ||
        !string.Equals(DraftDepthText, FormatCoordinate(_baselineDepth), StringComparison.Ordinal) ||
        !string.Equals(DraftBaseElevationText, FormatCoordinate(_baselineBaseElevation), StringComparison.Ordinal) ||
        !string.Equals(DraftRotationText, FormatCoordinate(_baselineRotationDegrees), StringComparison.Ordinal) ||
        !string.Equals(DraftFootprintWidthText, FormatCoordinate(_baselineFootprintWidth), StringComparison.Ordinal) ||
        !string.Equals(DraftFootprintDepthText, FormatCoordinate(_baselineFootprintDepth), StringComparison.Ordinal) ||
        !string.Equals(DraftVerticalHeightText, FormatDraftVerticalHeight(_baselineVerticalHeight), StringComparison.Ordinal);

    // 사용자 승인 2026-12-05 "A — 한 조각": 속성 열의 배치 값 칸은 적용 전 초안이면 그 칸만 옅은 청록 바탕이다(설정 칸은 EquipmentInspectorField.IsDraft).
    public bool IsNameDraft => !string.Equals(DraftName, _baselineName, StringComparison.Ordinal);
    public bool IsUnitDraft => DraftUnitId != _baselineUnitId;
    public bool IsXDraft => !string.Equals(DraftXText, FormatCoordinate(_baselineX), StringComparison.Ordinal)
        || _draftConveyorStartText is { } start && start != FormatCoordinate(_baselineX - _baselineFootprintWidth / 2);
    public bool IsYDraft => !string.Equals(DraftDepthText, FormatCoordinate(_baselineDepth), StringComparison.Ordinal);
    public bool IsZDraft => !string.Equals(DraftBaseElevationText, FormatCoordinate(_baselineBaseElevation), StringComparison.Ordinal);

    private void NotifyPlacementFieldDrafts()
    {
        foreach (var name in new[] { nameof(IsNameDraft), nameof(IsUnitDraft), nameof(IsXDraft), nameof(IsYDraft), nameof(IsZDraft) }) OnPropertyChanged(name);
    }

    public ICommand ApplyPlacementDraftCommand => _applyPlacementDraftCommand;
    public ICommand DiscardPlacementDraftCommand => _discardPlacementDraftCommand;

    public string PlacementDraftError
    {
        get => _placementDraftError;
        private set => SetProperty(ref _placementDraftError, value);
    }

    public bool TryApplyPlacementDraft()
    {
        if (!HasPendingPlacementDraft)
        {
            return true;
        }

        if (!TryValidatePlacementDraft(out var draft)) return false;

        if (!_applyPlacementDraft(_item, draft))
        {
            PlacementDraftError = OpenVisionLanguageService.T(
                "Equipment.PlacementDraftUnavailable",
                "현재 부품을 편집할 수 없습니다. 선택과 편집 모드를 확인하세요.",
                "This component cannot be edited now. Check the selection and editing mode.");
            return false;
        }

        DiscardPlacementDraft();
        return true;
    }

    // 영향 보기에서는 오류 표시나 초안 상태를 바꾸지 않고 속성 열에 보이는 좌표만 읽는다.
    internal bool TryReadPlacementCoordinates(out double x, out double y, out double z)
    {
        x = y = z = 0;
        return (!ShowEquipmentPlacementX || TryParseCoordinate(DraftEquipmentXText, out x) && x is >= -5000 and <= 5000)
            && TryParseCoordinate(DraftDepthText, out y) && y is >= -5000 and <= 5000
            && (!ShowCameraProperties || TryParseCoordinate(DraftInstallationHeightText, out z) && (!IsZDraft || z is >= 50 and <= 2000));
    }

    private bool TryValidatePlacementDraft(out LayoutPlacementDraft draft)
    {
        draft = default;
        var name = DraftName.Trim();
        if (!UnitOptions.Any(option => option.Id == DraftUnitId) || name.Length is < 1 or > 80 ||
            !TryParseCoordinate(DraftXText, out var x) ||
            !TryParseCoordinate(DraftDepthText, out var depth) ||
            !TryParseCoordinate(DraftBaseElevationText, out var baseElevation) ||
            !TryParseCoordinate(DraftRotationText, out var rotation) || rotation is < -360 or > 360 ||
            !TryParseDimension(DraftFootprintWidthText, out var footprintWidth) ||
            !TryParseDimension(DraftFootprintDepthText, out var footprintDepth) ||
            !TryParseDimension(DraftVerticalHeightText, out var verticalHeight))
        {
            PlacementDraftError = OpenVisionLanguageService.T(
                "Equipment.PlacementDraftInvalid",
                "이름은 1~80자, 회전은 -360~360°, 길이·폭·높이는 1~10000 LU로 입력하고 좌표를 확인하세요.",
                "Enter a 1–80 character name, valid coordinates, rotation from -360 to 360°, and width/depth/height from 1 to 10000 LU.");
            return false;
        }

        if (!_baselineHasExplicitVerticalEnvelope &&
            string.Equals(DraftVerticalHeightText, FormatDraftVerticalHeight(_baselineVerticalHeight), StringComparison.Ordinal))
        {
            verticalHeight = _baselineVerticalHeight;
        }

        if (_item.CurrentName != _baselineName || _item.CurrentX != _baselineX ||
            _item.CurrentY != _baselineDepth || _item.CurrentVerticalBaseElevation != _baselineBaseElevation ||
            _item.CurrentRotationDegrees != _baselineRotationDegrees || _item.CurrentWidth != _baselineFootprintWidth ||
            _item.CurrentHeight != _baselineFootprintDepth || _item.VerticalHeight != _baselineVerticalHeight ||
            _item.HasExplicitVerticalEnvelope != _baselineHasExplicitVerticalEnvelope || (_item.CurrentUnitId ?? string.Empty) != _baselineUnitId)
        {
            PlacementDraftError = OpenVisionLanguageService.T(
                "Equipment.PlacementDraftStale",
                "부품이 다른 작업에서 변경되었습니다. 초안을 버리고 현재 값을 다시 확인하세요.",
                "The component changed elsewhere. Discard the draft and review the current values.");
            return false;
        }

        draft = new LayoutPlacementDraft(
            name,
            x,
            depth,
            baseElevation,
            rotation,
            footprintWidth,
            footprintDepth,
            verticalHeight,
            _baselineHasExplicitVerticalEnvelope ||
                !string.Equals(DraftVerticalHeightText, FormatDraftVerticalHeight(_baselineVerticalHeight), StringComparison.Ordinal),
            string.IsNullOrEmpty(DraftUnitId) ? null : DraftUnitId,
            true);
        return true;
    }

    public void DiscardPlacementDraft()
    {
        _placementErrors.Clear();
        NotifyInspectorErrors();
        _baselineUnitId = _item.CurrentUnitId ?? string.Empty;
        DraftUnitId = _baselineUnitId;
        _baselineName = _item.CurrentName;
        _baselineX = _item.CurrentX;
        _baselineDepth = _item.CurrentY;
        _baselineBaseElevation = _item.CurrentVerticalBaseElevation;
        _baselineRotationDegrees = _item.CurrentRotationDegrees;
        _baselineFootprintWidth = _item.CurrentWidth;
        _baselineFootprintDepth = _item.CurrentHeight;
        _baselineVerticalHeight = _item.VerticalHeight;
        _baselineHasExplicitVerticalEnvelope = _item.HasExplicitVerticalEnvelope;
        DraftName = _baselineName;
        DraftXText = FormatCoordinate(_baselineX);
        DraftDepthText = FormatCoordinate(_baselineDepth);
        DraftBaseElevationText = FormatCoordinate(_baselineBaseElevation);
        DraftRotationText = FormatCoordinate(_baselineRotationDegrees);
        DraftFootprintWidthText = FormatCoordinate(_baselineFootprintWidth);
        DraftFootprintDepthText = FormatCoordinate(_baselineFootprintDepth);
        DraftVerticalHeightText = FormatDraftVerticalHeight(_baselineVerticalHeight);
        if (_placementErrors.Count > 0)
        {
            _placementErrors.Clear();
            NotifyInspectorErrors();
        }
        PlacementDraftError = string.Empty;
        OnPropertyChanged(nameof(DraftInstallationHeightText));
        OnPropertyChanged(nameof(DraftEquipmentXText));
        OnPropertyChanged(nameof(HasPendingPlacementDraft));
        NotifyInspectorDraftChanged();
        OnPropertyChanged(nameof(DraftSummaryText));
        NotifyPlacementFieldDrafts();
        _applyPlacementDraftCommand?.RaiseCanExecuteChanged();
        _discardPlacementDraftCommand?.RaiseCanExecuteChanged();
    }

    public bool ShowAxisDriveProperties => _axis is not null;
    public string AxisUnit => _axis?.Unit ?? string.Empty;
    public string DraftAxisMinText { get => _draftAxisMinText; set { if (SetProperty(ref _draftAxisMinText, value ?? string.Empty)) OnAxisDriveDraftChanged(); } }
    public string DraftAxisMaxText { get => _draftAxisMaxText; set { if (SetProperty(ref _draftAxisMaxText, value ?? string.Empty)) OnAxisDriveDraftChanged(); } }
    public string DraftAxisHomeText { get => _draftAxisHomeText; set { if (SetProperty(ref _draftAxisHomeText, value ?? string.Empty)) OnAxisDriveDraftChanged(); } }
    public string DraftAxisSpeedText { get => _draftAxisSpeedText; set { if (SetProperty(ref _draftAxisSpeedText, value ?? string.Empty)) OnAxisDriveDraftChanged(); } }
    public string AxisDriveDraftError { get => _axisDriveDraftError; private set => SetProperty(ref _axisDriveDraftError, value); }
    public bool HasPendingAxisDriveDraft => _axis is not null &&
        (DraftAxisMinText != FormatCoordinate(_baselineAxisMin) || DraftAxisMaxText != FormatCoordinate(_baselineAxisMax) ||
         DraftAxisHomeText != FormatCoordinate(_baselineAxisHome) || DraftAxisSpeedText != FormatCoordinate(_baselineAxisSpeed));
    public bool HasPendingInspectorDraft => HasPendingPlacementDraft || HasPendingAxisDriveDraft || HasPendingSettingsDraft;
    public ICommand ApplyAxisDriveDraftCommand => _applyAxisDriveDraftCommand;
    public ICommand DiscardAxisDriveDraftCommand => _discardAxisDriveDraftCommand;

    private bool CanApplySettings() => !_disposed && _canEditDefinition() && _teaching?.CanApplySelection != false;

    public bool TryApplyInspectorDraft()
    {
        if (_disposed || !_canEditDefinition()) return false;
        if (_teaching?.IsBatchReview == true) return _teaching.TryApplyBatch();
        var placementPending = HasPendingPlacementDraft;
        var axisPending = HasPendingAxisDriveDraft;
        var settingsPending = HasPendingSettingsDraft;
        if (!placementPending && !axisPending && !settingsPending) return true;
        LayoutPlacementDraft placement = default;
        double min = 0, max = 0, home = 0, speed = 0;
        Action? settingsUpdate = null;
        if (placementPending && (!TryValidateEquipmentPlacement() || !TryValidatePlacementDraft(out placement))) return false;
        if (axisPending && !TryValidateAxisDriveDraft(out min, out max, out home, out speed)) return false;
        if (settingsPending && !TryValidateSettingsDraft(out settingsUpdate, placementPending ? placement.PositionDepth : null)) return false;
        if (_applySettingsDraft is null)
            return TryApplyPlacementDraft() && TryApplyAxisDriveDraft();
        if (!CommitInspectorEdit(settingsPending, () =>
        {
            if (placementPending)
            {
                // 설정 초안이 없을 때 카메라를 옮기면 보는 점 Y도 같은 만큼 옮긴다. 다만 [카메라 바로 아래를 봄]이 켜져 있으면 보는 점을 옮긴 몸통 Y에 맞춘다.
                // 이 체크(토글)는 HasPendingSettingsDraft에 들어가지 않아, 보는 점 칸 값이 기준값과 같으면(예: 0 → 0) 이 경로로 와서 체크가 풀리고 옛 차이만큼 밀렸다(역할 2회차).
                if (!settingsPending && LinkedDevice?.Camera is { Geometry: { } cameraGeometry } movingCamera && placement.PositionDepth != _item.CurrentY)
                    movingCamera.Geometry = cameraGeometry with { CenterY = Math.Clamp(SettingsFields.FirstOrDefault(field => field.Id == "lookStraight")?.IsChecked == true
                        ? placement.PositionDepth : cameraGeometry.CenterY + placement.PositionDepth - _item.CurrentY, -1000, 1000) };
                _item.CurrentName = placement.Name;
                _item.CurrentUnitId = placement.UnitId;
                _item.SetCurrentX(placement.PositionX, snapToGrid: false);
                _item.SetCurrentY(placement.PositionDepth, snapToGrid: false);
                _item.CurrentRotationDegrees = placement.RotationDegrees;
                _item.CurrentWidth = placement.FootprintWidth;
                _item.CurrentHeight = placement.FootprintDepth;
                _item.CurrentVerticalBaseElevation = placement.BaseElevation;
                if (placement.ApplyVerticalHeight) _item.CurrentVerticalHeight = placement.VerticalHeight;
            }
            if (axisPending && _axis is not null)
            {
                _axis.SoftLimitMin = min;
                _axis.SoftLimitMax = max;
                _axis.HomePosition = home;
                _axis.MaxVelocity = speed;
            }
            settingsUpdate?.Invoke();
            // Finish this draft before the layout owner publishes the committed definition.
            DiscardInspectorDraft();
        })) return false;
        FlushPairNotice();
        return true;
    }

    public string PlacementNameError => PlacementError("name");
    public string PlacementUnitError => PlacementError("unit");
    public string PlacementXError => PlacementError("x");
    public string PlacementYError => PlacementError("y");
    public string PlacementZError => PlacementError("z");
    public string PlacementLengthError => PlacementError("length");
    public string PlacementDepthError => PlacementError("depth");
    public string PlacementHeightError => PlacementError("height");
    public bool HasPlacementNameError => PlacementNameError.Length > 0;
    public bool HasPlacementUnitError => PlacementUnitError.Length > 0;
    public bool HasPlacementXError => PlacementXError.Length > 0;
    public bool HasPlacementYError => PlacementYError.Length > 0;
    public bool HasPlacementZError => PlacementZError.Length > 0;
    public bool HasPlacementLengthError => PlacementLengthError.Length > 0;
    public bool HasPlacementDepthError => PlacementDepthError.Length > 0;
    public bool HasPlacementHeightError => PlacementHeightError.Length > 0;
    public bool HasPlacementValidationErrors => _placementErrors.Count > 0;
    public bool HasInspectorValidationErrors => HasPlacementValidationErrors || HasSettingsValidationErrors;
    public string InspectorValidationSummary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.ErrorCountFormat"),
        _placementErrors.Count + SettingsFields.Count(field => field.HasError));
    public string PlacementValidationSummary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.ErrorCountFormat"), _placementErrors.Count);
    public bool HasSettingsValidationErrors => SettingsFields.Any(field => field.HasError);
    public string SettingsValidationSummary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.ErrorCountFormat"), SettingsFields.Count(field => field.HasError));
    private string PlacementError(string id) => _placementErrors.GetValueOrDefault(id) ?? string.Empty;
    private void NotifyInspectorErrors()
    {
        OnPropertyChanged(nameof(HasInspectorValidationErrors));
        OnPropertyChanged(nameof(InspectorValidationSummary));
        foreach (var property in new[] { nameof(PlacementNameError), nameof(PlacementUnitError), nameof(PlacementXError), nameof(PlacementYError), nameof(PlacementZError),
            nameof(PlacementLengthError), nameof(PlacementDepthError), nameof(PlacementHeightError), nameof(HasPlacementNameError), nameof(HasPlacementUnitError), nameof(HasPlacementXError), nameof(HasPlacementYError), nameof(HasPlacementZError), nameof(HasPlacementLengthError), nameof(HasPlacementDepthError), nameof(HasPlacementHeightError), nameof(HasPlacementValidationErrors), nameof(PlacementValidationSummary), nameof(HasSettingsValidationErrors), nameof(SettingsValidationSummary) }) OnPropertyChanged(property);
    }
    // 칸 이름 끝의 한글 음절 받침으로 조사를 고른다(spec5:283). 한글이 없으면 받침 없음으로 본다.
    internal static string Particle(string name, bool topic)
    {
        var hasFinal = false;
        for (var i = name.Length - 1; i >= 0; i--)
        {
            if (name[i] is < '가' or > '힣') continue;
            hasFinal = (name[i] - 0xAC00) % 28 != 0;
            break;
        }
        return topic ? hasFinal ? "은" : "는" : hasFinal ? "을" : "를";
    }
    private static string FieldMessage(string key, string name, bool topic, string range, string input = "") =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), name, Particle(name, topic), range, input);
    private static string NumberError(string text, double minimum, double maximum, string name, out double value, bool integer = false, string unit = "", bool positive = false)
    {
        value = 0;
        var range = string.Format(CultureInfo.CurrentCulture, "{0}~{1}{2}", minimum, maximum, unit.Length == 0 ? "" : " " + unit);
        if (string.IsNullOrWhiteSpace(text)) return FieldMessage("R24.FieldEmpty", name, false, range);
        if (!NumericExpression.TryEvaluate(text, out value)) return FieldMessage("R24.FieldNotNumber", name, true, range, text.Trim());
        if (positive && value <= 0) return FieldMessage("R24.PositiveRequired", name, false, range, text.Trim());
        if (integer && value != Math.Truncate(value)) return OpenVisionLanguageService.T("R24.IntegerRequired");
        // spec5:1808 · 1770: 범위 밖은 "〈이름〉은/는 〈범위〉 범위로 입력하세요 (입력값: x)."
        return value < minimum || value > maximum ? FieldMessage("R24.RangeRequiredNamed", name, true, range, text.Trim()) : string.Empty;
    }
    // 칸 라벨 끝의 "(mm)" · "(mm · 전진 거리)"에서 단위만 꺼낸다. 괄호가 없으면 단위 없음.
    private static string FieldUnit(string unitText)
    {
        var open = unitText.IndexOf('(');
        var close = open < 0 ? -1 : unitText.IndexOf(')', open + 1);
        if (close < 0) return string.Empty;
        var inner = unitText[(open + 1)..close];
        var dot = inner.IndexOf(" · ", StringComparison.Ordinal);
        return (dot >= 0 ? inner[..dot] : inner).Trim();
    }
    private bool TryValidateEquipmentPlacement(string? only = null)
    {
        if (only is null) _placementErrors.Clear();
        else _placementErrors.Remove(only);
        if (only is null or "name")
        {
            var nameLength = DraftName.Trim().Length;
            if (nameLength == 0) _placementErrors["name"] = OpenVisionLanguageService.T("R24.NameRequired");
            else if (nameLength > 60) _placementErrors["name"] = OpenVisionLanguageService.T("R24.NameTooLong");
        }
        if (only is null or "unit" && !ShowWorkpieceProperties && !UnitOptions.Any(option => option.Id == DraftUnitId))
            _placementErrors["unit"] = OpenVisionLanguageService.T("R24.UnitRequired");
        void Check(string id, string text, double minimum, double maximum, string name, string unit = "mm")
        {
            if (only is not null && (id != only || IsPartialExpression(text))) return;
            var error = NumberError(text, minimum, maximum, name, out _, unit: unit);
            if (error.Length > 0) _placementErrors[id] = error;
        }
        if (ShowWorkpieceProperties)
        {
            Check("length", DraftFootprintWidthText, 10, 1000, OpenVisionLanguageService.T("R24.Caption.length")); Check("depth", DraftFootprintDepthText, 10, 1000, OpenVisionLanguageService.T("R24.Caption.width")); Check("height", DraftVerticalHeightText, 1, 500, OpenVisionLanguageService.T("R24.Caption.height"));
        }
        else
        {
            if (ShowEquipmentPlacementX) Check("x", DraftEquipmentXText, -5000, 5000, OpenVisionLanguageService.T("R24.FieldName.x"));
            Check("y", DraftDepthText, -5000, 5000, OpenVisionLanguageService.T("R24.FieldName.y"));
            // An unchanged schematic height is not a new installation-height input.
            // The common placement validator still checks dimensions, finite values and stale state.
            var unchangedVerticalPlacement = TryParseCoordinate(DraftBaseElevationText, out var baseElevation) &&
                baseElevation == _baselineBaseElevation && double.IsFinite(_baselineVerticalHeight) &&
                _baselineVerticalHeight is >= 1 and <= 10000 &&
                string.Equals(DraftVerticalHeightText, FormatDraftVerticalHeight(_baselineVerticalHeight), StringComparison.Ordinal);
            if (ShowCameraProperties && !unchangedVerticalPlacement) Check("z", DraftInstallationHeightText, 50, 2000, OpenVisionLanguageService.T("R24.Field.z").Replace(" (mm)", ""), "LU");
        }
        PlacementDraftError = _placementErrors.Values.FirstOrDefault() ?? string.Empty;
        NotifyInspectorErrors();
        return _placementErrors.Count == 0;
    }

    public void DiscardInspectorDraft()
    {
        DiscardPlacementDraft();
        DiscardAxisDriveDraft();
        DiscardSettingsDraft();
    }

    public bool TryApplyAxisDriveDraft()
    {
        if (!HasPendingAxisDriveDraft) return true;
        if (!TryValidateAxisDriveDraft(out var min, out var max, out var home, out var speed)) return false;

        if (!_applyAxisDriveDraft(_item, _axis!, min, max, home, speed))
        {
            AxisDriveDraftError = OpenVisionLanguageService.T("Equipment.PlacementDraftUnavailable", "현재 부품을 편집할 수 없습니다. 선택과 편집 모드를 확인하세요.", "This component cannot be edited now. Check the selection and editing mode.");
            return false;
        }

        DiscardAxisDriveDraft();
        return true;
    }

    private bool TryValidateAxisDriveDraft(out double min, out double max, out double home, out double speed)
    {
        min = max = home = speed = 0;
        if (_axis is null) return false;
        if (!TryParseAxisValue(DraftAxisMinText, out min) || !TryParseAxisValue(DraftAxisMaxText, out max) ||
            !TryParseAxisValue(DraftAxisHomeText, out home) || !TryParseAxisValue(DraftAxisSpeedText, out speed) ||
            min >= max || home < min || home > max || speed <= 0)
        {
            AxisDriveDraftError = OpenVisionLanguageService.T("Equipment.AxisDriveDraftInvalid", "최소·최대 범위, 원점과 양수 속도를 확인하세요.", "Check the travel range, home position, and positive speed.");
            return false;
        }

        if ((_axis.SoftLimitMin ?? 0) != _baselineAxisMin || (_axis.SoftLimitMax ?? 300) != _baselineAxisMax ||
            _axis.HomePosition != _baselineAxisHome || _axis.MaxVelocity != _baselineAxisSpeed)
        {
            AxisDriveDraftError = OpenVisionLanguageService.T("Equipment.AxisDriveDraftStale", "축이 다른 작업에서 변경되었습니다. 초안을 버리고 현재 값을 다시 확인하세요.", "The axis changed elsewhere. Discard the draft and review the current values.");
            return false;
        }

        return true;
    }

    public void DiscardAxisDriveDraft()
    {
        if (_axis is null)
        {
            OnPropertyChanged(nameof(ShowAxisDriveProperties));
            OnPropertyChanged(nameof(HasPendingAxisDriveDraft));
            NotifyInspectorDraftChanged();
            return;
        }
        _baselineAxisMin = _axis.SoftLimitMin ?? 0;
        _baselineAxisMax = _axis.SoftLimitMax ?? 300;
        _baselineAxisHome = _axis.HomePosition;
        _baselineAxisSpeed = _axis.MaxVelocity;
        DraftAxisMinText = FormatCoordinate(_baselineAxisMin);
        DraftAxisMaxText = FormatCoordinate(_baselineAxisMax);
        DraftAxisHomeText = FormatCoordinate(_baselineAxisHome);
        DraftAxisSpeedText = FormatCoordinate(_baselineAxisSpeed);
        AxisDriveDraftError = string.Empty;
        OnPropertyChanged(nameof(HasPendingAxisDriveDraft));
        NotifyInspectorDraftChanged();
        OnPropertyChanged(nameof(ShowAxisDriveProperties));
    }

    public IReadOnlyList<EquipmentInspectorFieldRow> SettingsRows => _settingsRows;
    /// <summary>
    /// 축(리니어 · 회전 스테이지)의 위치 티칭 표(시운전 모듈 기여). 축이 아니거나 연결된 축 정의가 없거나 모듈이 없으면 null이다.
    /// null이면 "teach" 설정 칸도 만들지 않으며, 저장된 티칭 위치는 [변경 적용]에서 그대로 둔다.
    /// </summary>
    public OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor? Teaching => _teaching;
    public bool ShowAxisTeaching => _teaching is not null;
    /// <summary>오른쪽 설정 탭의 일반 설정 칸 목록을 보일지. 축은 위치 표 대신 [범위·속도]를 눌렀을 때만 보인다.</summary>
    public bool ShowSettingsFieldRows => _teaching is null || _teaching.IsRangeMode;

    /// <summary>
    /// 위치 티칭 머리줄 대상 "센서 이송 X축 · AX-01": 부품 이름(없으면 축 화면 이름)과 장비 목록 · 속성 머리와 같은 화면 태그(DeviceDisplayTag.ForLayout).
    /// 부품 ID("stage-1")는 보이지 않는다(사용자 지시 2026-12-03).
    /// </summary>
    public string AxisTeachingHeaderText
    {
        get
        {
            if (_axis is null) return string.Empty;
            var name = !string.IsNullOrWhiteSpace(_component.Name) ? _component.Name
                : ScreenNames.AxisName(_project, _axis.Id) is { Length: > 0 } axisName && !string.IsNullOrWhiteSpace(axisName) ? axisName
                : OpenVisionLanguageService.T("ScreenName.UnnamedDevice");
            var tag = DeviceDisplayTag.ForLayout(_project, _layoutDefinition).GetValueOrDefault(_component.Id, string.Empty);
            return tag.Length > 0 ? $"{name} · {tag}" : name;
        }
    }

    /// <summary>머리줄 도움말 "원래 ID: stage-1".</summary>
    public string? AxisTeachingHeaderIdTip => ScreenNames.IdTip(_component.Id);

    // 설정 칸은 되돌리기 · 적용마다 새로 만들어지므로 표는 한 번만 만들고 새 "teach" 칸에 다시 연결한다. 검색 · 쪽 · 범위 보기 상태는 유지된다.
    // 기여가 없으면(공개판) 거짓을 돌려주고, 이때 "teach" 칸은 만들지 않는다.
    private bool TryAttachTeachingTable(EquipmentInspectorField teachField)
    {
        if (_teaching is null)
        {
            if (_axis is null || _createAxisTeaching?.Invoke(new(_project, _axis, _component.Id, () => !_disposed && _canEditDefinition())) is not { } created) return false;
            _teaching = created;
            _teaching.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(_teaching.IsRangeMode)) OnPropertyChanged(nameof(ShowSettingsFieldRows));
                if (e.PropertyName == nameof(_teaching.PendingStepTarget)) OnSettingsDraftChanged();
                if (e.PropertyName == nameof(_teaching.CanApplySelection))
                {
                    _applyEquipmentPlacementDraftCommand.RaiseCanExecuteChanged();
                    _applySettingsDraftCommand.RaiseCanExecuteChanged();
                }
            };
            OnPropertyChanged(nameof(Teaching)); OnPropertyChanged(nameof(ShowAxisTeaching)); OnPropertyChanged(nameof(ShowSettingsFieldRows));
        }
        _teaching.Attach(teachField);
        return true;
    }
    public IEnumerable<EquipmentInspectorField> SettingsFields => _settingsRows.SelectMany(row => row.Second is null ? new[] { row.First } : new[] { row.First, row.Second }).Concat(_ioFields);
    /// <summary>왼쪽 "I/O 채널" 묶음의 보드# · 채널 · 극성 칸(spec5:288). 오른쪽 설정 행에는 넣지 않고 같은 임시 편집 흐름(SettingsFields)에만 참여한다. 컨베이어 · 실린더 · 디지털 I/O · 센서만 가진다.</summary>
    public IReadOnlyList<EquipmentInspectorField> IoChannelFields => _ioFields;
    public bool HasIoChannelFields => _ioFields.Count > 0;
    public string IoChannelAddressText
    {
        get
        {
            if (LinkedDevice is not { } device || IoChannelAddressing.DirectionOf(_project, _component, device) is not { } direction) return string.Empty;
            return IoChannelAddressing.Assign(_project, device.Id, IoDraftNumber("ioBoard"), IoDraftNumber("ioChannel")).FirstOrDefault(entry => entry.Device == device) is { } own ? IoChannelAddressing.Detail(direction, own.Address) : string.Empty;
        }
    }
    /// <summary>같은 채널 경고 줄(spec5:291). 임시 편집 값까지 반영해 칸이 바뀔 때마다 다시 계산한다. 입력은 막지 않는다.</summary>
    public IReadOnlyList<string> IoChannelWarnings
    {
        get
        {
            if (LinkedDevice is not { } device || IoChannelAddressing.DirectionOf(_project, _component, device) is not { } direction) return [];
            var all = IoChannelAddressing.Assign(_project, device.Id, IoDraftNumber("ioBoard"), IoDraftNumber("ioChannel"));
            if (all.FirstOrDefault(entry => entry.Device == device) is not { } own) return [];
            // 사용자 지시 2026-12-03 · 시안 v26 R04: 겹친 장치는 "이름 · 태그"로만 보인다(장치 ID · 신호 키는 화면 글에 쓰지 않음).
            var tags = DeviceDisplayTag.ForDevices(_project);
            return all.Where(entry => entry.Device != device && entry.Direction == direction && entry.Address == own.Address)
                .Select(entry => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26Eq.IoSameChannel"), IoChannelAddressing.Detail(direction, own.Address),
                    tags.TryGetValue(entry.Device.Id, out var tag) && tag.Length > 0 ? entry.Component.Name + " · " + tag : entry.Component.Name)).ToArray();
        }
    }
    private static readonly HashSet<string> ExpandedIoChannelComponents = new(StringComparer.Ordinal);
    /// <summary>장치별 펼침 기억(spec5:292). 칸을 반영해 편집기가 다시 만들어져도 펼침이 남는다.</summary>
    public bool IsIoChannelExpanded
    {
        get => ExpandedIoChannelComponents.Contains(_component.Id);
        set { if (value ? ExpandedIoChannelComponents.Add(_component.Id) : ExpandedIoChannelComponents.Remove(_component.Id)) OnPropertyChanged(); }
    }
    private int? IoDraftNumber(string id) => _ioFields.FirstOrDefault(field => field.Id == id) is { } field && NumericExpression.TryEvaluate(field.Value, out var number) && number == Math.Truncate(number) && number >= field.Minimum && number <= field.Maximum ? (int)number : null;
    private List<EquipmentInspectorField> BuildIoFields()
    {
        var list = new List<EquipmentInspectorField>();
        if (LinkedDevice is not { } device || IoChannelAddressing.DirectionOf(_component.Kind) is null) return list;
        string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        list.Add(new EquipmentInspectorField("ioBoard", OpenVisionLanguageService.T("IoChannel.Board"), Text(device.BoardNumber), OnSettingsDraftChanged, 0, 99, integer: true, text: true) { ToolTip = OpenVisionLanguageService.T("IoChannel.AutoTip") });
        list.Add(new EquipmentInspectorField("ioChannel", OpenVisionLanguageService.T("IoChannel.Channel"), Text(device.ChannelNumber), OnSettingsDraftChanged, 0, 255, integer: true, text: true) { ToolTip = OpenVisionLanguageService.T("IoChannel.AutoTip") });
        list.Add(new EquipmentInspectorField("ioPolarity", OpenVisionLanguageService.T("IoChannel.Polarity"), device.Polarity == "NC" ? "NC" : "NO", OnSettingsDraftChanged,
            options: [new LayoutPropertyOption("NO", OpenVisionLanguageService.T("IoChannel.PolarityNO")), new LayoutPropertyOption("NC", OpenVisionLanguageService.T("IoChannel.PolarityNC"))]));
        return list;
    }
    /// <summary>왼쪽 인라인 폼에 보이는 칸. 시안(spec5:278) 종류별 필드만 담고, 공용 칸은 SettingsFields와 같은 인스턴스다.</summary>
    public IReadOnlyList<EquipmentInspectorField> OutlineFields => _outlineFields;
    public CameraCaptureGridCorrection? CaptureGridCorrection => CameraCaptureGridCorrection.Find(_project, _layoutDefinition, _component);
    public bool HasCaptureGridCorrection => CaptureGridCorrection is not null;
    /// <summary>
    /// 위치 수 격자가 한 줄로 줄어든다는 안내(R5ZS7). 장비 목록 줄 템플릿(EquipmentOutlineView)은 줄마다 이 값 하나에 바인딩한다.
    /// 예전에는 줄마다 카메라 뷰모델의 글 · 표시 여부 두 값을 조상 DataContext로 찾아 바인딩해 카메라 알림마다 줄 수 × 2번 다시 읽었다.
    /// </summary>
    public string CaptureSpotLineNoticeText => CaptureGridCorrection?.Notice ?? string.Empty;

    internal void NotifyCaptureGridCorrectionChanged()
    {
        OnPropertyChanged(nameof(CaptureGridCorrection));
        OnPropertyChanged(nameof(HasCaptureGridCorrection));
        OnPropertyChanged(nameof(CaptureSpotLineNoticeText));
    }
    public bool HasOutlineFields => _outlineFields.Count > 0;
    /// <summary>인라인 폼 "상세 설정" 접는 영역의 칸. OutlineFields에 없는 설정 칸을 같은 인스턴스로 담아 오른쪽 속성 패널과 한 초안을 공유한다.</summary>
    public IReadOnlyList<EquipmentInspectorField> AdvancedOutlineFields => _advancedOutlineFields;
    public bool HasAdvancedOutlineFields => _advancedOutlineFields.Count > 0;
    private static readonly HashSet<string> ExpandedAdvancedComponents = new(StringComparer.Ordinal);
    /// <summary>장치별 펼침 기억(IsIoChannelExpanded와 같은 방식). 기본은 접힘.</summary>
    public bool IsAdvancedExpanded
    {
        get => ExpandedAdvancedComponents.Contains(_component.Id);
        set { if (value ? ExpandedAdvancedComponents.Add(_component.Id) : ExpandedAdvancedComponents.Remove(_component.Id)) OnPropertyChanged(); }
    }
    public bool HasPendingSettingsDraft => _teaching?.PendingStepTarget is not null || SettingsFields.Any(field => !field.IsToggle && field.Value != field.Baseline);

    /// <summary>
    /// 시안 v26 L03: 적용 전 초안 값을 목록의 고른 행 아래 줄에 청록으로 보이는 짧은 요약("시야 가로 150 mm · X 400").
    /// 위치 · 설정 칸 중 기준값과 다른 것만 모은다. 초안이 없으면 빈 문자열이다.
    /// </summary>
    public string DraftSummaryText
    {
        get
        {
            var parts = new List<string>();
            if (!string.Equals(DraftXText, FormatCoordinate(_baselineX), StringComparison.Ordinal)) parts.Add("X " + DraftXText);
            if (!string.Equals(DraftDepthText, FormatCoordinate(_baselineDepth), StringComparison.Ordinal)) parts.Add("Y " + DraftDepthText);
            if (!string.Equals(DraftBaseElevationText, FormatCoordinate(_baselineBaseElevation), StringComparison.Ordinal)) parts.Add("Z " + DraftBaseElevationText);
            foreach (var field in SettingsFields.Where(field => !field.IsToggle && field.Value != field.Baseline))
                parts.Add(field.Id == "teach" ? TeachingDraftSummary(field.Value)
                    : (field.CaptionText + " " + field.DisplayValue + (field.UnitText.Length > 0 ? " " + field.UnitText.Trim(' ', '(', ')') : string.Empty)).Trim());
            if (_teaching?.PendingStepTarget is { } pending)
                parts.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Teaching.IncludeStep"), pending.Number));
            return string.Join(" · ", parts);
        }
    }

    // 역할 실습 R1(웨이퍼, 2026-12-06): 티칭 칸 값은 저장 문자열("이름=값; …")이라 그대로 붙이면 "티칭 위치 =0 이름=값; …"처럼 보였다.
    // 목록 줄에는 개수와 "이름 값 단위"를 읽는 글로 보인다. 이름이 빈 행은 "이름 없음"으로 적는다(검사는 적용 때 표가 한다).
    private string TeachingDraftSummary(string value)
    {
        var unit = _axis?.Unit is { Length: > 0 } axisUnit ? " " + axisUnit : string.Empty;
        var entries = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(entry => entry.Split('=', 2) is var pair && pair.Length == 2
                ? (Name: pair[0].Trim(), Value: pair[1].Trim())
                : (Name: entry.Trim(), Value: string.Empty))
            .Select(entry => (entry.Name.Length > 0 ? entry.Name : OpenVisionLanguageService.T("Equipment.OutlineTeachUnnamed"))
                + (entry.Value.Length > 0 ? " " + entry.Value + unit : string.Empty))
            .ToArray();
        return entries.Length == 0
            ? OpenVisionLanguageService.T("Equipment.OutlineTeachNone")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutlineTeachSummary"), entries.Length, string.Join(", ", entries));
    }
    public string SettingsDraftError { get => _settingsDraftError; private set { if (SetProperty(ref _settingsDraftError, value)) _discardSettingsDraftCommand?.RaiseCanExecuteChanged(); } }
    public ICommand ApplySettingsDraftCommand => _applySettingsDraftCommand;
    public ICommand ApplyCalculatedFovCommand => _applyCalculatedFovCommand;
    public bool HasCalculatedFovRepair => CalculateFovRepair() is not null;

    private (double Width, double Height)? CalculateFovRepair()
    {
        if (_component.Kind != LayoutComponentKind.Camera || LinkedDevice is not { Camera: { ScanLength: null, Geometry: { LensF: > 0 } geometry } } device)
            return null;
        var focalLength = geometry.LensF!.Value;
        var workingDistance = geometry.Wd ?? device.MountPosition.Y;
        if (!double.IsFinite(focalLength) || !double.IsFinite(workingDistance) || workingDistance is < 1 or > 10000) return null;
        var result = CameraGeometryDefinition.ComputeFieldOfView(focalLength, workingDistance);
        if (result.Width > 2000 || result.Height > 2000) return null;
        return result.Width == Math.Round(geometry.FieldOfViewWidth, MidpointRounding.AwayFromZero)
            && result.Height == Math.Round(geometry.FieldOfViewHeight, MidpointRounding.AwayFromZero) ? null : result;
    }

    private bool CanApplyCalculatedFov() => !_disposed && _canEditDefinition() && !HasPendingInspectorDraft
        && _applySettingsDraft is not null && HasCalculatedFovRepair;

    private void ApplyCalculatedFov()
    {
        if (!CanApplyCalculatedFov() || CalculateFovRepair() is not { } fov || LinkedDevice?.Camera is not { Geometry: { } current } camera) return;
        if (_applySettingsDraft?.Invoke(() => camera.Geometry = current with { FieldOfViewWidth = fov.Width, FieldOfViewHeight = fov.Height }) == true && !_disposed)
            DiscardSettingsDraft();
    }
    public ICommand DiscardSettingsDraftCommand => _discardSettingsDraftCommand;

    /// <summary>
    /// 시안 v24 E10 · E14: 속성 열 맨 위 적용 줄의 [변경 취소]. 배치 · 축 구동 · 설정 초안을 한꺼번에 버린다.
    /// [변경 적용]은 이미 셋을 한 번에 적용하는 <see cref="ApplyEquipmentPlacementDraftCommand"/>(TryApplyInspectorDraft)를 쓴다.
    /// </summary>
    public ICommand DiscardInspectorDraftCommand => _discardInspectorDraftCommand;

    /// <summary>적용 줄 "적용 전 변경 n개": 기준값과 다른 배치 칸 수 + 축 구동 초안(1) + 기준값과 다른 설정 칸 수.</summary>
    public int PendingInspectorChangeCount
    {
        get
        {
            int count = 0;
            if (DraftUnitId != _baselineUnitId) count++;
            if (!string.Equals(DraftName, _baselineName, StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftXText, FormatCoordinate(_baselineX), StringComparison.Ordinal)
                || (_draftConveyorStartText is { } start && start != FormatCoordinate(_baselineX - _baselineFootprintWidth / 2))) count++;
            if (!string.Equals(DraftDepthText, FormatCoordinate(_baselineDepth), StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftBaseElevationText, FormatCoordinate(_baselineBaseElevation), StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftRotationText, FormatCoordinate(_baselineRotationDegrees), StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftFootprintWidthText, FormatCoordinate(_baselineFootprintWidth), StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftFootprintDepthText, FormatCoordinate(_baselineFootprintDepth), StringComparison.Ordinal)) count++;
            if (!string.Equals(DraftVerticalHeightText, FormatDraftVerticalHeight(_baselineVerticalHeight), StringComparison.Ordinal)) count++;
            if (HasPendingAxisDriveDraft) count++;
            // 켜고 끄는 칸은 바로 적용되므로(HasPendingSettingsDraft와 같은 기준) 세지 않는다.
            return count + SettingsFields.Count(field => !field.IsToggle && field.Value != field.Baseline);
        }
    }

    /// <summary>적용 줄 왼쪽 글. 변경이 없으면 "적용 전 변경 없음"(단추만 꺼짐), 있으면 "적용 전 변경 n개".</summary>
    public string InspectorDraftStateText => PendingInspectorChangeCount is var count and > 0
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26A.DraftCount"), count)
        : OpenVisionLanguageService.T("V26A.DraftNone");

    private void NotifyInspectorDraftChanged()
    {
        OnPropertyChanged(nameof(HasPendingInspectorDraft));
        if (_discardInspectorDraftCommand is null) return;
        _discardInspectorDraftCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(PendingInspectorChangeCount));
        OnPropertyChanged(nameof(InspectorDraftStateText));
        OnPropertyChanged(nameof(CameraSummaryFovText));
        OnPropertyChanged(nameof(CameraSummaryResolutionText));
        OnPropertyChanged(nameof(CameraSummaryMmPerPixelText));
        OnPropertyChanged(nameof(CameraSummaryNinePixelAreaText));
        OnPropertyChanged(nameof(IsCameraSummaryDraft));
        RefreshFieldProblems();
        RefreshConnectionHint();
    }

    /// <summary>
    /// 시안 v24 E13 · E18: 카메라 설정 문제를 초안 값 기준으로 다시 평가해 원인 칸(<see cref="CameraSetupProblem.FieldId"/>)에 붙인다.
    /// 고치기 단추는 MainViewModel.ApplyCameraProblemFixCommand가 같은 칸 ID로 초안 값을 넣는다(적용은 [변경 적용]).
    /// </summary>
    private void RefreshFieldProblems()
    {
        if (_component.Kind != LayoutComponentKind.Camera || LinkedDevice is not { Camera: not null } device) return;
        var draft = SettingsFields.GroupBy(field => field.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        var problems = CameraSetupProblems.Evaluate(_project, device, draft);
        foreach (var field in SettingsFields)
            field.Problem = problems.FirstOrDefault(problem => string.Equals(problem.FieldId, field.Id, StringComparison.Ordinal));
    }

    // 시안 v24 E10: 카메라 속성 머리 아래 요약 칸(시야 · 해상도 · mm/px · 9픽셀 환산 면적). 초안 값으로 계산해 고치는 동안 바로 바뀐다.
    private double? SummaryNumber(string id) => SettingsFields.FirstOrDefault(field => field.Id == id) is { } field
        && double.TryParse(field.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && value > 0 ? value : null;

    private double? MillimetersPerPixel => SummaryNumber("fovW") is { } fovW && SummaryNumber("resW") is { } resW
        ? Math.Max(fovW / resW, SummaryNumber("fovH") is { } fovH && SummaryNumber("resH") is { } resH ? fovH / resH : 0) : null;

    public bool HasCameraSummary => _component.Kind == LayoutComponentKind.Camera && SummaryNumber("fovW") is not null;

    public bool IsCameraSummaryDraft => SettingsFields.Any(field => field.Id is "fovW" or "fovH" or "resW" or "resH" && field.IsDraft);

    public string CameraSummaryFovText => $"{FormatSummary(SummaryNumber("fovW"))}×{FormatSummary(SummaryNumber("fovH"))}";

    public string CameraSummaryResolutionText => $"{FormatSummary(SummaryNumber("resW"))}×{FormatSummary(SummaryNumber("resH"))}";

    public string CameraSummaryMmPerPixelText => MillimetersPerPixel is { } scale ? scale.ToString("0.###", CultureInfo.CurrentCulture) : "—";

    public string CameraSummaryNinePixelAreaText => MillimetersPerPixel is { } scale ? (9 * scale * scale).ToString("0.##", CultureInfo.CurrentCulture) : "—";

    private static string FormatSummary(double? value) => value is { } number ? number.ToString("0.##", CultureInfo.CurrentCulture) : "—";

    /// <summary>
    /// 시안 v24 E18 고치기 단추 · 칸 검색에서 쓰는 진입점: 칸 키로 초안 값을 넣는다. 적용은 사용자가 [변경 적용]으로 한다.
    /// 배치 칸 키는 name · unit · x · y · z · rotation · width · depth · height · installationHeight, 나머지는 설정 칸 Id(예: fov · resolutionX · defectArea).
    /// 알 수 없는 키이거나 켜고 끄는 칸이면 false.
    /// </summary>
    public bool SetDraftField(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        value ??= string.Empty;
        switch (key)
        {
            case "name": DraftName = value; return true;
            case "unit": DraftUnitId = value; return true;
            case "x": DraftEquipmentXText = value; return true;
            case "y": DraftDepthText = value; return true;
            case "z": DraftBaseElevationText = value; return true;
            case "rotation": DraftRotationText = value; return true;
            case "width": DraftFootprintWidthText = value; return true;
            case "depth": DraftFootprintDepthText = value; return true;
            case "height": DraftVerticalHeightText = value; return true;
            case "installationHeight": DraftInstallationHeightText = value; return true;
        }
        if (SettingsFields.FirstOrDefault(field => string.Equals(field.Id, key, StringComparison.Ordinal)) is not { IsToggle: false } target) return false;
        target.Value = value;
        return true;
    }
    public ICommand ApplyEquipmentPlacementDraftCommand => _applyEquipmentPlacementDraftCommand;
    public string SettingsHint => _component.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor or LayoutComponentKind.FeedPosition or LayoutComponentKind.Workpiece or LayoutComponentKind.MachineFrame or LayoutComponentKind.Robot
        ? string.Empty
        : OpenVisionLanguageService.T("R24.SettingsHint." + _component.Kind
            + (_component.Kind == LayoutComponentKind.DigitalIo && IoChannelAddressing.DirectionOf(_project, _component, LinkedDevice) == IoDirection.Input ? "Input" : string.Empty));
    public bool HasSettingsHint => SettingsHint.Length > 0;
    // 장착 칸 초안을 따른다: "고정"을 고른 즉시 X 칸을 입력할 수 있게 한다(역할 2회차: 적용 전까지 "축 따름" 읽기 전용으로 남았다). 초안이 없으면 저장된 장착이다.
    public bool IsCameraAxisMounted => ShowCameraProperties && (_settingsRows.Count > 0 && SettingsFields.FirstOrDefault(field => field.Id == "mount") is { } mountField ? mountField.Value
        : LinkedDevice?.Camera?.Geometry is { } mountGeometry ? mountGeometry.AxisId : LinkedDevice?.Camera?.NumericalInput?.AxisId) is { Length: > 0 };
    public bool ShowEquipmentPlacementX => !IsCameraAxisMounted;
    public string SettingsDetails => _component.Kind switch
    {
        LayoutComponentKind.Conveyor => OpenVisionLanguageService.T("R24.RunOutput") + "    " + ChannelName(Conveyor?.RunCommandChannelId),
        LayoutComponentKind.DigitalSensor => OpenVisionLanguageService.T("R24.SensorOutput") + "    " + ChannelName(Sensor?.OutputChannelId),
        LayoutComponentKind.PneumaticCylinder => OpenVisionLanguageService.T("R24.ExtendCommand") + "    " + ChannelName(Cylinder?.ExtendCommandChannelId) + "\n" + OpenVisionLanguageService.T("R24.EndSensors") + "    " + ChannelName(Cylinder?.ExtendedSensorChannelId) + ", " + ChannelName(Cylinder?.RetractedSensorChannelId),
        LayoutComponentKind.DigitalIo => OpenVisionLanguageService.T("R24.Output") + "    " + DigitalIoRowNames().Output + "\n" + OpenVisionLanguageService.T("R24.Input") + "    " + DigitalIoRowNames().Input,
        LayoutComponentKind.Camera => CameraGeometryDetails,
        _ => string.Empty
    };
    public IReadOnlyList<EquipmentInspectorDetail> SettingsDetailRows
    {
        get
        {
            EquipmentInspectorDetail Row(string key, string value) => new(OpenVisionLanguageService.T(key), value);
            if (_component.Kind == LayoutComponentKind.Camera)
            {
                var camera = LinkedDevice?.Camera;
                var geometry = camera?.Geometry;
                var fov = camera?.NumericalInput?.FieldOfView ?? 120;
                var width = geometry?.ResolutionWidth ?? camera?.SingleImageSource?.Width ?? 128;
                var height = geometry?.ResolutionHeight ?? camera?.SingleImageSource?.Height ?? 128;
                var pixelX = (geometry?.FieldOfViewWidth ?? fov) / Math.Max(1, width);
                var pixelY = (geometry?.FieldOfViewHeight ?? fov) / Math.Max(1, height);
                // 속성 열 "이름 | 값" 한 줄에 맞춰 이름 · 값은 짧은 글을 쓰고, 풀이(픽셀 한 칸이 몇 mm인지 · Float32 · NaN)는 도움말(Tip)로 보인다(시각 QA E-05, 2026-12-05).
                return [new EquipmentInspectorDetail(OpenVisionLanguageService.T("R24.ResolutionShort"), $"{pixelX:0.00} × {pixelY:0.00} mm/px", Math.Abs(pixelX - pixelY) > .001 ? " " + OpenVisionLanguageService.T("R24.NonSquareResolution") : string.Empty, OpenVisionLanguageService.T("R24.Resolution")),
                    new EquipmentInspectorDetail(OpenVisionLanguageService.T("R24.ImageFormat"), OpenVisionLanguageService.T(IsHeightMapCamera ? "R24.HeightFormatShort" : "R24.MonoFormat"), Tip: IsHeightMapCamera ? OpenVisionLanguageService.T("S1D.Float32Tip") : null),
                    new EquipmentInspectorDetail(OpenVisionLanguageService.T("R24.CameraDirectionCaption"), OpenVisionLanguageService.T("R24.CameraDirectionShort"), Tip: OpenVisionLanguageService.T("R24.CameraDirection"))];
            }
            return _component.Kind switch
            {
                LayoutComponentKind.Conveyor => [Row("R24.RunOutput", ChannelName(Conveyor?.RunCommandChannelId))],
                LayoutComponentKind.DigitalSensor => [Row("R24.SensorOutput", ChannelName(Sensor?.OutputChannelId))],
                LayoutComponentKind.PneumaticCylinder => [Row("R24.ExtendCommand", ChannelName(Cylinder?.ExtendCommandChannelId)), Row("R24.EndSensors", ChannelName(Cylinder?.ExtendedSensorChannelId) + ", " + ChannelName(Cylinder?.RetractedSensorChannelId))],
                LayoutComponentKind.DigitalIo => [Row("R24.Output", DigitalIoRowNames().Output), Row("R24.Input", DigitalIoRowNames().Input)],
                _ => []
            };
        }
    }

    public string CameraGeometryDetails
    {
        get
        {
            var camera = LinkedDevice?.Camera;
            var geometry = camera?.Geometry;
            var fov = camera?.NumericalInput?.FieldOfView ?? 120;
            var width = geometry?.ResolutionWidth ?? camera?.SingleImageSource?.Width ?? 128;
            var height = geometry?.ResolutionHeight ?? camera?.SingleImageSource?.Height ?? 128;
            return OpenVisionLanguageService.T("R24.Resolution") + $"    {(geometry?.FieldOfViewWidth ?? fov) / Math.Max(1, width):0.00} × {(geometry?.FieldOfViewHeight ?? fov) / Math.Max(1, height):0.00} mm/px\n" +
                OpenVisionLanguageService.T("R24.ImageFormat") + "    " + OpenVisionLanguageService.T(camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "R24.HeightFormat" : "R24.MonoFormat") + "\n" + OpenVisionLanguageService.T("R24.CameraDirection");
        }
    }

    // 두 적용 경로 모두 위치표와 연결 스텝을 같은 편집으로 기록한다. 중첩 호출은 바깥 기록을 보존한다.
    private bool CommitInspectorEdit(bool settingsPending, Action update)
    {
        if (_applySettingsDraft is null) return false;
        if (!settingsPending) return _applySettingsDraft(update);

        using var edit = EditHistory?.BeginEdit(RelationEditName(), _project);
        return _applySettingsDraft(update);
    }

    public bool TryApplySettingsDraft()
    {
        if (_disposed || !_canEditDefinition()) return false;
        if (_teaching?.IsBatchReview == true) return _teaching.TryApplyBatch();
        if (!HasPendingSettingsDraft) { SettingsDraftError = string.Empty; return true; }
        if (!TryValidateSettingsDraft(out var update)) return false;
        var applied = CommitInspectorEdit(true, () =>
        {
            update!();
            DiscardSettingsDraft();
            DiscardAxisDriveDraft();
            DiscardPlacementDraft();
        });
        if (!applied)
        {
            SettingsDraftError = OpenVisionLanguageService.T("Equipment.PlacementDraftUnavailable");
            return false;
        }
        OnPropertyChanged(nameof(SettingsDetails));
        OnPropertyChanged(nameof(SettingsDetailRows));
        OnPropertyChanged(nameof(CameraSideDiagram));
        OnPropertyChanged(nameof(CameraCaptureSummary));
        OnPropertyChanged(nameof(CameraSourceSummary));
        OnPropertyChanged(nameof(CameraQualitySummary));
        FlushPairNotice();
        return true;
    }

    private string CaptureSettingsBaseline() => JsonSerializer.Serialize(new { Component = _component, Device = LinkedDevice, Axis = _axis, Table = RotaryTable() });

    // S1: 회전 스테이지에 묶인 IndexTable 정의(분할 수 · 반지름). 회전 스테이지가 아니거나 테이블 장치가 없으면 null.
    private IndexTableDefinition? RotaryTable() => _component.Kind != LayoutComponentKind.RotaryStage ? null
        : _project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == _component.Id)?.IndexTable;

    private MachineUnitDefinition? OwnUnit() => _component.UnitId is null ? null : _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == _component.UnitId);

    /// <summary>S1: 회전 테이블 속성의 [NG 배출 칸 다시 고르기]. 처리기는 MainViewModel이 선택된 편집기에 붙인다(편집기 생성 경로를 건드리지 않으려고 생성자 인자 대신 속성으로 받는다).</summary>
    internal void AttachTableNgRepick(Func<string, string?> disabledReason, Func<string, bool> repick)
    {
        _tableNgRepickDisabledReason = disabledReason;
        _tableNgRepick = repick;
        RefreshTableNgRepick();
    }

    /// <summary>실행 잠금처럼 사유 델리게이트의 결과가 바뀌는 때 툴팁과 단추 사용 가능 여부를 다시 읽게 한다.</summary>
    internal void RefreshTableNgRepick()
    {
        OnPropertyChanged(nameof(TableNgRepickToolTip));
        TableNgRepickCommand.RaiseCanExecuteChanged();
    }

    public bool ShowTableNgRepick => _component.UnitId is not null && RotaryTable() is not null;
    public string TableNgRepickLabel => OpenVisionLanguageService.T("S1K.Ng.Repick");
    // 막혀 있으면 이유, 켜져 있으면 null(툴팁 없음).
    public string? TableNgRepickToolTip => _component.UnitId is { } unitId ? _tableNgRepickDisabledReason?.Invoke(unitId) : null;
    public RelayCommand TableNgRepickCommand => _tableNgRepickCommand ??= new RelayCommand(
        _ => { if (_component.UnitId is { } unitId) _tableNgRepick?.Invoke(unitId); },
        _ => !_disposed && _tableNgRepick is not null && _component.UnitId is not null && TableNgRepickToolTip is null,
        useCommandManagerRequery: false);
    private RelayCommand? _tableNgRepickCommand;

    // spec5:283 · 1217: 0 이하를 막는 칸(속도 · 길이 · 스트로크 · 창 · FOV · 해상도 · max).
    private static readonly HashSet<string> PositiveFieldIds = new(["speed", "length", "stroke", "zoneW", "zoneD", "fovW", "fovH", "resW", "resH", "max", "moveSpeed", "scanLength"], StringComparer.Ordinal);

    private bool TryValidateSettingsDraft(out Action? update, double? finalBodyY = null)
    {
        update = null;
        if (CaptureSettingsBaseline() != _settingsBaseline)
        {
            SettingsDraftError = OpenVisionLanguageService.T("Equipment.AxisDriveDraftStale");
            return false;
        }
        var fields = SettingsFields.ToDictionary(field => field.Id, field => field.Value);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var field in SettingsFields) field.SetError(string.Empty);
        foreach (var ioField in _ioFields.Where(field => field.Id is "ioBoard" or "ioChannel"))
        {
            // spec5:288 숫자가 아닌 값은 지워 자동 배정으로 돌리고, spec5:1770 숫자인데 정수가 아니거나 범위 밖이면 칸 오류로 반영하지 않는다.
            var ioText = ioField.Value.Trim();
            if (ioText.Length == 0) continue;
            if (!NumericExpression.TryEvaluate(ioText, out _)) { ioField.Value = string.Empty; fields[ioField.Id] = string.Empty; continue; }
            ioField.SetError(NumberError(ioText, ioField.Minimum, ioField.Maximum, ioField.CaptionText, out _, integer: true));
        }
        foreach (var field in SettingsFields.Where(field => field.IsNumeric))
        {
            if (ValidateNumericField(field, live: false) is { } number) values[field.Id] = number;
        }
        NotifyInspectorErrors();
        if (HasSettingsValidationErrors)
        {
            SettingsDraftError = SettingsFields.First(field => field.HasError).ErrorText;
            return false;
        }
        double V(string id) => values[id];
        switch (_component.Kind)
        {
            case LayoutComponentKind.LinearStage:
            case LayoutComponentKind.RotaryStage:
                if (_axis is null) return InvalidSettings();
                IReadOnlyDictionary<string, double> teaching;
                if (_teaching is not null)
                {
                    // 위치 티칭 표가 "teach" 칸 값을 행으로 들고 있으므로 표 기준으로 검사한다(이름 1~60자 · 중복 불가 · 숫자 · 소프트 리밋 안).
                    if (!_teaching.Validate(V("min"), V("max"), out teaching, out var teachingError))
                    {
                        SettingsDraftError = teachingError;
                        SettingsFields.First(field => field.Id == "teach").SetError(teachingError);
                        NotifyInspectorErrors();
                        return false;
                    }
                }
                else teaching = _axis.TeachingPositions ?? new Dictionary<string, double>(StringComparer.Ordinal);
                if (V("min") >= V("max")) return InvalidSettings("max", "R24.LimitOrderError");
                if (V("home") < V("min") || V("home") > V("max")) return InvalidSettings("home", "R24.HomeRangeError");
                // 표가 없으면(공개판) 저장된 위치는 고칠 수 없으므로, 새 범위가 그 위치를 벗어나면 범위 쪽을 막는다.
                if (_teaching is null && teaching.FirstOrDefault(pair => pair.Value < V("min") || pair.Value > V("max")) is { Key: not null } outside)
                {
                    SettingsDraftError = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.TeachOutsideRange"), outside.Key, FormatCoordinate(outside.Value));
                    SettingsFields.First(field => field.Id == "max").SetError(SettingsDraftError);
                    NotifyInspectorErrors();
                    return false;
                }
                var links = _teaching?.PendingLinks ?? [];
                var stepTarget = _teaching?.PendingStepTarget;
                if (stepTarget is not null && (!stepTarget.IsCurrent(_project, _axis) || !teaching.ContainsKey(stepTarget.PositionName)))
                {
                    SettingsDraftError = OpenVisionLanguageService.T("Teaching.ReviewChanged");
                    return false;
                }
                Action? applyCaptureOffset = null;
                if (_teaching?.PendingCaptureOffset is { } offset &&
                    (stepTarget is null || HasPendingPlacementDraft || HasPendingAxisDriveDraft ||
                     SettingsFields.Any(field => field.Id != "teach" && !field.IsToggle && field.Value != field.Baseline) ||
                     (applyCaptureOffset = offset.Prepare(_project, _axis, stepTarget, teaching[stepTarget.PositionName])) is null))
                {
                    SettingsDraftError = OpenVisionLanguageService.T("Teaching.ReviewChanged");
                    return false;
                }
                var table = RotaryTable();
                update = () =>
                {
                    _axis.SoftLimitMin = V("min"); _axis.SoftLimitMax = V("max"); _axis.HomePosition = V("home"); _axis.MaxVelocity = V("speed");
                    if (_teaching is not null) _axis.TeachingPositions = new Dictionary<string, double>(teaching, StringComparer.Ordinal);
                    foreach (var (target, newName) in links) target.Step.TeachingPositionName = newName;
                    if (stepTarget is not null) stepTarget.Step.Parameter = teaching[stepTarget.PositionName].ToString("R", CultureInfo.InvariantCulture);
                    applyCaptureOffset?.Invoke();
                    if (table is null) return;
                    // S1: 분할 수 · 반지름은 같은 적용(편집 1건)으로 바꾸고, 원판 크기는 만들 때와 같은 2 × (반지름 + 40 mm)로 맞춘다.
                    table.StationCount = (int)V("stations");
                    table.Radius = V("radius");
                    _item.CurrentWidth = _item.CurrentHeight = 2 * table.DiscRadius;
                };
                break;
            case LayoutComponentKind.Conveyor:
                if (Conveyor is null) return InvalidSettings();
                update = () =>
                {
                    var start = _item.CurrentX - _item.CurrentWidth / 2;
                    _item.CurrentWidth = V("length");
                    _item.CurrentHeight = V("width");
                    _item.SetCurrentX(start + V("length") / 2, snapToGrid: false);
                    Conveyor.SpeedUnitsPerSecond = V("speed");
                };
                break;
            case LayoutComponentKind.DigitalSensor:
                if (Sensor is null || fields["target"] != "all" && !TargetComponentOptions.Any(option => option.Id == fields["target"])) return InvalidSettings();
                update = () => { _item.CurrentWidth = V("zoneW"); _item.CurrentHeight = V("zoneD"); Sensor.DetectionCenterY = V("zoneZ"); Sensor.OnDelayMilliseconds = (int)V("onDelay"); Sensor.OffDelayMilliseconds = (int)V("offDelay"); Sensor.UseMillisecondDelays = true; Sensor.DetectAllProducts = fields["target"] == "all"; if (fields["target"] != "all") Sensor.TargetComponentId = fields["target"]; };
                break;
            case LayoutComponentKind.PneumaticCylinder:
                if (Cylinder is null) return InvalidSettings();
                var duration = Math.Max(1, (int)Math.Round(V("stroke") / V("speed") * 1000 / Math.Max(1, _project.Simulation.FixedStepMilliseconds))) * Math.Max(1, _project.Simulation.FixedStepMilliseconds);
                if (duration > 600000) return InvalidSettings();
                update = () =>
                {
                    Cylinder.Stroke = V("stroke"); Cylinder.ExtendDurationMilliseconds = duration; Cylinder.RetractDurationMilliseconds = duration;
                    if (LinkedDevice is { } cylinderDevice && fields.TryGetValue("pushExit", out var linkedExit))
                    {
                        if (string.IsNullOrEmpty(linkedExit)) cylinderDevice.Properties.Remove("materialPushExitId");
                        else cylinderDevice.Properties["materialPushExitId"] = linkedExit;
                    }
                };
                break;
            case LayoutComponentKind.Camera:
                if (LinkedDevice is not { Camera: { } camera } cameraDevice) return InvalidSettings();
                var axisId = fields["mount"];
                if (axisId.Length > 0 && !_project.Axes.Any(axis => axis.Id == axisId)) return InvalidSettings();
                var previousGeometry = camera.Geometry;
                var fovWidth = V("fovW");
                var fovHeight = V("fovH");
                var manualFovEdit = previousGeometry is not null
                    && (fovWidth != previousGeometry.FieldOfViewWidth || fovHeight != previousGeometry.FieldOfViewHeight);
                var lookField = SettingsFields.Single(field => field.Id == "lookZ");
                double lookY = SettingsFields.Single(field => field.Id == "lookStraight").IsChecked ? finalBodyY ?? _item.CurrentY
                    : finalBodyY is { } bodyY && lookField.Value == lookField.Baseline
                        ? Math.Clamp(V("lookZ") + bodyY - _item.CurrentY, -1000, 1000) : V("lookZ");
                var geometry = new CameraGeometryDefinition(fovWidth, fovHeight, (int)V("resW"), (int)V("resH"), axisId.Length == 0 ? null : axisId, values.GetValueOrDefault("offX"), lookY)
                {
                    View = previousGeometry?.View,
                    LensF = manualFovEdit ? 0 : previousGeometry?.LensF,
                    Wd = previousGeometry?.Wd,
                };
                bool beltScan = fields["trigMode"] == HardwareLineScanProfile.SourceValue;
                var hardwareTrigger = beltScan || fields["trigMode"] == "HW";
                string? trigIn = fields["trigIn"].Length == 0 ? null : fields["trigIn"], lightId = fields["light"].Length == 0 ? null : fields["light"];
                if (beltScan)
                {
                    if (DraftUnitId != _component.UnitId) return InvalidSettings("scanBelt", "Camera.BeltScan.BeltRequired");
                    var problem = HardwareLineScanProfile.Validate(_project, _layoutDefinition.Components, _component, cameraDevice,
                        fields["scanBelt"], trigIn, lightId, V("scanLength"), axisId.Length == 0, allowReplacingGeneratedWrites: true);
                    if (problem != HardwareLineScanProblem.None)
                        return problem switch
                        {
                            HardwareLineScanProblem.EntrySensor => InvalidSettings("trigIn", "Camera.BeltScan.EntrySensorError"),
                            HardwareLineScanProblem.StrobeOutput or HardwareLineScanProblem.StrobeConflict => InvalidSettings("light", "Camera.BeltScan." + problem),
                            HardwareLineScanProblem.BeltRequired or HardwareLineScanProblem.MaterialBelt
                                => InvalidSettings("scanBelt", "Camera.BeltScan." + problem),
                            HardwareLineScanProblem.ScanLength => InvalidSettings("scanLength", "Camera.BeltScan.ScanLength"),
                            _ => InvalidSettings("trigMode", "Camera.BeltScan." + problem)
                        };
                    var belt = _layoutDefinition.Components.First(part => part.Id == fields["scanBelt"]);
                    var entry = HardwareLineScanProfile.EntrySensors(_project, _layoutDefinition.Components, _component.UnitId, trigIn).Single();
                    double length = V("scanLength");
                    double halfProduct = UnitCarrierAnchorRuntimeConfiguration.PieceLength / 2;
                    double opticalHalf = halfProduct + CaptureFitCalculator.Margin(fovWidth, geometry.ResolutionWidth);
                    double lineX = TryParseCoordinate(DraftXText, out var draftX) ? draftX : _item.CurrentX;
                    double requiredStart = lineX - opticalHalf;
                    double requiredEnd = lineX + opticalHalf;
                    double sensorHalf = entry.Size.Width / 2 + halfProduct;
                    double earliest = Math.Max(entry.Transform.X - sensorHalf, requiredEnd - length);
                    double latest = Math.Min(entry.Transform.X + sensorHalf,
                        Math.Min(requiredStart, belt.Transform.X + belt.Size.Width / 2 - halfProduct - length));
                    if (earliest > latest)
                    {
                        SettingsDraftError = string.Format(CultureInfo.CurrentCulture,
                            OpenVisionLanguageService.T("Camera.BeltScan.OpticalCoverage"), requiredStart, requiredEnd);
                        SettingsFields.Single(field => field.Id == "scanLength").SetError(SettingsDraftError);
                        NotifyInspectorErrors();
                        return false;
                    }
                }
                else if (trigIn is not null && !CameraSignalChannels(ChannelKind.DigitalInput, DraftUnitId).Any(channel => channel.Id == trigIn)
                    || lightId is not null && !CameraSignalChannels(ChannelKind.DigitalOutput, DraftUnitId).Any(channel => channel.Id == lightId)) return InvalidSettings();
                var lightAlways = !beltScan && lightId is not null && fields["lightMode"] == "always";
                (double X, double Y)? slotSpot = null;
                if (fields.TryGetValue("slot", out var slotText) && slotText != _cameraSlotBaseline)
                {
                    if (!int.TryParse(slotText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pickedSlot) || IndexTableCameraSlots.Describe(_project, _component) is not { } pickedInfo
                        || !pickedInfo.Slots.Any(slot => slot.Index == pickedSlot && slot.IsSelectable)) return InvalidSettings();
                    slotSpot = pickedInfo.SpotOf(pickedSlot);
                    geometry = geometry with { CenterY = slotSpot.Value.Y };
                }
                // 축 장착을 "고정"으로 바꾸는 적용에서 사용자가 X를 같이 입력했으면 그 X를 둔다(아래 축 위치 계산으로 덮지 않는다).
                var typedFixedX = finalBodyY is not null && IsXDraft;
                update = () =>
                {
                    var previousMount = camera.Geometry is { } previousGeometry ? previousGeometry.AxisId : camera.NumericalInput?.AxisId;
                    if (previousMount is not null && axisId.Length == 0 && !typedFixedX)
                    {
                        var mount = _project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(component => component.Kind == LayoutComponentKind.LinearStage && component.BehaviorBindingId == previousMount);
                        var axis = _project.Axes.FirstOrDefault(axis => axis.Id == previousMount);
                        if (mount is not null && axis is not null) _item.SetCurrentX(mount.Transform.X + axis.HomePosition + (camera.Geometry?.OffsetX ?? 0), snapToGrid: false);
                    }
                    camera.Geometry = geometry;
                    if (axisId.Length > 0 && axisId != previousMount) MountOnAxis(camera, axisId);
                    // 축 위에 얹힌 센서의 장착 축을 고르고 적용하면 얹힌 대상과 수치 입력의 축도 그 축으로 맞춘다(장면에서 고르기와 같은 세 값).
                    // 맞추지 않으면 앞 축에 얹힌 채로 남아 "장착 축 불일치" 검사 오류가 났다(역할 검증 2회차 SPI). 이미 어긋난 파일도 축을 다시 골라 적용하면 풀린다.
                    if (axisId.Length > 0 && _component.MountedOnComponentId is { } mountedOn
                        && _project.Layouts.FirstOrDefault(layout => layout.Components.Contains(_component))?.Components is { } mountParts)
                    {
                        if (mountParts.FirstOrDefault(part => part.Id == mountedOn)?.BehaviorBindingId != axisId
                            && mountParts.FirstOrDefault(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage && part.BehaviorBindingId == axisId) is { } newStage)
                            _component.MountedOnComponentId = newStage.Id;
                        if (camera.NumericalInput is { AxisId: { Length: > 0 } inputAxis } mountedInput && inputAxis != axisId)
                            camera.NumericalInput = mountedInput with { AxisId = axisId };
                    }
                    if (OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable || !HardwareLineScanProfile.IsEnabled(cameraDevice))
                    {
                        var connectionChanged = camera.TriggerInputChannelId != trigIn || camera.LightChannelId != lightId || camera.IsHardwareTrigger != hardwareTrigger;
                        camera.TriggerInputChannelId = trigIn; camera.LightChannelId = lightId; camera.LightAlwaysOn = lightAlways;
                        camera.Trigger = hardwareTrigger ? "HW" : trigIn is null ? null : "SW"; // 기본(SW, 입력 없음)은 저장하지 않는다. SW인데 입력이 남아 있으면 옛 파일 규칙(입력 있음=HW)과 구분하려고 "SW"를 쓴다.
                        if (beltScan)
                        {
                            cameraDevice.Properties[HardwareLineScanProfile.SourceProperty] = HardwareLineScanProfile.SourceValue;
                            cameraDevice.Properties[HardwareLineScanProfile.ConveyorProperty] = fields["scanBelt"];
                            camera.ScanLength = V("scanLength");
                        }
                        else if (HardwareLineScanProfile.IsEnabled(cameraDevice))
                        {
                            cameraDevice.Properties.Remove(HardwareLineScanProfile.SourceProperty);
                            cameraDevice.Properties.Remove(HardwareLineScanProfile.ConveyorProperty);
                        }
                        else if (connectionChanged)
                            MoveGateStepsBeforeCapture(cameraDevice.Id, hardwareTrigger ? trigIn : null, lightId);
                    }
                    if (slotSpot is { } spot) { _item.SetCurrentX(spot.X, snapToGrid: false); _item.SetCurrentY(spot.Y, snapToGrid: false); }
                    ApplyCameraJudgeAndSpots(camera, fields, values);
                };
                break;
            case LayoutComponentKind.FeedPosition:
                if (_component.MaterialSlots is null && (fields["conveyor"].Length == 0 || fields["conveyor"] != _component.MaterialConveyorId
                    && !ConveyorComponentOptions.Any(option => option.Id == fields["conveyor"])))
                    return InvalidSettings("conveyor", "MaterialFlow.CarrierRequired");
                update = () => { _component.MaterialConveyorId = string.IsNullOrEmpty(fields["conveyor"]) ? null : fields["conveyor"]; _item.CurrentWidth = V("zone"); };
                break;
            case LayoutComponentKind.ExitPosition:
                if (fields["route"] is not ("COMMON" or "OK" or "NG")) return InvalidSettings("route", "MaterialFlow.ExitRouteRequired");
                if (_project.MaterialFlow.Enabled && fields["conveyor"].Length == 0 && _component.MaterialConveyorId is not null
                    && _component.MaterialSlots is null && OwnUnit()?.FixedJigEnabled != true)
                    return InvalidSettings("conveyor", "MaterialFlow.CarrierRequired");
                if (fields["conveyor"].Length > 0 && fields["conveyor"] != _component.MaterialConveyorId
                    && !ConveyorComponentOptions.Any(option => option.Id == fields["conveyor"]))
                    return InvalidSettings("conveyor", "MaterialFlow.CarrierRequired");
                // S1 R5B4: 테이블 칸을 바꿨으면(NG 경로일 때만) X · Y를 칸 자리로 옮기고 유닛의 tblNg를 같이 맞춘다. 적용 = 편집 1건(자동 생성은 카메라 칸과 같은 적용 경로).
                int? ngPicked = null; (double X, double Y) ngSpot = default;
                if (fields["route"] == "NG" && fields.TryGetValue("tblSlot", out var ngText) && ngText != _ngSlotBaseline)
                {
                    if (!int.TryParse(ngText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ngSlot) || _component.UnitId is not { } ngUnitId
                        || TableNgSlots.Describe(_project, ngUnitId) is not { } ngInfo || !ngInfo.Slots.Any(slot => slot.Index == ngSlot && slot.IsFree)) return InvalidSettings();
                    ngPicked = ngSlot;
                    ngSpot = ngInfo.Geometry.SpotOf(ngSlot);
                }
                update = () =>
                {
                    _component.MaterialRoute = _component.MaterialRoute == "auto" && fields["route"] == "COMMON" ? "auto" : fields["route"];
                    _component.MaterialConveyorId = string.IsNullOrEmpty(fields["conveyor"]) ? null : fields["conveyor"];
                    _item.CurrentWidth = V("zone");
                    if (ngPicked is not { } picked) return;
                    _item.SetCurrentX(ngSpot.X, snapToGrid: false); _item.SetCurrentY(ngSpot.Y, snapToGrid: false);
                    if (OwnUnit() is { } ownUnit) ownUnit.TableNgSlot = picked;
                };
                break;
            case LayoutComponentKind.Robot:
                if (LinkedDevice?.Robot is not { } robot || fields["tool"] is not ("gripper" or "vacuum")) return InvalidSettings();
                _ngInput = null; // R5X8NG: 이전에 적용이 끝나지 않고 남은 입력 기록을 버린다.
                double? ngX = values.TryGetValue("ngX", out var ngXValue) ? ngXValue : null, ngY = values.TryGetValue("ngY", out var ngYValue) ? ngYValue : null;
                // R5ZB0: 놓는 자리 칸은 고른 값이 지금 표시 값과 다를 때만 저장한다(저장값 없음 = 생성기가 정함을 다른 칸 편집이 ""로 굳히지 않게).
                var placeTable = fields.TryGetValue("placeTable", out var chosenPlace) && chosenPlace != RobotPlaceTableValue(robot) ? chosenPlace : null;
                update = () =>
                {
                    robot.Speed = V("moveSpeed"); ApplyRobotTool(LinkedDevice, robot, fields["tool"]);
                    if (placeTable is not null) robot.PlaceTable = placeTable;
                    ApplyRobotTaughtXY(robot, values); ApplyRobotNgPoint(LinkedDevice, robot, ngX, ngY);
                    foreach (var point in robot.Points)
                        if (fields.TryGetValue(point.Id + "Material", out var material)) point.MaterialPositionId = string.IsNullOrEmpty(material) ? null : material;
                };
                break;
            default: update = () => { }; break;
        }
        if (_ioFields.Count > 0 && LinkedDevice is { } ioDevice)
        {
            int? IoNumber(string id) => _ioFields.First(field => field.Id == id) is var ioField && ioField.Value.Trim().Length > 0 && NumericExpression.TryEvaluate(ioField.Value, out var ioValue) ? (int)ioValue : null;
            var (board, channel, nc) = (IoNumber("ioBoard"), IoNumber("ioChannel"), fields["ioPolarity"] == "NC");
            var baseUpdate = update;
            // 같은 적용 = 실행 취소 한 건. NC일 때만 저장하고 NO는 null로 지운다(spec5:288).
            update = () => { baseUpdate?.Invoke(); ioDevice.BoardNumber = board; ioDevice.ChannelNumber = channel; ioDevice.Polarity = nc ? "NC" : null; };
        }
        SettingsDraftError = string.Empty;
        return true;
    }

    // R5ZB0: 회전 테이블이 정확히 1개(IndexTable 장치가 묶인 회전 스테이지)이고 컨베이어가 없는 유닛에서만 "놓는 자리"를 고른다. 없으면 null.
    private LayoutComponentDefinition? PlaceTableCandidate()
    {
        var parts = _project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == _component.UnitId).ToList();
        if (parts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) return null;
        var tables = parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage
            && _project.Devices.Any(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)).ToList();
        return tables.Count == 1 ? tables[0] : null;
    }

    private string RobotPlaceTableValue(RobotDefinition robot) => PlaceTableCandidate() is { } table && robot.PlaceTable == table.Id ? table.Id : string.Empty;

    // R5R1: 티칭 점 P1 "픽 위치" · P2 "플레이스 위치" X · Y 값만 바꾼다(점이 없으면 건너뜀). 같은 적용 = 실행 취소 한 건.
    /// <summary>
    /// 시안 v24 E18 · v26: 카메라 속성 열의 불량 기준(inspArea, mm²)과 축 장착 카메라의 촬영 위치 수(shots) · 촬영 간격(pitchX, mm)을 반영한다.
    /// 기준값을 그대로 두면 파일을 바꾸지 않는다(불량 기준 기본 2 mm²는 저장하지 않고, 간격이 비어 있으면 제품 길이를 고르게 나눔).
    /// </summary>
    private static void ApplyCameraJudgeAndSpots(VirtualCameraDefinition camera, IReadOnlyDictionary<string, string> fields, IReadOnlyDictionary<string, double> values)
    {
        if (values.TryGetValue("inspArea", out var area))
        {
            var stored = camera.ImageJudgment?.MaxDefectAreaSquareMillimeters;
            var effective = stored ?? ImageSetJudgmentPreparer.DefaultMaxDefectAreaSquareMillimeters;
            if (Math.Abs(area - effective) > 1e-9) (camera.ImageJudgment ??= new CameraImageJudgmentDefinition()).MaxDefectAreaSquareMillimeters = area;
        }
        if (!fields.TryGetValue("shots", out var shotsText)) return;
        if (int.TryParse(shotsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var shots) && shots is 1 or 2 or 4 or 6 or 9) camera.CaptureSpotCount = shots;
        camera.CaptureSpotPitchX = values.TryGetValue("pitchX", out var pitch) ? pitch : null;
        camera.CaptureSpotPitchY = values.TryGetValue("pitchY", out var pitchY) ? pitchY : null;
    }

    private static void ApplyRobotTaughtXY(RobotDefinition robot, IReadOnlyDictionary<string, double> values)
    {
        foreach (var point in robot.Points.Where(point => point.Id is "p1" or "p2"))
        {
            if (values.TryGetValue(point.Id + "X", out var x)) point.X = x;
            if (values.TryGetValue(point.Id + "Y", out var y)) point.Y = y;
        }
    }

    /// <summary>토스트 알림(글, 단추 글, 단추 동작). 작업 공간이 연결하며 없으면 알림을 내지 않는다.</summary>
    internal Action<string, string?, Action?>? ActionNotice { get; set; }
    /// <summary>다른 부품의 화면 항목 찾기. 없으면 정의 좌표만 바꾼다(화면 항목은 다음에 다시 읽을 때 맞춰진다).</summary>
    internal Func<string, LayoutItem?>? ItemLookup { get; set; }
    private string? _pendingPairNotice;

    private void FlushPairNotice()
    {
        var text = _pendingPairNotice;
        _pendingPairNotice = null;
        if (text is not null) ActionNotice?.Invoke(text, null, null);
        StartNgPointCheck();
    }

    // R5X8NG: 적용이 끝난 뒤(자동 만들기 규칙이 돈 뒤) P3 값이 입력과 다르면 알린다. 값은 바꾸지 않는다. 적용 직후 1회 + 0.3 s 뒤 1회, 같은 불일치는 한 번만 알린다.
    // 입력이 이어지면 마지막 입력만 본다(단일 타이머). 에디터가 닫히면(_disposed) 무시한다.
    private (RobotDefinition Robot, double? X, double? Y)? _ngInput, _ngDelayed;
    private string? _ngLastNotice;
    private System.Windows.Threading.DispatcherTimer? _ngTimer;

    private void StartNgPointCheck()
    {
        if (_ngInput is not { } input) return;
        (_ngInput, _ngDelayed, _ngLastNotice) = (null, input, null);
        CheckNgPointAfterInput(input.Robot, input.X, input.Y);
        _ngTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(0.3) };
        _ngTimer.Tick -= OnNgTimerTick;
        _ngTimer.Tick += OnNgTimerTick;
        _ngTimer.Stop();
        _ngTimer.Start();
    }

    private void OnNgTimerTick(object? sender, EventArgs e)
    {
        _ngTimer?.Stop();
        if (_ngDelayed is { } input) CheckNgPointAfterInput(input.Robot, input.X, input.Y);
        _ngDelayed = null;
    }

    private void CheckNgPointAfterInput(RobotDefinition robot, double? inputX, double? inputY)
    {
        if (_disposed || !ReferenceEquals(LinkedDevice?.Robot, robot) || robot.Points.FirstOrDefault(candidate => candidate.Id == "p3") is not { } point) return;
        // 근사 비교는 이 파일의 다른 칸(.0005 mm)과 같다. 달라진 축이 둘이면 X 먼저 하나만 알린다.
        var (axis, input, left) = inputX is { } ix && Math.Abs(point.X - ix) > .0005 ? ("X", ix, point.X)
            : inputY is { } iy && Math.Abs(point.Y - iy) > .0005 ? ("Y", iy, point.Y) : (null, 0d, 0d);
        if (axis is null) return;
        var key = string.Join("|", axis, input, left);
        if (key == _ngLastNotice) return;
        _ngLastNotice = key;
        var pair = OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.FindNgPairExit(_project.Layouts.SelectMany(layout => layout.Components), point.X, point.Y);
        var (robotName, pointName) = (_component.Name, point.Name.Length > 0 ? point.Name : "P3");
        // {5}: 짝 NG 배출 위치는 부품 ID 대신 장비 목록과 같은 "이름 · 태그"(그 부품이 든 배치 기준, 사용자 지시 2026-12-03).
        var text = pair is not null && Math.Abs((axis == "X" ? pair.Transform.X : pair.Transform.Y) - left) <= .0005
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5X8NG.Changed"), robotName, pointName, axis, FormatCoordinate(input), FormatCoordinate(left),
                ScreenLabel(pair.Name, DeviceDisplayTag.ForLayout(_project, _project.Layouts.FirstOrDefault(layout => layout.Components.Contains(pair))).GetValueOrDefault(pair.Id)))
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5X8NG.Rule"), robotName, pointName);
        ActionNotice?.Invoke(text, null, null);
    }

    // R5R1 · R485: P3 "NG 플레이스 위치"를 만들거나 옮긴다. 옮길 때는 짝 NG 배출 위치를 같은 양만큼 함께 옮긴다(같은 적용 = 실행 취소 한 건).
    // shortcut: 짝은 "NG 출구 중 X 차 ≤ 배출 영역/2 · Y 차 ≤ 100 mm"만 본다(NG 놓기 뒤 배출 스텝의 출구는 보지 않음), 가장 가까운 것 하나. 스텝까지 보려면 시퀀스를 따라가야 한다.
    private static bool InsideBoxWithMargin(LayoutComponentDefinition part, double px, double py, double margin)
    {
        var radians = part.Transform.RotationDegrees * Math.PI / 180d;
        double cos = Math.Abs(Math.Cos(radians)), sin = Math.Abs(Math.Sin(radians));
        return Math.Abs(px - part.Transform.X) <= cos * part.Size.Width / 2 + sin * part.Size.Height / 2 + margin
            && Math.Abs(py - part.Transform.Y) <= sin * part.Size.Width / 2 + cos * part.Size.Height / 2 + margin;
    }

    private void ApplyRobotNgPoint(DeviceDefinition? device, RobotDefinition robot, double? x, double? y)
    {
        _pendingPairNotice = null;
        var point = robot.Points.FirstOrDefault(candidate => candidate.Id == "p3");
        if (point is null)
        {
            if (x is null && y is null) return;
            var (baseX, baseY) = (_component.Transform.X, _component.Transform.Y);
            var place = robot.Points.FirstOrDefault(candidate => candidate.Id == "p2") ?? robot.Points.LastOrDefault();
            var (placeX, placeY) = place is null ? (baseX, baseY) : (place.X, place.Y);
            double dx = placeX - baseX, dy = placeY - baseY, length = Math.Sqrt(dx * dx + dy * dy);
            var (ux, uy) = length < 1e-9 ? (1d, 0d) : (dx / length, dy / length);
            // 시안 L27168 · L12742: P2에서 로봇 받침 반대쪽 160 mm, 같은 유닛 다른 장치 상자와 40 mm 안으로 겹치면 160 mm씩 더(k=2..12), 정수 반올림.
            // shortcut: 장치 상자는 위치 ± Size/2(회전 반영)로 근사한다(앱에 장치 바닥 크기 계산이 없음). 더 정확히 하려면 장치별 바닥 크기 계산을 만든다.
            var others = _project.Layouts.SelectMany(layout => layout.Components).Where(part => part.Id != _component.Id && part.UnitId == _component.UnitId).ToList();
            double defaultX = 0, defaultY = 0;
            for (var k = 1; k <= 12; k++)
            {
                (defaultX, defaultY) = (Math.Round(placeX + ux * 160 * k), Math.Round(placeY + uy * 160 * k));
                if (!others.Any(part => InsideBoxWithMargin(part, defaultX, defaultY, 40))) break;
            }
            LayoutComponentAuthoringFactory.AddRobotNgPoint(_project, device, _component.Id, _component.Name, robot, x ?? defaultX, y ?? defaultY, OpenVisionLanguageService.T("Robot.Point.NgPlace"));
            _ngInput = (robot, x, y); // R5X8NG: 입력한 축만 적용 뒤에 비교한다(기본값으로 채운 축은 입력이 아님).
            if (x is null || y is null)
                _pendingPairNotice = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5R1.DefaultFilled"), x is null ? "X" : "Y", FormatCoordinate(x is null ? defaultX : defaultY));
            return;
        }
        double newX = x ?? point.X, newY = y ?? point.Y, shiftX = newX - point.X, shiftY = newY - point.Y;
        if (shiftX != 0 || shiftY != 0)
        {
            var pair = OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.FindNgPairExit(_project.Layouts.SelectMany(layout => layout.Components), point.X, point.Y);
            if (pair is not null)
            {
                var pairItem = ItemLookup?.Invoke(pair.Id);
                if (pairItem is not null) { pairItem.SetCurrentX(pair.Transform.X + shiftX, snapToGrid: false); pairItem.SetCurrentY(pair.Transform.Y + shiftY, snapToGrid: false); }
                else { pair.Transform.X += shiftX; pair.Transform.Y += shiftY; }
                _pendingPairNotice = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R485.Notice"), pair.Name, FormatCoordinate(pair.Transform.X), FormatCoordinate(pair.Transform.Y));
            }
        }
        point.X = newX;
        point.Y = newY;
        // R5X8NG: 이번에 바뀐 축만 입력으로 기록한다(안 바꾼 칸의 오래된 값을 입력으로 보지 않게).
        if (shiftX != 0 || shiftY != 0) _ngInput = (robot, shiftX != 0 ? newX : null, shiftY != 0 ? newY : null);
    }

    // 집기 도구는 신호 · 스텝 이름만 바꾼다(id · 엔진 동작은 같다). 이름이 이전 도구의 기본 이름과 같을 때만 바꿔 사용자가 고친 이름은 건드리지 않는다.
    private void ApplyRobotTool(DeviceDefinition? device, RobotDefinition robot, string tool)
    {
        var (wasVacuum, isVacuum) = (robot.IsVacuum, tool == "vacuum");
        robot.Tool = tool;
        if (wasVacuum == isVacuum) return;
        var deviceName = device?.Name ?? _component.Name;
        string[] Roles(bool vacuum) => vacuum ? ["robot-vacuum-on", "robot-vacuum-confirm", "robot-vacuum-off"] : ["robot-grip", "robot-gripped", "robot-release"];
        string Signal(bool vacuum, bool confirm) => $"{deviceName} " + (vacuum ? confirm ? "Vacuum Detected" : "Vacuum On" : confirm ? "Gripper Detected" : "Gripper Close");
        foreach (var channel in _project.Channels)
        {
            if (channel.Id == robot.GripCommandChannelId && channel.Name == Signal(wasVacuum, false)) channel.Name = Signal(isVacuum, false);
            else if (channel.Id == robot.GrippedChannelId && channel.Name == Signal(wasVacuum, true)) channel.Name = Signal(isVacuum, true);
        }
        var (before, after) = (Roles(wasVacuum), Roles(isVacuum));
        // spec5 R5R1b: 손대지 않은 자동 생성 시퀀스(스텝 == 기준선)는 이름을 바꾼 뒤 기준선도 같은 이름으로 다시 써서 "손댄 시퀀스"로 바뀌지 않게 한다. 이미 손으로 고친 것은 기준선을 건드리지 않는다.
        var untouched = _project.Sequences.Where(sequence => sequence.UnitId is { } unitId && ReferenceEquals(_project.Sequences.First(item => item.UnitId == unitId), sequence) && LibraryDefaultSteps.Untouched(_project, unitId)).ToList(); // Untouched는 유닛의 첫 시퀀스만 비교한다
        foreach (var step in _project.Sequences.SelectMany(sequence => sequence.Steps))
        {
            var index = step.TargetId == robot.GripCommandChannelId ? step.Parameter == "true" ? 0 : step.Parameter == "false" ? 2 : -1 : step.TargetId == robot.GrippedChannelId ? 1 : -1;
            if (index >= 0 && step.Name == UnitSequenceGenerationWorkflow.StepName(before[index], _component.Name)) step.Name = UnitSequenceGenerationWorkflow.StepName(after[index], _component.Name);
        }
        foreach (var sequence in untouched)
        {
            var baseline = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == sequence.UnitId)?.SequenceGeneration?.Baseline;
            if (baseline is not { Count: > 0 }) continue;
            foreach (var step in sequence.Steps)
                if (baseline.FirstOrDefault(item => item.Id == step.Id) is { } saved) saved.Name = step.Name;
        }
    }

    private bool InvalidSettings(string? fieldId = null, string key = "R24.InvalidSettings")
    {
        SettingsDraftError = OpenVisionLanguageService.T(key);
        if (fieldId is not null) SettingsFields.First(field => field.Id == fieldId).SetError(SettingsDraftError);
        NotifyInspectorErrors();
        return false;
    }

    public void DiscardSettingsDraft()
    {
        var fields = new List<EquipmentInspectorField>();
        void Number(string id, double value, double min = -1000000, double max = 1000000, bool integer = false) => fields.Add(new EquipmentInspectorField(id, _axis is null ? OpenVisionLanguageService.T(id == "zone" ? _component.Kind == LayoutComponentKind.FeedPosition ? "R24.FeedZone" : "R24.ExitZone" : id == "stroke" ? "R5E0.StrokeLabel" : id == "lookZ" ? "R5G9.Label" : id == "offX" ? "R5P0.OffXLabel" : "R24.Field." + id) : OpenVisionLanguageService.T("R24.Field." + id).Replace("mm", _axis.Unit, StringComparison.Ordinal), FormatCoordinate(value), OnSettingsDraftChanged, minimum: min, maximum: max, integer: integer));
        void Choice(string id, string value, IReadOnlyList<LayoutPropertyOption> options, string help = "", string? caption = null) =>
            fields.Add(new EquipmentInspectorField(id, OpenVisionLanguageService.T(caption ?? "R24.Field." + id), value, OnSettingsDraftChanged, options: options, help: help));
        void MaterialCarrier()
        {
            var options = ConveyorComponentOptions.ToList();
            var saved = _component.MaterialConveyorId;
            if (saved is not null && !options.Any(option => option.Id == saved)
                && _layoutDefinition.Components.FirstOrDefault(part => part.Id == saved) is { } previous)
                options.Insert(0, new(saved, previous.Name, IsEnabled: false));
            options.Insert(0, new(string.Empty, OpenVisionLanguageService.T("R24.Select")));
            Choice("conveyor", options.Any(option => option.Id == saved) ? saved! : string.Empty, options, caption: "R24.Field.materialCarrier");
            fields[^1].FullWidth = true;
        }
        switch (_component.Kind)
        {
            case LayoutComponentKind.LinearStage:
            case LayoutComponentKind.RotaryStage:
                if (_axis is not null)
                {
                    // 회전 table 프리셋의 SoftLimitMax(도 x 1000 = 360000)가 ±2000을 넘으므로 회전 스테이지만 범위를 넓힌다.
                    var (limitMin, limitMax) = _component.Kind == LayoutComponentKind.RotaryStage ? (-1000000.0, 1000000.0) : (-2000.0, 2000.0);
                    Number("min", _axis.SoftLimitMin ?? 0, limitMin, limitMax); Number("max", _axis.SoftLimitMax ?? 300, limitMin, limitMax); Number("home", _axis.HomePosition, limitMin, limitMax); Number("speed", _axis.MaxVelocity, 1, 3000);
                    var teachField = new EquipmentInspectorField("teach", OpenVisionLanguageService.T("R24.Field.teach"), string.Join("; ", (_axis.TeachingPositions ?? []).Select(pair => pair.Key + "=" + FormatCoordinate(pair.Value))), OnSettingsDraftChanged, text: true, fullWidth: true);
                    // 1-c3: 티칭 표는 시운전 모듈 기여다. 모듈이 없으면 칸을 만들지 않아 왼쪽 상세 설정 · 요약 · [변경 적용]에도 나오지 않는다.
                    if (TryAttachTeachingTable(teachField)) fields.Add(teachField);
                    // S1: 회전 스테이지의 테이블 분할 수 · 반지름(IndexTable 장치). 칸 수를 바꾸면 NG 배출 칸 번호가 달라지므로 [NG 배출 칸 다시 고르기]가 바로 아래에 있다.
                    if (RotaryTable() is { } indexTable)
                    {
                        fields.Add(new EquipmentInspectorField("stations", OpenVisionLanguageService.T("S1K.Table.Stations"), indexTable.StationCount.ToString(CultureInfo.CurrentCulture), OnSettingsDraftChanged, minimum: 1, maximum: TableNgSlots.MaxStationCount, integer: true));
                        fields.Add(new EquipmentInspectorField("radius", OpenVisionLanguageService.T("S1K.Table.Radius"), FormatCoordinate(indexTable.Radius), OnSettingsDraftChanged, minimum: 10, maximum: 2000));
                    }
                }
                break;
            case LayoutComponentKind.Conveyor: Number("length", _item.CurrentWidth, 100, 5000); Number("width", _item.CurrentHeight, 40, 1000); Number("speed", Conveyor?.SpeedUnitsPerSecond ?? 0, 1, 3000); break;
            case LayoutComponentKind.DigitalSensor:
                Choice("target", Sensor?.DetectAllProducts == true ? "all" : Sensor?.TargetComponentId ?? string.Empty,
                    new[] { new LayoutPropertyOption("all", OpenVisionLanguageService.T("R24.AllProducts")) }
                        .Concat(Sensor?.DetectAllProducts == true ? Array.Empty<LayoutPropertyOption>() : TargetComponentOptions.Where(option => option.Id == Sensor?.TargetComponentId))
                        .Append(new LayoutPropertyOption("future-part", OpenVisionLanguageService.T("R24.FutureSensorTarget"), false)).ToArray(), OpenVisionLanguageService.T("R24.SensorTargetHelp"));
                fields[^1].FullWidth = true;
                Number("zoneW", _item.CurrentWidth, 2, 500); Number("zoneD", _item.CurrentHeight, 2, 500); Number("zoneZ", Sensor?.DetectionCenterY ?? _item.CurrentY, -1000, 1000);
                Number("onDelay", Sensor?.OnDelayMilliseconds ?? 0, 0, 2000, true); Number("offDelay", Sensor?.OffDelayMilliseconds ?? 0, 0, 2000, true); break;
            case LayoutComponentKind.PneumaticCylinder:
                Number("stroke", Cylinder?.Stroke ?? 0, 10, 1000); fields[^1].Tip = OpenVisionLanguageService.T("R5E0.StrokeTip");
                Number("speed", (Cylinder?.Stroke ?? 0) / Math.Max(.001, (Cylinder?.ExtendDurationMilliseconds ?? 0) / 1000d), 1, 3000);
                if (OpenVisionLab.Machine.Simulation.Workpieces.MaterialFlowRuntimeProviders.IsAvailable && _component.MountedOnComponentId is null)
                    fields.Add(new EquipmentInspectorField("pushExit", OpenVisionLanguageService.T("MaterialSlots.PushExit"), LinkedDevice?.Properties.GetValueOrDefault("materialPushExitId") ?? "", OnSettingsDraftChanged,
                        options: [new("", OpenVisionLanguageService.T("MaterialSlots.None")), .. _layoutDefinition.Components
                            .Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == _component.UnitId && part.MaterialRoute == "NG")
                            .Select(part => new LayoutPropertyOption(part.Id, part.Name))]));
                break;
            case LayoutComponentKind.Camera:
                var camera = LinkedDevice?.Camera; var geometry = camera?.Geometry; var fov = camera?.NumericalInput?.FieldOfView ?? 120;
                Choice("mount", (geometry is not null ? geometry.AxisId : camera?.NumericalInput?.AxisId) ?? string.Empty, new[] { new LayoutPropertyOption(string.Empty, OpenVisionLanguageService.T("R24.FixedMount")) }.Concat(_project.Axes.Where(axis => IsMountAxisChoice(axis.Id, geometry is not null ? geometry.AxisId : camera?.NumericalInput?.AxisId)).Select(axis => new LayoutPropertyOption(axis.Id, ScreenNames.MountLabel(_project, _layoutDefinition, axis.Id)) { Preview = () => MountPreview(axis.Id) })).ToArray()); fields[^1].FullWidth = true;
                var mountField = fields[^1];
                bool mountedOnAxis = mountField.Value.Length > 0;
                if (mountedOnAxis)
                {
                    Number("offX", geometry?.OffsetX ?? 0, -1000, 1000); fields[^1].Tip = fields[^1].ToolTip = OpenVisionLanguageService.T("S1D.OffsetXTip");
                    // "고정"을 고르면 적용 전이라도 축 오프셋 칸을 숨긴다(위치 X 칸이 그 자리를 대신한다).
                    var offXField = fields[^1];
                    mountField.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EquipmentInspectorField.Value)) offXField.IsHidden = mountField.Value.Length == 0; };
                }
                _cameraSlotBaseline = string.Empty;
                // spec5:548: 트리거 입력 · 조명 · 조명 방식.
                // shortcut: [장면에서 고르기] 관계선(선택 장치의 연결선)은 2단계에서 그린다. 이력 이름은 RelationEditName이 칸 하나만 바뀐 적용에 붙인다(여러 칸이 함께 바뀌면 "배치 편집").
                IReadOnlyList<LayoutPropertyOption> KeepSelection(IEnumerable<LayoutPropertyOption> options, string? selected) =>
                    selected is { Length: > 0 } && !options.Any(option => option.Id == selected)
                        ? [.. options, new(selected, OpenVisionLanguageService.T("Camera.BeltScan.Unavailable"), false)]
                        : options.ToArray();
                IReadOnlyList<LayoutPropertyOption> IoChannelOptions(ChannelKind kind, string none, string? selected) =>
                    KeepSelection(
                    new[] { new LayoutPropertyOption(string.Empty, none) }.Concat(CameraSignalChannels(kind, _component.UnitId)
                        .Select(channel => new LayoutPropertyOption(channel.Id, CameraSignalOptionName(channel, kind)))), selected);
                bool savedBeltScan = HardwareLineScanProfile.IsEnabled(LinkedDevice);
                bool canShowBeltScan = OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable
                    && (savedBeltScan || _component.Preset == "cam-line" ||
                    camera is { ScanLength: > 0, NumericalInput.InputKind: NumericalCameraInputKind.Image2D });
                var modes = new List<LayoutPropertyOption>
                {
                    new("SW", OpenVisionLanguageService.T("R5ZD3.TriggerSw")),
                    new("HW", OpenVisionLanguageService.T("R5ZD3.TriggerHw"))
                };
                if (canShowBeltScan) modes.Add(new(HardwareLineScanProfile.SourceValue, OpenVisionLanguageService.T("Camera.BeltScan.Mode")));
                Choice("trigMode", canShowBeltScan && savedBeltScan ? HardwareLineScanProfile.SourceValue : camera?.IsHardwareTrigger == true ? "HW" : "SW", modes);
                fields[^1].FullWidth = true;
                var trigModeField = fields[^1];
                EquipmentInspectorField? beltField = null;
                if (canShowBeltScan)
                {
                    string? selected = HardwareLineScanProfile.ConveyorId(LinkedDevice);
                    if (savedBeltScan && selected is null)
                        selected = HardwareLineScanProfile.ResolveBelt(_project, _layoutDefinition.Components, _component, null).Belt?.Id;
                    var beltOptions = HardwareLineScanProfile.Belts(_project, _layoutDefinition.Components, _component.UnitId)
                        .Select(part => new LayoutPropertyOption(part.Id, ScreenLabel(part.Name, DeviceDisplayTag.ForLayout(_project, _layoutDefinition).GetValueOrDefault(part.Id))));
                    Choice("scanBelt", selected ?? string.Empty, KeepSelection(
                        new[] { new LayoutPropertyOption(string.Empty, OpenVisionLanguageService.T("R24.Select")) }.Concat(beltOptions), selected));
                    beltField = fields[^1];
                    beltField.FullWidth = true;
                }
                Choice("trigIn", camera?.TriggerInputChannelId ?? string.Empty, IoChannelOptions(ChannelKind.DigitalInput, OpenVisionLanguageService.T("R5ZD3.NoTrigger"), camera?.TriggerInputChannelId), OpenVisionLanguageService.T("R5ZD3.TriggerTip")); fields[^1].FullWidth = true;
                var trigInField = fields[^1];
                Choice("light", camera?.LightChannelId ?? string.Empty, IoChannelOptions(ChannelKind.DigitalOutput, OpenVisionLanguageService.T("Vision.CardNotConnected"), camera?.LightChannelId), OpenVisionLanguageService.T("R5ZD3.LightTip")); fields[^1].FullWidth = true;
                var lightField = fields[^1];
                Choice("lightMode", camera?.LightAlwaysOn == true ? "always" : "strobe", new[] { new LayoutPropertyOption("strobe", OpenVisionLanguageService.T("R5ZD3.Strobe")), new LayoutPropertyOption("always", OpenVisionLanguageService.T("R5ZD3.Always")) }); fields[^1].FullWidth = true; fields[^1].ToolTip = OpenVisionLanguageService.T("S1D.LightModeTip");
                var lightModeField = fields[^1];
                EquipmentInspectorField? scanLengthField = null;
                if (canShowBeltScan)
                {
                    Number("scanLength", camera?.ScanLength ?? 0, 0, 10000);
                    scanLengthField = fields[^1];
                    scanLengthField.FullWidth = true;
                }
                void RefreshScanFields()
                {
                    if (savedBeltScan && !canShowBeltScan)
                    {
                        trigModeField.IsHidden = trigInField.IsHidden = lightField.IsHidden = lightModeField.IsHidden = true;
                        return;
                    }
                    bool beltScan = trigModeField.Value == HardwareLineScanProfile.SourceValue;
                    trigInField.IsHidden = !beltScan && trigModeField.Value != "HW";
                    lightModeField.IsHidden = beltScan || lightField.Value.Length == 0;
                    if (beltField is not null) beltField.IsHidden = !beltScan;
                    if (scanLengthField is not null) scanLengthField.IsHidden = !beltScan;
                    trigInField.SetCaption(OpenVisionLanguageService.T(beltScan ? "Camera.BeltScan.EntrySensor" : "R24.Field.trigIn"));
                    lightField.SetCaption(OpenVisionLanguageService.T(beltScan ? "Camera.BeltScan.Strobe" : "R24.Field.light"));
                }
                RefreshScanFields();
                trigModeField.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EquipmentInspectorField.Value)) RefreshScanFields(); };
                lightField.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EquipmentInspectorField.Value)) RefreshScanFields(); };
                // R5ZM2(spec5:573 FOV 가로 바로 위): 회전 테이블 유닛의 축에 얹지 않은 카메라만 "검사 칸"을 보인다. 고르면 카메라 X · Y · 보는 점 Y를 칸 자리로 옮긴다(적용은 기존 초안 경로 = 한 건).
                if (!mountedOnAxis && IndexTableCameraSlots.Describe(_project, _component) is { } slotInfo)
                {
                    _cameraSlotBaseline = slotInfo.CurrentIndex.ToString(CultureInfo.InvariantCulture);
                    Choice("slot", _cameraSlotBaseline, slotInfo.Slots.Select(slot => new LayoutPropertyOption(slot.Index.ToString(CultureInfo.InvariantCulture), IndexTableCameraSlots.Label(slot), slot.IsSelectable || slot.Index == slotInfo.CurrentIndex)).ToArray(), OpenVisionLanguageService.T("R5ZM2.Tip"));
                    fields[^1].FullWidth = true;
                }
                Number("fovW", geometry?.FieldOfViewWidth ?? fov, 10, 2000); Number("fovH", geometry?.FieldOfViewHeight ?? fov, 10, 2000);
                Number("resW", geometry?.ResolutionWidth ?? camera?.SingleImageSource?.Width ?? 128, 16, 4096, true); Number("resH", geometry?.ResolutionHeight ?? camera?.SingleImageSource?.Height ?? 128, 16, 4096, true); Number("lookZ", geometry?.CenterY ?? 0, -1000, 1000); if (Math.Abs((geometry?.CenterY ?? 0) - _item.CurrentY) > .0005) fields[^1].Tip = string.Format(OpenVisionLanguageService.T("R5G9.TipDiffers"), FormatCoordinate(_item.CurrentY));
                fields[^1].FullWidth = true;
                {
                    // R5ZX2: 켜짐 = 보는 점 Y가 카메라 Y와 같음. 켜면 lookZ 초안만 카메라 Y로 맞추고 적용은 기존 초안 경로(한 건)로 한다.
                    var look = fields[^1];
                    var labelKey = geometry?.View switch { null or CameraViewDirection.Top => "R5ZX2.Below", CameraViewDirection.Bottom => "R5ZX2.Above", _ => "R5ZX2.SameY" };
                    var straight = new EquipmentInspectorField("lookStraight", OpenVisionLanguageService.T(labelKey), Math.Abs((geometry?.CenterY ?? 0) - _item.CurrentY) <= .0005 ? "True" : "False", OnSettingsDraftChanged, text: true, fullWidth: true) { IsToggle = true };
                    look.IsHidden = straight.IsChecked;
                    straight.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName != nameof(EquipmentInspectorField.IsChecked)) return;
                        look.IsHidden = straight.IsChecked;
                        if (straight.IsChecked) look.Value = TryParseCoordinate(DraftDepthText, out var depth) ? FormatCoordinate(depth) : FormatCoordinate(_item.CurrentY);
                    };
                    fields.Add(straight);
                }
                // 시안 v24 E18 · v26: 판정 묶음의 불량 기준과 축 장착 카메라의 촬영 위치 수 · 간격. 문제 목록의 고치기 단추가 같은 Id로 초안 값을 넣는다.
                fields.Add(new EquipmentInspectorField("inspArea", OpenVisionLanguageService.T("V26A.Field.inspArea"),
                    FormatCoordinate(camera?.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? ImageSetJudgmentPreparer.DefaultMaxDefectAreaSquareMillimeters),
                    OnSettingsDraftChanged, minimum: 0.1, maximum: 500));
                if (mountedOnAxis)
                {
                    fields.Add(new EquipmentInspectorField("shots", OpenVisionLanguageService.T("V26A.Field.shots"), (camera?.CaptureSpotCount ?? 1).ToString(CultureInfo.InvariantCulture),
                        OnSettingsDraftChanged, options: [new("1", "1"), new("2", "2"), new("4", "4"), new("6", "6 (2×3)"), new("9", "9")]));
                    fields.Add(new EquipmentInspectorField("pitchX", OpenVisionLanguageService.T("V26A.Field.pitchX"),
                        camera?.CaptureSpotPitchX is { } pitch ? FormatCoordinate(pitch) : string.Empty, OnSettingsDraftChanged, minimum: 1, maximum: 2000)
                        { Placeholder = OpenVisionLanguageService.T("V26A.PitchAuto") });
                    fields.Add(new EquipmentInspectorField("pitchY", OpenVisionLanguageService.T("MaterialSlots.PitchY"),
                        camera?.CaptureSpotPitchY is { } pitchY ? FormatCoordinate(pitchY) : string.Empty, OnSettingsDraftChanged, minimum: 1, maximum: 2000)
                        { Placeholder = OpenVisionLanguageService.T("V26A.PitchAuto") });
                }
                break;
            case LayoutComponentKind.FeedPosition:
                MaterialCarrier();
                Number("zone", _item.CurrentWidth, 10, 500);
                break;
            case LayoutComponentKind.Robot:
                if (LinkedDevice?.Robot is { } robotDefinition)
                {
                    foreach (var point in robotDefinition.Points)
                        fields.Add(new EquipmentInspectorField(point.Id + "Material", string.Format(CultureInfo.CurrentCulture,
                            OpenVisionLanguageService.T("MaterialSlots.RobotTargetFormat"), point.Name), point.MaterialPositionId ?? string.Empty,
                            OnSettingsDraftChanged, options: [new("", OpenVisionLanguageService.T("MaterialSlots.Legacy")),
                                .. _layoutDefinition.Components.Where(part => part.MaterialSlots is not null
                                    && (part.UnitId == _component.UnitId || part.MaterialSlots.ReceivingUnitId == _component.UnitId))
                                    .Select(part => new LayoutPropertyOption(part.Id, part.Name))]));
                    Number("moveSpeed", robotDefinition.Speed, 1, 3000);
                    Choice("tool", robotDefinition.IsVacuum ? "vacuum" : "gripper", [new("gripper", OpenVisionLanguageService.T("R24.RobotTool.gripper")), new("vacuum", OpenVisionLanguageService.T("R24.RobotTool.vacuum"))]);
                    // R5ZB0: "집기 도구" 바로 아래 "놓는 자리".
                    if (PlaceTableCandidate() is { } placeTable)
                    {
                        Choice("placeTable", RobotPlaceTableValue(robotDefinition), [new(string.Empty, OpenVisionLanguageService.T("R5ZB0.Direct")), new(placeTable.Id, string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZB0.FeedSlot"), placeTable.Id))]);
                        fields[^1].FullWidth = true;
                    }
                    // R5R1: 티칭 점 P1 "픽 위치" · P2 "플레이스 위치" X · Y (ngX · ngY 앞). P2 옆에 작은 글 "OK 판정 제품".
                    foreach (var taught in robotDefinition.Points.Where(point => point.Id is "p1" or "p2"))
                        foreach (var axis in new[] { "X", "Y" })
                            fields.Add(new EquipmentInspectorField(taught.Id + axis, OpenVisionLanguageService.T("R5R1.Label." + taught.Id + axis), FormatCoordinate(axis == "X" ? taught.X : taught.Y), OnSettingsDraftChanged, minimum: -5000, maximum: 5000, help: string.Empty) { Tip = OpenVisionLanguageService.T("R5R1.Tip." + taught.Id) + (taught.Id == "p2" ? " — " + OpenVisionLanguageService.T("S1D.PlaceTip") : string.Empty), ToolTip = taught.Id == "p2" ? OpenVisionLanguageService.T("S1D.PlaceTip") : null });
                    // R5R1: 티칭 점 P3 "NG 플레이스 위치" X · Y. P3이 없으면 빈 칸이고 한쪽을 넣으면 P3이 만들어진다.
                    var ngPoint = robotDefinition.Points.FirstOrDefault(point => point.Id == "p3");
                    foreach (var (ngId, ngValue) in new[] { ("ngX", ngPoint?.X), ("ngY", ngPoint?.Y) })
                        fields.Add(new EquipmentInspectorField(ngId, OpenVisionLanguageService.T("R5R1.Label." + ngId), ngValue is { } known ? FormatCoordinate(known) : string.Empty, OnSettingsDraftChanged, minimum: -5000, maximum: 5000, help: string.Empty) { Tip = OpenVisionLanguageService.T("R5R1.Tip"), Placeholder = ngPoint is null ? OpenVisionLanguageService.T("R5R1.Placeholder") : string.Empty });
                }
                break;
            case LayoutComponentKind.ExitPosition:
                MaterialCarrier();
                Choice("route", _component.MaterialRoute is "auto" ? "COMMON" : _component.MaterialRoute ?? string.Empty,
                    [new(string.Empty, OpenVisionLanguageService.T("R24.Select")), new("COMMON", OpenVisionLanguageService.T("R5E0.RouteCommon")),
                     new("OK", OpenVisionLanguageService.T("MaterialFlow.RouteOk")), new("NG", OpenVisionLanguageService.T("MaterialFlow.RouteNg"))],
                    OpenVisionLanguageService.T("R5E0.RouteHelp"), "MaterialFlow.ExitRoute");
                fields[^1].FullWidth = true;
                Number("zone", _item.CurrentWidth, 10, 500);
                fields[^1].ToolTip = OpenVisionLanguageService.T("R5ZB5.ExitZoneTip");
                _ngSlotBaseline = string.Empty;
                // S1 R5B4: 컨베이어 없는 회전 테이블 유닛의 NG 배출 위치만 "테이블 칸"을 보인다. 다른 장치가 있는 칸은 꺼지고, 테이블 밖이면 안내 글을 보인다(고르면 칸 자리로 옮김).
                // shortcut: NG 배출 위치가 둘 이상이면 칸 목록의 "지금 칸"은 이 부품 자리 기준으로만 센다, 둘째 이후는 칸 고르기를 막지 않는다.
                if (_component.MaterialRoute == "NG" && _component.UnitId is { } exitUnitId && TableNgSlots.Describe(_project, exitUnitId) is { } ngInfo)
                {
                    var geo = ngInfo.Geometry;
                    var tableRadius = _project.Devices.FirstOrDefault(device => device.IndexTable?.RotaryStageComponentId == ngInfo.TableStageId)?.IndexTable?.Radius ?? 0;
                    var offTable = Math.Sqrt(Math.Pow(_component.Transform.X - geo.CenterX, 2) + Math.Pow(_component.Transform.Y - geo.CenterY, 2)) > tableRadius + OpenVisionLab.Machine.Core.Devices.IndexTableDefinition.DiscMarginMm; // 원판은 반지름 + 40 mm까지 그려진다
                    var angle = Math.Atan2(_component.Transform.Y - geo.CenterY, _component.Transform.X - geo.CenterX) * 180d / Math.PI;
                    var ownSlot = ((int)Math.Round((angle - geo.FeedAngle) / (360d / ngInfo.StationCount), MidpointRounding.AwayFromZero) % ngInfo.StationCount + ngInfo.StationCount) % ngInfo.StationCount;
                    var ngOptions = ngInfo.Slots.Select(slot => new LayoutPropertyOption(slot.Index.ToString(CultureInfo.InvariantCulture),
                        TableNgSlots.StationLabel(slot.Index) + (slot.Occupant is { } role && role != TableNgSlotRole.NgExit ? " · " + TableNgSlots.RoleText(role) : string.Empty), slot.IsFree)).ToList();
                    if (offTable) ngOptions.Insert(0, new LayoutPropertyOption(string.Empty, OpenVisionLanguageService.T("S1K.Ng.SlotOffTable"), false));
                    _ngSlotBaseline = offTable ? string.Empty : ownSlot.ToString(CultureInfo.InvariantCulture);
                    fields.Add(new EquipmentInspectorField("tblSlot", OpenVisionLanguageService.T("S1K.Ng.SlotRow"), _ngSlotBaseline, OnSettingsDraftChanged, options: ngOptions, fullWidth: true));
                }
                break;
        }
        var rows = new List<EquipmentInspectorFieldRow>();
        for (var i = 0; i < fields.Count; i++)
        {
            var first = fields[i];
            var second = !first.FullWidth && i + 1 < fields.Count && !fields[i + 1].FullWidth ? fields[++i] : null;
            rows.Add(new(first, second) { IsLast = i + 1 == fields.Count });
        }
        _settingsRows = rows;
        _outlineFields = BuildOutlineFields(fields);
        // 동작 시간 칸(time)은 speed를 대신 편집하므로 실린더의 speed는 상세 영역에서 뺀다. 한 값을 두 칸에서 고치지 않게 한다.
        _advancedOutlineFields = fields.Where(field => !_outlineFields.Contains(field) && !(_component.Kind == LayoutComponentKind.PneumaticCylinder && field.Id == "speed")).ToArray();
        _ioFields = BuildIoFields();
        _settingsBaseline = CaptureSettingsBaseline();
        SettingsDraftError = string.Empty;
        OnPropertyChanged(nameof(SettingsRows));
        OnPropertyChanged(nameof(OutlineFields));
        OnPropertyChanged(nameof(HasOutlineFields));
        OnPropertyChanged(nameof(AdvancedOutlineFields));
        OnPropertyChanged(nameof(HasAdvancedOutlineFields));
        OnPropertyChanged(nameof(IoChannelFields));
        OnPropertyChanged(nameof(HasIoChannelFields));
        OnPropertyChanged(nameof(SettingsDetails));
        OnPropertyChanged(nameof(SettingsDetailRows));
        OnPropertyChanged(nameof(CameraSideDiagram));
        OnPropertyChanged(nameof(CameraCaptureSummary));
        OnPropertyChanged(nameof(CameraSourceSummary));
        OnPropertyChanged(nameof(CameraQualitySummary));
        NotifyInspectorErrors();
        OnPropertyChanged(nameof(SettingsHint));
        OnPropertyChanged(nameof(HasSettingsHint));
        OnPropertyChanged(nameof(HasCalculatedFovRepair));
        OnPropertyChanged(nameof(IsCameraAxisMounted));
        NotifyCaptureGridCorrectionChanged();
        OnPropertyChanged(nameof(ShowEquipmentPlacementX));
        OnSettingsDraftChanged();
    }

    private IReadOnlyList<EquipmentInspectorField> BuildOutlineFields(List<EquipmentInspectorField> fields)
    {
        EquipmentInspectorField Pick(string kind, string id)
        {
            var field = fields.First(candidate => candidate.Id == id);
            var caption = OpenVisionLanguageService.T(kind == "cylinder" && id == "stroke" ? "R5E0.StrokeLabel" : id == "lookZ" ? "R5G9.Label" : "R24.Field." + kind + "." + id);
            field.OutlineCaption = _axis is null ? caption : caption.Replace("mm", _axis.Unit, StringComparison.Ordinal);
            return field;
        }
        switch (_component.Kind)
        {
            case LayoutComponentKind.Conveyor: return [Pick("conveyor", "speed"), Pick("conveyor", "length")];
            case LayoutComponentKind.DigitalSensor: return [Pick("sensor", "zoneD")];
            case LayoutComponentKind.LinearStage:
            case LayoutComponentKind.RotaryStage: return _axis is null ? [] : [Pick("axis", "home"), Pick("axis", "max"), Pick("axis", "speed")];
            case LayoutComponentKind.PneumaticCylinder:
                var stroke = Pick("cylinder", "stroke");
                stroke.OutlineCaption = OpenVisionLanguageService.T("R24.Field.cylinder.strokeTravel");
                stroke.ToolTip = OpenVisionLanguageService.T("R24.Field.cylinder.strokeTooltip");
                return [stroke, BuildCylinderTimeField(fields.First(field => field.Id == "stroke"), fields.First(field => field.Id == "speed"))];
            case LayoutComponentKind.FeedPosition:
            case LayoutComponentKind.ExitPosition: return fields.Where(field => field.Id is "conveyor" or "route" or "zone").ToArray();
            case LayoutComponentKind.Camera: return fields.Where(field => field.Id is "mount" or "offX" or "trigMode" or "scanBelt" or "trigIn" or "light" or "lightMode" or "scanLength" or "fovW" or "fovH" or "resW" or "resH" or "lookZ").ToArray();
            default: return [];
        }
    }

    // 정본은 속도(speed 칸 → 지속 시간으로 저장). 동작 시간 칸은 스트로크 ÷ 속도를 보여 주고, 입력하면 speed 칸을 스트로크 ÷ 입력값으로 바꾼다. 새 저장 필드는 없다.
    private EquipmentInspectorField BuildCylinderTimeField(EquipmentInspectorField stroke, EquipmentInspectorField speed)
    {
        var syncing = false;
        var culture = CultureInfo.CurrentCulture;
        string TimeText() => double.TryParse(stroke.Value, NumberStyles.Float, culture, out var s) && double.TryParse(speed.Value, NumberStyles.Float, culture, out var v) && v > 0 ? (s / v).ToString("0.00", culture) : string.Empty;
        EquipmentInspectorField time = null!;
        time = new EquipmentInspectorField("time", OpenVisionLanguageService.T("R24.Field.cylinder.time"), TimeText(), () =>
        {
            if (syncing) return;
            if (!NumericExpression.TryEvaluate(stroke.Value, out var s) || s <= 0) { time.SetError(OpenVisionLanguageService.T("R24.Field.cylinder.timeInvalid")); return; }
            var timeName = time.OutlineCaptionText;
            var timeRange = $"{(s / 3000).ToString("0.####", culture)}~{s.ToString("0.####", culture)} s";
            if (string.IsNullOrWhiteSpace(time.Value)) { time.SetError(FieldMessage("R24.FieldEmpty", timeName, false, timeRange)); return; }
            if (!NumericExpression.TryEvaluate(time.Value, out var t)) { time.SetError(FieldMessage("R24.FieldNotNumber", timeName, true, timeRange, time.Value.Trim())); return; }
            if (t <= 0) { time.SetError(FieldMessage("R24.PositiveRequired", timeName, false, timeRange, time.Value.Trim())); return; }
            var v = s / t;
            if (v < 1 || v > 3000) { time.SetError(string.Format(culture, OpenVisionLanguageService.T("R24.Field.cylinder.timeRange"), (s / 3000).ToString("0.####", culture), s.ToString("0.####", culture))); return; }
            time.SetError(string.Empty);
            syncing = true;
            try { speed.Value = v.ToString("0.######", culture); } finally { syncing = false; }
        }) { OutlineCaption = OpenVisionLanguageService.T("R24.Field.cylinder.time") };
        void Refresh(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (syncing || e.PropertyName != nameof(EquipmentInspectorField.Value)) return;
            syncing = true;
            try { time.Value = TimeText(); time.SetError(string.Empty); } finally { syncing = false; }
        }
        stroke.PropertyChanged += Refresh;
        speed.PropertyChanged += Refresh;
        return time;
    }

    private static bool IsPartialExpression(string text) =>
        text.TrimEnd() is [.., '+' or '-' or '*' or '/' or '('];

    private double? ValidateNumericField(EquipmentInspectorField field, bool live)
    {
        if (field.Id == "scanLength" && field.IsHidden) return null;
        if (string.IsNullOrWhiteSpace(field.Value) &&
            (field.Id is "pitchX" or "pitchY" ||
             field.Id is "ngX" or "ngY" && LinkedDevice?.Robot?.Points.Any(p => p.Id == "p3") != true)) return null;
        if (live && IsPartialExpression(field.Value)) return null;
        var error = NumberError(field.Value, field.Minimum, field.Maximum, field.OutlineCaptionText, out var value,
            field.IsInteger, FieldUnit(field.OutlineUnitText), PositiveFieldIds.Contains(field.Id));
        field.SetError(error);
        return error.Length == 0 ? value : null;
    }

    private void OnSettingsDraftChanged()
    {
        foreach (var field in SettingsFields.Where(field => field.IsNumeric && field.IsDraft && !field.IsHidden))
            ValidateNumericField(field, live: true);
        NotifyInspectorErrors();
        SettingsDraftError = SettingsFields.FirstOrDefault(field => field.HasError)?.ErrorText ?? string.Empty;
        OnPropertyChanged(nameof(HasPendingSettingsDraft));
        OnPropertyChanged(nameof(IsCameraAxisMounted));
        OnPropertyChanged(nameof(ShowEquipmentPlacementX));
        OnPropertyChanged(nameof(IoChannelWarnings));
        OnPropertyChanged(nameof(IoChannelAddressText));
        OnPropertyChanged(nameof(DraftSummaryText));
        NotifyInspectorDraftChanged();
        _discardSettingsDraftCommand?.RaiseCanExecuteChanged();
    }

    private string ChannelName(string? id) => (ScreenNames.ChannelName(_project, id) is { Length: > 0 } shown ? shown : null) ?? _project.Channels.FirstOrDefault(channel => channel.Id == id)?.Name ?? _project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IoBlock && device.Id == id)?.Name ?? id ?? "—";

    // 디지털 I/O 속성의 출력 · 입력 줄. 입력만 있는 블록(리미트 스위치 · 외부 트리거 입력)은 장치를 입력 줄에 보인다(역할 검증 3회차: 출력 줄에 보여 출력 장치처럼 읽혔다).
    private (string Output, string Input) DigitalIoRowNames() => IoChannelAddressing.DirectionOf(_project, _component, LinkedDevice) == IoDirection.Input
        ? ("—", ChannelName(_component.BehaviorBindingId))
        : (ChannelName(_component.BehaviorBindingId), ChannelName(_project.Channels.FirstOrDefault(channel => channel.Kind == ChannelKind.DigitalInput && channel.Id == _component.Id + ".in")?.Id));

    private IReadOnlyList<LayoutPropertyOption>? _bindingOptions, _inputOptions, _outputOptions, _targetOptions;

    // Most selections never open a signal or binding picker. Keep these lists local to this editor.
    public IReadOnlyList<LayoutPropertyOption> BehaviorBindingOptions =>
        _bindingOptions ??= BuildBehaviorBindingOptions(_project, _layoutDefinition, _component);
    public IReadOnlyList<LayoutPropertyOption> DigitalInputOptions =>
        _inputOptions ??= BuildChannelOptions(_project, ChannelKind.DigitalInput);
    public IReadOnlyList<LayoutPropertyOption> DigitalOutputOptions =>
        _outputOptions ??= BuildChannelOptions(_project, ChannelKind.DigitalOutput);

    public IReadOnlyList<LayoutPropertyOption> TargetComponentOptions
    {
        get
        {
            if (_targetOptions is not null) return _targetOptions;
            var tags = DeviceDisplayTag.ForLayout(_project, _layoutDefinition);
            return _targetOptions = _layoutDefinition.Components
                .Where(component => !string.Equals(component.Id, _component.Id, StringComparison.Ordinal))
                .Select(component => ToOption(component, tags)).ToArray();
        }
    }

    public IReadOnlyList<LayoutPropertyOption> ConveyorComponentOptions
    {
        get
        {
            var tags = DeviceDisplayTag.ForLayout(_project, _layoutDefinition);
            return _layoutDefinition.Components
                .Where(component => LayoutComponentAuthoringService.IsMaterialCarrier(component, _component.UnitId, _project.Devices))
                .Select(component => ToOption(component, tags)).ToArray();
        }
    }
    public IReadOnlyList<LayoutPropertyOption> UnitOptions { get; private set; }
    public IReadOnlyList<LayoutPropertyOption> EquipmentUnitOptions => UnitOptions.Where(option => option.Id.Length > 0 || UnitOptions.Count == 1)
        .Select(option => new LayoutPropertyOption(option.Id, option.DisplayName.EndsWith(" / " + option.Id, StringComparison.Ordinal) ? option.DisplayName[..^(option.Id.Length + 3)] : option.DisplayName)).ToArray();
    public IReadOnlyList<LayoutPropertyOption> InspectionStateOptions =>
        Enum.GetValues<WorkpieceInspectionState>()
            .Select(state => new LayoutPropertyOption(
                state.ToString(),
                OpenVisionLanguageService.T(
                    $"Properties.Value.{state}",
                    state.ToString(),
                    state.ToString())))
            .ToArray();

    public bool HasBehaviorBinding => _component.Kind is not (LayoutComponentKind.MachineFrame or LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition);
    public bool HasUnitAssignmentOptions => UnitOptions.Count > 1;
    public bool ShowSensorProperties => _component.Kind == LayoutComponentKind.DigitalSensor && Sensor is not null;
    public bool ShowCylinderProperties => _component.Kind == LayoutComponentKind.PneumaticCylinder && Cylinder is not null;
    public bool ShowConveyorProperties => _component.Kind == LayoutComponentKind.Conveyor && Conveyor is not null;
    public bool ShowWorkpieceProperties => _component.Kind == LayoutComponentKind.Workpiece && Workpiece is not null;

    public string? SensorOutputChannelId
    {
        get => Sensor?.OutputChannelId;
        set => UpdateSensor(sensor => sensor.OutputChannelId = value ?? string.Empty, nameof(SensorOutputChannelId));
    }

    public string? SensorTargetComponentId
    {
        get => Sensor?.TargetComponentId;
        set => UpdateSensor(sensor => sensor.TargetComponentId = value ?? string.Empty, nameof(SensorTargetComponentId));
    }

    public double SensorOnDelayMilliseconds
    {
        get => Sensor?.OnDelayMilliseconds ?? 0;
        set => UpdateSensor(sensor => sensor.OnDelayMilliseconds = ConvertToInt(value), nameof(SensorOnDelayMilliseconds));
    }

    public double SensorOffDelayMilliseconds
    {
        get => Sensor?.OffDelayMilliseconds ?? 0;
        set => UpdateSensor(sensor => sensor.OffDelayMilliseconds = ConvertToInt(value), nameof(SensorOffDelayMilliseconds));
    }

    public string? CylinderExtendCommandChannelId
    {
        get => Cylinder?.ExtendCommandChannelId;
        set => UpdateCylinder(cylinder => cylinder.ExtendCommandChannelId = value ?? string.Empty, nameof(CylinderExtendCommandChannelId));
    }

    public string? CylinderExtendedSensorChannelId
    {
        get => Cylinder?.ExtendedSensorChannelId;
        set => UpdateCylinder(cylinder => cylinder.ExtendedSensorChannelId = value ?? string.Empty, nameof(CylinderExtendedSensorChannelId));
    }

    public string? CylinderRetractedSensorChannelId
    {
        get => Cylinder?.RetractedSensorChannelId;
        set => UpdateCylinder(cylinder => cylinder.RetractedSensorChannelId = value ?? string.Empty, nameof(CylinderRetractedSensorChannelId));
    }

    public double CylinderExtendDurationMilliseconds
    {
        get => Cylinder?.ExtendDurationMilliseconds ?? 0;
        set => UpdateCylinder(cylinder => cylinder.ExtendDurationMilliseconds = ConvertToInt(value), nameof(CylinderExtendDurationMilliseconds));
    }

    public double CylinderRetractDurationMilliseconds
    {
        get => Cylinder?.RetractDurationMilliseconds ?? 0;
        set => UpdateCylinder(cylinder => cylinder.RetractDurationMilliseconds = ConvertToInt(value), nameof(CylinderRetractDurationMilliseconds));
    }

    public double CylinderExtendedSensorDelayMilliseconds
    {
        get => Cylinder?.ExtendedSensorDelayMilliseconds ?? 0;
        set => UpdateCylinder(cylinder => cylinder.ExtendedSensorDelayMilliseconds = ConvertToInt(value), nameof(CylinderExtendedSensorDelayMilliseconds));
    }

    public double CylinderRetractedSensorDelayMilliseconds
    {
        get => Cylinder?.RetractedSensorDelayMilliseconds ?? 0;
        set => UpdateCylinder(cylinder => cylinder.RetractedSensorDelayMilliseconds = ConvertToInt(value), nameof(CylinderRetractedSensorDelayMilliseconds));
    }

    public double CylinderStroke
    {
        get => Cylinder?.Stroke ?? 0;
        set => UpdateCylinder(cylinder => cylinder.Stroke = value, nameof(CylinderStroke));
    }

    public string? ConveyorRunCommandChannelId
    {
        get => Conveyor?.RunCommandChannelId;
        set => UpdateConveyor(conveyor => conveyor.RunCommandChannelId = value ?? string.Empty, nameof(ConveyorRunCommandChannelId));
    }

    public string? ConveyorReverseCommandChannelId
    {
        get => Conveyor?.ReverseCommandChannelId;
        set => UpdateConveyor(conveyor => conveyor.ReverseCommandChannelId = value ?? string.Empty, nameof(ConveyorReverseCommandChannelId));
    }

    public double ConveyorSpeedUnitsPerSecond
    {
        get => Conveyor?.SpeedUnitsPerSecond ?? 0;
        set => UpdateConveyor(conveyor => conveyor.SpeedUnitsPerSecond = value, nameof(ConveyorSpeedUnitsPerSecond));
    }

    public string WorkpieceType
    {
        get => Workpiece?.Type ?? string.Empty;
        set => UpdateWorkpiece(workpiece => workpiece.Type = value, nameof(WorkpieceType));
    }

    public string? WorkpieceConveyorComponentId
    {
        get => Workpiece?.ConveyorComponentId;
        set => UpdateWorkpiece(workpiece => workpiece.ConveyorComponentId = value ?? string.Empty, nameof(WorkpieceConveyorComponentId));
    }

    public string? WorkpieceInspectionStateId
    {
        get => Workpiece?.InspectionState.ToString();
        set
        {
            if (Enum.TryParse(value, out WorkpieceInspectionState state))
            {
                UpdateWorkpiece(workpiece => workpiece.InspectionState = state, nameof(WorkpieceInspectionStateId));
            }
        }
    }

    public bool HasValidationErrors
    {
        get => _hasValidationErrors;
        private set => SetProperty(ref _hasValidationErrors, value);
    }

    public string ValidationMessage
    {
        get => _validationMessage;
        private set => SetProperty(ref _validationMessage, value);
    }

    public void RefreshLocalization()
    {
        _bindingOptions = _inputOptions = _outputOptions = _targetOptions = null;
        OnPropertyChanged(nameof(BehaviorBindingOptions));
        OnPropertyChanged(nameof(DigitalInputOptions));
        OnPropertyChanged(nameof(DigitalOutputOptions));
        OnPropertyChanged(nameof(TargetComponentOptions));
        UnitOptions = BuildUnitOptions(_project);
        OnPropertyChanged(nameof(UnitOptions));
        OnPropertyChanged(nameof(EquipmentUnitOptions));
        OnPropertyChanged(nameof(DisplayDraftName));
        RefreshCameraExits();
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(PaneTitle));
        OnPropertyChanged(nameof(KindDescription));
        OnPropertyChanged(nameof(InspectorKindText));
        OnPropertyChanged(nameof(InspectionStateOptions));
        Validate();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndPick();
        _ngTimer?.Stop();
        _item.PropertyChanged -= OnItemPropertyChanged;
        _teaching?.Detach();
    }

    private static readonly string[] RelationFieldIds = ["mount", "trigIn", "light", "conveyor", "pushExit"];
    internal static bool IsSceneRelation(string id) => Array.IndexOf(RelationFieldIds, id) >= 0;

    private void RefreshConnectionHint()
    {
        if (string.IsNullOrWhiteSpace(_component.UnitId) || _component.Kind is not (LayoutComponentKind.Camera or
            LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition or LayoutComponentKind.PneumaticCylinder)) return;
        var field = SettingsFields.FirstOrDefault(item => item.Id is "mount" or "conveyor" or "pushExit");
        if (field?.Options is not { } options) return;
        if (field.Value.Length != 0 || field.IsDraft || IsUnitDraft || IsXDraft || IsYDraft ||
            field.Id == "mount" && SettingsFields.Any(item => item.Id == "trigMode" && item.Value == HardwareLineScanProfile.SourceValue) ||
            field.Id == "pushExit" && _component.Preset is "gripper" or "vacuum" ||
            field.Id == "conveyor" && (_component.MaterialSlots is not null || !string.IsNullOrEmpty(_component.MaterialConveyorId)))
        {
            field.ConnectionHint = string.Empty;
            return;
        }

        // The selected value and option labels stay unchanged. Only rank choices already allowed by this field.
        var allowed = options.Where(option => option.IsEnabled && option.Id.Length > 0);
        var nearest = _layoutDefinition.Components.Where(part => part.UnitId == _component.UnitId &&
                (field.Id != "mount" || part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage))
            .Join(allowed, part => field.Id == "mount" ? part.BehaviorBindingId : part.Id, option => option.Id,
                (part, option) => (option.DisplayName, Distance: Math.Pow(part.Transform.X - _item.CurrentX, 2) + Math.Pow(part.Transform.Y - _item.CurrentY, 2)))
            .OrderBy(candidate => candidate.Distance).Take(2).ToArray();
        if (nearest.Length == 0 || !double.IsFinite(nearest[0].Distance) ||
            nearest.Length == 2 && nearest[0].Distance == nearest[1].Distance ||
            allowed.Count(option => option.DisplayName == nearest[0].DisplayName) != 1)
        {
            field.ConnectionHint = string.Empty;
            return;
        }
        var key = nearest.Length == 1 ? "Layout.Connection.OnlyChoice" : "Layout.Connection.Nearest";
        field.ConnectionHint = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), nearest[0].DisplayName);
    }

    /// <summary>R159 [장면에서 고르기]. 매개변수는 칸 ID(mount · trigIn · light · conveyor · pushExit).</summary>
    public ICommand PickCommand { get; }
    /// <summary>고르는 중이 아니면 null. 장면 뷰포트가 후보 윤곽 · 흐림 · 신호 목록을 이 값으로 그린다.</summary>
    public ScenePickSession? PickSession => _pick;
    public string? PickingFieldId => _pick?.FieldId;

    private bool CanPickRelation(string id) =>
        !_disposed && _canEditDefinition() && !HasPendingPlacementDraft && !HasPendingAxisDriveDraft &&
        _teaching?.PendingStepTarget is null && !SettingsFields.Any(field => !field.IsToggle &&
            field.Value != field.Baseline && field.Id != id && !(id == "trigIn" && field.Id == "trigMode"));

    private void TogglePick(string id)
    {
        if (_disposed || !_canEditDefinition() || !IsSceneRelation(id)) return;
        var again = _pick?.FieldId == id;
        EndPick();
        if (again || !CanPickRelation(id) || SettingsFields.FirstOrDefault(field => field.Id == id) is not { Options: { } options } field) return;
        var candidates = new Dictionary<string, (string DeviceName, IReadOnlyList<LayoutPropertyOption> Signals)>(StringComparer.Ordinal);
        var named = options.Where(option => option.Id.Length > 0 && option.IsEnabled).ToArray();
        var tags = DeviceDisplayTag.ForLayout(_project, _layoutDefinition);
        foreach (var component in _layoutDefinition.Components.Where(component => !ReferenceEquals(component, _component)))
        {
            LayoutPropertyOption[] signals = id switch
            {
                "mount" => component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage ? named.Where(option => option.Id == component.BehaviorBindingId).ToArray() : [],
                "conveyor" or "pushExit" => named.Where(option => option.Id == component.Id && option.IsEnabled).ToArray(),
                _ => _project.Devices.FirstOrDefault(device => IsSignalDevice(device, id == "trigIn" ? ChannelKind.DigitalInput : ChannelKind.DigitalOutput) && device.Id == component.BehaviorBindingId) is { } io ? named.Where(option => io.ChannelIds.Contains(option.Id)).ToArray() : []
            };
            if (signals.Length > 0) candidates[component.Id] = (ScreenLabel(component.Name == component.Id ? null : ScreenNames.ExampleLabel(_project, "Part", component.Id, component.Name ?? string.Empty), tags.GetValueOrDefault(component.Id)), signals);
        }
        var current = candidates.Where(pair => pair.Value.Signals.Any(option => option.Id == field.Baseline)).Take(2).ToArray();
        _pick = new ScenePickSession(id, OpenVisionLanguageService.T("V4Pick.Rel." + id), _component.Id, candidates,
            () => CanPickRelation(id), value => CommitPick(id, value), EndPick, text => ActionNotice?.Invoke(text, null, null),
            current.Length == 1 ? current[0].Key : null);
        field.IsPicking = true;
        OnPropertyChanged(nameof(PickSession));
        OnPropertyChanged(nameof(PickingFieldId));
    }

    private void EndPick()
    {
        if (_pick is null) return;
        if (SettingsFields.FirstOrDefault(field => field.Id == _pick.FieldId) is { } active) active.IsPicking = false;
        _pick = null;
        OnPropertyChanged(nameof(PickSession));
        OnPropertyChanged(nameof(PickingFieldId));
    }

    // 셀렉트를 바꿨을 때와 같은 길: 칸 값만 바꾸고 기존 적용(= 실행 취소 1건 · R5ZD3 스텝 이동)을 탄다. 같은 값이면 초안이 비어 기록 없이 끝난다.
    private void CommitPick(string id, string value)
    {
        EndPick();
        if (SettingsFields.FirstOrDefault(field => field.Id == id) is not { } field) return;
        if (id == "light" && value.Length > 0 && field.Value.Length == 0 && SettingsFields.FirstOrDefault(candidate => candidate.Id == "lightMode") is { Value.Length: 0 } mode) mode.Value = "strobe";
        field.Value = value;
        TryApplySettingsDraft();
    }

    // 관계 칸(장착 · 트리거 입력 · 조명 · 투입 컨베이어) 하나만 바뀐 적용에만 이력 이름을 붙인다. 셀렉트와 장면 고르기가 같다.
    private string? RelationEditName()
    {
        string? changed = null;
        foreach (var field in SettingsFields.Where(field => Array.IndexOf(RelationFieldIds, field.Id) >= 0 && field.Value != field.Baseline))
        {
            if (changed is not null) return null;
            changed = field.Id;
        }
        return changed is null ? null : OpenVisionLanguageService.T("V4Pick.Edit." + changed);
    }

    // spec5 "장착 바꾸기": 축에 새로 얹으면 offX = 60, 같은 유닛 다른 카메라와 FOV가 겹치면 라이브러리 추가와 같은 간격 Δ만큼 비킨다. -1000~1000 mm로 자르기만 한다.
    private static double SetMountOffset(MachineLayoutDefinition layout, MachineProjectDocument project, LayoutComponentDefinition part, VirtualCameraDefinition camera)
    {
        const double defaultOffset = 60;
        camera.Geometry = camera.Geometry! with { OffsetX = defaultOffset };
        var offset = Math.Clamp(defaultOffset + (LibraryAutoPlacement.CameraShift(layout, project, part) ?? 0), -1000, 1000);
        camera.Geometry = camera.Geometry with { OffsetX = offset };
        return offset;
    }

    private string? MountPreview(string axisId)
    {
        var stage = _layoutDefinition.Components.FirstOrDefault(part => part.BehaviorBindingId == axisId &&
            part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage);
        var source = _project.Devices.FirstOrDefault(device => device.Id == _component.BehaviorBindingId);
        if (stage is null || source?.Camera?.Geometry is not { } geometry) return null;

        // The placement check only needs one editable component and one camera. Keep all other inputs read-only.
        var part = new LayoutComponentDefinition
        {
            Id = _component.Id, Name = _component.Name, UnitId = _component.UnitId, Kind = _component.Kind,
            BehaviorBindingId = source.Id, Transform = _component.Transform, Size = _component.Size,
            VerticalEnvelope = _component.VerticalEnvelope, MountedOnComponentId = _component.MountedOnComponentId
        };
        var camera = new VirtualCameraDefinition { Geometry = geometry with { AxisId = axisId }, NumericalInput = source.Camera.NumericalInput };
        var device = new DeviceDefinition { Id = source.Id, Kind = source.Kind, Camera = camera, MountPosition = source.MountPosition };
        var layout = new MachineLayoutDefinition { Components = _layoutDefinition.Components.Select(item => item == _component ? part : item).ToList() };
        var project = new MachineProjectDocument { Axes = _project.Axes, Devices = _project.Devices.Select(item => item == source ? device : item).ToList() };
        var offset = geometry.AxisId == axisId ? geometry.OffsetX : SetMountOffset(layout, project, part, camera);
        if (part.MountedOnComponentId is not null) part.MountedOnComponentId = stage.Id;
        var report = LayoutClearance.Check(project, layout, part);
        var tags = DeviceDisplayTag.ForLayout(_project, _layoutDefinition);
        var title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.MountPreview"),
            ScreenNames.MountLabel(_project, _layoutDefinition, axisId), tags.GetValueOrDefault(stage.Id), offset, stage.Transform.RotationDegrees);
        if (report.Selected.Unknown != LayoutClearance.Limit.None)
            return title + Environment.NewLine + OpenVisionLanguageService.T("V4Pick.Unverified");
        var overlaps = report.Comparisons.Where(hit => hit.Contact == LayoutClearance.Plane.Overlap).ToArray();
        var names = overlaps.Take(3).Select(hit => ScreenLabel(null, tags.GetValueOrDefault(hit.Other.Part.Id)));
        var summary = overlaps.Length == 0 ? OpenVisionLanguageService.T(report.Comparisons.Any(hit => hit.Other.Unknown != LayoutClearance.Limit.None)
            ? "V4Pick.Unverified" : "Layout.Clearance.Empty") :
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.Overlap"), overlaps.Length, string.Join(" · ", names));
        return title + Environment.NewLine + summary;
    }

    private void MountOnAxis(VirtualCameraDefinition camera, string axisId)
    {
        var offset = SetMountOffset(_layoutDefinition, _project, _component, camera);
        var name = _item.CurrentName;
        var axisName = _project.Axes.FirstOrDefault(axis => axis.Id == axisId)?.Name ?? axisId;
        ActionNotice?.Invoke(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.Moved"), name, Particle(name, topic: false), axisName, FormatCoordinate(offset)), null, null);
    }

    // spec5:775 · 777: 장착 셀렉트와 [장면에서 고르기] 후보 = 같은 유닛의 축 + 지금 장착된 축(다른 유닛 것이어도 값이 사라지지 않게). 유닛이 없는 카메라는 전부 보인다.
    private bool IsMountAxisChoice(string axisId, string? currentAxisId) =>
        axisId == currentAxisId || string.IsNullOrEmpty(_component.UnitId)
        || _project.Layouts.SelectMany(layout => layout.Components).Any(stage => stage.UnitId == _component.UnitId && (stage.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage) && stage.BehaviorBindingId == axisId);

    private DeviceDefinition? LinkedDevice => _project.Devices.FirstOrDefault(device =>
        string.Equals(device.Id, _component.BehaviorBindingId, StringComparison.Ordinal));
    private DigitalSensorDefinition? Sensor => LinkedDevice?.Sensor;
    private PneumaticCylinderDefinition? Cylinder => LinkedDevice?.Cylinder;
    private ConveyorDefinition? Conveyor => LinkedDevice?.Conveyor;
    private WorkpieceDefinition? Workpiece => LinkedDevice?.Workpiece;

    private void UpdateSensor(Action<DigitalSensorDefinition> update, string propertyName)
    {
        if (!CanUpdateDefinition(propertyName)) return;
        if (Sensor is { } sensor)
        {
            update(sensor);
            NotifyBehaviorChanged(propertyName);
        }
    }

    private void UpdateCylinder(Action<PneumaticCylinderDefinition> update, string propertyName)
    {
        if (!CanUpdateDefinition(propertyName)) return;
        if (Cylinder is { } cylinder)
        {
            update(cylinder);
            NotifyBehaviorChanged(propertyName);
        }
    }

    private void UpdateConveyor(Action<ConveyorDefinition> update, string propertyName)
    {
        if (!CanUpdateDefinition(propertyName)) return;
        if (Conveyor is { } conveyor)
        {
            update(conveyor);
            NotifyBehaviorChanged(propertyName);
        }
    }

    private void UpdateWorkpiece(Action<WorkpieceDefinition> update, string propertyName)
    {
        if (!CanUpdateDefinition(propertyName)) return;
        if (Workpiece is { } workpiece)
        {
            update(workpiece);
            NotifyBehaviorChanged(propertyName);
        }
    }

    private bool CanUpdateDefinition(string propertyName)
    {
        if (!_disposed && _canEditDefinition()) return true;
        OnPropertyChanged(propertyName);
        return false;
    }

    private void NotifyBehaviorChanged(string propertyName)
    {
        OnPropertyChanged(propertyName);
        _definitionChanged();
        Validate();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? editorProperty = args.PropertyName switch
        {
            nameof(LayoutItem.CurrentName) or nameof(LayoutItem.Name) => nameof(Name),
            nameof(LayoutItem.CurrentX) => nameof(X),
            nameof(LayoutItem.CurrentY) => nameof(Y),
            nameof(LayoutItem.CurrentRotationDegrees) or nameof(LayoutItem.RotationDegrees) => nameof(RotationDegrees),
            nameof(LayoutItem.CurrentWidth) or nameof(LayoutItem.Width) => nameof(Width),
            nameof(LayoutItem.CurrentHeight) or nameof(LayoutItem.Height) => nameof(Height),
            nameof(LayoutItem.VerticalBaseElevation) => nameof(VerticalBaseElevation),
            nameof(LayoutItem.VerticalHeight) => nameof(VerticalHeight),
            nameof(LayoutItem.HasExplicitVerticalEnvelope) => nameof(IsVerticalEnvelopeEstimated),
            nameof(LayoutItem.CurrentUnitId) or nameof(LayoutItem.UnitId) => nameof(UnitId),
            nameof(LayoutItem.CurrentBehaviorBindingId) or nameof(LayoutItem.BehaviorBindingId) => nameof(BehaviorBindingId),
            _ => null
        };
        if (editorProperty is not null)
        {
            OnPropertyChanged(editorProperty);
            if (editorProperty is nameof(X) or nameof(Y) && IsDragPreview?.Invoke() == true)
            {
                // 장면에서 끄는 동안에는 적용 대기 중인 입력을 보존하고 배치 확정 시 한 번만 검증한다.
                if (!HasPendingPlacementDraft)
                {
                    if (editorProperty == nameof(X))
                    {
                        _baselineX = _item.CurrentX;
                        _draftConveyorStartText = null;
                        SetProperty(ref _draftXText, FormatCoordinate(_baselineX), nameof(DraftXText));
                        OnPropertyChanged(nameof(DraftEquipmentXText));
                    }
                    else
                    {
                        _baselineDepth = _item.CurrentY;
                        SetProperty(ref _draftDepthText, FormatCoordinate(_baselineDepth), nameof(DraftDepthText));
                    }
                }
                return;
            }
            if (editorProperty == nameof(Name)) OnPropertyChanged(nameof(PaneTitle));
            if (editorProperty == nameof(BehaviorBindingId))
            {
                OnPropertyChanged(nameof(InspectorKindText));
                OnPropertyChanged(nameof(InspectorSymbol));
                OnPropertyChanged(nameof(InspectorSymbolColor));
                OnPropertyChanged(nameof(KindDescription));
            }
            Validate();
            if (!HasPendingPlacementDraft)
            {
                DiscardPlacementDraft();
            }
        }
    }

    private void OnPlacementDraftChanged(string? fieldId = null)
    {
        if (_discardInspectorDraftCommand is not null && fieldId is not null && HasPendingPlacementDraft)
            TryValidateEquipmentPlacement(fieldId);
        else
        {
            if (fieldId is not null && _placementErrors.Remove(fieldId)) NotifyInspectorErrors();
            PlacementDraftError = _placementErrors.Values.FirstOrDefault() ?? string.Empty;
        }
        OnPropertyChanged(nameof(HasPendingPlacementDraft));
        NotifyInspectorDraftChanged();
        OnPropertyChanged(nameof(DraftSummaryText));
        NotifyPlacementFieldDrafts();
        _applyPlacementDraftCommand?.RaiseCanExecuteChanged();
        _discardPlacementDraftCommand?.RaiseCanExecuteChanged();
    }

    private void OnAxisDriveDraftChanged()
    {
        AxisDriveDraftError = string.Empty;
        OnPropertyChanged(nameof(HasPendingAxisDriveDraft));
        NotifyInspectorDraftChanged();
        _applyAxisDriveDraftCommand?.RaiseCanExecuteChanged();
        _discardAxisDriveDraftCommand?.RaiseCanExecuteChanged();
    }

    private static bool TryParseAxisValue(string text, out double value) =>
        NumericExpression.TryEvaluate(text, out value) &&
        double.IsFinite(value) && value is >= -1000000 and <= 1000000;

    private static string FormatCoordinate(double value) => value.ToString("G17", CultureInfo.CurrentCulture);

    private string FormatDraftVerticalHeight(double value) => _baselineHasExplicitVerticalEnvelope
        ? FormatCoordinate(value)
        : value.ToString("0.###", CultureInfo.CurrentCulture);

    private static bool TryParseCoordinate(string text, out double value) =>
        NumericExpression.TryEvaluate(text, out value) &&
        double.IsFinite(value) && value is >= -10000 and <= 10000;

    private static bool TryParseDimension(string text, out double value) =>
        TryParseCoordinate(text, out value) && value is >= 1 and <= 10000;

    internal void Validate()
    {
        MachineProjectLayoutValidationError[] errors = new MachineProjectLayoutValidator()
            .Validate(_project)
            .Errors
            .Where(error => string.Equals(error.ComponentId, _component.Id, StringComparison.Ordinal))
            .ToArray();
        HasValidationErrors = errors.Length != 0;
        ValidationMessage = errors.Length == 0
            ? string.Empty
            : OpenVisionLanguageService.T(
                "Inspector.PropertiesInvalid",
                "속성을 확인하세요.",
                "Check the authored properties.") + $" {LocalizeValidationMessage(errors[0])}" +
              (errors.Length > 1 ? $" (+{errors.Length - 1})" : string.Empty);
    }

    private string LocalizeValidationMessage(MachineProjectLayoutValidationError error)
    {
        // 역할 검증 2회차: 검사기 원문(영어 · 내부 키)을 그대로 붙이지 않고 화면 이름과 고치는 방법을 보인다.
        if (error.Code == MachineProjectLayoutValidationErrorCode.MountConflictsWithCameraAxis)
        {
            var camera = LinkedDevice?.Camera;
            var cameraAxis = camera?.Geometry?.AxisId is { Length: > 0 } geometryAxis ? geometryAxis : camera?.NumericalInput?.AxisId;
            var parent = _project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == _component.MountedOnComponentId);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("LayoutValidation.MountConflictsWithCameraAxis",
                    "{0} — 얹힌 축은 {1}, 촬영 위치를 계산하는 축은 {2}입니다. [장착]에서 쓸 축을 다시 고르고 적용하세요.",
                    "{0} — it sits on {1}, but its capture position follows {2}. Pick the axis again in [Mount] and apply."),
                _item.CurrentName,
                parent?.BehaviorBindingId is { } parentAxis ? ScreenNames.AxisName(_project, parentAxis) : parent?.Name ?? string.Empty,
                cameraAxis is null ? string.Empty : ScreenNames.AxisName(_project, cameraAxis));
        }
        if (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.Korean &&
            error.Code is not (MachineProjectLayoutValidationErrorCode.LayoutNameRequired or MachineProjectLayoutValidationErrorCode.ComponentNameRequired))
        {
            var instruction = OpenVisionLanguageService.T($"LayoutValidation.{error.Code}", error.Message, error.Message);
            return string.Equals(instruction, error.Message, StringComparison.Ordinal) ? error.Message : $"{instruction} {error.Message}";
        }

        return error.Code switch
        {
            MachineProjectLayoutValidationErrorCode.LayoutNameRequired =>
                OpenVisionLanguageService.T(
                    "LayoutValidation.LayoutNameRequired",
                    "레이아웃 이름이 필요합니다.",
                    "Every layout requires a name."),
            MachineProjectLayoutValidationErrorCode.ComponentNameRequired =>
                OpenVisionLanguageService.T(
                    "LayoutValidation.ComponentNameRequired",
                    "모든 레이아웃 구성요소에 이름이 필요합니다.",
                    "Every layout component requires a name."),
            _ => error.Message
        };
    }

    private static int ConvertToInt(double value) => checked((int)Math.Round(value));

    private static IReadOnlyList<LayoutPropertyOption> BuildBehaviorBindingOptions(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        LayoutComponentDefinition component) => component.Kind switch
    {
        LayoutComponentKind.LinearStage => project.Axes
            .Where(axis => axis.Kind == AxisKind.Linear)
            .Select(axis => new LayoutPropertyOption(axis.Id, AxisOptionName(project, axis.Id)))
            .ToArray(),
        LayoutComponentKind.RotaryStage => project.Axes
            .Where(axis => axis.Kind == AxisKind.Rotary)
            .Select(axis => new LayoutPropertyOption(axis.Id, AxisOptionName(project, axis.Id)))
            .ToArray(),
        LayoutComponentKind.DigitalIo => project.Channels.Where(channel => channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput).Select(channel => new LayoutPropertyOption(channel.Id, ScreenNames.ChannelName(project, channel.Id) is { Length: > 0 } shown ? shown : channel.Name)).Concat(BuildDeviceOptions(project, DeviceKind.IoBlock)).ToArray(),
        LayoutComponentKind.DigitalSensor => BuildDeviceOptions(project, DeviceKind.Sensor),
        LayoutComponentKind.PneumaticCylinder => BuildDeviceOptions(project, DeviceKind.Cylinder),
        LayoutComponentKind.Conveyor => BuildDeviceOptions(project, DeviceKind.Conveyor),
        LayoutComponentKind.Workpiece => BuildDeviceOptions(project, DeviceKind.Workpiece),
        LayoutComponentKind.Camera => BuildCameraOptions(project, layout, component.Id),
        _ => Array.Empty<LayoutPropertyOption>()
    };

    private static IReadOnlyList<LayoutPropertyOption> BuildCameraOptions(
        MachineProjectDocument project,
        MachineLayoutDefinition layout,
        string componentId)
    {
        var usedCameraIds = layout.Components
            .Where(candidate => candidate.Kind == LayoutComponentKind.Camera && candidate.Id != componentId)
            .Select(candidate => candidate.BehaviorBindingId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        return project.Devices
            .Where(device => device.Kind == DeviceKind.Camera && !usedCameraIds.Contains(device.Id))
            .Select(device => new LayoutPropertyOption(device.Id, ScreenNames.Device(project, device.Id)))
            .ToArray();
    }

    private static IReadOnlyList<LayoutPropertyOption> BuildDeviceOptions(
        MachineProjectDocument project,
        DeviceKind kind) => project.Devices
        .Where(device => device.Kind == kind)
        .Select(device => new LayoutPropertyOption(device.Id, ScreenNames.Device(project, device.Id)))
        .ToArray();

    // 채널 항목 글: "채널 이름 · CV-01.run"(장치 꼬리표 + 채널 마디). 이름이 없거나 채널 ID와 같으면 ScreenNames 채널 이름("장치 이름 · CV-01.run")을 쓴다.
    private static IReadOnlyList<LayoutPropertyOption> BuildChannelOptions(
        MachineProjectDocument project,
        ChannelKind kind)
    {
        var tags = DeviceDisplayTag.ForChannels(project);
        return project.Channels
            .Where(channel => channel.Kind == kind)
            .Select(channel => new LayoutPropertyOption(channel.Id,
                !string.IsNullOrWhiteSpace(channel.Name) && channel.Name != channel.Id
                    ? ScreenLabel(ScreenNames.ChannelName(project, channel.Id), tags.GetValueOrDefault(channel.Id))
                    : ScreenNames.TryTarget(project, channel.Id) ?? ScreenLabel(null, tags.GetValueOrDefault(channel.Id))))
            .ToArray();
    }

    private static IReadOnlyList<LayoutPropertyOption> BuildUnitOptions(MachineProjectDocument project)
    {
        var options = new List<LayoutPropertyOption>
        {
            new(string.Empty, OpenVisionLanguageService.T("Properties.UnitUnassigned", "미배정", "Unassigned"))
        };
        // 사용자 지시 2026-12-03: 유닛은 이름으로만 보인다(유닛 ID는 화면 글에 쓰지 않음). 이름이 비면 라인 순서 번호 "유닛 N"(ScreenNames.UnitLabel)으로 대신한다.
        options.AddRange(project.Stations.SelectMany(station => station.Units).Select((unit, index) =>
            new LayoutPropertyOption(unit.Id, ScreenNames.ExampleLabel(project, "Unit", unit.Id, ScreenNames.UnitLabel(unit, index)))));
        return options;
    }

    // 부품 항목 글: 장비 목록 · 속성 머리와 같은 "이름 · 태그"(DeviceDisplayTag.ForLayout). 부품 ID는 화면 글에 쓰지 않는다(사용자 지시 2026-12-03).
    private static LayoutPropertyOption ToOption(LayoutComponentDefinition component, IReadOnlyDictionary<string, string> layoutTags) =>
        new(component.Id, ScreenLabel(component.Name, layoutTags.GetValueOrDefault(component.Id)));

    // "이름 · 태그". 둘 중 하나만 있으면 그것만, 둘 다 없으면 "이름 없는 장치".
    private static string ScreenLabel(string? name, string? tag) =>
        string.IsNullOrWhiteSpace(name)
            ? string.IsNullOrEmpty(tag) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : tag
            : string.IsNullOrEmpty(tag) ? name : $"{name} · {tag}";

    // 동작 연결 항목의 축 이름(ScreenNames.AxisName: 활성 배치에 묶인 스테이지 부품이 하나면 그 부품 이름, 아니면 축 정의 이름). 축 ID는 화면 글에 쓰지 않는다.
    private static string AxisOptionName(MachineProjectDocument project, string axisId) =>
        ScreenNames.AxisName(project, axisId) is { Length: > 0 } name ? name : OpenVisionLanguageService.T("ScreenName.UnnamedDevice");
}

public enum IoDirection { Input, Output }

/// <summary>PC 보드 채널 주소(spec5:288). DI/DO = 보드#×16+채널, AX = 보드#×8+채널. 직접 지정이 없으면 같은 방향 장치를 부품 순서대로 0부터 이어 매긴다.</summary>
public static class IoChannelAddressing
{
    public sealed record Entry(LayoutComponentDefinition Component, DeviceDefinition Device, IoDirection Direction, int Address);

    public static int ToAddress(int board, int channel, bool axis = false) => board * (axis ? 8 : 16) + channel;

    public static IoDirection? DirectionOf(LayoutComponentKind kind) => kind switch
    {
        LayoutComponentKind.DigitalSensor => IoDirection.Input,
        LayoutComponentKind.Conveyor or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.DigitalIo => IoDirection.Output,
        _ => null
    };

    /// <summary>
    /// 장치까지 본 방향. 디지털 I/O 블록은 종류만으로는 출력이지만, 채널이 모두 입력(DI · AI)인 블록(리미트 스위치 · 외부 트리거 입력 등)은 입력이다.
    /// 출력이 하나라도 있는 블록(I/O 점 블록)은 지금처럼 출력 코드 하나로 보인다(시안 2.4: 장치 하나에 채널 코드 하나).
    /// </summary>
    public static IoDirection? DirectionOf(MachineProjectDocument project, LayoutComponentDefinition component, DeviceDefinition? device)
    {
        var direction = DirectionOf(component.Kind);
        if (component.Kind != LayoutComponentKind.DigitalIo || device is not { ChannelIds.Count: > 0 }) return direction;
        return device.ChannelIds.All(id => project.Channels.FirstOrDefault(channel => string.Equals(channel.Id, id, StringComparison.Ordinal))?.Kind
            is ChannelKind.DigitalInput or ChannelKind.AnalogInput) ? IoDirection.Input : direction;
    }

    public static string Detail(IoDirection direction, int address) =>
        $"{(direction == IoDirection.Input ? "DI" : "DO")}-{address:00} (DIO#{address / 16} {(direction == IoDirection.Input ? "In" : "Out")}{address % 16:00})";

    public static string SignalId(LayoutComponentDefinition component, DeviceDefinition device) => (component.Kind switch
    {
        LayoutComponentKind.DigitalSensor => device.Sensor?.OutputChannelId,
        LayoutComponentKind.Conveyor => device.Conveyor?.RunCommandChannelId,
        LayoutComponentKind.PneumaticCylinder => device.Cylinder?.ExtendCommandChannelId,
        _ => component.BehaviorBindingId
    }) is { Length: > 0 } id ? id : device.Id;

    /// <summary>모든 입출력 장치의 주소. draftDeviceId 장치에는 저장 값 대신 편집 중인 보드#·채널(둘 다 있을 때만 유효)을 쓴다.</summary>
    public static IReadOnlyList<Entry> Assign(MachineProjectDocument project, string? draftDeviceId = null, int? draftBoard = null, int? draftChannel = null)
    {
        var result = new List<Entry>();
        var next = new Dictionary<IoDirection, int>();
        var devices = project.Devices.ToLookup(device => device.Id, StringComparer.Ordinal);
        foreach (var component in project.Layouts.SelectMany(layout => layout.Components))
        {
            if (DirectionOf(component.Kind) is null) continue;
            var device = devices[component.BehaviorBindingId!].FirstOrDefault();
            if (device is null || DirectionOf(project, component, device) is not { } direction) continue;
            var index = next.GetValueOrDefault(direction);
            next[direction] = index + 1;
            var (board, channel) = device.Id == draftDeviceId ? (draftBoard, draftChannel) : (device.BoardNumber, device.ChannelNumber);
            result.Add(new Entry(component, device, direction, board is { } b && channel is { } c ? ToAddress(b, c) : index));
        }
        return result;
    }
}

/// <summary>R5ZM2: 회전 테이블 유닛의 카메라 "검사 칸" 목록과 칸 자리 계산. 칸 번호 · 각도는 UnitSequenceGenerator.BuildIndexTable과 같은 규칙(투입 위치 각도 기준, 투입 위치가 없으면 0도).</summary>
internal sealed record CameraSlot(int Index, bool IsOccupied, bool IsAfterExit)
{
    public bool IsSelectable => !IsAfterExit;
}

internal sealed record CameraSlotInfo(int CurrentIndex, IReadOnlyList<CameraSlot> Slots, double CenterX, double CenterY, double FeedAngle, double Radius)
{
    /// <summary>첫 배출 칸 번호. Describe가 IsAfterExit를 "칸 번호 &gt; 첫 배출 칸"으로 정하므로 첫 "배출 칸 뒤" 칸의 앞 번호다(배출 칸 뒤 칸이 없으면 0, 이때 뒤 칸 카메라도 없다).</summary>
    public int ExitSlot => Slots.FirstOrDefault(slot => slot.IsAfterExit)?.Index - 1 ?? 0;

    public (double X, double Y) SpotOf(int index)
    {
        var radians = (FeedAngle + index * 360d / Slots.Count) * Math.PI / 180d;
        return (Math.Round(CenterX + Radius * Math.Cos(radians), 2), Math.Round(CenterY + Radius * Math.Sin(radians), 2));
    }
}

internal static class IndexTableCameraSlots
{
    /// <summary>컨베이어 없는 회전 테이블 유닛이 아니면 null. 반지름: 지금 카메라 거리 → OK 출구 거리 → 반지름 − 60 mm와 반지름 × 0.5 중 큰 값.</summary>
    public static CameraSlotInfo? Describe(MachineProjectDocument project, LayoutComponentDefinition camera)
    {
        var parts = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == camera.UnitId).ToList();
        if (parts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) return null;
        var found = parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage)
            .Select(part => (Stage: part, Table: project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)?.IndexTable))
            .FirstOrDefault(item => item.Table is not null);
        if (found.Table is null || found.Table.StationCount < 1) return null;
        var (stage, table) = (found.Stage, found.Table);
        int count = table.StationCount;
        double Distance(LayoutComponentDefinition part) => Math.Sqrt(Math.Pow(part.Transform.X - stage.Transform.X, 2) + Math.Pow(part.Transform.Y - stage.Transform.Y, 2));
        double Angle(LayoutComponentDefinition part) => Math.Atan2(part.Transform.Y - stage.Transform.Y, part.Transform.X - stage.Transform.X) * 180d / Math.PI;
        var feed = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition);
        double feedAngle = feed is null ? 0 : Angle(feed);
        int StationAtAngle(double angle) => ((int)Math.Round((angle - feedAngle) / (360d / count), MidpointRounding.AwayFromZero) % count + count) % count;
        int StationOf(LayoutComponentDefinition part) => StationAtAngle(Angle(part));

        var exits = parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
        var okExit = exits.FirstOrDefault(part => part.MaterialRoute == "OK") ?? exits.FirstOrDefault(part => part.MaterialRoute is null or "auto" or "COMMON");
        double radius = Distance(camera) > 1e-6 ? Distance(camera) : okExit is not null && Distance(okExit) > 1e-6 ? Distance(okExit) : Math.Max(table.Radius - 60, table.Radius * 0.5);
        int? firstExit = exits.Select(StationOf).Where(station => station >= 1).Select(station => (int?)station).Min();
        // R5K2: 센서의 칸은 몸체가 아니라 감지 영역 가운데로 센다.
        int StationOfOccupant(LayoutComponentDefinition part)
        {
            if (part.Kind != LayoutComponentKind.DigitalSensor) return StationOf(part);
            var (zoneX, zoneY) = LibraryAutoPlacement.SensorZoneCenter(project, part);
            return StationAtAngle(Math.Atan2(zoneY - stage.Transform.Y, zoneX - stage.Transform.X) * 180d / Math.PI);
        }
        var others = parts.Where(part => part.Id != camera.Id && part.Kind is LayoutComponentKind.Camera or LayoutComponentKind.DigitalSensor or LayoutComponentKind.ExitPosition).Select(StationOfOccupant).ToHashSet();
        var slots = Enumerable.Range(0, count).Select(index => new CameraSlot(index, others.Contains(index), firstExit is { } last && index > last)).ToArray();
        return new CameraSlotInfo(StationOf(camera), slots, stage.Transform.X, stage.Transform.Y, feedAngle, radius);
    }

    public static string Label(CameraSlot slot) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(slot.Index == 0 ? "Scene.View3DIndexStationFeed" : "Scene.View3DIndexStation"), slot.Index)
        + (slot.IsOccupied ? " · " + OpenVisionLanguageService.T("R5ZM2.Occupied") : string.Empty)
        + (slot.IsAfterExit ? " (" + OpenVisionLanguageService.T("R5ZM2.AfterExit") + ")" : string.Empty);
}

public enum ScenePickClickResult { NotCandidate, Saved, MenuOpened }

/// <summary>장면에서 고르기 상태(spec5 V4 R159). 편집기가 만들고 장면 뷰포트가 윤곽 · 흐림 · 신호 목록을 그리고 클릭을 넘긴다.</summary>
public sealed class ScenePickSession
{
    private readonly IReadOnlyDictionary<string, (string DeviceName, IReadOnlyList<LayoutPropertyOption> Signals)> _candidates;
    private readonly Func<bool> _isValid;
    private readonly Action<string> _commit;
    private readonly Action _end;
    private readonly Action<string> _notify;

    internal ScenePickSession(string fieldId, string relationName, string subjectId, IReadOnlyDictionary<string, (string DeviceName, IReadOnlyList<LayoutPropertyOption> Signals)> candidates,
        Func<bool> isValid, Action<string> commit, Action end, Action<string> notify, string? currentComponentId = null)
    {
        FieldId = fieldId; RelationName = relationName; SubjectId = subjectId;
        _candidates = candidates; _isValid = isValid; _commit = commit; _end = end; _notify = notify;
        CurrentComponentId = currentComponentId;
    }

    public string FieldId { get; }
    public string RelationName { get; }
    /// <summary>고르는 주체(속성을 편집 중인 장치). 후보에서 빠지고 흐려지지도 않는다.</summary>
    public string SubjectId { get; }
    public string? CurrentComponentId { get; }
    public string Hint => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.Hint"), RelationName);
    public IReadOnlyCollection<string> CandidateIds => _candidates.Keys.ToArray();
    public bool IsCandidate(string componentId) => _candidates.ContainsKey(componentId);

    private string? _hoverId;
    private string? _hoverText;
    private OpenVisionLanguage _hoverLanguage;

    public string? Preview(string? componentId)
    {
        if (componentId is null || !_candidates.TryGetValue(componentId, out var candidate)) return null;
        if (_hoverId == componentId && _hoverLanguage == OpenVisionLanguageService.CurrentLanguage) return _hoverText;
        _hoverLanguage = OpenVisionLanguageService.CurrentLanguage;
        var detail = candidate.Signals.Count == 1 ? candidate.Signals[0].PreviewText : null;
        var title = detail ?? candidate.DeviceName;
        if (detail is null && FieldId is "trigIn" or "light")
            title += Environment.NewLine + string.Join(Environment.NewLine, candidate.Signals.Select(option => option.DisplayName));
        _hoverId = componentId;
        return _hoverText = componentId == CurrentComponentId ? OpenVisionLanguageService.T("Revision.After") + " · " + title : title;
    }
    /// <summary>편집 잠금(실행 시작 등)이나 편집기 폐기로 더는 고를 수 없으면 false.</summary>
    public bool IsValid => _isValid();
    public IReadOnlyList<LayoutPropertyOption>? MenuOptions { get; private set; }
    public string MenuTitle { get; private set; } = string.Empty;
    public event Action? Changed;

    public ScenePickClickResult Click(string componentId, string displayName)
    {
        if (!_candidates.TryGetValue(componentId, out var candidate))
        {
            _notify(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.NotPickable"), displayName, LayoutComponentEditorViewModel.Particle(displayName, topic: true), RelationName, RoParticle(RelationName)));
            return ScenePickClickResult.NotCandidate;
        }
        if (candidate.Signals.Count == 1)
        {
            CloseMenu();
            _commit(candidate.Signals[0].Id);
            return ScenePickClickResult.Saved;
        }
        MenuOptions = candidate.Signals;
        MenuTitle = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V4Pick.MenuTitle"), candidate.DeviceName);
        Changed?.Invoke();
        return ScenePickClickResult.MenuOpened;
    }

    public void Choose(string value) { CloseMenu(); _commit(value); }

    public void CloseMenu()
    {
        if (MenuOptions is null) return;
        MenuOptions = null;
        Changed?.Invoke();
    }

    public void Cancel() => _end();

    // "(으)로": 받침이 없거나 ㄹ이면 "로".
    private static string RoParticle(string name)
    {
        for (var i = name.Length - 1; i >= 0; i--)
        {
            if (name[i] is < '가' or > '힣') continue;
            var final = (name[i] - 0xAC00) % 28;
            return final is 0 or 8 ? "로" : "으로";
        }
        return "로";
    }
}
