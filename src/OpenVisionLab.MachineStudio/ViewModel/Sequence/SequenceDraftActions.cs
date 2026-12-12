using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum SequenceDraftAction
{
    Feed, ConveyorOn, ConveyorOff, DetectOn, DetectOff, Capture, CaptureInspect,
    MoveWait, HomeWait, ExtendWait, RetractWait, Eject, OutputOn, OutputOff
}

/// <summary>Authored steps for role drafts and the recorder. The factories have no runtime side effects.</summary>
internal static class SequenceDraftActions
{
    internal static IReadOnlyList<LayoutComponentDefinition> Parts(MachineProjectDocument project, string unitId)
    {
        var active = project.Simulation.ActiveLayoutId;
        var layout = active is { Length: > 0 } ? project.Layouts.FirstOrDefault(item => item.Id == active)
            : project.Layouts.Count == 1 ? project.Layouts[0] : null;
        return layout?.Components.Where(part => part.UnitId == unitId).ToArray() ?? [];
    }

    internal static DeviceDefinition? Device(MachineProjectDocument project, LayoutComponentDefinition part) =>
        project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

    internal static SequenceDraftAction[] Options(LayoutComponentKind kind) => kind switch
    {
        LayoutComponentKind.FeedPosition => [SequenceDraftAction.Feed],
        LayoutComponentKind.Conveyor => [SequenceDraftAction.ConveyorOn, SequenceDraftAction.ConveyorOff],
        LayoutComponentKind.DigitalSensor => [SequenceDraftAction.DetectOn, SequenceDraftAction.DetectOff],
        LayoutComponentKind.LinearStage => [SequenceDraftAction.HomeWait, SequenceDraftAction.MoveWait],
        LayoutComponentKind.Camera => [SequenceDraftAction.Capture, SequenceDraftAction.CaptureInspect],
        LayoutComponentKind.PneumaticCylinder => [SequenceDraftAction.RetractWait, SequenceDraftAction.ExtendWait],
        LayoutComponentKind.ExitPosition => [SequenceDraftAction.Eject],
        LayoutComponentKind.DigitalIo => [SequenceDraftAction.OutputOff, SequenceDraftAction.OutputOn],
        _ => []
    };

    internal static string Caption(SequenceDraftAction action) => OpenVisionLanguageService.T("Seq.Draft.Action." + action);

    // 역할 실습 R1(웨이퍼, 2026-12-06): 진공 흡착(실린더 프리셋 "vacuum")이 "푸셔 · 전진 완료 대기"로 보였다.
    // 같은 전진 명령 · 끝 감지 채널을 쓰지만 화면 이름은 진공 ON · 흡착 확인 · 진공 OFF로 붙인다. 신호 구성은 바꾸지 않는다.
    internal static bool IsVacuum(LayoutComponentDefinition part) => part.Kind == LayoutComponentKind.PneumaticCylinder && part.Preset == "vacuum";

    /// <summary>실린더 스텝 이름 역할(extend · extended · retract · retracted)을 진공 흡착이면 진공 역할로 바꾼다. 그 밖은 그대로.</summary>
    internal static string CylinderRole(LayoutComponentDefinition part, string role) => !IsVacuum(part) ? role : role switch
    {
        "extend" => "robot-vacuum-on",
        "extended" => "vacuum-held",
        "retract" => "robot-vacuum-off",
        "retracted" => "vacuum-released",
        _ => role
    };

    internal static string CylinderCaption(LayoutComponentDefinition part, SequenceDraftAction action) =>
        IsVacuum(part) && action is SequenceDraftAction.ExtendWait or SequenceDraftAction.RetractWait
            ? OpenVisionLanguageService.T(action == SequenceDraftAction.ExtendWait ? "Seq.Draft.Action.VacuumOnWait" : "Seq.Draft.Action.VacuumOffWait")
            : Caption(action);

