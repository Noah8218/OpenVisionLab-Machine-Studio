namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// Owns runtime-state reset and workpiece carrier-position initialization for a
/// deterministic machine layout.
/// </summary>
internal sealed class MachineLayoutRuntimeResetter
{
    private readonly IReadOnlyDictionary<string, LayoutComponentRuntimeState> _componentsById;
    private readonly IReadOnlyList<LayoutComponentRuntimeState> _orderedComponents;
    private readonly IReadOnlyList<WorkpieceRuntimeState> _orderedWorkpieces;
    private readonly IReadOnlyList<IDeviceRuntime> _orderedDevices;

    /// <param name="orderedDevices">장치 실행 객체. 장비 배치가 정한 순서(순서 값 오름차순)로 초기화한다.</param>
    public MachineLayoutRuntimeResetter(
        IReadOnlyDictionary<string, LayoutComponentRuntimeState> componentsById,
        IReadOnlyList<LayoutComponentRuntimeState> orderedComponents,
        IReadOnlyList<WorkpieceRuntimeState> orderedWorkpieces,
        IReadOnlyList<IDeviceRuntime> orderedDevices)
    {
        _componentsById = componentsById ?? throw new ArgumentNullException(nameof(componentsById));
        _orderedComponents = orderedComponents ?? throw new ArgumentNullException(nameof(orderedComponents));
        _orderedWorkpieces = orderedWorkpieces ?? throw new ArgumentNullException(nameof(orderedWorkpieces));
        _orderedDevices = orderedDevices ?? throw new ArgumentNullException(nameof(orderedDevices));
    }

    public void InitializeWorkpieceCarrierPositions()
    {
        foreach (var workpiece in _orderedWorkpieces)
        {
            var conveyor = (ConveyorRuntimeState)_componentsById[
                workpiece.WorkpieceConfiguration.ConveyorComponentId];
            workpiece.UpdateCarrierPosition(conveyor);
        }
    }

    /// <summary>
    /// Resets runtime states and invokes signal restoration between component
    /// pose reset and specialized device-state reset.
    /// </summary>
    public void Reset(Action resetSimulationOwnedSignals)
    {
        ArgumentNullException.ThrowIfNull(resetSimulationOwnedSignals);

        foreach (var component in _orderedComponents)
        {
            component.Reset();
        }
        InitializeWorkpieceCarrierPositions();
        resetSimulationOwnedSignals();

        foreach (var device in _orderedDevices)
        {
            device.Reset();
        }
    }
}
