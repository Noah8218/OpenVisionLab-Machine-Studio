using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

public enum UnitSequenceUnusedReason { ProductNotSensed, CylinderNotPusher, AxisWithoutCamera, NoExitPosition, NotGenerated, NoConveyor, DownstreamOfExit, RobotNeedsTwoConveyors, RobotPointOffConveyor, RobotNeedsConveyorSensors, LineScanWithoutConveyor, EarlierInspectionBranch }

public sealed record UnitSequenceUnusedComponent(string ComponentId, UnitSequenceUnusedReason Reason);

public sealed record UnitSequenceComponentProposal(string Key, LayoutComponentDefinition Component);

/// <summary>NgExit: 마지막 카메라 NG 제품을 배출할 NG 배출 위치가 없다.</summary>
public enum UnitSequenceShortage { NgExit }

/// <summary>AxisTargetClipped: 축 장착 카메라의 촬영 위치(계산 값)가 축 소프트 리밋 밖이라 리밋 끝으로 잘렸다.</summary>
public enum UnitSequenceWarningKind { AxisTargetClipped }

/// <summary>ComponentId: 장착 스테이지 부품 ID. Requested: 반올림한 계산 값. Applied: 리밋으로 자른 값(스텝에 넣은 값. 단일 촬영 위치는 R5B1이 범위 가운데를 쓰면 가운데가 리밋 안이라 이 알림 자체가 없다). Minimum · Maximum: 축 소프트 리밋.</summary>
public sealed record UnitSequenceGenerationWarning(UnitSequenceWarningKind Kind, string ComponentId, double Requested, double Applied, double Minimum, double Maximum);

/// <summary>R5Z52: 자동 생성 "검사 위치 이동" 값을 정한 길. FieldRange = 장착 카메라 시야 안 범위의 가운데(R5B1), SensorStop = 센서에서 멈춘 제품 자리, FixedProduct = 유닛 고정 제품 자리, Default = 센서 · 고정 제품이 없어 컨베이어 가운데(또는 기계 프레임 · 유닛 기준 원점)로 본 자리.</summary>
public enum UnitSequenceTargetSourceKind { FieldRange, SensorStop, FixedProduct, Default }

/// <summary>Kind: 값을 정한 길. Value: 자동 생성이 지금 스텝에 쓰는 값(mm). R5ZF4가 칸의 값과 비교한다.</summary>
public sealed record UnitSequenceTargetSource(UnitSequenceTargetSourceKind Kind, double Value);

/// <summary>R5Z10: 격자 중심(고정 제품 X · Y)을 옮길 앞 · 뒤 값(mm).</summary>
public sealed record UnitSequenceGridMove(double OldX, double OldY, double NewX, double NewY);

/// <summary>R5Q1b: 고정 카메라를 지그 제품 줄로 옮길 앞 · 뒤 값(mm). AxisIsX = 제품이 X로 이송되는 축(줄은 필드 Y)이면 Position은 카메라 Transform.Y, 아니면 Transform.X. CenterY는 장치 Geometry.CenterY(Geometry가 없으면 Transform.Y 값).</summary>
public sealed record UnitSequenceCameraLineMove(string DeviceId, string ComponentId, bool AxisIsX, double OldPosition, double NewPosition, double OldCenterY, double NewCenterY);

/// <summary>생성 알림 한 줄: Key는 문구 키(LocalizationCatalog), Arguments는 그 문구의 {0}부터 들어갈 값. 호출자가 문구로 바꿔 알린다.</summary>
public sealed record UnitSequenceGenerationNote(string Key, IReadOnlyList<string> Arguments);

/// <summary>R5ZB0: 로봇 티칭 점 자리 맞춤 결과. 생성기는 프로젝트를 바꾸지 않으므로 호출자가 DeviceId 장치의 PointId 점에 X · Y를 쓴다.</summary>
public sealed record UnitSequenceRobotPointEdit(string DeviceId, string PointId, double X, double Y);

/// <summary>R5ZG4 · R5ZR2: 레이아웃 부품(투입 위치 · NG 푸셔)을 옮길 자리. 생성기는 프로젝트를 바꾸지 않으므로 호출자가 ComponentId 부품의 Transform X · Y에 쓴다.</summary>
public sealed record UnitSequenceComponentMove(string ComponentId, double X, double Y);
public sealed record FixedJigRobotSetup(LayoutComponentDefinition Robot, LayoutComponentDefinition Camera,
    double ProductX, double ProductY, double CameraX, double CameraY);

/// <summary>R5ZS1: 카메라 시야 가로를 넓힐 앞 · 뒤 값(mm). 생성기는 프로젝트를 바꾸지 않으므로 호출자가 장치 Geometry에 쓴다.</summary>
public sealed record UnitSequenceCameraFovEdit(string DeviceId, double OldWidth, double NewWidth);

public sealed record UnitSequenceGenerationResult(IReadOnlyList<SequenceStepDefinition> Steps,
    IReadOnlyList<UnitSequenceUnusedComponent> UnusedComponents, IReadOnlyList<UnitSequenceComponentProposal> ProposedComponents,
    IReadOnlyList<UnitSequenceShortage> Shortages, IReadOnlyList<UnitSequenceGenerationWarning> Warnings,
    IReadOnlyList<UnitSequenceGenerationNote>? Notes = null, IReadOnlyList<UnitSequenceRobotPointEdit>? PointEdits = null, IReadOnlyList<UnitSequenceComponentMove>? ComponentMoves = null,
    IReadOnlyList<UnitSequenceCameraFovEdit>? CameraFovEdits = null);

public sealed record UnitSequenceManualTransitionConflict(string StepId, string Transition, string TargetId);

public sealed record UnitSequenceValueChoice(string StepId, string GeneratedStepId, SequenceStepAction Action, string TargetId,
    string Previous, string Current, string Generated, string? PreviousTeachingName = null,
    string? CurrentTeachingName = null, string? GeneratedTeachingName = null);

public sealed record UnitSequenceMergeResult(IReadOnlyList<SequenceStepDefinition> Steps, int EditedFieldCount,
    int ManualStepCount, IReadOnlyList<string> RemovedStepIds, IReadOnlyList<string> DroppedDuplicateStepIds)
{
    public IReadOnlyList<UnitSequenceManualTransitionConflict> UnresolvedManualTransitions { get; init; } = [];

    /// <summary>
    /// 병합이 지우거나 연결을 바꾼 사용자 스텝의 현재 ID(현재 시퀀스 순서). 사용자 스텝 = 직전 자동 생성 기준선에 없는 스텝(출처로 가른다, 이름은 보지 않는다).
    /// 사용자가 바꾼 생성 스텝의 연결(Next · Failure · Error)을 지키지 못한 경우는 그 생성 스텝 ID를 담는다. 비어 있으면 사용자 스텝과 연결이 모두 그대로다.
    /// </summary>
    public IReadOnlyList<string> ChangedManualStepIds { get; init; } = [];

    /// <summary>ChangedManualStepIds 가운데 결과에 남는 스텝(생성 스텝은 새 ID로 남는 경우 포함): 지워지지 않고 연결만 바뀐다. 현재 ID다.</summary>
    public IReadOnlyList<string> RelinkedManualStepIds { get; init; } = [];
}

/// <summary>Steps: 유닛 시퀀스에 쓸 병합 결과. State: 유닛 SequenceGeneration에 쓸 값. ReceiveFromUnitId: 풀린 앞 유닛(필드가 비면 호출자가 채운다).</summary>
public sealed record UnitSequenceRegenerationResult(IReadOnlyList<SequenceStepDefinition> Steps, UnitSequenceGenerationDefinition State,
    string? ReceiveFromUnitId, UnitSequenceGenerationResult Generation, UnitSequenceMergeResult Merge)
{
    public int RetainedRobotSteps { get; init; }
}

/// <summary>
/// 활성 레이아웃에 놓인 한 유닛의 부품(투입 위치 · 컨베이어 · 카메라 · 축 · 실린더 · 배출 위치)으로
/// 투입부터 Complete까지의 자동 시퀀스 스텝을 만든다. 카메라가 있고 OK · NG 배출 위치가 정해지면
/// BranchInspection으로 OK 갈래와 NG 갈래를 나누고, 아니면 한 줄 흐름으로 만든다.
/// 카메라가 2대 이상이고 카메라 사이 구간에 NG 배출 위치가 있으면, 앞 카메라의 판정 대기 실패가 그 배출 위치로 가는 갈래(auto.ng-배출위치ID.*)로 이어진다.
/// NG 배출 위치가 없는 푸셔마다 NG 배출 박스를 제안한다(시안 R222): 카메라 사이 구간은 구간에서 가장 하류인 푸셔 자리, 마지막 갈래는 배출 위치가 하나이거나 OK 배출 위치가 있을 때.
/// 카메라 접근에 제품 전체가 시야 안(여유 2 mm)에 서는 자리의 감지 센서(DetectAllProducts)가 있으면 타이머 이송 대신 센서 감지를 기다린다.
/// 컨베이어 이송 타이머는 카메라 · 푸셔 접근에 최소 시간 없이 0.01 s 단위로 쓰고, 최소 이송 시간(MinimumTransportSeconds)은 배출 이송에만 쓴다.
/// 카메라와 무관하게 이송 경로의 감지 센서를 기다리고(주 경로), 배출 영역 안 센서가 있으면 배출 도착을 센서로 기다린다.
/// 앞 유닛에서 받는 유닛은 투입 대신 받기(ReceiveUnitWorkpiece)로 시작하고, 뒤 유닛으로 보내는 유닛은 배출 대신 보내기(TransferUnitWorkpiece)로 끝낸다.
/// 실린더 부품은 Preset으로 용도를 나눈다: pusher는 NG 배출 푸셔, stopper · clamp는 카메라 유닛의 정지 · 고정(투입 뒤 전진, 마지막 검사 뒤나 구간 NG 갈래 앞에서 후진)이고, gripper · vacuum은 쓰지 않으며 그 밖은 일반 실린더다.
/// OK · 공통(auto) 배출 위치보다 하류의 카메라는 제품이 닿기 전에 배출되므로 넣지 않고 DownstreamOfExit로 알린다(시안 R1b).
/// 같은 route의 배출 위치가 겹쳐 배출 위치 ID를 대상으로 하는데 NG 배출 위치가 없어 갈래를 못 만들면 Shortages에 NgExit을 넣는다. Shortages가 있으면 그 스텝은 실행 중 판정 불일치로 실패하므로 호출자는 시퀀스에 쓰지 않고 알린다.
/// 타워 램프(preset tower)는 판정 분기가 있을 때 NG 갈래 맨 앞 적색 ON, OK 갈래 맨 앞 적색 OFF(시안 R5R3 결과, 생성기가 만듦).
/// 카메라의 LightChannelId가 디지털 출력이면 그 카메라 촬영 바로 앞(클램프 전진 뒤)에 조명 ON, 그 조명을 쓰는 마지막 카메라 판정 바로 뒤에 OFF를 넣고(여러 카메라가 쓰면 한 번씩), 구간 NG 갈래는 켜진 조명을 맨 앞에서 끈다(시안 R5ZG3, 모든 유닛 형태 — 조명 방식 필드가 없어 대신 정함 D-14). 트리거 입력 대기는 촬영 스텝 몫이라 스텝을 만들지 않는다.
/// 축에 장착된 카메라의 inspect-move 값은 제품 정지 자리와 축 0일 때 카메라 자리의 차이를 스테이지 이동 방향(회전 각도)에 투영한 값이다(런타임 LayoutMountResolver와 같은 식). 스테이지 위에 얹은 스테이지(XY)는 아직 X 방향으로만 계산한다. 단일 촬영 위치(+X 방향 축, 라인스캔 아님)는 R5B1에 따라 제품 전체가 시야 안에 드는 범위(여유 max(2 mm, 3 px), 0.1 단위 안쪽 반올림, 축 리밋 안)의 가운데를 쓰고, 범위를 못 구하면 위 투영 값을 쓴다.
/// 컨베이어 없이 회전 인덱스 테이블(IndexTable 장치)이 있는 유닛은 투입 뒤 칸마다 회전 명령 · 위치 도달 대기 · 명령 해제로 칸을 옮기며 그 칸의 센서 · 카메라를 쓰고 배출 칸에서 배출한다(판정 분기 없음, 시안 912 · 916행). 테이블 제품 슬롯이 1개라 사이클 끝에 칸 0으로 돌아오는 회전을 더한다. 컨베이어(회전 0) 유닛의 모든 카메라가 축에 장착되지 않은 라인스캔(ScanLength &gt; 0)이면 카메라 앞에서 이송을 멈추지 않고 이송 중에 촬영 · 판정하며, 배출은 켜진 이송이 출구 도착(출구 영역 센서 또는 남은 거리 타이머)까지 이어진 뒤 정지 → 배출한다(OK · NG 갈래 모두, 카메라 사이 구간 NG 갈래와 NG 푸셔 스텝은 없음, 시안 913행 LS).
/// 컨베이어가 둘 이상이고 로봇 장치의 P1이 투입 컨베이어 A 안, P2가 다른 컨베이어 B 안이며 A · B 위에 각각 쓸 수 있는 감지 센서가 있으면, 투입 → A 이송 · 감지 · 정지 → 로봇 이재(P1 집기 · P2 놓기) 뒤 컨베이어 B에 위의 단일 컨베이어 규칙을 적용한다(시안 A2-9). A 위 카메라 · 배출 위치 등 B 밖의 부품은 쓰지 않는다.
/// Regenerate는 유닛의 저장된 생성 상태를 읽어 Generate와 Merge를 이어 실행하고 새 상태를 돌려준다(적용은 호출자).
/// 흐름: 프로젝트에서 부품 · 장치 · 축을 모아 스텝을 순서대로 만든다. 같은 입력이면 같은 결과가 나온다.
/// Merge는 사용자가 고친 현재 스텝과 새로 만든 스텝을 스텝 ID로 합쳐 사용자의 수정 · 삭제 · 추가를 보존한다.
/// 상태: 없음(static). 두 메서드 모두 입력 프로젝트와 목록을 바꾸지 않는다.
/// 연관: MachineProjectDocument를 읽기만 하고, 결과 스텝은 SequenceCompiler가 컴파일하며,
/// 호출자가 시퀀스와 제안 부품(UnitSequenceComponentProposal)을 프로젝트에 적용한다.
/// </summary>
public static class UnitSequenceGenerator
{
    public static LayoutComponentDefinition? FeedConveyor(IEnumerable<LayoutComponentDefinition> parts,
        Func<LayoutComponentDefinition, bool> hasDrive)
    {
        var target = parts.FirstOrDefault(p => p.Kind == LayoutComponentKind.FeedPosition)?.MaterialConveyorId;
        var belts = parts.Where(p => p.Kind == LayoutComponentKind.Conveyor && hasDrive(p)).ToArray();
        return belts.FirstOrDefault(p => p.Id == target) ?? belts.FirstOrDefault();
    }

    public const int FeedTimeoutMs = 10000;        // 시안 기본값(현장 값 아님)
    public const int InspectionTimeoutMs = 15000;  // 시안 기본값
    public const int MotionTimeoutMs = 5000;       // 축 · 실린더 완료 대기
    public const double MinimumTransportSeconds = 0.5;
    public const int TransferTimeoutMs = 30000;    // 템플릿 transfer-unit 기본값과 같게 둠
    public const double NgExitOffset = 140;        // 컨베이어 중심에서 NG 배출 박스까지(시안 R5D7, 대신 정한 값)