    internal static IReadOnlyList<SequenceStepDefinition> Build(MachineProjectDocument project, LayoutComponentDefinition part,
        SequenceDraftAction action, double? move = null, int waitMilliseconds = 5000)
    {
        var device = Device(project, part);
        SequenceStepDefinition Make(string role, SequenceStepAction code, string target, string parameter = "", int timeout = 0) => new()
        {
            Name = UnitSequenceGenerationWorkflow.StepName(role, part.Name),
            Action = code, TargetId = target, Parameter = parameter, TimeoutMs = timeout
        };
        if (!Options(part.Kind).Contains(action)) return [];
        if (action == SequenceDraftAction.Feed && part.UnitId is { Length: > 0 } unit)
            return [Make("feed", SequenceStepAction.FeedUnitWorkpiece, unit, timeout: 10000)];
        if (action == SequenceDraftAction.Eject)
            return [Make("eject", SequenceStepAction.EjectUnitWorkpiece, part.Id, part.MaterialRoute is "OK" or "NG" ? part.MaterialRoute : "auto")];
        if (action is SequenceDraftAction.ConveyorOn or SequenceDraftAction.ConveyorOff && device?.Conveyor?.RunCommandChannelId is { Length: > 0 } run)
            return [Make(action == SequenceDraftAction.ConveyorOn ? "conveyor-run" : "conveyor-stop", SequenceStepAction.SetSignal, run, action == SequenceDraftAction.ConveyorOn ? "true" : "false")];
        if (action is SequenceDraftAction.DetectOn or SequenceDraftAction.DetectOff && device?.Sensor?.OutputChannelId is { Length: > 0 } input)
            return [Make("detect", SequenceStepAction.WaitSignal, input, action == SequenceDraftAction.DetectOn ? "true" : "false", waitMilliseconds)];
        if (action is SequenceDraftAction.Capture or SequenceDraftAction.CaptureInspect && device?.Camera is { } camera)
        {
            var capture = Make("capture", SequenceStepAction.TriggerCamera, device.Id, camera.NumericalInput?.RecipeName ?? "default");
            if (action == SequenceDraftAction.Capture) return [capture];
            if (camera.Inspection?.Provider == CameraInspectionProvider.None) return [];
            return [capture, InspectionResult(device.Id, part.Name)];
        }
        if (action is SequenceDraftAction.HomeWait or SequenceDraftAction.MoveWait &&
            project.Axes.FirstOrDefault(axis => axis.Id == part.BehaviorBindingId) is { } axis)
        {
            var position = action == SequenceDraftAction.HomeWait ? axis.HomePosition : move;
            if (position is not { } goal || !double.IsFinite(goal) || goal < axis.SoftLimitMin || goal > axis.SoftLimitMax) return [];
            // 역할 검증 2회차: 원점 · 목표 이동 모두 "촬영 위치로 이동"이라 같은 축의 이동이 한 이름이었다. 원점은 원점 복귀, 목표는 티칭 위치 이름이나 목표 값을 넣는다.
            var target = goal.ToString("0.######", CultureInfo.InvariantCulture);
            var moveStep = Make(action == SequenceDraftAction.HomeWait ? "home-move" : "inspect-move", SequenceStepAction.MoveAxis, axis.Id, target);
            if (action == SequenceDraftAction.MoveWait) moveStep.Name = SequenceStepNameBuilder.MoveName(part.Name, axis, target, null);
            return [moveStep, Make(action == SequenceDraftAction.HomeWait ? "home-wait" : "axis-wait", SequenceStepAction.WaitAxisDone, axis.Id, timeout: waitMilliseconds)];
        }
        if (action is SequenceDraftAction.ExtendWait or SequenceDraftAction.RetractWait && device?.Cylinder is { } cylinder)
        {
            var extend = action == SequenceDraftAction.ExtendWait;
            var sensor = extend ? cylinder.ExtendedSensorChannelId : cylinder.RetractedSensorChannelId;
            if (string.IsNullOrEmpty(cylinder.ExtendCommandChannelId) || string.IsNullOrEmpty(sensor)) return [];
            return [Make(CylinderRole(part, extend ? "extend" : "retract"), SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, extend ? "true" : "false"),
                Make(CylinderRole(part, extend ? "extended" : "retracted"), SequenceStepAction.WaitSignal, sensor, "true", waitMilliseconds)];
        }
        if (action is SequenceDraftAction.OutputOn or SequenceDraftAction.OutputOff && device is not null)
        {
            var outputs = (device.ChannelIds ?? []).Where(id => project.Channels.Any(channel => channel.Id == id && channel.Kind == ChannelKind.DigitalOutput)).ToArray();
            if (outputs.Length == 1)
                return [Make(action == SequenceDraftAction.OutputOn ? "light-on" : "light-off",
                    SequenceStepAction.SetSignal, outputs[0], action == SequenceDraftAction.OutputOn ? "true" : "false")];
        }
        return [];
    }

    internal static SequenceStepDefinition InspectionResult(string cameraId, string cameraName) => new()
    {
        Name = UnitSequenceGenerationWorkflow.StepName("result", cameraName),
        Action = SequenceStepAction.WaitVisionResult,
        TargetId = cameraId,
        TimeoutMs = 15000
    };
}
