using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>트랙 블록 색 묶음(시안 v24 장치별 트랙: 입출력 · 축 이동 · 대기 · 비전 · 분기).</summary>
public enum SequenceTimelineKind { Io, Move, Wait, Vision, Branch }

/// <summary>한 스텝의 예상 구간. <see cref="IsNg"/>는 첫 분기의 NG 경로(OK 경로와 만나기 전까지)다.</summary>
public sealed record SequenceTimelineItem(
    string StepId, int Index, string Name, SequenceStepAction Action, string LaneId,
    double Start, double End, bool IsNg, SequenceTimelineKind Kind,
    double? TimeoutEnd, bool HasDelayHandle)
{
    public double Duration => End - Start;
}

/// <summary>트랙 한 줄. 이름은 사용자에게 보이는 장치 · 축 이름이다(내부 식별자를 쓰지 않는다).</summary>
/// <summary>FullName은 줄 이름을 줄여 보일 때 도움말에 쓰는 전체 이름이다(장치 이름 앞의 유닛 이름 포함).</summary>
public sealed record SequenceTimelineLane(string Id, string Name, string? FullName = null);

/// <summary>컨베이어처럼 켜 둔 동안 이어지는 구동 구간(트랙에 막대로 보인다).</summary>
public sealed record SequenceTimelineRun(string LaneId, double Start, double End);

public sealed class SequenceTimeline
{
    public static readonly SequenceTimeline Empty = new([], [], [], 0, 0);

    public SequenceTimeline(IReadOnlyList<SequenceTimelineItem> items, IReadOnlyList<SequenceTimelineLane> lanes,
        IReadOnlyList<SequenceTimelineRun> runs, double total, double okTotal)
    {
        Items = items;
        Lanes = lanes;
        Runs = runs;
        Total = total;
        OkTotal = okTotal;
        OkItems = items.Where(item => !item.IsNg).ToArray();
    }

    public IReadOnlyList<SequenceTimelineItem> Items { get; }
    public IReadOnlyList<SequenceTimelineItem> OkItems { get; }
    public IReadOnlyList<SequenceTimelineLane> Lanes { get; }
    public IReadOnlyList<SequenceTimelineRun> Runs { get; }
    /// <summary>OK · NG 경로 중 긴 쪽 끝 시각(초).</summary>
    public double Total { get; }
    public double OkTotal { get; }
    public bool IsEmpty => Items.Count == 0;

    /// <summary>재생 헤드 시각의 OK 경로 스텝. 끝을 넘으면 마지막 스텝.</summary>
    public SequenceTimelineItem? ItemAt(double time)
    {
        foreach (var item in OkItems)
            if (time >= item.Start - 1e-9 && time < item.End) return item;
        return OkItems.Count > 0 ? OkItems[^1] : null;
    }

    public SequenceTimelineItem? FindItem(string stepId) =>
        OkItems.FirstOrDefault(item => item.StepId == stepId) ?? Items.FirstOrDefault(item => item.StepId == stepId);
}

/// <summary>
/// 시안 v24(9 · 11차) "실행 전 예상 시간"을 스텝 값과 장비 설정으로 계산한다. 실제 실행 기록이 아니며,
/// 작성 중인(아직 실행되지 않는) 시퀀스에서도 늘 값을 내도록 시뮬레이션 엔진을 돌리지 않는다.
/// <list type="bullet">
/// <item>OK 경로: 첫 스텝부터 다음 스텝(분기는 OK)을 따라간다. NG 경로: 첫 분기의 NG에서 OK 경로와 만날 때까지.</item>
/// <item>축 이동 = 거리 ÷ 최대 속도 + 0.1 s, 센서 대기 = 제품이 센서까지 간 거리 ÷ 컨베이어 속도(타임아웃 안),
/// 실린더 = 설정한 전진 · 후진 시간, 촬영 0.15 · 검사 0.3 · 투입 · 배출 0.5 · 신호 0.1 · 지연 = 설정값.</item>
/// </list>
/// </summary>
public static class SequenceTimelineEstimator
{
    public const string ControlLaneId = "__control__";
    private const double DefaultConveyorSpeed = 200;
    private static readonly HashSet<SequenceStepAction> BranchActions = [SequenceStepAction.BranchInspection, SequenceStepAction.IfSignal];

