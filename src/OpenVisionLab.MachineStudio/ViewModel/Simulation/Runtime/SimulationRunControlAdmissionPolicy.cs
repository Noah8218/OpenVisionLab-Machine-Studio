using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal readonly record struct AuthoredExternalInspectionRequirement(
    string SequenceId, string StepId, string CameraId, CameraInspectionProvider Provider, bool Supported);

internal readonly record struct AuthoredAutomaticStart(
    string ProjectSessionId, long Revision, AuthoredExternalInspectionRequirement Requirement,
    bool FileDrop, string ExchangeDirectory, string? Rejection);

internal readonly record struct SimulationRunControlState(
    bool IsApplyingProject,
    bool IsValidationBusy,
    bool IsRunMode,
    bool IsRunning,
    bool RuntimeDefinitionDirty,
    bool HasAutomaticRun,
    bool AutomaticRunConfigured,
    bool AutomaticRunActive,
    bool HasEmbeddedSequence,
    bool HasAxes,
    bool HasAuthoredLayout,
    bool HasVirtualCamera,
    bool HasCycleStartInput,
    bool CycleStartActive,
    bool HasActiveFaults,
    SimulationControlOwner ControlOwner,
    SequenceExecutionStatus? ActiveSequenceStatus,
    string? ActiveSequenceId)
{
    internal string? ResetRetrySequenceId { get; init; }

    /// <summary>자동 실행이 시퀀스 알람으로 끝나 알람 정지에 머문 상태(알람 시퀀스가 남아 있고 자동 실행은 끝남).</summary>
    internal bool HasTerminalAlarm { get; init; }
    internal bool IsManualControlEntryPending { get; init; }
    internal AuthoredAutomaticStart? AuthoredAutomaticStart { get; init; }
    internal bool RequiresLineStartQualification { get; init; }

    /// <summary>
    /// True only when the user has explicitly enabled the persisted external
    /// Result mode for the automatic Sequence start.
    /// </summary>
    internal bool AutomaticExternalInspectionEnabled { get; init; }

    /// <summary>
    /// True while the automatic Sequence is paused at an external Result
    /// boundary. Run/step must not turn that wait into a mock timeout path.
    /// </summary>
    internal bool AutomaticExternalInspectionWaiting { get; init; }
}

/// <summary>
/// Owns shell-facing run-control admission decisions over an immutable state snapshot.
/// Engine commands, callbacks, serialization, and disposal remain with the workflow.
/// </summary>
internal static class SimulationRunControlAdmissionPolicy
{
    internal static bool IsNewAutomaticStart(SimulationRunControlState state) =>
        state.HasAutomaticRun && !state.AutomaticRunActive && !(state.IsRunMode && state.ControlOwner == SimulationControlOwner.Manual);

