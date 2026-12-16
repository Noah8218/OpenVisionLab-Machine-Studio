namespace OpenVisionLab.Machine.Simulation.Axis;

public sealed class ServoAxisComponent
{
    private readonly AxisConfiguration _config;
    private AxisState _state = AxisState.Idle;
    private double _position;
    private double _velocity;
    private double _commandPosition;
    private double _followingError;
    private double? _targetTolerance;
    private TrapezoidalMotionProfile? _profile;
    private bool _stopsAtLimit;
    private bool _followingErrorInjected;
    private bool _driveAlarmActive;
    private bool _motionBlocked;
    private bool _servoOff;
    private double? _forcedPosition;
    private TimeSpan _profileStartTime;
    private TimeSpan _currentTime;

    public ServoAxisComponent(AxisConfiguration config)
    {
        _config = config;
        _position = config.HomePosition;
        _commandPosition = config.HomePosition;
    }

    public string Id => _config.Id;
    public string Name => _config.Name;
    public AxisState State => _state;
    public double Position => _position;
    public double WorkOriginOffset { get; internal set; }
    public double WorkPosition => _position - WorkOriginOffset;
    public double Velocity => _velocity;
    public double HomePosition => _config.HomePosition;
    public double MinimumPosition => _config.MinimumPosition;
    public double MaximumPosition => _config.MaximumPosition;
    public double MaximumVelocity => _config.MaximumVelocity;
    public double CommandPosition => _commandPosition;
    internal double? AcceptedMotionTarget { get; private set; }
    internal bool IsWithinTargetTolerance => _targetTolerance is not { } tolerance ||
        AcceptedMotionTarget is { } target && Math.Abs(_position - target) <= tolerance;
    internal long AcceptedMotionOrdinal { get; private set; }
    public double FollowingError => _followingError;
    public double FollowingErrorLimit => _config.FollowingErrorLimit;
    public bool DriveAlarmActive => _driveAlarmActive;
    public AxisDriveSignalConfiguration? DriveSignals => _config.DriveSignals;
    public bool IsServoOn => !_servoOff;
    public bool IsMotionBlocked => _motionBlocked;

    public AxisCommandResult ValidateAbsoluteMove(double targetPosition) =>
        ValidateMachineAbsoluteMove(targetPosition + WorkOriginOffset);

    internal AxisCommandResult ValidateMachineAbsoluteMove(double targetPosition) => ValidateMoveTo(targetPosition, MaximumVelocity);

    public AxisCommandResult MoveAbsolute(double targetPosition) =>
        MoveMachineAbsolute(targetPosition + WorkOriginOffset);

    /// <summary>지정 속도로 이동한다(라인스캔 등). 최대속도 초과는 기존 MoveTo 검증(InvalidVelocity)이 거부한다.</summary>
    public AxisCommandResult MoveAbsolute(double targetPosition, double velocity) =>
        MoveMachineAbsolute(targetPosition + WorkOriginOffset, velocity);

    internal AxisCommandResult MoveToTeachingPosition(double targetPosition, string? name)
    {
        if (name is null || _config.TeachingProfiles?.TryGetValue(name, out var profile) != true)
            return MoveAbsolute(targetPosition);
        if (profile is null || !profile.IsValidFor(MaximumVelocity, _config.Acceleration))
            return AxisCommandResult.Rejected(AxisCommandErrorCode.InvalidTarget, targetPosition);
        return MoveTo(targetPosition + WorkOriginOffset, profile.Velocity, false, profile.Acceleration, profile.Tolerance);
    }

    internal AxisCommandResult MoveMachineAbsolute(double targetPosition, double? velocity = null) =>
        MoveTo(targetPosition, velocity ?? MaximumVelocity, stopsAtLimit: false);

    public AxisCommandResult MoveRelative(double distance) =>
        MoveMachineAbsolute(_position + distance);

    public AxisCommandResult MoveVelocity(double velocity) =>
        MoveTo(
            velocity > 0 ? MaximumPosition : MinimumPosition,
            Math.Abs(velocity),
            stopsAtLimit: true);

    public AxisCommandResult Jog(bool positive) =>
        MoveTo(
            positive ? MaximumPosition : MinimumPosition,
            MaximumVelocity,
            stopsAtLimit: true);

    private AxisCommandResult MoveTo(
        double targetPosition,
        double maximumVelocity,
        bool stopsAtLimit,
        double? acceleration = null,
        double? tolerance = null)
    {
        var validation = ValidateMoveTo(targetPosition, maximumVelocity);
        if (!validation.IsAccepted)
        {
            return validation;
        }

        var motion = new TrapezoidalMotionProfile(_position, targetPosition, maximumVelocity, acceleration ?? _config.Acceleration, _config.Deceleration);
        if (!double.IsFinite(motion.TotalTime) || motion.TotalTime >= TimeSpan.MaxValue.TotalSeconds)
            return AxisCommandResult.Rejected(AxisCommandErrorCode.InvalidTarget, targetPosition);
        _profile = motion;
        _targetTolerance = tolerance;
        AcceptedMotionTarget = targetPosition;
        AcceptedMotionOrdinal++;
        _profileStartTime = _currentTime;
        _stopsAtLimit = stopsAtLimit;
        _state = AxisState.Moving;
        return validation;
    }

