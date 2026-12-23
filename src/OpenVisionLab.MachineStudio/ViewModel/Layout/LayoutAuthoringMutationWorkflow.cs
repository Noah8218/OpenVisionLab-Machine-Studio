using System.Globalization;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Coordinates add/remove layout mutations around the Core authoring service.
/// History, project mutation, Scene event forwarding, and WPF remain owned by
/// their existing owners; this class maps typed mutation results to shell hooks.
/// </summary>
internal sealed class LayoutAuthoringMutationWorkflow
{
    private readonly MachineLayoutViewModel _layout;
    private readonly LayoutComponentAuthoringService _authoringService;
    private readonly LayoutAuthoringHistoryViewModel _history;
    private readonly Func<MachineProjectDocument> _projectAccessor;
    private readonly Func<string?> _selectedUnitIdProvider;
    private readonly Func<bool> _isSceneEditable;
    private readonly Func<bool> _isApplyingProject;
    private readonly Action _markProjectChanged;
    private readonly Action _updateRunToolAvailability;
    private readonly Action<string?> _refreshDefinitionPresentation;
    private readonly Action<string> _setStatusMessage;
    private readonly Action<string, string> _log;
    private readonly Func<IReadOnlyList<LayoutComponentDefinition>, IReadOnlyList<LayoutComponentRemovalImpact>, bool> _confirmRemoval;
    private readonly Action<string, string?, Action?>? _showActionNotice;
    private readonly Action<string, string>? _openStep;
    private bool _isConfirmingRemoval;

    /// <summary>
    /// 사용자 결정 2026-12-06: 카메라를 축에 자동 장착했을 때 띄우는 단추 둘짜리 알림(본문, [고정으로], 그 동작, [바꾸기], 그 동작).
    /// 호스트가 이어 주지 않으면 전처럼 [바꾸기] 하나만 단 알림을 쓴다.
    /// </summary>
    internal Action<string, string, Action, string, Action>? ShowCameraMountNotice { get; set; }

    internal LayoutAuthoringMutationWorkflow(
        MachineLayoutViewModel layout,
        LayoutComponentAuthoringService authoringService,
        LayoutAuthoringHistoryViewModel history,
        Func<MachineProjectDocument> projectAccessor,
        Func<string?> selectedUnitIdProvider,
        Func<bool> isSceneEditable,
        Func<bool> isApplyingProject,
        Action markProjectChanged,
        Action updateRunToolAvailability,
        Action<string?> refreshDefinitionPresentation,
        Action<string> setStatusMessage,
        Action<string, string> log,
        Func<IReadOnlyList<LayoutComponentDefinition>, IReadOnlyList<LayoutComponentRemovalImpact>, bool> confirmRemoval,
        Action<string, string?, Action?>? showActionNotice = null,
        Action<string, string>? openStep = null)
    {
        _showActionNotice = showActionNotice;
        _openStep = openStep;
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(authoringService);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(projectAccessor);
        ArgumentNullException.ThrowIfNull(selectedUnitIdProvider);
        ArgumentNullException.ThrowIfNull(isSceneEditable);
        ArgumentNullException.ThrowIfNull(isApplyingProject);
        ArgumentNullException.ThrowIfNull(markProjectChanged);
        ArgumentNullException.ThrowIfNull(updateRunToolAvailability);
        ArgumentNullException.ThrowIfNull(refreshDefinitionPresentation);
        ArgumentNullException.ThrowIfNull(setStatusMessage);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(confirmRemoval);

        _layout = layout;
        _authoringService = authoringService;
        _history = history;
        _projectAccessor = projectAccessor;
        _selectedUnitIdProvider = selectedUnitIdProvider;
        _isSceneEditable = isSceneEditable;
        _isApplyingProject = isApplyingProject;
        _markProjectChanged = markProjectChanged;
        _updateRunToolAvailability = updateRunToolAvailability;
        _refreshDefinitionPresentation = refreshDefinitionPresentation;
        _setStatusMessage = setStatusMessage;
        _log = log;
        _confirmRemoval = confirmRemoval;
    }

    internal bool TryAdd(LayoutComponentKind kind, double? worldX = null, double? worldY = null, NumericalCameraInputKind? cameraInputKind = null, Action<string>? onAdded = null, string? presetId = null, string? name = null, bool libraryAutoPlace = false, string? unitId = null, string? materialRoute = null, StepInsertPosition? stepPosition = null, string? feedConveyorId = null, bool equipmentMenu = false, bool cardDefaultName = false) =>
        TryAdd(false, kind, worldX, worldY, cameraInputKind, onAdded, presetId, name, libraryAutoPlace, unitId, materialRoute, stepPosition, feedConveyorId, equipmentMenu: equipmentMenu, cardDefaultName: cardDefaultName);