    internal static AuthoredExternalInspectionRequirement? FindAuthoredExternalRequirement(MachineProjectDocument project)
    {
        var externalCameras = project.Devices.Where(device => device.Kind == DeviceKind.Camera && device.Camera?.Inspection is
            { Mode: CameraInspectionResultMode.Block, Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D }).ToArray();
        if (externalCameras.Length == 0 || project.Simulation.AutomaticRun is not { } automatic) return null;
        var root = project.Sequences.FirstOrDefault(sequence => sequence.Id == automatic.SequenceId);
        if (root is null) return null;

        // BeginUnitRun starts all owned unit sequences when the configured root has a unit.
        var starts = root.UnitId is null ? new[] { root } : project.Sequences.Where(sequence => sequence.UnitId is not null);
        var reachable = Walk(starts.Select(sequence => (sequence, sequence.Steps.FirstOrDefault()))).ToArray();
        var triggers = reachable.Where(item => item.Step.Action == SequenceStepAction.TriggerCamera).ToArray();
        var required = reachable.FirstOrDefault(item =>
            (item.Step.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult)
            && externalCameras.Any(device => device.Id == item.Step.TargetId?.Trim()));
        if (required.Step is null) return null;

        string cameraId = required.Step.TargetId.Trim();
        var provider = externalCameras.First(device => device.Id == cameraId).Camera!.Inspection!.Provider;
        bool supported = triggers.Length == 1 && ReferenceEquals(triggers[0].Sequence, root)
            && triggers[0].Step.TargetId?.Trim() == cameraId && root.Steps.Count(step => step.Action == SequenceStepAction.TriggerCamera) == 1
            && Walk([(root, Successor(root, triggers[0].Step))], includeFailure: false).Any(item =>
                ReferenceEquals(item.Sequence, root) && item.Step.Action == SequenceStepAction.WaitVisionResult && item.Step.TargetId?.Trim() == cameraId)
            && !reachable.Any(item => (item.Step.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult)
                && item.Step.TargetId?.Trim() != cameraId && externalCameras.Any(device => device.Id == item.Step.TargetId?.Trim()));
        string stepId = supported ? triggers[0].Step.Id : required.Step.Id;
        return new(required.Sequence.Id, stepId, cameraId, provider, supported);

        IEnumerable<(SequenceDefinition Sequence, SequenceStepDefinition Step)> Walk(
            IEnumerable<(SequenceDefinition Sequence, SequenceStepDefinition? Step)> entries, bool includeFailure = true)
        {
            var pending = new Queue<(SequenceDefinition Sequence, SequenceStepDefinition? Step)>(entries);
            var visited = new HashSet<(SequenceDefinition, SequenceStepDefinition)>();
            while (pending.TryDequeue(out var entry))
            {
                if (entry.Step is not { } step || !visited.Add((entry.Sequence, step))) continue;
                var sequence = entry.Sequence;
                yield return (sequence, step);
                if (step.Action is SequenceStepAction.None or SequenceStepAction.Complete) continue;
                pending.Enqueue((sequence, Successor(sequence, step)));
                if (includeFailure)
                {
                    pending.Enqueue((sequence, Find(sequence, step.ErrorStepId)));
                    pending.Enqueue((sequence, Find(sequence, step.FailureStepId)));
                }
                if (step.Action == SequenceStepAction.CallSubsequence
                    && project.Sequences.FirstOrDefault(candidate => candidate.Id == step.TargetId?.Trim()) is { } child)
                    pending.Enqueue((child, child.Steps.FirstOrDefault()));
            }
        }

        static SequenceStepDefinition? Successor(SequenceDefinition sequence, SequenceStepDefinition step)
        {
            if (!string.IsNullOrWhiteSpace(step.NextStepId)) return Find(sequence, step.NextStepId);
            int index = sequence.Steps.IndexOf(step) + 1;
            return index < sequence.Steps.Count ? sequence.Steps[index] : null;
        }

        static SequenceStepDefinition? Find(SequenceDefinition sequence, string? id) => string.IsNullOrWhiteSpace(id)
            ? null : sequence.Steps.FirstOrDefault(step => step.Id.Trim() == id.Trim());
    }

    internal static bool CanRun(SimulationRunControlState state)
    {
        if (state.IsManualControlEntryPending || state.IsApplyingProject
            || state.IsValidationBusy
            || state.IsRunning
            || state.AutomaticExternalInspectionWaiting
            || state.ResetRetrySequenceId is not null)
        {
            return false;
        }

        if (state.RuntimeDefinitionDirty)
        {
            return state.HasAxes || state.HasEmbeddedSequence;
        }

        if (state.IsRunMode && state.ControlOwner == SimulationControlOwner.Manual)
        {
            return state.HasAuthoredLayout || state.HasAxes || state.HasVirtualCamera;
        }

        if (state.HasAutomaticRun)
        {
            return state.AutomaticRunConfigured
                && (state.AutomaticRunActive
                    || state.ActiveSequenceStatus == SequenceExecutionStatus.Ready);
        }

        if (!state.HasEmbeddedSequence)
        {
            return state.HasAxes;
        }

        return state.ActiveSequenceStatus is SequenceExecutionStatus.Ready
            or SequenceExecutionStatus.Running;
    }