    private AxisCommandResult ValidateMoveTo(double targetPosition, double maximumVelocity)
    {
        if (_state == AxisState.Error)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.AxisInterlocked, targetPosition);
        }

        if (_servoOff)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.ServoOff, targetPosition);
        }

        if (!double.IsFinite(targetPosition))
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.InvalidTarget, targetPosition);
        }

        if (targetPosition < _config.MinimumPosition || targetPosition > _config.MaximumPosition)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.TargetOutOfRange, targetPosition);
        }

        if (!double.IsFinite(maximumVelocity) || maximumVelocity <= 0)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.InvalidVelocity, targetPosition);
        }

        if (maximumVelocity > MaximumVelocity)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.VelocityOutOfRange, targetPosition);
        }

        if (_state == AxisState.Moving)
        {
            return AxisCommandResult.Rejected(AxisCommandErrorCode.AxisBusy, targetPosition);
        }

        return AxisCommandResult.Accepted(targetPosition);
    }

    public void Stop()
    {
        if (_profile is null)
        {
            return;
        }

        _profile = null;
        _stopsAtLimit = false;
        _commandPosition = _position;
        _followingError = 0;
        _velocity = 0;
        _state = AxisState.Stopped;
    }

    public void SetServoOn(bool isOn)
    {
        _servoOff = !isOn;
        if (_servoOff)
        {
            Stop();
        }
    }

    public void SetMotionBlocked(bool isBlocked)
    {
        _motionBlocked = isBlocked;
        if (isBlocked)
        {
            _profile = null;
            _stopsAtLimit = false;
            _commandPosition = _position;
            _followingError = 0;
            _velocity = 0;
            _state = AxisState.Error;
        }
        else
        {
            _state = _driveAlarmActive ? AxisState.Error : AxisState.Stopped;
        }
    }

    public void SetFollowingErrorInjected(bool isInjected)
    {
        _followingErrorInjected = isInjected;
        if (isInjected)
        {
            return;
        }

        var wasAlarmed = _driveAlarmActive;
        _driveAlarmActive = false;
        _followingError = 0;
        _commandPosition = _position;
        if (wasAlarmed)
        {
            _state = _motionBlocked ? AxisState.Error : AxisState.Stopped;
        }
    }

    public void Reset()
    {
        WorkOriginOffset = 0;
        _position = _config.HomePosition;
        _commandPosition = _config.HomePosition;
        _followingError = 0;
        _velocity = 0;
        _state = AxisState.Idle;
        _profile = null;
        AcceptedMotionTarget = null;
        _targetTolerance = null;
        AcceptedMotionOrdinal = 0;
        _stopsAtLimit = false;
        _followingErrorInjected = false;
        _driveAlarmActive = false;
        _motionBlocked = false;
        _servoOff = false;
        _forcedPosition = null;
        _currentTime = TimeSpan.Zero;
    }

    /// <summary>강제 위치(mm). null이면 강제 없음. 해제해도 위치는 마지막 강제 값에 남는다.</summary>
    public double? ForcedPosition => _forcedPosition;

    public void SetPositionForce(double? positionMm)
    {
        _forcedPosition = positionMm;
        ApplyPositionForce();
    }

    private void ApplyPositionForce()
    {
        if (_forcedPosition is not { } forced)
        {
            return;
        }

        _position = forced;
        _commandPosition = forced;
        _velocity = 0;
        _followingError = 0;
        _profile = null;
        _stopsAtLimit = false;
        if (_state == AxisState.Moving)
        {
            _state = AxisState.Idle;
        }
    }

    // 강제값을 물리 계산 전후에 다시 덮어쓴다(spec5 2019~2020).
    internal void DelayCurrentMotion(TimeSpan delay)
    {
        if (_profile is null || delay <= TimeSpan.Zero) return;
        _profileStartTime += delay;
        _velocity = 0;
    }

    internal void ReleaseMotionDelay()
    {
        if (_profileStartTime > _currentTime) _profileStartTime = _currentTime;
    }

    public void Tick(TimeSpan deltaTime)
    {
        ApplyPositionForce();
        TickCore(deltaTime);
        ApplyPositionForce();
    }

    private void TickCore(TimeSpan deltaTime)
    {
        _currentTime += deltaTime;

        if (_profile is null)
        {
            _velocity = 0;
            return;
        }

        var elapsed = _currentTime - _profileStartTime;
        if (elapsed < TimeSpan.Zero) return;
        var (position, velocity) = _profile.Evaluate(elapsed.TotalSeconds);

        _commandPosition = position;
        if (_followingErrorInjected)
        {
            _velocity = 0;
            _followingError = _commandPosition - _position;
            if (Math.Abs(_followingError) >= FollowingErrorLimit)
            {
                _driveAlarmActive = true;
                _state = AxisState.Error;
                _profile = null;
                _stopsAtLimit = false;
            }
            return;
        }

        _position = position;
        _velocity = velocity;
        _followingError = 0;

        if (elapsed >= TimeSpan.FromSeconds(_profile.TotalTime))
        {
            _position = AcceptedMotionTarget!.Value;
            _commandPosition = _position;
            _velocity = 0;
            _state = _stopsAtLimit ? AxisState.Limited : AxisState.Idle;
            _profile = null;
            _stopsAtLimit = false;
        }
    }

    public AxisSnapshot CreateSnapshot()
    {
        return new AxisSnapshot(
            Id,
            Name,
            _state,
            _position,
            _velocity,
            _commandPosition,
            _followingError,
            FollowingErrorLimit,
            _driveAlarmActive,
            _config.MaximumVelocity,
            _config.Acceleration,
            _config.Deceleration);
    }
}
