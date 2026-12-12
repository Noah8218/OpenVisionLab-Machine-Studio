using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

public enum RobotStepKind { MoveAndWait, GripAndConfirm, Release }

public enum SequenceAuthoringTargetKind
{
    DigitalInput,
    DigitalOutput,
    Axis,
    Camera,
    Workpiece,
    Subsequence,
    Unit,
    Conveyor,
    FeedPosition,
    ExitPosition,
    AnalogInput
}

public sealed record SequenceAuthoringTarget(
    string Id,
    string Name,
    SequenceAuthoringTargetKind Kind,
    string DefaultParameter = "",
    string CylinderName = "",
    string SignalName = "",
    string ExtendedSensorId = "",
    string RetractedSensorId = "",
    bool InSequenceUnit = false,
    string DisplayTag = "",
    string OutputName = "",
    string? EngineeringUnit = null)
{
    // 선택 상자 값의 접근성 이름은 항목의 ToString이다(역할 검증 2회차: "SequenceAuthoringTarget { Id = axis-1, … }"가 읽혔다).
    // 화면 글과 같게 이름 끝의 " (ID)"를 떼고 화면 태그를 붙인다.
    public override string ToString()
    {
        string suffix = $" ({Id})";
        string name = Name.EndsWith(suffix, StringComparison.Ordinal) ? Name[..^suffix.Length] : Name;
        return DisplayTag.Length > 0 ? $"{name} · {DisplayTag}" : name;
    }
}

public sealed record SequenceStepTemplateDefinition(
    string Id,
    string Name,
    SequenceStepAction Action,
    string DefaultParameter,
    int DefaultTimeoutMs,
    IReadOnlyList<SequenceAuthoringTargetKind> TargetKinds)
{
    // 선택 상자 값의 접근성 이름(record 기본값 대신 이름). 한국어 이름은 화면의 변환기(LocalizedSequenceTemplateNameConverter)가 붙인다.
    public override string ToString() => Name;
}

public sealed record SequenceStepDraftResult(
    bool IsCreated,
    string Message,
    SequenceStepDefinition? Step)
{
    public static SequenceStepDraftResult Created(SequenceStepDefinition step) =>
        new(true, $"Created '{step.Name}'.", step);

    public static SequenceStepDraftResult Rejected(string message) =>
        new(false, message, null);
}

