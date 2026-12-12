using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Layout;

internal interface IEquipmentRuntimeFactory : IDeviceRuntimeFactory
{
    IReadOnlyList<InspectionSortRouterRuntimeConfiguration> BuildSortRouters(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors);
    IReadOnlyList<InspectionHandoffRuntimeConfiguration> BuildHandoffs(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors);
    string? AddPickPlaceParts(MachineProjectDocument project, string unitId, bool cameraAtPickPoint);
    IRobotRuntime CreateRobot(RobotRuntimeConfiguration robot, DeterministicSignalHub hub);
    IIndexTableRuntime CreateTable(IndexTableRuntimeConfiguration table, DeterministicSignalHub hub);
    LayoutComponentRuntimeState CreateRotaryStage(RotaryStageRuntimeConfiguration stage);
    PickPlaceWorkpieceRuntimeConfiguration? CompilePickPlace(PickPlaceWorkpieceDefinition? definition, IReadOnlyList<AxisConfiguration> axes,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds, ICollection<MachineProjectRuntimeCompilationError> errors);
    bool TryCreatePickPlaceWorkpiece(
        PickPlaceWorkpieceRuntimeConfiguration? configuration,
        IReadOnlyList<ServoAxisComponent> axes,
        DeterministicSignalHub signalHub,
        out IPickPlaceRuntime? workpiece,
        out string error);
    IReadOnlyList<IndexTableRuntimeConfiguration> BuildIndexTables(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors);
    IReadOnlyList<RobotRuntimeConfiguration> BuildRobots(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors);
}

internal interface IIndexTableRuntime
{
    IndexTableRuntimeConfiguration Configuration { get; }
    string? Fault { get; }
    void ApplyIndexCommand(ServoAxisComponent axis);
    void WriteFeedback(AxisSnapshot axis);
    void Reset();
}

internal interface IRobotRuntime
{
    Func<string, string?, (double X, double Y)?>? MaterialPosition { get; set; }
    string? TargetMaterialPositionId { get; }
    bool GripRequested { get; }
    bool IsMoving { get; }
    string? StartedMoveChannelId { get; }
    (double X, double Y) StartingTcp { get; }
    double TravelSeconds { get; }
    RobotRuntimeConfiguration Configuration { get; }
    double TcpX { get; }
    double TcpY { get; }
    string? HeldUnitId { get; }
    string? HeldInstanceId { get; }
    string? LastPlacedOnComponentId { get; set; }
    void Advance(double stepSeconds, out bool gripRising, out bool gripFalling);
    RobotSnapshot CaptureSnapshot();
    void Hold(string unitId, string instanceId);
    void ReleaseHeld(bool dropped = false);
    void WriteFeedback();
    void Reset();
}
