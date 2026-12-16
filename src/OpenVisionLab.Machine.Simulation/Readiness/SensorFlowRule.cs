using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>점검과 시간 초과 안내가 공유하는 단일 직선 이송의 예상 감지 구간. 실측값이나 대기 시작 시각을 추정하지 않는다.</summary>
internal sealed record SensorFlowRule(IReadOnlyList<SensorFlowRule.Wait> Waits, bool HasEjection, bool HasExit)
{
    internal enum Problem { Order, Outside, Stopped }

    internal sealed record Wait(SequenceStepDefinition Step, LayoutComponentDefinition Part, LayoutComponentDefinition? Previous,
        Problem? Issue, double? FromFeedSeconds);

    internal static SensorFlowRule? Analyze(MachineProjectDocument project, SequenceDefinition sequence)
    {
        if (!project.MaterialFlow.Enabled || sequence.UnitId is not { Length: > 0 } unitId
            || project.Sequences.Count(other => other?.UnitId == unitId) != 1
            || project.Stations.SelectMany(station => station.Units).Where(unit => unit.Id == unitId).ToArray() is not [var owner]
            || owner.FixedJigEnabled == true || !string.IsNullOrEmpty(owner.ReceiveFromUnitId)
            || UnitBlueprintCloner.ActiveLayout(project) is not { } layout) return null;
        var parts = layout.Components.Where(part => part.UnitId == unitId).ToArray();
        if (parts.Any(part => part.Kind is LayoutComponentKind.Robot or LayoutComponentKind.RotaryStage or LayoutComponentKind.Workpiece)
            || parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).ToArray() is not [var belt]
            || parts.Where(part => part.Kind == LayoutComponentKind.FeedPosition).ToArray() is not [var feed]
            || feed.MaterialConveyorId != belt.Id || feed.MaterialSlots is not null || belt.Transform.RotationDegrees != 0
            || Math.Abs(feed.Transform.X - belt.Transform.X) > belt.Size.Width / 2
            || Math.Abs(feed.Transform.Y - belt.Transform.Y) > belt.Size.Height / 2
            || project.Devices.Where(device => device.Id == belt.BehaviorBindingId).ToArray() is not [{ Conveyor: { } drive } motor]
            || !(drive.SpeedUnitsPerSecond > 0 && double.IsFinite(drive.SpeedUnitsPerSecond))
            || string.IsNullOrWhiteSpace(drive.RunCommandChannelId)
            || project.Channels.Where(channel => channel.Id == drive.RunCommandChannelId).ToArray() is not [{ Kind: ChannelKind.DigitalOutput, InitialValue: 0 }]
            || !string.IsNullOrEmpty(drive.ReverseCommandChannelId)
                && project.Channels.Where(channel => channel.Id == drive.ReverseCommandChannelId).ToArray() is not [{ Kind: ChannelKind.DigitalOutput, InitialValue: 0 }])
            return null;

        double length = UnitCarrierAnchorRuntimeConfiguration.PieceLength, width = UnitCarrierAnchorRuntimeConfiguration.PieceWidth;
        if (motor.Properties is { } properties && (properties.ContainsKey("materialProductLengthMm") || properties.ContainsKey("materialProductWidthMm"))
            && (!MachineProjectRuntimeLayoutCompiler.TryReadSize(motor, "materialProductLengthMm", out length)
                || !MachineProjectRuntimeLayoutCompiler.TryReadSize(motor, "materialProductWidthMm", out width))) return null;

        var path = SinglePath(sequence);
        if (path is null || path.Count(step => FeedStepRule.IsFeedStep(step)) != 1
            || project.Sequences.Any(other => other is not null && other != sequence && other.Steps.Any(step =>
                step is { Action: SequenceStepAction.SetSignal or SequenceStepAction.SetChannel }
                && (step.TargetId == drive.RunCommandChannelId || step.TargetId == drive.ReverseCommandChannelId)))) return null;

