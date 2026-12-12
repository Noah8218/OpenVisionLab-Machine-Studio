using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Faults;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

internal sealed record TutorialLevelThreeFault(string RunId, long RuntimeGeneration, string UnitId,
    string SequenceId, string StepId, string SensorChannelId, SequenceExecutionError Error);

// The common tutorial session owns task order, tokens, retry, skip and subscriptions.
// Results prove a single task and carry the identifiers needed for the next one.
internal sealed record TutorialLevelThreeEvidence(string UnitId, string? ComponentId = null,
    string? SequenceId = null, string? StepId = null, string? TargetId = null, string? NextStepId = null,
    string? FailureStepId = null, string? RunId = null, TutorialLevelThreeFault? Fault = null,
    IReadOnlyList<string>? LayoutPartIds = null, string? MaterialRoute = null, string? SensorDeviceId = null);

internal sealed class TutorialLevelThreeTask
{
    private readonly MachineProjectDocument _document;
    private readonly string _layoutId;
    private readonly string _unitId;
    private readonly object _taskToken;
    private readonly HashSet<string> _startingParts;
    private readonly (string Id, SequenceStepAction Action)[][] _startingSteps;
    private readonly string[] _startingSequenceIds;
    private readonly string? _sensorComponentId;
    private readonly string? _sensorDeviceId;
    private readonly string? _sensorChannelId;

    private TutorialLevelThreeTask(int step, MachineProjectDocument document, MachineLayoutDefinition layout, string unitId, object taskToken)
    {
        Step = step;
        _document = document;
        _layoutId = layout.Id;
        _unitId = unitId;
        _taskToken = taskToken;
        _startingParts = step is 1 or 2
            ? layout.Components.Where(part => part.Kind == PartKind(step)).Select(part => part.Id).ToHashSet(StringComparer.Ordinal)
            : [];
        var sequences = step == 3 ? document.Sequences.Where(sequence => sequence.UnitId == unitId).ToArray() : [];
        _startingSequenceIds = sequences.Select(sequence => sequence.Id).ToArray();
        _startingSteps = sequences.Select(sequence => StepsOf(sequence)).ToArray();
        if (step is 4 or 5 && FirstSensor(document, layout) is { } sensor)
            (_sensorComponentId, _sensorDeviceId, _sensorChannelId) = sensor;
    }

    internal const int TaskCount = 8;
    internal int Step { get; }