/// <summary>
/// Source-neutral target filtering and deterministic drafts for the first
/// Sequence authoring templates. It never compiles or executes a Sequence.
/// </summary>
public sealed class SequenceStepTemplateCatalog
{
    private static readonly IReadOnlyList<SequenceStepTemplateDefinition> Definitions =
        Array.AsReadOnly(
        [
            Template(
                "set-output-on",
                "Set output ON",
                SequenceStepAction.SetSignal,
                "true",
                0,
                SequenceAuthoringTargetKind.DigitalOutput),
            Template(
                "set-output-off",
                "Set output OFF",
                SequenceStepAction.SetSignal,
                "false",
                0,
                SequenceAuthoringTargetKind.DigitalOutput),
            Template(
                "wait-input-on",
                "Wait for input ON",
                SequenceStepAction.WaitSignal,
                "true",
                5000,
                SequenceAuthoringTargetKind.DigitalInput),
            Template(
                "wait-input-off",
                "Wait for input OFF",
                SequenceStepAction.WaitSignal,
                "false",
                5000,
                SequenceAuthoringTargetKind.DigitalInput),
            Template(
                "move-axis-home",
                "Move axis to home",
                SequenceStepAction.MoveAxis,
                "",
                0,
                SequenceAuthoringTargetKind.Axis),
            Template(
                "wait-axis-done",
                "Wait for axis done",
                SequenceStepAction.WaitAxisDone,
                "",
                5000,
                SequenceAuthoringTargetKind.Axis),
            Template(
                "trigger-camera",
                "Trigger virtual camera",
                SequenceStepAction.TriggerCamera,
                "default",
                0,
                SequenceAuthoringTargetKind.Camera),
            Template(
                "feed-workpiece",
                "Feed workpiece",
                SequenceStepAction.FeedWorkpiece,
                "",
                0,
                SequenceAuthoringTargetKind.Workpiece),
            Template(
                "eject-workpiece",
                "Eject workpiece",
                SequenceStepAction.EjectWorkpiece,
                "",
                0,
                SequenceAuthoringTargetKind.Workpiece),
            Template("delay", "시간 지연 (초)", SequenceStepAction.Delay, "1.5", 0),
            Template("mark-workpiece", "Virtual mark", SequenceStepAction.MarkWorkpiece, "", 0, SequenceAuthoringTargetKind.Camera),
            Template("correct-pose", "Measured pose correction", SequenceStepAction.CorrectPose, "", 5000, SequenceAuthoringTargetKind.Camera),
            Template("feed-unit", "유닛 작업물 투입", SequenceStepAction.FeedUnitWorkpiece, "", 30000, SequenceAuthoringTargetKind.Unit),
            Template("receive-unit", "유닛 작업물 수신", SequenceStepAction.ReceiveUnitWorkpiece, "", 30000, SequenceAuthoringTargetKind.Unit),
            Template("transfer-unit", "다음 유닛으로 이송 (초)", SequenceStepAction.TransferUnitWorkpiece, "1", 30000, SequenceAuthoringTargetKind.Conveyor, SequenceAuthoringTargetKind.Unit),
            Template("eject-unit", "검사 결과에 따라 배출", SequenceStepAction.EjectUnitWorkpiece, "auto", 0, SequenceAuthoringTargetKind.Unit),
            Template("branch-inspection", "유닛 검사 OK/NG 분기", SequenceStepAction.BranchInspection, "", 0, SequenceAuthoringTargetKind.Unit),
            Template("wait-analog-range", "Wait for analog range", SequenceStepAction.WaitAnalogRange, "0;0", 5000, SequenceAuthoringTargetKind.AnalogInput),
            Template("branch-analog-range", "Branch on analog range", SequenceStepAction.BranchAnalogRange, "0;0", 0, SequenceAuthoringTargetKind.AnalogInput),
            Template(
                "call-subsequence",
                "Call subsequence",
                SequenceStepAction.CallSubsequence,
                "",
                0,
                SequenceAuthoringTargetKind.Subsequence)
        ]);

    private static readonly IReadOnlyList<string> BooleanParameters =
        Array.AsReadOnly(["true", "false"]);
    private static readonly IReadOnlyList<string> NoParameterChoices =
        Array.Empty<string>();

    public static bool IsActionAvailable(SequenceStepAction action) =>
        !Extensions.AcquisitionRequiredStep.Handles(action) || Extensions.SequenceStepHandlers.TryGet(action, out _);

    public IReadOnlyList<SequenceStepTemplateDefinition> Templates =>
        Definitions.Where(template => IsActionAvailable(template.Action)).ToArray();

    public IReadOnlyList<SequenceStepTemplateDefinition> GetAvailableTemplates(
        IEnumerable<SequenceAuthoringTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        HashSet<SequenceAuthoringTargetKind> availableKinds = targets
            .Where(IsUsableTarget)
            .Select(target => target.Kind)
            .ToHashSet();

        return Templates
            .Where(template => template.TargetKinds.Count == 0 || template.TargetKinds.Any(availableKinds.Contains))
            .ToArray();
    }

    public IReadOnlyList<SequenceAuthoringTarget> GetTargets(
        SequenceStepAction action,
        IEnumerable<SequenceAuthoringTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        HashSet<SequenceAuthoringTargetKind> acceptedKinds = TargetKindsFor(action).ToHashSet();
        if (acceptedKinds.Count == 0)
        {
            return Array.Empty<SequenceAuthoringTarget>();
        }

        return targets
            .Where(target => IsUsableTarget(target) && acceptedKinds.Contains(target.Kind))
            .GroupBy(target => target.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }

    public IReadOnlyList<string> GetParameterOptions(SequenceStepAction action) =>
        action is SequenceStepAction.SetSignal or SequenceStepAction.WaitSignal or SequenceStepAction.IfSignal
            ? BooleanParameters
            : NoParameterChoices;

    public SequenceStepDraftResult CreateDraft(
        string? templateId,
        string? stepId,
        IEnumerable<SequenceAuthoringTarget> targets,
        SequenceStepDefinition? previousStep = null,
        bool autoSelectOnlyWhenUnambiguous = false)
    {
        ArgumentNullException.ThrowIfNull(targets);
        SequenceStepTemplateDefinition? template = Templates.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, templateId, StringComparison.Ordinal));
        if (template is null)
        {
            return SequenceStepDraftResult.Rejected($"Unknown Sequence step template '{templateId}'.");
        }

