using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.Devices;

/// <summary>
/// 특수 장비 실행 등록: 검사 분류기, 검사 인계, 로봇, 회전 테이블과 픽 앤 플레이스.
/// 종류마다 장치 ID 순으로 만든다. 순서 값은 엔진 내장이던 때(0-d)와 같아서 틱 · 초기화 · 스냅숏 순서가 그대로다.
/// 모듈이 없으면(공개판) 배치에 이 장비가 있어도 실행 객체가 없어 신호 · 문 · 컨베이어를 건드리지 않는다.
/// </summary>
internal sealed class MaterialHandlingDevices : IEquipmentRuntimeFactory
{
    internal const int InspectionSortRouterOrder = 30;
    internal const int InspectionHandoffOrder = 40;

    private readonly MachineLayoutInspectionRuntimeCompiler _inspection = new();

    public IReadOnlyList<InspectionSortRouterRuntimeConfiguration> BuildSortRouters(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors) =>
        _inspection.BuildSortRouters(devices, runtimeComponents, channelKinds, errors);

    public IReadOnlyList<InspectionHandoffRuntimeConfiguration> BuildHandoffs(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors) =>
        _inspection.BuildHandoffs(devices, channelKinds, errors);

    public IEnumerable<IDeviceRuntime> Create(DeviceRuntimeFactoryContext context)
    {
        var configuration = context.Configuration;
        var signalHub = context.SignalHub;
        return configuration.InspectionSortRouters
            .Select(sorter => new InspectionSortRouterRuntimeState(sorter, signalHub))
            .OrderBy(sorter => sorter.Configuration.Id, StringComparer.Ordinal)
            .Cast<IDeviceRuntime>()
            .Concat(configuration.InspectionHandoffs
                .Select(handoff => new InspectionHandoffRuntimeState(handoff, signalHub))
                .OrderBy(handoff => handoff.Configuration.Id, StringComparer.Ordinal))
            .ToArray();
    }

    public string? AddPickPlaceParts(MachineProjectDocument project, string unitId, bool cameraAtPickPoint) =>
        RobotPickPlaceExample.TryAddParts(project, unitId, cameraAtPickPoint);

    public IRobotRuntime CreateRobot(RobotRuntimeConfiguration robot, DeterministicSignalHub hub) => new RobotRuntimeState(robot, hub);

    public IIndexTableRuntime CreateTable(IndexTableRuntimeConfiguration table, DeterministicSignalHub hub) => new IndexTableRuntimeState(table, hub);

    public LayoutComponentRuntimeState CreateRotaryStage(RotaryStageRuntimeConfiguration stage) => new RotaryStageRuntimeState(stage);

    public PickPlaceWorkpieceRuntimeConfiguration? CompilePickPlace(PickPlaceWorkpieceDefinition? definition, IReadOnlyList<AxisConfiguration> axes,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds, ICollection<MachineProjectRuntimeCompilationError> errors) =>
        new MachineProjectRuntimePickPlaceCompiler().Compile(definition, axes, channelKinds, errors);

    public bool TryCreatePickPlaceWorkpiece(
        PickPlaceWorkpieceRuntimeConfiguration? configuration,
        IReadOnlyList<ServoAxisComponent> axes,
        DeterministicSignalHub signalHub,
        out IPickPlaceRuntime? workpiece,
        out string error)
    {
        workpiece = null;
        error = string.Empty;
        if (configuration is null)
        {
            return true;
        }

        ServoAxisComponent? xAxis = axes.FirstOrDefault(axis =>
            string.Equals(axis.Id, configuration.XAxisId, StringComparison.Ordinal));
        ServoAxisComponent? yAxis = axes.FirstOrDefault(axis =>
            string.Equals(axis.Id, configuration.YAxisId, StringComparison.Ordinal));
        SignalReadResult gripper = signalHub.ReadDigitalSignal(configuration.GripperSignalId);
        if (string.IsNullOrWhiteSpace(configuration.Id) ||
            string.IsNullOrWhiteSpace(configuration.Name) ||
            xAxis is null ||
            yAxis is null ||
            ReferenceEquals(xAxis, yAxis) ||
            !gripper.IsAccepted ||
            gripper.Kind != ChannelKind.DigitalOutput ||
            !double.IsFinite(configuration.PickX) ||
            !double.IsFinite(configuration.PickY) ||
            configuration.PickX < xAxis.MinimumPosition ||
            configuration.PickX > xAxis.MaximumPosition ||
            configuration.PickY < yAxis.MinimumPosition ||
            configuration.PickY > yAxis.MaximumPosition)
        {
            error = "Pick-and-Place workpiece configuration is invalid.";
            return false;
        }

        workpiece = new DeterministicPickPlaceWorkpiece(configuration);
        return true;
    }