    /// <param name="draft">고른 스텝의 적용 전 값(타임아웃 ms · 값 · 다음 스텝). 초안을 끄는 동안 트랙이 바로 바뀌게 한다.</param>
    /// <param name="controlLaneName">제어 · 분기 줄 이름(언어별).</param>
    public static SequenceTimeline Build(MachineProjectDocument project, SequenceDefinition? sequence,
        Func<SequenceStepDefinition, StepDraftValues?>? draft = null, string controlLaneName = "제어 · 분기")
    {
        if (project is null || sequence is null || sequence.Steps.Count == 0) return SequenceTimeline.Empty;
        var steps = sequence.Steps;
        var context = new ProjectFacts(project);
        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < steps.Count; index++)
            if (!string.IsNullOrEmpty(steps[index].Id)) indexById.TryAdd(steps[index].Id, index);

        StepDraftValues? Draft(SequenceStepDefinition step) => draft?.Invoke(step);
        int? Next(int index, bool ng)
        {
            var step = steps[index];
            if (step.Action == SequenceStepAction.Complete) return null;
            string? target = BranchActions.Contains(step.Action)
                ? ng ? step.FailureStepId : Draft(step)?.NextStepId ?? step.NextStepId
                : Draft(step)?.NextStepId ?? step.NextStepId;
            if (string.IsNullOrEmpty(target)) return ng && BranchActions.Contains(step.Action) ? null : index + 1 < steps.Count ? index + 1 : null;
            return indexById.TryGetValue(target, out var next) ? next : null;
        }
        List<int> Follow(int start, HashSet<int>? stop)
        {
            var path = new List<int>();
            var seen = new HashSet<int>();
            int? current = start;
            while (current is { } index && index >= 0 && index < steps.Count && path.Count < 400)
            {
                if (!seen.Add(index) || stop?.Contains(index) == true) break;
                path.Add(index);
                current = Next(index, false);
            }
            return path;
        }

        var ok = Follow(0, null);
        var okSet = ok.ToHashSet();
        int? branch = ok.Cast<int?>().FirstOrDefault(index => BranchActions.Contains(steps[index!.Value].Action));
        var ng = branch is { } branchIndex && Next(branchIndex, true) is { } ngStart ? Follow(ngStart, okSet) : [];

        var items = new List<SequenceTimelineItem>();
        var runs = new List<SequenceTimelineRun>();
        var lanes = new List<SequenceTimelineLane>();
        void Lane(string id, string name, string? fullName = null) { if (lanes.All(lane => lane.Id != id)) lanes.Add(new SequenceTimelineLane(id, name, fullName)); }

        var okState = new MachineState();
        double time = 0;
        foreach (var index in ok)
        {
            var step = steps[index];
            var (laneId, laneName, laneFullName) = context.Lane(step, controlLaneName);
            Lane(laneId, laneName, laneFullName);
            var duration = Estimate(step, Draft(step), context, okState, runs, time, laneId);
            items.Add(Item(step, index, laneId, time, duration, false, Draft(step)));
            time += duration;
        }
        double okTotal = time;
        okState.CloseRuns(runs, okTotal);

