using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// Moves a robot's tool centre point (TCP) in a straight line at constant speed to the point whose move output just turned ON,
/// reports in-position, and tracks which unit product the gripper holds. Owned by the simulation thread.
/// DeterministicMachineLayout picks the product to hold and keeps the released-product pose.
/// </summary>
internal sealed class RobotRuntimeState : IRobotRuntime
{
    private const double Tolerance = 0.01;
    private readonly DeterministicSignalHub _signalHub;
    private readonly bool[] _previousMoveCommands;
    private bool _previousGrip;
    private bool _moving;
    private double _targetX;
    private double _targetY;
    private string? _targetPointId;
    private int? _pendingPoint;
    private string? _lastDroppedInstanceId;
    public Func<string, string?, (double X, double Y)?>? MaterialPosition { get; set; }
    public string? TargetMaterialPositionId => Configuration.Points.FirstOrDefault(point => point.Id == _targetPointId)?.MaterialPositionId;
    public bool GripRequested => ReadOutput(Configuration.GripCommandChannelId);
    public bool IsMoving => _moving;
    public string? StartedMoveChannelId { get; private set; }
    public (double X, double Y) StartingTcp { get; private set; }
    public double TravelSeconds { get; private set; }

    public RobotRuntimeState(RobotRuntimeConfiguration configuration, DeterministicSignalHub signalHub)
    {
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _signalHub = signalHub ?? throw new ArgumentNullException(nameof(signalHub));
        _previousMoveCommands = new bool[configuration.Points.Count];
        Reset();
    }

    public RobotRuntimeConfiguration Configuration { get; }
    public double TcpX { get; private set; }
    public double TcpY { get; private set; }
    public string? HeldUnitId { get; private set; }
    public string? HeldInstanceId { get; private set; }

    /// <summary>Conveyor or rotary-stage component id of the last release spot, null when released elsewhere; kept after release so the snapshot reports it, cleared by Hold and Reset.</summary>
    public string? LastPlacedOnComponentId { get; set; }

    /// <summary>Reads the commands, advances the TCP by one step and reports the grip output edge.</summary>
    public void Advance(double stepSeconds, out bool gripRising, out bool gripFalling)
    {
        StartedMoveChannelId = null;
        StartingTcp = (TcpX, TcpY);
        TravelSeconds = 0;
        for (int index = 0; index < _previousMoveCommands.Length; index++)
        {
            bool command = ReadOutput(Configuration.Points[index].MoveCommandChannelId);
            bool risingEdge = command && !_previousMoveCommands[index];
            _previousMoveCommands[index] = command;
            if (risingEdge && !_moving) _pendingPoint = index;
        }

        if (_pendingPoint is { } pending)
        {
            var point = Configuration.Points[pending];
            var target = point.MaterialPositionId is null ? (point.X, point.Y) : MaterialPosition?.Invoke(point.MaterialPositionId, Configuration.UnitId);
            if (target is { } resolved)
            {
                _targetX = resolved.Item1;
                _targetY = resolved.Item2;
                _targetPointId = point.Id;
                _moving = true;
                StartedMoveChannelId = point.MoveCommandChannelId;
                _pendingPoint = null;
            }
        }

        if (_moving)
        {
            double dx = _targetX - TcpX;
            double dy = _targetY - TcpY;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double travel = Configuration.Speed * stepSeconds;
            TravelSeconds = Math.Min(distance / Configuration.Speed, stepSeconds);
            if (distance <= travel)
            {
                TcpX = _targetX;
                TcpY = _targetY;
                _moving = false;
            }
            else
            {
                TcpX += dx / distance * travel;
                TcpY += dy / distance * travel;
            }
        }

        bool grip = ReadOutput(Configuration.GripCommandChannelId);
        gripRising = grip && !_previousGrip;
        gripFalling = !grip && _previousGrip;
        _previousGrip = grip;
    }

    public RobotSnapshot CaptureSnapshot() => new(Configuration.DeviceId, Configuration.ComponentId, TcpX, TcpY, _moving, _targetPointId, _previousGrip, HeldUnitId, HeldInstanceId, LastPlacedOnComponentId)
    {
        LastDroppedInstanceId = _lastDroppedInstanceId
    };

    public void Hold(string unitId, string instanceId)
    {
        HeldUnitId = unitId;
        HeldInstanceId = instanceId;
        LastPlacedOnComponentId = null;
        _lastDroppedInstanceId = null;
    }

    public void ReleaseHeld(bool dropped = false)
    {
        _lastDroppedInstanceId = dropped ? HeldInstanceId : null;
        HeldUnitId = null;
        HeldInstanceId = null;
    }

    public void WriteFeedback()
    {
        WriteInput(Configuration.InPositionChannelId, !_moving && _pendingPoint is null && Math.Abs(TcpX - _targetX) < Tolerance && Math.Abs(TcpY - _targetY) < Tolerance);
        WriteInput(Configuration.GrippedChannelId, HeldInstanceId is not null);
    }

    public void Reset()
    {
        Array.Clear(_previousMoveCommands);
        _previousGrip = false;
        _moving = false;
        _targetPointId = null;
        _pendingPoint = null;
        StartedMoveChannelId = null;
        LastPlacedOnComponentId = null;
        ReleaseHeld();
        // Idle at the first taught point, same initial state as an axis at its start.
        TcpX = _targetX = Configuration.Points[0].X;
        TcpY = _targetY = Configuration.Points[0].Y;
        WriteInput(Configuration.InPositionChannelId, true);
        WriteInput(Configuration.GrippedChannelId, false);
    }

    private bool ReadOutput(string channelId)
    {
        SignalReadResult read = _signalHub.ReadDigitalSignal(channelId);
        if (!read.IsAccepted || read.Kind != ChannelKind.DigitalOutput)
        {
            throw new InvalidOperationException($"Robot '{Configuration.DeviceId}' could not read command '{channelId}'.");
        }

        return read.Value == true;
    }

    private void WriteInput(string channelId, bool value)
    {
        SignalWriteResult write = _signalHub.SetDigitalInput(channelId, value, SignalWriteOwner.SimulationComponent);
        if (!write.IsAccepted)
        {
            throw new InvalidOperationException($"Robot '{Configuration.DeviceId}' could not write feedback '{channelId}': {write.ErrorCode}.");
        }
    }
}
