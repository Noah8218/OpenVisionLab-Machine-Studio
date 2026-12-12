using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Readiness;

public enum RunCauseKind { AxisMove, Timer, Sensor, Self }

public sealed record RunCause(RunCauseKind Kind, string SequenceId, string StepId, string? AxisId = null, string? ComponentId = null);

public sealed record AxisValueBasis(string AxisId, double StageOriginX, double? SoftLimitMin, double? SoftLimitMax, double HomePosition)
{
    public (double X, double Y) Direction { get; init; } = (1, 0);
}

/// <summary>
/// 역할: 알람 스텝 앞 실행 경로에서 제품과 카메라의 상대 위치를 마지막으로 바꾼 스텝(원인 스텝)과, 그 축 값의 기준(스테이지 원점 · 리밋 · 원점)을 찾는다.
/// 흐름: 시퀀스 · 스텝 확인 → 카메라 축 · 제품을 실은 축 · 컨베이어 구동 채널 · 센서 채널 수집 → 첫 스텝에서 알람 스텝까지 최단 경로 → 경로의 컨베이어 켜짐 기록 → 알람 바로 앞부터 거꾸로 첫 일치.
/// 상태: 없음(static). 프로젝트를 읽기만 한다.
/// 연관 클래스: MachineProjectDocument(입력), UnitSequenceGenerator(생성 스텝 순서 · ID 규칙), CaptureFitCalculator(고칠 값 계산이 쓰는 기준값 공급).
/// </summary>
public static class RunCauseStepResolver
{
    public static RunCause? Resolve(MachineProjectDocument project, string sequenceId, string alarmStepId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var sequence = project.Sequences.FirstOrDefault(item => item is not null && item.Id == sequenceId);
        var steps = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
        foreach (var item in sequence?.Steps.Where(item => item is not null) ?? []) steps.TryAdd(item.Id, item);
        if (sequence is null || !steps.TryGetValue(alarmStepId, out var alarm)) return null;

        var self = new RunCause(RunCauseKind.Self, sequenceId, alarmStepId);
        var parts = sequence.UnitId is null ? [] : project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == sequence.UnitId).ToList();
        DeviceDefinition? DeviceOf(LayoutComponentDefinition part) => project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

        var axes = new HashSet<string>(StringComparer.Ordinal);
        if (alarm.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult
            && project.Devices.FirstOrDefault(device => device.Id == alarm.TargetId)?.Camera is { } camera
            && (camera.Geometry?.AxisId ?? camera.NumericalInput?.AxisId) is { Length: > 0 } cameraAxis)
            axes.Add(cameraAxis);
        foreach (var stage in parts.Where(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage && !string.IsNullOrEmpty(part.BehaviorBindingId)))
            if (parts.Any(part => part.Kind == LayoutComponentKind.Workpiece && part.MountedOnComponentId == stage.Id)) axes.Add(stage.BehaviorBindingId!);

        var runChannels = parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).Select(part => DeviceOf(part)?.Conveyor?.RunCommandChannelId)
            .Where(channel => !string.IsNullOrEmpty(channel)).ToHashSet(StringComparer.Ordinal);
        var sensorParts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor))
            if (DeviceOf(part)?.Sensor?.OutputChannelId is { Length: > 0 } channel) sensorParts.TryAdd(channel, part.Id);

        var path = ShortestPath(steps, sequence.Steps.First(item => item is not null), alarmStepId);
        if (path is null) return self;

        // 위치 i의 값 = i번째 스텝을 실행하기 직전의 컨베이어 켜짐 상태.
        var conveyorOn = new bool[path.Count];
        bool on = false;
        for (int index = 0; index < path.Count; index++)
        {
            conveyorOn[index] = on;
            if (path[index].Action == SequenceStepAction.SetSignal && runChannels.Contains(path[index].TargetId) && ParseBool(path[index].Parameter) is { } value) on = value;
        }

        for (int index = path.Count - 2; index >= 0; index--)
        {
            var step = path[index];
            if (step.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.FeedWorkpiece) return self;
            if (step.Action == SequenceStepAction.MoveAxis && axes.Contains(step.TargetId)) return new RunCause(RunCauseKind.AxisMove, sequenceId, step.Id, step.TargetId);
            if (step.Action == SequenceStepAction.Delay && conveyorOn[index]) return new RunCause(RunCauseKind.Timer, sequenceId, step.Id);
            if (step.Action == SequenceStepAction.WaitSignal && conveyorOn[index] && sensorParts.TryGetValue(step.TargetId, out var sensorId))
                return new RunCause(RunCauseKind.Sensor, sequenceId, step.Id, ComponentId: sensorId);
        }

        return self;
    }

    public static AxisValueBasis? ResolveAxisBasis(MachineProjectDocument project, string axisId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var axis = project.Axes.FirstOrDefault(item => item.Id == axisId);
        if (axis is null) return null;
        var stage = project.Layouts.SelectMany(layout => layout.Components)
            .Where(part => part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage && part.BehaviorBindingId == axisId)
            .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault();
        return new AxisValueBasis(axis.Id, stage?.Transform.X ?? 0, axis.SoftLimitMin, axis.SoftLimitMax, axis.HomePosition)
        {
            Direction = stage?.Kind == LayoutComponentKind.LinearStage ? LayoutMountResolver.StageDirection(stage.Transform.RotationDegrees) : (1, 0)
        };
    }

    // 시퀀스 첫 스텝에서 stepId까지 최단 경로. 스텝이 없거나 닿지 않으면 null.
    internal static IReadOnlyList<SequenceStepDefinition>? PathTo(SequenceDefinition sequence, string stepId)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var steps = new Dictionary<string, SequenceStepDefinition>(StringComparer.Ordinal);
        foreach (var item in sequence.Steps.Where(item => item is not null)) steps.TryAdd(item.Id, item);
        var first = sequence.Steps.FirstOrDefault(item => item is not null);
        return first is null ? null : ShortestPath(steps, first, stepId);
    }

    // 너비 우선: 후속(NextStepId, FailureStepId, ErrorStepId) 순으로 펼쳐 가장 짧은 경로를 얻는다. 닿지 않으면 null.
    private static List<SequenceStepDefinition>? ShortestPath(Dictionary<string, SequenceStepDefinition> steps, SequenceStepDefinition first, string targetId)
    {
        var parents = new Dictionary<string, string?>(StringComparer.Ordinal) { [first.Id] = null };
        var queue = new Queue<SequenceStepDefinition>([first]);
        while (queue.Count > 0)
        {
            var step = queue.Dequeue();
            if (step.Id == targetId)
            {
                var path = new List<SequenceStepDefinition>();
                for (string? id = targetId; id is not null; id = parents[id]) path.Add(steps[id]);
                path.Reverse();
                return path;
            }

            foreach (var next in new[] { step.NextStepId, step.FailureStepId, step.ErrorStepId })
            {
                if (string.IsNullOrEmpty(next) || !steps.TryGetValue(next, out var nextStep) || !parents.TryAdd(next, step.Id)) continue;
                queue.Enqueue(nextStep);
            }
        }

        return null;
    }

    private static bool? ParseBool(string text) => text.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
}
