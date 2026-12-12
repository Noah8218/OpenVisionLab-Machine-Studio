using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;

/// <summary>Explicit finite material positions use their own physical transfer plan; recipes without them keep the existing generator.</summary>
internal static class MaterialFlowSequenceBuilder
{
    internal static UnitSequenceGenerationResult? TryGenerate(MachineProjectDocument project, string unitId, Func<string, string, string>? stepName)
    {
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? (project.Layouts.Count == 1 ? project.Layouts[0] : null);
        if (layout is null) return null;
        var parts = layout.Components.Where(part => part.UnitId == unitId).ToArray();
        var source = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition && part.MaterialSlots is { Kind: not MaterialSlotKind.Buffer });
        var outgoing = parts.FirstOrDefault(part => part.MaterialSlots?.Kind == MaterialSlotKind.Buffer);
        var incoming = layout.Components.FirstOrDefault(part => part.MaterialSlots is { Kind: MaterialSlotKind.Buffer } slots && slots.ReceivingUnitId == unitId);
        if (source is null && outgoing is null && incoming is null) return null;
        var unit = project.Stations.SelectMany(station => station.Units).Single(unit => unit.Id == unitId);
        var robotPart = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot);
        var robot = project.Devices.FirstOrDefault(device => device.Id == robotPart?.BehaviorBindingId)?.Robot;
        var cameras = parts.Where(part => part.Kind == LayoutComponentKind.Camera).ToArray();
        var okExit = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute is "OK" or "COMMON" or "auto");
        var ngExit = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG");
        var steps = new List<SequenceStepDefinition>();
        var ok = new List<SequenceStepDefinition>();
        var ng = new List<SequenceStepDefinition>();
        string? problem = source?.MaterialSlots?.Validate() ?? outgoing?.MaterialSlots?.Validate() ?? incoming?.MaterialSlots?.Validate();
        bool shuttle = source?.MaterialSlots?.Kind == MaterialSlotKind.Shuttle;
        LayoutComponentDefinition? stage = shuttle ? parts.FirstOrDefault(part => part.Id == source!.MaterialConveyorId && part.Kind == LayoutComponentKind.LinearStage) : null;
        if (incoming is null && source is null) problem = "투입 위치에 유한 공급 자리를 설정하세요";
        if (!shuttle && robot is null) problem = "제품을 옮길 로봇을 배치하세요";
        if (shuttle && stage is null) problem = "셔틀 투입 위치의 운반 축을 선택하세요";
        if (outgoing is null && okExit is null) problem = "OK 배출 위치를 설정하세요";
        if (outgoing is null && cameras.Length > 0 && ngExit is null) problem = "NG 배출 위치를 설정하세요";
        if (incoming is not null && (incoming.MaterialSlots?.ReceivingRobotId != robotPart?.BehaviorBindingId
            || robot?.Points.Any(point => point.MaterialPositionId == incoming.Id) != true)) problem = "버퍼의 받는 로봇과 그 로봇의 버퍼 위치를 연결하세요";
        if (cameras.Any(part => project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Camera?.CaptureSpotCount is > 1))
            problem = "재료 자리 공정의 카메라는 한 위치 촬영으로 설정하세요";
        if (problem is not null) return Invalid(problem);

        SequenceStepDefinition Step(string suffix, string role, string subject, SequenceStepAction action, string target, string parameter = "", int timeout = 30000,
            string? materialPositionId = null, string? destinationUnitId = null, string? next = null, string? failure = null) => new()
        {
            Id = "auto.material." + suffix, Name = stepName?.Invoke(role, subject) ?? subject + " " + role,
            Action = action, TargetId = target, Parameter = parameter,
            TimeoutMs = action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.TriggerCamera
                or SequenceStepAction.BranchInspection or SequenceStepAction.Complete ? 0 : timeout,
            MaterialPositionId = materialPositionId,
            DestinationUnitId = destinationUnitId, NextStepId = next, FailureStepId = failure, WaitForAxisCompletion = action == SequenceStepAction.MoveAxis
        };
        void MoveRobot(List<SequenceStepDefinition> list, string prefix, RobotPointDefinition point)
        {
            list.Add(Step(prefix + ".on", "robot-move", point.Name, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "true"));
            list.Add(Step(prefix + ".wait", "robot-arrive", point.Name, SequenceStepAction.WaitSignal, robot!.InPositionChannelId, "true", 120000));
            list.Add(Step(prefix + ".off", "robot-move-off", point.Name, SequenceStepAction.SetSignal, point.MoveCommandChannelId, "false"));
        }
        bool MoveToMaterial(List<SequenceStepDefinition> list, string prefix, LayoutComponentDefinition position)
        {
            var point = robot?.Points.FirstOrDefault(point => point.MaterialPositionId == position.Id);
            if (point is null) { problem = "로봇 티칭 위치에서 " + position.Name + " 재료 자리를 선택하세요"; return false; }
            MoveRobot(list, prefix, point);
            return true;
        }
        void Grip(List<SequenceStepDefinition> list, string prefix, bool value)
        {
            list.Add(Step(prefix + ".command", value ? "robot-grip" : "robot-release", robotPart!.Name, SequenceStepAction.SetSignal, robot!.GripCommandChannelId, value ? "true" : "false"));
            list.Add(Step(prefix + ".wait", value ? "robot-gripped" : "vacuum-released", robotPart.Name, SequenceStepAction.WaitSignal, robot.GrippedChannelId, value ? "true" : "false", 120000));
        }
        void Cylinder(List<SequenceStepDefinition> list, string prefix, DeviceDefinition device, bool extend)
        {
            var cylinder = device.Cylinder!;
            list.Add(Step(prefix + ".command", extend ? "extend" : "retract", device.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, extend ? "true" : "false"));
            list.Add(Step(prefix + ".wait", extend ? "extended" : "retracted", device.Name, SequenceStepAction.WaitSignal,
                extend ? cylinder.ExtendedSensorChannelId : cylinder.RetractedSensorChannelId, "true"));
        }
        void MoveShuttle(List<SequenceStepDefinition> list, string prefix, double x)
        {
            var axis = project.Axes.Single(axis => axis.Id == stage!.BehaviorBindingId);
            list.Add(Step(prefix, "axis-move", stage!.Name, SequenceStepAction.MoveAxis, axis.Id,
                (x - stage.Transform.X + axis.HomePosition).ToString("R", CultureInfo.InvariantCulture)));
        }
        if (source?.MaterialSlots?.Kind == MaterialSlotKind.Magazine)
        {
            var slots = source.MaterialSlots;
            var pusher = project.Devices.FirstOrDefault(device => device.Cylinder is { } cylinder
                && cylinder.ExtendedSensorChannelId == slots.TransferInputId && cylinder.RetractedSensorChannelId == slots.RetractedInputId);
            if (pusher is null) return Invalid("매거진 이송·후진 확인 신호를 같은 푸셔에 연결하세요");
            steps.Add(Step("magazine.index", "axis-move", source.Name, SequenceStepAction.MoveAxis, slots.AxisId!, "0", materialPositionId: source.Id));
            Cylinder(steps, "magazine.push", pusher, true);
            steps.Add(Step("feed", "feed", source.Name, SequenceStepAction.FeedUnitWorkpiece, source.Id));
            Cylinder(steps, "magazine.retract", pusher, false);
        }
        else if (incoming is not null)
            steps.Add(Step("receive", "receive", incoming.Name, SequenceStepAction.ReceiveUnitWorkpiece, unitId, materialPositionId: incoming.Id));
        else steps.Add(Step("feed", "feed", source!.Name, SequenceStepAction.FeedUnitWorkpiece, source.Id));

        if (!shuttle && incoming is null)
        {
            if (!MoveToMaterial(steps, "pick", source!)) return Invalid(problem!);
            Grip(steps, "grip", true);
        }
        if (outgoing is not null)
        {
            if (!MoveToMaterial(steps, "buffer", outgoing)) return Invalid(problem!);
            Grip(steps, "release", false);
            steps.Add(Step("transfer", "transfer", outgoing.Name, SequenceStepAction.TransferUnitWorkpiece, unitId,
                materialPositionId: outgoing.Id, destinationUnitId: outgoing.MaterialSlots!.ReceivingUnitId));
        }
        else
        {
            foreach (var cameraPart in cameras)
            {
                var camera = project.Devices.Single(device => device.Id == cameraPart.BehaviorBindingId).Camera!;
                int scanSign = 0;
                if (shuttle)
                {
                    double startX = cameraPart.Transform.X;
                    if (camera.ScanLength is > 0)
                    {
                        var axis = project.Axes.Single(axis => axis.Id == stage!.BehaviorBindingId);
                        double end = cameraPart.Transform.X - stage!.Transform.X + axis.HomePosition;
                        if (end - camera.ScanLength >= axis.SoftLimitMin && end <= axis.SoftLimitMax) scanSign = 1;
                        else if (end + camera.ScanLength <= axis.SoftLimitMax && end >= axis.SoftLimitMin) scanSign = -1;
                        else return Invalid("스캔을 마칠 촬영 위치와 전체 스캔 이동 범위를 확인하세요");
                        startX -= scanSign * camera.ScanLength.Value;
                    }
                    MoveShuttle(steps, cameraPart.Id + ".move", startX);
                }
                else
                {
                    var inspectionPoint = robot!.Points.Where(point => point.MaterialPositionId is null)
                        .OrderBy(point => Math.Pow(point.X - cameraPart.Transform.X, 2) + Math.Pow(point.Y - cameraPart.Transform.Y, 2)).FirstOrDefault();
                    if (inspectionPoint is null) return Invalid("촬영 위치를 로봇에 티칭하세요");
                    MoveRobot(steps, cameraPart.Id + ".move", inspectionPoint);
                }
                if (camera.LightChannelId is { } light) steps.Add(Step(cameraPart.Id + ".light", "light-on", cameraPart.Name, SequenceStepAction.SetSignal, light, "true"));
                var capture = Step(cameraPart.Id + ".capture", "capture", cameraPart.Name, SequenceStepAction.TriggerCamera, cameraPart.BehaviorBindingId!, camera.NumericalInput?.RecipeName ?? "inspection");
                capture.ScanSign = scanSign;
                steps.Add(capture);
                steps.Add(Step(cameraPart.Id + ".result", "result", cameraPart.Name, SequenceStepAction.WaitVisionResult, cameraPart.BehaviorBindingId!));
                if (camera.LightChannelId is { } offLight) steps.Add(Step(cameraPart.Id + ".light-off", "light-off", cameraPart.Name, SequenceStepAction.SetSignal, offLight, "false"));
            }
            var complete = Step("complete", "complete", unit.Name, SequenceStepAction.Complete, "", timeout: 0);
            if (!BuildExit(ok, okExit!, "ok", false)) return Invalid(problem!);
            if (cameras.Length > 0)
            {
                if (!BuildExit(ng, ngExit!, "ng", true)) return Invalid(problem!);
                steps.Add(Step("branch", "branch", unit.Name, SequenceStepAction.BranchInspection, unitId, next: ok[0].Id, failure: ng[0].Id));
            }
            else steps[^1].NextStepId = ok[0].Id;
            Link(ok, complete.Id); Link(ng, complete.Id);
            steps.AddRange(ok); steps.AddRange(ng); steps.Add(complete);
        }
        if (outgoing is not null) steps.Add(Step("complete", "complete", unit.Name, SequenceStepAction.Complete, "", timeout: 0));
        for (int index = 0; index < steps.Count - 1; index++)
        {
            steps[index].NextStepId ??= steps[index + 1].Id;
            if (steps[index].Action == SequenceStepAction.WaitVisionResult) steps[index].FailureStepId = steps[index].NextStepId;
        }
        return new(steps, [], [], [], []);

        bool BuildExit(List<SequenceStepDefinition> list, LayoutComponentDefinition exit, string prefix, bool failed)
        {
            DeviceDefinition? pusher = null;
            if (shuttle)
            {
                if (failed)
                {
                    pusher = project.Devices.FirstOrDefault(device => device.Cylinder is not null && device.Properties?.GetValueOrDefault("materialPushExitId") == exit.Id);
                    var pusherPart = parts.FirstOrDefault(part => part.BehaviorBindingId == pusher?.Id);
                    if (pusher is null || pusherPart is null) { problem = "NG 출구에 실제 푸셔를 연결하세요"; return false; }
                    MoveShuttle(list, prefix + ".position", pusherPart.Transform.X);
                    Cylinder(list, prefix + ".push", pusher, true);
                }
                else MoveShuttle(list, prefix + ".position", exit.Transform.X);
            }
            else
            {
                if (!MoveToMaterial(list, prefix + ".position", exit)) return false;
                Grip(list, prefix + ".release", false);
            }
            list.Add(Step(prefix + ".eject", failed ? "eject-ng" : "eject-ok", exit.Name, SequenceStepAction.EjectUnitWorkpiece, exit.Id, cameras.Length == 0 ? "auto" : failed ? "NG" : "OK", 120000));
            if (pusher is not null) Cylinder(list, prefix + ".retract", pusher, false);
            if (shuttle) MoveShuttle(list, prefix + ".home", stage!.Transform.X + source!.MaterialSlots!.FirstHeight);
            return true;
        }
        static void Link(List<SequenceStepDefinition> list, string final)
        {
            for (int index = 0; index < list.Count; index++) list[index].NextStepId = index + 1 < list.Count ? list[index + 1].Id : final;
        }
        UnitSequenceGenerationResult Invalid(string message) => new([], [], [], [], [], [new("MaterialSlots.InvalidProfile", [unit.Name, message])]);
    }
}
