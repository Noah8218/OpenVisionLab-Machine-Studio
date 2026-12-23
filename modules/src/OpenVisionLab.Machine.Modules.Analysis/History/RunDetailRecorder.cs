using System.Text.Json;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.History;
internal sealed class RunDetailRecorder : IRunDetailRecorder
{
    private readonly long _activeGeneration;
    private readonly double _startedSeconds;
    private SimulationSnapshot _motionPrevious;
    private readonly Dictionary<(string Id, bool Axis), TimeSpan> _motion = [];
    private bool _motionIncomplete;
    private readonly IReadOnlyDictionary<string, string?> _sequenceUnitIds;
    private readonly RunTimingRecorder? _timing;
    private readonly List<RunSceneEvent> _sceneEvents = [];
    private readonly List<RunAnalogComparison> _analogComparisons = [];
    private IReadOnlyDictionary<(string SequenceId, string StepId), string[]> _conditionTargets =
        new Dictionary<(string, string), string[]>();
    private IReadOnlyDictionary<(string SequenceId, string StepId), string?> _conditionTimeoutTargets =
        new Dictionary<(string, string), string?>();
    private IReadOnlySet<(string SequenceId, string StepId)> _conditionSeatingSteps = new HashSet<(string, string)>();
    private IReadOnlyDictionary<(string SequenceId, string StepId), string> _axisCompletionSteps =
        new Dictionary<(string, string), string>();
    private readonly List<RunConditionStepRecord> _conditionSteps = [];
    private readonly Dictionary<string, int> _activeConditionSteps = new(StringComparer.Ordinal);
    private bool _conditionStepsTruncated;
    private readonly HashSet<string> _posedAcquisitions = new(StringComparer.Ordinal);
    private readonly List<RunStepRecord> _steps = [];
    private readonly Dictionary<(string Sequence, string Step), (int Count, TimeSpan Total)> _durations = [];
    private readonly Dictionary<string, (string? StepId, SequenceExecutionStatus Status, string? ActiveSequenceId)> _previousSteps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunUnitEventRange> _unitEventRanges = new(StringComparer.Ordinal);
    private int _unitEventOrdinal;
    // shortcut: 스텝 끝 기록은 20000건까지만 쌓고 넘으면 버린다. 긴 반복 실행에서 뒤쪽이 필요해지면 앞쪽을 버리는 링 버퍼로 바꾼다.
    private const int MaxStepRecords = 20000;
    private readonly List<RunRobotMoveRecord> _robotMoves = [];
    private readonly List<RunMaterialHandoffRecord> _materialHandoffs = [];
    private readonly HashSet<(int Ordinal, string ProductId)> _seenMaterialHandoffs = [];
    private readonly Dictionary<string, string?> _previousHeld = new(StringComparer.Ordinal);
    // shortcut: 로봇 집음 · 놓음 기록은 2000건까지만 쌓고 넘으면 버린다. 긴 반복 실행에서 뒤쪽이 필요해지면 앞쪽을 버리는 링 버퍼로 바꾼다.
    private const int MaxRobotMoveRecords = 2000;
    private (long Tick, double Seconds, IReadOnlyList<MutualSignalWait> Pairs)? _lastSignalWait;

