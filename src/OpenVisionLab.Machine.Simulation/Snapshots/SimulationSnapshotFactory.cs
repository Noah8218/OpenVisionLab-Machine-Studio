using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Snapshots;

/// <summary>
/// Composes the current deterministic runtime sources into one immutable
/// simulation snapshot without owning runtime state.
/// </summary>
internal static class SimulationSnapshotFactory
{
    internal static SimulationSnapshot Create(SimulationSnapshotFactoryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var signals = context.SignalHub.CaptureSnapshot();
        var snapshot = new SimulationSnapshot(
            context.SimulationTime,
            context.TickIndex,
            context.RunMode,
            context.ControlOwner,
            context.TimeScale,
            context.Axes.Select(axis => axis.CreateSnapshot()),
            signals.Revision,
            signals.Signals,
            context.SequenceExecutors
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value.CaptureSnapshot()),
            context.Cameras
                .OrderBy(camera => camera.Id, StringComparer.Ordinal)
                .Select(camera => camera.CaptureSnapshot()),
            context.AutomaticRun,
            context.MachineLayout is null
                ? Array.Empty<LayoutComponentSnapshot>()
                : context.MachineLayout.CaptureSnapshots(),
            context.Extensions,
            context.PickPlaceWorkpiece is null
                ? Array.Empty<PickPlaceWorkpieceSnapshot>()
                : new[] { context.PickPlaceWorkpiece.CaptureSnapshot() },
            context.MachineLayout is null
                ? Array.Empty<LoadLockSnapshot>()
                : context.MachineLayout.CaptureLoadLockSnapshots(),
            context.MachineLayout is null
                ? Array.Empty<WaferHandlerSnapshot>()
                : context.MachineLayout.CaptureWaferHandlerSnapshots(),
            context.MachineLayout is null
                ? Array.Empty<InspectionSortRouterSnapshot>()
                : context.MachineLayout.CaptureInspectionSortRouterSnapshots(),
            context.MachineLayout is null
                ? Array.Empty<InspectionHandoffSnapshot>()
                : context.MachineLayout.CaptureInspectionHandoffSnapshots(),
            context.MachineLayout is null
                ? Array.Empty<OhtHandoffSnapshot>()
                : context.MachineLayout.CaptureOhtHandoffSnapshots(),
            context.MachineLayout is null
                ? Array.Empty<PrealignerSnapshot>()
                : context.MachineLayout.CapturePrealignerSnapshots(),
            context.SequenceDebug,
            analogSignals: signals.AnalogSignals,
            projectId: context.ProjectId,
            runtimeGeneration: context.RuntimeGeneration,
            resetRetrySequenceId: context.ResetRetrySequenceId,
            unitMaterialSlots: CaptureUnitMaterialSlots(context),
            unitMaterialExits: context.UnitMaterialFlow?.Exits,
            materialSupply: context.UnitMaterialFlow?.Supply,
            robots: context.MachineLayout?.CaptureRobotSnapshots())
        {
            TracksUnitMaterial = context.UnitMaterialFlow?.Enabled == true,
            MaterialPositions = context.UnitMaterialFlow?.CaptureMaterialPositions() ?? [],
            MaterialHandoffs = context.UnitMaterialFlow?.Handoffs ?? []
        };
        if (context.CompiledSequences is { } plans && snapshot.Sequences.Count > 1 && History.RunHistoryProviders.Current is { } history)
            snapshot.MutualSignalWaits = history.ObserveWaits(snapshot, plans,
                signalId => context.ExecutionConditions?.HasPendingOutput(signalId) == true
                    || context.MachineLayout?.HasRuntimeOutputWriter(signalId) == true
                    || context.Cameras.Any(camera => camera.StrobeLightChannelId == signalId));
        return snapshot;
    }

    private static UnitMaterialSlotSnapshot[]? CaptureUnitMaterialSlots(SimulationSnapshotFactoryContext context)
    {
        var flow = context.UnitMaterialFlow;
        // 제품 위치 편차는 장면 투영과 카메라 입력이 함께 읽는 이 스냅샷 값에서만 더한다(이중 적용 금지). 편차가 0이면 원래 좌표를 그대로 쓴다.
        double dx = flow?.CaptureOffsetX ?? 0, dz = flow?.CaptureOffsetY ?? 0;
        // 촬영 조건 Yaw는 제품의 장면 표시 회전으로만 쓴다(표시 전용). 제품이 있는 슬롯에만 넣고 0이면 객체를 그대로 둔다.
        double yaw = flow?.CaptureCondition?.Yaw ?? 0;
        return flow?.CaptureSlots().Select(slot =>
        {
            var posed = context.MachineLayout is not null && context.MachineLayout.TryGetUnitCarrierPose(slot.UnitId, slot.InstanceId, out double x, out double y)
                ? slot with { X = dx == 0 ? x : x + dx, Y = dz == 0 ? y : y + dz }
                : slot;
            return posed with
            {
                TransferStartX = dx == 0 ? posed.TransferStartX : posed.TransferStartX + dx,
                TransferStartY = dz == 0 ? posed.TransferStartY : posed.TransferStartY + dz,
                Yaw = posed.InstanceId is not null ? yaw + posed.Yaw : posed.Yaw,
                QueuedInstanceIds = flow.CaptureQueuedInstanceIds(slot.UnitId)
            };
        }).ToArray();
    }
}

internal sealed record SimulationSnapshotFactoryContext(
    TimeSpan SimulationTime,
    long TickIndex,
    SimulationRunMode RunMode,
    SimulationControlOwner ControlOwner,
    double TimeScale,
    IReadOnlyList<ServoAxisComponent> Axes,
    DeterministicSignalHub SignalHub,
    IReadOnlyDictionary<string, DeterministicSequenceExecutor> SequenceExecutors,
    IReadOnlyList<DeterministicVirtualCamera> Cameras,
    AutomaticRunSnapshot AutomaticRun,
    DeterministicMachineLayout? MachineLayout,
    IReadOnlyDictionary<string, object>? Extensions,
    IPickPlaceRuntime? PickPlaceWorkpiece,
    SequenceDebugSnapshot SequenceDebug,
    string? ProjectId = null,
    long RuntimeGeneration = 0,
    string? ResetRetrySequenceId = null,
    UnitMaterialFlowRuntime? UnitMaterialFlow = null,
    IReadOnlyDictionary<string, CompiledSequence>? CompiledSequences = null,
    IExecutionConditionPort? ExecutionConditions = null);