    internal static TutorialLevelThreeTask? Capture(int step, MachineProjectDocument document, string unitId, object token) =>
        step is >= 1 and <= TaskCount && ActiveLayout(document) is { } layout &&
        document.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == unitId)
            ? new(step, document, layout, unitId, token)
            : null;

    internal TutorialLevelThreeEvidence? ObserveLibraryAddition(object token, MachineProjectDocument document, string componentId)
    {
        if (Step is not (1 or 2) || !Matches(token, document) || _startingParts.Contains(componentId))
            return null;
        var parts = ActiveLayout(document)!.Components.Where(part => part.Kind == PartKind(Step)).ToArray();
        var added = parts.SingleOrDefault(part => part.Id == componentId && part.UnitId == _unitId);
        return added is not null && parts.Length > _startingParts.Count
            ? new(_unitId, ComponentId: added.Id, LayoutPartIds: parts.Select(part => part.Id).ToArray(), MaterialRoute: added.MaterialRoute)
            : null;
    }

    internal TutorialLevelThreeEvidence? ObserveGeneration(object token, MachineProjectDocument document,
        IReadOnlyCollection<string> changedUnitIds, int? readinessErrors)
    {
        if (Step != 3 || !Matches(token, document) || readinessErrors != 0 || !changedUnitIds.Contains(_unitId))
            return null;

        foreach (var sequence in document.Sequences.Where(sequence => sequence.UnitId == _unitId))
        {
            int index = Array.IndexOf(_startingSequenceIds, sequence.Id);
            var branch = sequence.Steps.FirstOrDefault(step => step.Id == "auto.branch" &&
                step.Action == SequenceStepAction.BranchInspection && step.TargetId == _unitId);
            if (branch is null || string.IsNullOrEmpty(branch.NextStepId) || string.IsNullOrEmpty(branch.FailureStepId) ||
                branch.NextStepId == branch.FailureStepId ||
                !sequence.Steps.Any(step => step.Id == branch.NextStepId) || !sequence.Steps.Any(step => step.Id == branch.FailureStepId) ||
                index >= 0 && StepsOf(sequence).SequenceEqual(_startingSteps[index]))
                continue;
            return new(_unitId, SequenceId: sequence.Id, StepId: branch.Id, TargetId: branch.TargetId,
                NextStepId: branch.NextStepId, FailureStepId: branch.FailureStepId);
        }

        return null;
    }

    internal TutorialLevelThreeEvidence? ObserveQuickMode(object token, MachineProjectDocument document,
        SimulationFaultKind kind, string channelId, bool? forcedValue)
    {
        if (Step != 4 || !Matches(token, document) || kind != SimulationFaultKind.StuckDigitalInput ||
            forcedValue != false || channelId != _sensorChannelId ||
            FirstSensor(document, ActiveLayout(document)!) != (_sensorComponentId, _sensorDeviceId, _sensorChannelId))
            return null;

        return new(_unitId, ComponentId: _sensorComponentId, TargetId: channelId, SensorDeviceId: _sensorDeviceId);
    }

    // acceptedRunId comes from the accepted, non-step 1-cycle request's recorder,
    // never from the newest history row. The sequence states and forces belong to
    // that run's terminal runtime snapshot.
    internal TutorialLevelThreeEvidence? ObserveRun(object token, MachineProjectDocument document,
        string acceptedRunId, MachineRunRecord record, long runtimeGeneration,
        IReadOnlyList<SequenceExecutionSnapshot> terminalSequences, IReadOnlyList<SimulationFaultSnapshot> terminalFaults,
        TutorialLevelThreeFault? earlierFault)
    {
        if (Step is not (5 or 8) || !Matches(token, document) || string.IsNullOrWhiteSpace(acceptedRunId) ||
            record.Id != acceptedRunId || record.RecipeId != document.Id)
            return null;

        // 과제 8(사용성 평가 2026-12-03, 시안 v22): 레벨 이름대로 불량이 따로 빠지는 것을 확인한다. 정상 완료만 보던 예전 판정은
        // NG 샘플을 OK로 내보내도 레벨을 끝냈다. 이 유닛의 NG 샘플 제품이 판정 NG로 NG 배출 위치에 나가야 끝난다.
        if (Step == 8)
            return record.Outcome == "Completed" && record.Faults.Count == 0 && earlierFault?.RunId != record.Id &&
                terminalSequences.Any(sequence => sequence.UnitId == _unitId && sequence.Status == SequenceExecutionStatus.Completed) &&
                terminalSequences.All(sequence => sequence.Status != SequenceExecutionStatus.Faulted) &&
                record.Products.Any(product => product.NgSample == true && product.UnitId == _unitId && product.State == "Exited"
                    && product.Verdict == "NG" && IsNgExit(document, product))
                ? new(_unitId, RunId: record.Id)
                : null;

        if (record.Outcome != "Faulted" || record.Faults.Count == 0 || _sensorChannelId is null ||
            FirstSensor(document, ActiveLayout(document)!) != (_sensorComponentId, _sensorDeviceId, _sensorChannelId) ||
            !terminalFaults.Any(fault => fault.Kind == SimulationFaultKind.StuckDigitalInput &&
                fault.TargetId == _sensorChannelId && fault.ForcedValue == false))
            return null;

        foreach (var sequence in terminalSequences)
        {
            if (sequence.Status != SequenceExecutionStatus.Faulted || sequence.UnitId != _unitId ||
                sequence.LastError is not { Code: SequenceExecutionErrorCode.StepTimedOut, StepId: { } failedStep } error ||
                !document.Sequences.Any(authored => authored.Id == error.SequenceId && authored.UnitId == _unitId &&
                    authored.Steps.Any(step => step.Id == failedStep && step.Action == SequenceStepAction.WaitSignal &&
                        step.TargetId == _sensorChannelId && (step.Parameter?.Trim() == "1" || bool.TryParse(step.Parameter, out bool expected) && expected))))
                continue;

            var fault = new TutorialLevelThreeFault(record.Id, runtimeGeneration, _unitId, error.SequenceId, failedStep, _sensorChannelId, error);
            return new(_unitId, ComponentId: _sensorComponentId, SequenceId: error.SequenceId, StepId: failedStep,
                TargetId: _sensorChannelId, RunId: record.Id, Fault: fault, SensorDeviceId: _sensorDeviceId);
        }

        return null;
    }

    internal TutorialLevelThreeEvidence? ObserveAlarmListNavigation(object token, MachineProjectDocument document,
        TutorialLevelThreeFault? fault, string latestAcceptedRunId, long runtimeGeneration, string projectId, SequenceExecutionError error,
        bool isSequenceWorkspace, string? selectedUnitId, string? selectedSequenceId, string? selectedStepId)
    {
        if (Step != 6 || !Matches(token, document) || fault is null || !isSequenceWorkspace ||
            latestAcceptedRunId != fault.RunId || runtimeGeneration != fault.RuntimeGeneration ||
            projectId != document.Id || error != fault.Error ||
            selectedUnitId != fault.UnitId || selectedSequenceId != fault.SequenceId || selectedStepId != fault.StepId ||
            !document.Sequences.Any(sequence => sequence.Id == fault.SequenceId && sequence.UnitId == _unitId &&
                sequence.Steps.Any(step => step.Id == fault.StepId)))
            return null;

        return new(_unitId, SequenceId: fault.SequenceId, StepId: fault.StepId, TargetId: fault.SensorChannelId,
            RunId: fault.RunId, Fault: fault);
    }

    // Call only for a successful QuickClearAll receipt. Neither a zero snapshot
    // alone nor another clear path is an operator completion.
    internal TutorialLevelThreeEvidence? ObserveQuickClearAll(object token, MachineProjectDocument document,
        int pendingForcedInputCount, IReadOnlyList<SimulationFaultSnapshot> activeFaults) =>
        Step == 7 && Matches(token, document) && pendingForcedInputCount == 0 &&
        activeFaults.All(fault => fault.Kind != SimulationFaultKind.StuckDigitalInput)
            ? new(_unitId)
            : null;

    private bool Matches(object token, MachineProjectDocument document) =>
        ReferenceEquals(_taskToken, token) && ReferenceEquals(_document, document) && ActiveLayout(document)?.Id == _layoutId;

    // 배출 기록의 경로가 NG이거나, 기록된 배출 위치 부품이 NG 경로 배출 위치이면 NG 배출로 본다.
    private static bool IsNgExit(MachineProjectDocument document, RunProductRecord product) =>
        product.ExitRoute == "NG" || product.ExitPositionId is { } exitId && ActiveLayout(document)?.Components
            .Any(part => part.Id == exitId && part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG") == true;

    private static LayoutComponentKind PartKind(int step) =>
        step == 1 ? LayoutComponentKind.PneumaticCylinder : LayoutComponentKind.ExitPosition;

    private static (string Id, SequenceStepAction Action)[] StepsOf(SequenceDefinition sequence) =>
        sequence.Steps.Select(step => (step.Id, step.Action)).ToArray();

    private static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument document) =>
        document.Layouts.FirstOrDefault(layout => layout.Id == document.Simulation.ActiveLayoutId) ?? document.Layouts.FirstOrDefault();

    private static (string Component, string Device, string Channel)? FirstSensor(MachineProjectDocument document, MachineLayoutDefinition layout)
    {
        var sensor = layout.Components.FirstOrDefault(part => part.Kind == LayoutComponentKind.DigitalSensor);
        var device = sensor?.BehaviorBindingId is { } id ? document.Devices.FirstOrDefault(device => device.Id == id) : null;
        return device?.Sensor?.OutputChannelId is { Length: > 0 } channel ? (sensor!.Id, device.Id, channel) : null;
    }
}
