using System.Globalization;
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
    internal enum Problem { Order, Outside, Stopped, TooBrief }

    // Match the runtime: an explicitly positioned detection zone is axis-aligned.
    internal static LayoutAabb DetectionZone(LayoutComponentDefinition sensor, double? centerY) =>
        DeterministicMachineLayout.CreateBounds(sensor.Transform.X, centerY ?? sensor.Transform.Y,
            sensor.Size.Width, sensor.Size.Height, centerY.HasValue ? 0 : sensor.Transform.RotationDegrees);

    internal sealed record Wait(SequenceStepDefinition Step, LayoutComponentDefinition Part, LayoutComponentDefinition? Previous,
        Problem? Issue, double? FromFeedSeconds);

    internal sealed record Stop(double X, SequenceStepDefinition? Delay, double Seconds, double Speed, double TickSeconds)
    {
        internal double WithDelay(double seconds) => X + (DelayTicks(seconds, TickSeconds) - DelayTicks(Seconds, TickSeconds)) * Speed * TickSeconds;
    }

    internal Stop? EjectStop { get; init; }

    // A single judgment gives two deterministic paths. Do not merge positions across alternatives or retries.
    internal static IEnumerable<IReadOnlyList<SequenceStepDefinition>> CheckPaths(SequenceDefinition sequence)
    {
        var steps = sequence.Steps;
        if (!steps.Any(step => step is { FailureStepId.Length: > 0 } && step.FailureStepId != step.NextStepId))
        {
            if (SinglePath(sequence) is { } single) yield return single;
            yield break;
        }
        if (steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.Id)
            || !string.IsNullOrWhiteSpace(step.ErrorStepId) || step.Action is SequenceStepAction.CallSubsequence
                or SequenceStepAction.Loop or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.TransferUnitWorkpiece
                or SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece or SequenceStepAction.IfSignal
                or SequenceStepAction.BranchAnalogRange) || steps.DistinctBy(step => step.Id).Count() != steps.Count) yield break;
        var indices = steps.Select((step, index) => (step.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        foreach (bool ng in new[] { false, true })
        {
            var path = new List<SequenceStepDefinition>();
            bool split = false;
            int i = 0;
            while (i < steps.Count && path.Count < steps.Count)
            {
                var step = steps[i];
                path.Add(step);
                if (step.Action is SequenceStepAction.Complete or SequenceStepAction.None)
                {
                    yield return path;
                    break;
                }
                if (string.IsNullOrWhiteSpace(step.NextStepId)) i++;
                else if (!indices.TryGetValue(step.NextStepId, out i)) yield break;
                if (string.IsNullOrWhiteSpace(step.FailureStepId) || step.FailureStepId == steps.ElementAtOrDefault(i)?.Id) continue;
                if (split || step.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.WaitVisionResult)
                    || !indices.TryGetValue(step.FailureStepId, out int failure)) yield break;
                if (ng) i = failure;
                split = true;
            }
            if (!split) yield break;
        }
    }

    internal static SensorFlowRule? Analyze(MachineProjectDocument project, SequenceDefinition sequence,
        IReadOnlyList<SequenceStepDefinition>? checkPath = null)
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

        var path = checkPath ?? SinglePath(sequence);
        if (path is null || path.Count(step => FeedStepRule.IsFeedStep(step)) != 1
            || project.Sequences.Any(other => other is not null && other != sequence && other.Steps.Any(step =>
                step is { Action: SequenceStepAction.SetSignal or SequenceStepAction.SetChannel }
                && (step.TargetId == drive.RunCommandChannelId || step.TargetId == drive.ReverseCommandChannelId)))) return null;

        var waits = new List<Wait>();
        bool running = false, fed = false, ejected = false;
        double tick = project.Simulation.FixedStepMilliseconds / 1000d;
        double travel = drive.SpeedUnitsPerSecond * tick;
        double? x = tick > 0 && belt.MountedOnComponentId is null && feed.MountedOnComponentId is null
            && !parts.Any(part => part.Kind == LayoutComponentKind.PneumaticCylinder && project.Devices.Any(device => device.Id == part.BehaviorBindingId
                && device.Properties?.ContainsKey("materialPushExitId") == true)) ? feed.Transform.X : null;
        Stop? stop = null, sensorStop = null, ejectStop = null;
        int runAt = -1;
        LayoutComponentDefinition? previous = null;
        double previousStart = double.NegativeInfinity;
        for (int i = 0; i < path.Count; i++)
        {
            var step = path[i];
            if (step.Action == SequenceStepAction.FeedUnitWorkpiece && (step.TargetId == unitId || step.TargetId == feed.Id)) fed = true;
            else if (step.Action == SequenceStepAction.EjectUnitWorkpiece && fed)
            {
                if (!running && !ejected) ejectStop = stop;
                ejected = true;
            }
            else if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel)
            {
                if (step.TargetId != drive.RunCommandChannelId && step.TargetId != drive.ReverseCommandChannelId) continue;
                bool? on = step.Parameter?.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
                if (on is null) return null;
                if (step.TargetId == drive.RunCommandChannelId)
                {
                    if (on.Value && running) x = null;
                    if (on.Value) runAt = fed ? i : -1;
                    if (!on.Value && running)
                    {
                        // ON → 대기 → OFF에서 OFF 명령이 처리되는 한 틱까지 이송한다.
                        stop = sensorStop;
                        if (x is { } from && runAt >= 0 && i == runAt + 2 && path[i - 1] is { Action: SequenceStepAction.Delay } wait
                            && double.TryParse(wait.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
                            && seconds is >= 0 and <= 86400)
                            stop = new(from + (DelayTicks(seconds, tick) + 1) * travel, wait, seconds, drive.SpeedUnitsPerSecond, tick);
                        if (stop is not null && stop.X > belt.Transform.X + belt.Size.Width / 2 - length / 2) stop = null;
                        x = stop?.X;
                    }
                    sensorStop = null;
                    running = on.Value;
                }
                else if (on.Value) return null;
            }
            else if (step.Action == SequenceStepAction.WaitSignal && fed && !ejected)
            {
                if (step.Parameter?.Trim().ToLowerInvariant() is not ("true" or "1") || step.ExtensionData is { Count: > 0 }
                    || step.AdditionalSignals is { Count: > 0 }) continue;
                if (project.Devices.Where(device => device.Sensor?.OutputChannelId == step.TargetId).ToArray()
                        is not [{ Sensor: { DetectAllProducts: true } detector } device]
                    || !string.IsNullOrEmpty(detector.TargetComponentId)
                    || parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor && part.BehaviorBindingId == device.Id).ToArray() is not [var sensor]
                    || sensor.MountedOnComponentId is not null
                    || project.Channels.Count(channel => channel.Id == step.TargetId && channel.Kind == ChannelKind.DigitalInput) != 1) continue;

                // 제품과 센서 외곽이 처음/마지막으로 만나는 제품 중심 X. 이송 정지 시간은 포함하지 않는다.
                var zone = DetectionZone(sensor, detector.DetectionCenterY);
                double start = zone.MinimumX - length / 2, end = zone.MaximumX + length / 2;
                double lastCenter = belt.Transform.X + (belt.Size.Width - length) / 2;
                double offTravel = drive.SpeedUnitsPerSecond * Math.Max(0, detector.OffDelayMilliseconds) / 1000;
                if (!double.IsFinite(start + end + zone.MinimumY + zone.MaximumY + lastCenter + offTravel) || !(sensor.Size.Height > 0 && sensor.Size.Width > 0)) continue;
                Problem? issue = end < feed.Transform.X || start > lastCenter
                    || zone.MinimumY > feed.Transform.Y + width / 2 || zone.MaximumY < feed.Transform.Y - width / 2 ? Problem.Outside
                    : end + offTravel < previousStart ? Problem.Order
                    : !running && x is { } stopped && start > stopped ? Problem.Stopped : null;
                // The first sample counts as one tick. A product clamped inside the zone stays detectable.
                var delay = tick > 0 ? Math.Max(1, Math.Ceiling(detector.OnDelayMilliseconds / (tick * 1000))) : 1;
                if (issue is null && running && runAt >= 0 && i == runAt + 1 && x is { } initial && initial < start
                    && end < lastCenter && (delay - 1) * travel > end - start + 1e-9)
                    issue = Problem.TooBrief;
                double? arrival = issue is Problem.Outside or Problem.Stopped or Problem.TooBrief ? null
                    : Math.Max(0, start - feed.Transform.X) / drive.SpeedUnitsPerSecond + Math.Max(0, detector.OnDelayMilliseconds) / 1000d;
                waits.Add(new(step, sensor, previous, issue, arrival));
                if (running && runAt >= 0 && i == runAt + 1 && issue is null && x is { } from && from < start
                    && i + 1 < path.Count && path[i + 1] is { Action: SequenceStepAction.SetSignal or SequenceStepAction.SetChannel } next
                    && next.TargetId == drive.RunCommandChannelId)
                {
                    double first = from + Math.Ceiling((start - from) / travel - 1e-9) * travel;
                    if (first + (delay - 1) * travel <= end)
                        sensorStop = new(first + delay * travel, null, 0, drive.SpeedUnitsPerSecond, tick);
                }
                if (issue is null && start > previousStart) (previous, previousStart) = (sensor, start);
            }
        }
        return fed ? new(waits, ejected, parts.Any(part => part.Kind == LayoutComponentKind.ExitPosition)) { EjectStop = ejectStop } : null;
    }

    private static double DelayTicks(double seconds, double tick) => Math.Max(1, Math.Ceiling(seconds / tick - 1e-9));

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