        double ngTotal = 0;
        if (ng.Count > 0)
        {
            var branchItem = items.First(item => item.Index == branch);
            var ngState = new MachineState { WorkpieceX = okState.WorkpieceXAtBranch ?? okState.WorkpieceX };
            double ngTime = branchItem.End;
            var ngRuns = new List<SequenceTimelineRun>();
            foreach (var index in ng)
            {
                var step = steps[index];
                var (laneId, laneName, laneFullName) = context.Lane(step, controlLaneName);
                Lane(laneId, laneName, laneFullName);
                var duration = Estimate(step, Draft(step), context, ngState, ngRuns, ngTime, laneId);
                items.Add(Item(step, index, laneId, ngTime, duration, true, Draft(step)));
                ngTime += duration;
            }
            ngTotal = ngTime;
        }
        return new SequenceTimeline(items, lanes, runs, Math.Max(0.5, Math.Max(okTotal, ngTotal)), okTotal);
    }

    private static SequenceTimelineItem Item(SequenceStepDefinition step, int index, string laneId, double start, double duration, bool ng, StepDraftValues? draft)
    {
        var timeoutMs = draft?.TimeoutMs ?? step.TimeoutMs;
        double? timeoutEnd = step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone && timeoutMs > 0
            && timeoutMs / 1000.0 > duration + 0.05 ? start + timeoutMs / 1000.0 : null;
        return new SequenceTimelineItem(step.Id, index, step.Name, step.Action, laneId, start, start + duration, ng, KindOf(step.Action),
            timeoutEnd, step.Action == SequenceStepAction.Delay);
    }

    public static SequenceTimelineKind KindOf(SequenceStepAction action) => action switch
    {
        SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.Complete
            or SequenceStepAction.CallSubsequence => SequenceTimelineKind.Branch,
        SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.Wait or SequenceStepAction.Delay => SequenceTimelineKind.Wait,
        SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult => SequenceTimelineKind.Vision,
        SequenceStepAction.MoveAxis => SequenceTimelineKind.Move,
        _ => SequenceTimelineKind.Io
    };

    private static double Estimate(SequenceStepDefinition step, StepDraftValues? draft, ProjectFacts facts, MachineState state,
        List<SequenceTimelineRun> runs, double now, string laneId)
    {
        var parameter = draft?.Parameter ?? step.Parameter;
        var timeoutMs = draft?.TimeoutMs ?? step.TimeoutMs;
        switch (step.Action)
        {
            case SequenceStepAction.FeedWorkpiece or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece:
                state.WorkpieceX = facts.ComponentX(step.TargetId) ?? facts.ComponentX(step.WorkpieceComponentId) ?? state.WorkpieceX ?? 0;
                return 0.5;
            case SequenceStepAction.SetSignal or SequenceStepAction.SetChannel:
            {
                bool on = IsOn(parameter);
                if (facts.ConveyorForChannel(step.TargetId) is { } conveyor)
                {
                    if (on) state.RunningConveyors[conveyor.Id] = now;
                    else if (state.RunningConveyors.Remove(conveyor.Id, out var started))
                        runs.Add(new SequenceTimelineRun(facts.LaneIdOfDevice(conveyor.Id), started, now + 0.1));
                    return 0.1;
                }
                if (facts.CylinderForChannel(step.TargetId) is { } cylinder)
                    return Math.Max(0.1, (on ? cylinder.ExtendDurationMilliseconds : cylinder.RetractDurationMilliseconds) / 1000.0);
                return 0.1;
            }
            case SequenceStepAction.WaitSignal:
            {
                var sensorX = facts.SensorXForChannel(step.TargetId);
                var speed = state.RunningConveyors.Keys.Select(facts.ConveyorSpeed).FirstOrDefault(value => value > 0);
                double timeout = timeoutMs > 0 ? timeoutMs / 1000.0 : double.PositiveInfinity;
                if (sensorX is { } x && speed > 0 && state.WorkpieceX is { } wp && x > wp)
                {
                    var travel = (x - wp) / speed;
                    state.WorkpieceX = x;
                    return Math.Max(0.2, Math.Min(travel, timeout));
                }
                if (state.WorkpieceX is null && sensorX is { } first) state.WorkpieceX = first;
                return 0.3;
            }
            case SequenceStepAction.MoveAxis:
            {
                if (facts.Axis(step.TargetId) is not { } axis) return 0.5;
                var from = state.AxisPositions.TryGetValue(axis.Id, out var position) ? position : axis.HomePosition;
                var target = double.TryParse(parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : from;
                state.AxisPositions[axis.Id] = target;
                var speed = axis.MaxVelocity > 0 ? axis.MaxVelocity : 150;
                return Math.Abs(target - from) / speed + 0.1;
            }
            case SequenceStepAction.WaitAxisDone: return 0.05;
            case SequenceStepAction.TriggerCamera: return 0.15;
            case SequenceStepAction.WaitVisionResult:
                // 역할 검증 2회차(SPI): 수치 입력(2D 이미지 · 3D 높이) 카메라는 촬영마다 생성 · 응답 지연(새 센서 기본 0.7 s + 0.8 s)이 있는데
                // 고정 0.3 s로 세어 6곳 촬영의 예상이 실제보다 7 s 넘게 짧았다. 런타임(MachineProjectRuntimeCameraCompiler)처럼 전송 + 생성 + 응답 지연을 더한다.
                return facts.Device(step.TargetId)?.Camera is { NumericalInput: { } input } camera
                    ? Math.Max(0.3, (camera.TransferDelayMilliseconds + input.GenerationDelayMilliseconds + input.ResponseDelayMilliseconds) / 1000.0)
                    : 0.3;
            case SequenceStepAction.EjectWorkpiece or SequenceStepAction.EjectUnitWorkpiece:
                state.WorkpieceX = null;
                return 0.5 + Math.Max(0, step.EjectionDelayMilliseconds) / 1000.0;
            case SequenceStepAction.TransferUnitWorkpiece:
                state.WorkpieceX = null;
                return Seconds(parameter, 1);
            case SequenceStepAction.Delay: return Seconds(parameter, 1);
            case SequenceStepAction.Wait: return timeoutMs > 0 ? timeoutMs / 1000.0 : Seconds(parameter, 0.2);
            case SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal:
                state.WorkpieceXAtBranch = state.WorkpieceX;
                return 0.05;
            default: return 0.2;
        }
    }

    private static bool IsOn(string? value) => value?.Trim().ToLowerInvariant() is "1" or "true" or "on" or "high";

    private static double Seconds(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0 ? seconds : fallback;

    private sealed class MachineState
    {
        public Dictionary<string, double> AxisPositions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> RunningConveyors { get; } = new(StringComparer.Ordinal);
        public double? WorkpieceX { get; set; }
        public double? WorkpieceXAtBranch { get; set; }

        public void CloseRuns(List<SequenceTimelineRun> runs, double end)
        {
            foreach (var (id, start) in RunningConveyors) runs.Add(new SequenceTimelineRun(id, start, end));
        }
    }

    /// <summary>프로젝트 문서에서 장치 · 축 · 배치 위치를 찾는 읽기 전용 색인.</summary>
    private sealed class ProjectFacts
    {
        private readonly MachineProjectDocument _project;
        private readonly Dictionary<string, DeviceDefinition> _deviceByChannel = new(StringComparer.Ordinal);

        public ProjectFacts(MachineProjectDocument project)
        {
            _project = project;
            foreach (var device in project.Devices)
                foreach (var channel in device.ChannelIds) _deviceByChannel.TryAdd(channel, device);
        }

        public OpenVisionLab.Machine.Core.Axes.VirtualAxisDefinition? Axis(string id) => _project.Axes.FirstOrDefault(axis => axis.Id == id);

        public DeviceDefinition? Device(string id) => _project.Devices.FirstOrDefault(device => device.Id == id)
            ?? (_deviceByChannel.TryGetValue(id, out var owner) ? owner : null);

        public DeviceDefinition? ConveyorForChannel(string channelId) => _project.Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Conveyor && device.Conveyor is { } conveyor
            && (conveyor.RunCommandChannelId == channelId || device.Id == channelId));

        public PneumaticCylinderDefinition? CylinderForChannel(string channelId) => _project.Devices.FirstOrDefault(device =>
            device.Kind == DeviceKind.Cylinder && device.Cylinder?.ExtendCommandChannelId == channelId)?.Cylinder;

        public double ConveyorSpeed(string conveyorId) => _project.Devices.FirstOrDefault(device => device.Id == conveyorId)?.Conveyor is { } conveyor
            && conveyor.SpeedUnitsPerSecond > 0 ? conveyor.SpeedUnitsPerSecond : DefaultConveyorSpeed;

        public double? SensorXForChannel(string channelId)
        {
            var sensor = _project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.Sensor
                && (device.Sensor?.OutputChannelId == channelId || device.ChannelIds.Contains(channelId)));
            return sensor is null ? null : ComponentX(sensor.Id);
        }

        public double? ComponentX(string? bindingId)
        {
            if (string.IsNullOrEmpty(bindingId)) return null;
            foreach (var layout in _project.Layouts)
                foreach (var component in layout.Components)
                    if (component.BehaviorBindingId == bindingId || component.Id == bindingId) return component.Transform.X;
            return null;
        }

        public string LaneIdOfDevice(string deviceId) => deviceId;

        /// <summary>
        /// 스텝이 움직이는 장치의 줄. 축은 축, 신호 · 채널은 그 채널을 가진 장치, 분기 · 지연 같은 제어 스텝은 제어 줄.
        /// 트랙 줄 이름은 칸이 좁아 뒤가 잘리므로, 장치 이름 앞에 붙은 유닛 이름("투입·프리얼라인 컨베이어"의 "투입·프리얼라인")은 떼고 구별되는 뒷부분만 보인다.
        /// 떼기 전 이름은 FullName으로 남겨 도움말에 쓴다. 장치 · 축 정의 이름은 바꾸지 않는다.
        /// </summary>
        public (string Id, string Name, string? FullName) Lane(SequenceStepDefinition step, string controlLaneName)
        {
            if (KindOf(step.Action) == SequenceTimelineKind.Branch || step.Action is SequenceStepAction.Delay or SequenceStepAction.Wait
                || string.IsNullOrEmpty(step.TargetId))
                return (ControlLaneId, controlLaneName, null);
            // 역할 실습 R1(2026-12-06): 정의 이름("Transfer Axis 1" · "2D Camera 1")은 장치를 넣을 때의 기본 이름이다. 장비 배치에서 지은 부품 이름(ScreenNames 규칙)을 쓴다.
            if (Axis(step.TargetId) is { } axis)
            {
                var axisName = ScreenNames.AxisName(_project, axis.Id);
                return Shorten(axis.Id, string.IsNullOrWhiteSpace(axisName) ? controlLaneName : axisName);
            }
            if (Device(step.TargetId) is { } device)
            {
                var deviceName = ScreenNames.BoundPartName(ScreenNames.ActiveLayout(_project), device.Id) ?? device.Name;
                return Shorten(device.Id, string.IsNullOrWhiteSpace(deviceName) ? controlLaneName : deviceName);
            }
            var component = _project.Layouts.SelectMany(layout => layout.Components)
                .FirstOrDefault(candidate => candidate.Id == step.TargetId || candidate.BehaviorBindingId == step.TargetId);
            return component is not null && !string.IsNullOrWhiteSpace(component.Name) ? Shorten(component.Id, component.Name) : (ControlLaneId, controlLaneName, null);
        }

        private (string Id, string Name, string? FullName) Shorten(string id, string name)
        {
            string shown = ScreenNames.AxisFactoryName(name) ?? StripUnitName(name);
            return (id, shown, string.Equals(shown, name, StringComparison.Ordinal) ? null : name);
        }

        // 이름이 "유닛 이름 + 공백 또는 ·"으로 시작하고 뒤에 글자가 남을 때만 가장 긴 유닛 이름을 뗀다.
        private string StripUnitName(string name)
        {
            string best = name;
            foreach (var unit in _project.Stations.SelectMany(station => station.Units))
            {
                string unitName = unit.Name?.Trim() ?? string.Empty;
                if (unitName.Length == 0 || name.Length <= unitName.Length + 1 || !name.StartsWith(unitName, StringComparison.Ordinal)) continue;
                if (name[unitName.Length] is not (' ' or '·')) continue;
                string rest = name[(unitName.Length + 1)..].TrimStart(' ', '·');
                if (rest.Length > 0 && rest.Length < best.Length) best = rest;
            }
            return best;
        }
    }
}

/// <summary>고른 스텝의 적용 전 값. null이면 저장된 값을 쓴다.</summary>
public sealed record StepDraftValues(int? TimeoutMs, string? Parameter, string? NextStepId);