        var waits = new List<Wait>();
        bool running = false, fed = false, ejected = false;
        LayoutComponentDefinition? previous = null;
        double previousStart = double.NegativeInfinity;
        foreach (var step in path)
        {
            if (step.Action == SequenceStepAction.FeedUnitWorkpiece && (step.TargetId == unitId || step.TargetId == feed.Id)) fed = true;
            else if (step.Action == SequenceStepAction.EjectUnitWorkpiece && fed) ejected = true;
            else if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel)
            {
                if (step.TargetId != drive.RunCommandChannelId && step.TargetId != drive.ReverseCommandChannelId) continue;
                bool? on = step.Parameter?.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
                if (on is null) return null;
                if (step.TargetId == drive.RunCommandChannelId) running = on.Value;
                else if (on.Value) return null;
            }
            else if (step.Action == SequenceStepAction.WaitSignal && fed && !ejected)
            {
                if (step.Parameter?.Trim().ToLowerInvariant() is not ("true" or "1") || step.ExtensionData is { Count: > 0 }) continue;
                if (project.Devices.Where(device => device.Sensor?.OutputChannelId == step.TargetId).ToArray()
                        is not [{ Sensor: { DetectAllProducts: true } detector } device]
                    || !string.IsNullOrEmpty(detector.TargetComponentId)
                    || parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor && part.BehaviorBindingId == device.Id).ToArray() is not [var sensor]
                    || sensor.Transform.RotationDegrees != 0 || sensor.MountedOnComponentId is not null
                    || project.Channels.Count(channel => channel.Id == step.TargetId && channel.Kind == ChannelKind.DigitalInput) != 1) continue;

                // 제품과 센서 외곽이 처음/마지막으로 만나는 제품 중심 X. 이송 정지 시간은 포함하지 않는다.
                double reach = (length + sensor.Size.Width) / 2;
                double start = sensor.Transform.X - reach, end = sensor.Transform.X + reach;
                double centerY = detector.DetectionCenterY ?? sensor.Transform.Y;
                double offTravel = drive.SpeedUnitsPerSecond * Math.Max(0, detector.OffDelayMilliseconds) / 1000;
                if (!double.IsFinite(start + end + centerY + offTravel) || !(sensor.Size.Height > 0 && sensor.Size.Width > 0)) continue;
                Problem? issue = end < feed.Transform.X || start > belt.Transform.X + belt.Size.Width / 2
                    || Math.Abs(centerY - feed.Transform.Y) > (width + sensor.Size.Height) / 2 ? Problem.Outside
                    : end + offTravel < previousStart ? Problem.Order
                    : !running && previous is null && start > feed.Transform.X ? Problem.Stopped : null;
                double? arrival = issue is Problem.Outside or Problem.Stopped ? null
                    : Math.Max(0, start - feed.Transform.X) / drive.SpeedUnitsPerSecond + Math.Max(0, detector.OnDelayMilliseconds) / 1000d;
                waits.Add(new(step, sensor, previous, issue, arrival));
                if (issue is null && start > previousStart) (previous, previousStart) = (sensor, start);
            }
        }
        return fed ? new(waits, ejected, parts.Any(part => part.Kind == LayoutComponentKind.ExitPosition)) : null;
    }

    private static IReadOnlyList<SequenceStepDefinition>? SinglePath(SequenceDefinition sequence)
    {
        var steps = sequence.Steps;
        if (steps.Count == 0 || steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.Id)
            || !string.IsNullOrWhiteSpace(step.ErrorStepId) || !string.IsNullOrWhiteSpace(step.FailureStepId) && step.FailureStepId != step.NextStepId
            || step.Action is SequenceStepAction.CallSubsequence or SequenceStepAction.Loop or SequenceStepAction.ReceiveUnitWorkpiece
                or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece)
            || steps.Where(step => step.Action is SequenceStepAction.Complete or SequenceStepAction.None).ToArray() is not [var end]) return null;
        var path = RunCauseStepResolver.PathTo(sequence, end.Id);
        if (path?.Count == steps.Count) return path;
        // NextStepId가 없는 정상 스텝은 컴파일러가 바로 다음 배열 원소로 연결한다.
        if (steps[^1] != end || steps.Select(step => step.Id).Distinct().Count() != steps.Count) return null;
        for (int i = 0; i < steps.Count - 1; i++)
            if (!string.IsNullOrWhiteSpace(steps[i].NextStepId) && steps[i].NextStepId != steps[i + 1].Id) return null;
        return steps;
    }
}
