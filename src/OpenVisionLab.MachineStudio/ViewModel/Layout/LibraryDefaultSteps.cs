using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 장치 라이브러리 [기본 스텝 자동 연결](spec5 "기본 스텝 자리")의 켜짐 상태와, 생성기가 다루지 않는 디지털 I/O 부품의 기본 스텝 자리(R5ZK1 · R5ZT4)를 정한다.
/// 상태: AutoConnect는 화면 세션 동안만 값이 있고 저장하지 않는다(기본 켜짐). 프로젝트 문서는 TryInsertIo가 직접 고친다.
/// 연관 클래스: LayoutAuthoringMutationWorkflow(라이브러리 추가), LayoutAuthoringHistoryViewModel(복제 뒤 붙이기)이 같은 함수를 쓴다.
/// </summary>
internal static class LibraryDefaultSteps
{
    public static bool AutoConnect { get; set; } = true;

    /// <summary>
    /// 타워램프를 뺀 디지털 I/O 부품의 기본 스텝을 R5ZT4 · R5ZK1 자리에 넣는다. 규칙에 걸리지 않으면 false(호출자가 기본 앵커 자리를 쓴다).
    /// R5ZT4: 카메라 조명 · 트리거와 이어지지 않은 출력이 있고 판정 분기가 있으면 NG 갈래 맨 앞에 ON, OK 갈래 맨 앞에 OFF.
    /// R5ZK1: 분기가 없고 컨베이어 없는 유닛이면 첫 촬영 바로 앞(출력 ON), 입력 대기는 그 앞의 조명 ON보다도 앞.
    /// </summary>
    internal static bool TryInsertIo(MachineProjectDocument project, SequenceDefinition sequence, LayoutComponentDefinition part)
    {
        if (part.Kind != LayoutComponentKind.DigitalIo || part.Preset == "tower") return false;
        var device = project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
        if (device is null) return false;
        var outputs = device.ChannelIds.Where(id => project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalOutput)).ToList();
        var inputs = device.ChannelIds.Where(id => project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalInput)).ToList();
        var cameraLinked = project.Devices.Select(item => item.Camera).OfType<VirtualCameraDefinition>()
            .SelectMany(camera => new[] { camera.LightChannelId, camera.TriggerInputChannelId }).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
        if (outputs.Count > 0 && outputs.Any(cameraLinked.Contains)) return false;
        if (outputs.Count == 0 && inputs.Count == 0) return false;
        var steps = sequence.Steps;
        var branch = steps.LastOrDefault(step => step.Action == SequenceStepAction.BranchInspection);

        if (branch is not null && outputs.Count > 0)
        {
            var ngFirst = steps.FirstOrDefault(step => step.Id == branch.FailureStepId);
            var okFirst = steps.FirstOrDefault(step => step.Id == branch.NextStepId);
            if (ngFirst is null || okFirst is null) return false;
            var on = Make(steps, "light-on", part.Name, SequenceStepAction.SetSignal, outputs[0], "true");
            on.NextStepId = ngFirst.Id;
            branch.FailureStepId = on.Id;
            steps.Insert(steps.IndexOf(ngFirst), on);
            var off = Make(steps, "light-off", part.Name, SequenceStepAction.SetSignal, outputs[0], "false");
            off.NextStepId = okFirst.Id;
            branch.NextStepId = off.Id;
            steps.Insert(steps.IndexOf(okFirst), off);
            return true;
        }

        if (branch is not null) return false;
        var layoutParts = project.Layouts.SelectMany(layout => layout.Components).Where(item => item.UnitId == sequence.UnitId);
        if (layoutParts.Any(item => item.Kind == LayoutComponentKind.Conveyor)) return false;
        var capture = steps.FirstOrDefault(step => step.Action == SequenceStepAction.TriggerCamera);
        if (capture is null) return false;
        var lightIds = project.Devices.Select(item => item.Camera?.LightChannelId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
        SequenceStepDefinition? Pred(SequenceStepDefinition target) => steps.FirstOrDefault(step => step.NextStepId == target.Id);
        var anchor = capture;
        if (outputs.Count == 0)
            while (Pred(anchor) is { Action: SequenceStepAction.SetSignal, Parameter: "true" } before && lightIds.Contains(before.TargetId)) anchor = before;
        if (Pred(anchor) is { Action: SequenceStepAction.BranchInspection }) return false;

        var added = outputs.Count > 0
            ? Make(steps, "light-on", part.Name, SequenceStepAction.SetSignal, outputs[0], "true")
            : Make(steps, "detect", part.Name, SequenceStepAction.WaitSignal, inputs[0], "true", 10000);
        foreach (var step in steps.Where(step => step.NextStepId == anchor.Id)) step.NextStepId = added.Id;
        foreach (var step in steps.Where(step => step.FailureStepId == anchor.Id)) step.FailureStepId = added.Id;
        added.NextStepId = anchor.Id;
        steps.Insert(steps.IndexOf(anchor), added);
        return true;
    }

    // spec5:698 C3: 생성기가 다루는 종류.
    internal static bool IsGeneratorKind(LayoutComponentKind kind) => kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.Conveyor or LayoutComponentKind.DigitalSensor
        or LayoutComponentKind.LinearStage or LayoutComponentKind.Camera or LayoutComponentKind.PneumaticCylinder or LayoutComponentKind.ExitPosition or LayoutComponentKind.RotaryStage;

    /// <summary>유닛 스텝이 비었거나 마지막 자동 생성 결과(baseline)와 같으면 true. 그러면 끼워 넣지 않고 자동 생성이 다시 만든다.</summary>
    internal static bool Untouched(MachineProjectDocument project, string unitId)
    {
        var steps = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId)?.Steps;
        if (steps is not { Count: > 0 } || steps is [{ Action: SequenceStepAction.Complete }]) return true;
        return RecentGeneratedGraphs.Matches(project, unitId, steps);
    }

    /// <summary>BLK-4: 뒤에 무엇을 넣어도 자동 생성에 쓰이지 않는 것이 확정인 장치. 카메라 · 축 · 투입 위치 · 컨베이어는 유닛의 첫 번째가 아닌 것, 실린더는 NG 배출 푸셔가 아닌 것.
    /// 센서 · 배출 위치 · 배출을 기다리는 푸셔는 뒤에 넣는 장치로 쓰일 수 있어 해당하지 않는다.</summary>
    internal static bool IsConfirmedUnused(MachineProjectDocument project, LayoutComponentDefinition part)
    {
        if (part.Kind == LayoutComponentKind.PneumaticCylinder) return part.Preset != "pusher";
        if (part.Kind is not (LayoutComponentKind.Camera or LayoutComponentKind.LinearStage or LayoutComponentKind.FeedPosition or LayoutComponentKind.Conveyor)) return false;
        var first = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.UnitId == part.UnitId && item.Kind == part.Kind);
        return first is not null && first.Id != part.Id;
    }

    /// <summary>
    /// spec5:700 종류별 기본 스텝(다단계)을 NextStepId로 이은 새 스텝 목록으로 만든다. 만들 수 없으면(채널 · 장치 없음, 타워램프) 빈 목록.
    /// 라이브러리 끼워 넣기와 복제 뒤 붙이기(AppendDefaultSteps)가 같이 쓴다. 마지막 스텝의 NextStepId는 호출자가 잇는다.
    /// </summary>
    internal static List<SequenceStepDefinition> BuildKindSteps(MachineProjectDocument project, SequenceDefinition sequence, LayoutComponentDefinition part)
    {
        var result = new List<SequenceStepDefinition>();
        var broken = false;
        var device = project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
        void Add(string role, string target, SequenceStepAction action, string? targetId, string parameter = "", int timeoutMs = 0)
        {
            if (string.IsNullOrEmpty(targetId)) { broken = true; return; }
            var number = sequence.Steps.Count + result.Count + 1;
            while (sequence.Steps.Any(step => step.Id == $"step-{number}") || result.Any(step => step.Id == $"step-{number}")) number++;
            result.Add(new SequenceStepDefinition
            {
                Id = $"step-{number}",
                Name = UnitSequenceGenerationWorkflow.StepName(role, target),
                Action = action,
                TargetId = targetId,
                Parameter = parameter,
                TimeoutMs = timeoutMs
            });
        }

        switch (part.Kind)
        {
            case LayoutComponentKind.DigitalSensor:
                Add("detect", part.Name, SequenceStepAction.WaitSignal, device?.Sensor?.OutputChannelId, "true", 10000);
                break;
            case LayoutComponentKind.Camera when device?.Camera is not null:
                Add("capture", part.Name, SequenceStepAction.TriggerCamera, device.Id, device.Camera.NumericalInput?.RecipeName ?? "default");
                Add("result", part.Name, SequenceStepAction.WaitVisionResult, device.Id, timeoutMs: 15000);
                break;
            case LayoutComponentKind.PneumaticCylinder when device?.Cylinder is { } cylinder:
                // 진공 흡착은 같은 신호로 진공 ON · 흡착 확인 · 진공 OFF · 해제 확인 이름을 쓴다(SequenceDraftActions.CylinderRole).
                Add(SequenceDraftActions.CylinderRole(part, "extend"), part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "true");
                Add(SequenceDraftActions.CylinderRole(part, "extended"), part.Name, SequenceStepAction.WaitSignal, cylinder.ExtendedSensorChannelId, "true", 5000);
                Add(SequenceDraftActions.CylinderRole(part, "retract"), part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "false");
                Add(SequenceDraftActions.CylinderRole(part, "retracted"), part.Name, SequenceStepAction.WaitSignal, cylinder.RetractedSensorChannelId, "true", 5000);
                break;
            case LayoutComponentKind.LinearStage when project.Axes.FirstOrDefault(item => item.Id == part.BehaviorBindingId) is { } axis:
                Add("inspect-move", part.Name, SequenceStepAction.MoveAxis, axis.Id, Math.Min(120, axis.SoftLimitMax ?? 120).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                Add("inspect-wait", part.Name, SequenceStepAction.WaitAxisDone, axis.Id, timeoutMs: 5000);
                break;
            case LayoutComponentKind.Conveyor:
                Add("conveyor-run", part.Name, SequenceStepAction.SetSignal, device?.Conveyor?.RunCommandChannelId, "true");
                break;
            case LayoutComponentKind.FeedPosition:
                Add("feed", part.Name, SequenceStepAction.FeedUnitWorkpiece, sequence.UnitId, timeoutMs: 10000);
                break;
            case LayoutComponentKind.ExitPosition:
                Add("eject", part.Name, SequenceStepAction.EjectUnitWorkpiece, part.Id, string.IsNullOrEmpty(part.MaterialRoute) || part.MaterialRoute == "COMMON" ? "auto" : part.MaterialRoute);
                break;
            case LayoutComponentKind.DigitalIo when part.Preset != "tower" && device is not null:
                var outputs = device.ChannelIds.Where(id => project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalOutput)).ToList();
                var inputs = device.ChannelIds.Where(id => project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalInput)).ToList();
                if (outputs.Count > 0) Add("light-on", part.Name, SequenceStepAction.SetSignal, outputs[0], "true");
                else if (inputs.Count > 0) Add("detect", part.Name, SequenceStepAction.WaitSignal, inputs[0], "true", 10000);
                break;
            case LayoutComponentKind.RotaryStage when project.Devices.Select(item => item.IndexTable).FirstOrDefault(table => table?.RotaryStageComponentId == part.Id) is { } table:
                Add("table-index", part.Name, SequenceStepAction.SetSignal, table.IndexCommandChannelId, "true");
                Add("table-in-position", part.Name, SequenceStepAction.WaitSignal, table.InPositionChannelId, "true", 10000);
                Add("table-index-off", part.Name, SequenceStepAction.SetSignal, table.IndexCommandChannelId, "false");
                break;
            case LayoutComponentKind.Robot when device?.Robot is { Points.Count: >= 2 } robot:
                for (var i = 0; i < 2; i++)
                {
                    var point = robot.Points[i];
                    var name = $"{part.Name} {point.Name}";
                    Add("robot-move", name, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "true");
                    Add("robot-arrive", name, SequenceStepAction.WaitSignal, robot.InPositionChannelId, "true", 10000);
                    Add("robot-move-off", name, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "false");
                    if (i == 0)
                    {
                        Add(robot.IsVacuum ? "robot-vacuum-on" : "robot-grip", part.Name, SequenceStepAction.SetSignal, robot.GripCommandChannelId, "true");
                        Add(robot.IsVacuum ? "robot-vacuum-confirm" : "robot-gripped", part.Name, SequenceStepAction.WaitSignal, robot.GrippedChannelId, "true", 5000);
                    }
                }
                Add(robot.IsVacuum ? "robot-vacuum-off" : "robot-release", part.Name, SequenceStepAction.SetSignal, robot.GripCommandChannelId, "false");
                break;
        }

        if (broken) return [];
        for (var i = 0; i + 1 < result.Count; i++) result[i].NextStepId = result[i + 1].Id;
        return result;
    }

    private static SequenceStepDefinition Make(IReadOnlyList<SequenceStepDefinition> steps, string role, string targetName, SequenceStepAction action, string target, string parameter, int timeoutMs = 0)
    {
        var number = steps.Count + 1;
        while (steps.Any(step => step.Id == $"step-{number}")) number++;
        return new SequenceStepDefinition
        {
            Id = $"step-{number}",
            Name = UnitSequenceGenerationWorkflow.StepName(role, targetName),
            Action = action,
            TargetId = target,
            Parameter = parameter,
            TimeoutMs = timeoutMs
        };
    }
}
