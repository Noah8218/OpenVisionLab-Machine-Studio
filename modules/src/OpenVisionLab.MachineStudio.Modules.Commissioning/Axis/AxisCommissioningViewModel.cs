using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;

internal sealed record AxisCommissioningProjection(
    AxisSnapshot? Snapshot,
    VirtualAxisDefinition? Definition,
    bool HasSelectedAxisStage,
    bool IsRunMode,
    bool IsApplyingProject,
    bool IsValidationBusy,
    bool RuntimeDefinitionDirty,
    bool IsRunning,
    SimulationControlOwner ControlOwner,
    bool AutomaticRunActive,
    bool SequenceRunActive);

/// <summary>
/// Owns the presentation state and command policy for manual axis commissioning.
/// The parent view model supplies the selected runtime snapshot and dispatches
/// commands into the simulation engine; this type owns no project or engine state.
/// </summary>
public sealed class AxisCommissioningViewModel : ViewModelBase, IDisposable
{
    private static readonly string[] ModePresentationPropertyNames =
    [
        nameof(CanMoveAxisAbsolute),
        nameof(CanMoveAxisRelative), nameof(CanMoveAxisVelocity), nameof(CanJogAxis)
    ];

    private readonly Func<SimulationCommand, string, Task<SimulationCommandResult>> _dispatch;
    private readonly Action<Exception> _onCommandException;
    private int _disposed;
    private AxisSnapshot? _currentAxis;
    private VirtualAxisDefinition? _currentAxisDefinition;
    private bool _hasSelectedAxisStage;
    private bool _isRunMode;
    private bool _isApplyingProject;
    private bool _isValidationBusy;
    private bool _runtimeDefinitionDirty;
    private bool _isRunning;
    private SimulationControlOwner _controlOwner = SimulationControlOwner.Definition;
    private bool _automaticRunActive;
    private bool _sequenceRunActive;
    private bool _axisJogInteractionActive;
    private string? _axisJogAxisId;
    private Task<SimulationCommandResult>? _axisJogStartTask;
    private string _axisTargetPositionText = string.Empty;
    private string? _axisTargetAxisId;
    private string _axisRelativeDistanceText = "10.000";
    private string _axisCommandVelocityText = "50.000";
    private ICommand? _moveAxisAbsoluteCommand;
    private ICommand? _moveAxisRelativeCommand;
    private ICommand? _moveAxisVelocityCommand;
    private ICommand? _beginAxisJogNegativeCommand;
    private ICommand? _beginAxisJogPositiveCommand;
    private ICommand? _endAxisJogCommand;
    private ICommand? _homeAxisCommand;
    private ICommand? _stopAxisMotionCommand;
    private AxisCommissioningProjection? _lastProjection;