    internal RunDetailRecorder(RunRecordingContext context, SimulationRuntimeConfiguration? configuration,
        IReadOnlyDictionary<string, string?> sequenceUnitIds, SimulationSnapshot snapshot, SimulationSnapshot? previous, bool sequenceRunning)
    {
        _startedSeconds = snapshot.SimulationTime.TotalSeconds;
        _motionPrevious = snapshot;
        _activeGeneration = snapshot.RuntimeGeneration;
        _sequenceUnitIds = sequenceUnitIds;
        _timing = sequenceRunning ? new(snapshot.SimulationTime, context.SortDeadlines ?? []) : null;
        if (previous?.RuntimeGeneration == _activeGeneration)
            foreach (var handoff in previous.MaterialHandoffs) _seenMaterialHandoffs.Add((handoff.Ordinal, handoff.InstanceId));
        var conditionTargets = configuration is not null
            ? ExecutionConditionProviders.Factory?.GetRecordingTargets(configuration).ToArray() ?? [] : [];
        _axisCompletionSteps = (configuration?.Sequences ?? []).SelectMany(sequence =>
            sequence.Steps.Select(step => (Key: (sequence.Id, step.Id), Axis: step switch
            {
                WaitAxisDoneStep wait => wait.AxisId,
                MoveAxisStep { WaitForCompletion: true } move => move.AxisId,
                _ => null
            }))).Where(item => item.Axis is not null).ToDictionary(item => item.Key, item => item.Axis!);
        // Compiled compound waits include the primary signal. A timeout belongs to the group, not one member.
        var signalWaits = (configuration?.Sequences ?? []).SelectMany(sequence =>
            sequence.Steps.OfType<WaitSignalStep>().Where(wait => wait.Condition is null)
                .SelectMany(wait => (wait.Signals?.Select(signal => signal.SignalId) ?? [wait.SignalId])
                    .Select(id => (id, (sequence.Id, wait.Id)))));
        var axisWaits = _axisCompletionSteps.Select(item => (item.Value, item.Key));
        _conditionTargets = conditionTargets.Select(item => (item.TargetId, (item.Step.SequenceId!, item.Step.StepId!)))
            .Concat(axisWaits).Concat(signalWaits).GroupBy(item => item.Item2)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Item1).Distinct(StringComparer.Ordinal).ToArray());
        _conditionSeatingSteps = conditionTargets.Where(target => target.IsSeating)
            .Select(target => (target.Step.SequenceId!, target.Step.StepId!)).ToHashSet();
        _conditionTimeoutTargets = (configuration?.Sequences ?? []).SelectMany(sequence => sequence.Steps
            .Where(step => _conditionTargets.ContainsKey((sequence.Id, step.Id)))
            .Select(step => (Key: (sequence.Id, step.Id), Target: step switch
            {
                WaitSignalStep { Condition: null, Signals: null } wait => wait.SignalId,
                MoveAxisStep move => move.AxisId,
                WaitAxisDoneStep wait => wait.AxisId,
                TriggerCameraStep trigger => trigger.CameraId,
                UnitOperationStep operation => operation.UnitId,
                _ => null
            }))).ToDictionary(item => item.Key, item => item.Target);
    }

    public IRunTimingRecorder? Timing => _timing;

    // Each interval belongs to the preceding conveyor state or a measured position change.
    private void ObserveMotion(SimulationSnapshot current)
    {
        var previous = _motionPrevious;
        _motionPrevious = current;
        if (_motionIncomplete) return;
        var elapsed = current.SimulationTime - previous.SimulationTime;
        if (current.TickIndex == previous.TickIndex && elapsed == TimeSpan.Zero) return;
        if (current.RuntimeGeneration != _activeGeneration || current.TickIndex != previous.TickIndex + 1 ||
            elapsed <= TimeSpan.Zero || current.Axes.Count != previous.Axes.Count ||
            current.LayoutComponents.Count != previous.LayoutComponents.Count)
        {
            _motionIncomplete = true;
            return;
        }
        for (var i = 0; i < current.Axes.Count; i++)
        {
            var axis = current.Axes[i];
            var prior = previous.Axes[i];
            if (axis.Id != prior.Id) { _motionIncomplete = true; return; }
            if (axis.Position != prior.Position) Add(axis.Id, true);
        }
        for (var i = 0; i < current.LayoutComponents.Count; i++)
        {
            var part = current.LayoutComponents[i];
            var prior = previous.LayoutComponents[i];
            if (part.Id != prior.Id) { _motionIncomplete = true; return; }
            if (prior.ConveyorRunning == true && prior.ConveyorSpeedUnitsPerSecond is > 0 ||
                part.CylinderState is not null && part.MotionProgress is double now && prior.MotionProgress is double then && now != then)
                Add(part.Id, false);
        }
        void Add(string id, bool axis) => _motion[(id, axis)] = _motion.GetValueOrDefault((id, axis)) + elapsed;
    }

    public void Observe(SimulationSnapshot snapshot, IReadOnlySet<string> sequenceIds)
    {
        ObserveMotion(snapshot);
        if (snapshot.RuntimeGeneration == _activeGeneration && snapshot.MutualSignalWaits.Count > 0)
            _lastSignalWait = (snapshot.TickIndex, snapshot.SimulationTime.TotalSeconds, snapshot.MutualSignalWaits);
        RecordSteps(snapshot, sequenceIds);
        RecordRobotMoves(snapshot);
        foreach (var handoff in snapshot.MaterialHandoffs)
            if (_seenMaterialHandoffs.Add((handoff.Ordinal, handoff.InstanceId)))
                _materialHandoffs.Add(new(handoff.Ordinal, handoff.Elapsed.TotalSeconds, handoff.InstanceId,
                    handoff.PositionId, handoff.SourceUnitId, handoff.DestinationUnitId, handoff.Action, handoff.RobotId));
    }

    public void RecordAlarmScene(string code, string message, long tick, TimeSpan time, SimulationSnapshot snapshot)
    {
        if (snapshot.RuntimeGeneration != _activeGeneration) return;
        RecordScene("alarm", code, message, tick, time, snapshot, null, null);
    }

    public void RecordAnalogComparison(RunAnalogComparison comparison) =>
        _analogComparisons.Add(comparison with { Seconds = comparison.Seconds - _startedSeconds });

    public void RecordConditionStep(SequenceExecutionSnapshot before, SequenceExecutionResult result, string? productBefore,
        string? productAfter, TimeSpan time, TimeSpan fixedStep, bool stoppedOnFault, IReadOnlyList<ServoAxisComponent> axes,
        string? expectedSequenceId, string? expectedStepId)
    {
        string sequenceId = before.ActiveSequenceId ?? before.SequenceId;
        if (result is { Transitioned: true, Error: null } && before.CurrentStepId is { } finished &&
            result.PreviousStepId == finished && result.PreviousSequenceId == sequenceId)
        {
            var key = (sequenceId, finished);
            var prior = _durations.GetValueOrDefault(key);
            _durations[key] = (prior.Count + 1, prior.Total + before.ElapsedInStep + fixedStep);
        }
        if (_conditionStepsTruncated) return;
        if (before.CurrentStepId is not { } stepId)
        {
            _activeConditionSteps.Remove(before.SequenceId);
            return;
        }
        if (!_conditionTargets.TryGetValue((sequenceId, stepId), out var targets)
            && (expectedSequenceId != sequenceId || expectedStepId != stepId))
        {
            _activeConditionSteps.Remove(before.SequenceId);
            return;
        }

        if (before.ElapsedInStep == TimeSpan.Zero)
        {
            if (_conditionSteps.Count >= MaxStepRecords)
            {
                _conditionStepsTruncated = true;
                return;
            }
            _activeConditionSteps[before.SequenceId] = _conditionSteps.Count;
            _conditionSteps.Add(new(sequenceId, stepId, targets ?? [], productBefore, time - fixedStep));
        }

        if (!_activeConditionSteps.TryGetValue(before.SequenceId, out int index)) return;
        var evidence = _conditionSteps[index];
        if (evidence.SequenceId != sequenceId || evidence.StepId != stepId) return;
        if (before.ElapsedInStep == TimeSpan.Zero && productBefore is null && _conditionSeatingSteps.Contains((sequenceId, stepId)))
            evidence = evidence with { ProductId = productAfter };
        else if (evidence.ProductId != productBefore || evidence.ProductId != productAfter)
            evidence = evidence with { ProductId = null };

        if (result.Error is { Code: SequenceExecutionErrorCode.StepTimedOut or SequenceExecutionErrorCode.AxisFaulted
            or SequenceExecutionErrorCode.CameraTriggerFailed } alarm
            && alarm.SequenceId == sequenceId && alarm.StepId == stepId)
            evidence = evidence with { EndTime = time, FailureCode = alarm.Code.ToString(),
                End = alarm.Code == SequenceExecutionErrorCode.StepTimedOut ? RunConditionStepEnd.TimedOut : RunConditionStepEnd.Faulted,
                AlarmTargetId = _conditionTimeoutTargets.GetValueOrDefault((sequenceId, stepId)), StopTime = stoppedOnFault ? time : null };
        if (result.Error is { Code: SequenceExecutionErrorCode.CameraTriggerFailed, ContextError: { CameraTriggerOmitted: true } omitted }
            && result.Error.SequenceId == sequenceId && result.Error.StepId == stepId)
            evidence = evidence with { ProductId = omitted.CameraTriggerProductId };
        if (evidence.EndTime is null && result is { Transitioned: true, Error: null } && result.PreviousStepId == stepId && result.PreviousSequenceId == sequenceId)
            evidence = evidence with { EndTime = time, End = RunConditionStepEnd.Completed };
        else if (evidence.EndTime is null && (result.Transitioned || result.Snapshot.Status != SequenceExecutionStatus.Running))
            evidence = evidence with { EndTime = time };

        if (evidence.End != RunConditionStepEnd.Unobserved && _axisCompletionSteps.TryGetValue((sequenceId, stepId), out var axisId)
            && axes.FirstOrDefault(axis => axis.Id == axisId) is { } observedAxis)
            evidence = evidence with { AxisPosition = new(axisId, observedAxis.AcceptedMotionTarget - observedAxis.WorkOriginOffset,
                observedAxis.WorkPosition, before.SequenceId, observedAxis.AcceptedMotionOrdinal) };

        _conditionSteps[index] = evidence;
        if (evidence.EndTime.HasValue) _activeConditionSteps.Remove(before.SequenceId);
    }

    public void RecordCaptureScene(string code, VirtualCameraSnapshot camera, long tick, TimeSpan time, SimulationSnapshot snapshot)
    {
        if (snapshot.RuntimeGeneration != _activeGeneration ||
            (camera.CurrentAcquisitionId ?? camera.Result?.AcquisitionId) is not { } acquisition || !_posedAcquisitions.Add(acquisition)) return;
        RecordScene("capture", code, camera.Id, tick, time, snapshot, camera.Id, acquisition);
    }

    private void RecordScene(string kind, string code, string message, long tick, TimeSpan time, SimulationSnapshot snapshot,
        string? cameraId, string? acquisitionId)
    {
        var pose = JsonSerializer.SerializeToElement(RunScenePose.FromSnapshot(snapshot));
        _sceneEvents.Add(new(_sceneEvents.Count + 1, tick, time.TotalSeconds, kind, code, message, cameraId, acquisitionId, pose));
    }

    /// <summary>시퀀스별로 직전 스냅숏과 비교해 스텝이 끝난 시각을 남긴다. 기록 전용이며 엔진 상태를 바꾸지 않는다.</summary>
    private void RecordSteps(SimulationSnapshot snapshot, IReadOnlySet<string> sequenceIds)
    {
        JsonElement? eventPose = null;
        foreach (var sequence in snapshot.Sequences)
        {
            var known = _previousSteps.TryGetValue(sequence.SequenceId, out var state);
            var eventSequenceId = sequence.ActiveSequenceId ?? sequence.SequenceId;
            var eventUnitId = _sequenceUnitIds.GetValueOrDefault(eventSequenceId) ?? sequence.UnitId;
            if (sequenceIds.Contains(sequence.SequenceId) && eventUnitId is { Length: > 0 } unitId
                && (!known || state.StepId != sequence.CurrentStepId || state.Status != sequence.Status || state.ActiveSequenceId != sequence.ActiveSequenceId))
            {
                // Only the endpoints are retained: memory is bounded by participating units, not frames or run length.
                eventPose ??= JsonSerializer.SerializeToElement(RunScenePose.FromSnapshot(snapshot));
                var item = new RunSceneEvent(++_unitEventOrdinal, snapshot.TickIndex, snapshot.SimulationTime.TotalSeconds,
                    "unit-step", sequence.Status.ToString(), $"{sequence.ActiveSequenceId ?? sequence.SequenceId} · {sequence.CurrentStepId}", null, null, eventPose.Value);
                _unitEventRanges[unitId] = _unitEventRanges.TryGetValue(unitId, out var range)
                    ? range with { Last = item } : new(unitId, item, item);
            }
            if (_previousSteps.TryGetValue(sequence.SequenceId, out var previous) && previous.StepId is { } previousStep)
            {
                var endSeconds = snapshot.SimulationTime.TotalSeconds;
                // 직전이 Completed면 마지막 스텝은 이미 기록했으므로(다음 사이클 시작의 스텝 변화 포함) 다시 쓰지 않는다.
                if (previous.Status != SequenceExecutionStatus.Completed)
                {
                    if (sequence.CurrentStepId != previousStep) AddStep(sequence.SequenceId, previousStep, endSeconds);
                    if (sequence.Status == SequenceExecutionStatus.Completed && sequence.CurrentStepId is { } lastStep) AddStep(sequence.SequenceId, lastStep, endSeconds);
                }
            }
            _previousSteps[sequence.SequenceId] = (sequence.CurrentStepId, sequence.Status, sequence.ActiveSequenceId);
        }
    }

    /// <summary>로봇별 직전 HeldInstanceId와 비교해 집음 · 놓음을 남긴다(다른 제품으로 바뀌면 놓음 다음 집음). 실행 첫 관측은 저장만 한다. 기록 전용이며 엔진 상태를 바꾸지 않는다.</summary>
    private void RecordRobotMoves(SimulationSnapshot snapshot)
    {
        var seconds = snapshot.SimulationTime.TotalSeconds;
        foreach (var robot in snapshot.Robots)
        {
            if (_previousHeld.TryGetValue(robot.DeviceId, out var before) && before != robot.HeldInstanceId)
            {
                if (before is not null && before != robot.LastDroppedInstanceId)
                    AddRobotMove(new(seconds, robot.DeviceId, before, true, robot.LastPlacedOnComponentId));
                if (robot.HeldInstanceId is not null) AddRobotMove(new(seconds, robot.DeviceId, robot.HeldInstanceId, false, null));
            }
            _previousHeld[robot.DeviceId] = robot.HeldInstanceId;
        }
    }

    private void AddRobotMove(RunRobotMoveRecord move)
    {
        if (_robotMoves.Count < MaxRobotMoveRecords) _robotMoves.Add(move);
    }

    private void AddStep(string sequenceId, string stepId, double endSeconds)
    {
        if (_steps.Count < MaxStepRecords) _steps.Add(new(sequenceId, stepId, endSeconds));
    }

    public MachineRunRecord Finish(MachineRunRecord record, SimulationSnapshot? last)
    {
        var axisRoots = _conditionSteps.Select(step => step.AxisPosition?.RootSequenceId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var axisCycles = last?.RuntimeGeneration == _activeGeneration && axisRoots.Count > 0
            ? last.Sequences.Where(sequence => axisRoots.Contains(sequence.SequenceId))
                .ToDictionary(sequence => sequence.SequenceId, sequence => sequence.CompletedCycles, StringComparer.Ordinal) : null;
        return record with
        {
            DeviceMotion = _motionIncomplete || _motionPrevious.SimulationTime.TotalSeconds <= _startedSeconds ? null :
                _motion.Select(pair => new RunDeviceMotion(pair.Key.Id, pair.Key.Axis, pair.Value)).ToArray(),
            Steps = _steps.Count == 0 ? null : _steps.ToArray(),
            StepDurations = _durations.Count == 0 ? null : _durations.Select(pair =>
                new RunStepDuration(pair.Key.Sequence, pair.Key.Step, pair.Value.Count, pair.Value.Total)).ToArray(),
            SceneEvents = _sceneEvents.ToArray(),
            AnalogComparisons = _analogComparisons.Count == 0 ? null : _analogComparisons.ToArray(),
            ConditionSteps = _conditionStepsTruncated ? null : _conditionSteps.ToArray(),
            AxisSequenceCycles = _conditionStepsTruncated ? null : axisCycles,
            SignalWaits = _lastSignalWait is { } wait ? wait.Pairs.Select(pair => new RunSignalWaitRecord(wait.Tick,
                wait.Seconds - _startedSeconds, ArchiveWait(pair.First), ArchiveWait(pair.Second))
                { Additional = pair.Additional?.Select(ArchiveWait).ToArray() }).ToArray() : [],
            TimingEvidence = _timing?.Finish(),
            UnitEventRanges = _unitEventRanges.Values.ToArray(),
            RobotMoves = _robotMoves.Count == 0 ? null : _robotMoves.ToArray(),
            MaterialHandoffs = _materialHandoffs.Count == 0 ? null : _materialHandoffs.ToArray(),
        };
    }

    private static RunSignalWaitDependency ArchiveWait(SignalWaitDependency edge) => new(edge.UnitId, edge.SequenceId,
        edge.WaitStepId, edge.SignalId, edge.Observed, edge.Expected, edge.WriterSequenceId, edge.WriterStepId,
        edge.TimeRemaining?.TotalSeconds, edge.TimeoutStepId);
}