        if (string.IsNullOrWhiteSpace(stepId))
        {
            return SequenceStepDraftResult.Rejected("A stable step id is required.");
        }

        var candidates = GetTargets(template.Action, targets)
            .Where(candidate => template.TargetKinds.Contains(candidate.Kind))
            .ToArray();
        SequenceAuthoringTarget? target = autoSelectOnlyWhenUnambiguous
            ? PickTarget(template.Action, candidates, targets, previousStep)
            : candidates.FirstOrDefault();
        if (candidates.Length == 0 && template.TargetKinds.Count != 0)
        {
            return SequenceStepDraftResult.Rejected(
                $"Template '{template.Name}' has no compatible authored target.");
        }

        bool requiresWorkpiece = template.Action is SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece;
        string parameter = template.Action == SequenceStepAction.MoveAxis && target is not null
            ? target.DefaultParameter
            : template.DefaultParameter;
        return SequenceStepDraftResult.Created(new SequenceStepDefinition
        {
            Id = stepId,
            Name = template.Name,
            Action = template.Action,
            TargetId = requiresWorkpiece ? string.Empty : target?.Id ?? string.Empty,
            Parameter = parameter,
            TimeoutMs = template.DefaultTimeoutMs
        });
    }

    // spec5:884 대상 자동 선택: 실린더 전진/후진 명령 뒤 ON 대기면 전진/후진 완료 → 앞 스텝의 대상 → 후보가 정확히 1개일 때만. 아니면 null(자동 선택 안 함).
    private static SequenceAuthoringTarget? PickTarget(
        SequenceStepAction action,
        IReadOnlyList<SequenceAuthoringTarget> candidates,
        IEnumerable<SequenceAuthoringTarget> allTargets,
        SequenceStepDefinition? previousStep)
    {
        if (previousStep is { TargetId.Length: > 0 })
        {
            if (action == SequenceStepAction.WaitSignal
                && previousStep.Action == SequenceStepAction.SetSignal
                && allTargets.FirstOrDefault(item => item.Id == previousStep.TargetId) is { CylinderName.Length: > 0 } cylinder)
            {
                string sensorId = bool.TryParse(previousStep.Parameter, out bool on) && !on ? cylinder.RetractedSensorId : cylinder.ExtendedSensorId;
                if (candidates.FirstOrDefault(item => item.Id == sensorId) is { } sensor) return sensor;
            }
            if (candidates.FirstOrDefault(item => item.Id == previousStep.TargetId) is { } same) return same;
        }
        // 후보 수는 그 시퀀스의 유닛 소속만 센다. 유닛 소속 표시가 하나도 없으면(유닛 없음) 전체를 센다.
        var scoped = candidates.Any(item => item.InSequenceUnit) ? candidates.Where(item => item.InSequenceUnit).ToArray() : candidates.ToArray();
        return scoped.Length == 1 ? scoped[0] : null;
    }

    /// <summary>
    /// 로봇 동작 스텝 묶음(spec5 R5ZJ2 · R5Z41). 신호 이름 · 동작 · 매개변수는 UnitSequenceGenerator의 로봇 스텝과 같고,
    /// 대상은 항상 그 로봇의 신호(이동 명령 · 위치 도달 · 그리퍼)다. 채널이 비어 있으면 빈 목록. stepName(role, 대상 이름)은 호출자가 지역화한다.
    /// </summary>
    public static IReadOnlyList<SequenceStepDefinition> CreateRobotSteps(
        RobotStepKind kind,
        string robotName,
        RobotDefinition robot,
        RobotPointDefinition? point,
        int firstOrdinal,
        Func<string, string, string> stepName)
    {
        ArgumentNullException.ThrowIfNull(robot);
        ArgumentNullException.ThrowIfNull(stepName);
        int ordinal = firstOrdinal;
        SequenceStepDefinition Make(string role, string targetName, SequenceStepAction action, string target, string parameter, int timeoutMs = 0) => new()
        {
            Id = $"step-{ordinal++}",
            Name = stepName(role, targetName),
            Action = action,
            TargetId = target,
            Parameter = parameter,
            TimeoutMs = timeoutMs
        };

        switch (kind)
        {
            case RobotStepKind.MoveAndWait:
                if (point is null || point.MoveCommandChannelId.Length == 0 || robot.InPositionChannelId.Length == 0) return [];
                string target = $"{robotName} {point.Name}";
                return
                [
                    Make("robot-move", target, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "true"),
                    Make("robot-arrive", target, SequenceStepAction.WaitSignal, robot.InPositionChannelId, "true", UnitSequenceGenerator.FeedTimeoutMs),
                    Make("robot-move-off", target, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "false")
                ];
            case RobotStepKind.GripAndConfirm:
                if (robot.GripCommandChannelId.Length == 0 || robot.GrippedChannelId.Length == 0) return [];
                return
                [
                    Make(robot.IsVacuum ? "robot-vacuum-on" : "robot-grip", robotName, SequenceStepAction.SetSignal, robot.GripCommandChannelId, "true"),
                    Make(robot.IsVacuum ? "robot-vacuum-confirm" : "robot-gripped", robotName, SequenceStepAction.WaitSignal, robot.GrippedChannelId, "true", UnitSequenceGenerator.MotionTimeoutMs)
                ];
            case RobotStepKind.Release:
                if (robot.GripCommandChannelId.Length == 0) return [];
                return [Make(robot.IsVacuum ? "robot-vacuum-off" : "robot-release", robotName, SequenceStepAction.SetSignal, robot.GripCommandChannelId, "false")];
            default:
                return [];
        }
    }

    private static SequenceStepTemplateDefinition Template(
        string id,
        string name,
        SequenceStepAction action,
        string defaultParameter,
        int defaultTimeoutMs,
        params SequenceAuthoringTargetKind[] targetKinds) =>
        new(id, name, action, defaultParameter, defaultTimeoutMs, Array.AsReadOnly(targetKinds));

    private static IReadOnlyList<SequenceAuthoringTargetKind> TargetKindsFor(
        SequenceStepAction action) => action switch
    {
        SequenceStepAction.SetSignal => [SequenceAuthoringTargetKind.DigitalOutput],
        SequenceStepAction.IfSignal => [SequenceAuthoringTargetKind.DigitalInput],
        SequenceStepAction.WaitAnalogRange or SequenceStepAction.BranchAnalogRange => [SequenceAuthoringTargetKind.AnalogInput],
        SequenceStepAction.WaitSignal =>
        [
            SequenceAuthoringTargetKind.DigitalInput,
            SequenceAuthoringTargetKind.DigitalOutput
        ],
        SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone =>
            [SequenceAuthoringTargetKind.Axis],
        SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult or SequenceStepAction.MarkWorkpiece or SequenceStepAction.CorrectPose =>
            [SequenceAuthoringTargetKind.Camera],
        SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece =>
            [SequenceAuthoringTargetKind.Workpiece],
        SequenceStepAction.CallSubsequence => [SequenceAuthoringTargetKind.Subsequence],
        SequenceStepAction.FeedUnitWorkpiece => [SequenceAuthoringTargetKind.Unit, SequenceAuthoringTargetKind.FeedPosition],
        // 유닛 배출은 유닛 또는 그 유닛의 배출 위치(OK 배출구 · NG 박스)를 대상으로 쓴다. 컴파일러도 같은 유닛의 배출 위치를 받는다(ContainsExitPosition).
        SequenceStepAction.EjectUnitWorkpiece => [SequenceAuthoringTargetKind.Unit, SequenceAuthoringTargetKind.ExitPosition],
        SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.BranchInspection => [SequenceAuthoringTargetKind.Unit],
        SequenceStepAction.TransferUnitWorkpiece => [SequenceAuthoringTargetKind.Conveyor, SequenceAuthoringTargetKind.Unit],
        _ => Array.Empty<SequenceAuthoringTargetKind>()
    };

    private static bool IsUsableTarget(SequenceAuthoringTarget target) =>
        !string.IsNullOrWhiteSpace(target.Id);
}