    public IReadOnlyList<IndexTableRuntimeConfiguration> BuildIndexTables(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyCollection<LayoutComponentRuntimeConfiguration> runtimeComponents,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var componentsById = runtimeComponents.ToDictionary(component => component.Id, StringComparer.Ordinal);
        var tables = new List<IndexTableRuntimeConfiguration>();

        foreach (DeviceDefinition device in devices
                     .Where(device => device.Kind == DeviceKind.IndexTable || device.IndexTable is not null)
                     .OrderBy(device => device.Id, StringComparer.Ordinal))
        {
            string targetId = string.IsNullOrWhiteSpace(device.Id) ? "devices.indexTable" : device.Id;
            IndexTableDefinition? definition = device.IndexTable;
            if (device.Kind != DeviceKind.IndexTable || definition is null)
            {
                AddIndexTableError(errors, targetId, "Index table settings are required and must match the IndexTable device kind.");
                continue;
            }

            if (!componentsById.TryGetValue(definition.RotaryStageComponentId ?? string.Empty, out var stage)
                || stage is not RotaryStageRuntimeConfiguration rotaryStage)
            {
                AddIndexTableError(errors, targetId, "Index table stage must identify a rotary stage in the active layout.");
                continue;
            }

            if (definition.StationCount < 2 || definition.StationCount > 36
                || !double.IsFinite(definition.Radius) || definition.Radius <= 0)
            {
                AddIndexTableError(errors, targetId, "Index table needs 2 to 36 stations and a finite positive radius.");
                continue;
            }

            if (channelKinds is null
                || !HasChannelKind(definition.IndexCommandChannelId, ChannelKind.DigitalOutput, channelKinds)
                || !HasChannelKind(definition.InPositionChannelId, ChannelKind.DigitalInput, channelKinds)
                || !HasChannelKind(definition.HomeChannelId, ChannelKind.DigitalInput, channelKinds)
                || string.Equals(definition.InPositionChannelId, definition.HomeChannelId, StringComparison.Ordinal))
            {
                AddIndexTableError(errors, targetId, "Index table requires a DigitalOutput index command and two distinct DigitalInput channels (in position, home).");
                continue;
            }

            tables.Add(new IndexTableRuntimeConfiguration(
                device.Id,
                rotaryStage.Id,
                rotaryStage.AxisId,
                definition.StationCount,
                definition.Radius,
                definition.IndexCommandChannelId,
                definition.InPositionChannelId,
                definition.HomeChannelId));
        }

        return tables;
    }

    public IReadOnlyList<RobotRuntimeConfiguration> BuildRobots(
        IEnumerable<DeviceDefinition> devices,
        IReadOnlyDictionary<string, ChannelKind>? channelKinds,
        ICollection<MachineProjectRuntimeCompilationError> errors)
    {
        var robots = new List<RobotRuntimeConfiguration>();
        foreach (DeviceDefinition device in devices
                     .Where(device => device.Robot is not null)
                     .OrderBy(device => device.Id, StringComparer.Ordinal))
        {
            string targetId = string.IsNullOrWhiteSpace(device.Id) ? "devices.robot" : device.Id;
            RobotDefinition? definition = device.Robot;
            string? problem = null;
            if (device.Kind != DeviceKind.Robot || definition is null)
            {
                problem = "Robot settings are required and must match the Robot device kind.";
            }
            else if (definition.Points is not { Count: > 0 } || definition.Points.Any(point => string.IsNullOrWhiteSpace(point.Id))
                     || definition.Points.Select(point => point.Id).Distinct(StringComparer.Ordinal).Count() != definition.Points.Count
                     || definition.Points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))
                     || !double.IsFinite(definition.Speed) || definition.Speed <= 0)
            {
                problem = "Robot needs one or more uniquely identified points with finite coordinates and a finite positive speed.";
            }
            else if (channelKinds is null
                     || definition.Points.Any(point => !HasChannelKind(point.MoveCommandChannelId, ChannelKind.DigitalOutput, channelKinds))
                     || !HasChannelKind(definition.GripCommandChannelId, ChannelKind.DigitalOutput, channelKinds)
                     || !HasChannelKind(definition.InPositionChannelId, ChannelKind.DigitalInput, channelKinds)
                     || !HasChannelKind(definition.GrippedChannelId, ChannelKind.DigitalInput, channelKinds))
            {
                problem = "Robot requires DigitalOutput move and grip commands and DigitalInput in-position and gripped channels.";
            }

            if (problem is not null)
            {
                errors.Add(Error(MachineProjectRuntimeCompilationErrorCode.RobotConfigurationInvalid, targetId, problem));
                continue;
            }

            robots.Add(new RobotRuntimeConfiguration(
                device.Id,
                definition!.Speed,
                definition.Points.Select(point => new RobotPointRuntimeConfiguration(point.Id, point.Name, point.X, point.Y, point.MoveCommandChannelId) { MaterialPositionId = point.MaterialPositionId }).ToArray(),
                definition.GripCommandChannelId,
                definition.InPositionChannelId,
                definition.GrippedChannelId));
        }

        return robots;
    }

    private static void AddIndexTableError(
        ICollection<MachineProjectRuntimeCompilationError> errors,
        string targetId,
        string message) =>
        errors.Add(Error(
            MachineProjectRuntimeCompilationErrorCode.IndexTableConfigurationInvalid,
            targetId,
            message));

    private static bool HasChannelKind(
        string channelId,
        ChannelKind expectedKind,
        IReadOnlyDictionary<string, ChannelKind> channelKinds) =>
        !string.IsNullOrWhiteSpace(channelId)
        && channelKinds.TryGetValue(channelId, out ChannelKind kind)
        && kind == expectedKind;

    private static MachineProjectRuntimeCompilationError Error(
        MachineProjectRuntimeCompilationErrorCode code,
        string? targetId,
        string message) =>
        new(code, targetId, message);
}