    internal bool TryAdd(bool useConveyorLeadingEdge, LayoutComponentKind kind, double? worldX = null, double? worldY = null, NumericalCameraInputKind? cameraInputKind = null, Action<string>? onAdded = null, string? presetId = null, string? name = null, bool libraryAutoPlace = false, string? unitId = null, string? materialRoute = null, StepInsertPosition? stepPosition = null, string? feedConveyorId = null, bool paletteQuickAdd = false, bool equipmentMenu = false, bool cardDefaultName = false, LayoutComponentDefinition? inspectionBelt = null)
    {
        if (!_isSceneEditable()
            || _isApplyingProject()
            || presetId == "cam-line" && !OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable
            || worldX.HasValue != worldY.HasValue
            || worldX is { } x && !double.IsFinite(x)
            || worldY is { } y && !double.IsFinite(y))
        {
            return false;
        }

        var targetProject = _projectAccessor();
        var targetUnitId = unitId ?? _selectedUnitIdProvider();
        if (kind == LayoutComponentKind.ExitPosition && targetProject.MaterialFlow.Enabled && targetUnitId is { Length: > 0 } exitUnitId
            && targetProject.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == exitUnitId) is { FixedJigEnabled: true }
            && _layout.Definition is { } unsupportedExitLayout && !unsupportedExitLayout.Components.Any(part => part.UnitId == exitUnitId
                && (part.Kind == LayoutComponentKind.Conveyor || part.Kind == LayoutComponentKind.RotaryStage
                    && targetProject.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id)))
            && UnitSequenceGenerator.FindGeneratedFixedJigRobot(targetProject, exitUnitId) is null)
        {
            _setStatusMessage(OpenVisionLanguageService.T("Layout.FixedJigExitRequiresCarrier"));
            return false;
        }

        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        var previousDeviceCount = targetProject.Devices.Count;
        var result = _authoringService.TryAdd(
            targetProject,
            kind,
            inspectionBelt?.Id ?? _layout.SelectedItem?.Id,
            worldX,
            worldY,
            targetUnitId,
            cameraInputKind,
            presetId);
        if (!result.IsSuccess)
        {
            HandleAddFailure(result.Failure);
            return false;
        }

        var component = result.Component!;
        if (feedConveyorId is not null) component.MaterialConveyorId = feedConveyorId;
        // 이름 편집 경로(LayoutItem.CurrentName)와 같은 규칙: 공백뿐인 이름은 ComponentNameRequired이므로 기본 이름을 유지한다. 같은 변경이라 실행 취소는 한 단계다.
        if (!string.IsNullOrWhiteSpace(name)) component.Name = name.Trim();
        // spec5:716 클릭 추가 배출구는 이름 · 경로를 정한다(아래 자동 배치 ngSide가 이 경로를 읽는다). 이름 · 경로를 지정한 호출은 그대로.
        if (libraryAutoPlace && kind == LayoutComponentKind.ExitPosition && materialRoute is null && string.IsNullOrWhiteSpace(name) && _layout.Definition is { } exitNameLayout)
            (component.Name, component.MaterialRoute) = LibraryAutoPlacement.ExitNameAndRoute(exitNameLayout, component);
        // 역할 검증 3회차: 이름 없이 넣는 경로(장면에 종류 끌어 놓기 · [푸셔 넣기] · [NG 배출 위치 넣기])도 장치 추가 창과 같은 카드 이름(화면 언어)을 쓴다.
        // 생성기 기본 이름("Pusher 1" · "Exit position 1")이 남으면 목록 · 속성 · 생성 스텝 이름에 영어가 보였다. 이름을 정했으므로 아래에서 새 장치 · 채널 이름도 함께 바꾼다.
        if (cardDefaultName && string.IsNullOrWhiteSpace(name) && _layout.Definition is { } cardLayout
            && CardDefaultName(cardLayout, component, kind, presetId, cameraInputKind, materialRoute) is { } cardName)
        {
            component.Name = name = cardName;
        }
        // spec5:761 센서를 컨베이어 윗면에 놓으면 X는 놓은 자리, 기둥은 컨베이어 앞 옆, 감지 중심 · 폭은 컨베이어에 맞춘다(같은 변경이라 Ctrl+Z 한 번).
        if (inspectionBelt is not null)
            PlaceInspectionDevice(targetProject, result.Layout!, component, inspectionBelt);
        else if (kind == LayoutComponentKind.DigitalSensor && worldX is { } beltX && worldY is { } beltY && _layout.Definition is { } beltLayout
            && LibraryAutoPlacement.SensorOnConveyor(beltLayout, component, beltX, beltY) is { } onBelt)
        {
            new LayoutComponentPlacementService().Place(_projectAccessor(), beltLayout, component, beltX, onBelt.Y, snapToGrid: false);
            component.Size.Height = onBelt.Width;
            if (_projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, component.BehaviorBindingId, StringComparison.Ordinal))?.Sensor is { } beltSensor)
                beltSensor.DetectionCenterY = onBelt.CenterY;
        }
        // spec5 R5ZW8: 같은 유닛에 둘째 컨베이어를 라이브러리로 넣으면 기본 이름 "… 2"(또는 첫째와 같은 이름)를 "… B"로, 손대지 않은 첫째를 "… A"로 구분한다. 손댄 이름은 그대로. 같은 변경이라 Ctrl+Z 한 번.
        string? conveyorNameNotice = null;
        if (libraryAutoPlace && kind == LayoutComponentKind.Conveyor && _layout.Definition is { } conveyorLayout
            && conveyorLayout.Components.Where(item => item.Kind == LayoutComponentKind.Conveyor && item.UnitId == component.UnitId).ToList() is { Count: 2 } unitConveyors
            && ReferenceEquals(unitConveyors[1], component))
        {
            var defaultName = MachineLayoutViewModel.DeviceCardCatalog.FirstOrDefault(card => card.Kind == kind
                && card.PresetId == (presetId == "conveyor" ? null : presetId))?.NewName;
            if (defaultName is not null && (component.Name == defaultName || component.Name == defaultName + " 2")
                && !NameTaken(defaultName + " B"))
            {
                var first = unitConveyors[0];
                component.Name = defaultName + " B";
                if (first.Name == defaultName && !NameTaken(defaultName + " A"))
                {
                    first.Name = defaultName + " A";
                    conveyorNameNotice = Localized("R5ZW8.ConveyorsRenamed", first.Name, component.Name);
                }
                else
                    conveyorNameNotice = Localized("R5ZW8.SecondConveyorNamed", component.Name);
            }

            bool NameTaken(string candidate) => conveyorLayout.Components.Any(item => item.UnitId == component.UnitId && item.Name == candidate);
        }
        // 이름을 정한 추가(라이브러리 카드 · 장치 추가 창)는 이번에 만든 장치와 그 채널도 같은 이름을 쓴다.
        if (!string.IsNullOrWhiteSpace(name)) NameNewDevicesAfterComponent(targetProject, component, previousDeviceCount);
        // R5ZM0 [NG 배출 위치 넣기]: 경로를 추가와 같은 변경 안에서 정한다(아래 자동 배치 · 시퀀스 다시 만들기가 이 경로를 읽는다).
        if (materialRoute is not null && component.Kind == LayoutComponentKind.ExitPosition) component.MaterialRoute = materialRoute;
        // spec5 R5J4: 컨베이어 · 회전 테이블을 넣으면 고정 지그 제품(FIX)을 같은 변경 안에서 끈다(아래 자동 생성이 꺼진 값을 읽고, Ctrl+Z 한 번에 함께 되돌아간다).
        // spec5 R5J4 괄호: 반대로 컨베이어 · 회전 테이블 없는 유닛에 카메라를 넣으면 FIX를 같은 변경 안에서 켠다(둘은 서로 배타라 한쪽만 알림을 낸다).
        var fixJigNotice = TurnOffFixedJig(component) ?? TurnOnFixedJig(component);
        // spec5:706-728: 라이브러리 클릭은 종류별 기본 자리 + 같은 묶음과 겹치면 옆 칸. 같은 변경 안에서 옮기므로 실행 취소는 한 단계다.
        // spec5:722 · 732 A2-4b: 컨베이어 없는 회전 테이블 유닛의 투입 · 배출 위치는 테이블 칸(0 · 2)에 놓고, 같은 종류가 있으면 빈 칸으로, 빈 칸이 없으면 같은 자리에 놓고 알린다.
        LibraryAutoPlacement.TableStationPlacement? stationPlacement = null;
        if (libraryAutoPlace && !worldX.HasValue && _layout.Definition is { } layoutDefinition)
        {
            stationPlacement = LibraryAutoPlacement.TableStationSpot(layoutDefinition, _projectAccessor(), component);
            // R5ZJ4: 회전 테이블 유닛 푸셔는 NG 칸 원판 바깥
            (double X, double Y)? spot = equipmentMenu && kind == LayoutComponentKind.FeedPosition && feedConveyorId is not null
                && layoutDefinition.Components.FirstOrDefault(part => part.Id == feedConveyorId) is { } menuConveyor
                ? LibraryAutoPlacement.EquipmentMenuFeedSpot(menuConveyor)
                : stationPlacement is { } placed ? (placed.X, placed.Y)
                : LibraryAutoPlacement.RotaryPusherSpot(layoutDefinition, _projectAccessor(), component) ?? LibraryAutoPlacement.Compute(layoutDefinition, component, useConveyorLeadingEdge);
            if (spot is { } target)
                new LayoutComponentPlacementService().Place(_projectAccessor(), layoutDefinition, component, target.X, target.Y, snapToGrid: false);
        }
        // spec5 R5K2: 컨베이어 없는 회전 테이블 유닛의 센서는 감지 영역 가운데를 첫 고정 카메라 칸(없으면 칸 1)에 놓고 몸체는 원판 가장자리 밖에 둔다. 이름은 라이브러리 이름 그대로.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.DigitalSensor && _layout.Definition is { } sensorLayout)
            LibraryAutoPlacement.PlaceSensorOnIndexTable(sensorLayout, _projectAccessor(), component);
        // spec5 R5Q0 · C3: 축을 또 넣고 기본 자리가 첫 축과 같은 자리면 새 축은 첫 축과 90도 차(첫 축 X면 회전 90, Y면 0)로 첫 축에 얹히고 그 축 자리에 선다.
        // spec5 R5Q0b ②: 첫 축에 달린 카메라(부품 목록 순서 첫 것)는 새 축으로 옮긴다(offX 그대로).
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.LinearStage && _layout.Definition is { } stackLayout
            && LibraryAutoPlacement.AxisStackBase(stackLayout, _projectAccessor(), component) is { } stackBase)
        {
            component.MountedOnComponentId = stackBase.Id;
            component.Transform.RotationDegrees = LibraryAutoPlacement.IsXStage(stackBase) ? 90 : 0; // C3: 첫 축과 90도 차(첫 축이 Y 방향이면 새 축은 X 방향)
            new LayoutComponentPlacementService().Place(_projectAccessor(), stackLayout, component, stackBase.Transform.X, stackBase.Transform.Y, snapToGrid: false);
            MoveCameraOntoStackedAxis(stackLayout.Components, stackBase, component);
        }
        // spec5:364-369 R5C0 · R5G8: NG 푸셔가 카메라 시야 · 실린더 · 이웃 NG 배출 상자에 걸리면 X를 밀고 컨베이어를 늘린다(같은 변경이라 실행 취소는 한 단계).
        string? avoidStatus = null;
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.PneumaticCylinder && _layout.Definition is { } pusherLayout
            && LibraryAutoPlacement.AvoidCameras(pusherLayout, _projectAccessor(), component, useConveyorLeadingEdge) is { } pusherAvoid)
            avoidStatus = AvoidanceStatus("R5C0.PusherPlaced", pusherAvoid);
        // spec5 R5ZU8 (3): 컨베이어 라인에 푸셔 · NG 배출 위치가 함께 있으면 같은 X, 벨트 건너편으로 맞춘다(같은 변경이라 Ctrl+Z 한 번).
        string? alignStatus = null;
        if (libraryAutoPlace && !worldX.HasValue && kind is LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.ExitPosition && _layout.Definition is { } alignLayout)
            alignStatus = LibraryAutoPlacement.AlignPusherWithNgExit(alignLayout, _projectAccessor(), component)?.Notice();
        // spec5 R6C0~R6C4: 새 NG 배출 위치가 같은 유닛 장치 바닥과 겹치면 비킨다(같은 변경이라 Ctrl+Z로 추가와 함께 되돌린다). 위 정렬 다음이라 푸셔에 맞춘 X는 지킨다.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.ExitPosition && _layout.Definition is { } exitLayout
            && LibraryAutoPlacement.AvoidNgExitOverlap(exitLayout, _projectAccessor(), component, useConveyorLeadingEdge) is { } exitMove)
            alignStatus = alignStatus is null ? exitMove.Notice() : alignStatus + " " + exitMove.Notice();
        if (stationPlacement?.Notice() is { } sharedNotice) alignStatus = alignStatus is null ? sharedNotice : alignStatus + " " + sharedNotice;
        // spec5:724: 로봇 티칭 점은 컨베이어 끝에 맞춘다(팩토리 값을 바꾼다). 컨베이어가 없으면 팩토리 값 그대로.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Robot && _layout.Definition is { } robotLayout
            && robotLayout.Components.Where(item => item.Kind == LayoutComponentKind.Conveyor && string.Equals(item.UnitId, component.UnitId, StringComparison.Ordinal)).ToList() is var robotConveyors
            && LibraryAutoPlacement.RobotPoints(robotConveyors.FirstOrDefault(), robotConveyors.Skip(1).FirstOrDefault(), useConveyorLeadingEdge) is { } robotPoints
            && _projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, component.BehaviorBindingId, StringComparison.Ordinal))?.Robot is { } robot)
        {
            // spec5 R5ZW8: 컨베이어가 둘이면 플레이스(P2)는 둘째 컨베이어 위, 하나면 전과 같이 Y + 300.
            foreach (var point in robot.Points)
            {
                if (point.Id == "p1") (point.X, point.Y) = robotPoints.P1;
                else if (point.Id == "p2") (point.X, point.Y) = robotPoints.P2;
            }
        }
        // R239: 팔레트에서 같은 유닛의 로봇을 추가할 때 몸체와 티칭 점을 함께 비킨다.
        if (paletteQuickAdd && !worldX.HasValue && !worldY.HasValue && kind == LayoutComponentKind.Robot
            && _layout.Definition is { } robotScene
            && _projectAccessor().Devices.FirstOrDefault(item => item.Id == component.BehaviorBindingId)?.Robot is { } addedRobot
            && LibraryAutoPlacement.AdditionalRobotShiftX(robotScene, _projectAccessor(), component, addedRobot) is > 0 and var shiftX)
        {
            new LayoutComponentPlacementService().Place(_projectAccessor(), robotScene, component,
                component.Transform.X + shiftX, component.Transform.Y, snapToGrid: false);
            foreach (var point in addedRobot.Points) point.X += shiftX;
        }
        // spec5 R6C7~R6C9: 조명 · 외부 트리거 I/O 점 블록은 장치 · 벨트 · 카메라 기둥 바닥과 겹치지 않는 자리로 옮긴다(조명은 첫 카메라 촬영 위치 곁). 같은 변경이라 Ctrl+Z로 추가와 함께 되돌린다.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.DigitalIo && _layout.Definition is { } ioLayout
            && LibraryAutoPlacement.IoBlockSpot(ioLayout, _projectAccessor(), component) is { } ioMove)
            alignStatus = ioMove.Notice();
        // spec5:762: 드롭한 카메라도 자동 장착을 쓴다. 보는 점 Y(CenterY)는 놓은 자리 Y, 장착되면 X는 축이 정하고 고정이면 놓은 자리 X.
        var scanJig = paletteQuickAdd && !worldX.HasValue ? TrySetPaletteScanJig(component) : null;
        var autoMountStatus = inspectionBelt is null && scanJig is null && kind == LayoutComponentKind.Camera
            ? ApplyCameraAutoMount(component, worldX.HasValue ? component.Transform.Y : null) : null;
        // spec5 R5T1 · R5T1b · 720: 축에 안 단 카메라는 시퀀스로 예측한 정지 X, 시퀀스가 예측을 못 하면 첫 센서 기준 round10 정지 X, 센서도 없으면 컨베이어 가운데 X로 둔다(Y 그대로). 아래 겹침 이동은 이 X를 기준으로 한다.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Camera && _layout.Definition is { } centerLayout
            && LibraryAutoPlacement.CameraPlacementX(_projectAccessor(), centerLayout, component, useConveyorLeadingEdge) is { } centerX)
            new LayoutComponentPlacementService().Place(_projectAccessor(), centerLayout, component, centerX, component.Transform.Y, snapToGrid: false);
        // spec5 R5ZN0: 회전 테이블 유닛 카메라의 기본 칸이 첫 배출 칸 이후면 투입 칸 다음 첫 빈 칸으로 옮긴다.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Camera && _layout.Definition is { } slotLayout)
            LibraryAutoPlacement.MoveCameraToInspectionSlot(slotLayout, _projectAccessor(), component);
        // spec5:367 R5D8: 고정 카메라의 자동 X가 같은 컨베이어 푸셔를 품으면 하류로 밀고, 시야가 벨트 끝 · OK 배출 영역에 걸리면 컨베이어를 늘린다.
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Camera && _layout.Definition is { } pushCameraLayout
            && LibraryAutoPlacement.AvoidPushers(pushCameraLayout, _projectAccessor(), component, useConveyorLeadingEdge) is { } cameraAvoid)
            avoidStatus = AvoidanceStatus("R5D8.CameraPlaced", cameraAvoid);
        // spec5 R6D2: 같은 유닛 다른 고정 카메라와 X · Y · 보는 방향이 모두 같으면 몸체 Y만 30 mm 비킨다(이때는 아래 FOV 겹침 X 이동을 하지 않는다).
        (double From, double To)? sameSpotLift = null;
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Camera && _layout.Definition is { } liftLayout)
        {
            sameSpotLift = LibraryAutoPlacement.SameSpotLift(liftLayout, _projectAccessor(), component);
            if (sameSpotLift is { } lift)
                avoidStatus = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R6D2.CameraLifted"), component.Name, lift.From, lift.To);
        }
        // spec5:732 ②: 자동 장착 뒤 같은 유닛 카메라와 시야가 겹치면 옮긴다(장착은 오프셋, 고정은 X).
        // spec5 R6D3 · R6D3b: 고정 카메라는 위 X(예측 정지 자리 · 컨베이어 가운데)에서 옮기지 않는다(옮기면 제품이 시야에 일부만 들어 FOV 경계 알람). 장착 카메라는 오프셋 이동을 그대로 한다.
        if (libraryAutoPlace && !worldX.HasValue && sameSpotLift is null && kind == LayoutComponentKind.Camera && _layout.Definition is { } cameraLayout
            && LibraryAutoPlacement.OverlapShift(cameraLayout, _projectAccessor(), component) is { } shift)
        {
            var cameraDevice = _projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, component.BehaviorBindingId, StringComparison.Ordinal));
            if (component.MountedOnComponentId is not null && cameraDevice?.Camera?.Geometry is { } geometry)
                cameraDevice.Camera.Geometry = geometry with { OffsetX = Math.Clamp(geometry.OffsetX + shift, -1000, 1000) };
            else if (component.MountedOnComponentId is null)
                new LayoutComponentPlacementService().Place(_projectAccessor(), cameraLayout, component, component.Transform.X + shift, component.Transform.Y, snapToGrid: false);
        }
        // spec5:378 R5ZE1: 로봇이 있는 유닛의 고정 카메라는 로봇 팔 경로를 비켜 Y를 옮긴다(추가와 같은 변경이라 실행 취소는 한 단계).
        string? armStatus = null;
        // spec5 R6D20 · R6D21: 타워램프는 벨트 · 카메라 기둥에서 떨어진 빈 자리로 옮긴다(같은 변경이라 Ctrl+Z로 추가와 함께 되돌린다).
        if (libraryAutoPlace && !worldX.HasValue && _layout.Definition is { } towerLayout && LibraryAutoPlacement.TowerLampSpot(towerLayout, component, useConveyorLeadingEdge) is { } towerSpot)
        {
            new LayoutComponentPlacementService().Place(_projectAccessor(), towerLayout, component, towerSpot.X, towerSpot.Y, snapToGrid: false);
            armStatus = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R6D20.TowerMoved"), component.Name, towerSpot.X, towerSpot.Y);
        }
        if (libraryAutoPlace && !worldX.HasValue && kind == LayoutComponentKind.Camera && _layout.Definition is { } armLayout
            && LibraryAutoPlacement.AvoidRobotArm(armLayout, _projectAccessor(), component) is { } moved)
            armStatus = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZE1.CameraMoved"), component.Name, moved.From, moved.To);
        // 사용자 결정 2026-12-03(시안 v22): 새로 넣은 2D 카메라의 불량 기준을 그 카메라가 잡을 수 있는 크기 이상으로 둔다(추가와 같은 변경, Ctrl+Z 한 번).
        if (kind == LayoutComponentKind.Camera)
            CameraJudgeRuleViewModel.ApplyDetectableDefaultLimit(_projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, component.BehaviorBindingId, StringComparison.Ordinal)));
        _markProjectChanged();
        _updateRunToolAvailability();
        _refreshDefinitionPresentation(component.Id);
        // spec5:696-702 [기본 스텝 자동 연결]: 꺼져 있으면 장치만 넣고, 켜져 있으면 장치 추가와 기본 스텝(C3)을 기록 한 건(Ctrl+Z 한 번)으로 묶는다.
        // 유닛 시퀀스가 비었거나 마지막 자동 생성 결과와 같으면 Commit의 자동 생성이 다시 만들고, 손댄 유닛은 기본 스텝 자리에 끼워 넣는다(디지털 I/O는 R5ZK1 · R5ZT4 자리).
        string? stepNotice = null;
        // spec5:763 드롭도 클릭 추가와 같은 기본 스텝 경로: 위치(worldX)와 무관하게 libraryAutoPlace만 본다(위 자리 규칙은 !worldX.HasValue로 드롭 위치를 지킨다).
        var autoUnitId = libraryAutoPlace && LibraryDefaultSteps.AutoConnect ? component.UnitId : null;
        var unitSequence = string.IsNullOrEmpty(autoUnitId) ? null : _projectAccessor().Sequences.FirstOrDefault(sequence => sequence.UnitId == autoUnitId);
        var menuAdd = equipmentMenu && autoUnitId is { } menuUnitId
            ? new EquipmentMenuAddState(menuUnitId, _history.CaptureCurrentState(refresh: true) with { SequenceJson = sequenceBefore },
                unitSequence?.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal))
            : null;
        bool namedFeed = menuAdd is not null && kind == LayoutComponentKind.FeedPosition && feedConveyorId is not null;
        bool generatorKind = LibraryDefaultSteps.IsGeneratorKind(component.Kind);
        bool untouched = unitSequence is not null && LibraryDefaultSteps.Untouched(_projectAccessor(), autoUnitId!);
        // R5J4: 생성 알림이 있으면 그 첫 줄 끝에 " · " 없이 문장만 이어 붙이고(CommitCore), 알림이 없으면 아래에서 별도 알림으로 보인다.
        _history.PendingNoticeSuffix = fixJigNotice;
        // spec5:354-361 장치 추가 대화상자의 "시퀀스 편집 위치": 고른 줄 뒤(맨 앞 포함)에 기본 스텝을 넣고 장치 추가와 기록 한 건(Ctrl+Z 한 번)으로 묶는다.
        // 자동 생성은 돌리지 않아 넣은 스텝이 덮어써지지 않는다. 유닛 시퀀스가 없거나 스텝이 없으면 위치 인자가 없는 추가와 같은 흐름이다.
        var positionSequence = stepPosition is null || string.IsNullOrEmpty(component.UnitId) ? null : _projectAccessor().Sequences.FirstOrDefault(sequence => sequence.UnitId == component.UnitId);
        if (stepPosition is { DeviceOnly: true }) _history.CommitDeviceOnly(before);
        else if (stepPosition is not null && positionSequence is { Steps.Count: > 0 })
        {
            var insertedSteps = StepInsertPositionList.InsertIntoSequence(_projectAccessor(), positionSequence, component, stepPosition);
            if (insertedSteps.Count == 0) CommitAddedDevice();
            else
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(component.Id);
                _history.CommitWithoutGeneration(before, sequenceBefore);
                stepNotice = Localized("Layout.Library.StepInserted", insertedSteps[0].Id, string.Join(" → ", insertedSteps.Select(step => step.Name)));
            }
        }
        else if (libraryAutoPlace && (!LibraryDefaultSteps.AutoConnect ||
            inspectionBelt is not null && !BeltPlacementViewModel.CanGenerate(targetProject, result.Layout!, inspectionBelt)))
            _history.CommitDeviceOnly(before);
        else if (paletteQuickAdd && autoUnitId is not null && component.Kind != LayoutComponentKind.MachineFrame
            && _projectAccessor().Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == autoUnitId) is { } paletteUnit)
        {
            if (paletteUnit.SequenceGeneration?.Enabled == true)
                _history.CommitPaletteGeneration(before, sequenceBefore, null, TowerBranchNotice, autoUnitId);
            else if (unitSequence?.Steps.Any(step => step.Action != SequenceStepAction.Complete) != true)
                _history.CommitPaletteGeneration(before, sequenceBefore, autoUnitId, TowerBranchNotice,
                    firstAxis: kind == LayoutComponentKind.LinearStage && unitSequence is null && paletteUnit.SequenceGeneration is null
                        && _projectAccessor().Sequences.Count == 0 && _projectAccessor().Stations is [{ Units.Count: 1 }]
                        && _layout.Definition?.Components.Count(item => item.Kind != LayoutComponentKind.MachineFrame) == 1 ? component : null);
            else
            {
                var choice = _history.ChoosePaletteSequenceEdit(autoUnitId, component.Name);
                if (choice == TouchedSequenceChoice.Regenerate)
                    _history.CommitPaletteGeneration(before, sequenceBefore, autoUnitId, TowerBranchNotice);
                else
                {
                    if (choice == TouchedSequenceChoice.AppendSteps)
                    {
                        LayoutAuthoringHistoryViewModel.AppendDefaultSteps(_projectAccessor(), autoUnitId, [component.Name], skipExistingFeed: true);
                        _markProjectChanged();
                        _refreshDefinitionPresentation(component.Id);
                    }
                    _history.CommitWithoutGeneration(before, sequenceBefore);
                }
            }
        }
        else if (unitSequence is not null && (namedFeed || !untouched && (generatorKind
            || component.Kind == LayoutComponentKind.Robot || component.Kind == LayoutComponentKind.DigitalIo && component.Preset != "tower")))
        {
            var oldIds = unitSequence.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            LayoutAuthoringHistoryViewModel.AppendDefaultSteps(_projectAccessor(), autoUnitId!, [component.Name],
                namedFeedPositionId: namedFeed ? component.Id : null);
            var added = unitSequence.Steps.Where(step => !oldIds.Contains(step.Id)).ToList();
            if (added.Count == 0) CommitAddedDevice();
            else
            {
                _markProjectChanged();
                _refreshDefinitionPresentation(component.Id);
                _history.CommitWithoutGeneration(before, sequenceBefore, menuAdd);
                stepNotice = Localized("Layout.Library.StepInserted", added[0].Id, string.Join(" → ", added.Select(step => step.Name)));
            }
        }
        else
        {
            var stepsBefore = unitSequence is null ? null : System.Text.Json.JsonSerializer.Serialize(unitSequence.Steps);
            CommitAddedDevice();
            if (untouched && generatorKind && System.Text.Json.JsonSerializer.Serialize(unitSequence!.Steps) != stepsBefore)
                stepNotice = Localized("Layout.Library.C3Regenerated", component.Name, unitSequence.Steps.Count(step => step.Action != SequenceStepAction.Complete)) // 단계 탭 스텝 수와 같게 끝 표식은 세지 않는다
                    + KeepNote(_history.LastGenerationOutcome?.Merges is { } merges && merges.TryGetValue(autoUnitId!, out var keep) ? keep : null) + TableNoBranchNote(autoUnitId!, unitSequence)
                    + (LibraryDefaultSteps.IsConfirmedUnused(_projectAccessor(), component) ? " · " + Localized("R5A2.NotUsed2", component.Name) : string.Empty);
        }

        // spec5 R5Z62: 생성기가 이 타워램프의 NG 갈래 적색 ON 스텝을 실제로 넣었을 때만 알린다(자동 생성이 꺼졌거나 판정 분기가 없으면 스텝이 없어 알림도 없다).
        stepNotice = TowerBranchNotice() ?? stepNotice;

        var addedStatus = avoidStatus ?? stepNotice ?? autoMountStatus ?? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.AddedStatus"), component.Name);
        // R5C0: 시퀀스 다시 만들기 알림이 떠 있으면 그 뒤에 붙는다.
        if (avoidStatus is not null && stepNotice is not null) addedStatus = stepNotice + " " + avoidStatus;
        if (alignStatus is not null) addedStatus += " " + alignStatus;
        // R5J4: 생성 알림(stepNotice 또는 CommitCore의 알림)이 있으면 그 줄 끝에, 없으면 별도 알림으로 보인다.
        if (fixJigNotice is not null)
        {
            if (stepNotice is not null || _history.NoticeSuffixApplied) addedStatus += " " + fixJigNotice;
            else _showActionNotice?.Invoke(fixJigNotice, null, null);
        }

        _setStatusMessage(armStatus is null ? addedStatus : addedStatus + " " + armStatus);
        _log("Layout", $"Added {component.Kind} '{component.Id}'");
        NoticeUnlinkedExit(component);
        if (conveyorNameNotice is not null) _showActionNotice?.Invoke(conveyorNameNotice, null, null);
        // spec5:780: 같은 추가의 다른 알림을 이 알림이 덮도록 추가 흐름의 맨 마지막에 띄운다.
        if (autoMountStatus is not null && component.MountedOnComponentId is not null && ShowCameraMountNotice is { } showMountNotice)
            showMountNotice(autoMountStatus, OpenVisionLanguageService.T("Layout.CameraMakeFixed"), () => TryMakeCameraFixed(component.Id),
                OpenVisionLanguageService.T("S1M.MountChange"), () => BeginMountPick(component.Id));
        else if (autoMountStatus is not null) _showActionNotice?.Invoke(autoMountStatus, OpenVisionLanguageService.T("S1M.MountChange"), () => BeginMountPick(component.Id));
        if (scanJig is { } pair)
        {
            var project = _projectAccessor();
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Vision.CardSumScanProduct"), OpenVisionLanguageService.T("S1M.MountChange"),
                () => TryMovePaletteScanSensor(project, pair.Camera, pair.Stage));
        }
        onAdded?.Invoke(component.Id);
        return true;

        void CommitAddedDevice()
        {
            if (menuAdd is not null)
                _history.CommitEquipmentMenuAdd(before, sequenceBefore, menuAdd, TowerBranchNotice);
            else if (component is { Kind: LayoutComponentKind.DigitalIo, Preset: "tower" })
                _history.CommitWithTowerNotice(before, TowerBranchNotice);
            else _history.Commit(before);
        }

        string? TowerBranchNotice() =>
            component is { Kind: LayoutComponentKind.DigitalIo, Preset: "tower" } && !string.IsNullOrEmpty(component.UnitId)
            && _projectAccessor().Sequences.FirstOrDefault(sequence => sequence.UnitId == component.UnitId)?.Steps
                .Any(step => step.Id == $"auto.ng.{component.Id}.red-on") == true
                ? Localized("R5Z62.TowerLampInserted") + " · " + Localized("R5Z62.TowerLampNotice")
                : null;
    }

    private (LayoutComponentDefinition Camera, LayoutComponentDefinition Stage)? TrySetPaletteScanJig(LayoutComponentDefinition added)
    {
        if (!OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable
            || added.Kind is not (LayoutComponentKind.Camera or LayoutComponentKind.LinearStage)
            || added.UnitId is not { Length: > 0 } unitId || _layout.Definition is not { } layout) return null;

        var project = _projectAccessor();
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        if (unit is null || unit.FixedJigAxisId is not null) return null;
        var parts = layout.Components.Where(part => part.UnitId == unitId).ToArray();
        if (parts.Any(part => part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage or LayoutComponentKind.Robot)
            || parts.Where(part => part.Kind == LayoutComponentKind.LinearStage).ToArray() is not [var stage]
            || parts.Where(part => part.Kind == LayoutComponentKind.Camera).ToArray() is not [var camera]
            || stage.BehaviorBindingId is not { } axisId || project.Axes.FirstOrDefault(item => item.Id == axisId) is not { } axis
            || project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId) is not { Camera: { } definition } cameraDevice
            || (camera.Preset != "cam-line" && definition.NumericalInput?.InputKind != NumericalCameraInputKind.HeightMap3D)
            || added == stage && (camera.MountedOnComponentId is not null || definition.Geometry?.AxisId is not null
                || definition.NumericalInput?.AxisId is not null)
            || (definition.ScanLength ?? LayoutComponentPresetCatalog.Find("cam-line")?.ScanLength) is not > 0)
            return null;

        definition.ScanLength ??= LayoutComponentPresetCatalog.Find("cam-line")!.ScanLength;
        double scanLength = definition.ScanLength!.Value;
        var origin = stage.Transform;
        var direction = LayoutMountResolver.StageDirection(origin.RotationDegrees);
        var centerY = definition.Geometry?.CenterY ?? camera.Transform.Y;
        double scanEnd = direction.X * (camera.Transform.X - origin.X) + direction.Y * (centerY - origin.Y);
        if (axis.SoftLimitMin is { } minimum && axis.SoftLimitMax is { } maximum && maximum - minimum >= scanLength)
        {
            // When the camera was placed beyond the carriage travel, leave room to finish a full scan inside the limits.
            if (scanEnd <= minimum) scanEnd = minimum + scanLength;
            else if (scanEnd >= maximum) scanEnd = maximum - scanLength;
        }
        double x = origin.X + direction.X * scanEnd;
        double y = origin.Y + direction.Y * scanEnd;
        camera.MountedOnComponentId = null;
        new LayoutComponentPlacementService().Place(project, layout, camera, x, y, snapToGrid: false);
        SetGeometry(cameraDevice, null, 0, y);
        if (definition.NumericalInput is { } numerical) definition.NumericalInput = numerical with { AxisId = null };
        (unit.FixedProductX, unit.FixedProductY) = (0, 0);
        unit.FixedJigEnabled = true;
        unit.FixedJigAxisId = axisId;
        return (camera, stage);
    }

    private void TryMovePaletteScanSensor(MachineProjectDocument project, LayoutComponentDefinition camera, LayoutComponentDefinition stage)
    {
        if (!_isSceneEditable() || _isApplyingProject() || !ReferenceEquals(project, _projectAccessor())
            || _layout.Definition?.Components is not { } parts || !parts.Contains(camera) || !parts.Contains(stage)
            || camera.UnitId is not { Length: > 0 } unitId || stage.UnitId != unitId
            || parts.Count(part => part.UnitId == unitId && part.Kind == LayoutComponentKind.LinearStage) != 1
            || parts.Any(part => part.UnitId == unitId && part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage or LayoutComponentKind.Robot)
            || stage.BehaviorBindingId is not { } axisId || project.Axes.All(axis => axis.Id != axisId)
            || project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId) is not { FixedJigEnabled: true } unit
            || unit.FixedJigAxisId != axisId || camera.MountedOnComponentId is not null
            || project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId) is not { Camera.ScanLength: > 0 } cameraDevice)
            return;

        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        camera.MountedOnComponentId = stage.Id;
        SetGeometry(cameraDevice, axisId, 60);
        if (cameraDevice.Camera!.NumericalInput is { } numerical) cameraDevice.Camera.NumericalInput = numerical with { AxisId = axisId };
        unit.FixedProductX = stage.Transform.X + (unit.FixedProductX ?? 0);
        unit.FixedProductY = stage.Transform.Y + (unit.FixedProductY ?? 0);
        UnitSequenceGenerationWorkflow.WriteFixedJig(project, unitId, true, null);
        _markProjectChanged();
        _refreshDefinitionPresentation(camera.Id);
        _history.Commit(before, sequenceBefore);
    }

    /// <summary>
    /// 자동 장착 알림의 [고정으로]: 축에 장착된 카메라를 지금 보는 자리(축 원점 기준 월드 X · Y)에 고정으로 바꾸는 편집 1건.
    /// 장착 해제 · 자리 · 시야 축 · 자동 생성이 켜진 유닛의 시퀀스 다시 만들기를 기록 한 건에 담아 Ctrl+Z 한 번에 장착 상태로 돌아간다.
    /// 편집할 수 없거나, 누르기 전에 카메라가 없어졌거나 이미 고정이면 바꾸지 않고 알린 뒤 false.
    /// </summary>
    internal bool TryMakeCameraFixed(string cameraId)
    {
        if (!_isSceneEditable() || _isApplyingProject())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }
        var project = _projectAccessor();
        if (_layout.Definition is not { } layout
            || layout.Components.FirstOrDefault(item => item.Id == cameraId) is not { Kind: LayoutComponentKind.Camera, MountedOnComponentId: not null } camera
            || project.Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal)) is not { Camera: { } definition } device)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Layout.CameraMakeFixedStale"), null, null);
            return false;
        }

        var before = _history.CaptureCurrentState(refresh: true);
        var sequenceBefore = _history.CaptureSequences();
        // 장착을 풀면 런타임은 카메라 X를 transform.X로, Y를 CenterY로 읽는다. 풀기 전에 보던 자리를 그대로 넣어 장면에서 카메라가 뛰지 않게 한다.
        var world = LayoutMountResolver.ResolveCameraPosition(layout.Components, LayoutMountResolver.AxisPositions(project.Axes, []), camera, definition, camera.Transform.X);
        camera.MountedOnComponentId = null;
        new LayoutComponentPlacementService().Place(project, layout, camera, world.X, camera.Transform.Y, snapToGrid: false);
        SetGeometry(device, null, 0, world.Y);
        if (definition.NumericalInput is { } numerical) definition.NumericalInput = numerical with { AxisId = null };
        _markProjectChanged();
        _refreshDefinitionPresentation(camera.Id);
        var status = Localized("Layout.CameraMadeFixedStatus", camera.Name);
        _history.Commit(before, sequenceBefore, noticeAfterCommit: () => status);
        _setStatusMessage(status);
        _log("Layout", $"Camera '{camera.Id}' unmounted to fixed");
        return true;
    }

    // spec5:780 [바꾸기]: 그 카메라를 고르고 "장착 축" 장면 고르기를 시작한다. 단추를 누를 때 이미 없어졌거나 편집할 수 없으면 아무것도 하지 않는다.
    private void BeginMountPick(string componentId)
    {
        if (!_isSceneEditable() || _isApplyingProject() || _layout.Definition?.Components.Any(item => item.Id == componentId) != true) return;
        _layout.Select(componentId);
        _layout.SelectedComponentEditor?.PickCommand.Execute("mount");
    }

    // spec5:698 c3KeepNote(시안 21575): 셋 다 0이면 빈 문자열, 아니면 0인 조각도 빼지 않는다(손으로 넣은 스텝은 항상, 새 시퀀스와 같아 뺀 것만 0이면 뺀다).
    // 기준선이 없으면 "직접 고친 값 n곳" 대신 "기존 값 유지". keep은 HistoryViewModel.LastGenerationOutcome.Merges의 그 유닛 항목(생성을 안 돌렸으면 null).
    internal static string KeepNote(UnitMergeKeep? keep)
    {
        if (keep is null || keep.Edits + keep.Manual + keep.Dropped == 0) return string.Empty;
        return " · " + (keep.HadBaseline ? Localized("Layout.Library.C3Keep.Edits", keep.Edits) : Localized("Layout.Library.C3Keep.Values"))
            + " · " + Localized("Layout.Library.C3Keep.Manual", keep.Manual)
            + (keep.Dropped > 0 ? " · " + Localized("R5ZL1.Dropped", keep.Dropped) : string.Empty);
    }

    // spec5 C3_TBL_NOTE(시안 c3TableNoBranch): 회전 테이블 유닛에 카메라가 있는데 NG를 받을 배출 위치가 없어 판정 분기가 만들어지지 않았을 때.
    // 생성기(UnitSequenceGenerator.BuildIndexTable)는 NG 배출 위치(route NG) · OK 배출 위치 · 카메라 · 로봇 투입 칸이 모두 있어야 분기를 만든다. 그래서 NG 배출 위치가 있는 유닛은 이 안내에서 뺀다.
    private string TableNoBranchNote(string unitId, OpenVisionLab.Machine.Core.Sequences.SequenceDefinition sequence)
    {
        var project = _projectAccessor();
        var parts = project.Layouts.SelectMany(layout => layout.Components).Where(item => item.UnitId == unitId).ToList();
        bool table = parts.Any(item => item.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == item.Id));
        bool camera = parts.Any(item => item.Kind == LayoutComponentKind.Camera);
        bool ngExit = parts.Any(item => item.Kind == LayoutComponentKind.ExitPosition && item.MaterialRoute == "NG");
        return table && camera && !ngExit && sequence.Steps.All(step => step.Action != OpenVisionLab.Machine.Core.Sequences.SequenceStepAction.BranchInspection)
            ? " · " + Localized("Layout.Library.C3TableNoBranch") : string.Empty;
    }

    // R5C0 · R5D8 알림: "새 … X 534 mm에 놓았습니다 · CV-01 길이 600 → 660 mm · EX-01 60 mm 옮김 (Ctrl+Z로 되돌리기)".
    private static string AvoidanceStatus(string key, LibraryAutoPlacement.Avoidance avoidance)
    {
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), avoidance.X);
        if (avoidance.Stretch is { } stretch)
        {
            text += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5C0.BeltStretched"), stretch.ConveyorName, stretch.From, stretch.To);
            if (stretch.ExitName is not null)
                text += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5C0.Moved"), stretch.ExitName, stretch.ExitShift);
        }

        return text + " " + OpenVisionLanguageService.T("R5C0.Undo");
    }

    // spec5:368 R5B2 · 1795 R5ZM0: 넣은 배출 위치가 시퀀스를 다시 만든 뒤에도 어느 스텝 대상에도 없으면 알림 + [OK 배출에 연결](NG 경로면 [NG 배출에 연결]).
    // 알림 단추가 하나뿐이라 [장치 지우기]는 이 알림에서 빠진다(R5ZN4). 단추를 누를 때 그 부품이 이미 없으면 아무것도 하지 않는다.
    private void NoticeUnlinkedExit(LayoutComponentDefinition component)
    {
        if (_showActionNotice is null || component.Kind != LayoutComponentKind.ExitPosition || _layout.Definition is not { } layout) return;
        var project = _projectAccessor();
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == component.UnitId);
        if (unit?.SequenceGeneration?.Enabled != true || _authoringService.GetRemovalImpacts(project, [component.Id]).Count > 0
            || PickedByUnitEject(project, layout, unit.Id, component)) return;
        var route = component.MaterialRoute is "OK" or "NG" ? component.MaterialRoute : null; // "auto" 같은 내부 값은 문구에 내지 않는다
        var other = route is null ? null : layout.Components.FirstOrDefault(item => item.Kind == LayoutComponentKind.ExitPosition && item.Id != component.Id && item.UnitId == component.UnitId && item.MaterialRoute == route);
        // 부품 ID는 문구에 넣지 않는다(사용자 지시 2026-12-03). "이름: …" 형식이라 이름 끝 받침에 따른 조사도 고르지 않아도 된다.
        var text = other is null
            ? Localized("R5B2.NotLinked", component.Name)
            : Localized("R5B2.NotLinkedReason", component.Name, route!, other.Name);
        _showActionNotice(text, OpenVisionLanguageService.T(LinkLabelKey(component.MaterialRoute)), () =>
        {
            if (layout.Components.Contains(component) && ReferenceEquals(_layout.Definition, layout)) TryLinkExit(component);
        });
    }

    // 유닛을 대상으로 한 배출 스텝(생성기가 배출 위치 ID 규칙이 아닐 때 만든다)은 실행 때 판정 경로가 같은 첫 배출 위치,
    // 없으면 첫 auto · COMMON 배출 위치로 나간다(UnitMaterialFlowRuntime). 그 자리가 이 배출 위치면 연결된 것으로 본다.
    // 예전에는 배출 위치 ID를 가리키는 스텝만 보아, 라인 형태 [컨베이어 라인]이 만든 유닛 대상 배출에도 "연결되지 않았습니다"가 떴다.
    private static bool PickedByUnitEject(MachineProjectDocument project, MachineLayoutDefinition layout, string unitId, LayoutComponentDefinition exit)
    {
        var exits = layout.Components.Where(item => item.Kind == LayoutComponentKind.ExitPosition && item.UnitId == unitId).ToList();
        foreach (var step in project.Sequences.Where(sequence => sequence.UnitId == unitId).SelectMany(sequence => sequence.Steps)
                     .Where(step => step is { Action: SequenceStepAction.EjectUnitWorkpiece } && step.TargetId == unitId))
        {
            string[] verdicts = step.Parameter is "OK" or "NG" ? [step.Parameter] : ["OK", "NG"];
            if (verdicts.Any(verdict => (exits.FirstOrDefault(item => item.MaterialRoute == verdict)
                    ?? exits.FirstOrDefault(item => item.MaterialRoute is "auto" or "COMMON")) == exit)) return true;
        }
        return false;
    }

    // route가 "NG"면 NG 배출, 그 밖(OK · auto · COMMON · 없음)은 OK 배출로 연결한다.
    internal static string LinkLabelKey(string? route) => route == "NG" ? "R5ZM0.Fix.LinkNg" : "R5ZM0.Fix.LinkOk";

    // R5ZM0 [OK/NG 배출에 연결]: 라이브러리 추가의 기본 스텝 연결(AppendDefaultSteps)을 그 배출 위치에 한 번 돌린다. 편집 1건 · 실행 취소 1건(자동 재생성은 돌리지 않아 붙인 스텝이 덮어써지지 않는다).
    // 스텝이 하나도 안 생기면 아무것도 바꾸지 않고 알림만 낸다.
    internal bool TryLinkExit(LayoutComponentDefinition component)
    {
        if (!_isSceneEditable() || _isApplyingProject())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }

        var project = _projectAccessor();
        var sequence = string.IsNullOrEmpty(component.UnitId) ? null : project.Sequences.FirstOrDefault(item => item.UnitId == component.UnitId);
        var before = _history.CaptureCurrentState(refresh: true);
        var sequenceBefore = _history.CaptureSequences();
        var oldIds = sequence?.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        // R5ZM1 [OK 배출에 연결]: ① 같은 경로의 다른 배출 위치로 가는 배출 스텝이 있으면 그 스텝을 옮긴다 ② 판정 분기가 있으면 그 경로 맨 앞에 끼운다 ③ 그 밖에는 기본 자리(AppendDefaultSteps).
        var retargeted = sequence is null ? null : RetargetEject(project, sequence, component);
        // R5ZW1: 카메라도 판정 분기도 없는 유닛에는 배출 스텝을 넣지 않고 알림 + [카메라 넣기](R5ZR1 · 안내 단추와 같은 TryAdd 길). 바뀐 것이 없어 기록을 남기지 않는다.
        if (retargeted is null && sequence is not null && LacksCameraAndBranch(project, sequence, component.UnitId!))
        {
            var unitId = component.UnitId!;
            var linkedSequence = sequence!;
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("R5ZW1.NoCamera"), OpenVisionLanguageService.T("R5V11.Fix.Camera"), () =>
            {
                // 누르는 사이 카메라가 들어갔으면 두 번 넣지 않는다.
                if (LacksCameraAndBranch(_projectAccessor(), linkedSequence, unitId)) TryAdd(true, LayoutComponentKind.Camera, libraryAutoPlace: true, unitId: unitId);
            });
            return false;
        }

        if (retargeted is null && sequence is not null && !TryInsertEjectInBranch(project, sequence, component))
            LayoutAuthoringHistoryViewModel.AppendDefaultSteps(project, component.UnitId!, [component.Name]);
        var added = sequence?.Steps.Where(step => !oldIds.Contains(step.Id)).ToList() ?? [];
        if (retargeted is null && added.Count == 0)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("R5ZM0.LinkNone"), null, null);
            return false;
        }

        _markProjectChanged();
        _refreshDefinitionPresentation(component.Id);
        _history.CommitWithoutGeneration(before, sequenceBefore);
        var notice = retargeted is { } moved
            ? Localized("R5ZM1.Relinked", moved.OldName, component.Name, moved.Step.Id)
            : Localized("Layout.Library.StepInserted", added[0].Id, string.Join(" → ", added.Select(step => step.Name)));
        _setStatusMessage(notice);
        _showActionNotice?.Invoke(notice, null, null);
        return true;
    }

    internal static bool LacksCameraAndBranch(MachineProjectDocument project, SequenceDefinition sequence, string unitId) =>
        !project.Layouts.SelectMany(layout => layout.Components).Any(item => item.UnitId == unitId && item.Kind == LayoutComponentKind.Camera)
        && sequence.Steps.All(step => step.Action != SequenceStepAction.BranchInspection);

    // 같은 경로의 다른 배출 위치로 가는 배출 스텝의 대상을 이 배출 위치로 바꾼다. 이전 배출 위치는 쓰이지 않게 되어 점검에 나온다(의도).
    // OK · NG 경로만 대상이다(auto · 경로 없음은 어느 배출 위치와 같은 경로인지 알 수 없다).
    private static (SequenceStepDefinition Step, string OldName)? RetargetEject(MachineProjectDocument project, SequenceDefinition sequence, LayoutComponentDefinition component)
    {
        if (component.MaterialRoute is not ("OK" or "NG")) return null;
        var others = project.Layouts.SelectMany(layout => layout.Components)
            .Where(item => item.Kind == LayoutComponentKind.ExitPosition && item.Id != component.Id && item.UnitId == component.UnitId && item.MaterialRoute == component.MaterialRoute).ToList();
        var step = sequence.Steps.FirstOrDefault(item => item.Action == SequenceStepAction.EjectUnitWorkpiece && item.Parameter == component.MaterialRoute && others.Any(other => other.Id == item.TargetId));
        if (step is null) return null;
        var old = others.First(other => other.Id == step.TargetId);
        var role = component.MaterialRoute == "NG" ? "eject-ng" : "eject-ok";
        // 이름이 생성기가 붙인 이름 그대로일 때만 새 배출 위치 이름으로 바꾼다(손으로 고친 이름은 둔다).
        if (step.Name == UnitSequenceGenerationWorkflow.StepName(role, old.Name)) step.Name = UnitSequenceGenerationWorkflow.StepName(role, component.Name);
        step.TargetId = component.Id;
        return (step, old.Name);
    }

    // 판정 분기가 있으면 이 배출 위치의 경로(OK = NextStepId, NG = FailureStepId) 맨 앞에 배출 스텝을 끼운다(TryInsertIo와 같은 연결). 분기 · 경로 · 스텝을 못 만들면 false.
    private static bool TryInsertEjectInBranch(MachineProjectDocument project, SequenceDefinition sequence, LayoutComponentDefinition component)
    {
        if (component.MaterialRoute is not ("OK" or "NG")) return false;
        var steps = sequence.Steps;
        var branch = steps.LastOrDefault(step => step.Action == SequenceStepAction.BranchInspection);
        var first = branch is null ? null : steps.FirstOrDefault(step => step.Id == (component.MaterialRoute == "OK" ? branch.NextStepId : branch.FailureStepId));
        var eject = first is null ? null : LibraryDefaultSteps.BuildKindSteps(project, sequence, component).FirstOrDefault();
        if (branch is null || first is null || eject is null) return false;
        eject.Name = UnitSequenceGenerationWorkflow.StepName(component.MaterialRoute == "NG" ? "eject-ng" : "eject-ok", component.Name);
        eject.NextStepId = first.Id;
        if (component.MaterialRoute == "OK") branch.NextStepId = eject.Id;
        else branch.FailureStepId = eject.Id;
        steps.Insert(steps.IndexOf(first), eject);
        return true;
    }

    // spec5 R5J4: 컨베이어 · 회전 테이블을 넣으면 그 유닛의 고정 지그 제품(FIX)을 끈다. 켜져 있던 경우에만 끄고 알림 문장을 돌려준다.
    private string? TurnOffFixedJig(LayoutComponentDefinition component)
    {
        if (component.Kind is not (LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage) || string.IsNullOrEmpty(component.UnitId)) return null;
        var unit = _projectAccessor().Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == component.UnitId);
        if (unit?.FixedJigEnabled != true) return null;
        unit.FixedJigEnabled = false;
        return OpenVisionLanguageService.T("R5J4.FixOff");
    }

    // spec5 R5J4 괄호: 카메라를 넣은 유닛에 컨베이어도 회전 테이블도 없고 FIX가 켜져 있지 않으면 켠다. 켠 경우에만 알림 문장을 돌려준다(이미 켜짐 · 컨베이어 · 테이블 있음 = 아무것도 안 함).
    private string? TurnOnFixedJig(LayoutComponentDefinition component)
    {
        if (component.Kind != LayoutComponentKind.Camera || string.IsNullOrEmpty(component.UnitId)) return null;
        var project = _projectAccessor();
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == component.UnitId);
        if (unit is null || unit.FixedJigEnabled == true) return null;
        if (project.Layouts.SelectMany(layout => layout.Components).Any(part => part.UnitId == unit.Id && part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage)) return null;
        unit.FixedJigEnabled = true;
        return OpenVisionLanguageService.T("R5J4.FixOn", "고정 지그 제품(FIX)을 켰습니다 — [유닛 설정]에서 끌 수 있습니다", "Turned on the fixed jig product (FIX) — you can turn it off in [Unit settings]");
    }

    // R5ZM1: 투입 위치를 테이블 밖에 넣는 거리 = 원판 반경 + 120 mm. 생성기의 트레이 자리(UnitSequenceGenerator.TrayGap, R5ZG4)와 같은 값이다(생성기 상수는 private라 여기에 둔다).
    private const double FeedOutsideMargin = 120;
    private const double FeedInsideMargin = 40; // 생성기가 투입 위치를 테이블 안으로 보는 경계(반경 + 40 mm 이하)

    // R5ZM1 [투입 위치를 테이블 밖에 넣기]: 투입 위치가 있으면 같은 방향으로 가장자리 + 120 mm에 옮기고(이미 밖이면 알림만, 기록 없음), 없으면 +X 방향에 새로 넣는다.
    // 옮기면 Commit이 자동 생성이 켜진 유닛의 시퀀스를 같은 기록에서 다시 만든다(Ctrl+Z 한 번).
    private bool TryPlaceFeedOutside(string unitId)
    {
        var project = _projectAccessor();
        var parts = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).ToList();
        var stage = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));
        var table = stage is null ? null : project.Devices.Select(device => device.IndexTable).First(item => item?.RotaryStageComponentId == stage.Id);
        if (stage is null || table is null) return false;
        // 생성기는 첫 투입 위치만 쓴다. 투입 위치가 없으면 각도를 0도(+X)로 본다.
        var feed = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition);
        if (feed is null)
            return TryAdd(LayoutComponentKind.FeedPosition, stage.Transform.X + table.Radius + FeedOutsideMargin, stage.Transform.Y, unitId: unitId);

        if (!_isSceneEditable() || _isApplyingProject())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }

        var dx = feed.Transform.X - stage.Transform.X;
        var dy = feed.Transform.Y - stage.Transform.Y;
        if (Math.Sqrt(dx * dx + dy * dy) > table.Radius + FeedInsideMargin)
        {
            var already = OpenVisionLanguageService.T("R5ZM1.FeedAlreadyOutside");
            _setStatusMessage(already);
            _showActionNotice?.Invoke(already, null, null);
            return false;
        }

        var angle = Math.Atan2(dy, dx);
        var x = Math.Round(stage.Transform.X + (table.Radius + FeedOutsideMargin) * Math.Cos(angle), 1);
        var y = Math.Round(stage.Transform.Y + (table.Radius + FeedOutsideMargin) * Math.Sin(angle), 1);
        var layout = project.Layouts.First(item => item.Components.Contains(feed));
        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        new LayoutComponentPlacementService().Place(project, layout, feed, x, y, snapToGrid: false);
        _markProjectChanged();
        _refreshDefinitionPresentation(feed.Id);
        _history.Commit(before, sequenceBefore);
        // 자동 생성이 알림을 냈으면 그 알림(상태 줄)을 덮지 않는다.
        if (_history.LastGenerationOutcome is not { Notices.Count: > 0 })
            _setStatusMessage(Localized("R5ZM1.FeedMoved", feed.Name, x, y));
        _log("Layout", $"Moved FeedPosition '{feed.Id}' outside the table ({x}, {y})");
        return true;
    }

    // R5Z61 · R6B10 [카메라 위치 X를 n mm로]: 시야 밖 카메라의 X(와 제품 자리 Y가 시야 세로 밖이면 시야 중심 Y)를 제품 자리가 시야 안에 오는 값으로 옮기는 편집 1건(Ctrl+Z 한 번).
    // 누른 사이 상태가 바뀌었을 수 있어 값은 지금 프로젝트로 다시 계산한다. 옮기면 Commit이 자동 생성이 켜진 유닛의 시퀀스를 같은 기록에서 다시 만든다.
    private bool TryFixCameraView(string unitId, string cameraId)
    {
        if (!_isSceneEditable() || _isApplyingProject())
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("Shell.EditLockedToast"), null, null);
            return false;
        }

        var project = _projectAccessor();
        var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(part => part.Id == cameraId));
        var camera = layout?.Components.First(part => part.Id == cameraId);
        if (layout is null || camera is null || UnitSequenceGenerationWorkflow.CameraViewFix(project, unitId, cameraId) is not { } plan)
        {
            _showActionNotice?.Invoke(OpenVisionLanguageService.T("R6B10.CameraViewGone", "카메라 위치를 고칠 수 없습니다 — 카메라가 바뀌었거나 축에 장착돼 있습니다", "Cannot fix the camera position — the camera changed or is mounted on an axis"), null, null);
            return false;
        }

        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        if (!plan.YOnly) new LayoutComponentPlacementService().Place(project, layout, camera, plan.NewX, camera.Transform.Y, snapToGrid: false);
        if (plan.NewCenterY is { } centerY && project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId)?.Camera is { Geometry: { } geometry } cameraDevice)
            cameraDevice.Geometry = geometry with { CenterY = centerY };
        _markProjectChanged();
        _refreshDefinitionPresentation(camera.Id);
        _history.Commit(before, sequenceBefore);
        _log("Layout", $"Moved camera '{camera.Id}' so the fixed product spot is in view (X {plan.NewX}, view center Y {plan.NewCenterY})");
        return true;
    }

    /// <summary>R5ZM0 고칠 단추 실행: 알림이 가리킨 유닛에 부품 하나를 넣는 편집 1건(TryAdd의 확정과 자동 시퀀스 생성 · Ctrl+Z 한 번). 넣지 못하면 false.
    /// 시안은 이 단추가 라이브러리 클릭과 같은 길이라, 자리도 라이브러리 클릭과 같은 벨트 기준(useConveyorLeadingEdge)으로 정한다.</summary>
    internal bool TryAddGuidanceFix(UnitGuidanceFix fix)
    {
        switch (fix.Kind)
        {
            case UnitGuidanceFixKind.Camera:
                return TryAdd(true, LayoutComponentKind.Camera, libraryAutoPlace: true, unitId: fix.UnitId);
            case UnitGuidanceFixKind.NgExit:
                return TryAdd(true, LayoutComponentKind.ExitPosition, libraryAutoPlace: true, unitId: fix.UnitId, materialRoute: "NG", cardDefaultName: true);
            case UnitGuidanceFixKind.FeedOutside:
                return !string.IsNullOrEmpty(fix.UnitId) && TryPlaceFeedOutside(fix.UnitId);
            case UnitGuidanceFixKind.CameraView:
                return fix.View is not null && TryFixCameraView(fix.UnitId, fix.View.CameraId);
            case UnitGuidanceFixKind.CameraMountEnd:
                return fix.MountAxisId is not null && fix.MountCameraId is not null
                    && TryMountCameraOnEndAxis(fix.UnitId, fix.MountAxisId, fix.MountCameraId);
            default:
                return false;
        }
    }

    internal bool TryRepairScanCarrier(string cameraId, string stageId, bool mountJig)
    {
        if (!_isSceneEditable() || _isApplyingProject()) return false;
        var project = _projectAccessor();
        var code = mountJig ? "MountScanJig" : "MountScanCamera";
        if (!RunCheckItemBuilder.Build(project).Any(item => item.Code == "Camera.ScanNoConveyorUnderView"
            && item.Target.Id == cameraId && item.Fixes.Any(fix => fix.Code == code && fix.Value == stageId))
            || _layout.Definition?.Components is not { } parts
            || parts.FirstOrDefault(part => part.Id == cameraId) is not { UnitId: { } unitId } camera
            || parts.FirstOrDefault(part => part.Id == stageId && part.UnitId == unitId)?.BehaviorBindingId is not { } axisId
            || project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId)?.Camera is not { Geometry: { } geometry } definition)
            return false;

        if (mountJig)
        {
            var store = new ProjectDocumentStore();
            var preview = store.Load(store.Serialize(project));
            UnitSequenceGenerationWorkflow.WriteFixedJig(preview, unitId, true, axisId);
            UnitSequenceGenerationWorkflow.Apply(preview, unitId, other => other != unitId);
            if (RunCheckItemBuilder.Build(preview).Any(item => item.Code == "Camera.ScanNoConveyorUnderView" && item.Target.Id == cameraId))
                return false;
        }

        var before = _history.CaptureCurrentState(refresh: true);
        var sequenceBefore = _history.CaptureSequences();
        if (mountJig)
        {
            var notice = UnitSequenceGenerationWorkflow.WriteFixedJig(project, unitId, true, axisId);
            _history.Commit(before, sequenceBefore, () => UnitSequenceGenerationWorkflow.Apply(project, unitId, other => other != unitId),
                () => notice);
        }
        else
        {
            camera.MountedOnComponentId = stageId;
            definition.Geometry = geometry with { AxisId = axisId };
            if (definition.NumericalInput is { } numerical) definition.NumericalInput = numerical with { AxisId = axisId };
            _history.CommitWithoutGeneration(before, sequenceBefore);
        }
        _markProjectChanged();
        _refreshDefinitionPresentation(cameraId);
        return true;
    }

    private bool TryMountCameraOnEndAxis(string unitId, string axisId, string expectedCameraId)
    {
        if (!_isSceneEditable() || _isApplyingProject()) return false;
        var project = _projectAccessor();
        var parts = _layout.Definition?.Components;
        var axis = parts?.FirstOrDefault(part => part.Id == axisId && part.UnitId == unitId);
        if (parts is null || axis is null || project.Axes.All(item => item.Id != axis.BehaviorBindingId)
            || UnitSequenceGenerator.CameraMountRepairCandidate(parts, axis) is not { } camera || camera.Id != expectedCameraId
            || project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId)?.Camera is not { Geometry: { } geometry } cameraDefinition
            || !UnitSequenceGenerator.Generate(project, unitId).UnusedComponents.Any(unused => unused.ComponentId == axisId)) return false;

        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        camera.MountedOnComponentId = axis.Id;
        cameraDefinition.Geometry = geometry with { AxisId = axis.BehaviorBindingId };
        if (cameraDefinition.NumericalInput is { } numerical) cameraDefinition.NumericalInput = numerical with { AxisId = axis.BehaviorBindingId };
        _markProjectChanged();
        _refreshDefinitionPresentation(camera.Id);
        _history.Commit(before, sequenceBefore,
            () => UnitSequenceGenerationWorkflow.Apply(project, unitId, other => other != unitId));
        return true;
    }

    private static string Localized(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);

    // spec5:721: 라이브러리 단추 · 대화상자로 넣은 카메라는 같은 유닛의 축을 레시피(배치 목록) 순서로 보아 카메라가 없는 첫 축에 장착(오프셋 60)한다.
    // 모두 차 있으면 고정으로 넣는다(컨베이어 X + 300). 축이 없으면 null을 돌려 기존 알림을 쓴다. 유닛이 선택되지 않았으면 배치 전체를 본다.
    private void MoveCameraOntoStackedAxis(IReadOnlyList<LayoutComponentDefinition> components, LayoutComponentDefinition lower, LayoutComponentDefinition upper)
    {
        var camera = components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Camera && string.Equals(item.UnitId, upper.UnitId, StringComparison.Ordinal)
            && string.Equals(item.MountedOnComponentId, lower.Id, StringComparison.Ordinal));
        if (camera is null) return;
        camera.MountedOnComponentId = upper.Id;
        var device = _projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
        if (device?.Camera?.Geometry is { } geometry) device.Camera.Geometry = geometry with { AxisId = upper.BehaviorBindingId };
    }

    private string? ApplyCameraAutoMount(LayoutComponentDefinition camera, double? dropCenterY = null)
    {
        var unitId = _selectedUnitIdProvider();
        var components = _layout.Definition?.Components;
        if (components is null) return null;
        bool InUnit(LayoutComponentDefinition item) => unitId is null || string.Equals(item.UnitId, unitId, StringComparison.Ordinal);
        var stages = components.Where(item => item.Kind == LayoutComponentKind.LinearStage && InUnit(item)).ToArray();
        if (stages.Length == 0) return null;

        var device = _projectAccessor().Devices.FirstOrDefault(item => string.Equals(item.Id, camera.BehaviorBindingId, StringComparison.Ordinal));
        var occupied = components
            .Where(item => item.Kind == LayoutComponentKind.Camera && !ReferenceEquals(item, camera) && item.MountedOnComponentId is not null)
            .Select(item => item.MountedOnComponentId)
            .ToHashSet(StringComparer.Ordinal);
        var stage = stages.FirstOrDefault(item => !occupied.Contains(item.Id));
        if (stage is not null)
        {
            // spec5 R5Q0b ①: A축 위에 같은 유닛의 축이 (여러 단) 얹혀 있으면 카메라도 축도 안 얹힌 끝 축으로 장착을 바꾼다(offX 60 그대로).
            stage = ChainEndStage(components, stage, camera) ?? stage;
            camera.MountedOnComponentId = stage.Id;
            SetGeometry(device, stage.BehaviorBindingId, LibraryAutoPlacement.CameraMountOffset, dropCenterY);
            return OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.CameraMountedStatus"), camera.Name, stage.Name));
        }

        // 선택한 축 때문에 공장이 이미 장착했을 수 있으므로 고정 배치에서는 장착을 푼다.
        if (camera.MountedOnComponentId is not null || dropCenterY is not null)
        {
            camera.MountedOnComponentId = null;
            SetGeometry(device, null, 0, dropCenterY);
        }
        // 드롭이면 고정 카메라 X는 놓은 자리 그대로 둔다(컨베이어 기준 X로 옮기지 않는다).
        if (dropCenterY is null && components.FirstOrDefault(item => item.Kind == LayoutComponentKind.Conveyor && InUnit(item)) is { } conveyor)
        {
            camera.Transform.X = conveyor.Transform.X + 300;
            if (device is not null) device.MountPosition = device.MountPosition with { X = camera.Transform.X };
        }
        return OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.CameraFixedStatus"), camera.Name));
    }

    // spec5 R5Q0b ①: start 위에 직접 · 여러 단으로 얹힌 같은 유닛 축 중 배치 목록 순서로 첫 끝 축(위에 축 · 카메라가 없는 축). 얹힌 축이 없으면 null.
    internal static LayoutComponentDefinition? ChainEndStage(IReadOnlyList<LayoutComponentDefinition> components, LayoutComponentDefinition start, LayoutComponentDefinition camera) =>
        UnitSequenceGenerator.FindCameraMountEnd(components, start, camera);

    internal static void PlaceInspectionDevice(MachineProjectDocument project, MachineLayoutDefinition layout,
        LayoutComponentDefinition part, LayoutComponentDefinition belt)
    {
        var device = project.Devices.First(item => item.Id == part.BehaviorBindingId);
        double y = belt.Transform.Y;
        if (part.Kind == LayoutComponentKind.DigitalSensor)
        {
            device.Sensor!.DetectionCenterY = y;
            part.Size.Height = belt.Size.Height;
            y += belt.Size.Height / 2 + 12;
        }
        else
        {
            part.MountedOnComponentId = null;
            SetGeometry(device, null, 0, y);
        }
        new LayoutComponentPlacementService().Place(project, layout, part, belt.Transform.X, y, snapToGrid: false);
    }

    private static void SetGeometry(DeviceDefinition? device, string? axisId, double offsetX, double? centerY = null)
    {
        if (device is null) return;
        device.Camera ??= new VirtualCameraDefinition();
        var input = device.Camera.NumericalInput;
        var geometry = (device.Camera.Geometry ?? new CameraGeometryDefinition(input?.FieldOfView ?? 120, input?.FieldOfViewHeight ?? input?.FieldOfView ?? 120, device.Camera.SingleImageSource?.Width ?? 128, device.Camera.SingleImageSource?.Height ?? 128, null, 0, 0)) with { AxisId = axisId, OffsetX = offsetX };
        device.Camera.Geometry = centerY is { } lookY ? geometry with { CenterY = lookY } : geometry;
    }

    // spec5:612 R5G5: 프로젝트 복사본에서 지우기(+ 자동 생성이 켜진 유닛은 다시 만들기)를 돌려 시퀀스 스텝 수 변화를 센다. 원본 · 기록 · 알림은 건드리지 않는다.
    // 복사본을 만들지 못하거나 지우기가 막히면 null(줄 없음).
    private string? ComputeStepCountLine(MachineProjectDocument project, MachineLayoutDefinition layout, IReadOnlyList<string> ids)
    {
        try
        {
            var store = new ProjectDocumentStore();
            var trial = store.Load(store.Serialize(project));
            var trialLayout = trial.Layouts.FirstOrDefault(item => item.Id == layout.Id);
            if (trialLayout is null) return null;
            static int Count(MachineProjectDocument document) => document.Sequences.Sum(sequence => sequence.Steps.Count);
            int before = Count(trial);
            if (!_authoringService.TryRemoveWithReferences(trial, trialLayout, ids).IsSuccess) return null;
            bool regenerated = UnitSequenceGenerationWorkflow.Apply(trial, null).ChangedUnitIds.Count > 0;
            int after = Count(trial);
            if (before == after) return null;
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(regenerated ? "R5G5.StepCountRegen" : "R5G5.StepCount"), before, after);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    internal bool TryRemoveSelected()
    {
        if (!_isSceneEditable() || _isApplyingProject() || _isConfirmingRemoval)
        {
            return false;
        }

        var components = _layout.SelectedItems.Select(item => item.Component).OfType<LayoutComponentDefinition>().ToArray();
        var layout = _layout.Definition;
        if (components.Length == 0 || components.Length != _layout.SelectionCount || layout is null)
        {
            return false;
        }

        return TryRemoveComponents(components, layout, requireSelection: true);
    }

    internal bool TryRemoveUnusedExit(string id)
    {
        if (!_isSceneEditable() || _isApplyingProject() || _isConfirmingRemoval || _layout.Definition is not { } layout
            || layout.Components.FirstOrDefault(component => component.Id == id) is not { } exit
            || !RunCheckItemBuilder.IsUnusedExit(_projectAccessor(), exit)) return false;

        return TryRemoveComponents([exit], layout, requireSelection: false);
    }

    private bool TryRemoveComponents(LayoutComponentDefinition[] components, MachineLayoutDefinition layout, bool requireSelection)
    {
        var project = _projectAccessor();
        var ids = components.Select(component => component.Id).ToArray();
        var impacts = _authoringService.GetRemovalImpacts(project, ids);
        if (!requireSelection && impacts.Count > 0) return false;
        // 참조(스텝 · 장착 · 소속)가 없으면 묻지 않고 바로 지운다.
        if (impacts.Count > 0)
        {
            _isConfirmingRemoval = true;
            try
            {
                if (!_confirmRemoval(components, new RemovalImpactList(impacts, ComputeStepCountLine(project, layout, ids)) { OpenStep = _openStep }))
                {
                    return false;
                }
            }
            finally
            {
                _isConfirmingRemoval = false;
            }
        }

        if (!_isSceneEditable() || _isApplyingProject() || !ReferenceEquals(_projectAccessor(), project)
            || !ReferenceEquals(_layout.Definition, layout)
            || requireSelection && !_layout.SelectedItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal).SetEquals(ids))
        {
            return false;
        }

        var before = _history.CaptureCurrentState();
        var sequenceBefore = _history.CaptureSequences();
        var withSteps = impacts.Any(impact => impact.ReferenceKind <= LayoutComponentRemovalReferenceKind.ExpectedTarget);
        var automaticUnits = components.Select(component => component.UnitId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var automaticStepNames = withSteps
            ? project.Stations.SelectMany(station => station.Units)
                .Where(unit => automaticUnits.Contains(unit.Id) && unit.SequenceGeneration is { Enabled: true })
                .Select(unit => project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id)).OfType<SequenceDefinition>()
                .ToDictionary(sequence => sequence.UnitId!, sequence => sequence.Steps.Select(step => step.Name).ToArray(), StringComparer.Ordinal)
            : null;
        var result = _authoringService.TryRemoveWithReferences(project, layout, ids);
        if (!result.IsSuccess)
        {
            switch (result.Failure)
            {
                case LayoutComponentRemovalFailureKind.SensorDependency when result.BlockingComponent is not null:
                    _setStatusMessage(
                        OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalSensorDependency"), result.BlockingComponent.Name, components[0].Name)));
                    break;
                case LayoutComponentRemovalFailureKind.WorkpieceDependency when result.BlockingComponent is not null:
                    _setStatusMessage(
                        OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalWorkpieceDependency"), result.BlockingComponent.Name, components[0].Name)));
                    break;
                case LayoutComponentRemovalFailureKind.MaterialPositionDependency when result.BlockingComponent is not null:
                    _setStatusMessage(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MaterialFlow.RemovalDependency"), result.BlockingComponent.Name, components[0].Name));
                    break;
                case LayoutComponentRemovalFailureKind.MountedComponentDependency when result.BlockingComponent is not null:
                    _setStatusMessage(OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovalMountedDependency"), components[0].Name, result.BlockingComponent.Name)));
                    break;
            }

            return false;
        }

        _markProjectChanged();
        _updateRunToolAvailability();
        _refreshDefinitionPresentation(null);
        var removedCount = result.RemovedComponents.Count;
        using (_layout.EditHistory.BeginEdit(removedCount == 1
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(withSteps ? "Layout.EditName.DeleteWithSteps" : "Layout.EditName.Delete"), result.RemovedComponents[0].Name)
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(withSteps ? "Layout.EditName.DeleteManyWithSteps" : "Layout.EditName.DeleteMany"), removedCount)))
        {
            if (!requireSelection) _history.CommitWithoutGeneration(before, sequenceBefore);
            else if (automaticStepNames is { Count: > 0 }) _history.CommitDeviceRemoval(before, sequenceBefore, automaticStepNames);
            else _history.Commit(before, sequenceBefore);
        }
        // spec5:795 참조가 없어 확인 없이 지운 장치 한 개: 토스트 [실행 취소]는 이력 실행 취소 1회와 같다(6초 뒤 알림만 닫히고 삭제는 그대로).
        if (impacts.Count == 0 && removedCount == 1)
        {
            _showActionNotice?.Invoke(
                string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.DeleteToastText"), result.RemovedComponents[0].Name),
                OpenVisionLanguageService.T("Layout.DeleteToastUndo"),
                () => _history.UndoCommand.Execute(null));
        }

        _setStatusMessage(result.RemovedComponents.Count == 1
            ? result.RemovedComponents[0].Kind is LayoutComponentKind.DigitalSensor or LayoutComponentKind.PneumaticCylinder
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovedDeviceRetainedStatus"), result.RemovedComponents[0].Name)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovedNoticeStatus"), result.RemovedComponents[0].Name)
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.RemovedComponentsRetainedStatus"), result.RemovedComponents.Count));
        _log("Layout", $"Removed {string.Join(", ", ids)} together with referencing steps; mounted and owned devices were detached");
        return true;
    }

    /// <summary>선택 장치 2개 이상으로 배치 그룹을 만든다. 이름이 비면 "그룹 n"(n = 현재 그룹 수 + 1). 만들면 선택이 곧 그 그룹이라 활성 그룹이 된다. 이력 "배치 그룹 구성" 1건.</summary>
    internal bool TryCreateGroup(string? name)
    {
        if (!CanEditGroups(out var layout) || !_layout.CanCreateGroup) return false;

        if (string.IsNullOrWhiteSpace(name))
            name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.GroupAutoName"), (layout.Groups?.Count ?? 0) + 1);
        var before = _history.CaptureCurrentState(refresh: true);
        if (LayoutGroupNormalizer.Create(layout, name, _layout.SelectedItems.Select(item => item.Id)) is not { } group) return false;

        CommitGroupEdit(before, "Layout.GroupHistoryCreate");
        // 이름 끝 글자 받침에 따라 "으로/로"(spec5:608 ⑩, 2292).
        _showActionNotice?.Invoke(OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.GroupMadeToast"), group.Name)), null, null);
        return true;
    }

    /// <summary>선택 장치가 속한 그룹을 푼다. 활성 그룹 하나를 풀면 기존 주 장치만 선택한다. 이력 "배치 그룹 해제" 1건.</summary>
    internal bool TryUngroupSelected()
    {
        if (!CanEditGroups(out var layout)) return false;

        var groups = _layout.SelectedItems
            .Select(item => LayoutGroupNormalizer.GroupOf(layout, item.Id))
            .OfType<LayoutGroupDefinition>()
            .DistinctBy(group => group.Id, StringComparer.Ordinal)
            .ToArray();
        if (groups.Length == 0) return false;

        bool activeGroupSelected = groups.Length == 1 && groups[0].Id == _layout.ActiveLayoutGroupId;
        var before = _history.CaptureCurrentState(refresh: true);
        int groupCountBefore = layout.Groups?.Count ?? 0;
        foreach (var group in groups) LayoutGroupNormalizer.Ungroup(layout, group.Id);
        int removedGroupCount = groupCountBefore - (layout.Groups?.Count ?? 0);
        if (removedGroupCount == 0) return false;

        if (activeGroupSelected && removedGroupCount == 1 && before.PrimaryComponentId is { } primaryId)
            _layout.Select(primaryId, singleDevice: true);
        CommitGroupEdit(before, "Layout.GroupHistoryUngroup");
        _showActionNotice?.Invoke(OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.GroupUngroupedToast"), string.Join(" · ", groups.Select(group => group.Name)))), null, null);
        return true;
    }

    /// <summary>그룹 이름을 바꾼다(1~60자). 이력 "배치 그룹 이름 바꾸기" 1건. 이름이 같으면 이력은 남지 않는다.</summary>
    internal bool TryRenameGroup(string groupId, string? name)
    {
        if (!CanEditGroups(out var layout)) return false;

        var before = _history.CaptureCurrentState(refresh: true);
        if (!LayoutGroupNormalizer.Rename(layout, groupId, name)) return false;

        CommitGroupEdit(before, "Layout.GroupHistoryRename");
        return true;
    }

    private bool CanEditGroups(out MachineLayoutDefinition layout)
    {
        layout = _layout.Definition!;
        return _isSceneEditable() && !_isApplyingProject() && _layout.Definition is not null;
    }

    // 그룹은 장치 위치·시퀀스에 영향이 없으므로 시퀀스 자동 생성은 돌리지 않고 기록 한 건만 남긴다.
    private void CommitGroupEdit(LayoutAuthoringState before, string nameKey)
    {
        _markProjectChanged();
        using (_layout.EditHistory.BeginEdit(OpenVisionLanguageService.T(nameKey)))
            _history.CommitDeviceOnly(before);
        _layout.NotifyGroupsChanged();
    }

    // 역할 실습 2회차(2026-12-06): 카드 이름(화면 언어)은 부품에만 들어가고, 이번에 만든 장치와 채널은 생성기의 영어 기본 이름
    // ("Pick-and-place robot 2" · "Light 1 Light On")으로 남아 장치 이름을 쓰는 화면과 생성 스텝 이름에 영어가 보였다.
    // 이번 추가로 새로 생긴 장치만 부품 이름으로 바꾼다(재사용한 장치는 사용자 데이터라 그대로). 채널 이름은 앞부분만 장치 이름으로 바꾸고,
    // 뒤쪽 영어 말("Move To P1" · "Run" · "Extend Command")은 저장 값으로 남긴다. 화면에서는 ScreenNames.ChannelTail이 그 말을 현재 언어로 보인다.
    // 카드 이름 + 같은 유닛 안 번호(DeviceCardSpec.NewNameFor). NG 배출 위치는 라이브러리 배출구와 같은 저장 이름("NG 배출 박스", LibraryAutoPlacement.ExitNameAndRoute)이다.
    // 경로 없이 넣은 배출 위치는 위의 배출구 이름 규칙이 이미 정했으므로 null을 돌려준다. 맞는 카드가 없으면 생성기 이름을 그대로 둔다.
    private static string? CardDefaultName(MachineLayoutDefinition layout, LayoutComponentDefinition component, LayoutComponentKind kind, string? presetId,
        NumericalCameraInputKind? cameraInputKind, string? materialRoute)
    {
        if (kind == LayoutComponentKind.ExitPosition)
        {
            if (!string.Equals(materialRoute, "NG", StringComparison.Ordinal)) return null;
            var ngExit = LibraryAutoPlacement.NgExitName;
            var taken = layout.Components.Where(item => !ReferenceEquals(item, component) && string.Equals(item.UnitId, component.UnitId, StringComparison.Ordinal))
                .Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
            if (!taken.Contains(ngExit)) return ngExit;
            for (var number = 2; ; number++)
                if (!taken.Contains($"{ngExit} {number}")) return $"{ngExit} {number}";
        }

        var preset = presetId is null || LayoutComponentPresetCatalog.Find(presetId) is { IsDefault: true } ? null : presetId;
        return MachineLayoutViewModel.DeviceCardCatalog.FirstOrDefault(card => card.Kind == kind && card.PresetId == preset
                && (kind != LayoutComponentKind.Camera || preset is not null || card.CameraInputKind == (cameraInputKind ?? NumericalCameraInputKind.Image2D)))
            ?.NewNameFor(layout, component.UnitId);
    }

    /// <summary>
    /// 준비 점검 · 알람 띠의 고칠 단추가 제안 부품을 직접 넣은 뒤(LayoutComponentAuthoringService.TryAdd) 부르는 이름 정리. 장치 추가 창과 같은 카드 이름(화면 언어)을
    /// 부품과 이번에 새로 생긴 장치 · 채널 앞부분에 넣는다. OK 경로 배출 위치는 라이브러리 배출구 이름("OK 배출구")이고, 그 이름이 유닛에 이미 있거나 맞는 카드가 없으면 생성기 이름을 그대로 둔다.
    /// </summary>
    internal static void ApplyCardDefaultName(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition component, string? presetId,
        NumericalCameraInputKind? cameraInputKind, int previousDeviceCount)
    {
        var okExit = LibraryAutoPlacement.OkExitName;
        var cardName = component.Kind == LayoutComponentKind.ExitPosition && string.Equals(component.MaterialRoute, "OK", StringComparison.Ordinal)
            ? layout.Components.Any(item => !ReferenceEquals(item, component) && item.UnitId == component.UnitId && item.Name == okExit) ? null : okExit
            : CardDefaultName(layout, component, component.Kind, presetId, cameraInputKind, component.MaterialRoute);
        if (cardName is null) return;
        component.Name = cardName;
        NameNewDevicesAfterComponent(project, component, previousDeviceCount);
    }

    internal static void NameNewDevicesAfterComponent(MachineProjectDocument project, LayoutComponentDefinition component, int previousDeviceCount)
    {
        if (string.IsNullOrWhiteSpace(component.Name)) return;
        foreach (var device in project.Devices.Skip(previousDeviceCount).Where(device => device.Id == component.BehaviorBindingId
                     || device.IndexTable?.RotaryStageComponentId == component.Id))
        {
            var oldName = device.Name ?? string.Empty;
            if (oldName == component.Name) continue;
            device.Name = component.Name;
            foreach (var channel in project.Channels.Where(channel => device.ChannelIds.Contains(channel.Id)))
                channel.Name = NewDeviceChannelName(channel.Name, oldName, component.Name, channel.Id == device.Sensor?.OutputChannelId);
        }
    }

    // 센서 출력은 장치 이름 그대로("Stage Sensor 1"), 나머지는 "옛 장치 이름 + 말" 또는 다른 기본 이름 + 알려진 말("Cylinder 1 Extend Command")이다. 둘 다 아니면 그대로 둔다.
    private static string NewDeviceChannelName(string? channelName, string oldDeviceName, string newDeviceName, bool sensorOutput)
    {
        if (string.IsNullOrEmpty(channelName)) return channelName ?? string.Empty;
        if (sensorOutput || channelName == oldDeviceName) return newDeviceName;
        if (oldDeviceName.Length > 0 && channelName.StartsWith(oldDeviceName + " ", StringComparison.Ordinal)) return newDeviceName + channelName[oldDeviceName.Length..];
        for (var space = channelName.IndexOf(' '); space >= 0; space = channelName.IndexOf(' ', space + 1))
        {
            if (ScreenNames.ChannelTail(channelName[(space + 1)..]) is not null) return newDeviceName + channelName[space..];
        }
        return channelName;
    }

    private void HandleAddFailure(LayoutComponentAuthoringFailure? failure)
    {
        switch (failure)
        {
            case
            {
                Kind: LayoutComponentAuthoringFailureKind.ActiveLayoutNotFound,
                ActiveLayoutId: { } activeLayoutId
            }:
                _setStatusMessage(OpenVisionLab.Localization.KoreanJosa.Resolve(OpenVisionLanguageService.T("Layout.Add.ActiveLayoutNotFoundFormat")
                    .Replace("{0}", activeLayoutId, StringComparison.Ordinal)));
                _log("Layout", "Select a valid active layout before adding components");
                break;
            case { Kind: LayoutComponentAuthoringFailureKind.ActiveLayoutRequired }:
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Add.ActiveLayoutRequired"));
                _log("Layout", "simulation.activeLayoutId is required for projects with multiple layouts");
                break;
            case { Kind: LayoutComponentAuthoringFailureKind.SensorTargetRequired }:
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Add.SensorTargetRequired"));
                _log("Layout", "Digital Sensor requires a Workpiece or Stage target");
                break;
            case { Kind: LayoutComponentAuthoringFailureKind.WorkpieceCarrierRequired }:
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Add.WorkpieceCarrierRequired"));
                _log("Layout", "Workpiece requires an explicit Conveyor carrier");
                break;
            case { Kind: LayoutComponentAuthoringFailureKind.CameraDeviceRequired }:
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Add.CameraDeviceRequired"));
                _log("Layout", "Camera placement requires an unplaced virtual-camera device");
                break;
            case
            {
                Kind: LayoutComponentAuthoringFailureKind.InvalidDefinition,
                ValidationError: { } error
            }:
                _setStatusMessage(OpenVisionLanguageService.T("Layout.Add.InvalidDefinition"));
                _log("Layout", $"Add rejected · {error.Code}: {error.Message}");
                _refreshDefinitionPresentation(null);
                break;
        }
    }
}

/// <summary>확인 창 콜백 시그니처를 바꾸지 않고 R5G5 스텝 수 줄(StepCountLine, 없으면 null)을 영향 목록에 실어 보낸다.</summary>
internal sealed class RemovalImpactList(IReadOnlyList<LayoutComponentRemovalImpact> impacts, string? stepCountLine) : IReadOnlyList<LayoutComponentRemovalImpact>
{
    public string? StepCountLine { get; } = stepCountLine;
    /// <summary>spec5:797 대화상자의 [스텝으로 이동]이 부르는 이동(시퀀스 ID, 스텝 ID). 확인 창이 닫힌 뒤 호출하고 장치는 지우지 않는다.</summary>
    public Action<string, string>? OpenStep { get; init; }
    public int Count => impacts.Count;
    public LayoutComponentRemovalImpact this[int index] => impacts[index];
    public IEnumerator<LayoutComponentRemovalImpact> GetEnumerator() => impacts.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