    public AxisCommissioningViewModel(
        Func<SimulationCommand, string, Task<SimulationCommandResult>> dispatch,
        Action<Exception> onCommandException)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _onCommandException = onCommandException ?? throw new ArgumentNullException(nameof(onCommandException));
    }

    /// <summary>
    /// 모듈에서 쓰는 생성자(1-c1). 명령은 셸 창구로 보내고, 셸이 고른 것 · 실행 상태가 바뀌었다고 알릴 때마다 투영을 다시 만든다.
    /// 셸의 레시피 적용 · 검증 · 정의 미적용 상태는 창구의 IsBusy 하나로 받는다(수동 명령을 막는 조건으로만 쓴다).
    /// </summary>
    public AxisCommissioningViewModel(IStudioHost host)
        : this((command, actionKey) => host.Commands.SendAsync(command, actionKey, StudioCommandTarget.Axis), host.Commands.ReportException)
    {
        _host = host;
        host.RunState.Changed += OnHostChanged;
        // 목표 · 조그 값이 맞는지가 바뀌면 속성 칸 이동 단추를 다시 판정한다(전에는 셸이 같은 일을 했다).
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(IsAxisTargetPositionValid) or nameof(IsAxisRelativeDistanceValid)) _inspectorMotionCommand?.RaiseCanExecuteChanged();
        };
        ApplyFromHost();
    }

    private readonly IStudioHost? _host;
    private RelayCommand? _inspectorMotionCommand;
    private RelayCommand? _resetInspectorInputsCommand;
    public ICommand ResetInspectorInputsCommand => _resetInspectorInputsCommand ??= new(_ => ResetInspectorInputs());

    private void OnHostChanged(object? sender, EventArgs e) => ApplyFromHost();

    internal void ApplyFromHost()
    {
        if (_host is not { } host || IsDisposed) return;
        var run = host.RunState;
        var selection = host.Selection;
        ApplyProjection(new AxisCommissioningProjection(run.CurrentAxis, selection.Axis, selection.IsAxisStage, run.IsRunMode,
            run.IsBusy, IsValidationBusy: false, RuntimeDefinitionDirty: false, run.IsRunning, run.ControlOwner, run.IsAutomaticRunActive, run.IsSequenceRunning));
        _inspectorMotionCommand?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(InspectorPositionText));
        OnPropertyChanged(nameof(InspectorTargetRangeText));
        OnPropertyChanged(nameof(TeachingNames));
        OnPropertyChanged(nameof(TeachingName));
        _teachCurrentCommand?.RaiseCanExecuteChanged();
    }

    private string _teachingName = string.Empty;
    private RelayCommand? _teachCurrentCommand;

    /// <summary>단일 부품 확인 [현재값 티칭]이 고를 수 있는 고른 축의 티칭 위치 이름(저장 순서).</summary>
    public IReadOnlyList<string> TeachingNames => _host?.Selection.Axis?.TeachingPositions?.Keys.ToArray() ?? [];

    /// <summary>[현재값 티칭]이 바꿀 위치 이름. 고른 이름이 목록에 없으면 첫 이름이다.</summary>
    public string TeachingName
    {
        get => TeachingNames.Contains(_teachingName) ? _teachingName : TeachingNames.FirstOrDefault() ?? string.Empty;
        set { if (SetProperty(ref _teachingName, value ?? string.Empty)) _teachCurrentCommand?.RaiseCanExecuteChanged(); }
    }

    /// <summary>
    /// 단일 부품 확인 [현재값 티칭]: 수동 조작을 멈추고 고른 이름의 티칭 위치를 축 현재 위치로 바꾼다.
    /// 수동 조작 중(실행 모드)이라 되돌리기 기록은 남지 않는다(1-c3 전 셸 동작과 같다, IStudioEditing.RecordFromMachine).
    /// </summary>
    public ICommand TeachCurrentCommand => _teachCurrentCommand ??= new RelayCommand(
        _ => _ = TeachCurrentAsync(),
        _ => CanTeachCurrent(),
        useCommandManagerRequery: false);

    private bool CanTeachCurrent() => _host is { Commands.CanRunManualAction: true } && _hasSelectedAxisStage && TeachingName.Length > 0;

    private Task TeachCurrentAsync() => _host is { } host && CanTeachCurrent()
        ? host.Commands.RunManualActionAsync(async () =>
        {
            var name = TeachingName;
            await host.Commands.PauseManualControlAsync();
            if (host.Selection.Axis is not { } axis || host.RunState.CurrentAxis?.Position is not { } position || name.Length == 0) return;
            host.Editing.RecordFromMachine(_ =>
            {
                axis.TeachingPositions ??= new Dictionary<string, double>(StringComparer.Ordinal);
                if (axis.TeachingPositions.TryGetValue(name, out var previous) && previous == position) return false;
                axis.TeachingPositions[name] = position;
                return true;
            });
        })
        : Task.CompletedTask;

    /// <summary>속성 칸 머리의 [원점 위치 이동] · [목표 위치로 이동] · [JOG −] · [JOG +](매개변수 home · target · jog- · jog+). 셸 수동 단추와 같은 순서(진행 중 표시 → 수동 조작 준비)를 거친다.</summary>
    public ICommand InspectorMotionCommand => _inspectorMotionCommand ??= new RelayCommand(
        parameter => _ = RunInspectorMotionAsync(parameter as string),
        parameter => CanRunInspectorMotion(parameter as string),
        useCommandManagerRequery: false);

    private bool CanRunInspectorMotion(string? action) =>
        _host is { Commands.CanRunManualAction: true } && _hasSelectedAxisStage && action switch
        {
            "home" => true,
            "target" => IsAxisTargetPositionValid,
            "jog-" or "jog+" => IsAxisRelativeDistanceValid,
            _ => false
        };

    private Task RunInspectorMotionAsync(string? action) =>
        _host is { } host && action is not null && CanRunInspectorMotion(action) ? host.Commands.RunManualActionAsync(() => ExecuteInspectorMotionAsync(action)) : Task.CompletedTask;

    /// <summary>속성 칸 머리의 목표 범위 안내(축 정의의 소프트 한계, 없으면 0~300).</summary>
    public string InspectorTargetRangeText => _currentAxisDefinition is not { } axis ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("목표 위치 · {0}~{1} {2}"),
            (axis.SoftLimitMin ?? 0).ToString("0.###", CultureInfo.CurrentCulture), (axis.SoftLimitMax ?? 300).ToString("0.###", CultureInfo.CurrentCulture), CurrentAxisUnit);

    public bool HasCurrentAxis => _currentAxis is not null;
    public bool HasSelectedAxisStage => _hasSelectedAxisStage;
    public string CurrentAxisName => _currentAxis?.Name ?? OpenVisionLanguageService.T("Shell.NoAxis");
    public string CurrentAxisStateText => _currentAxis is null
        ? OpenVisionLanguageService.T("Shell.Unavailable")
        : LocalizeRuntimeState(_currentAxis.State.ToString());
    public string CurrentAxisPositionText => _currentAxis is null
        ? "—"
        : $"{_currentAxis.Position:F3} {CurrentAxisUnit}";
    public string CurrentAxisVelocityText => _currentAxis is null
        ? "—"
        : $"{_currentAxis.Velocity:F3} {CurrentAxisUnit}/s";
    public string CurrentAxisHomeText => _currentAxisDefinition is null
        ? "—"
        : $"{_currentAxisDefinition.HomePosition:F3} {CurrentAxisUnit}";
    public string CurrentAxisLimitsText => _currentAxisDefinition is null
        ? "—"
        : $"{_currentAxisDefinition.SoftLimitMin ?? 0:F3} … {_currentAxisDefinition.SoftLimitMax ?? 300:F3} {CurrentAxisUnit}";
    public string CurrentAxisFollowingErrorText => _currentAxis is null
        ? "—"
        : $"{_currentAxis.FollowingError:F3} / {_currentAxis.FollowingErrorLimit:F3} {CurrentAxisUnit}";
    public string CurrentAxisDriveTuningText => _currentAxis is null
        ? "—"
        : string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Axis.DriveTuningFormat"),
            _currentAxis.MaximumVelocity,
            _currentAxis.Acceleration,
            _currentAxis.Deceleration,
            CurrentAxisUnit);
    public bool IsCurrentAxisDriveAlarmActive => _currentAxis?.DriveAlarmActive == true;
    public string CurrentAxisDriveAlarmText => _currentAxis is null
        ? "—"
        : OpenVisionLanguageService.T(
            IsCurrentAxisDriveAlarmActive ? "Axis.DriveAlarmActive" : "Axis.DriveAlarmReady");
    public string CurrentAxisUnitText => CurrentAxisUnit;
    public string CurrentAxisVelocityUnitText => $"{CurrentAxisUnit}/s";

    public string AxisTargetPositionText
    {
        get => _axisTargetPositionText;
        set
        {
            if (IsDisposed || !SetProperty(ref _axisTargetPositionText, value ?? string.Empty))
            {
                return;
            }

            OnPropertyChanged(nameof(IsAxisTargetPositionValid));
            OnPropertyChanged(nameof(HasAxisTargetPositionError));
            OnPropertyChanged(nameof(AxisTargetPositionValidationText));
            OnPropertyChanged(nameof(CanMoveAxisAbsolute));
            InvalidateCommands();
        }
    }

    public bool IsAxisTargetPositionValid => TryGetAxisTargetPosition(out _);
    public bool HasAxisTargetPositionError => HasSelectedAxisStage
        && _currentAxis is not null
        && !IsAxisTargetPositionValid;
    public string AxisTargetPositionValidationText
    {
        get
        {
            if (!HasSelectedAxisStage || _currentAxis is null)
            {
                return string.Empty;
            }

            if (!TryParseAxisTargetPosition(out var target))
            {
                return OpenVisionLanguageService.T("Axis.TargetInvalid");
            }

            var minimum = _currentAxisDefinition?.SoftLimitMin ?? 0;
            var maximum = _currentAxisDefinition?.SoftLimitMax ?? 300;
            return target < minimum || target > maximum
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Axis.TargetOutOfRange"),
                    minimum,
                    maximum,
                    CurrentAxisUnit)
                : string.Empty;
        }
    }

    public string AxisRelativeDistanceText
    {
        get => _axisRelativeDistanceText;
        set
        {
            if (IsDisposed || !SetProperty(ref _axisRelativeDistanceText, value ?? string.Empty))
            {
                return;
            }

            OnPropertyChanged(nameof(IsAxisRelativeDistanceValid));
            OnPropertyChanged(nameof(HasAxisRelativeDistanceError));
            OnPropertyChanged(nameof(AxisRelativeDistanceValidationText));
            OnPropertyChanged(nameof(CanMoveAxisRelative));
            InvalidateCommands();
        }
    }

    public bool IsAxisRelativeDistanceValid => TryGetAxisRelativeDistance(out _);
    public bool HasAxisRelativeDistanceError => HasSelectedAxisStage
        && _currentAxis is not null
        && !IsAxisRelativeDistanceValid;
    public string AxisRelativeDistanceValidationText => HasAxisRelativeDistanceError
        ? OpenVisionLanguageService.T("Axis.RelativeInvalid")
        : string.Empty;

    public string AxisCommandVelocityText
    {
        get => _axisCommandVelocityText;
        set
        {
            if (IsDisposed || !SetProperty(ref _axisCommandVelocityText, value ?? string.Empty))
            {
                return;
            }

            OnPropertyChanged(nameof(IsAxisCommandVelocityValid));
            OnPropertyChanged(nameof(HasAxisCommandVelocityError));
            OnPropertyChanged(nameof(AxisCommandVelocityValidationText));
            OnPropertyChanged(nameof(CanMoveAxisVelocity));
            InvalidateCommands();
        }
    }

    public bool IsAxisCommandVelocityValid => TryGetAxisCommandVelocity(out _);
    public bool HasAxisCommandVelocityError => HasSelectedAxisStage
        && _currentAxis is not null
        && !IsAxisCommandVelocityValid;
    public string AxisCommandVelocityValidationText
    {
        get
        {
            if (!HasAxisCommandVelocityError)
            {
                return string.Empty;
            }

            if (!TryParseAxisCommandVelocity(out var velocity) || velocity == 0)
            {
                return OpenVisionLanguageService.T("Axis.VelocityInvalid");
            }

            return string.Format(
                CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Axis.VelocityOutOfRange"),
                _currentAxisDefinition?.MaxVelocity ?? 0,
                CurrentAxisVelocityUnitText);
        }
    }

    public bool IsCurrentAxisInterlocked => _currentAxis?.State == AxisState.Error;
    public string CurrentAxisInterlockText => _currentAxis is null
        ? "—"
        : OpenVisionLanguageService.T(
            IsCurrentAxisInterlocked ? "Axis.InterlockBlocked" : "Axis.InterlockReady");
    public string AxisCommissioningHintText => _currentAxis is null
        ? OpenVisionLanguageService.T("Axis.NoAxisHint")
        : IsCurrentAxisDriveAlarmActive
            ? OpenVisionLanguageService.T("Axis.ClearDriveAlarmHint")
            : IsCurrentAxisInterlocked
                ? OpenVisionLanguageService.T("Axis.ClearInterlockHint")
                : _controlOwner == SimulationControlOwner.Manual && _isRunning
                    ? OpenVisionLanguageService.T("Axis.ManualVelocityMoveHint")
                    : _isRunning || _automaticRunActive || _sequenceRunActive
                        ? OpenVisionLanguageService.T("Axis.ResetForManualHint")
                        : OpenVisionLanguageService.T("Axis.VelocityMoveStartManualHint");

    public bool CanJogAxis => CanUseManualAxis
        && (_axisJogInteractionActive || _currentAxis?.State != AxisState.Moving);
    public bool CanMoveAxisAbsolute => !IsDisposed && CanUseManualAxis
        && !_axisJogInteractionActive
        && _currentAxis?.State != AxisState.Moving
        && TryGetAxisTargetPosition(out _);
    public bool CanMoveAxisRelative => !IsDisposed && CanUseManualAxis
        && !_axisJogInteractionActive
        && _currentAxis?.State != AxisState.Moving
        && TryGetAxisRelativeDistance(out _);
    public bool CanMoveAxisVelocity => !IsDisposed && CanUseManualAxis
        && !_axisJogInteractionActive
        && _currentAxis?.State != AxisState.Moving
        && TryGetAxisCommandVelocity(out _);

    public ICommand MoveAxisAbsoluteCommand => _moveAxisAbsoluteCommand ??=
        new AsyncRelayCommand(
            async _ =>
            {
                if (!IsDisposed && _currentAxis is not null && TryGetAxisTargetPosition(out var target))
                {
                    await _dispatch(
                        new MoveAbsoluteCommand(_currentAxis.Id, target),
                        "Axis.ActionMove");
                }
            },
            _ => CanMoveAxisAbsolute,
            _onCommandException,
            useCommandManagerRequery: false);

    public ICommand MoveAxisRelativeCommand => _moveAxisRelativeCommand ??=
        new AsyncRelayCommand(
            async _ =>
            {
                if (!IsDisposed && _currentAxis is not null && TryGetAxisRelativeDistance(out var distance))
                {
                    await _dispatch(
                        new MoveRelativeCommand(_currentAxis.Id, distance),
                        "Axis.ActionMoveRelative");
                }
            },
            _ => CanMoveAxisRelative,
            _onCommandException,
            useCommandManagerRequery: false);

    public ICommand MoveAxisVelocityCommand => _moveAxisVelocityCommand ??=
        new AsyncRelayCommand(
            async _ =>
            {
                if (!IsDisposed && _currentAxis is not null && TryGetAxisCommandVelocity(out var velocity))
                {
                    await _dispatch(
                        new MoveVelocityCommand(_currentAxis.Id, velocity),
                        "Axis.ActionMoveVelocity");
                }
            },
            _ => CanMoveAxisVelocity,
            _onCommandException,
            useCommandManagerRequery: false);

    public ICommand BeginAxisJogNegativeCommand => _beginAxisJogNegativeCommand ??= new RelayCommand(
        _ => BeginAxisJog(AxisJogDirection.Negative),
        _ => CanJogAxis,
        useCommandManagerRequery: false);

    public ICommand BeginAxisJogPositiveCommand => _beginAxisJogPositiveCommand ??= new RelayCommand(
        _ => BeginAxisJog(AxisJogDirection.Positive),
        _ => CanJogAxis,
        useCommandManagerRequery: false);

    public ICommand EndAxisJogCommand => _endAxisJogCommand ??= new AsyncRelayCommand(
        async _ => await EndAxisJogAsync(),
        _ => !IsDisposed && _axisJogInteractionActive,
        _onCommandException,
        useCommandManagerRequery: false);

    public ICommand HomeAxisCommand => _homeAxisCommand ??= new AsyncRelayCommand(
        async _ =>
        {
            if (!IsDisposed && _currentAxis is not null)
            {
                await _dispatch(
                    new OpenVisionLab.Machine.Simulation.Commands.HomeAxisCommand(_currentAxis.Id),
                    "Axis.ActionHome");
            }
        },
        _ => CanUseManualAxis
            && !_axisJogInteractionActive
            && _currentAxis?.State != AxisState.Moving,
        _onCommandException,
        useCommandManagerRequery: false);

    public ICommand StopAxisMotionCommand => _stopAxisMotionCommand ??= new AsyncRelayCommand(
        async _ => await StopAxisMotionAsync(),
        _ => CanUseManualAxis &&
            (_axisJogInteractionActive || _currentAxis?.State == AxisState.Moving),
        _onCommandException,
        useCommandManagerRequery: false);

    internal void ApplyProjection(
        AxisCommissioningProjection projection,
        bool invalidateCommands = true)
    {
        if (IsDisposed)
        {
            return;
        }

        var isModeOnlyChange = IsModeOnlyChange(_lastProjection, projection);
        _lastProjection = projection;
        var axisChanged = !string.Equals(
            _currentAxis?.Id,
            projection.Snapshot?.Id,
            StringComparison.Ordinal);

        _currentAxis = projection.Snapshot;
        _currentAxisDefinition = projection.Definition;
        _hasSelectedAxisStage = projection.HasSelectedAxisStage;
        _isRunMode = projection.IsRunMode;
        _isApplyingProject = projection.IsApplyingProject;
        _isValidationBusy = projection.IsValidationBusy;
        _runtimeDefinitionDirty = projection.RuntimeDefinitionDirty;
        _isRunning = projection.IsRunning;
        _controlOwner = projection.ControlOwner;
        _automaticRunActive = projection.AutomaticRunActive;
        _sequenceRunActive = projection.SequenceRunActive;

        if (_axisJogInteractionActive && (axisChanged || !CanUseManualAxis))
        {
            EndAxisJogCommand.Execute(null);
        }

        if (axisChanged && _currentAxis is not null)
        {
            _axisTargetAxisId = _currentAxis.Id;
            _axisTargetPositionText = _currentAxis.Position.ToString("F3", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(AxisTargetPositionText));
        }

        if (isModeOnlyChange)
        {
            NotifyModeProjectionChanged(invalidateCommands);
        }
        else
        {
            NotifyProjectionChanged(invalidateCommands);
        }
    }

    internal void InvalidateCommands()
    {
        RaiseCanExecuteChanged(_moveAxisAbsoluteCommand);
        RaiseCanExecuteChanged(_moveAxisRelativeCommand);
        RaiseCanExecuteChanged(_moveAxisVelocityCommand);
        RaiseCanExecuteChanged(_beginAxisJogNegativeCommand);
        RaiseCanExecuteChanged(_beginAxisJogPositiveCommand);
        RaiseCanExecuteChanged(_endAxisJogCommand);
        RaiseCanExecuteChanged(_homeAxisCommand);
        RaiseCanExecuteChanged(_stopAxisMotionCommand);
    }

    internal bool BeginAxisJog(AxisJogDirection direction)
    {
        if (IsDisposed || !CanJogAxis || _axisJogInteractionActive || _currentAxis is null)
        {
            return false;
        }

        _axisJogInteractionActive = true;
        _axisJogAxisId = _currentAxis.Id;
        _axisJogStartTask = _dispatch(
            new JogAxisCommand(_axisJogAxisId, direction),
            direction == AxisJogDirection.Positive
                ? "Axis.ActionJogPositive"
                : "Axis.ActionJogNegative");
        NotifyProjectionChanged();
        return true;
    }

    internal Task EndAxisJogAsync()
    {
        if (IsDisposed || !_axisJogInteractionActive || _axisJogAxisId is null || _axisJogStartTask is null)
        {
            return Task.CompletedTask;
        }

        _axisJogInteractionActive = false;
        var axisId = _axisJogAxisId;
        var startTask = _axisJogStartTask;
        _axisJogAxisId = null;
        _axisJogStartTask = null;
        NotifyProjectionChanged();
        return StopAxisJogAfterStartAsync(axisId, startTask);
    }

    /// <summary>
    /// 위치 티칭 탭의 목표 미세 조정(시안 teachNudge, 매개변수 "-0.1" · "0.1"). 목표 칸 값만 바꾸고 축은 움직이지 않는다.
    /// 결과가 소프트 리밋 밖이면 리밋 값에서 멈춘다. 목표 칸이 숫자가 아니면 아무것도 하지 않는다.
    /// </summary>
    public ICommand NudgeAxisTargetCommand => _nudgeAxisTargetCommand ??= new RelayCommand(
        parameter =>
        {
            if (IsDisposed || _currentAxisDefinition is null || !TryParseAxisTargetPosition(out var target)
                || !double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var delta)) return;
            var next = Math.Round(target + delta, 6);
            next = Math.Clamp(next, _currentAxisDefinition.SoftLimitMin ?? 0, _currentAxisDefinition.SoftLimitMax ?? 300);
            AxisTargetPositionText = next.ToString("0.###", CultureInfo.InvariantCulture);
        },
        parameter => !IsDisposed && _currentAxisDefinition is not null && TryGetAxisTargetPosition(out var _));

    /// <summary>시안 teachCurrent: 시뮬레이션 축의 현재 위치를 목표 칸에 넣는다. 축은 움직이지 않는다.</summary>
    public ICommand UseCurrentPositionAsTargetCommand => _useCurrentPositionAsTargetCommand ??= new RelayCommand(
        _ => { if (!IsDisposed && _currentAxis is not null) AxisTargetPositionText = Math.Round(_currentAxis.Position, 3).ToString("0.###", CultureInfo.InvariantCulture); },
        _ => !IsDisposed && _currentAxis is not null);
    private ICommand? _nudgeAxisTargetCommand;
    private ICommand? _useCurrentPositionAsTargetCommand;

    internal double? InspectorCurrentPosition => _currentAxis?.Position;
    public string InspectorPositionText => _currentAxis is null ? "—" : $"{_currentAxis.Position:0.0} {CurrentAxisUnit}";
    public void ResetInspectorInputs()
    {
        if (IsDisposed || _currentAxisDefinition is null) return;
        AxisTargetPositionText = (_currentAxisDefinition.TeachingPositions?.GetValueOrDefault("검사 위치") ?? _currentAxisDefinition.HomePosition).ToString("0.###", CultureInfo.InvariantCulture);
        AxisRelativeDistanceText = "10";
    }

    internal Task ExecuteInspectorMotionAsync(string action)
    {
        if (!CanUseManualAxis || _currentAxis is null || _currentAxisDefinition is null) return Task.CompletedTask;
        if (action == "home")
            return _dispatch(new MoveAbsoluteCommand(_currentAxis.Id, _currentAxisDefinition.HomePosition), "Axis.ActionMoveAbsolute");
        if (action == "target" && TryGetAxisTargetPosition(out var target))
            return _dispatch(new MoveAbsoluteCommand(_currentAxis.Id, target), "Axis.ActionMoveAbsolute");
        if (action is "jog-" or "jog+" && TryGetAxisRelativeDistance(out var distance))
            return _dispatch(new MoveRelativeCommand(_currentAxis.Id, action == "jog-" ? -Math.Abs(distance) : Math.Abs(distance)), "Axis.ActionMoveRelative");
        return Task.CompletedTask;
    }

    internal void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(CurrentAxisName));
        OnPropertyChanged(nameof(CurrentAxisStateText));
        OnPropertyChanged(nameof(CurrentAxisPositionText));
        OnPropertyChanged(nameof(CurrentAxisVelocityText));
        OnPropertyChanged(nameof(CurrentAxisHomeText));
        OnPropertyChanged(nameof(CurrentAxisLimitsText));
        OnPropertyChanged(nameof(CurrentAxisFollowingErrorText));
        OnPropertyChanged(nameof(CurrentAxisDriveTuningText));
        OnPropertyChanged(nameof(CurrentAxisDriveAlarmText));
        OnPropertyChanged(nameof(CurrentAxisUnitText));
        OnPropertyChanged(nameof(CurrentAxisVelocityUnitText));
        OnPropertyChanged(nameof(AxisTargetPositionValidationText));
        OnPropertyChanged(nameof(AxisRelativeDistanceValidationText));
        OnPropertyChanged(nameof(AxisCommandVelocityValidationText));
        OnPropertyChanged(nameof(CurrentAxisInterlockText));
        OnPropertyChanged(nameof(AxisCommissioningHintText));
    }

    private bool CanUseManualAxis => !IsDisposed
        && _isRunMode
        && !_isApplyingProject
        && !_isValidationBusy
        && !_runtimeDefinitionDirty
        && _isRunning
        && _controlOwner == SimulationControlOwner.Manual
        && _hasSelectedAxisStage
        && !IsCurrentAxisInterlocked
        && _currentAxis is not null;

    private string CurrentAxisUnit => string.IsNullOrWhiteSpace(_currentAxisDefinition?.Unit)
        ? "mm"
        : _currentAxisDefinition.Unit;

    private bool TryGetAxisTargetPosition(out double target)
    {
        target = default;
        if (_currentAxis is null || _currentAxisDefinition is null || !TryParseAxisTargetPosition(out target))
        {
            return false;
        }

        var minimum = _currentAxisDefinition.SoftLimitMin ?? 0;
        var maximum = _currentAxisDefinition.SoftLimitMax ?? 300;
        return target >= minimum && target <= maximum;
    }

    private bool TryParseAxisTargetPosition(out double target) =>
        (double.TryParse(_axisTargetPositionText, NumberStyles.Float, CultureInfo.CurrentCulture, out target)
         || double.TryParse(_axisTargetPositionText, NumberStyles.Float, CultureInfo.InvariantCulture, out target))
        && double.IsFinite(target);

    private bool TryGetAxisRelativeDistance(out double distance) =>
        (double.TryParse(_axisRelativeDistanceText, NumberStyles.Float, CultureInfo.CurrentCulture, out distance)
         || double.TryParse(_axisRelativeDistanceText, NumberStyles.Float, CultureInfo.InvariantCulture, out distance))
        && double.IsFinite(distance)
        && distance != 0;

    private bool TryGetAxisCommandVelocity(out double velocity)
    {
        velocity = default;
        return _currentAxisDefinition is not null
            && TryParseAxisCommandVelocity(out velocity)
            && velocity != 0
            && Math.Abs(velocity) <= _currentAxisDefinition.MaxVelocity;
    }

    private bool TryParseAxisCommandVelocity(out double velocity) =>
        (double.TryParse(_axisCommandVelocityText, NumberStyles.Float, CultureInfo.CurrentCulture, out velocity)
         || double.TryParse(_axisCommandVelocityText, NumberStyles.Float, CultureInfo.InvariantCulture, out velocity))
        && double.IsFinite(velocity);

    private async Task StopAxisJogAfterStartAsync(
        string axisId,
        Task<SimulationCommandResult> startTask)
    {
        var startResult = await startTask;
        if (startResult.IsAccepted && !IsDisposed)
        {
            await _dispatch(
                new StopAxisCommand(axisId),
                "Axis.ActionStop");
        }
    }

    private Task StopAxisMotionAsync()
    {
        if (IsDisposed)
        {
            return Task.CompletedTask;
        }

        if (_axisJogInteractionActive)
        {
            return EndAxisJogAsync();
        }

        return _currentAxis is null
            ? Task.CompletedTask
            : _dispatch(
                new StopAxisCommand(_currentAxis.Id),
                "Axis.ActionStop");
    }

    private void NotifyProjectionChanged(bool invalidateCommands = true)
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasCurrentAxis));
        OnPropertyChanged(nameof(HasSelectedAxisStage));
        OnPropertyChanged(nameof(CurrentAxisName));
        OnPropertyChanged(nameof(CurrentAxisStateText));
        OnPropertyChanged(nameof(CurrentAxisPositionText));
        OnPropertyChanged(nameof(CurrentAxisVelocityText));
        OnPropertyChanged(nameof(CurrentAxisHomeText));
        OnPropertyChanged(nameof(CurrentAxisLimitsText));
        OnPropertyChanged(nameof(CurrentAxisFollowingErrorText));
        OnPropertyChanged(nameof(CurrentAxisDriveTuningText));
        OnPropertyChanged(nameof(IsCurrentAxisDriveAlarmActive));
        OnPropertyChanged(nameof(CurrentAxisDriveAlarmText));
        OnPropertyChanged(nameof(CurrentAxisUnitText));
        OnPropertyChanged(nameof(CurrentAxisVelocityUnitText));
        OnPropertyChanged(nameof(IsAxisTargetPositionValid));
        OnPropertyChanged(nameof(HasAxisTargetPositionError));
        OnPropertyChanged(nameof(AxisTargetPositionValidationText));
        OnPropertyChanged(nameof(IsAxisRelativeDistanceValid));
        OnPropertyChanged(nameof(HasAxisRelativeDistanceError));
        OnPropertyChanged(nameof(AxisRelativeDistanceValidationText));
        OnPropertyChanged(nameof(IsAxisCommandVelocityValid));
        OnPropertyChanged(nameof(HasAxisCommandVelocityError));
        OnPropertyChanged(nameof(AxisCommandVelocityValidationText));
        OnPropertyChanged(nameof(IsCurrentAxisInterlocked));
        OnPropertyChanged(nameof(CurrentAxisInterlockText));
        OnPropertyChanged(nameof(AxisCommissioningHintText));
        OnPropertyChanged(nameof(CanMoveAxisAbsolute));
        OnPropertyChanged(nameof(CanMoveAxisRelative));
        OnPropertyChanged(nameof(CanMoveAxisVelocity));
        OnPropertyChanged(nameof(CanJogAxis));
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    private void NotifyModeProjectionChanged(bool invalidateCommands)
    {
        if (IsDisposed)
        {
            return;
        }

        foreach (var propertyName in ModePresentationPropertyNames)
        {
            OnPropertyChanged(propertyName);
        }

        if (invalidateCommands)
        {
            InvalidateCommands();
        }
    }

    private static bool IsModeOnlyChange(
        AxisCommissioningProjection? previous,
        AxisCommissioningProjection current)
    {
        if (previous is null || previous.IsRunMode == current.IsRunMode)
        {
            return false;
        }

        return (previous with { IsRunMode = current.IsRunMode }) == current;
    }

    private static string LocalizeRuntimeState(string state) =>
        OpenVisionLanguageService.T($"Equipment.State.{state}", state, state);

    private static void RaiseCanExecuteChanged(ICommand? command)
    {
        switch (command)
        {
            case AsyncRelayCommand asyncCommand:
                asyncCommand.RaiseCanExecuteChanged();
                break;
            case RelayCommand relayCommand:
                relayCommand.RaiseCanExecuteChanged();
                break;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _axisJogInteractionActive = false;
        _axisJogAxisId = null;
        _axisJogStartTask = null;
        if (_host is not null) _host.RunState.Changed -= OnHostChanged;
        InvalidateCommands();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
}
