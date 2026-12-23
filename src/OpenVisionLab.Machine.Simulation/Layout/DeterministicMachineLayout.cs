using System.Collections.ObjectModel;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// Evaluates axis-linked poses, command-driven actuators and conveyors,
/// transported workpieces, and digital-sensor geometry once per fixed
/// simulation tick. This type is intended to be owned by the single simulation
/// thread.
/// </summary>
public sealed class DeterministicMachineLayout
{
    private static readonly IReadOnlySet<string> NoBlockedCylinders =
        new HashSet<string>(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, VirtualCameraSnapshot> NoCameraSnapshots =
        new Dictionary<string, VirtualCameraSnapshot>(StringComparer.Ordinal);
    private readonly MachineLayoutRuntimeConfiguration _configuration;
    private readonly DeterministicSignalHub _signalHub;
    private readonly MachineLayoutSignalBindingValidator _signalBindingValidator;
    private readonly MachineLayoutRuntimeResetter _runtimeResetter;
    private readonly Dictionary<string, LayoutComponentRuntimeState> _componentsById;
    private readonly LayoutComponentRuntimeState[] _orderedComponents;
    private readonly DigitalSensorRuntimeState[] _orderedSensors;
    private readonly PneumaticCylinderRuntimeState[] _orderedCylinders;
    private readonly ConveyorRuntimeState[] _orderedConveyors;
    private readonly WorkpieceRuntimeState[] _orderedWorkpieces;
    private readonly List<WorkpieceRuntimeState> _manualSamples = [];
    private readonly List<WorkpieceRuntimeState> _unitCarriers = [];
    private readonly Dictionary<string, (string InstanceId, double StageAngle)> _tableFeedAngles = new(StringComparer.Ordinal);
    private readonly List<(string UnitId, WorkpieceRuntimeState Body, WorkpieceInspectionState Inspection)> _retainedFeedBodies = [];
    private readonly HashSet<string> _namedFeedUnits = new(StringComparer.Ordinal);

    internal bool IsOnNamedFeedBelt(string unit, string instance, string conveyor) =>
        _unitCarriers.Any(body => IsCarrierOf(body, unit, instance) && OnBelt(body, conveyor)) ||
        _retainedFeedBodies.Any(old => old.UnitId == unit && old.Body.WorkpieceInstanceId == instance && OnBelt(old.Body, conveyor));

    private bool OnBelt(WorkpieceRuntimeState body, string conveyor) =>
        body.IsPresent && body.TransferOwnerId is null && body.WorkpieceConfiguration.ConveyorComponentId == conveyor
        && (body.WorkpieceInstanceId is null || !_orderedRobots.Any(robot => robot.HeldInstanceId == body.WorkpieceInstanceId))
        && !_releasedUnitPoses.Values.Any(pose => pose.InstanceId == body.WorkpieceInstanceId)
        && !_tableBoundUnits.Values.Any(bound => bound.InstanceId == body.WorkpieceInstanceId);

    internal void ResetNamedFeedBodies()
    {
        _retainedFeedBodies.Clear();
        foreach (var unit in _namedFeedUnits)
        {
            _unitCarriers.RemoveAll(body => body.WorkpieceConfiguration.Id == "__unit-carrier-" + unit);
            _pusherContacts.Remove(unit);
        }
        _namedFeedUnits.Clear();
    }

    internal NamedInletPlacement PlaceNamedInlet(UnitMaterialPositionConfiguration inlet, string? previousId, string nextId, WorkpieceInspectionState previousInspection)
    {
        var anchor = _configuration.UnitCarrierAnchors.FirstOrDefault(a => a.UnitId == inlet.UnitId);
        if (anchor is null || anchor.IsStationaryJig || anchor.TrayPickupRobotId is not null ||
            !_componentsById.TryGetValue(anchor.ConveyorComponentId, out var primary) || primary is not ConveyorRuntimeState ||
            !_componentsById.TryGetValue(inlet.ConveyorId, out var component) || component is not ConveyorRuntimeState belt ||
            !(anchor.ConveyorComponentId == inlet.ConveyorId || anchor.UnitConveyorIds?.Contains(inlet.ConveyorId) == true))
            return NamedInletPlacement.Unavailable;

        var previous = previousId is null ? null : _unitCarriers.Find(body => IsCarrierOf(body, inlet.UnitId, previousId));
        if (previousId is not null && (previous is null || !OnBelt(previous, previous.WorkpieceConfiguration.ConveyorComponentId)))
            return NamedInletPlacement.Occupied;
        bool OccupiesInlet(WorkpieceRuntimeState body) => OnBelt(body, inlet.ConveyorId)
            && Math.Abs(body.X - inlet.X) < (body.WorkpieceConfiguration.Size.Width + inlet.Width) / 2;
        if (_unitCarriers.Any(OccupiesInlet) || _retainedFeedBodies.Any(old => OccupiesInlet(old.Body)) ||
            _orderedWorkpieces.Any(OccupiesInlet) || _manualSamples.Any(OccupiesInlet)) return NamedInletPlacement.Occupied;

        string carrierId = "__unit-carrier-" + inlet.UnitId;
        var next = new WorkpieceRuntimeState(new WorkpieceRuntimeConfiguration(carrierId, nextId, "UnitWorkpiece",
            inlet.ConveyorId, WorkpieceInspectionState.Pending, new LayoutRuntimeTransform(inlet.X, inlet.Y, belt.RotationDegrees),
            anchor.Footprint, initiallyPresent: false));
        if (!next.TryFeed(nextId)) return NamedInletPlacement.Unavailable;
        next.X = inlet.X;
        next.Y = inlet.Y;
        next.UpdateCarrierPosition(belt);
        if (previous is not null)
        {
            _unitCarriers.Remove(previous);
            _retainedFeedBodies.Add((inlet.UnitId, previous, previousInspection));
        }
        else _unitCarriers.RemoveAll(body => body.WorkpieceConfiguration.Id == carrierId);
        _pusherContacts.Remove(inlet.UnitId);
        _unitCarriers.Add(next);
        _unitCarriers.Sort((a, b) => string.CompareOrdinal(a.WorkpieceConfiguration.Id, b.WorkpieceConfiguration.Id));
        _namedFeedUnits.Add(inlet.UnitId);
        return NamedInletPlacement.Placed;
    }
    private readonly Dictionary<string, string> _stationaryJigRobots;
    // 컨베이어 · 축 지그 · 로봇 지그 기준점이 없는 고정 지그 유닛의 제품은 몸체(_unitCarriers) 없이 FixedUnitProductPositions 자리에만 있다.
    // 센서 감지와 로봇 집기는 몸체 목록만 보므로, 이 제품을 따로 넣어 주지 않으면 설정한 자리에 센서 · 픽 위치를 맞춰도 반응하지 않는다.
    private string[] _bodilessFixedUnitIds = [];
    private readonly Dictionary<string, string> _fixedProductInstances = new(StringComparer.Ordinal);

    private bool IsBodilessFixedProduct(string? unitId, string? instanceId) =>
        unitId is not null && instanceId is not null && _fixedProductInstances.TryGetValue(unitId, out var occupant) && occupant == instanceId;
    private readonly Dictionary<string, (double Progress, string? InstanceId)> _pusherProgress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string InstanceId, string DeviceId, string ExitId)> _pusherContacts = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, AxisSnapshot> _materialAxes = new Dictionary<string, AxisSnapshot>();

    internal Func<CaptureConditionValues?>? MaterialCaptureCondition { get; set; }
    internal Func<string, (double X, double Y, double Rotation)>? MaterialPlacement { get; set; }