    public static LayoutComponentDefinition? MovingJigStage(IEnumerable<LayoutComponentDefinition> parts, MachineUnitDefinition unit,
        LayoutComponentDefinition cameraPart, VirtualCameraDefinition camera)
    {
        if (unit.FixedJigEnabled != true || unit.FixedJigAxisId is not { Length: > 0 } axisId
            || cameraPart.MountedOnComponentId is not null || camera.Geometry?.AxisId is not null
            || camera.NumericalInput is not { InputKind: NumericalCameraInputKind.Image2D, AxisId: null }
            || camera.ScanLength > 0 || camera.SingleImageSource is not null || camera.ImageSetId is not null || camera.Generator is not null
            || camera.Inspection?.Provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D)
            return null;
        var unitParts = parts.Where(part => part.UnitId == unit.Id).ToArray();
        return unitParts.Any(part => part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage)
            ? null : unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId);
    }

    private const double DefaultSpeed = 100;
    private const double MissingAuthoredGenerationSpeed = 180;
    private const double CarrierLength = 40;       // 엔진 운반체 길이 UnitCarrierAnchorRuntimeConfiguration.PieceLength와 같게 둠(Sequence는 Simulation을 참조하지 않는다)
    private const double CarrierHalfHeight = 12;   // 엔진 운반체 높이 24의 절반

    /// <summary>촬영 위치 격자의 X · Y 방향 축 위치(사슬 안 인덱스, 없으면 -1). 두 방향이 모두 있어야 4 · 9 격자가 한 줄로 줄지 않는다.</summary>
    public static (int XIndex, int YIndex) SpotAxisDirections(IEnumerable<LayoutComponentDefinition> parts, LayoutComponentDefinition stage)
    {
        var (_, x, y) = Builder.SpotAxes(parts, stage);
        return (x, y);
    }

    /// <summary>
    /// R5Z10: 유닛의 고정 제품 X · Y(격자 중심)를 촬영 위치가 축 범위 밖으로 잘리지 않는 가장 가까운 값으로 옮길 때의 앞 · 뒤 값. 프로젝트는 바꾸지 않는다(시험 생성 뒤 원래 값으로 되돌린다).
    /// 돌려주는 null = 옮길 수 없음: 고정 제품 X · Y가 둘 다 없음(축 홈 위치 갈래는 생성기가 홈 위치를 쓰지 않아 시험 생성으로 잘림이 없어지지 않는다), 잘림 없음, 격자가 축 범위보다 넓음, 라인스캔 카메라 축, 옮겨도 잘림이 남음.
    /// 후보는 잘린 위치를 범위 끝에 맞추는 이동량(축마다 방향 투영)이며, 시험 생성으로 잘림이 모두 없어지는 값만 쓴다.
    /// </summary>
    public static UnitSequenceGridMove? FitClippedGrid(MachineProjectDocument project, string unitId, Func<string, string, string>? stepName = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        if (unit.FixedProductX is not { } oldX || unit.FixedProductY is not { } oldY) return null;
        var clipped = Generate(project, unitId, stepName: stepName).Warnings.Where(warning => warning.Kind == UnitSequenceWarningKind.AxisTargetClipped).ToList();
        if (clipped.Count == 0) return null;
        var parts = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        double shiftX = 0, shiftY = 0;
        foreach (var group in clipped.GroupBy(warning => warning.ComponentId))
        {
            var stage = parts.FirstOrDefault(part => part.Id == group.Key);
            if (stage is null) return null;
            // 라인스캔 카메라는 촬영 위치가 스캔 끝이라 격자 이동으로 맞추지 않는다.
            if (parts.Any(part => part.Kind == LayoutComponentKind.Camera && project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera is { ScanLength: > 0, Geometry.AxisId: { } axisId } && axisId == stage.BehaviorBindingId)) return null;
            double up = group.Where(warning => warning.Requested < warning.Minimum).Select(warning => warning.Minimum - warning.Requested).DefaultIfEmpty(0).Max();
            double down = group.Where(warning => warning.Requested > warning.Maximum).Select(warning => warning.Requested - warning.Maximum).DefaultIfEmpty(0).Max();
            if (up > 0 && down > 0) return null; // 격자가 축 범위보다 넓다.
            var direction = Builder.StageDirection(stage.Transform.RotationDegrees);
            double shift = up > 0 ? up : -down;
            (shiftX, shiftY) = (shiftX + shift * direction.X, shiftY + shift * direction.Y);
        }

        var (newX, newY) = (Math.Round(oldX + shiftX, 1), Math.Round(oldY + shiftY, 1));
        unit.FixedProductX = newX;
        unit.FixedProductY = newY;
        try
        {
            if (Generate(project, unitId, stepName: stepName).Warnings.Any(warning => warning.Kind == UnitSequenceWarningKind.AxisTargetClipped)) return null;
        }
        finally
        {
            (unit.FixedProductX, unit.FixedProductY) = (oldX, oldY);
        }

        return new UnitSequenceGridMove(oldX, oldY, newX, newY);
    }

    /// <summary>
    /// R5Q1b: 지그를 축에 얹을 때(FixedJigEnabled이고 FixedJigAxisId가 가리키는 LinearStage 부품이 있을 때) 같은 유닛의 고정 카메라(Geometry.AxisId 없음 · 부품 장착 아님)를 지그 제품 줄로 옮길 앞 · 뒤 값. 프로젝트는 바꾸지 않는다.
    /// 스테이지 방향 X(제품이 X로 이송)면 줄은 필드 Y = FixedProductY(카메라 Transform.Y · Geometry.CenterY), 방향 Y면 줄은 필드 X = FixedProductX(Transform.X만). 해당 FixedProduct 값이 null이면 옮기지 않는다. 이미 줄 위(0.05 mm 이하)면 목록에 넣지 않는다.
    /// </summary>
    public static IReadOnlyList<UnitSequenceCameraLineMove> FitJigCameraLine(MachineProjectDocument project, string unitId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        if (unit.FixedJigEnabled != true || unit.FixedJigAxisId is not { Length: > 0 } axisId) return [];
        var parts = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        var stage = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId);
        if (stage is null) return [];
        var direction = stage.MountedOnComponentId is { } parentId && parts.Any(part => part.Id == parentId && part.Kind == LayoutComponentKind.LinearStage) ? (X: 1d, Y: 0d) : Builder.StageDirection(stage.Transform.RotationDegrees);
        bool axisIsX = Math.Abs(direction.X) > 1e-9;
        if ((axisIsX ? unit.FixedProductY : unit.FixedProductX) is not { } line) return [];
        var moves = new List<UnitSequenceCameraLineMove>();
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.Camera && part.MountedOnComponentId is null))
        {
            var device = project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
            if (device?.Camera is not { } camera || camera.Geometry?.AxisId is not null) continue;
            double centerY = camera.Geometry?.CenterY ?? part.Transform.Y;
            double current = axisIsX ? centerY : part.Transform.X;
            if (Math.Abs(current - line) <= .05) continue;
            moves.Add(axisIsX
                ? new UnitSequenceCameraLineMove(device.Id, part.Id, true, part.Transform.Y, line, centerY, line)
                : new UnitSequenceCameraLineMove(device.Id, part.Id, false, part.Transform.X, line, centerY, centerY));
        }

        return moves;
    }

    /// <summary>
    /// R5Y1: 컨베이어 1개 + 로봇(티칭 점 2개 이상) + 시야 중심이 컨베이어 위인 검사 카메라 1대 유닛인지(로봇 P3 · NG · OK 놓기 자리를 채우면 촬영 뒤 로봇이 집어 OK · NG로 놓는 유닛).
    /// 호출자가 P3 · 놓기 자리를 만든 뒤 다시 생성할 때 쓴다. 프로젝트는 바꾸지 않는다.
    /// </summary>
    public static bool IsRobotInspectUnit(MachineProjectDocument project, string unitId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        var parts = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        return CreateBuilder(project, unit, parts, null, null).IsRobotInspectUnit();
    }

    public static LayoutComponentDefinition? CameraMountRepairCandidate(
        IReadOnlyList<LayoutComponentDefinition> parts, LayoutComponentDefinition axis)
    {
        if (axis.Kind != LayoutComponentKind.LinearStage || string.IsNullOrEmpty(axis.BehaviorBindingId)) return null;
        return parts.FirstOrDefault(camera => camera.Kind == LayoutComponentKind.Camera && camera.UnitId == axis.UnitId
            && camera.MountedOnComponentId is { } mountId
            && parts.FirstOrDefault(part => part.Id == mountId && part.Kind == LayoutComponentKind.LinearStage) is { } lower
            && FindCameraMountEnd(parts, lower, camera) == axis);
    }

    public static LayoutComponentDefinition? FindCameraMountEnd(
        IReadOnlyList<LayoutComponentDefinition> parts, LayoutComponentDefinition mount, LayoutComponentDefinition camera)
    {
        var branch = new HashSet<string>(StringComparer.Ordinal);
        LayoutComponentDefinition? Descend(LayoutComponentDefinition parent)
        {
            if (!branch.Add(parent.Id)) return null;
            var children = parts.Where(part => part.Kind == LayoutComponentKind.LinearStage
                && part.UnitId == mount.UnitId && part.MountedOnComponentId == parent.Id).ToArray();
            var result = children.Length > 0
                ? children.Select(Descend).FirstOrDefault(part => part is not null)
                : parent == mount || parts.Any(part => part.Kind == LayoutComponentKind.Camera
                    && part != camera && part.MountedOnComponentId == parent.Id) ? null : parent;
            branch.Remove(parent.Id);
            return result;
        }

        return Descend(mount);
    }

    public static UnitSequenceGenerationResult Generate(MachineProjectDocument project, string unitId,
        IReadOnlyCollection<string>? declinedProposalKeys = null, Func<string, string, string>? stepName = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        var parts = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        var context = new UnitSequenceGenerationContext(project, unitId, unit, parts, declinedProposalKeys, stepName);
        foreach (var contributor in UnitSequenceGenerationContributors.For(UnitSequenceGenerationStage.BeforeLayoutRules))
            if (contributor.TryGenerate(context) is { } contributed) return contributed;
        return CreateBuilder(project, unit, parts, declinedProposalKeys, stepName).Build();
    }

    public static FixedJigRobotSetup? FindFixedJigRobotSetup(MachineProjectDocument project, string unitId)
    {
        var unit = FindUnit(project, unitId);
        return CreateBuilder(project, unit, ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [],
            null, null).FixedJigRobot();
    }

    public static FixedJigRobotSetup? FindGeneratedFixedJigRobot(MachineProjectDocument project, string unitId)
    {
        var setup = FindFixedJigRobotSetup(project, unitId);
        var sequence = project.Sequences.FirstOrDefault(item => item.UnitId == unitId);
        var baseline = FindUnit(project, unitId).SequenceGeneration?.Baseline;
        if (setup is null || sequence is null || baseline is null) return null;
        var p4 = baseline.FirstOrDefault(step => step.Id == $"auto.{setup.Robot.Id}.p4.on");
        return p4 is not null && sequence.Steps.Any(step => step.Id == p4.Id && step.Action == p4.Action && step.TargetId == p4.TargetId)
            ? setup : null;
    }

    /// <summary>R5Z52 · R5ZF4: stepId("auto.〈카메라〉.inspect-move") 스텝의 값을 자동 생성이 지금 어떤 길로 정하는지와 그 값. 없으면 null(격자 위치 · 스텝 없음). 프로젝트는 바꾸지 않는다.</summary>
    public static UnitSequenceTargetSource? AxisTargetSource(MachineProjectDocument project, string unitId, string stepId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        var parts = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        var builder = CreateBuilder(project, unit, parts, null, null);
        builder.Build();
        return builder.TargetSources.GetValueOrDefault(stepId);
    }

    /// <param name="keepManualSteps">
    /// true = 장치 추가 · 값 고치기 같은 편집 뒤 저절로 다시 만드는 경우. 사용자 스텝(기준선에 없는 스텝)을 지우거나 옮기지 않고(같은 일의 생성 스텝이 있어도 남긴다),
    /// 그래도 바뀌는 사용자 스텝은 Merge.ChangedManualStepIds로 알린다. 호출자는 목록이 비어 있지 않으면 적용하지 말고 사용자 확인을 받아야 한다.
    /// false = 사용자가 확인 창에서 다시 만들기를 고른 경우(R5ZL1 중복 빼기 · 로봇 스텝 교체 포함).
    /// </param>
    public static UnitSequenceRegenerationResult Regenerate(MachineProjectDocument project, string unitId, Func<string, string, string>? stepName = null, bool keepManualSteps = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        var unit = FindUnit(project, unitId);
        var current = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId)?.Steps ?? [];
        var stored = unit.SequenceGeneration;
        if (UnitSequenceGenerationContributors.Equipment is null && ActiveLayout(project)?.Components.Any(part =>
            part.UnitId == unitId && part.Kind is LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage) == true)
        {
            var preserved = current.Select(Copy).ToList();
            return new(preserved, stored ?? new(), unit.ReceiveFromUnitId, new(preserved, [], [], [], []), new(preserved, 0, 0, [], []));
        }
        // 비어 있는 기준선은 없는 것으로 본다: "sequenceGeneration":{} 가 손으로 만든 시퀀스를 손으로 넣은 스텝으로 몰지 않게.
        var baseline = stored?.Baseline is { Count: > 0 } saved ? saved : null;
        var componentIds = ActiveLayout(project)?.Components.Select(part => part.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var declined = stored?.CreatedComponents.Where(item => !componentIds.Contains(item.ComponentId)).Select(item => item.Key).ToList() ?? [];
        var generation = Generate(project, unitId, declined, stepName);
        if (baseline is not null)
        {
            if (unit.FixedJigEnabled == true)
                generation = KeepExplicitFixedProductWaits(generation, current, baseline);
            generation = KeepExplicitNgPusher(generation, current, baseline);
        }
        var robotChannels = ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId && part.Kind == LayoutComponentKind.Robot)
            .Select(part => (Part: part, Device: project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)))
            .Where(item => item.Device?.Robot is not null)
            .Select(item => item.Device!.Robot!.Points.Select(point => point.MoveCommandChannelId)
                .Concat([item.Device!.Robot!.GripCommandChannelId, item.Device.Robot.InPositionChannelId, item.Device.Robot.GrippedChannelId, item.Device.Id, item.Part.Id])
                .Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal)).ToList() ?? [];
        var generatedIds = generation.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        // A2-3 로봇 스텝 교체 · 보존은 생성기가 아직 다루지 않던 로봇에만 쓴다. 직전 기준선에 그 로봇의 생성 스텝이 있었으면
        // 사용자가 그 로봇에 더한 스텝(재검사 경로 등)은 손으로 넣은 스텝이라 Merge가 제자리에 둔다(I 3장 2번: 지우면 재검사 경로가 끊긴다).
        var takenOver = robotChannels.Where(channels => baseline is null || !baseline.Any(step => channels.Contains(step.TargetId))).ToList();
        bool GeneratesFor(HashSet<string> channels) => generation.Steps.Any(generated => channels.Contains(generated.TargetId));
        var oldRobotSteps = current.Where(step => takenOver.Any(channels => channels.Contains(step.TargetId)) && !generatedIds.Contains(step.Id)).ToList();
        // 기준선이 있으면 사용자 로봇 스텝을 옮기지 않는다: 생성기가 그 로봇 스텝을 새로 만들 때만 옛 스텝을 바꾸고(교체), 아니면 손으로 넣은 스텝으로 둔다.
        var retainedRobotSteps = baseline is null
            ? oldRobotSteps.Where(step => takenOver.Any(channels => channels.Contains(step.TargetId) && !GeneratesFor(channels))).ToList()
            : [];
        if (baseline is not null) oldRobotSteps = oldRobotSteps.Where(step => takenOver.Any(channels => channels.Contains(step.TargetId) && GeneratesFor(channels))).ToList();
        if (keepManualSteps)
        {
            // 저절로 다시 만들 때는 로봇 스텝도 사용자 스텝으로 남기고, 교체해야 할 옛 로봇 스텝은 바뀌는 스텝으로 알린다(확인은 호출자 몫).
            var replaced = oldRobotSteps.Except(retainedRobotSteps).Select(step => step.Id).ToList();
            var kept = Merge(baseline, current, generation.Steps, keepManualSteps: true);
            if (replaced.Count > 0)
                kept = kept with { ChangedManualStepIds = current.Select(step => step.Id).Where(id => replaced.Contains(id) || kept.ChangedManualStepIds.Contains(id)).ToList() };
            oldRobotSteps = [];
            retainedRobotSteps = [];
            return Finish(kept);
        }
        return Finish(Merge(baseline, current.Except(oldRobotSteps).ToList(), generation.Steps));

        UnitSequenceRegenerationResult Finish(UnitSequenceMergeResult merge)
        {
            if (merge.UnresolvedManualTransitions.Count > 0)
                return new UnitSequenceRegenerationResult(current, stored ?? new UnitSequenceGenerationDefinition(),
                    ResolveUpstream(project, unit), generation, merge with { Steps = current });
            var generatedBaseline = generation.Steps.Select(Copy).ToList();
            if (retainedRobotSteps.Count > 0)
            {
                var retained = merge.Steps.ToList();
                InsertRetainedRobotSteps(project, retained, retainedRobotSteps, baseline);
                InsertRetainedRobotSteps(project, generatedBaseline, retainedRobotSteps, baseline);
                merge = merge with { Steps = retained };
            }
            if (oldRobotSteps.Count > 0)
            {
                var finalIds = merge.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
                var removedIds = current.Select(step => step.Id).Where(id => !finalIds.Contains(id)).ToList();
                // 교체한 옛 로봇 스텝 중 기준선에 없던 것(사용자가 넣은 것)도 바뀌는 사용자 스텝이다(확인 창이 이름을 보인다).
                merge = merge with
                {
                    RemovedStepIds = removedIds,
                    ChangedManualStepIds = current.Select(step => step.Id).Where(id => merge.ChangedManualStepIds.Contains(id)
                        || removedIds.Contains(id) && baseline?.Any(step => step.Id == id) != true && oldRobotSteps.Any(step => step.Id == id)).ToList()
                };
            }
            var state = new UnitSequenceGenerationDefinition
            {
                Enabled = true,
                Baseline = generatedBaseline,
                InspectBeforeRobotPick = stored?.InspectBeforeRobotPick == true,
                CreatedComponents = stored?.CreatedComponents.Select(item => new UnitSequenceCreatedComponentDefinition { Key = item.Key, ComponentId = item.ComponentId }).ToList() ?? []
            };
            return new UnitSequenceRegenerationResult(merge.Steps, state, ResolveUpstream(project, unit), generation, merge)
            {
                RetainedRobotSteps = retainedRobotSteps.Count
            };
        }
    }

    private static void InsertRetainedRobotSteps(MachineProjectDocument project, List<SequenceStepDefinition> graph,
        IReadOnlyList<SequenceStepDefinition> robotSteps, IReadOnlyList<SequenceStepDefinition>? oldBaseline)
    {
        var sensorChannels = project.Devices.Select(device => device.Sensor?.OutputChannelId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        int index = graph.FindIndex(step => step.Action == SequenceStepAction.WaitVisionResult);
        if (index < 0) index = graph.FindIndex(step => step.Action == SequenceStepAction.WaitSignal && sensorChannels.Contains(step.TargetId));
        if (index < 0) index = Math.Max(-1, graph.Count - 2);
        var matches = oldBaseline is null ? null : MatchGeneratedSteps(oldBaseline, graph);
        var ids = graph.Select(step => step.Id).Concat(robotSteps.Select(step => step.Id)).ToHashSet(StringComparer.Ordinal);
        var copies = robotSteps.Select(Copy).ToList();
        var successor = index < 0 ? graph.FirstOrDefault()?.Id : graph[index].NextStepId;
        for (int position = 0; position < copies.Count; position++)
        {
            var step = copies[position];
            step.NextStepId = position + 1 < copies.Count ? copies[position + 1].Id : successor;
            step.ErrorStepId = RemapValid(step.ErrorStepId);
            step.FailureStepId = RemapValid(step.FailureStepId);
        }
        if (index >= 0) graph[index].NextStepId = copies[0].Id;
        graph.InsertRange(index + 1, copies);

        string? RemapValid(string? id)
        {
            if (id is null) return null;
            if (matches?.TryGetValue(id, out var match) == true) id = match.Id;
            return ids.Contains(id) ? id : null;
        }
    }

    private static MachineUnitDefinition FindUnit(MachineProjectDocument project, string unitId) =>
        project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId)
            ?? throw new ArgumentException($"Unknown unit id '{unitId}'.", nameof(unitId));

    private static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument project) =>
        project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();

    // 필드가 우선이고, 처음 다시 만드는 옛 파일(SequenceGeneration 없음)만 다른 유닛의 Transfer 스텝에서 읽는다. 순환은 검증기가 보고하므로 한 단계만 본다.
    private static string? ResolveUpstream(MachineProjectDocument project, MachineUnitDefinition unit)
    {
        var id = unit.ReceiveFromUnitId;
        if (string.IsNullOrEmpty(id) && unit.SequenceGeneration is null)
            id = project.Sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId) && sequence.UnitId != unit.Id
                    && sequence.Steps.Any(step => step.Action == SequenceStepAction.TransferUnitWorkpiece && step.DestinationUnitId == unit.Id))
                .Select(sequence => sequence.UnitId).FirstOrDefault();
        return id != unit.Id && project.Stations.SelectMany(station => station.Units).Any(item => item.Id == id) ? id : null;
    }

    /// <param name="keepManualSteps">true면 R5ZL1 중복 빼기를 하지 않는다(저절로 다시 만들 때 사용자 스텝을 지우지 않는다). 바뀐 사용자 스텝은 결과의 ChangedManualStepIds에 담는다.</param>
    public static UnitSequenceMergeResult Merge(IReadOnlyList<SequenceStepDefinition>? baseline,
        IReadOnlyList<SequenceStepDefinition> current, IReadOnlyList<SequenceStepDefinition> generated, bool keepManualSteps = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(generated);
        var result = generated.Select(Copy).ToList();
        int edited = 0, manual = 0;
        var dropped = new List<string>();
        var changedManual = new HashSet<string>(StringComparer.Ordinal);
        var relinkedManual = new HashSet<string>(StringComparer.Ordinal);
        var currentById = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
        foreach (var step in current) currentById.TryAdd(step.Id, step);

        if (baseline is null)
        {
            var used = new HashSet<SequenceStepDefinition>();
            foreach (var step in result)
            {
                var match = current.FirstOrDefault(item => !used.Contains(item) && item.Action == step.Action && item.TargetId == step.TargetId && item.Name == step.Name);
                if (match is null) continue;
                used.Add(match);
                if (match.TimeoutMs != step.TimeoutMs) { step.TimeoutMs = match.TimeoutMs; edited++; }
                if (match.ExpectedTargetId != step.ExpectedTargetId) { step.ExpectedTargetId = match.ExpectedTargetId; edited++; }
                if (match.ExpectedState != step.ExpectedState) { step.ExpectedState = match.ExpectedState; edited++; }
                if (step.Action != SequenceStepAction.Delay && match.Parameter != step.Parameter) { step.Parameter = match.Parameter; edited++; }
            }
        }
        else
        {
            var baselineById = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
            foreach (var step in baseline) baselineById.TryAdd(step.Id, step);
            var counterparts = MatchGeneratedSteps(baselineById.Values, result);

            // 1. 사용자가 지운 생성 스텝: 결과에서 빼고 그 스텝을 가리키던 연결을 빠진 스텝의 다음으로 잇는다.
            var removedIds = baseline.Where(step => !currentById.ContainsKey(step.Id) && counterparts.ContainsKey(step.Id)
                    && step.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.Complete))
                .Select(step => counterparts[step.Id].Id).ToHashSet(StringComparer.Ordinal);
            var removedSteps = result.Where(step => removedIds.Contains(step.Id)).ToList();
            foreach (var gone in removedSteps)
            {
                var replacement = FollowPast(gone.NextStepId, removedIds, result);
                foreach (var step in result)
                {
                    if (step.NextStepId == gone.Id) step.NextStepId = replacement;
                    if (step.FailureStepId == gone.Id) step.FailureStepId = replacement;
                }
            }
            result.RemoveAll(step => removedIds.Contains(step.Id));

            // 2. 사용자 수정은 생성 ID가 바뀌어도 새 대응 스텝으로 옮긴다.
            foreach (var (id, step) in counterparts)
            {
                if (!currentById.TryGetValue(id, out var after)) continue;
                var before = baselineById[id];
                if (before.Name != after.Name) { step.Name = after.Name; edited++; }
                if (before.NameMode != after.NameMode) { step.NameMode = after.NameMode; edited++; }
                if (before.TeachingPositionName != after.TeachingPositionName) { step.TeachingPositionName = after.TeachingPositionName; edited++; }
                if (before.Parameter != after.Parameter) { step.Parameter = after.Parameter; edited++; }
                if (before.ProcessName != after.ProcessName) { step.ProcessName = after.ProcessName; edited++; }
                if (before.ArrayMove != after.ArrayMove) { step.ArrayMove = after.ArrayMove; edited++; }
                if (before.AnySignal != after.AnySignal) { step.AnySignal = after.AnySignal; edited++; }
                if (!(before.AdditionalSignals ?? []).SequenceEqual(after.AdditionalSignals ?? []))
                {
                    step.AdditionalSignals = after.AdditionalSignals?.ToList();
                    edited++;
                }
                if (before.TimeoutMs != after.TimeoutMs) { step.TimeoutMs = after.TimeoutMs; edited++; }
                if (before.WaitForAxisCompletion != after.WaitForAxisCompletion) { step.WaitForAxisCompletion = after.WaitForAxisCompletion; edited++; }
                if (before.EjectionDelayMilliseconds != after.EjectionDelayMilliseconds) { step.EjectionDelayMilliseconds = after.EjectionDelayMilliseconds; edited++; }
                if (before.ExpectedTargetId != after.ExpectedTargetId) { step.ExpectedTargetId = after.ExpectedTargetId; edited++; }
                if (before.ExpectedState != after.ExpectedState) { step.ExpectedState = after.ExpectedState; edited++; }
                if (before.ScanSign != after.ScanSign) { step.ScanSign = after.ScanSign; edited++; }
                if (before.MaterialPositionId != after.MaterialPositionId) { step.MaterialPositionId = after.MaterialPositionId; edited++; }
                if (before.WaitForHandoffAcknowledgement != after.WaitForHandoffAcknowledgement) { step.WaitForHandoffAcknowledgement = after.WaitForHandoffAcknowledgement; edited++; }
                if (before.ExtensionData is not null || after.ExtensionData is not null)
                {
                    foreach (var key in before.ExtensionData?.Keys ?? Enumerable.Empty<string>())
                        if (after.ExtensionData?.ContainsKey(key) != true && step.ExtensionData?.Remove(key) == true) edited++;
                    if (after.ExtensionData is { } data)
                        foreach (var (key, value) in data)
                        {
                            if (before.ExtensionData?.TryGetValue(key, out var old) == true && old.GetRawText() == value.GetRawText()) continue;
                            (step.ExtensionData ??= new())[key] = value;
                            edited++;
                        }
                }
                if (before.MarkText != after.MarkText) { step.MarkText = after.MarkText; edited++; }
                if (before.CorrectionCaptureStepId != after.CorrectionCaptureStepId) { step.CorrectionCaptureStepId = Remap(after.CorrectionCaptureStepId); edited++; }
                if (before.MaxCorrections != after.MaxCorrections) { step.MaxCorrections = after.MaxCorrections; edited++; }
                if (before.ErrorStepId != after.ErrorStepId) { step.ErrorStepId = Remap(after.ErrorStepId); edited++; }
            }

            // 3. 사용자가 손으로 넣은 스텝: 앞 스텝 바로 뒤에 같은 연결 다리로 끼운다.
            var inserted = new List<(SequenceStepDefinition Step, SequenceStepDefinition Authored)>();
            for (int index = 0; index < current.Count; index++)
            {
                var added = current[index];
                if (baselineById.ContainsKey(added.Id)) continue;
                // R5ZL1: 새로 만든 시퀀스의 같은 일(종류 · 대상 · 값 · 이름) 스텝과 같은 자리(바로 앞이거나 같은 다음 스텝으로 이어짐)에 있을 때만 뺀다.
                // 다른 사용자 스텝과는 비교하지 않는다(G 3장 1번: 손으로 넣은 X 100 이동 두 번 중 하나가 지워졌다). 저절로 다시 만들 때는 빼지 않는다.
                if (!keepManualSteps && added.NameMode != SequenceStepNameMode.Custom && DuplicatesGeneratedStepInPlace(added))
                {
                    dropped.Add(added.Id);
                    continue;
                }

                var copy = Copy(added);
                copy.NextStepId = Remap(copy.NextStepId);
                copy.FailureStepId = Remap(copy.FailureStepId);
                copy.ErrorStepId = Remap(copy.ErrorStepId);
                var predecessor = PredecessorOf(added, index);
                // 앞 스텝이 중복으로 빠졌으면 그 앞으로 거슬러 올라가 같은 갈래에 끼운다(맨 뒤 배출 앞에 끼워 순환이 생기지 않게).
                var via = added.Id;
                var walked = new HashSet<string>(StringComparer.Ordinal);
                while (predecessor is not null && dropped.Contains(predecessor.Id) && walked.Add(predecessor.Id))
                {
                    via = predecessor.Id;
                    predecessor = PredecessorOf(predecessor, IndexOfReference(predecessor));
                }
                var anchorId = Remap(predecessor?.Id);
                var anchor = result.FirstOrDefault(step => step.Id == anchorId);
                if (anchor is not null)
                {
                    // 앞 스텝의 두 다리(Next · Failure)가 모두 이 스텝을 가리켰으면 두 다리 모두 다시 잇는다(판정 대기는 Failure = Next).
                    bool onFailure = predecessor!.FailureStepId == via;
                    bool onNext = predecessor.NextStepId == via || !onFailure;
                    // R5ZJ6: 손으로 넣은 분기(NG 경로가 비어 FailureStepId가 첫 푸셔 스텝)가 이미 이 스텝을 가리키는 다리라면, 그 다리 값은 자기 자신이다. 이때는 원래 Next(NG 경로 끝)를 지킨다.
                    var leg = onNext ? anchor.NextStepId : anchor.FailureStepId;
                    copy.NextStepId = leg == added.Id ? copy.NextStepId : leg;
                    if (onNext) anchor.NextStepId = copy.Id;
                    if (onFailure) anchor.FailureStepId = copy.Id;
                    result.Insert(result.IndexOf(anchor) + 1, copy);
                }
                else
                {
                    // 이전 자동 푸셔가 사라졌더라도 수동 NG 동작을 OK 배출 앞에 붙이지 않는다.
                    var target = added.Id.StartsWith("ng-pusher.", StringComparison.Ordinal)
                        ? result.FirstOrDefault(step => step.Id == "auto.ng.eject" && step.Action == SequenceStepAction.EjectUnitWorkpiece)
                        : FirstOnMainPath(result, SequenceStepAction.EjectUnitWorkpiece);
                    target ??= result.LastOrDefault(step => step.Action == SequenceStepAction.Complete);
                    if (target is null)
                    {
                        result.Add(copy);
                    }
                    else
                    {
                        var before = result.FirstOrDefault(step => step.NextStepId == target.Id);
                        copy.NextStepId = target.Id;
                        if (before is not null) before.NextStepId = copy.Id;
                        result.Insert(result.IndexOf(target), copy);
                    }
                }

                inserted.Add((copy, added));
                manual++;
            }

            var survivingIds = result.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            var conflicts = new List<UnitSequenceManualTransitionConflict>();
            foreach (var (step, authored) in inserted)
            {
                if (authored.NextStepId is { } next)
                    step.NextStepId = ResolveManualTransition(step, "Next", next);
                if (authored.FailureStepId is { } failure)
                    step.FailureStepId = ResolveManualTransition(step, "Failure", failure);
            }
            if (conflicts.Count > 0)
                return new UnitSequenceMergeResult(current.Select(Copy).ToList(), 0, 0, [], [])
                {
                    UnresolvedManualTransitions = conflicts
                };

            foreach (var (id, step) in counterparts)
            {
                if (!survivingIds.Contains(step.Id) || !currentById.TryGetValue(id, out var authored)) continue;
                var before = baselineById[id];
                if (before.NextStepId != authored.NextStepId && CanKeepEdge(authored.NextStepId))
                {
                    step.NextStepId = Remap(authored.NextStepId);
                    edited++;
                }
                if (before.FailureStepId != authored.FailureStepId && CanKeepEdge(authored.FailureStepId))
                {
                    step.FailureStepId = Remap(authored.FailureStepId);
                    edited++;
                }
            }

            // 4. 바뀐 사용자 스텝: 사용자 스텝(기준선에 없는 스텝)이 빠졌거나, 사용자 스텝에서 나가거나 들어오는 연결 · 사용자가 바꾼 생성 스텝 연결이
            // 결과에서 같은 대상을 가리키지 않으면 담는다. 비어 있지 않으면 저절로 다시 만드는 호출자가 적용하지 않고 확인을 받는다.
            var resultById = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
            foreach (var step in result) resultById.TryAdd(step.Id, step);
            var manualIds = current.Where(step => !baselineById.ContainsKey(step.Id)).Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var step in current)
            {
                bool isManual = manualIds.Contains(step.Id);
                var newId = isManual ? step.Id : counterparts.GetValueOrDefault(step.Id)?.Id;
                SequenceStepDefinition? after = null;
                if (newId is not null) resultById.TryGetValue(newId, out after);
                if (isManual && after is null)
                {
                    changedManual.Add(step.Id);
                    continue;
                }
                var original = isManual ? null : baselineById[step.Id];
                for (int kind = 0; kind < 3; kind++)
                {
                    var authored = LinkOf(step, kind);
                    bool userEdge = isManual || authored is not null && manualIds.Contains(authored) || original is not null && LinkOf(original, kind) != authored;
                    // 다음(Next)이 비어 있으면 목록 순서를 뜻하므로 병합이 앞 스텝의 다리로 채워도 바뀐 것으로 보지 않는다.
                    if (!userEdge || kind == 0 && authored is null) continue;
                    var expected = authored is null ? null : Remap(authored);
                    if (after is not null && LinkOf(after, kind) == expected && (expected is null || resultById.ContainsKey(expected))) continue;
                    changedManual.Add(isManual || authored is null || !manualIds.Contains(authored) ? step.Id : authored);
                }
            }
            foreach (var id in changedManual)
                if (manualIds.Contains(id) ? resultById.ContainsKey(id) : counterparts.TryGetValue(id, out var survivor) && resultById.ContainsKey(survivor.Id))
                    relinkedManual.Add(id);

            // 5. 저절로 다시 만들 때는 지금 있던 스텝의 목록 순서(화면 번호)를 지킨다. 새로 생긴 생성 스텝은 결과에서 바로 앞 스텝 뒤에 둔다.
            if (keepManualSteps)
            {
                var origin = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < current.Count; i++)
                {
                    var id = manualIds.Contains(current[i].Id) ? current[i].Id : counterparts.GetValueOrDefault(current[i].Id)?.Id;
                    if (id is not null) origin.TryAdd(id, i);
                }
                var ordered = result.Where(step => origin.ContainsKey(step.Id)).OrderBy(step => origin[step.Id]).ToList();
                for (int i = 0; i < result.Count; i++)
                {
                    var step = result[i];
                    if (origin.ContainsKey(step.Id)) continue;
                    var before = result.FirstOrDefault(item => item.NextStepId == step.Id && ordered.Contains(item)) ?? (i > 0 ? result[i - 1] : null);
                    ordered.Insert(before is null ? 0 : ordered.IndexOf(before) + 1, step);
                }
                result = ordered;
            }

            string? Remap(string? id) => id is not null && counterparts.TryGetValue(id, out var counterpart) ? counterpart.Id : id;
            bool CanKeepEdge(string? id) => id is null || survivingIds.Contains(Remap(id)!);

            SequenceStepDefinition? PredecessorOf(SequenceStepDefinition step, int index) =>
                current.FirstOrDefault(item => item.NextStepId == step.Id || item.FailureStepId == step.Id) ?? (index > 0 ? current[index - 1] : null);

            int IndexOfReference(SequenceStepDefinition step)
            {
                for (int i = 0; i < current.Count; i++) if (ReferenceEquals(current[i], step)) return i;
                return -1;
            }

            // 생성 스텝 D와 같은 일이고, 이 스텝이 D 바로 앞이거나 D와 같은 다음 스텝으로 이어지면(연달아 같은 일을 두 번 하는 자리) true.
            bool DuplicatesGeneratedStepInPlace(SequenceStepDefinition added)
            {
                var next = Remap(added.NextStepId);
                if (added.AnySignal || added.AdditionalSignals is { Count: > 0 } || added.ArrayMove is not null || !string.IsNullOrEmpty(added.ProcessName))
                    return false;
                return generated.Any(step => step.Action == added.Action && step.TargetId == added.TargetId && step.Parameter == added.Parameter && step.Name == added.Name
                    && result.Any(kept => kept.Id == step.Id)
                    && (step.Id == next || next is not null && step.NextStepId == next));
            }

            string? ResolveManualTransition(SequenceStepDefinition step, string transition, string target)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                string? candidate = target;
                while (candidate is not null && visited.Add(candidate))
                {
                    string mapped = Remap(candidate)!;
                    if (survivingIds.Contains(mapped))
                    {
                        bool validLoop = step.Action != SequenceStepAction.Loop || transition != "Failure" ||
                            result.FindIndex(item => item.Id == mapped) < result.IndexOf(step);
                        if (validLoop && (candidate == target || mapped != step.Id)) return mapped;
                        break;
                    }

                    var old = currentById.GetValueOrDefault(candidate) ?? baselineById.GetValueOrDefault(candidate);
                    if (old is null) break;
                    var links = new[] { old.NextStepId, old.FailureStepId, old.ErrorStepId }
                        .Where(id => id is not null).Distinct(StringComparer.Ordinal).ToArray();
                    candidate = links.Length == 1 ? links[0] : null;
                }

                conflicts.Add(new UnitSequenceManualTransitionConflict(step.Id, transition, target));
                return null;
            }
        }

        var ids = result.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var step in result)
            if (step.ErrorStepId is not null && !ids.Contains(step.ErrorStepId)) step.ErrorStepId = null;
        var removed = current.Select(step => step.Id).Where(id => !ids.Contains(id)).ToList();
        // 기준선이 없으면(처음 만들기) 지금 스텝은 모두 사용자 스텝이다. 같은 ID · 같은 연결로 남지 않는 스텝은 바뀐다.
        if (baseline is null)
            foreach (var step in current.Where(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)))
                if (result.FirstOrDefault(item => item.Id == step.Id) is not { } kept || kept.NextStepId != step.NextStepId || kept.FailureStepId != step.FailureStepId)
                {
                    changedManual.Add(step.Id);
                    if (ids.Contains(step.Id)) relinkedManual.Add(step.Id);
                }
        return new UnitSequenceMergeResult(result, edited, manual, removed, dropped)
        {
            ChangedManualStepIds = current.Select(step => step.Id).Where(changedManual.Contains).Distinct(StringComparer.Ordinal).ToList(),
            RelinkedManualStepIds = current.Select(step => step.Id).Where(relinkedManual.Contains).Distinct(StringComparer.Ordinal).ToList()
        };
    }

    public static IReadOnlyList<UnitSequenceValueChoice> ReviewManualValues(IReadOnlyList<SequenceStepDefinition>? baseline,
        IReadOnlyList<SequenceStepDefinition> current, IReadOnlyList<SequenceStepDefinition> generated)
    {
        if (baseline is null) return [];

        var currentById = current.GroupBy(step => step.Id, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        var counterparts = MatchGeneratedSteps(baseline, generated, requireUnique: true);
        var choices = new List<UnitSequenceValueChoice>();
        foreach (var before in baseline)
        {
            if (!currentById.TryGetValue(before.Id, out var after) || !counterparts.TryGetValue(before.Id, out var next)
                || before.Action != after.Action || before.Action != next.Action
                || before.TargetId != after.TargetId || before.TargetId != next.TargetId) continue;

            if (before.Action == SequenceStepAction.MoveAxis)
            {
                if (!TryReadMoveValue(before.Parameter, out var oldPosition) || !TryReadMoveValue(after.Parameter, out var currentPosition)
                    || !TryReadMoveValue(next.Parameter, out var generatedPosition)) continue;

                var currentValue = (currentPosition, after.TeachingPositionName);
                if (currentValue == (oldPosition, before.TeachingPositionName)
                    || currentValue == (generatedPosition, next.TeachingPositionName)) continue;

                choices.Add(new(before.Id, next.Id, before.Action, before.TargetId, before.Parameter, after.Parameter,
                    next.Parameter, before.TeachingPositionName, after.TeachingPositionName, next.TeachingPositionName));
            }
            else if (HasReviewableTimeout(before.Action) && before.TimeoutMs != after.TimeoutMs && next.TimeoutMs != after.TimeoutMs)
            {
                choices.Add(new(before.Id, next.Id, before.Action, before.TargetId, before.TimeoutMs.ToString(CultureInfo.InvariantCulture),
                    after.TimeoutMs.ToString(CultureInfo.InvariantCulture), next.TimeoutMs.ToString(CultureInfo.InvariantCulture)));
            }
        }
        return choices;
    }

    public static bool TryUseGeneratedValue(SequenceStepDefinition retained, UnitSequenceValueChoice choice)
    {
        if (retained.Id != choice.GeneratedStepId || retained.Action != choice.Action || retained.TargetId != choice.TargetId)
            return false;

        if (choice.Action == SequenceStepAction.MoveAxis)
        {
            if (retained.Parameter != choice.Current || retained.TeachingPositionName != choice.CurrentTeachingName
                || !TryReadMoveValue(choice.Generated, out _)) return false;

            retained.Parameter = choice.Generated;
            retained.TeachingPositionName = choice.GeneratedTeachingName;
            return true;
        }

        if (!HasReviewableTimeout(choice.Action) || retained.TimeoutMs.ToString(CultureInfo.InvariantCulture) != choice.Current
            || !int.TryParse(choice.Generated, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timeout)) return false;

        retained.TimeoutMs = timeout;
        return true;
    }

    private static bool TryReadMoveValue(string parameter, out double position) =>
        double.TryParse(parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out position) && double.IsFinite(position);

    private static bool HasReviewableTimeout(SequenceStepAction action) => action is SequenceStepAction.WaitSignal
        or SequenceStepAction.Wait or SequenceStepAction.WaitAxisDone or SequenceStepAction.WaitAnalogRange or SequenceStepAction.WaitVisionResult;

    private static string? LinkOf(SequenceStepDefinition step, int kind) => kind switch
    {
        0 => step.NextStepId,
        1 => step.FailureStepId,
        _ => step.ErrorStepId
    };

    private static Dictionary<string, SequenceStepDefinition> MatchGeneratedSteps(IEnumerable<SequenceStepDefinition> baseline,
        IReadOnlyList<SequenceStepDefinition> generated, bool requireUnique = false)
    {
        var missing = baseline.ToList();
        var available = generated.ToList();
        var ambiguousIds = requireUnique ? DuplicateIds(missing).Concat(DuplicateIds(available)).ToHashSet(StringComparer.Ordinal) : null;
        var matches = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
        Match((before, after) => before.Id == after.Id);
        Match((before, after) => before.Action == after.Action && before.TargetId == after.TargetId && before.Name == after.Name);
        Match((before, after) => before.Action == after.Action && before.TargetId == after.TargetId);
        return matches;

        void Match(Func<SequenceStepDefinition, SequenceStepDefinition, bool> corresponds)
        {
            for (int i = 0; i < missing.Count;)
            {
                var before = missing[i];
                var after = available.FirstOrDefault(step => corresponds(before, step));
                if (after is null) { i++; continue; }
                if (ambiguousIds is not null && (ambiguousIds.Contains(before.Id) || ambiguousIds.Contains(after.Id)
                    || available.Count(step => corresponds(before, step)) != 1
                    || missing.Count(step => corresponds(step, after)) != 1))
                {
                    i++;
                    continue;
                }
                matches.Add(before.Id, after);
                available.Remove(after);
                missing.RemoveAt(i);
            }
        }

        static IEnumerable<string> DuplicateIds(List<SequenceStepDefinition> steps) => steps
            .GroupBy(step => step.Id, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key);
    }

    private static string? FollowPast(string? id, HashSet<string> removedIds, List<SequenceStepDefinition> steps)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (id is not null && removedIds.Contains(id) && visited.Add(id))
            id = steps.FirstOrDefault(step => step.Id == id)?.NextStepId;
        return id;
    }

    // 투입 직후 수동 감지 대기가 이미 있으면 새 자동 대기만 기준선에서 뺀다. 뒤쪽 재검사와 사용자가 반복한 대기는 그대로 둔다.
    private static UnitSequenceGenerationResult KeepExplicitFixedProductWaits(UnitSequenceGenerationResult generation,
        List<SequenceStepDefinition> current, IReadOnlyList<SequenceStepDefinition> baseline)
    {
        if (generation.Steps is not [var feed, { Action: SequenceStepAction.WaitSignal }, ..]
            || feed.Action is not (SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece)) return generation;

        var next = current.Find(step => step.Id == feed.Id)?.NextStepId;
        var manual = new HashSet<SequenceStepDefinition>();
        while (next is not null && current.Find(step => step.Id == next) is { Action: SequenceStepAction.WaitSignal } wait
            && !baseline.Any(step => step.Id == wait.Id) && manual.Add(wait))
            next = wait.NextStepId;
        if (manual.Count == 0) return generation;

        var steps = generation.Steps.ToList();
        for (int i = 1; i < steps.Count && steps[i].Action == SequenceStepAction.WaitSignal; i++)
        {
            var generated = steps[i];
            if (!generated.Id.EndsWith(".detect", StringComparison.Ordinal) || steps[i - 1].NextStepId != generated.Id) break;
            if (current.Exists(step => step.Id == generated.Id)
                || !manual.Any(step => step.TargetId == generated.TargetId && step.Parameter == generated.Parameter
                    && !(step.AnySignal && step.AdditionalSignals is { Count: > 0 }))) continue;
            steps[i - 1] = Copy(steps[i - 1]);
            steps[i - 1].NextStepId = generated.NextStepId;
            steps.RemoveAt(i);
            i--;
        }
        return generation with { Steps = steps };
    }

    // ‘NG 배출에 사용’으로 직접 추가한 네 동작은 한 묶음이다. 동일한 동작을 생성기가
    // 새로 선택하면 자동 행만 빼고 수동 행의 ID, 이름, 대기 시간과 편집 소유권을 유지한다.
    private static UnitSequenceGenerationResult KeepExplicitNgPusher(UnitSequenceGenerationResult generation,
        List<SequenceStepDefinition> current, IReadOnlyList<SequenceStepDefinition> baseline)
    {
        var steps = generation.Steps.ToList();
        int exit = steps.FindIndex(step => step.Id == "auto.ng.eject");
        int prior = current.FindIndex(step => step.Id == "auto.ng.eject");
        if (exit < 5 || prior < 4 || steps[exit - 4].Action != SequenceStepAction.SetSignal ||
            !steps[exit - 4].Id.EndsWith(".extend", StringComparison.Ordinal)) return generation;
        for (int offset = 4; offset > 0; offset--)
        {
            var manual = current[prior - offset];
            var generated = steps[exit - offset];
            if (!manual.Id.StartsWith("ng-pusher.", StringComparison.Ordinal) || baseline.Any(old => old.Id == manual.Id)
                || manual.NextStepId != current[prior - offset + 1].Id || generated.NextStepId != steps[exit - offset + 1].Id
                || manual.Action != generated.Action || manual.TargetId != generated.TargetId || manual.Parameter != generated.Parameter)
                return generation;
        }
        if (steps[exit - 5].NextStepId != steps[exit - 4].Id) return generation;
        steps[exit - 5] = Copy(steps[exit - 5]);
        steps[exit - 5].NextStepId = steps[exit].Id;
        steps.RemoveRange(exit - 4, 4);
        return generation with { Steps = steps };
    }

    private static SequenceStepDefinition? FirstOnMainPath(List<SequenceStepDefinition> steps, SequenceStepAction action)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var step = steps.FirstOrDefault(); step is not null && visited.Add(step.Id); step = steps.FirstOrDefault(item => item.Id == step.NextStepId))
            if (step.Action == action) return step;
        return null;
    }

    private static SequenceStepDefinition Copy(SequenceStepDefinition step) => new()
    {
        Id = step.Id,
        ProcessName = step.ProcessName,
        ArrayMove = step.ArrayMove,
        AnySignal = step.AnySignal,
        AdditionalSignals = step.AdditionalSignals?.ToList(),
        Name = step.Name,
        NameMode = step.NameMode,
        TeachingPositionName = step.TeachingPositionName,
        GeneratedVisionAggregation = step.GeneratedVisionAggregation,
        Action = step.Action,
        TargetId = step.TargetId,
        Parameter = step.Parameter,
        WaitForAxisCompletion = step.WaitForAxisCompletion,
        EjectionDelayMilliseconds = step.EjectionDelayMilliseconds,
        ScanSign = step.ScanSign,
        DestinationUnitId = step.DestinationUnitId,
        MaterialPositionId = step.MaterialPositionId,
        WaitForHandoffAcknowledgement = step.WaitForHandoffAcknowledgement,
        ExtensionData = step.ExtensionData is null ? null : new(step.ExtensionData),
        MarkText = step.MarkText,
        CorrectionCaptureStepId = step.CorrectionCaptureStepId,
        MaxCorrections = step.MaxCorrections,
        WorkpieceComponentId = step.WorkpieceComponentId,
        TimeoutMs = step.TimeoutMs,
        NextStepId = step.NextStepId,
        ErrorStepId = step.ErrorStepId,
        FailureStepId = step.FailureStepId,
        ExpectedTargetId = step.ExpectedTargetId,
        ExpectedState = step.ExpectedState
    };

    private static Builder CreateBuilder(MachineProjectDocument project, MachineUnitDefinition unit, List<LayoutComponentDefinition> parts,
        IReadOnlyCollection<string>? declined, Func<string, string, string>? stepName) =>
        UnitSequenceGenerationContributors.Equipment?.CreateBuilder(project, unit, parts, declined, stepName)
        ?? new Builder(project, unit, parts, declined, stepName);

    internal class Builder
    {
        protected readonly MachineProjectDocument _project;
        protected readonly MachineUnitDefinition _unit;
        protected readonly List<LayoutComponentDefinition> _parts;
        private readonly IReadOnlyCollection<string>? _declined;
        private readonly Func<string, string, string>? _stepName;
        protected readonly LayoutComponentDefinition? _feed;
        protected LayoutComponentDefinition? _conveyor;
        private DeviceDefinition? _conveyorDevice;
        private double _speed;
        // 로봇 이재 유닛에서 지금 단계의 컨베이어(부품 소속 판정)와 제품이 놓인 Y. 이재가 아니면 null.
        protected LayoutComponentDefinition? _stage = null;
        protected double? _carrierY = null;
        protected readonly HashSet<string> _usedParts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _lineScanWithoutConveyor = new(StringComparer.Ordinal);
        private readonly HashSet<string> _outOfView = new(StringComparer.Ordinal);  // R5J0: 고정 제품 자리가 시야 밖이라 만들지 않은 카메라
        private UnitSequenceGenerationNote? _holdNote;  // R5Q6: 스토퍼 · 클램프 스텝을 넣었다는 알림
        protected readonly Dictionary<string, UnitSequenceUnusedReason> _robotReasons = new(StringComparer.Ordinal);
        protected readonly List<UnitSequenceGenerationWarning> _warnings = [];
        private readonly Dictionary<string, UnitSequenceTargetSource> _targetSources = new(StringComparer.Ordinal);

        // R5Z52: 자동 생성 "검사 위치 이동" 스텝 ID별 값 출처. 촬영 위치 격자(여러 위치) 스텝은 R5B1 대상이 아니라 넣지 않는다.
        internal IReadOnlyDictionary<string, UnitSequenceTargetSource> TargetSources => _targetSources;
        private readonly List<UnitSequenceCameraFovEdit> _fovEdits = [];
        private readonly List<UnitSequenceGenerationNote> _fovNotes = [];
        protected readonly string? _upstreamId;
        protected readonly MachineUnitDefinition? _sendTo;
        protected double _lastStopX;
        protected readonly HashSet<string> _usedExits = new(StringComparer.Ordinal);
        protected List<LayoutComponentDefinition> _exits = [];
        protected bool _idRule;
        private bool _ngBranchBuilt;
        protected bool _conveyorOn;
        protected LayoutComponentDefinition? _robotB = null;  // R6A5: 로봇 이재로 제품이 놓이는 컨베이어 B(OK 놓기 · 양품 배출 스텝 이름에 표시)
        private List<LayoutComponentDefinition> _stoppers = [];
        private List<LayoutComponentDefinition> _clamps = [];
        protected List<string> _lightOrder = [];
        protected LayoutComponentDefinition? _table = null;

        public Builder(MachineProjectDocument project, MachineUnitDefinition unit, List<LayoutComponentDefinition> parts,
            IReadOnlyCollection<string>? declined, Func<string, string, string>? stepName)
        {
            (_project, _unit, _parts, _declined, _stepName) = (project, unit, parts, declined, stepName);
            _feed = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition);
            UseConveyor(FeedConveyor(parts, part => Device(part)?.Conveyor is not null));
            _upstreamId = ResolveUpstream(project, unit);
            // shortcut: 컨베이어 없는 보내는 유닛은 연결을 무시하고 배출 — 호출자(C4)가 auto.transfer가 없음을 보고 알린다
            if (_conveyor is not null)
                _sendTo = project.Stations.SelectMany(station => station.Units).FirstOrDefault(other => other.Id != unit.Id && ResolveUpstream(project, other) == unit.Id);
        }

        protected void UseConveyor(LayoutComponentDefinition? conveyor)
        {
            _conveyor = conveyor;
            _conveyorDevice = conveyor is null ? null : Device(conveyor);
            var speed = _conveyorDevice?.Conveyor;
            _speed = speed is { HasAuthoredSpeed: false } ? MissingAuthoredGenerationSpeed
                : speed?.SpeedUnitsPerSecond is > 0 and var authored ? authored : DefaultSpeed;
        }

        public UnitSequenceGenerationResult Build()
        {
            // 0-e: 고정 지그 로봇 · 인덱스 테이블처럼 유닛 전체를 다른 규칙으로 만드는 경우는 등록된 기여가 먼저 고른다.
            var context = new UnitSequenceGenerationContext(_project, _unit.Id, _unit, _parts, _declined, _stepName) { LayoutRules = this };
            foreach (var contributor in UnitSequenceGenerationContributors.For(UnitSequenceGenerationStage.LayoutRules))
                if (contributor.TryGenerate(context) is { } contributed) return contributed;
            return BuildFromLayoutRules();
        }

        public virtual FixedJigRobotSetup? FixedJigRobot() => null;
        public bool IsRobotInspectUnit() => RobotInspectCamera() is not null;
        protected virtual bool TryBuildRobotTransfer(List<SequenceStepDefinition> steps) => false;
        protected virtual LayoutComponentDefinition? RobotInspectCamera() => null;

        protected virtual UnitSequenceGenerationResult? FinishEquipmentInspection(
            LayoutComponentDefinition? inspectCamera, List<LayoutComponentDefinition> ngExits, LayoutComponentDefinition? okExit,
            LayoutComponentDefinition? autoExit, LayoutComponentDefinition? ngExit, List<LayoutComponentDefinition> exits,
            List<(LayoutComponentDefinition Part, LayoutComponentDefinition? Stage, double StopX)> cameras,
            HashSet<string> downstreamCameras, List<SequenceStepDefinition> main, int captureEnd, SequenceStepDefinition complete,
            List<UnitSequenceComponentProposal> proposals, int segmentCount, bool hasBranch) => null;

        private UnitSequenceGenerationResult BuildFromLayoutRules()
        {
            _lastStopX = _feed is not null ? LocalX(_feed) : _conveyor is not null ? -(_conveyor.Size.Width - CarrierLength) / 2 : 0;

            var robotSteps = new List<SequenceStepDefinition>();
            if (_conveyor is not null) TryBuildRobotTransfer(robotSteps);

            var exits = _parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && InStage(part)).ToList();
            var okExit = PickOkExit(exits);
            var allCameras = _parts.Where(part => part.Kind == LayoutComponentKind.Camera && Device(part)?.Camera is not null && InStage(part) && !LineScanWithoutConveyor(part))
                .Select(part => (Part: part, Stage: MountedStage(part)))
                .Select(item => (item.Part, item.Stage, StopX: item.Stage is not null ? 0 : LocalX(item.Part)))
                .ToList();
            bool fixedJigOrder = _unit.FixedJigEnabled == true && _conveyor is null && _table is null && robotSteps.Count == 0;
            if (!fixedJigOrder) allCameras = allCameras.OrderBy(item => item.StopX).ToList();
            // R5Z61 takes precedence over the downstream-exit and fixed-product FOV filters.
            bool fixedJigAll = fixedJigOrder && _sendTo is null && allCameras.Count >= 2
                && allCameras.All(item => item.Stage is null) && !_parts.Any(part => part.Kind == LayoutComponentKind.LinearStage);
            // 보내는 유닛은 배출하지 않으므로 하류 판정을 하지 않는다. 배출 위치는 OK · auto 중 영역 끝이 가장 하류인 값을 기준으로 한다.
            double lastExitEnd = _sendTo is null && !fixedJigAll
                ? exits.Where(part => RouteOf(part) is "OK" or "auto").Select(part => LocalX(part) + part.Size.Width / 2).DefaultIfEmpty(double.PositiveInfinity).Max()
                : double.PositiveInfinity;
            var cameras = allCameras.Where(item => item.StopX <= lastExitEnd).ToList();
            var downstreamCameras = allCameras.Where(item => item.StopX > lastExitEnd).Select(item => item.Part.Id).ToHashSet(StringComparer.Ordinal);
            // R5J0: 컨베이어가 없는 고정 지그 유닛에서 R5Z61이 아닌 경우(축이 있음)는 첫 카메라와 고정 제품 자리가 시야 안인 고정 카메라만 만든다. 시야 밖 카메라는 쓰이지 않은 장치(NoConveyor)로 알린다.
            // 축 장착 · 지그 스캔 카메라는 축이 제품 자리에 맞추므로 시야로 가리지 않는다.
            if (_unit.FixedJigEnabled == true && _conveyor is null && !fixedJigAll && cameras.Count > 1)
            {
                var spot = FixedProductSpot();
                _outOfView.UnionWith(cameras.Skip(1).Where(item => item.Stage is null && JigScanStage(item.Part) is null
                    && JigGridStage(item.Part) is null && !FieldContains(item.Part, spot)).Select(item => item.Part.Id));
                cameras = cameras.Where(item => !_outOfView.Contains(item.Part.Id)).ToList();
            }
            // 고정 라인스캔 유닛(시안 LS): 컨베이어(회전 0)이고 모든 카메라가 스캔 길이를 가지며 축에 장착되지 않았다. 섞인 유닛은 기존 규칙(정지 뒤 촬영)이다.
            bool lineScan = _conveyor is not null && _conveyor.Transform.RotationDegrees == 0 && cameras.Count > 0 && cameras.All(item => item.Stage is null && Device(item.Part)!.Camera!.ScanLength > 0);
            bool hardwareScan = cameras.Any(item => HardwareLineScanProfile.IsEnabled(Device(item.Part)));
            var cylinders = _parts.Where(part => part.Kind == LayoutComponentKind.PneumaticCylinder && Device(part)?.Cylinder is not null && InStage(part))
                .OrderBy(LocalX).ToList();
            // 용도는 Preset으로 정한다. 푸셔 프리셋이 하나라도 있으면 그것만 푸셔 후보로 삼고, 없으면 일반 실린더를 쓴다(gripper · vacuum은 로봇 이재 규칙 전까지 쓰지 않음).
            (_stoppers, _clamps) = (cylinders.Where(part => part.Preset == "stopper").ToList(), cylinders.Where(part => part.Preset == "clamp").ToList());
            // R5Q6: 카메라 유닛에 스토퍼 · 클램프 스텝을 넣었다고 알림 끝에 붙인다(인자 = 장치 이름 목록).
            if (cameras.Count > 0 && _stoppers.Count + _clamps.Count > 0)
                _holdNote = new("R5Q6.Inserted", [string.Join(", ", _stoppers.Concat(_clamps).Select(part => string.IsNullOrEmpty(part.Name) ? part.Id : part.Name))]);
            var pushers = cylinders.Where(part => part.Preset == "pusher").ToList();
            var generalCylinders = cylinders.Where(part => part.Preset is not ("stopper" or "clamp" or "gripper" or "vacuum")).ToList();
            var pusherCandidates = pushers.Count > 0 ? pushers : generalCylinders.Where(part => part.Preset != "gen-act").ToList();
            // 같은 route의 배출 위치가 둘 이상이면 런타임 컴파일러가 유닛 ID 대상 배출을 오류로 보므로 배출 위치 ID를 대상으로 쓴다.
            // 이재 전 컨베이어에 전용 출구가 있으면 유닛 단위 판정이 이재 후의 공용 출구보다 그 출구를 먼저 고른다.
            bool hasOtherStageExit = _stage is not null && _parts.Any(part => part.Kind == LayoutComponentKind.ExitPosition && !exits.Contains(part));
            (_exits, _idRule) = (exits, hasOtherStageExit || exits.GroupBy(RouteOf).Any(group => group.Count() > 1));

            var main = new List<SequenceStepDefinition> { FirstStep() };
            AddFixedProductSensorWaits(main);
            main.AddRange(robotSteps);
            if (!hardwareScan || cameras.Any(item => !HardwareLineScanProfile.IsEnabled(Device(item.Part))))
                foreach (var stopper in _stoppers) AddExtend(main, stopper, "auto.");
            // 카메라 없는 유닛은 시안 순서(감지 · 정지 뒤 실린더)대로 센서를 먼저 기다린다. 센서마다 멈추지 않고 첫 센서에서 출발해 마지막 센서에서 한 번 멈춘다.
            // 배출 위치 영역 안 센서는 앞 묶음에서 빼고 배출 도착 대기에 남긴다(시안 905행).
            var frontExit = _sendTo is null ? okExit ?? exits.FirstOrDefault() : null;
            if (cameras.Count == 0 && SensorsBefore(double.PositiveInfinity, enabled: true)
                    .Where(item => frontExit is null || Math.Abs(item.StopPos - LocalX(frontExit)) > frontExit.Size.Width / 2).ToList() is { Count: > 0 } sensorsOnTheWay)
            {
                RunConveyor(main, "auto.", sensorsOnTheWay[0].Part, sensorsOnTheWay[^1].Part, sensorsOnTheWay, timerX: null, tolerance: 0);
                _lastStopX = sensorsOnTheWay[^1].StopPos;
            }

            int holdIndex = main.Count;  // R5Q6b: 센서 감지 뒤(없으면 투입 · 스토퍼 전진 뒤) 자리. 배출 쪽 이송이 없을 때 클램프가 들어가는 정지 자리.
            if (cameras.Count == 0 && generalCylinders.Count > 0) AddCylinder(main, generalCylinders[0], "auto.");

            var lights = cameras.Select(item => LightChannelOf(item.Part)).ToList();
            _lightOrder = lights.OfType<string>().Distinct().ToList();
            var homeStages = new List<LayoutComponentDefinition>();
            var stops = new List<double>();
            bool inspects = cameras.Any(item => Inspects(Device(item.Part)!));
            // R5ZK0: 컨베이어 · 테이블 · 로봇 · 축 · 보내기가 없는 고정 지그 유닛에 카메라가 둘 이상이면 [트리거 대기 → 조명 ON → 전부 촬영 → 조명 OFF → 판정 → 분기]로 만든다.
            if (fixedJigAll)
                return BuildFixedJigMultiCamera(main, cameras.Select(item => item.Part).ToList(), exits, cameras.Select(item => item.Stage), downstreamCameras);

            foreach (var (camera, stage, stopX) in cameras)
            {
                var cameraDevice = Device(camera)!;
                if (HardwareLineScanProfile.IsEnabled(cameraDevice))
                {
                    var entry = HardwareLineScanProfile.EntrySensors(_project, _parts, _unit.Id, cameraDevice.Camera!.TriggerInputChannelId).FirstOrDefault();
                    if (entry is null) continue;
                    double entryX = LocalX(entry) - (entry.Size.Width + CarrierLength) / 2;
                    RunConveyor(main, $"auto.{camera.Id}.", camera, camera, [(entry, entryX)], timerX: null, tolerance: 0, stop: false);
                    AddCapture(main, camera, lights, cameras.FindIndex(item => item.Part == camera));
                    _lastStopX = entryX + cameraDevice.Camera.ScanLength!.Value;
                    stops.Add(_lastStopX);
                    continue;
                }
                // shortcut: 런타임이 축에 실린 지그 스캔 이송을 아직 시뮬레이션하지 않는다, 지원되면 제거
                var jig = stage is null ? JigScanStage(camera) : null;
                var sensor = jig is null ? PickSensor(cameraDevice, stopX) : null;
                if (sensor is { } picked)
                {
                    RunConveyor(main, "auto.", camera, camera, [.. SensorsBefore(picked.StopPos, enabled: true), picked], timerX: null, tolerance: 0, stop: !lineScan);
                    _lastStopX = picked.StopPos;
                }
                else
                {
                    MoveConveyor(main, camera, stopX, 0, "auto.", mainPath: true, stop: !lineScan);
                    _lastStopX = stopX;
                }

                stops.Add(_lastStopX);
                int scanSign = 0;
                // 촬영 위치 수 N>1(시안 R5Q3): 위치마다 [축 이동 → 이동 완료 대기 → 촬영 → 판정]. N=1이면 plan이 비어 아래 기존 출력 그대로.
                var movingJig = stage is null ? JigGridStage(camera) : null;
                int warningsBeforeGrid = _warnings.Count;
                var plan = (stage ?? movingJig) is { } gridStage ? SpotPlan(camera, gridStage, movingJig is not null) : [];
                if (cameraDevice.Camera!.CaptureSpotCount == 6 && (plan.Count != 6 || _warnings.Count != warningsBeforeGrid
                    || plan.Select(point => string.Join(";", point.Select(target => $"{target.Stage.Id}:{Format(target.Target)}"))).Distinct(StringComparer.Ordinal).Count() != 6))
                {
                    _fovNotes.Add(new("Vision.SixSpotInvalid", [camera.Id]));
                    continue;
                }
                var scanStage = stage ?? jig ?? movingJig;
                if (scanStage is not null)
                {
                    if (plan.Count > 0) AddSpotMove(main, camera, plan[0], 0, homeStages);
                    else if (!(stage is not null && _conveyor is null && _table is null
                        && cameraDevice.Camera!.ScanLength is not > 0 && TryAddBareChainInspection(main, camera, stage, homeStages)))
                    {
                        var axisId = scanStage.BehaviorBindingId!;
                        _usedParts.Add(scanStage.Id);
                        if (!homeStages.Contains(scanStage)) homeStages.Add(scanStage);
                        if (jig is not null) WidenJigFieldOfView(camera, cameraDevice);
                        var kind = UnitSequenceTargetSourceKind.FixedProduct;
                        double scanEnd = jig is not null ? JigScanEnd(camera, jig) : InspectTarget(camera, scanStage, sensor is not null, out kind);
                        double moveTo = ScanStart(scanStage, scanEnd, cameraDevice.Camera!.ScanLength ?? 0, out scanSign);
                        _targetSources[$"auto.{camera.Id}.inspect-move"] = new(kind, moveTo);
                        main.Add(Step($"auto.{camera.Id}.inspect-move", "inspect-move", scanStage.Name, SequenceStepAction.MoveAxis, axisId, Format(moveTo)));
                        main.Add(Step($"auto.{camera.Id}.inspect-wait", "inspect-wait", scanStage.Name, SequenceStepAction.WaitAxisDone, axisId, timeout: MotionTimeoutMs));
                    }
                }

                if (camera == cameras[0].Part) foreach (var clamp in _clamps) AddExtend(main, clamp, "auto.");
                int spotTotal = Math.Max(1, plan.Count);
                // shortcut: 라인스캔 카메라가 둘 이상이면 이송을 세우지 않고 기존 순서(촬영 → 판정을 이송 중에)를 둔다, 카메라마다 정지 · 재가동이 필요해지면 확장
                double scanHold = lineScan && cameras.Count == 1 && spotTotal == 1
                    ? Math.Ceiling((cameraDevice.Camera!.ScanLength!.Value / _speed + cameraDevice.Camera.ExposureDelayMilliseconds / 1000d) * 100 - 1e-6) / 100 : 0;
                AddCapture(main, camera, lights, cameras.FindIndex(item => item.Part == camera), 0, spotTotal, scanSign, scanHold);
                for (int spot = 1; spot < plan.Count; spot++)
                {
                    AddSpotMove(main, camera, plan[spot], spot, homeStages);
                    AddCapture(main, camera, lights, cameras.FindIndex(item => item.Part == camera), spot, spotTotal, scanSign);
                }

                if (camera == cameras[^1].Part) AddRelease(main, "auto.");
                if (lineScan) _lastStopX += cameraDevice.Camera!.ScanLength!.Value;
            }

            int captureEnd = main.Count;  // R5Z80: 마지막 촬영 · 판정 · 조명 OFF · 클램프 · 스토퍼 해제까지. 그 뒤(축 원점 복귀 · 배출)가 로봇 스텝으로 바뀌는 자리.
            foreach (var stage in homeStages)
            {
                var axis = _project.Axes.First(item => item.Id == stage.BehaviorBindingId);
                main.Add(Step($"auto.{stage.Id}.home-move", "home-move", stage.Name, SequenceStepAction.MoveAxis, axis.Id, Format(axis.HomePosition)));
                main.Add(Step($"auto.{stage.Id}.home-wait", "home-wait", stage.Name, SequenceStepAction.WaitAxisDone, axis.Id, timeout: MotionTimeoutMs));
            }

            // 카메라 k의 구간 (정지_k, 정지_k+1]에 든 첫 NG 배출 위치와 그 구간의 가장 가까운 실린더. 구간이 겹치지 않아 배출 위치 · 실린더는 한 갈래에만 쓰인다.
            var ngExits = exits.Where(part => part.MaterialRoute == "NG").OrderBy(LocalX).ToList();
            var segments = new List<(int Camera, LayoutComponentDefinition Exit, LayoutComponentDefinition? Pusher)>();
            // NG 배출 위치가 없는 구간은 가장 하류의 푸셔 후보 자리에 박스를 제안한다(시안 R222). 거절된 자리도 마지막 갈래 푸셔로 쓰지 않는다.
            var boxPushers = new List<LayoutComponentDefinition>();
            for (int k = 0; k + 1 < stops.Count; k++)
            {
                if (!Inspects(Device(cameras[k].Part)!)) continue;
                var segmentExit = ngExits.FirstOrDefault(part => LocalX(part) > stops[k] && LocalX(part) <= stops[k + 1]);
                if (segmentExit is null)
                {
                    if (_conveyor is not null && pusherCandidates.Where(part => LocalX(part) > stops[k] && LocalX(part) <= stops[k + 1]).MaxBy(LocalX) is { } boxPusher) boxPushers.Add(boxPusher);
                    continue;
                }

                var segmentPusher = pusherCandidates.Where(part => LocalX(part) > stops[k] && LocalX(part) <= stops[k + 1]).MinBy(part => Math.Abs(LocalX(part) - LocalX(segmentExit)));
                if (!lineScan) segments.Add((k, segmentExit, segmentPusher));
            }

            var ngExit = cameras.Count > 1 ? ngExits.FirstOrDefault(part => segments.All(item => item.Exit != part)) : exits.FirstOrDefault(part => part.MaterialRoute == "NG");
            var lastCylinders = pusherCandidates.Where(part => segments.All(item => item.Pusher != part) && !boxPushers.Contains(part)).ToList();
            // 마지막 정지점 뒤에 푸셔가 여러 개면 NG 박스 안에 제품을 세울 수 있는 위치부터 쓴다.
            var pusher = ngExit is null ? null : lastCylinders
                .Where(part => LocalX(part) > _lastStopX && Math.Abs(LocalX(part) - LocalX(ngExit)) <= ngExit.Size.Width / 2)
                .MinBy(part => Math.Abs(LocalX(part) - LocalX(ngExit)));
            pusher ??= lastCylinders.FirstOrDefault(part => LocalX(part) > _lastStopX) ?? lastCylinders.FirstOrDefault();
            var proposals = boxPushers.Where(part => _declined?.Contains($"ng-exit:{part.Id}") != true).Select(NgBoxProposal).ToList();
            // route auto 배출 위치는 판정과 무관하게 받으므로 한 줄 흐름이 그것으로 배출할 수 있다.
            var autoExit = _idRule && _sendTo is null ? exits.FirstOrDefault(part => RouteOf(part) == "auto") : null;
            if (inspects && _conveyor is not null && pusher is not null
                && (_sendTo is not null ? ngExit is null : ngExit is null && (exits.Count == 1 || _idRule && autoExit is null || exits.Any(part => part.MaterialRoute == "OK")))
                && _declined?.Contains($"ng-exit:{pusher.Id}") != true)
                proposals.Add(NgBoxProposal(pusher));

            // R5Y1: 컨베이어 1개 + 로봇 + 검사 카메라 1대 유닛은 NG를 로봇이 놓으므로 푸셔 NG 박스는 제안하지 않는다.
            var inspectCamera = robotSteps.Count == 0 && cameras.Count == 1 && !lineScan && RobotInspectCamera() == cameras[0].Part ? cameras[0].Part : null;
            if (inspectCamera is not null) proposals.Clear();

            var steps = main;
            var shortages = new List<UnitSequenceShortage>();
            var complete = Step("auto.complete", "complete", _unit.Name, SequenceStepAction.Complete, "");
            bool hasBranch = inspects && (okExit is not null || _sendTo is not null) && (hardwareScan || ngExit is not null || proposals.Count > 0);

            if (FinishEquipmentInspection(inspectCamera, ngExits, okExit, autoExit, ngExit, exits, cameras,
                downstreamCameras, main, captureEnd, complete, proposals, segments.Count, hasBranch) is { } equipmentResult)
                return equipmentResult;

            if (hasBranch)
            {
                var branch = Step("auto.branch", "branch", _unit.Name, SequenceStepAction.BranchInspection, _unit.Id);
                var ok = new List<SequenceStepDefinition>();
                AddLamps(ok, "auto.ok.", on: false);
                bool conveyorOnAfterMain = _conveyorOn;
                if (lineScan || hardwareScan) StopAtExit(ok, _sendTo is null ? okExit : null, "auto.ok.");
                else if (okExit is not null && _sendTo is null) MoveConveyor(ok, okExit, LocalX(okExit), okExit.Size.Width / 2, "auto.ok.");
                // 받는 유닛은 앞 유닛 카메라 NG가 넘어와도 판정대로 배출되도록 "auto"를 쓴다.
                ok.Add(_sendTo is not null ? Transfer("auto.ok.transfer") : Eject("auto.ok.eject", "eject-ok", _upstreamId is null ? "OK" : "auto", okExit));
                var ng = new List<SequenceStepDefinition>();
                AddLamps(ng, "auto.ng.", on: true);
                _conveyorOn = conveyorOnAfterMain;
                if (lineScan || hardwareScan)
                {
                    StopAtExit(ng, ngExit, "auto.ng.");
                }
                else if (pusher is not null)
                {
                    MoveConveyor(ng, pusher, LocalX(pusher), 0, "auto.ng.");
                    AddCylinder(ng, pusher, "auto.ng.");
                }
                else
                {
                    MoveConveyor(ng, ngExit!, LocalX(ngExit!), ngExit!.Size.Width / 2, "auto.ng.");
                }

                if (!hardwareScan || ngExit is not null)
                    ng.Add(WithNgBranch(Eject("auto.ng.eject", "eject-ng", "NG", ngExit), cameras.Last(item => Inspects(Device(item.Part)!)).Part, ngExit, cameras.Count));
                _ngBranchBuilt = true;
                steps = [.. main, branch, .. ok, .. ng];
                Link(steps, complete);
                branch.NextStepId = ok[0].Id;
                branch.FailureStepId = ng[0].Id;
                ok[^1].NextStepId = complete.Id;
            }
            else
            {
                var exit = inspects ? autoExit ?? okExit ?? exits.FirstOrDefault() : okExit ?? exits.FirstOrDefault();
                int beforeExit = steps.Count;
                if (lineScan || hardwareScan) StopAtExit(steps, _sendTo is null ? exit : null, "auto.");
                else if (exit is not null && _sendTo is null) MoveConveyor(steps, exit, LocalX(exit), exit.Size.Width / 2, "auto.", mainPath: true);
                // 카메라 없는 유닛(R5Q6b): 클램프 전진 · 클램프 · 스토퍼 후진을 정지 자리 바로 뒤에 넣는다. 정지 자리는 배출 앞 마지막 컨베이어 정지,
                // 배출 쪽 이송이 새로 없으면 마지막 센서 감지 대기(없으면 투입 스텝) 뒤다.
                if (cameras.Count == 0)
                {
                    var hold = new List<SequenceStepDefinition>();
                    foreach (var clamp in _clamps) AddExtend(hold, clamp, "auto.");
                    AddRelease(hold, "auto.");
                    if (steps.Count > beforeExit) steps.AddRange(hold);
                    else steps.InsertRange(holdIndex, hold);
                }

                steps.Add(_sendTo is not null ? Transfer("auto.transfer") : Eject("auto.eject", "eject", "auto", exit));
                // 판정 불일치로 실패하는 구성: 같은 route가 겹쳐 배출 위치 ID를 쓰는데 그 위치가 auto가 아니다.
                if (inspects && _sendTo is null && _idRule && exit is not null && RouteOf(exit) != "auto") shortages.Add(UnitSequenceShortage.NgExit);
                Link(steps, complete);
            }

            FailThroughToNext(steps);
            foreach (var (cameraIndex, segmentExit, segmentPusher) in segments)
            {
                // 카메라 cameraIndex까지 켠 조명 중 그 뒤 카메라도 쓰거나(안 껐음) 이 카메라가 마지막 사용자라 OFF가 결과 뒤에 있어 건너뛰는 조명.
                var lightsToCut = _lightOrder.Where(item => lights.IndexOf(item) <= cameraIndex && lights.LastIndexOf(item) >= cameraIndex).ToList();
                var branch = BuildSegmentNgBranch(segmentExit, segmentPusher, stops[cameraIndex], complete, lightsToCut, cameras[cameraIndex].Part, cameras.Count);
                // 촬영 위치가 여럿이면 판정 스텝도 여럿이고 하나라도 NG면 같은 NG 갈래로 간다(시안 R5Q3).
                var resultId = $"auto.{cameras[cameraIndex].Part.Id}.result";
                foreach (var resultStep in steps.Where(step => step.Id == resultId || step.Id.StartsWith(resultId + ".", StringComparison.Ordinal))) resultStep.FailureStepId = branch[0].Id;
                steps.AddRange(branch);
            }

            if (_robotPickInspection is { } pickInspection)
            {
                Link(pickInspection.NgSteps, complete);
                pickInspection.Branch.FailureStepId = pickInspection.NgSteps[0].Id;
                steps.AddRange(pickInspection.NgSteps);
                _ngBranchBuilt = true;
            }
            steps.Add(complete);
            return new UnitSequenceGenerationResult(steps, Unused(exits, cameras.Select(item => item.Stage), downstreamCameras), proposals, shortages, _warnings, WithHold(_fovNotes), null, null, _fovEdits);
        }

        protected List<UnitSequenceGenerationNote> WithHold(List<UnitSequenceGenerationNote> notes) => _holdNote is null ? notes : [.. notes, _holdNote];

        // 시안 R5ZS1: 지그 축 이송 스캔은 사진이 시야 가로 한 장이라 시야 가로가 제품 길이의 1.25배 미만이면 1.5배(10 mm 올림)로 넓힌다.
        private void WidenJigFieldOfView(LayoutComponentDefinition camera, DeviceDefinition cameraDevice)
        {
            if (cameraDevice.Camera?.Geometry is not { } geometry) return;
            double old = geometry.FieldOfViewWidth;
            if (old >= 1.25 * CarrierLength || _fovEdits.Any(edit => edit.DeviceId == cameraDevice.Id)) return;
            double newWidth = Math.Ceiling(1.5 * CarrierLength / 10) * 10;
            _fovEdits.Add(new(cameraDevice.Id, old, newWidth));
            // 카메라 부품 ID를 넘기고 Studio가 화면 글에서 "이름 · 태그"로 바꾼다(사용자 지시 2026-12-03).
            _fovNotes.Add(new("R5ZS1.FovWidened", [camera.Id, Format(old), Format(newWidth)]));
        }

        protected SequenceStepDefinition FirstStep()
        {
            if (_upstreamId is null) return Step("auto.feed", "feed", _unit.Name, SequenceStepAction.FeedUnitWorkpiece, _unit.Id, timeout: FeedTimeoutMs);
            // 대기열 방식: 앞 유닛이 느려도 시간 초과 알람을 걸지 않는다
            var step = Step("auto.receive", "receive", _unit.Name, SequenceStepAction.ReceiveUnitWorkpiece, _unit.Id);
            // R5ZH1: 받는 스텝 이름에 앞 유닛 꼬리("(유닛 1에서)")를 붙인다. 투입 스텝 이름은 SequenceEditorViewModel이 같은 규칙(FeedStepName)으로 맞춘다.
            var upstream = _project.Stations.SelectMany(station => station.Units).FirstOrDefault(other => other.Id == _upstreamId);
            string upstreamName = string.IsNullOrEmpty(upstream?.Name) ? _upstreamId : upstream.Name;
            step.Name += _stepName?.Invoke("receive-from", upstreamName) ?? $"({upstreamName}에서)";
            return step;
        }

        protected void AddFixedProductSensorWaits(List<SequenceStepDefinition> steps)
        {
            if (!_project.MaterialFlow.Enabled || _unit.FixedJigEnabled != true || !string.IsNullOrEmpty(_unit.FixedJigAxisId)
                || _conveyor is not null || _table is not null) return;
            var spot = FixedProductSpot();
            foreach (var part in _parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor
                         && Device(part)?.Sensor?.DetectAllProducts == true))
            {
                var sensor = Device(part)!.Sensor!;
                double radians = part.Transform.RotationDegrees * Math.PI / 180;
                double halfWidth = sensor.DetectionCenterY.HasValue ? part.Size.Width / 2
                    : (part.Size.Width * Math.Abs(Math.Cos(radians)) + part.Size.Height * Math.Abs(Math.Sin(radians))) / 2;
                double halfHeight = sensor.DetectionCenterY.HasValue ? part.Size.Height / 2
                    : (part.Size.Width * Math.Abs(Math.Sin(radians)) + part.Size.Height * Math.Abs(Math.Cos(radians))) / 2;
                if (Math.Abs(part.Transform.X - spot.X) > halfWidth + CarrierLength / 2
                    || Math.Abs((sensor.DetectionCenterY ?? part.Transform.Y) - spot.Y) > halfHeight + CarrierHalfHeight) continue;
                _usedParts.Add(part.Id);
                steps.Add(Step($"auto.{part.Id}.detect", "detect", part.Name, SequenceStepAction.WaitSignal,
                    sensor.OutputChannelId, "true", FeedTimeoutMs));
            }
        }

        protected static LayoutComponentDefinition? PickOkExit(List<LayoutComponentDefinition> exits) =>
            exits.FirstOrDefault(part => part.MaterialRoute == "OK") ?? exits.FirstOrDefault(part => part.MaterialRoute is null or "auto" or "COMMON");

        // 판정 대기는 실패해도 다음 스텝으로 이어진다(갈래가 있으면 호출자가 FailureStepId를 다시 정한다).
        protected static void FailThroughToNext(List<SequenceStepDefinition> steps)
        {
            foreach (var step in steps.Where(step => step.Action == SequenceStepAction.WaitVisionResult)) step.FailureStepId = step.NextStepId;
        }

        // R5ZK0 · R5ZD2 · R5ZG3: 고정 지그 다카메라. main에는 투입(+스토퍼) 스텝이 이미 들어 있다.
        private UnitSequenceGenerationResult BuildFixedJigMultiCamera(List<SequenceStepDefinition> main, List<LayoutComponentDefinition> cameraParts, List<LayoutComponentDefinition> exits, IEnumerable<LayoutComponentDefinition?> mountedStages, HashSet<string> downstreamCameras)
        {
            var steps = main;
            // R5Z61: 제품 자리가 시야 밖인 카메라도 촬영 · 판정은 만들고, 실행하면 시야 안에 제품이 없다는 알람이 나므로 알림으로 알린다(시야 고치기 단추는 Studio 몫).
            var spot = FixedProductSpot();
            var notes = WithHold([]);
            // 인자 [0]은 화면 글 자리(Studio가 부품 ID를 "이름 · 태그"로 바꿈), [1]은 시야 고치기 · 컴파일러가 읽는 부품 ID.
            notes.AddRange(cameraParts.Where(part => !FieldContains(part, spot)).Select(part => new UnitSequenceGenerationNote("R5Z61.OutOfView", [part.Id, part.Id])));
            // ① 카메라 HW 트리거 입력이 이 유닛 I/O 블록의 입력이면 채널마다 한 스텝. 엔진의 트리거 입력 대기 제한(10 s)과 같게 둔다.
            foreach (var channelId in cameraParts.Select(part => Device(part)!.Camera!)
                         .Where(camera => camera.IsHardwareTrigger).Select(camera => camera.TriggerInputChannelId)
                         .Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal))
            {
                var block = _parts.FirstOrDefault(item => item.Kind == LayoutComponentKind.DigitalIo && Device(item) is { Kind: DeviceKind.IoBlock } device && device.ChannelIds.Contains(channelId!));
                var channel = _project.Channels.FirstOrDefault(item => item.Id == channelId && item.Kind == ChannelKind.DigitalInput);
                if (block is null || channel is null) continue;
                _usedParts.Add(block.Id);
                // 점이 하나인 트리거 블록은 부품 이름으로 부른다(조명 스텝과 같은 규칙, "External trigger input 1 Trigger 트리거 입력 대기"가 되지 않게).
                var triggerName = Device(block)!.ChannelIds.Count == 1 ? block.Name : channel.Name;
                steps.Add(Step($"auto.{block.Id}.{Device(block)!.ChannelIds.IndexOf(channelId!) + 1}.trigger-wait", "trigger-wait", triggerName, SequenceStepAction.WaitSignal, channel.Id, "true", FeedTimeoutMs));
            }

            foreach (var clamp in _clamps) AddExtend(steps, clamp, "auto.");
            foreach (var light in _lightOrder) AddLight(steps, "auto.", light, on: true);
            foreach (var camera in cameraParts)
            {
                var cameraDevice = Device(camera)!;
                steps.Add(Step($"auto.{camera.Id}.capture", "capture", camera.Name, SequenceStepAction.TriggerCamera, cameraDevice.Id, cameraDevice.Camera!.NumericalInput?.RecipeName ?? "default"));
                _usedParts.Add(camera.Id);
            }

            foreach (var light in _lightOrder) AddLight(steps, "auto.", light, on: false);
            AddRelease(steps, "auto.");
            var judged = cameraParts.Where(part => Inspects(Device(part)!)).ToList();
            foreach (var camera in judged) steps.Add(Step($"auto.{camera.Id}.result", "result", camera.Name, SequenceStepAction.WaitVisionResult, Device(camera)!.Id, timeout: InspectionTimeoutMs));

            var complete = Step("auto.complete", "complete", _unit.Name, SequenceStepAction.Complete, "");
            if (judged.Count == 0)
            {
                Link(steps, complete);
                steps.Add(complete);
                return new UnitSequenceGenerationResult(steps, Unused(exits, mountedStages, downstreamCameras), [], [], _warnings, notes);
            }

            // 타워램프 점 순서는 [적, 황, 녹](프리셋 카탈로그). 녹색 · 적색이 모두 프로젝트 디지털 출력인 램프만 쓴다.
            var ok = new List<SequenceStepDefinition>();
            var ng = new List<SequenceStepDefinition>();
            foreach (var lamp in _parts.Where(part => part.Kind == LayoutComponentKind.DigitalIo && part.Preset == "tower").OrderBy(LocalX))
            {
                if (Device(lamp) is not { Kind: DeviceKind.IoBlock, ChannelIds: [var red, _, var green, ..] }
                    || !_project.Channels.Any(channel => channel.Id == red && channel.Kind == ChannelKind.DigitalOutput)
                    || !_project.Channels.Any(channel => channel.Id == green && channel.Kind == ChannelKind.DigitalOutput)) continue;
                _usedParts.Add(lamp.Id);
                ok.Add(Step($"auto.ok.{lamp.Id}.green-on", "lamp-green-on", lamp.Name, SequenceStepAction.SetSignal, green, "true"));
                ng.Add(Step($"auto.ng.{lamp.Id}.red-on", "lamp-red-on", lamp.Name, SequenceStepAction.SetSignal, red, "true"));
            }

            var branch = Step("auto.branch", "branch", _unit.Name, SequenceStepAction.BranchInspection, _unit.Id);
            steps = [.. main, branch, .. ok, .. ng];
            Link(steps, complete);
            FailThroughToNext(steps);
            // 램프가 없으면 두 갈래 모두 사이클 종료다. 있으면 갈래 마지막 스텝이 complete로 이어진다.
            branch.NextStepId = ok.Count > 0 ? ok[0].Id : complete.Id;
            branch.FailureStepId = ng.Count > 0 ? ng[0].Id : complete.Id;
            if (ok.Count > 0) ok[^1].NextStepId = complete.Id;
            steps.Add(complete);
            return new UnitSequenceGenerationResult(steps, Unused(exits, mountedStages, downstreamCameras), [], [], _warnings, notes);
        }

        // 같은 조명을 쓰는 앞 카메라가 이미 켰으면 다시 켜지 않고, 그 조명을 쓰는 마지막 카메라 판정 뒤에 끈다.
        // 엔진이 수치 입력 카메라의 Parameter를 레시피 이름과 대조하므로 그 이름을 쓴다.
        // 촬영 위치가 여럿이면 조명은 첫 촬영 전에 켜고 마지막 판정 뒤에 끈다. 둘째 위치부터 스텝 ID에 ".{번호}"가 붙는다.
        protected void AddCapture(List<SequenceStepDefinition> steps, LayoutComponentDefinition camera, List<string?> lights, int cameraIndex, int spot = 0, int spotTotal = 1, int scanSign = 0, double scanHoldSeconds = 0)
        {
            var cameraDevice = Device(camera)!;
            string suffix = spot == 0 ? "" : $".{spot + 1}";
            if (spot == 0 && lights[cameraIndex] is { } light && lights.IndexOf(light) == cameraIndex) AddLight(steps, "auto.", light, on: true);
            var capture = Step($"auto.{camera.Id}.capture{suffix}", "capture", camera.Name, SequenceStepAction.TriggerCamera, cameraDevice.Id, cameraDevice.Camera!.NumericalInput?.RecipeName ?? "default");
            capture.ScanSign = scanSign;
            steps.Add(capture);
            // 고정 라인스캔: 촬영 스텝은 제품이 시야 중심에 닿아 노출이 시작될 때 끝난다. 스캔이 끝나는 때(scanHoldSeconds)까지 기다린 뒤 이송을 세워, 판정 지연 동안 제품이 배출 영역을 지나가지 않게 한다.
            if (scanHoldSeconds > 0)
            {
                steps.Add(Step($"auto.{camera.Id}.scan-wait", "scan-wait", camera.Name, SequenceStepAction.Delay, "", Format(scanHoldSeconds)));
                AddConveyorSignal(steps, $"auto.{camera.Id}.scan-stop", on: false);
                _conveyorOn = false;
            }

            if (Inspects(cameraDevice))
            {
                var wait = Step($"auto.{camera.Id}.result{suffix}", "result", camera.Name, SequenceStepAction.WaitVisionResult, cameraDevice.Id, timeout: InspectionTimeoutMs);
                if (spotTotal > 1)
                    wait.GeneratedVisionAggregation = spot == 0 ? GeneratedVisionAggregation.Start
                        : spot == spotTotal - 1 ? GeneratedVisionAggregation.Finish : GeneratedVisionAggregation.Continue;
                steps.Add(wait);
            }
            _usedParts.Add(camera.Id);
            if (spot == spotTotal - 1 && lights[cameraIndex] is { } lastLight && lights.LastIndexOf(lastLight) == cameraIndex) AddLight(steps, "auto.", lastLight, on: false);
        }

        private void AddSpotMove(List<SequenceStepDefinition> steps, LayoutComponentDefinition camera, List<(LayoutComponentDefinition Stage, double Target)> targets, int spot, List<LayoutComponentDefinition> homeStages)
        {
            string suffix = spot == 0 ? "" : $".{spot + 1}";
            for (int i = 0; i < targets.Count; i++)
            {
                var (axisStage, target) = targets[i];
                _usedParts.Add(axisStage.Id);
                if (!homeStages.Contains(axisStage)) homeStages.Add(axisStage);
                steps.Add(Step($"auto.{camera.Id}.inspect-move{(i == 0 ? "" : $"-{i + 1}")}{suffix}", "inspect-move", axisStage.Name, SequenceStepAction.MoveAxis, axisStage.BehaviorBindingId!, Format(target)));
            }

            for (int i = 0; i < targets.Count; i++)
                steps.Add(Step($"auto.{camera.Id}.inspect-wait{(i == 0 ? "" : $"-{i + 1}")}{suffix}", "inspect-wait", targets[i].Stage.Name, SequenceStepAction.WaitAxisDone, targets[i].Stage.BehaviorBindingId!, timeout: MotionTimeoutMs));
        }

        private bool TryAddBareChainInspection(List<SequenceStepDefinition> steps, LayoutComponentDefinition camera,
            LayoutComponentDefinition stage, List<LayoutComponentDefinition> homeStages)
        {
            var (chain, xIndex, yIndex) = SpotAxes(_parts, stage);
            if (xIndex < 0 || yIndex < 0 || xIndex == yIndex || Math.Min(xIndex, yIndex) != 0
                || Device(camera)?.Camera?.Geometry is not { } geometry) return false;

            var xDirection = StageDirection(chain[xIndex].Transform.RotationDegrees);
            var yDirection = StageDirection(chain[yIndex].Transform.RotationDegrees);
            if (xDirection.Y != 0 || yDirection.X != 0) return false;
            var leaf = StageDirection(stage.Transform.RotationDegrees);
            double baseX = stage.Transform.X + geometry.OffsetX * leaf.X;
            double baseY = geometry.CenterY + geometry.OffsetX * leaf.Y;
            for (int index = 0; index < chain.Count; index++)
            {
                if (index == xIndex || index == yIndex) continue;
                var axis = _project.Axes.FirstOrDefault(item => item.Id == chain[index].BehaviorBindingId);
                if (axis is null) return false;
                var direction = StageDirection(chain[index].Transform.RotationDegrees);
                baseX += axis.HomePosition * direction.X;
                baseY += axis.HomePosition * direction.Y;
            }

            var parent = chain[Math.Max(xIndex, yIndex)];
            if (_project.Axes.FirstOrDefault(item => item.Id == parent.BehaviorBindingId) is not { } parentAxis
                || _project.Axes.FirstOrDefault(item => item.Id == stage.BehaviorBindingId) is not { } leafAxis) return false;
            var (productX, productY) = ProductSpot();
            var targets = new[] { (Stage: parent, Axis: parentAxis, Suffix: "-2"), (Stage: stage, Axis: leafAxis, Suffix: "") };
            foreach (var (axisStage, axis, suffix) in targets)
            {
                var direction = StageDirection(axisStage.Transform.RotationDegrees);
                double projection = (productX - baseX) * direction.X + (productY - baseY) * direction.Y;
                var middle = FieldRangeMiddle(camera, axisStage, direction, projection);
                double target = middle ?? ClipToSoftLimits(axisStage, axis, Math.Round(projection, 1));
                string id = $"auto.{camera.Id}.inspect-move{suffix}";
                _targetSources[id] = new(middle is not null ? UnitSequenceTargetSourceKind.FieldRange :
                    _unit.FixedProductX is not null || _unit.FixedProductY is not null ? UnitSequenceTargetSourceKind.FixedProduct :
                    UnitSequenceTargetSourceKind.Default, target);
                _usedParts.Add(axisStage.Id);
                if (!homeStages.Contains(axisStage)) homeStages.Add(axisStage);
                steps.Add(Step(id, "inspect-move", axisStage.Name, SequenceStepAction.MoveAxis, axis.Id, Format(target)));
            }
            foreach (var (axisStage, axis, suffix) in targets)
                steps.Add(Step($"auto.{camera.Id}.inspect-wait{suffix}", "inspect-wait", axisStage.Name,
                    SequenceStepAction.WaitAxisDone, axis.Id, timeout: MotionTimeoutMs));
            return true;
        }

        /// <summary>카메라 축의 사슬(카메라 축 → 부모 축)과 방향별 가장 끝 축의 사슬 위치(없으면 -1). 화면의 "격자가 한 줄로 줄어듭니다" 안내도 이 값을 쓴다.</summary>
        internal static (List<LayoutComponentDefinition> Chain, int XIndex, int YIndex) SpotAxes(IEnumerable<LayoutComponentDefinition> parts, LayoutComponentDefinition stage, bool useMountedDirection = true)
        {
            var all = parts as IReadOnlyCollection<LayoutComponentDefinition> ?? parts.ToList();
            var chain = new List<LayoutComponentDefinition> { stage };
            while (chain[^1].MountedOnComponentId is { } parentId && all.FirstOrDefault(part => part.Id == parentId && part.Kind == LayoutComponentKind.LinearStage) is { } parent && !chain.Contains(parent)) chain.Add(parent);
            (double X, double Y) Dir(int index) => !useMountedDirection && index == 0 && chain.Count > 1 ? (1, 0) : StageDirection(chain[index].Transform.RotationDegrees);
            return (chain, Enumerable.Range(0, chain.Count).FirstOrDefault(i => Math.Abs(Dir(i).X) > 0.5, -1), Enumerable.Range(0, chain.Count).FirstOrDefault(i => Math.Abs(Dir(i).Y) > 0.5, -1));
        }

        // 촬영 위치 격자(시안 R5Q3 · R5V12): 사슬(카메라 축 → 부모 축)에서 방향별 가장 끝 축이 X · Y 위치를 맡는다. 간격이 있으면 제품 가운데 기준 그 간격, 없으면 제품 길이 · 폭을 균등 분할한다.
        // 방향 축이 하나뿐이면 격자가 한 줄(N개)로 줄어든다. 축 범위 밖은 AxisTarget이 끝으로 자른다.
        // shortcut: 제품 크기는 엔진 운반체(40 × 24) 고정값을 쓴다, 제품 크기 설정이 생기면 그 값을 쓴다.
        private List<List<(LayoutComponentDefinition Stage, double Target)>> SpotPlan(LayoutComponentDefinition camera, LayoutComponentDefinition stage, bool movesJig = false)
        {
            var settings = Device(camera)!.Camera!;
            int count = settings.CaptureSpotCount is 2 or 4 or 6 or 9 ? settings.CaptureSpotCount : 1;
            var plan = new List<List<(LayoutComponentDefinition, double)>>();
            if (count == 1) return plan;
            bool useMountedDirection = movesJig || count >= 4;
            var (chain, xi, yi) = SpotAxes(_parts, stage, useMountedDirection);
            if (count == 6 && (xi < 0 || yi < 0 || xi == yi)) return plan;
            if (count == 6)
            {
                var xDirection = StageDirection(chain[xi].Transform.RotationDegrees);
                var yDirection = StageDirection(chain[yi].Transform.RotationDegrees);
                if (Math.Abs(xDirection.X) < 0.999 || Math.Abs(yDirection.Y) < 0.999) return plan;
            }
            var (jigX, jigY) = FieldCenter(camera);
            jigX -= stage.Transform.X + (_unit.FixedProductX ?? 0);
            jigY -= stage.Transform.Y + (_unit.FixedProductY ?? 0);
            if (movesJig)
            {
                for (int index = 0; index < chain.Count; index++)
                {
                    if (index == xi || index == yi) continue;
                    var direction = StageDirection(chain[index].Transform.RotationDegrees);
                    var home = _project.Axes.First(axis => axis.Id == chain[index].BehaviorBindingId).HomePosition;
                    jigX -= home * direction.X;
                    jigY -= home * direction.Y;
                }
            }

            double Target(int index, double x, double y)
            {
                if (!movesJig) return AxisTarget(camera, chain[index], x, y, useMountedDirection);
                var axis = _project.Axes.First(axis => axis.Id == chain[index].BehaviorBindingId);
                var dir = StageDirection(chain[index].Transform.RotationDegrees);
                return ClipToSoftLimits(chain[index], axis, Math.Round((jigX + x) * dir.X + (jigY + y) * dir.Y, 1));
            }
            double length = CarrierLength, width = CarrierHalfHeight * 2;
            if (count == 6 && ((settings.CaptureSpotPitchX ?? length / 3) > (settings.Geometry?.FieldOfViewWidth ?? settings.NumericalInput?.FieldOfView ?? 120)
                || (settings.CaptureSpotPitchY ?? width / 2) > (settings.Geometry?.FieldOfViewHeight ?? settings.NumericalInput?.FieldOfView ?? 120))) return plan;
            static double Offset(int index, int total, double size, double? pitch) => pitch is { } p ? (index - (total - 1) / 2d) * p : (index + 0.5) * size / total - size / 2;
            var offsets = new List<(double X, double Y)>();
            if (xi >= 0 && yi >= 0 && xi != yi)
            {
                var (cols, rows) = count switch { 2 => (2, 1), 4 => (2, 2), 6 => (3, 2), _ => (3, 3) };
                for (int row = 0; row < rows; row++)
                    for (int col = 0; col < cols; col++)
                        offsets.Add((cols == 1 ? 0 : Offset(col, cols, length, settings.CaptureSpotPitchX), rows == 1 ? 0 : Offset(row, rows, width, settings.CaptureSpotPitchY)));
            }
            else if (xi >= 0 || yi >= 0)
                for (int i = 0; i < count; i++)
                    offsets.Add(xi >= 0 ? (Offset(i, count, length, settings.CaptureSpotPitchX), 0) : (0, Offset(i, count, width, settings.CaptureSpotPitchY)));
            else return plan;

            foreach (var (ox, oy) in offsets)
            {
                var targets = new List<(LayoutComponentDefinition, double)>();
                // 한 줄이면 축 하나가 그 줄 방향 성분만 맡는다. 두 축이면 각자 자기 방향 성분(X 축 = X, Y 축 = Y)만 받는다.
                // Keep move IDs in mount-chain order so an axis direction correction preserves edits to its move.
                if (xi >= 0 && (!useMountedDirection || yi < 0 || xi <= yi)) targets.Add((chain[xi], Target(xi, ox, 0)));
                if (yi >= 0 && yi != xi) targets.Add((chain[yi], Target(yi, 0, oy)));
                if (useMountedDirection && xi >= 0 && yi >= 0 && xi > yi) targets.Add((chain[xi], Target(xi, ox, 0)));
                plan.Add(targets);
            }

            return plan;
        }

        // 카메라 시야 가운데(R5Z80 P1 · R5ZR0 ②와 같은 식): 고정 장착이면 X = 카메라 X, Y = 보는 점 Y(없으면 카메라 Y). 축 장착이면 제품 정지 자리(기계 프레임 · 유닛 기준 원점).
        // shortcut: 축 장착 카메라의 마지막 촬영 위치 격자 오프셋 · 축 이동 한계는 더하지 않는다, 필요해지면 마지막 inspect-move 값에서 카메라 위치를 구한다.
        protected (double X, double Y) FieldCenter(LayoutComponentDefinition camera)
        {
            if (MountedStage(camera) is null) return (camera.Transform.X, Device(camera)!.Camera!.Geometry?.CenterY ?? camera.Transform.Y);
            var frame = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.MachineFrame);
            return (frame?.Transform.X ?? _unit.BaseOrigin?.X ?? 0, frame?.Transform.Y ?? _unit.BaseOrigin?.Y ?? 0);
        }

        // R5J0 · R5Z61: 고정 제품 자리(유닛 고정 제품 X · Y, 없으면 기계 프레임 · 유닛 기준 원점. AxisTarget과 같은 식).
        protected (double X, double Y) FixedProductSpot()
        {
            var frame = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.MachineFrame);
            return (_unit.FixedProductX ?? frame?.Transform.X ?? _unit.BaseOrigin?.X ?? 0, _unit.FixedProductY ?? frame?.Transform.Y ?? _unit.BaseOrigin?.Y ?? 0);
        }

        // 고정 카메라 시야 사각형(FieldCenter 중심, 시야 가로 · 세로)이 점을 포함하는지. 시야 크기를 모르면(Geometry 없음) 안으로 본다.
        protected bool FieldContains(LayoutComponentDefinition camera, (double X, double Y) spot)
        {
            if (Device(camera)?.Camera?.Geometry is not { } geometry) return true;
            var (x, y) = FieldCenter(camera);
            return Math.Abs(spot.X - x) <= geometry.FieldOfViewWidth / 2 && Math.Abs(spot.Y - y) <= geometry.FieldOfViewHeight / 2;
        }

        // 박스 자리는 푸셔 X, 컨베이어 Y에서 푸셔 반대쪽 NgExitOffset이다.
        private UnitSequenceComponentProposal NgBoxProposal(LayoutComponentDefinition pusher) => new($"ng-exit:{pusher.Id}", new LayoutComponentDefinition
        {
            Kind = LayoutComponentKind.ExitPosition,
            UnitId = _unit.Id,
            MaterialConveyorId = _conveyor!.Id,
            MaterialRoute = "NG",
            Transform = new Transform2D { X = pusher.Transform.X, Y = _conveyor.Transform.Y + NgExitOffset * (pusher.Transform.Y > _conveyor.Transform.Y ? -1 : 1) },
            Size = new Size2D { Width = 80, Height = 40 }
        });

        protected static void Link(List<SequenceStepDefinition> steps, SequenceStepDefinition complete)
        {
            for (int index = 0; index < steps.Count; index++) steps[index].NextStepId = index + 1 < steps.Count ? steps[index + 1].Id : complete.Id;
        }

        protected static string RouteOf(LayoutComponentDefinition exit) => string.IsNullOrEmpty(exit.MaterialRoute) || exit.MaterialRoute == "COMMON" ? "auto" : exit.MaterialRoute; // COMMON은 auto와 같다

        // 배출 위치 ID 규칙이면 그 위치를, 아니면 유닛 ID를 대상으로 둔다(유닛 ID면 엔진이 route로 첫 배출 위치를 고르므로 그것을 쓰인 것으로 본다).
        protected SequenceStepDefinition Eject(string id, string role, string route, LayoutComponentDefinition? exit)
        {
            var used = _idRule ? exit ?? _exits.FirstOrDefault(part => RouteOf(part) == route) : null;
            if (used is not null) _usedExits.Add(used.Id);
            var step = Step(id, role, _unit.Name, SequenceStepAction.EjectUnitWorkpiece, _idRule && exit is not null ? exit.Id : _unit.Id, route);
            return role is "eject-ok" or "eject" ? WithRobotB(step, "R6A5.AtConveyorEndOkExit2", _robotB) : step;
        }

        // R6A5: 로봇 이재 라인이면 스텝 이름 뒤에 B 컨베이어 이름(사용자가 붙인 그대로)을 넣은 문구를 붙인다. 문구는 스텝 이름 콜백이 키로 만든다.
        protected SequenceStepDefinition WithRobotB(SequenceStepDefinition step, string key, LayoutComponentDefinition? b)
        {
            if (b is not null) step.Name += " " + (_stepName?.Invoke(key, $"{(string.IsNullOrEmpty(b.Name) ? b.Id : b.Name)} {b.Id}") ?? $"{b.Id} {key}");
            return step;
        }

        // R6B19: 카메라가 둘 이상이면 NG 배출 스텝 이름 뒤에 "(CAM-02 갈래 · NG 박스 2)"를 붙인다(이름만 바뀌고 스텝 ID는 그대로).
        // 문구는 스텝 이름 콜백이 SequenceGeneration.Step.branch-label · branch-suffix 키로 만든다. 배출 위치가 아직 없으면(제안 단계) 갈래만 붙인다.
        protected SequenceStepDefinition WithNgBranch(SequenceStepDefinition step, LayoutComponentDefinition camera, LayoutComponentDefinition? exit, int cameraCount)
        {
            if (cameraCount < 2) return step;
            string cameraName = string.IsNullOrEmpty(camera.Name) ? camera.Id : camera.Name;
            string label = _stepName?.Invoke("branch-label", cameraName) ?? $"{cameraName} branch";
            if (exit is not null) label += " · " + (string.IsNullOrEmpty(exit.Name) ? exit.Id : exit.Name);
            step.Name += " " + (_stepName?.Invoke("branch-suffix", label) ?? $"({label})");
            return step;
        }

        // 출발 자리는 카메라 k의 정지 자리다. 만드는 동안만 _lastStopX를 바꾼다.
        private List<SequenceStepDefinition> BuildSegmentNgBranch(LayoutComponentDefinition exit, LayoutComponentDefinition? pusher, double fromX, SequenceStepDefinition complete, IReadOnlyList<string> lightsToCut, LayoutComponentDefinition camera, int cameraCount)
        {
            var prefix = $"auto.ng-{exit.Id}.";
            var branch = new List<SequenceStepDefinition>();
            var savedStopX = _lastStopX;
            _lastStopX = fromX;
            if (_ngBranchBuilt) AddLamps(branch, prefix, on: true);
            foreach (var light in lightsToCut) AddLight(branch, prefix, light, on: false);
            // 이 갈래는 카메라 결과에서 바로 빠져나오므로 클램프 · 스토퍼를 물린 채 배출하지 않게 먼저 푼다.
            AddRelease(branch, prefix);
            if (pusher is not null)
            {
                MoveConveyor(branch, pusher, LocalX(pusher), 0, prefix);
                AddCylinder(branch, pusher, prefix);
            }
            else
            {
                MoveConveyor(branch, exit, LocalX(exit), exit.Size.Width / 2, prefix);
            }

            _lastStopX = savedStopX;
            _usedExits.Add(exit.Id);
            branch.Add(WithNgBranch(Step($"{prefix}eject", "eject-ng", _unit.Name, SequenceStepAction.EjectUnitWorkpiece, exit.Id, "NG"), camera, exit, cameraCount));
            Link(branch, complete);
            return branch;
        }

        // 보내는 시간은 그 시점 정지 자리에서 컨베이어 하류 끝까지다.
        private SequenceStepDefinition Transfer(string id)
        {
            _usedParts.Add(_conveyor!.Id);
            var seconds = Math.Max(MinimumTransportSeconds, ((_conveyor.Size.Width - CarrierLength) / 2 - _lastStopX) / _speed);
            var step = Step(id, "transfer", _sendTo!.Name, SequenceStepAction.TransferUnitWorkpiece, _conveyor.Id, Format(seconds), TransferTimeoutMs);
            step.DestinationUnitId = _sendTo.Id;
            return step;
        }

        protected SequenceStepDefinition Step(string id, string role, string targetName, SequenceStepAction action, string target, string parameter = "", int timeout = 0) => new()
        {
            Id = id,
            Name = StepName(role, targetName, action, target),
            Action = action,
            TargetId = target,
            Parameter = parameter,
            TimeoutMs = timeout
        };

        protected string StepName(string role, string targetName, SequenceStepAction action, string target)
        {
            if (action is SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal
                && _project.Channels.FirstOrDefault(channel => channel.Id == target) is { } signal
                && _parts.FirstOrDefault(part => part.Preset?.StartsWith("user-", StringComparison.Ordinal) == true
                    && Device(part)?.ChannelIds.Contains(target) == true) is { } custom)
                targetName = $"{custom.Name} {signal.Name}";
            return _stepName?.Invoke(role, targetName) ?? $"{targetName} {role}";
        }

        protected void AddCylinder(List<SequenceStepDefinition> steps, LayoutComponentDefinition part, string prefix)
        {
            AddExtend(steps, part, prefix);
            AddRetract(steps, part, prefix);
        }

        private void AddExtend(List<SequenceStepDefinition> steps, LayoutComponentDefinition part, string prefix)
        {
            var cylinder = Device(part)!.Cylinder!;
            _usedParts.Add(part.Id);
            steps.Add(Step($"{prefix}{part.Id}.extend", "extend", part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "true"));
            steps.Add(Step($"{prefix}{part.Id}.extended", "extended", part.Name, SequenceStepAction.WaitSignal, cylinder.ExtendedSensorChannelId, "true", MotionTimeoutMs));
        }

        private void AddRetract(List<SequenceStepDefinition> steps, LayoutComponentDefinition part, string prefix)
        {
            var cylinder = Device(part)!.Cylinder!;
            _usedParts.Add(part.Id);
            steps.Add(Step($"{prefix}{part.Id}.retract", "retract", part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "false"));
            steps.Add(Step($"{prefix}{part.Id}.retracted", "retracted", part.Name, SequenceStepAction.WaitSignal, cylinder.RetractedSensorChannelId, "true", MotionTimeoutMs));
        }

        // 램프 적색 점이 프로젝트의 디지털 출력일 때만 쓴다. 판정 분기가 없으면 호출되지 않아 램프가 항상 켜지는 일을 막는다.
        protected void AddLamps(List<SequenceStepDefinition> steps, string prefix, bool on)
        {
            foreach (var lamp in _parts.Where(part => part.Kind == LayoutComponentKind.DigitalIo && part.Preset == "tower").OrderBy(LocalX))
            {
                if (Device(lamp) is not { Kind: DeviceKind.IoBlock, ChannelIds: [var red, ..] }
                    || !_project.Channels.Any(channel => channel.Id == red && channel.Kind == ChannelKind.DigitalOutput)) continue;
                _usedParts.Add(lamp.Id);
                string role = on ? "lamp-red-on" : "lamp-red-off";
                steps.Add(Step($"{prefix}{lamp.Id}.{(on ? "red-on" : "red-off")}", role, lamp.Name, SequenceStepAction.SetSignal, red, on ? "true" : "false"));
            }
        }

        // 조명은 카메라 장치의 LightChannelId가 프로젝트의 디지털 출력일 때만 쓴다(검증은 레이아웃 검증기 몫).
        protected string? LightChannelOf(LayoutComponentDefinition camera) =>
            !HardwareLineScanProfile.IsEnabled(Device(camera)) && Device(camera)!.Camera!.LightChannelId is { Length: > 0 } id
                && _project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalOutput) ? id : null;

        // 조명 채널을 가진 IoBlock 부품이 있으면 그 부품의 점 순번(1부터)으로 ID를 만들고 쓰인 것으로 본다. 없으면 조명 순번으로 만든다.
        private void AddLight(List<SequenceStepDefinition> steps, string prefix, string channelId, bool on)
        {
            string role = on ? "light-on" : "light-off";
            var part = _parts.FirstOrDefault(item => item.Kind == LayoutComponentKind.DigitalIo && Device(item) is { Kind: DeviceKind.IoBlock } block && block.ChannelIds.Contains(channelId));
            string id;
            if (part is null)
                id = $"{prefix}light-{_lightOrder.IndexOf(channelId) + 1}.{role}";
            else
            {
                _usedParts.Add(part.Id);
                id = $"{prefix}{part.Id}.{Device(part)!.ChannelIds.IndexOf(channelId) + 1}.{role}";
            }

            // 점이 하나인 조명 블록은 부품 이름으로 부른다(장치 라이브러리 [ON] · [OFF] 스텝과 같은 이름). 채널 이름("Light 1 Light On")을 쓰면 "Light 1 Light On ON"처럼 영어 말이 남는다.
            var targetName = part is not null && Device(part)!.ChannelIds.Count == 1 ? part.Name : _project.Channels.First(channel => channel.Id == channelId).Name;
            steps.Add(Step(id, role, targetName, SequenceStepAction.SetSignal, channelId, on ? "true" : "false"));
        }

        // 클램프를 먼저, 스토퍼를 나중에 후진한다.
        private void AddRelease(List<SequenceStepDefinition> steps, string prefix)
        {
            foreach (var part in _clamps) AddRetract(steps, part, prefix);
            foreach (var part in _stoppers) AddRetract(steps, part, prefix);
        }

        // 컨베이어로 목적지까지 옮긴다. 허용 거리(카메라 · 푸셔는 0, 배출 위치는 폭의 절반) 안이면 만들지 않는다.
        // 배출 위치로 가는 이송은 그 영역 안 센서가 있으면 타이머 대신 센서로 도착을 기다린다. mainPath면 경로 중간 센서도 이송 중에 기다린다(갈래 이송은 센서를 나눠 쓰지 않게 제외).
        private void MoveConveyor(List<SequenceStepDefinition> steps, LayoutComponentDefinition destination, double destinationX, double tolerance, string prefix, bool mainPath = false, bool stop = true)
        {
            if (_conveyor is null || Math.Abs(destinationX - _lastStopX) <= tolerance) return;
            var arrival = destination.Kind != LayoutComponentKind.ExitPosition ? null : ArrivalSensor(destination, destinationX);
            if (arrival is { } sensor) RunConveyor(steps, prefix, destination, destination, [.. SensorsBefore(sensor.StopPos, mainPath), sensor], timerX: null, tolerance, stop);
            else RunConveyor(steps, prefix, destination, destination, SensorsBefore(destinationX, mainPath), destinationX, tolerance, stop);
        }

        // 배출 위치 영역 안에 정지 자리가 드는 쓸 수 있는 센서 중 배출 위치 중심에 가장 가까운 것(없으면 null).
        private (LayoutComponentDefinition Part, double StopPos)? ArrivalSensor(LayoutComponentDefinition exit, double exitX) =>
            UsableSensors(_lastStopX).Where(item => Math.Abs(item.StopPos - exitX) <= exit.Size.Width / 2)
                .OrderBy(item => Math.Abs(item.StopPos - exitX)).Select(item => ((LayoutComponentDefinition Part, double StopPos)?)item).FirstOrDefault();

        // 고정 라인스캔(시안 LS): 켜진 이송이 출구 도착까지 이어진 뒤 멈춘다. 도착 대기는 출구 영역 안 센서, 없으면 남은 거리 타이머(0.1 s 단위, 최소 0.1 s). 이미 영역 안이면 정지만, 출구가 없으면(null) 바로 정지한다.
        private void StopAtExit(List<SequenceStepDefinition> steps, LayoutComponentDefinition? exit, string prefix)
        {
            if (exit is not null && Math.Abs(LocalX(exit) - _lastStopX) > exit.Size.Width / 2)
            {
                if (!_conveyorOn) AddConveyorSignal(steps, $"{prefix}{exit.Id}.conveyor-run", on: true);
                if (ArrivalSensor(exit, LocalX(exit)) is { } sensor) AddDetect(steps, prefix, sensor.Part, sensor.StopPos);
                else steps.Add(Step($"{prefix}{exit.Id}.arrive", "transport", exit.Name, SequenceStepAction.Delay, "", Format(Math.Max(0.1, Math.Round(Math.Abs(LocalX(exit) - _lastStopX) / _speed, 1)))));
            }

            AddConveyorSignal(steps, exit is null ? $"{prefix}conveyor-stop" : $"{prefix}{exit.Id}.conveyor-stop", on: false);
            _conveyorOn = false;
        }

        protected void AddConveyorSignal(List<SequenceStepDefinition> steps, string id, bool on)
        {
            _usedParts.Add(_conveyor!.Id);
            steps.Add(Step(id, on ? "conveyor-run" : "conveyor-stop", _conveyor.Name, SequenceStepAction.SetSignal, _conveyorDevice!.Conveyor!.RunCommandChannelId, on ? "true" : "false"));
        }

        // 제한 시간은 타이머 이송 시간에 여유를 더한다.
        private void AddDetect(List<SequenceStepDefinition> steps, string prefix, LayoutComponentDefinition part, double stopPos)
        {
            int timeoutMs = (int)(Math.Max(10, Math.Ceiling(Math.Abs(stopPos - _lastStopX) / _speed) + 1) * 1000);
            _usedParts.Add(part.Id);
            steps.Add(Step($"{prefix}{part.Id}.detect", "detect", part.Name, SequenceStepAction.WaitSignal, Device(part)!.Sensor!.OutputChannelId, "true", timeoutMs));
        }

        // 이송을 시작해 sensors를 차례로 기다린 뒤 한 번 멈춘다(센서마다 멈추지 않음). timerX가 있으면 마지막 센서(없으면 출발 자리) 뒤 남은 거리를 타이머로 채운다.
        // 허용치 0 이송(카메라 · 푸셔 접근)의 타이머는 거리 ÷ 속도를 0.01 s 단위로 쓴다. 배출 위치 이송만 센서 없으면 최소 MinimumTransportSeconds, 센서 뒤 남은 거리는 0.1 s까지 허용한다. _lastStopX는 호출자가 갱신한다.
        protected void RunConveyor(List<SequenceStepDefinition> steps, string prefix, LayoutComponentDefinition runOwner, LayoutComponentDefinition stopOwner,
            IReadOnlyList<(LayoutComponentDefinition Part, double StopPos)> sensors, double? timerX, double tolerance, bool stop = true)
        {
            // 이송이 이미 켜져 있으면(고정 라인스캔의 둘째 카메라부터) 시작 스텝을 만들지 않고, stop이 false면 멈추지 않는다.
            if (!_conveyorOn) AddConveyorSignal(steps, $"{prefix}{runOwner.Id}.conveyor-run", on: true);
            foreach (var (part, stopPos) in sensors) AddDetect(steps, prefix, part, stopPos);

            if (timerX is { } target)
            {
                double remaining = Math.Abs(target - (sensors.Count > 0 ? sensors[^1].StopPos : _lastStopX));
                if (sensors.Count == 0 || remaining > tolerance)
                {
                    // 카메라 · 푸셔 접근(허용치 0)은 최소 시간 없이 0.01 s 단위, 배출 이송(허용치 > 0)만 시안 905행 식을 쓴다.
                    double seconds = tolerance == 0 ? Math.Max(0.01, Math.Round(remaining / _speed, 2))
                        : sensors.Count == 0 ? Math.Max(MinimumTransportSeconds, Math.Round(remaining / _speed, 1)) : Math.Max(0.1, Math.Round(remaining / _speed, 1));
                    steps.Add(Step($"{prefix}{runOwner.Id}.transport", "transport", runOwner.Name, SequenceStepAction.Delay, "", Format(seconds)));
                }
            }

            if (stop) AddConveyorSignal(steps, $"{prefix}{stopOwner.Id}.conveyor-stop", on: false);
            _conveyorOn = !stop;
        }

        // 이 유닛에서 컨베이어 이송 중에 기다릴 수 있는 감지 센서: 아직 안 쓴 DetectAllProducts 센서 중, 운반체 앞 끝이 감지 띠에 닿는 정지 자리가
        // fromX보다 하류이고 컨베이어 이송 범위 안이며 제품 높이 띠와 겹치는 것. 정지 자리 순.
        // shortcut: 회전된 컨베이어의 감지 띠 계산 생략 — 회전 라인이 생기면 로컬 좌표로 판정
        // on이 있으면 그 컨베이어 · 제품 Y 기준(로봇 이재의 A · B 확인), 없으면 지금 컨베이어 기준이다. 로봇 이재 유닛은 그 컨베이어 소속 센서만 쓴다.
        protected List<(LayoutComponentDefinition Part, double StopPos)> UsableSensors(double fromX, (LayoutComponentDefinition Conveyor, double CarrierY)? on = null)
        {
            var conveyor = on?.Conveyor ?? _conveyor;
            if (conveyor is null || conveyor.Transform.RotationDegrees != 0) return [];
            double carrierY = on?.CarrierY ?? _carrierY ?? _feed?.Transform.Y ?? conveyor.Transform.Y;
            var stage = on?.Conveyor ?? _stage;
            return _parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor && !_usedParts.Contains(part.Id) && Device(part)?.Sensor?.DetectAllProducts == true
                    && (stage is null || OwnerConveyor(part) == stage))
                .Select(part => (Part: part, StopPos: LocalXOn(part.Transform.X, part.Transform.Y, conveyor) -part.Size.Width / 2 - CarrierLength / 2))
                .Where(item =>
                {
                    double bandY = Device(item.Part)!.Sensor!.DetectionCenterY ?? item.Part.Transform.Y;
                    return item.StopPos > fromX && item.StopPos <= (conveyor.Size.Width - CarrierLength) / 2
                        && bandY - item.Part.Size.Height / 2 < carrierY + CarrierHalfHeight && bandY + item.Part.Size.Height / 2 > carrierY - CarrierHalfHeight;
                })
                .OrderBy(item => item.StopPos)
                .ToList();
        }

        // 출발 자리(_lastStopX)보다 하류이고 beforeX보다 상류인 쓸 수 있는 센서. enabled가 false면 비어 있다.
        private List<(LayoutComponentDefinition Part, double StopPos)> SensorsBefore(double beforeX, bool enabled) =>
            enabled ? UsableSensors(_lastStopX).Where(item => item.StopPos < beforeX).ToList() : [];

        // 제품 전체가 여유 2 mm를 두고 시야 안에 드는 정지 자리(시야 가로/2 − 제품 길이/2 − 2 이내)에서 카메라 정지 자리에 가장 가까운 쓸 수 있는 센서(없으면 null).
        private (LayoutComponentDefinition Part, double StopPos)? PickSensor(DeviceDefinition cameraDevice, double cameraStopX)
        {
            double reach = (cameraDevice.Camera!.Geometry?.FieldOfViewWidth ?? 120) / 2 - CarrierLength / 2 - 2;
            if (reach <= 0) return null;
            return UsableSensors(_lastStopX).Where(item => Math.Abs(item.StopPos - cameraStopX) <= reach)
                .OrderBy(item => Math.Abs(item.StopPos - cameraStopX))
                .Select(item => ((LayoutComponentDefinition Part, double StopPos)?)item)
                .FirstOrDefault();
        }

        private bool GripToolDevice(LayoutComponentDefinition part) =>
            part.Preset is "vacuum" or "gripper"
            && _parts.Any(robot => robot.Kind == LayoutComponentKind.Robot && Device(robot)?.Robot is { } definition && definition.IsVacuum == (part.Preset == "vacuum"));

        protected List<UnitSequenceUnusedComponent> Unused(List<LayoutComponentDefinition> exits, IEnumerable<LayoutComponentDefinition?> mountedStages, HashSet<string> downstreamCameras)
        {
            var unused = new List<UnitSequenceUnusedComponent>();
            var stages = mountedStages.OfType<LayoutComponentDefinition>().ToHashSet();
            bool firstFeed = true;
            foreach (var part in _parts)
            {
                UnitSequenceUnusedReason? reason = part.Kind switch
                {
                    // ProductNotSensed = 제품을 감지하지 못하는 센서 설정(DetectAllProducts가 true가 아님).
                    LayoutComponentKind.DigitalSensor when !_usedParts.Contains(part.Id) =>
                        Device(part)?.Sensor?.DetectAllProducts != true ? UnitSequenceUnusedReason.ProductNotSensed
                        : _conveyor is null && _table is null ? UnitSequenceUnusedReason.NoConveyor : UnitSequenceUnusedReason.NotGenerated,
                    LayoutComponentKind.Camera when _lineScanWithoutConveyor.Contains(part.Id) => UnitSequenceUnusedReason.LineScanWithoutConveyor,
                    // R5J0: 고정 제품 자리가 시야 밖이라 만들지 않은 카메라는 [컨베이어 넣기]로 알린다(R5J1).
                    LayoutComponentKind.Camera when _outOfView.Contains(part.Id) => UnitSequenceUnusedReason.NoConveyor,
                    LayoutComponentKind.Camera when downstreamCameras.Contains(part.Id) => UnitSequenceUnusedReason.DownstreamOfExit,
                    // 로봇 이재 유닛에서 B 밖(A 위) 카메라는 집기 전 판정이 필요해 만들지 않는다(시안 R224, NG 놓기 점 대기). 단 A 위 고정 라인스캔 카메라는 R5ZR7①로 이송 중 촬영하므로 쓰인 것이다.
                    LayoutComponentKind.Camera when !InStage(part) && !_usedParts.Contains(part.Id) => UnitSequenceUnusedReason.NotGenerated,
                    LayoutComponentKind.Robot when !_usedParts.Contains(part.Id) => _robotReasons.GetValueOrDefault(part.Id, UnitSequenceUnusedReason.NotGenerated),
                    // 같은 유닛 로봇의 집기 도구(진공 흡착/그리퍼)와 종류가 같은 장치는 로봇이 쓰므로 쓰이지 않은 장치가 아니다(spec5:1497 R5Y5 · 1500 R5ZB2).
                    LayoutComponentKind.PneumaticCylinder when GripToolDevice(part) => null,
                    LayoutComponentKind.PneumaticCylinder when !_usedParts.Contains(part.Id) => UnitSequenceUnusedReason.CylinderNotPusher,
                    LayoutComponentKind.LinearStage when !stages.Contains(part) && !_usedParts.Contains(part.Id) => UnitSequenceUnusedReason.AxisWithoutCamera,
                    LayoutComponentKind.Conveyor when !_usedParts.Contains(part.Id) =>
                        exits.Count == 0 ? UnitSequenceUnusedReason.NoExitPosition : UnitSequenceUnusedReason.NotGenerated,
                    LayoutComponentKind.FeedPosition => firstFeed ? null : UnitSequenceUnusedReason.NotGenerated,
                    // 테이블 유닛은 판정 분기가 없어 배출에 쓴 위치 하나만 쓰인 것이다.
                    LayoutComponentKind.ExitPosition when _table is not null => _usedExits.Contains(part.Id) ? null : UnitSequenceUnusedReason.NotGenerated,
                    // 보내기로 끝나는 유닛은 NG가 아닌 배출 위치를 쓰지 않고, NG 배출 위치는 NG 갈래가 만들어졌을 때만 쓴다.
                    LayoutComponentKind.ExitPosition when _sendTo is not null && (part.MaterialRoute != "NG" || !_ngBranchBuilt) && !_usedExits.Contains(part.Id) => UnitSequenceUnusedReason.NotGenerated,
                    // route가 겹치지 않으면 유닛 ID 배출이 route로 각각 고르므로 모두 쓰인 것이고, 겹치면 스텝이 대상으로 삼은 것만 쓰인 것이다.
                    LayoutComponentKind.ExitPosition => !_idRule || _usedExits.Contains(part.Id) ? null : UnitSequenceUnusedReason.NotGenerated,
                    LayoutComponentKind.DigitalIo or LayoutComponentKind.RotaryStage when _usedParts.Contains(part.Id) => null,
                    LayoutComponentKind.DigitalIo or LayoutComponentKind.RotaryStage => UnitSequenceUnusedReason.NotGenerated,
                    _ => null
                };
                if (part.Kind == LayoutComponentKind.FeedPosition) firstFeed = false;
                if (reason is { } value) unused.Add(new UnitSequenceUnusedComponent(part.Id, value));
            }

            return unused;
        }

        // 스캔 카메라(ScanLength > 0)가 축 장착이거나 시야 아래(회전 0 유닛 컨베이어 사각형 + 60 mm)에 컨베이어가 없으면 촬영 스텝을 만들지 않고 이유를 기록한다.
        // shortcut: 시뮬레이션 MachineProjectRuntimeCameraCompiler.ResolveScanConveyor와 같은 식 — Sequence가 Simulation을 참조하지 않아 복제, 그쪽이 바뀌면 함께 바꾼다.
        protected bool LineScanWithoutConveyor(LayoutComponentDefinition part)
        {
            if (HardwareLineScanProfile.IsEnabled(Device(part)))
            {
                var belt = HardwareLineScanProfile.ResolveBelt(_project, _parts, part, HardwareLineScanProfile.ConveyorId(Device(part))).Belt;
                if (belt is not null && belt.Id == _conveyor?.Id &&
                    HardwareLineScanProfile.EntrySensors(_project, _parts, _unit.Id, Device(part)?.Camera?.TriggerInputChannelId).Count() == 1)
                    return false;
                _lineScanWithoutConveyor.Add(part.Id);
                return true;
            }
            if (Device(part)?.Camera is not { ScanLength: > 0 } camera) return false;
            const double margin = 60;
            // 축 장착 카메라(프로젝트에 축이 있음)는 축 스캔이라 컨베이어가 필요 없다.
            // 축에 실린 지그 스캔은 `FixedJigAxisId`가 있을 때만 만든다(JigScanStage).
            if (JigScanStage(part) is not null) return false;
            bool without = MountedStage(part) is null && (camera.Geometry?.AxisId is not null || part.MountedOnComponentId is not null)
                || MountedStage(part) is null && !_parts.Any(conveyor => conveyor.Kind == LayoutComponentKind.Conveyor && conveyor.Transform.RotationDegrees == 0
                    && Math.Abs(part.Transform.X - conveyor.Transform.X) <= conveyor.Size.Width / 2 + margin && Math.Abs(part.Transform.Y - conveyor.Transform.Y) <= conveyor.Size.Height / 2 + margin);
            if (without) _lineScanWithoutConveyor.Add(part.Id);
            return without;
        }

        // R5Q2 · R5ZS0: 컨베이어 · 테이블 · 보내기가 없는 유닛에서 FixedJigAxisId가 가리키는 축(LinearStage 부품). 카메라가 고정(축 · 부품 장착 아님)이고 ScanLength > 0이면 제품이 축으로 스캔 이송된다.
        // 로봇 이재는 컨베이어가 있어야 만들어지므로 컨베이어 조건이 로봇 없음을 포함한다.
        private LayoutComponentDefinition? JigScanStage(LayoutComponentDefinition camera) =>
            _unit.FixedJigAxisId is { Length: > 0 } axisId && _conveyor is null && _table is null && _sendTo is null
            && Device(camera)?.Camera is { ScanLength: > 0 } definition && definition.Geometry?.AxisId is null && camera.MountedOnComponentId is null
            && _project.Axes.Any(axis => axis.Id == axisId)
                ? _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId) : null;

        private LayoutComponentDefinition? JigGridStage(LayoutComponentDefinition camera) =>
            _sendTo is null && Device(camera)?.Camera is { CaptureSpotCount: 2 or 4 or 6 or 9 } definition
                ? MovingJigStage(_parts, _unit, camera, definition) : null;

        // 시안 v17:5983: 검사 제공자가 none인 카메라는 촬영만 하고 검사 스텝 · 판정 분기를 만들지 않는다.
        protected static bool Inspects(DeviceDefinition device) => device.Camera?.Inspection?.Provider != CameraInspectionProvider.None;

        protected DeviceDefinition? Device(LayoutComponentDefinition part) => _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

        // 카메라가 축에 장착됐으면 그 LinearStage 부품(축이 프로젝트에 있을 때만).
        protected LayoutComponentDefinition? MountedStage(LayoutComponentDefinition camera) =>
            Device(camera)!.Camera!.Geometry?.AxisId is { Length: > 0 } axisId && _project.Axes.Any(axis => axis.Id == axisId)
                ? _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId)
                : null;

        // 컨베이어 로컬 X(WorkpieceRuntimeState와 같은 식). 컨베이어가 없으면 월드 X.
        protected double LocalX(LayoutComponentDefinition part) => LocalXOn(part.Transform.X, part.Transform.Y, null);

        protected double LocalXOn(double x, double y, LayoutComponentDefinition? on)
        {
            var conveyor = on ?? _conveyor;
            if (conveyor is null) return x;
            double radians = conveyor.Transform.RotationDegrees * Math.PI / 180d;
            return (x - conveyor.Transform.X) * Math.Cos(radians) + (y - conveyor.Transform.Y) * Math.Sin(radians);
        }

        // 로봇 이재 유닛은 지금 단계 컨베이어 소속 부품만 쓴다. 이재가 아니면 모두 쓴다.
        private bool InStage(LayoutComponentDefinition part) => _stage is null || OwnerConveyor(part) == _stage;

        // 부품 X가 컨베이어 가로 범위에 들고 Y가 가장 가까운 컨베이어(센서 · 카메라 · 배출 위치는 컨베이어 옆에 놓이므로 Y 범위는 보지 않는다).
        // shortcut: 회전 0 컨베이어만 본다, 회전 컨베이어 로봇 이재가 생기면 로컬 좌표로 판정
        protected LayoutComponentDefinition? OwnerConveyor(LayoutComponentDefinition part) =>
            _parts.Where(item => item.Kind == LayoutComponentKind.Conveyor && Device(item)?.Conveyor is not null && item.Transform.RotationDegrees == 0
                    && Math.Abs(part.Transform.X - item.Transform.X) <= item.Size.Width / 2)
                .MinBy(item => Math.Abs(part.Transform.Y - item.Transform.Y));

        protected static bool Contains(LayoutComponentDefinition conveyor, double x, double y) =>
            conveyor.Transform.RotationDegrees == 0 && Math.Abs(x - conveyor.Transform.X) <= conveyor.Size.Width / 2 && Math.Abs(y - conveyor.Transform.Y) <= conveyor.Size.Height / 2;

        // 로봇 이재(시안 A2-9): P1이 투입 컨베이어 A 안, P2가 같은 유닛의 다른 컨베이어 B 안이고 A · B 위에 각각 쓸 수 있는 감지 센서가 있는 첫 로봇으로 만든다.
        // 순서: A 이송 · 감지 · 정지 → P1 이동 → 도달 → 그리퍼 닫기 → 감지 → P2 이동 → 도달 → 그리퍼 열기. 뒤 단계는 B를 기준으로 호출자가 이어 만든다(컨베이어 상태는 이 메서드가 한 번에 B로 바꾼다).
        // 위치 도달 입력은 엔진 실행으로 확인했다: 이동 명령을 켠 틱의 물리 갱신에서 바로 OFF가 되어 다음 대기가 이전 점 도달(ON)에 통과하지 않으므로 별도 대기를 두지 않는다.
        // shortcut: 로봇이 사이클 끝에 P1로 돌아오지 않는다 — 한 실행에서 사이클을 반복하면 둘째부터 로봇이 P2에 있어 P1 집기가 어긋나므로, 복귀 스텝이 필요해지면 넣는다.
        protected (SequenceStepDefinition Branch, List<SequenceStepDefinition> NgSteps)? _robotPickInspection = null;

        protected bool ChannelIs(string id, ChannelKind kind) => _project.Channels.Any(channel => channel.Id == id && channel.Kind == kind);

        // 제품 정지 자리: 유닛의 고정 제품 X · Y(R5Z10)가 있으면 그 값, 아니면 컨베이어(회전 0) 위 접근 뒤 정지 자리. 컨베이어가 없으면 기계 프레임 · 유닛 기준 원점.
        private (double X, double Y) ProductSpot(double offsetX = 0, double offsetY = 0)
        {
            var frame = _parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.MachineFrame);
            return ((_unit.FixedProductX ?? (_conveyor is not null ? _conveyor.Transform.X + _lastStopX : frame?.Transform.X ?? _unit.BaseOrigin?.X ?? 0)) + offsetX,
                (_unit.FixedProductY ?? (_conveyor is not null ? _conveyor.Transform.Y : frame?.Transform.Y ?? _unit.BaseOrigin?.Y ?? 0)) + offsetY);
        }

        // R5B1: 단일 촬영 위치의 "검사 위치 이동" 값. 장착 카메라 시야 안 범위(R5B0)의 가운데를 쓰고, 범위를 못 구하면 전과 같은 제품 자리 투영 값이다.
        // 잘림 알림(AxisTargetClipped)은 스텝에 실제로 넣는 값 기준이다: 가운데 값은 이미 축 리밋 안이라 알리지 않고, 범위를 못 구해 투영 값을 쓸 때만 AxisTarget이 낸다.
        private double InspectTarget(LayoutComponentDefinition camera, LayoutComponentDefinition stage, bool sensorStop, out UnitSequenceTargetSourceKind kind)
        {
            if (FieldRangeMiddle(camera, stage) is { } middle)
            {
                kind = UnitSequenceTargetSourceKind.FieldRange;
                return middle;
            }

            double projected = AxisTarget(camera, stage);
            var direction = StageDirection(stage.Transform.RotationDegrees);
            bool fixedProduct = (Math.Abs(direction.X) >= Math.Abs(direction.Y) ? _unit.FixedProductX : _unit.FixedProductY) is not null;
            kind = fixedProduct ? UnitSequenceTargetSourceKind.FixedProduct : sensorStop ? UnitSequenceTargetSourceKind.SensorStop : UnitSequenceTargetSourceKind.Default;
            return projected;
        }

        // R5B0 범위 계산(CaptureFitCalculator.AxisTarget · Margin)과 같은 식: 제품 전체가 시야 안, 여유 max(2 mm, 3 px), 0.1 단위 안쪽 반올림, 축 리밋으로 자름, 가운데를 0.1로 반올림.
        // Machine.Sequence는 Machine.Simulation을 참조하지 않아 식만 옮겼다 — 그쪽이 바뀌면 함께 바꾼다(R5X4 "R5B1과 같은 식").
        // 제품 길이는 운반체(CarrierLength). R5Q3: Y 방향 축(90° · 270°)은 시야 세로 · 세로 해상도 · 운반체 폭(24)과 카메라 Y(Geometry.CenterY + 축 이동)로 같은 식을 쓴다.
        // shortcut: R5B0 힌트 화면은 +X 방향 축만 구하므로 Y 방향은 생성기만 구한다(−X · 비직교 방향 · 라인스캔 · 범위 폭 0.1 미만은 null), 힌트가 Y까지 넓어지면 함께 맞춘다.
        private double? FieldRangeMiddle(LayoutComponentDefinition camera, LayoutComponentDefinition stage,
            (double X, double Y)? chainDirection = null, double? chainCenter = null)
        {
            var device = Device(camera)!;
            if (device.Camera!.Geometry is not { } geometry || device.Camera.ScanLength is > 0) return null;
            var direction = chainDirection ?? StageDirection(stage.Transform.RotationDegrees);
            if (chainDirection is null && stage.MountedOnComponentId is { } parentId
                && _parts.Any(part => part.Id == parentId && part.Kind == LayoutComponentKind.LinearStage)) direction = (1, 0);
            bool alongY = direction.X == 0 && Math.Abs(direction.Y) == 1;
            if (direction != (1, 0) && !alongY) return null;
            var axis = _project.Axes.First(item => item.Id == stage.BehaviorBindingId);
            double fov = alongY ? geometry.FieldOfViewHeight : geometry.FieldOfViewWidth, length = alongY ? CarrierHalfHeight * 2 : CarrierLength;
            int resolution = alongY ? geometry.ResolutionHeight : geometry.ResolutionWidth;
            double margin = resolution <= 0 ? 2 : Math.Max(2, 3 * fov / resolution);
            double half = (fov - length) / 2 - margin;
            if (!double.IsFinite(half) || half < 0) return null;
            // 카메라 Y = CenterY + (p + OffsetX)·dy 이므로 제품 Y가 시야 가운데가 되는 p = dy·(제품 Y − CenterY) − OffsetX (AxisTarget과 같은 식).
            double center = chainCenter ?? (alongY ? direction.Y * (ProductSpot().Y - geometry.CenterY) - geometry.OffsetX : ProductSpot().X - stage.Transform.X - geometry.OffsetX);
            double min = center - half, max = center + half;
            if (axis.SoftLimitMin is { } low) min = Math.Max(min, low);
            if (axis.SoftLimitMax is { } high) max = Math.Min(max, high);
            double inner = Math.Round(Math.Ceiling(Math.Round(min * 10, 9)) / 10, 1), outer = Math.Round(Math.Floor(Math.Round(max * 10, 9)) / 10, 1);
            if (!double.IsFinite(inner) || !double.IsFinite(outer) || Math.Round(outer - inner, 9) < 0.1) return null;
            return Math.Round((inner + outer) / 2, 1);
        }

        private double AxisTarget(LayoutComponentDefinition camera, LayoutComponentDefinition stage, double offsetX = 0, double offsetY = 0, bool useMountedDirection = false)
        {
            var axis = _project.Axes.First(item => item.Id == stage.BehaviorBindingId);
            var (productX, productY) = ProductSpot(offsetX, offsetY);
            var geometry = Device(camera)!.Camera!.Geometry!;
            // shortcut: 런타임 LayoutMountResolver.StageDirection · ResolveCameraPosition과 같은 식 — 그쪽이 바뀌면 함께 바꾼다
            // Grid axes follow their own movement directions, as in LayoutMountResolver.
            var direction = StageDirection(stage.Transform.RotationDegrees);
            if (!useMountedDirection && stage.MountedOnComponentId is { } parentId && _parts.Any(part => part.Id == parentId && part.Kind == LayoutComponentKind.LinearStage)) direction = (1, 0);
            // 축 위치 p의 카메라 = (스테이지 X + (p + OffsetX)·dx, CenterY + (p + OffsetX)·dy). 목표 p = (제품 − 축 0일 때 카메라)를 스테이지 방향에 투영한 값.
            double target = Math.Round(direction.X * (productX - stage.Transform.X - geometry.OffsetX * direction.X)
                + direction.Y * (productY - geometry.CenterY - geometry.OffsetX * direction.Y), 1);
            return ClipToSoftLimits(stage, axis, target);
        }

        // R5ZS0: 제품이 축에 실린 지그 스캔의 스캔 끝 위치 c. 제품 중심(스테이지 + p·dir + 캐리지 기준 오프셋)이 시야 중심에 오는 p.
        // 스테이지 Transform = 축 0 위치로 본다. 스테이지 방향은 AxisTarget과 같다.
        private double JigScanEnd(LayoutComponentDefinition camera, LayoutComponentDefinition stage)
        {
            var axis = _project.Axes.First(item => item.Id == stage.BehaviorBindingId);
            var direction = StageDirection(stage.Transform.RotationDegrees);
            if (stage.MountedOnComponentId is { } parentId && _parts.Any(part => part.Id == parentId && part.Kind == LayoutComponentKind.LinearStage)) direction = (1, 0);
            var (centerX, centerY) = FieldCenter(camera);
            double target = Math.Round(direction.X * (centerX - stage.Transform.X - (_unit.FixedProductX ?? 0))
                + direction.Y * (centerY - stage.Transform.Y - (_unit.FixedProductY ?? 0)), 1);
            return ClipToSoftLimits(stage, axis, target);
        }

        private double ClipToSoftLimits(LayoutComponentDefinition stage, Core.Axes.VirtualAxisDefinition axis, double target)
        {
            double applied = Math.Max(axis.SoftLimitMin ?? double.NegativeInfinity, Math.Min(axis.SoftLimitMax ?? double.PositiveInfinity, target));
            // 소프트 리밋 자르기는 투영 값 기준이다. 리밋이 둘 다 있어야 알림 줄(최솟값~최댓값)을 쓸 수 있다. 같은 스테이지 · 계산 값은 한 번만 알린다.
            if (applied != target && axis.SoftLimitMin is { } minimum && axis.SoftLimitMax is { } maximum)
            {
                var warning = new UnitSequenceGenerationWarning(UnitSequenceWarningKind.AxisTargetClipped, stage.Id, target, applied, minimum, maximum);
                if (!_warnings.Contains(warning)) _warnings.Add(warning);
            }

            return applied;
        }

        // 라인 스캔 카메라: 촬영 위치 c를 스캔 끝으로 보고 시작 위치 = c − L(scanSign +1), 축 아래쪽 범위를 벗어나면 c + L(−1), 둘 다 벗어나면 범위로 자른다.
        private double ScanStart(LayoutComponentDefinition stage, double c, double length, out int scanSign)
        {
            scanSign = 0;
            if (length <= 0) return c;
            var axis = _project.Axes.First(item => item.Id == stage.BehaviorBindingId);
            double min = axis.SoftLimitMin ?? double.NegativeInfinity, max = axis.SoftLimitMax ?? double.PositiveInfinity;
            if (c - length >= min) { scanSign = 1; return c - length; }
            if (c + length <= max) { scanSign = -1; return c + length; }
            scanSign = 1;
            return Math.Max(min, Math.Min(max, c - length));
        }

        // shortcut: 런타임 LayoutMountResolver.StageDirection · ResolveCameraPosition과 같은 식 — 그쪽이 바뀌면 함께 바꾼다
        internal static (double X, double Y) StageDirection(double rotationDegrees)
        {
            double turn = rotationDegrees % 360;
            if (turn < 0) turn += 360;
            return turn switch
            {
                0 => (1, 0),
                90 => (0, 1),
                180 => (-1, 0),
                270 => (0, -1),
                _ => (Math.Cos(turn * Math.PI / 180), Math.Sin(turn * Math.PI / 180))
            };
        }

        protected static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