    /// <summary>
    /// 알람 정지(자동 실행이 시퀀스 알람으로 끝남)이거나, 그 뒤 초기화해 재시도 대기만 남은 상태. 이때 [정지]는 그 실행을 끝내고(초기화 + 재시도 대기 해제)
    /// 새 실행(1사이클 · 설정대로 · 연속)은 같은 정리를 한 뒤 처음부터 시작한다. 실행 중 · 자동 실행 진행 중 · 수동 조작 · 외부 결과 대기에는 쓰지 않는다.
    /// </summary>
    internal static bool CanEndAlarmStop(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && !state.IsApplyingProject && !state.IsValidationBusy
        && !state.IsRunning && !state.AutomaticRunActive && !state.AutomaticExternalInspectionWaiting
        && state.ControlOwner != SimulationControlOwner.Manual && state.HasAutomaticRun && state.AutomaticRunConfigured
        && (state.HasTerminalAlarm || state.ResetRetrySequenceId is not null);

    internal static bool CanStartNewCycleAfterReset(SimulationRunControlState state, string sequenceId) =>
        !state.IsManualControlEntryPending && !state.IsApplyingProject && !state.IsValidationBusy
        && !state.IsRunning && !state.RuntimeDefinitionDirty && !state.AutomaticRunActive
        && !state.AutomaticExternalInspectionEnabled && !state.AutomaticExternalInspectionWaiting
        && !state.HasActiveFaults && state.ControlOwner == SimulationControlOwner.Definition
        && state.HasAutomaticRun && state.AutomaticRunConfigured && state.ActiveSequenceStatus == SequenceExecutionStatus.Ready
        && string.Equals(state.ResetRetrySequenceId, sequenceId, StringComparison.Ordinal);

    // 직전 자동 실행이 정상 완료된 상태(시퀀스 Completed, 자동 실행 비활성)에서는 초기화 후 시작할 수 있다.
    internal static bool CanResetAndRun(SimulationRunControlState state, bool allowStoppedRestart = false) =>
        state.HasAutomaticRun && state.AutomaticRunConfigured
            && !state.AutomaticRunActive
            && (state.ActiveSequenceStatus == SequenceExecutionStatus.Completed
                || allowStoppedRestart && state.ActiveSequenceStatus == SequenceExecutionStatus.Aborted && !state.HasActiveFaults)
            && !state.IsRunning
            && !state.AutomaticExternalInspectionWaiting
            && state.ResetRetrySequenceId is null
            && CanReset(state);

    internal static bool CanPause(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && !state.IsApplyingProject
            && !state.IsValidationBusy
            && state.IsRunMode
            && (state.IsRunning || state.AutomaticExternalInspectionWaiting);

    internal static bool CanAbortSequence(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && state.IsRunMode
            && !state.IsApplyingProject
            && !state.IsValidationBusy
            && !state.RuntimeDefinitionDirty
            && state.ActiveSequenceStatus == SequenceExecutionStatus.Running;

    internal static bool CanRetrySequence(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && state.IsRunMode
            && !state.IsApplyingProject
            && !state.IsValidationBusy
            && !state.RuntimeDefinitionDirty
            && !state.HasActiveFaults
            && ((state.ActiveSequenceStatus == SequenceExecutionStatus.Faulted
                    && state.ActiveSequenceId is not null)
                || (state.ResetRetrySequenceId is not null
                    && state.ActiveSequenceStatus == SequenceExecutionStatus.Ready));

    internal static bool CanStep(SimulationRunControlState state)
    {
        if (state.IsManualControlEntryPending || state.IsApplyingProject
            || state.IsValidationBusy
            || !state.IsRunMode
            || state.IsRunning
            || state.AutomaticExternalInspectionWaiting
            || state.RuntimeDefinitionDirty)
        {
            return false;
        }

        if (state.ControlOwner == SimulationControlOwner.Manual)
        {
            return state.HasAuthoredLayout || state.HasAxes || state.HasVirtualCamera;
        }

        if (!state.HasEmbeddedSequence)
        {
            return state.HasAxes;
        }

        if (state.HasAutomaticRun)
        {
            return state.AutomaticRunActive;
        }

        return state.ActiveSequenceStatus is SequenceExecutionStatus.Ready
            or SequenceExecutionStatus.Running;
    }

    internal static bool CanCycleStart(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && state.IsRunMode
            && !state.IsApplyingProject
            && !state.IsValidationBusy
            && !state.RuntimeDefinitionDirty
            && state.HasEmbeddedSequence
            && state.HasCycleStartInput
            && !state.CycleStartActive
            && state.ActiveSequenceStatus == SequenceExecutionStatus.Running;

    internal static bool CanReset(SimulationRunControlState state) =>
        !state.IsManualControlEntryPending && !state.IsApplyingProject
            && !state.IsValidationBusy
            && state.IsRunMode
            && !state.RuntimeDefinitionDirty;
}