    internal bool HasPusherContact(string unitId, string instanceId, string deviceId, string exitId) =>
        _pusherContacts.GetValueOrDefault(unitId) == (instanceId, deviceId, exitId);
    private readonly IDeviceRuntime[] _deviceRuntimes;
    private readonly DeviceTickContext _deviceTickContext;
    private readonly IIndexTableRuntime[] _orderedIndexTables;
    private readonly IRobotRuntime[] _orderedRobots;
    private readonly Dictionary<string, UnitCarrierAnchorRuntimeConfiguration> _tableTrayAnchors;
    // Unit product left by a robot's gripper release; valid while the unit slot still holds the same product instance.
    private readonly Dictionary<string, (string InstanceId, double X, double Y, bool NormalPlacement)> _releasedUnitPoses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (UnitMaterialPositionConfiguration Position, string UnitId, string InstanceId, double X, double Y)> _bufferProducts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _releasedByRobot = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string InstanceId, double X, double Y)> _materialFeedPoses = new(StringComparer.Ordinal);
    internal Func<string, string?, (double X, double Y)?>? ResolveMaterialPosition { get; set; }
    internal Func<string, string?, double, double, bool>? CanReleaseMaterial { get; set; }
    internal Func<string, string?, string, bool>? CanPickBufferHead { get; set; }
    internal Action<string, string, string>? MaterialPicked { get; set; }
    internal Func<IReadOnlyList<MaterialPositionSnapshot>>? MaterialPositions { get; set; }
    internal string? MaterialRobot(string instanceId) => _orderedRobots.FirstOrDefault(robot => robot.HeldInstanceId == instanceId)?.Configuration.DeviceId
        ?? _releasedByRobot.GetValueOrDefault(instanceId);

    internal string? RobotMoveProduct(string signalId) => _orderedRobots.FirstOrDefault(robot =>
        robot.Configuration.Points.Any(point => point.MoveCommandChannelId == signalId))?.HeldInstanceId;

    internal void ResetMaterialBodies()
    {
        _bufferProducts.Clear();
        _materialFeedPoses.Clear();
        _releasedUnitPoses.Clear();
        _releasedByRobot.Clear();
    }

    internal void PlaceMaterialBody(string unitId, string instanceId, double x, double y)
    {
        if (_configuration.UnitCarrierAnchors.Any(anchor => anchor.UnitId == unitId && anchor.IsMovingJig)) return;
        _materialFeedPoses[unitId] = (instanceId, x, y);
    }

    internal bool IsReleasedProduct(string unitId, string instanceId) =>
        !_orderedRobots.Any(robot => robot.HeldInstanceId == instanceId)
        && _releasedUnitPoses.TryGetValue(unitId, out var released) && released.InstanceId == instanceId && released.NormalPlacement;

    internal bool IsDroppedProduct(string unitId, string instanceId) => _releasedUnitPoses.TryGetValue(unitId, out var pose)
        && pose.InstanceId == instanceId && !pose.NormalPlacement;

    internal bool StoreBufferBody(UnitMaterialPositionConfiguration position, string instanceId, double cellX, double cellY)
    {
        var placement = MaterialPlacement?.Invoke(instanceId) ?? default;
        if (_bufferProducts.ContainsKey(instanceId) || !IsReleasedProduct(position.UnitId, instanceId)
            || !TryGetUnitCarrierPose(position.UnitId, instanceId, out double x, out double y)
            || Math.Abs(x + placement.X - cellX) > position.Width / 2 || Math.Abs(y + placement.Y - cellY) > position.Height / 2) return false;
        _bufferProducts[instanceId] = (position, position.UnitId, instanceId, x, y);
        _releasedUnitPoses.Remove(position.UnitId);
        return true;
    }

    internal bool ReceiveBufferBody(UnitMaterialPositionConfiguration position, string instanceId, string destinationUnitId)
    {
        if (!_bufferProducts.TryGetValue(instanceId, out var buffered) || buffered.Position.Id != position.Id) return false;
        if (IsDroppedProduct(buffered.UnitId, instanceId)) return false;
        var holder = _orderedRobots.FirstOrDefault(robot => robot.HeldInstanceId == instanceId);
        if (holder is null && position.Slots?.ReceivingRobotId is { } receiverId)
        {
            var receiver = _orderedRobots.FirstOrDefault(robot => robot.Configuration.DeviceId == receiverId && robot.Configuration.UnitId == destinationUnitId);
            var point = receiver?.Configuration.Points.FirstOrDefault(point => point.MaterialPositionId == position.Id);
            if (receiver is null || point is null || receiver.HeldInstanceId is not null) return false;
            _signalHub.SetDigitalOutput(point.MoveCommandChannelId, true, SignalWriteOwner.EmbeddedSequence);
            var snapshot = receiver.CaptureSnapshot();
            if (!snapshot.IsMoving && Math.Abs(receiver.TcpX - buffered.X) < 0.01 && Math.Abs(receiver.TcpY - buffered.Y) < 0.01)
                _signalHub.SetDigitalOutput(receiver.Configuration.GripCommandChannelId, true, SignalWriteOwner.EmbeddedSequence);
        }
        if (holder is null) return false;
        if (holder.Configuration.UnitId != destinationUnitId || _releasedByRobot.GetValueOrDefault(instanceId) == holder.Configuration.DeviceId) return false;
        foreach (var point in holder.Configuration.Points.Where(point => point.MaterialPositionId == position.Id))
            _signalHub.SetDigitalOutput(point.MoveCommandChannelId, false, SignalWriteOwner.EmbeddedSequence);
        holder.Hold(destinationUnitId, instanceId);
        _bufferProducts.Remove(instanceId);
        _releasedByRobot.Remove(instanceId);
        return true;
    }
    // Unit product a robot released on a rotary table disc; it turns with the table: pose = stage center + Radius x (cos, sin)(stage angle + AngleOffsetRadians).
    private readonly Dictionary<string, (string InstanceId, IIndexTableRuntime Table, double Radius, double AngleOffsetRadians)> _tableBoundUnits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ICylinderGate> _loadLocksByDoorId;
    private readonly Dictionary<string, IConveyorGate> _ohtHandoffsByConveyorId;

    public DeterministicMachineLayout(
        MachineLayoutRuntimeConfiguration configuration,
        DeterministicSignalHub signalHub)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _signalHub = signalHub ?? throw new ArgumentNullException(nameof(signalHub));
        if (DeviceRuntimes.RequiresTransferModule(configuration))
        {
            throw new ArgumentException("This layout requires the equipment transfer module.", nameof(configuration));
        }
        _signalBindingValidator = new MachineLayoutSignalBindingValidator(_signalHub);

        _orderedComponents = configuration.Components
            .Select(CreateState)
            .OrderBy(component => component.Configuration.Id, StringComparer.Ordinal)
            .ToArray();
        _componentsById = _orderedComponents.ToDictionary(
            component => component.Configuration.Id,
            StringComparer.Ordinal);
        _orderedSensors = _orderedComponents
            .OfType<DigitalSensorRuntimeState>()
            .OrderBy(sensor => sensor.Configuration.Id, StringComparer.Ordinal)
            .ToArray();
        _orderedCylinders = _orderedComponents
            .OfType<PneumaticCylinderRuntimeState>()
            .OrderBy(cylinder => cylinder.Configuration.Id, StringComparer.Ordinal)
            .ToArray();
        _orderedConveyors = _orderedComponents
            .OfType<ConveyorRuntimeState>()
            .OrderBy(conveyor => conveyor.Configuration.Id, StringComparer.Ordinal)
            .ToArray();
        _orderedWorkpieces = _orderedComponents
            .OfType<WorkpieceRuntimeState>()
            .OrderBy(workpiece => workpiece.Configuration.Id, StringComparer.Ordinal)
            .ToArray();
        // 0-d: 장치 실행 객체는 등록된 공장(내장 → 모듈)이 만든다. 순서 값으로 안정 정렬해 틱 · 초기화 순서를 고정한다.
        _deviceRuntimes = DeviceRuntimes.Factories
            .SelectMany(factory => factory.Create(new DeviceRuntimeFactoryContext(configuration, signalHub, id => _componentsById[id])))
            .OrderBy(device => device.Order)
            .ToArray();
        _deviceTickContext = new DeviceTickContext(this);
        var equipment = DeviceRuntimes.Equipment;
        _orderedIndexTables = equipment is null ? [] : configuration.IndexTables
            .Select(table => equipment.CreateTable(table, signalHub))
            .ToArray();
        _tableTrayAnchors = configuration.UnitCarrierAnchors.Where(anchor => anchor.TrayPickupRobotId is not null)
            .ToDictionary(anchor => anchor.UnitId, StringComparer.Ordinal);
        _bodilessFixedUnitIds = configuration.FixedUnitProductPositions.Keys
            .Where(unitId => configuration.UnitCarrierAnchors.All(anchor => anchor.UnitId != unitId)).OrderBy(unitId => unitId, StringComparer.Ordinal).ToArray();
        _stationaryJigRobots = configuration.UnitCarrierAnchors.Where(anchor => anchor.IsStationaryJig)
            .ToDictionary(anchor => anchor.UnitId, anchor => anchor.ConveyorComponentId, StringComparer.Ordinal);
        _orderedRobots = equipment is null ? [] : configuration.Robots
            .Select(robot => equipment.CreateRobot(robot, signalHub))
            .ToArray();
        _loadLocksByDoorId = _deviceRuntimes.OfType<ICylinderGate>()
            .SelectMany(gate => gate.GatedCylinderIds.Select(id => (Id: id, Gate: gate)))
            .ToDictionary(item => item.Id, item => item.Gate, StringComparer.Ordinal);
        _ohtHandoffsByConveyorId = _deviceRuntimes.OfType<IConveyorGate>().ToDictionary(
            handoff => handoff.ConveyorComponentId,
            StringComparer.Ordinal);

        _runtimeResetter = new MachineLayoutRuntimeResetter(
            _componentsById,
            _orderedComponents,
            _orderedWorkpieces,
            _deviceRuntimes);
        _runtimeResetter.InitializeWorkpieceCarrierPositions();
        _signalBindingValidator.Validate(
            _orderedSensors,
            _orderedCylinders,
            _orderedConveyors,
            _deviceRuntimes);
        PublishPressureReadiness();
    }

    public string Id => _configuration.Id;
    public string Name => _configuration.Name;
    internal bool TrySetManualSample(double x, double y, bool clear, string instanceId)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || _orderedWorkpieces.Length == 0
            || _orderedWorkpieces.Any(workpiece => workpiece.TransferOwnerId is not null)) return false;
        if (clear)
        {
            foreach (var workpiece in _orderedWorkpieces.Where(workpiece => workpiece.IsPresent)) workpiece.TryEject();
            _manualSamples.Clear();
            return true;
        }
        if (string.IsNullOrWhiteSpace(instanceId) || _manualSamples.Any(sample => sample.WorkpieceInstanceId == instanceId)) return false;
        var model = _orderedWorkpieces[0].WorkpieceConfiguration;
        var sample = new WorkpieceRuntimeState(new WorkpieceRuntimeConfiguration("__manual-sample-" + instanceId, model.Name, model.Type,
            model.ConveyorComponentId, model.InspectionState, model.BaseTransform, model.Size, initiallyPresent: false));
        if (!sample.TryFeed(instanceId)) return false;
        sample.X = x;
        sample.Y = y;
        sample.UpdateCarrierPosition((ConveyorRuntimeState)_componentsById[model.ConveyorComponentId]);
        _manualSamples.Add(sample);
        return true;
    }

    /// <summary>Creates, keeps or removes the runtime body of each unit slot product before the layout tick.</summary>
    internal void SyncUnitCarriers(IReadOnlyDictionary<string, string>? occupiedInstanceIdsByUnitId)
    {
        _fixedProductInstances.Clear();
        foreach (var unitId in _bodilessFixedUnitIds)
        {
            if (occupiedInstanceIdsByUnitId is not null && occupiedInstanceIdsByUnitId.TryGetValue(unitId, out var occupant)) _fixedProductInstances[unitId] = occupant;
        }

        foreach (var anchor in _configuration.UnitCarrierAnchors)
        {
            string carrierId = "__unit-carrier-" + anchor.UnitId;
            string? wanted = null;
            occupiedInstanceIdsByUnitId?.TryGetValue(anchor.UnitId, out wanted);
            var carrier = _unitCarriers.Find(candidate => candidate.WorkpieceConfiguration.Id == carrierId);
            if (carrier is not null && carrier.WorkpieceInstanceId != wanted)
            {
                _unitCarriers.Remove(carrier);
                _tableFeedAngles.Remove(anchor.UnitId);
                _pusherContacts.Remove(anchor.UnitId);
                if (anchor.TrayPickupRobotId is not null)
                {
                    _releasedUnitPoses.Remove(anchor.UnitId);
                    _tableBoundUnits.Remove(anchor.UnitId);
                }
                carrier = null;
            }

            if (wanted is null || carrier is not null) continue;
            // A table unit's anchor names the rotary stage instead of a conveyor; its body follows the table pose each tick.
            var conveyor = anchor.IsStationaryJig ? null : _componentsById[anchor.ConveyorComponentId] as ConveyorRuntimeState;
            carrier = new WorkpieceRuntimeState(new WorkpieceRuntimeConfiguration(carrierId, wanted, "UnitWorkpiece", anchor.ConveyorComponentId,
                WorkpieceInspectionState.Pending, new LayoutRuntimeTransform(anchor.X, anchor.Y, conveyor?.RotationDegrees ?? 0),
                anchor.Footprint, initiallyPresent: false));
            if (!carrier.TryFeed(wanted)) continue;
            carrier.X = anchor.X;
            carrier.Y = anchor.Y;
            if (conveyor is not null) carrier.UpdateCarrierPosition(conveyor);
            else if (!anchor.IsStationaryJig && anchor.TrayPickupRobotId is null)
            {
                if (_orderedIndexTables.FirstOrDefault(table => table.Configuration.RotaryStageComponentId == anchor.ConveyorComponentId) is { } table)
                    _tableFeedAngles[anchor.UnitId] = (wanted, _componentsById[table.Configuration.RotaryStageComponentId].RotationDegrees);
                PlaceOnStage(carrier);
            }
            _unitCarriers.Add(carrier);
            _unitCarriers.Sort((left, right) => string.CompareOrdinal(left.WorkpieceConfiguration.Id, right.WorkpieceConfiguration.Id));
        }
    }

    /// <summary>signalId가 인덱스 테이블의 위치 도달 입력이고 그 테이블이 축 알람 · 인덱스 거부 · 칸 사이 정지로 칸에 설 수 없으면 원인 문구, 아니면 null.</summary>
    internal string? IndexTableFault(string signalId) =>
        _orderedIndexTables.FirstOrDefault(table => table.Configuration.InPositionChannelId == signalId)?.Fault;

    /// <summary>Reads the current pose of one unit slot product's runtime body while a snapshot is composed on the simulation thread.</summary>
    internal bool TryGetUnitCarrierPose(string unitId, string? instanceId, out double x, out double y)
    {
        if (instanceId is not null)
        {
            var holder = _orderedRobots.FirstOrDefault(robot => robot.HeldUnitId == unitId && robot.HeldInstanceId == instanceId);
            if (holder is not null)
            {
                x = holder.TcpX;
                y = holder.TcpY;
                return true;
            }
            if (_releasedUnitPoses.TryGetValue(unitId, out var dropped) && dropped.InstanceId == instanceId && !dropped.NormalPlacement)
            {
                (x, y) = (dropped.X, dropped.Y);
                return true;
            }
            if (_bufferProducts.TryGetValue(instanceId, out var buffered))
            {
                x = buffered.X;
                y = buffered.Y;
                return true;
            }

            if (TryGetTableBoundPose(unitId, instanceId, out x, out y)) return true;

            if (_releasedUnitPoses.TryGetValue(unitId, out var released) && released.InstanceId == instanceId)
            {
                x = released.X;
                y = released.Y;
                return true;
            }
            if (_materialFeedPoses.TryGetValue(unitId, out var feedPose) && feedPose.InstanceId == instanceId)
            {
                x = feedPose.X;
                y = feedPose.Y;
                return true;
            }
        }

        // shortcut: one product per unit slot, so a table carries one product at a time; upgrade when unit slots hold several products.
        var table = instanceId is null || _tableTrayAnchors.ContainsKey(unitId)
            ? null : _orderedIndexTables.FirstOrDefault(candidate => candidate.Configuration.FeedUnitIds?.Contains(unitId) == true);
        if (table is not null)
        {
            (x, y) = TablePose(table, unitId, instanceId);
            return true;
        }

        var carrier = instanceId is null ? null : _unitCarriers.Find(candidate => candidate.WorkpieceConfiguration.Id == "__unit-carrier-" + unitId && candidate.WorkpieceInstanceId == instanceId);
        if (carrier is null && instanceId is not null && _configuration.FixedUnitProductPositions.TryGetValue(unitId, out var fixedProduct))
        {
            (x, y) = fixedProduct;
            return true;
        }
        x = carrier?.X ?? 0;
        y = carrier?.Y ?? 0;
        return carrier is not null;
    }

    private bool TryGetTableBoundPose(string unitId, string instanceId, out double x, out double y)
    {
        if (_tableBoundUnits.TryGetValue(unitId, out var bound) && bound.InstanceId == instanceId)
        {
            var stage = _componentsById[bound.Table.Configuration.RotaryStageComponentId];
            double radians = stage.RotationDegrees * Math.PI / 180d + bound.AngleOffsetRadians;
            x = stage.X + bound.Radius * Math.Cos(radians);
            y = stage.Y + bound.Radius * Math.Sin(radians);
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>Binds a product released inside a rotary table disc to that table; the disc = table radius + 40 mm margin (IndexTableDefinition.DiscMarginMm), so the first table in id order that contains the point wins.</summary>
    private bool TryBindToTable(string unitId, string instanceId, double x, double y, out string? placedOnComponentId)
    {
        placedOnComponentId = null;
        _tableTrayAnchors.TryGetValue(unitId, out var tray);
        foreach (var table in _orderedIndexTables)
        {
            if (tray is not null && table.Configuration.RotaryStageComponentId != tray.ConveyorComponentId) continue;
            var stage = _componentsById[table.Configuration.RotaryStageComponentId];
            double dx = x - stage.X, dy = y - stage.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance > table.Configuration.Radius + IndexTableDefinition.DiscMarginMm) continue;
            _tableBoundUnits[unitId] = (instanceId, table, distance, Math.Atan2(dy, dx) - stage.RotationDegrees * Math.PI / 180d);
            placedOnComponentId = table.Configuration.RotaryStageComponentId;
            return true;
        }

        return false;
    }

    /// <summary>A newly supplied unit product starts at the feed position and follows table rotation relative to its own load angle.</summary>
    private (double X, double Y) TablePose(IIndexTableRuntime table, string unitId, string? instanceId)
    {
        var stage = _componentsById[table.Configuration.RotaryStageComponentId];
        var feed = _configuration.UnitCarrierAnchors.FirstOrDefault(anchor => anchor.UnitId == unitId);
        double feedRadians = feed is null ? 0 : Math.Atan2(feed.Y - stage.Configuration.BaseTransform.Y, feed.X - stage.Configuration.BaseTransform.X);
        double rotation = _tableFeedAngles.TryGetValue(unitId, out var loaded) && loaded.InstanceId == instanceId ? stage.RotationDegrees - loaded.StageAngle : 0;
        double radians = rotation * Math.PI / 180d + feedRadians;
        return (stage.X + table.Configuration.Radius * Math.Cos(radians), stage.Y + table.Configuration.Radius * Math.Sin(radians));
    }

    private void PlaceOnStage(WorkpieceRuntimeState carrier)
    {
        if (carrier.WorkpieceConfiguration.Id.StartsWith("__unit-carrier-", StringComparison.Ordinal)
            && _pusherContacts.TryGetValue(carrier.WorkpieceConfiguration.Id["__unit-carrier-".Length..], out var pushed)
            && pushed.InstanceId == carrier.WorkpieceInstanceId) return;
        if (_componentsById[carrier.WorkpieceConfiguration.ConveyorComponentId] is LinearStageRuntimeState stage)
        {
            var rest = carrier.WorkpieceConfiguration.BaseTransform;
            carrier.X = rest.X + stage.X - stage.Configuration.BaseTransform.X;
            carrier.Y = rest.Y + stage.Y - stage.Configuration.BaseTransform.Y;
            return;
        }
        string unitId = carrier.WorkpieceConfiguration.Id["__unit-carrier-".Length..];
        if (_tableTrayAnchors.ContainsKey(unitId))
        {
            if (TryGetUnitCarrierPose(unitId, carrier.WorkpieceInstanceId, out double x, out double y))
                (carrier.X, carrier.Y) = (x, y);
            return;
        }

        var table = _orderedIndexTables.First(candidate => candidate.Configuration.RotaryStageComponentId == carrier.WorkpieceConfiguration.ConveyorComponentId);
        (carrier.X, carrier.Y) = TablePose(table, unitId, carrier.WorkpieceInstanceId);
    }

    public bool ContainsCylinder(string? componentId) =>
        !string.IsNullOrWhiteSpace(componentId)
        && _componentsById.TryGetValue(componentId, out LayoutComponentRuntimeState? component)
        && component is PneumaticCylinderRuntimeState;

    public bool TryGetDigitalSensorOutputChannelId(string? componentId, out string? channelId)
    {
        if (!string.IsNullOrWhiteSpace(componentId)
            && _componentsById.TryGetValue(componentId, out LayoutComponentRuntimeState? component)
            && component is DigitalSensorRuntimeState sensor)
        {
            channelId = sensor.SensorConfiguration.OutputChannelId;
            return true;
        }

        channelId = null;
        return false;
    }

    public bool TryGetCylinderCommandChannelId(string? componentId, out string? channelId)
    {
        if (!string.IsNullOrWhiteSpace(componentId)
            && _componentsById.TryGetValue(componentId, out LayoutComponentRuntimeState? component)
            && component is PneumaticCylinderRuntimeState cylinder)
        {
            channelId = cylinder.CylinderConfiguration.ExtendCommandChannelId;
            return true;
        }

        channelId = null;
        return false;
    }

    public bool TryGetConveyorCommandChannelIds(
        string? componentId,
        out string? runChannelId,
        out string? reverseChannelId)
    {
        if (!string.IsNullOrWhiteSpace(componentId)
            && _componentsById.TryGetValue(componentId, out LayoutComponentRuntimeState? component)
            && component is ConveyorRuntimeState conveyor)
        {
            runChannelId = conveyor.ConveyorConfiguration.RunCommandChannelId;
            reverseChannelId = conveyor.ConveyorConfiguration.ReverseCommandChannelId;
            return true;
        }

        runChannelId = null;
        reverseChannelId = null;
        return false;
    }

    /// <summary>
    /// Advances layout state by one fixed tick. Axis lookups and all returned
    /// component/transition ordering use exact ordinal identifiers.
    /// </summary>
    public MachineLayoutTickResult Tick(
        IReadOnlyDictionary<string, AxisSnapshot> axisSnapshots) =>
        Tick(axisSnapshots, NoBlockedCylinders, NoCameraSnapshots);

    public MachineLayoutTickResult Tick(
        IReadOnlyDictionary<string, AxisSnapshot> axisSnapshots,
        IReadOnlySet<string> blockedCylinderIds) =>
        Tick(axisSnapshots, blockedCylinderIds, NoCameraSnapshots);

    public MachineLayoutTickResult Tick(
        IReadOnlyDictionary<string, AxisSnapshot> axisSnapshots,
        IReadOnlySet<string> blockedCylinderIds,
        IReadOnlyDictionary<string, VirtualCameraSnapshot> cameraSnapshots) =>
        Tick(axisSnapshots, blockedCylinderIds, cameraSnapshots, null);

    /// <param name="lostExtendedSensorCylinderIds">Cylinders whose extended sensor stays OFF while motion is unchanged.</param>
    public MachineLayoutTickResult Tick(
        IReadOnlyDictionary<string, AxisSnapshot> axisSnapshots,
        IReadOnlySet<string> blockedCylinderIds,
        IReadOnlyDictionary<string, VirtualCameraSnapshot> cameraSnapshots,
        IReadOnlySet<string>? lostExtendedSensorCylinderIds)
    {
        ArgumentNullException.ThrowIfNull(axisSnapshots);
        ArgumentNullException.ThrowIfNull(blockedCylinderIds);
        ArgumentNullException.ThrowIfNull(cameraSnapshots);

        UpdateStagePositions(axisSnapshots);
        _materialAxes = axisSnapshots;
        _deviceTickContext.Begin(axisSnapshots, cameraSnapshots);
        TickDevices(DeviceTickPhase.BeforeCylinders);
        var cylinderTransitions = EvaluateCylinders(blockedCylinderIds, lostExtendedSensorCylinderIds);
        TickDevices(DeviceTickPhase.AfterCylinders);
        var conveyorTransitions = EvaluateConveyorsAndWorkpieces();
        ApplyMaterialPushers();
        var sensorTransitions = EvaluateSensors();
        PublishPressureReadiness();
        TickDevices(DeviceTickPhase.AfterSensors);
        foreach (var table in _orderedIndexTables)
        {
            table.WriteFeedback(axisSnapshots[table.Configuration.AxisId]);
        }

        return new MachineLayoutTickResult(
            CaptureSnapshotsCore(),
            sensorTransitions,
            cylinderTransitions.StateTransitions,
            cylinderTransitions.FeedbackTransitions,
            conveyorTransitions,
            CaptureLoadLockSnapshotsCore(),
            CaptureWaferHandlerSnapshotsCore(),
            CaptureInspectionSortRouterSnapshotsCore(),
            CaptureInspectionHandoffSnapshotsCore(),
            CaptureOhtHandoffSnapshotsCore(),
            CapturePrealignerSnapshotsCore());
    }

    internal void PublishPressureReadiness(string? inputChannelId = null)
    {
        foreach (var input in _configuration.PressureInputs)
        {
            if (inputChannelId is null || input.InputChannelId == inputChannelId) input.Publish(_signalHub);
        }
    }

    /// <summary>
    /// Restores component poses and actuator state, clears sensor delay
    /// history, and restores simulation-owned feedback to reset values.
    /// </summary>
    public void Reset()
    {
        ResetMaterialBodies();
        _manualSamples.Clear();
        _unitCarriers.Clear();
        _tableFeedAngles.Clear();
        _retainedFeedBodies.Clear();
        _namedFeedUnits.Clear();
        _pusherProgress.Clear();
        _pusherContacts.Clear();
        _fixedProductInstances.Clear();
        _releasedUnitPoses.Clear();
        _tableBoundUnits.Clear();
        _runtimeResetter.Reset(ResetSimulationOwnedSignals);
        PublishPressureReadiness();
        foreach (var table in _orderedIndexTables)
        {
            table.Reset();
        }

        foreach (var robot in _orderedRobots)
        {
            robot.Reset();
        }
    }

    /// <summary>
    /// Advances each robot by one fixed step: move edges, TCP travel, gripping or releasing a unit product, then feedback.
    /// Runs after <see cref="SyncUnitCarriers"/> and before <see cref="Tick(IReadOnlyDictionary{string, AxisSnapshot}, IReadOnlySet{string}, IReadOnlyDictionary{string, VirtualCameraSnapshot})"/>.
    /// </summary>
    internal void AdvanceRobots(double stepSeconds, IExecutionConditionPort? executionConditions = null)
    {
        const double GripRadius = 60;
        foreach (var robot in _orderedRobots)
        {
            robot.MaterialPosition = ResolveMaterialPosition;
            robot.Advance(stepSeconds, out bool gripRising, out bool gripFalling);
            if (gripRising || gripFalling) executionConditions?.ClearRobotPickupFeedback(robot);
            if (robot.HeldInstanceId is not null && !_unitCarriers.Any(carrier => IsCarrierOf(carrier, robot.HeldUnitId!, robot.HeldInstanceId))
                && !IsBodilessFixedProduct(robot.HeldUnitId, robot.HeldInstanceId)
                && !_bufferProducts.ContainsKey(robot.HeldInstanceId))
            {
                robot.ReleaseHeld();
            }

            if (executionConditions?.EvaluateRobotCarry(robot) is { } drop)
            {
                string unitId = robot.HeldUnitId!;
                string instanceId = robot.HeldInstanceId!;
                _releasedByRobot.Remove(instanceId);
                _materialFeedPoses.Remove(unitId);
                _tableBoundUnits.Remove(unitId);
                _releasedUnitPoses[unitId] = (instanceId, drop.X, drop.Y, false);
                robot.ReleaseHeld(dropped: true);
                robot.WriteFeedback();
                executionConditions.RecordRobotCarryDrop(drop.Decision, robot, instanceId, (drop.X, drop.Y));
                continue;
            }

            if (!robot.GripRequested && robot.HeldInstanceId is not null
                && (robot.TargetMaterialPositionId is not { } targetPosition
                    || CanReleaseMaterial?.Invoke(targetPosition, robot.Configuration.UnitId, robot.TcpX, robot.TcpY) != false))
            {
                _releasedByRobot[robot.HeldInstanceId] = robot.Configuration.DeviceId;
                _materialFeedPoses.Remove(robot.HeldUnitId!);
                _tableBoundUnits.Remove(robot.HeldUnitId!);
                string? placedOnComponentId;
                if (!TryRebindCarrierToConveyor(robot.HeldUnitId!, robot.HeldInstanceId, robot.TcpX, robot.TcpY, out placedOnComponentId)
                    && !TryBindToTable(robot.HeldUnitId!, robot.HeldInstanceId, robot.TcpX, robot.TcpY, out placedOnComponentId))
                {
                    _releasedUnitPoses[robot.HeldUnitId!] = (robot.HeldInstanceId, robot.TcpX, robot.TcpY, true);
                }

                robot.LastPlacedOnComponentId = placedOnComponentId;

                robot.ReleaseHeld();
            }
            else if (gripRising && robot.HeldInstanceId is null)
            {
                string? pickedUnitId = null;
                string? pickedInstanceId = null;
                double nearest = GripRadius;
                foreach (var carrier in _unitCarriers)
                {
                    string unitId = carrier.WorkpieceConfiguration.Id["__unit-carrier-".Length..];
                    string instanceId = carrier.WorkpieceInstanceId!;
                    if (_stationaryJigRobots.TryGetValue(unitId, out var assignedRobot) && robot.Configuration.ComponentId != assignedRobot)
                        continue;
                    if (_tableTrayAnchors.TryGetValue(unitId, out var tray) && robot.Configuration.ComponentId != tray.TrayPickupRobotId
                        && !_tableBoundUnits.ContainsKey(unitId) && !_releasedUnitPoses.ContainsKey(unitId))
                        continue;
                    if (_orderedRobots.Any(other => other.HeldUnitId == unitId && other.HeldInstanceId == instanceId))
                    {
                        continue;
                    }

                    double x, y;
                    if (!TryGetTableBoundPose(unitId, instanceId, out x, out y))
                    {
                        TryGetUnitCarrierPose(unitId, instanceId, out x, out y);
                    }

                    var placement = MaterialPlacement?.Invoke(instanceId) ?? default;
                    double dx = x + placement.X - robot.TcpX, dy = y + placement.Y - robot.TcpY;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance <= nearest)
                    {
                        nearest = distance;
                        pickedUnitId = unitId;
                        pickedInstanceId = instanceId;
                    }
                }

                foreach (var unitId in _bodilessFixedUnitIds)
                {
                    if (!_fixedProductInstances.TryGetValue(unitId, out var instanceId)
                        || _orderedRobots.Any(other => other.HeldUnitId == unitId && other.HeldInstanceId == instanceId)
                        || !TryGetUnitCarrierPose(unitId, instanceId, out double x, out double y)) continue;
                    var placement = MaterialPlacement?.Invoke(instanceId) ?? default;
                    double dx = x + placement.X - robot.TcpX, dy = y + placement.Y - robot.TcpY;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance <= nearest)
                    {
                        nearest = distance;
                        pickedUnitId = unitId;
                        pickedInstanceId = instanceId;
                    }
                }

                foreach (var buffered in _bufferProducts.Values)
                {
                    if (_orderedRobots.Any(other => other.HeldInstanceId == buffered.InstanceId)) continue;
                    bool isMultiSlot = buffered.Position.Slots!.Capacity > 1;
                    if (isMultiSlot && (robot.TargetMaterialPositionId != buffered.Position.Id
                        || buffered.Position.Slots.ReceivingRobotId is { } receiver && robot.Configuration.DeviceId != receiver
                        || CanPickBufferHead?.Invoke(buffered.Position.Id!, robot.Configuration.UnitId, buffered.InstanceId) != true)) continue;
                    double x = buffered.X, y = buffered.Y;
                    if (IsDroppedProduct(buffered.UnitId, buffered.InstanceId)) TryGetUnitCarrierPose(buffered.UnitId, buffered.InstanceId, out x, out y);
                    double distance = Math.Sqrt(Math.Pow(x - robot.TcpX, 2) + Math.Pow(y - robot.TcpY, 2));
                    if (distance > (isMultiSlot ? 0.01 : nearest)) continue;
                    nearest = distance;
                    pickedUnitId = buffered.UnitId;
                    pickedInstanceId = buffered.InstanceId;
                }

                if (pickedUnitId is not null)
                {
                    var decisions = executionConditions?.PrepareRobotPickup(robot);
                    if (decisions is null || !decisions.Any(decision => decision.Applied))
                    {
                        _tableBoundUnits.Remove(pickedUnitId);
                        if (IsDroppedProduct(pickedUnitId, pickedInstanceId!)) _releasedUnitPoses.Remove(pickedUnitId);
                        robot.Hold(pickedUnitId, pickedInstanceId!);
                        MaterialPicked?.Invoke(pickedUnitId, pickedInstanceId!, robot.Configuration.DeviceId);
                    }
                    robot.WriteFeedback();
                    if (decisions is not null) executionConditions!.RecordRobotPickup(robot, pickedInstanceId!, decisions);
                    continue;
                }
            }

            robot.WriteFeedback();
        }
    }

    private bool TryUseRobotDropPose(WorkpieceRuntimeState workpiece)
    {
        const string CarrierPrefix = "__unit-carrier-";
        string id = workpiece.WorkpieceConfiguration.Id;
        if (!id.StartsWith(CarrierPrefix, StringComparison.Ordinal) || workpiece.WorkpieceInstanceId is not { } instanceId
            || !_releasedUnitPoses.TryGetValue(id[CarrierPrefix.Length..], out var pose)
            || pose.InstanceId != instanceId || pose.NormalPlacement) return false;
        (workpiece.X, workpiece.Y) = (pose.X, pose.Y);
        return true;
    }

    /// <summary>Replaces the unit carrier body by one bound to the first (ordinal id) other conveyor of the same unit whose footprint contains the release point; reset recreates it on the feed conveyor.</summary>
    private bool TryRebindCarrierToConveyor(string unitId, string instanceId, double x, double y, out string? placedOnComponentId)
    {
        placedOnComponentId = null;
        // shortcut: robot placement re-binds only within the same unit; cross-unit transfers use the unit hand-over steps.
        var unitConveyorIds = _configuration.UnitCarrierAnchors.FirstOrDefault(anchor => anchor.UnitId == unitId)?.UnitConveyorIds;
        int index = _unitCarriers.FindIndex(carrier => IsCarrierOf(carrier, unitId, instanceId));
        if (unitConveyorIds is null || index < 0) return false;
        string currentConveyorId = _unitCarriers[index].WorkpieceConfiguration.ConveyorComponentId;
        foreach (var conveyor in _orderedConveyors)
        {
            string id = conveyor.Configuration.Id;
            if (id == currentConveyorId || !unitConveyorIds.Contains(id)) continue;
            double radians = conveyor.RotationDegrees * Math.PI / 180d;
            double localX = ((x - conveyor.X) * Math.Cos(radians)) + ((y - conveyor.Y) * Math.Sin(radians));
            double localY = (-(x - conveyor.X) * Math.Sin(radians)) + ((y - conveyor.Y) * Math.Cos(radians));
            if (Math.Abs(localX) > conveyor.Configuration.Size.Width / 2d || Math.Abs(localY) > conveyor.Configuration.Size.Height / 2d) continue;

            var carrier = new WorkpieceRuntimeState(new WorkpieceRuntimeConfiguration(_unitCarriers[index].WorkpieceConfiguration.Id, instanceId, "UnitWorkpiece", id,
                WorkpieceInspectionState.Pending, new LayoutRuntimeTransform(x, y, conveyor.RotationDegrees),
                _unitCarriers[index].WorkpieceConfiguration.Size, initiallyPresent: false));
            if (!carrier.TryFeed(instanceId)) return false;
            carrier.X = x;
            carrier.Y = y;
            carrier.UpdateCarrierPosition(conveyor);
            _unitCarriers[index] = carrier;
            _releasedUnitPoses.Remove(unitId);
            _tableBoundUnits.Remove(unitId);
            placedOnComponentId = id;
            return true;
        }

        return false;
    }

    private static bool IsCarrierOf(WorkpieceRuntimeState carrier, string unitId, string instanceId) =>
        carrier.WorkpieceConfiguration.Id == "__unit-carrier-" + unitId && carrier.WorkpieceInstanceId == instanceId;

    /// <summary>Starts one division of each index table whose index output just turned ON; runs before the axes tick.</summary>
    internal void ApplyIndexTableCommands(IReadOnlyList<ServoAxisComponent> axes)
    {
        foreach (var table in _orderedIndexTables)
        {
            var axis = axes.FirstOrDefault(candidate => string.Equals(candidate.Id, table.Configuration.AxisId, StringComparison.Ordinal));
            if (axis is not null)
            {
                table.ApplyIndexCommand(axis);
            }
        }
    }

    internal bool StartWorkpieceRun(string runId)
        => StartWorkpieceRun(runId, out _);

    internal bool StartWorkpieceRun(string runId, out int assignedWorkpieceCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        assignedWorkpieceCount = 0;
        if (_orderedWorkpieces.Length == 0)
        {
            return false;
        }
        if (_orderedWorkpieces.Any(workpiece => workpiece.WorkpieceInstanceId is not null))
        {
            throw new InvalidOperationException("Workpiece run identities must be reset before a new run starts.");
        }

        foreach (var workpiece in _orderedWorkpieces)
        {
            if (!workpiece.IsPresent)
            {
                continue;
            }

            assignedWorkpieceCount++;
            workpiece.AssignWorkpieceInstanceId(
                $"{runId}/WP-{assignedWorkpieceCount.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)}");
        }

        return true;
    }

    internal bool TryFeedWorkpiece(string? componentId, string workpieceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(componentId)
            || !_componentsById.TryGetValue(componentId, out var component)
            || component is not WorkpieceRuntimeState workpiece
            || !workpiece.TryFeed(workpieceInstanceId))
        {
            return false;
        }

        var conveyor = (ConveyorRuntimeState)_componentsById[workpiece.WorkpieceConfiguration.ConveyorComponentId];
        workpiece.UpdateCarrierPosition(conveyor);
        return true;
    }

    internal bool TryEjectWorkpiece(string? componentId) =>
        !string.IsNullOrWhiteSpace(componentId)
        && _componentsById.TryGetValue(componentId, out var component)
        && component is WorkpieceRuntimeState workpiece
        && workpiece.TryEject();

    internal string? GetWorkpieceInstanceId(string? componentId) =>
        !string.IsNullOrWhiteSpace(componentId)
        && _componentsById.TryGetValue(componentId, out var component)
        && component is WorkpieceRuntimeState workpiece
            ? workpiece.WorkpieceInstanceId
            : null;

    public ReadOnlyCollection<LayoutComponentSnapshot> CaptureSnapshots() =>
        new(CaptureSnapshotsCore());

    public ReadOnlyCollection<LoadLockSnapshot> CaptureLoadLockSnapshots() =>
        new(CaptureLoadLockSnapshotsCore());

    public ReadOnlyCollection<WaferHandlerSnapshot> CaptureWaferHandlerSnapshots() =>
        new(CaptureWaferHandlerSnapshotsCore());

    public ReadOnlyCollection<InspectionSortRouterSnapshot> CaptureInspectionSortRouterSnapshots() =>
        new(CaptureInspectionSortRouterSnapshotsCore());

    public ReadOnlyCollection<InspectionHandoffSnapshot> CaptureInspectionHandoffSnapshots() =>
        new(CaptureInspectionHandoffSnapshotsCore());

    public ReadOnlyCollection<OhtHandoffSnapshot> CaptureOhtHandoffSnapshots() =>
        new(CaptureOhtHandoffSnapshotsCore());

    public ReadOnlyCollection<PrealignerSnapshot> CapturePrealignerSnapshots() =>
        new(CapturePrealignerSnapshotsCore());

    public ReadOnlyCollection<RobotSnapshot> CaptureRobotSnapshots() =>
        new(_orderedRobots.Select(robot => robot.CaptureSnapshot()).ToArray());

    private void ResetSimulationOwnedSignals()
    {
        foreach (var sensor in _orderedSensors)
        {
            SignalWriteResult write = _signalHub.SetDigitalInput(
                sensor.SensorConfiguration.OutputChannelId,
                false,
                SignalWriteOwner.SimulationComponent);
            EnsureAcceptedSensorWrite(sensor, write);
        }

        foreach (var cylinder in _orderedCylinders)
        {
            EnsureAcceptedCylinderWrite(
                cylinder,
                cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                _signalHub.SetDigitalInput(
                    cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                    false,
                    SignalWriteOwner.SimulationComponent));
            EnsureAcceptedCylinderWrite(
                cylinder,
                cylinder.CylinderConfiguration.RetractedSensorChannelId,
                _signalHub.SetDigitalInput(
                    cylinder.CylinderConfiguration.RetractedSensorChannelId,
                    true,
                    SignalWriteOwner.SimulationComponent));
        }
    }

    private (
        IReadOnlyList<PneumaticCylinderStateTransition> StateTransitions,
        IReadOnlyList<PneumaticCylinderFeedbackTransition> FeedbackTransitions)
        EvaluateCylinders(IReadOnlySet<string> blockedCylinderIds, IReadOnlySet<string>? lostExtendedSensorCylinderIds)
    {
        var stateTransitions = new List<PneumaticCylinderStateTransition>();
        var feedbackTransitions = new List<PneumaticCylinderFeedbackTransition>();

        foreach (var cylinder in _orderedCylinders)
        {
            SignalReadResult command = _signalHub.ReadDigitalSignal(
                cylinder.CylinderConfiguration.ExtendCommandChannelId);
            if (!command.IsAccepted || command.Kind != ChannelKind.DigitalOutput)
            {
                throw new InvalidOperationException(
                    $"Cylinder '{cylinder.Configuration.Id}' could not read extend command " +
                    $"'{cylinder.CylinderConfiguration.ExtendCommandChannelId}'.");
            }

            PneumaticCylinderState previousState = cylinder.State;
            bool extensionRequested = command.Value == true;
            if (_loadLocksByDoorId.TryGetValue(cylinder.Configuration.Id, out var loadLock))
                extensionRequested = loadLock.AllowExtension(cylinder.Configuration.Id);

            cylinder.Tick(
                extensionRequested,
                blockedCylinderIds.Contains(cylinder.Configuration.Id));

            SignalWriteResult extendedWrite = _signalHub.SetDigitalInput(
                cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                cylinder.IsExtendedFeedback && lostExtendedSensorCylinderIds?.Contains(cylinder.Configuration.Id) != true,
                SignalWriteOwner.SimulationComponent);
            EnsureAcceptedCylinderWrite(
                cylinder,
                cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                extendedWrite);
            SignalWriteResult retractedWrite = _signalHub.SetDigitalInput(
                cylinder.CylinderConfiguration.RetractedSensorChannelId,
                cylinder.IsRetractedFeedback,
                SignalWriteOwner.SimulationComponent);
            EnsureAcceptedCylinderWrite(
                cylinder,
                cylinder.CylinderConfiguration.RetractedSensorChannelId,
                retractedWrite);

            if (previousState != cylinder.State)
            {
                stateTransitions.Add(new PneumaticCylinderStateTransition(
                    cylinder.Configuration.Id,
                    previousState,
                    cylinder.State,
                    cylinder.MotionProgress));
            }

            if (extendedWrite.StateChanged)
            {
                feedbackTransitions.Add(new PneumaticCylinderFeedbackTransition(
                    cylinder.Configuration.Id,
                    cylinder.CylinderConfiguration.ExtendedSensorChannelId,
                    extendedWrite.PreviousValue!.Value,
                    extendedWrite.CurrentValue!.Value,
                    extendedWrite.Revision));
            }

            if (retractedWrite.StateChanged)
            {
                feedbackTransitions.Add(new PneumaticCylinderFeedbackTransition(
                    cylinder.Configuration.Id,
                    cylinder.CylinderConfiguration.RetractedSensorChannelId,
                    retractedWrite.PreviousValue!.Value,
                    retractedWrite.CurrentValue!.Value,
                    retractedWrite.Revision));
            }
        }

        return (stateTransitions, feedbackTransitions);
    }

    private void ApplyMaterialPushers()
    {
        var condition = MaterialCaptureCondition?.Invoke();
        foreach (var link in _configuration.MaterialPushers)
        {
            var cylinder = (PneumaticCylinderRuntimeState)_componentsById[link.ComponentId];
            var carrier = _unitCarriers.FirstOrDefault(item => item.WorkpieceInstanceId is { } id && IsCarrierOf(item, link.UnitId, id));
            var last = _pusherProgress.GetValueOrDefault(link.ComponentId);
            double previous = last.Progress;
            double current = cylinder.MotionProgress;
            string? strokeInstanceId = previous == 0 ? carrier?.WorkpieceInstanceId : last.InstanceId;
            _pusherProgress[link.ComponentId] = (current, strokeInstanceId);
            bool stationary = _componentsById[link.ConveyorId] is ConveyorRuntimeState { IsRunning: false }
                || _componentsById[link.ConveyorId] is LinearStageRuntimeState stage
                    && _materialAxes.GetValueOrDefault(stage.StageConfiguration.AxisId)?.State is AxisState.Idle or AxisState.Stopped;
            if (current <= previous || strokeInstanceId != carrier?.WorkpieceInstanceId
                || condition is { Yaw: not 0 } || !stationary) continue;

            if (carrier is not { IsPresent: true, WorkpieceInstanceId: { } instanceId, TransferOwnerId: null }
                || carrier.WorkpieceConfiguration.ConveyorComponentId != link.ConveyorId || carrier.RotationDegrees != 0
                || _tableBoundUnits.ContainsKey(link.UnitId) || _releasedUnitPoses.ContainsKey(link.UnitId)
                || _orderedRobots.Any(robot => robot.HeldInstanceId == instanceId)) continue;

            var placement = MaterialPlacement?.Invoke(instanceId) ?? default;
            if (placement.Rotation != 0) continue;

            double side = -(carrier.X + (condition?.WpDx ?? 0) + placement.X - cylinder.X) * link.Direction;
            double halfLength = carrier.Configuration.Size.Width / 2;
            double plateHeight = cylinder.Configuration.Size.Height;
            if (side + halfLength <= plateHeight * MaterialPushPlate.MinSideFraction
                || side - halfLength >= plateHeight * MaterialPushPlate.MaxSideFraction) continue;

            double rear = (carrier.Y + (condition?.WpDz ?? 0) + placement.Y - cylinder.Y) * link.Direction - carrier.Configuration.Size.Height / 2;
            double stroke = cylinder.CylinderConfiguration.Stroke;
            double frontAtRest = cylinder.Configuration.Size.Width / 2;
            double previousFace = frontAtRest + previous * stroke;
            double currentFace = frontAtRest + current * stroke;
            const double contactTolerance = 1e-9;
            // A front face already past this product's rear cannot acquire it mid-stroke.
            if (rear < previousFace - contactTolerance || rear >= currentFace) continue;
            double displacement = Math.Min(currentFace - rear, currentFace - previousFace);
            carrier.Y += link.Direction * displacement;
            _pusherContacts[link.UnitId] = (instanceId, link.DeviceId, link.ExitId);
        }
    }

    private LayoutAabb MaterialWorkpieceBounds(WorkpieceRuntimeState workpiece)
    {
        var placement = workpiece.WorkpieceInstanceId is { } instanceId ? MaterialPlacement?.Invoke(instanceId) ?? default : default;
        var bounds = CreateBounds(workpiece, placement.X, placement.Y, placement.Rotation);
        // Measurement experiment: zero capture displacement cannot move sensor bounds.
        if (MaterialCaptureCondition?.Invoke() is not { } condition || condition.WpDx == 0 && condition.WpDz == 0) return bounds;
        if (workpiece.WorkpieceInstanceId is not { } id || !_configuration.MaterialPushers.Any(link => IsCarrierOf(workpiece, link.UnitId, id))
            ) return bounds;
        return new(bounds.MinimumX + condition.WpDx, bounds.MaximumX + condition.WpDx,
            bounds.MinimumY + condition.WpDz, bounds.MaximumY + condition.WpDz);
    }

    /// <summary>Run command channels of every conveyor, in ordinal component order without duplicates.</summary>
    public IReadOnlyList<string> ConveyorRunCommandChannelIds =>
        _orderedConveyors.Select(conveyor => conveyor.ConveyorConfiguration.RunCommandChannelId)
            .Distinct(StringComparer.Ordinal).ToArray();

    internal bool HasRuntimeOutputWriter(string signalId) => _orderedConveyors.Any(conveyor => conveyor.ConveyorConfiguration.RunCommandChannelId == signalId)
        || _orderedRobots.Any(robot => robot.Configuration.GripCommandChannelId == signalId
            || robot.Configuration.Points.Any(point => point.MoveCommandChannelId == signalId));

    /// <summary>
    /// Re-reads conveyor run/reverse commands after this tick's physical step has already run (an alarm stop
    /// writes Run OFF later in the same tick). Only the running state changes; nothing moves, so the snapshot
    /// published for that tick shows the command and the conveyor state together.
    /// </summary>
    public IReadOnlyList<ConveyorStateTransition> SyncConveyorCommands() => EvaluateConveyorCommands();

    internal Func<ConveyorMaterialTravel, IReadOnlyList<ConveyorMaterialSlip>>? ConveyorMaterialSlip { get; set; }
    internal Action<ConveyorMaterialSlipObservation>? ConveyorMaterialSlipObserved { get; set; }

    internal bool IsUnitProductSlipping(string unitId, string productId) =>
        !IsDroppedProduct(unitId, productId) && _unitCarriers.Any(body => body.IsSlipping && IsCarrierOf(body, unitId, productId));

    private IReadOnlyList<ConveyorStateTransition> EvaluateConveyorsAndWorkpieces()
    {
        var transitions = EvaluateConveyorCommands();
        foreach (var conveyor in _orderedConveyors) conveyor.AdvanceEncoder();
        MoveWorkpieces();
        return transitions;
    }

    private IReadOnlyList<ConveyorStateTransition> EvaluateConveyorCommands()
    {
        var transitions = new List<ConveyorStateTransition>();
        foreach (var conveyor in _orderedConveyors)
        {
            SignalReadResult run = _signalHub.ReadDigitalSignal(
                conveyor.ConveyorConfiguration.RunCommandChannelId);
            SignalReadResult reverse = _signalHub.ReadDigitalSignal(
                conveyor.ConveyorConfiguration.ReverseCommandChannelId);
            if (!run.IsAccepted || run.Kind != ChannelKind.DigitalOutput
                || !reverse.IsAccepted || reverse.Kind != ChannelKind.DigitalOutput)
            {
                throw new InvalidOperationException(
                    $"Conveyor '{conveyor.Configuration.Id}' could not read its command channels.");
            }

            bool previousRunning = conveyor.IsRunning;
            ConveyorDirection previousDirection = conveyor.Direction;
            bool forwardRequested = run.Value == true;
            bool reverseRequested = reverse.Value == true;
            if (_ohtHandoffsByConveyorId.TryGetValue(conveyor.Configuration.Id, out var handoff))
            {
                forwardRequested &= handoff.AllowForwardMotion;
                reverseRequested = false;
            }
            conveyor.Tick(forwardRequested, reverseRequested);
            if (previousRunning != conveyor.IsRunning || previousDirection != conveyor.Direction)
            {
                transitions.Add(new ConveyorStateTransition(
                    conveyor.Configuration.Id,
                    previousRunning,
                    conveyor.IsRunning,
                    previousDirection,
                    conveyor.Direction,
                    conveyor.ConveyorConfiguration.SpeedUnitsPerSecond));
            }
        }

        return transitions;
    }

    private void MoveWorkpieces()
    {
        foreach (var workpiece in _orderedWorkpieces.Concat(_manualSamples).Concat(_unitCarriers).Concat(_retainedFeedBodies.Select(old => old.Body)))
        {
            if (TryUseRobotDropPose(workpiece)) continue;
            if (!_componentsById.TryGetValue(workpiece.WorkpieceConfiguration.ConveyorComponentId, out var carrier)) continue;
            if (carrier is not ConveyorRuntimeState conveyor)
            {
                if (workpiece.IsPresent) PlaceOnStage(workpiece);
                continue;
            }

            workpiece.Tick(conveyor, ConveyorMaterialSlip, ConveyorMaterialSlipObserved);
        }
    }

    private void UpdateStagePositions(
        IReadOnlyDictionary<string, AxisSnapshot> axisSnapshots)
    {
        foreach (var stage in _orderedComponents.OfType<AxisBoundStageRuntimeState>())
        {
            string axisId = stage.StageConfiguration.AxisId;
            if (!axisSnapshots.TryGetValue(axisId, out AxisSnapshot? axis) || axis is null)
            {
                throw new InvalidOperationException(
                    $"Layout stage '{stage.Configuration.Id}' axis snapshot '{axisId}' was not found.");
            }

            stage.ApplyAxisSnapshot(axis);
        }

        // 스테이지 위 스테이지(XY): 부모를 먼저 확정한 뒤 부모의 총 이동량을 자식에 더한다.
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        void AddParentDisplacement(AxisBoundStageRuntimeState stage)
        {
            if (!resolved.Add(stage.Configuration.Id)) return;
            if (stage.StageConfiguration.MountedOnStageId is not { } parentId
                || !_componentsById.TryGetValue(parentId, out var parentComponent)
                || parentComponent is not AxisBoundStageRuntimeState parent) return;
            AddParentDisplacement(parent);
            stage.X += parent.X - parent.Configuration.BaseTransform.X;
            stage.Y += parent.Y - parent.Configuration.BaseTransform.Y;
        }
        foreach (var stage in _orderedComponents.OfType<AxisBoundStageRuntimeState>()) AddParentDisplacement(stage);
    }

    private IReadOnlyList<MachineLayoutTransition> EvaluateSensors()
    {
        var transitions = new List<MachineLayoutTransition>();

        foreach (var sensor in _orderedSensors)
        {
            var sensorBounds = sensor.SensorConfiguration.DetectionCenterY is { } centerY
                ? new LayoutAabb(sensor.X - sensor.Configuration.Size.Width / 2, sensor.X + sensor.Configuration.Size.Width / 2,
                    centerY - sensor.Configuration.Size.Height / 2, centerY + sensor.Configuration.Size.Height / 2)
                : CreateBounds(sensor);
            bool rawDetected = sensor.SensorConfiguration.DetectAllProducts
                ? _orderedWorkpieces.Concat(_manualSamples).Concat(_unitCarriers).Concat(_retainedFeedBodies.Select(old => old.Body)).Any(workpiece => workpiece.IsPresent && sensorBounds.IntersectsInclusive(MaterialWorkpieceBounds(workpiece)))
                    || _fixedProductInstances.Any(pair => TryGetUnitCarrierPose(pair.Key, pair.Value, out double x, out double y)
                        && sensorBounds.IntersectsInclusive(FixedProductBounds(pair.Value, x, y)))
                : sensorBounds.IntersectsInclusive(CreateBounds(_componentsById[sensor.SensorConfiguration.TargetComponentId]));
            sensor.ApplyRawDetection(rawDetected);

            SignalWriteResult write = _signalHub.SetDigitalInput(
                sensor.SensorConfiguration.OutputChannelId,
                sensor.IsDetected,
                SignalWriteOwner.SimulationComponent);
            EnsureAcceptedSensorWrite(sensor, write);

            if (write.StateChanged)
            {
                transitions.Add(new MachineLayoutTransition(
                    sensor.Configuration.Id,
                    sensor.SensorConfiguration.OutputChannelId,
                    write.CurrentValue == true
                        ? MachineLayoutTransitionKind.SensorActivated
                        : MachineLayoutTransitionKind.SensorDeactivated,
                    write.PreviousValue!.Value,
                    write.CurrentValue!.Value,
                    write.Revision));
            }
        }

        return transitions;
    }

    private IEnumerable<LayoutComponentSnapshot> CaptureStoredMaterialBodies()
    {
        foreach (var position in MaterialPositions?.Invoke() ?? [])
        {
            if (!position.IsExit && position.Kind != MaterialSlotKind.Buffer) continue;
            foreach (var cell in position.Cells.Where(cell => cell.InstanceId is not null && cell.InstanceId != "initial"))
                yield return new LayoutComponentSnapshot($"__material-{position.Id}-{cell.Row}-{cell.Column}", position.Name,
                    LayoutComponentKind.Workpiece, cell.X, cell.Y, position.RotationDegrees, UnitCarrierAnchorRuntimeConfiguration.PieceLength,
                    UnitCarrierAnchorRuntimeConfiguration.PieceWidth, null, null, CarrierComponentId: position.Id,
                    WorkpieceType: "UnitWorkpiece", WorkpieceInstanceId: cell.InstanceId, IsWorkpiecePresent: true)
                    { RetainedFeedUnitId = position.UnitId };
        }
    }

    private LayoutComponentSnapshot[] CaptureSnapshotsCore() =>
        _orderedComponents.Concat(_manualSamples).Select(component => component.CaptureSnapshot())
            .Concat(CaptureStoredMaterialBodies())
            .Concat(_retainedFeedBodies.Select(old => old.Body.CaptureSnapshot() with
            {
                Id = "__retained-feed-" + old.Body.WorkpieceInstanceId,
                RetainedFeedUnitId = old.UnitId,
                InspectionState = old.Inspection
            }))
            .OrderBy(component => component.Id, StringComparer.Ordinal)
            .ToArray();

    private LoadLockSnapshot[] CaptureLoadLockSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<LoadLockSnapshot>>()
            .Select(loadLock => loadLock.CaptureSnapshot())
            .ToArray();

    private WaferHandlerSnapshot[] CaptureWaferHandlerSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<WaferHandlerSnapshot>>()
            .Select(handler => handler.CaptureSnapshot())
            .ToArray();

    private InspectionSortRouterSnapshot[] CaptureInspectionSortRouterSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<InspectionSortRouterSnapshot>>()
            .Select(sorter => sorter.CaptureSnapshot())
            .ToArray();

    private InspectionHandoffSnapshot[] CaptureInspectionHandoffSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<InspectionHandoffSnapshot>>()
            .Select(handoff => handoff.CaptureSnapshot())
            .ToArray();

    private OhtHandoffSnapshot[] CaptureOhtHandoffSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<OhtHandoffSnapshot>>()
            .Select(handoff => handoff.CaptureSnapshot())
            .ToArray();

    private PrealignerSnapshot[] CapturePrealignerSnapshotsCore() =>
        _deviceRuntimes.OfType<IDeviceSnapshotSource<PrealignerSnapshot>>()
            .Select(prealigner => prealigner.CaptureSnapshot())
            .ToArray();

    private void TickDevices(DeviceTickPhase phase)
    {
        foreach (var device in _deviceRuntimes)
            if (device.Phase == phase) device.Tick(_deviceTickContext);
    }

    /// <summary>장치 틱 문맥. 틱마다 새로 만들지 않고 이번 틱의 축 · 카메라 스냅숏만 바꿔 쓴다.</summary>
    private sealed class DeviceTickContext(DeterministicMachineLayout layout) : IDeviceTickContext
    {
        public IReadOnlyDictionary<string, AxisSnapshot> Axes { get; private set; } = new Dictionary<string, AxisSnapshot>();
        public IReadOnlyDictionary<string, VirtualCameraSnapshot> Cameras { get; private set; } = new Dictionary<string, VirtualCameraSnapshot>();

        public void Begin(IReadOnlyDictionary<string, AxisSnapshot> axes, IReadOnlyDictionary<string, VirtualCameraSnapshot> cameras) =>
            (Axes, Cameras) = (axes, cameras);

        public PneumaticCylinderState CylinderState(string componentId) =>
            ((PneumaticCylinderRuntimeState)layout._componentsById[componentId]).State;

        public bool CylinderExtendRequested(string componentId) =>
            layout.ReadCylinderCommand((PneumaticCylinderRuntimeState)layout._componentsById[componentId]);
    }

    private bool ReadCylinderCommand(PneumaticCylinderRuntimeState cylinder)
    {
        SignalReadResult command = _signalHub.ReadDigitalSignal(
            cylinder.CylinderConfiguration.ExtendCommandChannelId);
        if (!command.IsAccepted || command.Kind != ChannelKind.DigitalOutput)
        {
            throw new InvalidOperationException(
                $"Cylinder '{cylinder.Configuration.Id}' could not read extend command " +
                $"'{cylinder.CylinderConfiguration.ExtendCommandChannelId}'.");
        }

        return command.Value == true;
    }

    private static LayoutComponentRuntimeState CreateState(
        LayoutComponentRuntimeConfiguration configuration) =>
        configuration switch
        {
            MachineFrameRuntimeConfiguration frame => new PassiveLayoutComponentRuntimeState(frame),
            LinearStageRuntimeConfiguration stage => new LinearStageRuntimeState(stage),
            RotaryStageRuntimeConfiguration stage => DeviceRuntimes.Equipment?.CreateRotaryStage(stage) ?? new PassiveLayoutComponentRuntimeState(stage),
            DigitalSensorRuntimeConfiguration sensor => new DigitalSensorRuntimeState(sensor),
            PneumaticCylinderRuntimeConfiguration cylinder => new PneumaticCylinderRuntimeState(cylinder),
            ConveyorRuntimeConfiguration conveyor => new ConveyorRuntimeState(conveyor),
            WorkpieceRuntimeConfiguration workpiece => new WorkpieceRuntimeState(workpiece),
            _ => throw new ArgumentOutOfRangeException(
                nameof(configuration),
                configuration.Kind,
                "The layout component kind is not supported by the deterministic runtime.")
        };

    private static LayoutAabb CreateBounds(LayoutComponentRuntimeState component, double dx = 0, double dy = 0, double rotation = 0) =>
        CreateBounds(component.X + dx, component.Y + dy, component.Configuration.Size.Width, component.Configuration.Size.Height,
            component.RotationDegrees + rotation);

    private LayoutAabb FixedProductBounds(string instanceId, double x, double y)
    {
        var placement = MaterialPlacement?.Invoke(instanceId) ?? default;
        if (placement == default)
            return new LayoutAabb(x - UnitCarrierAnchorRuntimeConfiguration.PieceLength / 2, x + UnitCarrierAnchorRuntimeConfiguration.PieceLength / 2,
                y - UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2, y + UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2);
        return CreateBounds(x + placement.X, y + placement.Y, UnitCarrierAnchorRuntimeConfiguration.PieceLength,
            UnitCarrierAnchorRuntimeConfiguration.PieceWidth, placement.Rotation);
    }

    internal static LayoutAabb CreateBounds(double x, double y, double width, double height, double rotation)
    {
        double radians = rotation * Math.PI / 180d;
        double cosine = Math.Abs(Math.Cos(radians));
        double sine = Math.Abs(Math.Sin(radians));
        double halfWidth = (width * cosine + height * sine) / 2d;
        double halfHeight = (width * sine + height * cosine) / 2d;

        return new LayoutAabb(
            x - halfWidth,
            x + halfWidth,
            y - halfHeight,
            y + halfHeight);
    }

    private static void EnsureAcceptedSensorWrite(
        DigitalSensorRuntimeState sensor,
        SignalWriteResult write)
    {
        if (!write.IsAccepted)
        {
            throw new InvalidOperationException(
                $"Sensor '{sensor.Configuration.Id}' could not write digital input " +
                $"'{sensor.SensorConfiguration.OutputChannelId}': {write.ErrorCode}.");
        }
    }

    private static void EnsureAcceptedCylinderWrite(
        PneumaticCylinderRuntimeState cylinder,
        string channelId,
        SignalWriteResult write)
    {
        if (!write.IsAccepted)
        {
            throw new InvalidOperationException(
                $"Cylinder '{cylinder.Configuration.Id}' could not write digital input " +
                $"'{channelId}': {write.ErrorCode}.");
        }
    }

}
