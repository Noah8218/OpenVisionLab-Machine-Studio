using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.Devices;

/// <summary>
/// 수동 조작 탭의 장치 칸(센서 강제 · 실린더 · 컨베이어, 1-c2). 셸의 ManualEquipmentCommissioningViewModel에서 장치 명령과 그 판정 · 안내 글을 옮겼다.
/// 수동 조작 흐름(시작 · 멈춤 · 진입 잠금)은 카메라 촬영 같은 공개 기능도 쓰므로 셸에 남고, 이 화면 모델은 창구로만 묻는다:
/// 흐름이 장치 명령을 받을 수 있는지(IStudioCommands.CanSendDeviceCommand), 지금 실행 상태 · 고른 부품 · 엔진 스냅숏.
/// 셸이 투영을 갱신할 때(IStudioRunState.Changed) 판정을 다시 하고 바인딩을 모두 다시 읽게 한다.
/// </summary>
public sealed class DeviceManualViewModel : ViewModelBase, IDisposable
{
    private readonly IStudioHost _host;
    private readonly List<AsyncRelayCommand> _commands = [];
    private bool _disposed;

    public DeviceManualViewModel(IStudioHost host)
    {
        _host = host;
        ForceSensorOnCommand = Create(() => SetSensorForceAsync(true), () => CanForceSensorOn);
        ForceSensorOffCommand = Create(() => SetSensorForceAsync(false), () => CanForceSensorOff);
        ClearSensorForceCommand = Create(() => SetSensorForceAsync(null), () => CanClearSensorForce);
        ExtendCylinderCommand = Create(() => SetCylinderAsync(true), () => CanExtendCylinder);
        RetractCylinderCommand = Create(() => SetCylinderAsync(false), () => CanRetractCylinder);
        RunConveyorForwardCommand = Create(() => SetConveyorAsync(true, ConveyorDirection.Forward), () => CanRunConveyorForward);
        RunConveyorReverseCommand = Create(() => SetConveyorAsync(true, ConveyorDirection.Reverse), () => CanRunConveyorReverse);
        StopConveyorCommand = Create(() => SetConveyorAsync(false, CurrentConveyor?.ConveyorDirection ?? ConveyorDirection.Forward), () => CanStopConveyor);
        host.RunState.Changed += OnHostChanged;
    }

    public ICommand ForceSensorOnCommand { get; }
    public ICommand ForceSensorOffCommand { get; }
    public ICommand ClearSensorForceCommand { get; }
    public ICommand ExtendCylinderCommand { get; }
    public ICommand RetractCylinderCommand { get; }
    public ICommand RunConveyorForwardCommand { get; }
    public ICommand RunConveyorReverseCommand { get; }
    public ICommand StopConveyorCommand { get; }

    private IStudioRunState Run => _host.RunState;
    private SimulationSnapshot? Snapshot => Run.Snapshot;
    private bool IsReady => !_disposed && Snapshot is not null;

    // 셸 판정과 같다: 흐름이 받을 수 있고(시작 중 · 종료 요청 아님) 장치별 조건이 참일 때만 누를 수 있다.
    private bool CanSend(bool deviceGate) => IsReady && _host.Commands.CanSendDeviceCommand && deviceGate;

    private bool CanUseManualDevice => Run.IsRunMode && !Run.IsBusy && Run.ControlOwner == SimulationControlOwner.Manual;

    private string? SelectedComponentId => _host.Selection.Component?.Id;
    private LayoutComponentKind? SelectedKind => _host.Selection.Component?.Kind;

    private LayoutComponentSnapshot? Find(LayoutComponentKind kind) =>
        SelectedKind == kind && Snapshot is { } snapshot
            ? snapshot.LayoutComponents.FirstOrDefault(component => string.Equals(component.Id, SelectedComponentId, StringComparison.Ordinal) && component.Kind == kind)
            : null;

    private LayoutComponentSnapshot? CurrentSensor => Find(LayoutComponentKind.DigitalSensor);
    private LayoutComponentSnapshot? CurrentCylinder => Find(LayoutComponentKind.PneumaticCylinder);
    private LayoutComponentSnapshot? CurrentConveyor => Find(LayoutComponentKind.Conveyor);

    private DigitalSignalSnapshot? CurrentSensorSignal => CurrentSensor?.SensorOutputChannelId is { } channelId && Snapshot is { } snapshot
        ? snapshot.Signals.FirstOrDefault(signal => string.Equals(signal.Id, channelId, StringComparison.Ordinal))
        : null;

    private string ManualHint(string prefix, bool hasDevice, bool blocked, string blockedKey) => !hasDevice
        ? OpenVisionLanguageService.T($"{prefix}.No{prefix}Hint")
        : blocked
            ? OpenVisionLanguageService.T(blockedKey)
            : Run.ControlOwner == SimulationControlOwner.Manual
                ? OpenVisionLanguageService.T(Run.IsRunning ? $"{prefix}.ManualRunningHint" : $"{prefix}.ManualPausedHint")
                : Run.IsRunning || Run.IsAutomaticRunActive || Run.IsSequenceRunning
                    ? OpenVisionLanguageService.T($"{prefix}.ResetForManualHint")
                    : OpenVisionLanguageService.T($"{prefix}.StartManualHint");

    // 센서
    public bool HasSelectedDigitalSensor => IsReady && CurrentSensor is not null;
    public bool IsCurrentSensorFaulted => IsReady && CurrentSensor?.SensorOutputChannelId is { } channelId
        && Snapshot!.GetFaults().Any(fault => fault.Kind == SimulationFaultKind.StuckDigitalInput && string.Equals(fault.TargetId, channelId, StringComparison.Ordinal));
    public bool IsCurrentSensorManuallyForced => IsReady && !IsCurrentSensorFaulted && CurrentSensorSignal?.OverrideValue.HasValue == true;
    public string CurrentSensorForceText => !HasSelectedDigitalSensor ? string.Empty
        : IsCurrentSensorFaulted ? OpenVisionLanguageService.T("Sensor.FaultOverride")
        : CurrentSensorSignal?.OverrideValue switch
        {
            true => OpenVisionLanguageService.T("Sensor.ForcedOn"),
            false => OpenVisionLanguageService.T("Sensor.ForcedOff"),
            _ => OpenVisionLanguageService.T("Sensor.ForceReleased")
        };
    public string SensorCommissioningHintText => IsReady ? ManualHint("Sensor", CurrentSensor is not null, IsCurrentSensorFaulted, "Sensor.ClearFaultHint") : string.Empty;
    private bool CanUseManualSensor => CanUseManualDevice && !IsCurrentSensorFaulted && CurrentSensor is not null;
    public bool CanForceSensorOn => CanSend(CanUseManualSensor && CurrentSensorSignal?.OverrideValue != true);
    public bool CanForceSensorOff => CanSend(CanUseManualSensor && CurrentSensorSignal?.OverrideValue != false);
    public bool CanClearSensorForce => CanSend(CanUseManualSensor && IsCurrentSensorManuallyForced);

    // 실린더
    public bool HasSelectedPneumaticCylinder => IsReady && CurrentCylinder is not null;
    public bool IsCurrentCylinderInterlocked => IsReady && CurrentCylinder is { } cylinder
        && Snapshot!.GetFaults().Any(fault => fault.Kind == SimulationFaultKind.CylinderTravelBlocked && string.Equals(fault.TargetId, cylinder.Id, StringComparison.Ordinal));
    public string CurrentCylinderInterlockText => IsReady ? OpenVisionLanguageService.T(IsCurrentCylinderInterlocked ? "Cylinder.InterlockBlocked" : "Cylinder.InterlockReady") : string.Empty;
    public string CylinderCommissioningHintText => IsReady ? ManualHint("Cylinder", CurrentCylinder is not null, IsCurrentCylinderInterlocked, "Cylinder.ClearInterlockHint") : string.Empty;
    private bool CanUseManualCylinder => CanUseManualDevice && !IsCurrentCylinderInterlocked && CurrentCylinder is not null;
    public bool CanExtendCylinder => CanSend(CanUseManualCylinder && CurrentCylinder?.CylinderState is not PneumaticCylinderState.Extending and not PneumaticCylinderState.Extended);
    public bool CanRetractCylinder => CanSend(CanUseManualCylinder && CurrentCylinder?.CylinderState is not PneumaticCylinderState.Retracting and not PneumaticCylinderState.Retracted);

    // 컨베이어
    public bool HasSelectedConveyor => IsReady && CurrentConveyor is not null;
    public string ConveyorCommissioningHintText => IsReady ? ManualHint("Conveyor", CurrentConveyor is not null, blocked: false, string.Empty) : string.Empty;
    private bool CanUseManualConveyor => CanUseManualDevice && CurrentConveyor is not null;
    public bool CanRunConveyorForward => CanSend(CanUseManualConveyor && CurrentConveyor is { } conveyor && (conveyor.ConveyorRunning != true || conveyor.ConveyorDirection != ConveyorDirection.Forward));
    public bool CanRunConveyorReverse => CanSend(CanUseManualConveyor && CurrentConveyor is { } conveyor && (conveyor.ConveyorRunning != true || conveyor.ConveyorDirection != ConveyorDirection.Reverse));
    public bool CanStopConveyor => CanSend(CanUseManualConveyor && CurrentConveyor?.ConveyorRunning == true);

    // ---- 단일 부품 확인 패널의 장치 부분(셸 R24EquipmentManualPanel에서 옮김). 단추는 셸 속성 칸 수동 단추 순서(RunManualActionAsync)를 거친다. ----

    private LayoutComponentDefinition? Part => _host.Selection.Component;
    private OpenVisionLab.Machine.Core.Devices.DeviceDefinition? PartDevice => Part?.BehaviorBindingId is { } id
        ? _host.CurrentProject.Devices.FirstOrDefault(device => device.Id == id)
        : null;

    public bool ShowCylinderPart => Part?.Kind == LayoutComponentKind.PneumaticCylinder && PartDevice?.Cylinder is not null;
    public bool ShowConveyorPart => Part?.Kind == LayoutComponentKind.Conveyor && PartDevice?.Conveyor is not null;
    public bool ShowSensorPart => Part?.Kind == LayoutComponentKind.DigitalSensor && PartDevice?.Sensor is not null;
    public bool ShowDigitalIoPart => Part?.Kind == LayoutComponentKind.DigitalIo;
    public bool ShowFeedPositionPart => Part?.Kind == LayoutComponentKind.FeedPosition;

    private SimulationSnapshot? Display => Run.DisplaySnapshot;

    private string SignalText(string? channelId) => Display?.Signals.FirstOrDefault(signal => signal.Id == channelId) is { } signal ? signal.Value ? "ON" : "OFF" : "—";

    /// <summary>고른 장치의 지금 상태 한 줄(실린더는 위치 · 전진/후진 감지, 그 밖은 신호 ON/OFF).</summary>
    public string PartStatusText
    {
        get
        {
            if (Part is not { } part) return "—";
            if (part.Kind == LayoutComponentKind.PneumaticCylinder)
            {
                var current = Display?.LayoutComponents.FirstOrDefault(item => item.Id == part.Id);
                var cylinder = PartDevice?.Cylinder;
                return $"{(current?.MotionProgress ?? 0) * (cylinder?.Stroke ?? 0):0.0} mm · " +
                    OpenVisionLanguageService.T("R24.Extended") + " " + SignalText(cylinder?.ExtendedSensorChannelId) + " · " +
                    OpenVisionLanguageService.T("R24.Retracted") + " " + SignalText(cylinder?.RetractedSensorChannelId);
            }
            return SignalText(part.Kind switch
            {
                LayoutComponentKind.Conveyor => PartDevice?.Conveyor?.RunCommandChannelId,
                LayoutComponentKind.DigitalSensor => PartDevice?.Sensor?.OutputChannelId,
                LayoutComponentKind.DigitalIo => part.BehaviorBindingId,
                _ => null
            });
        }
    }

    /// <summary>장면에 놓인 시료 목록(시료 번호 · X 위치). 없으면 "없음".</summary>
    public string PartProductsText => string.Join(", ", (Display?.LayoutComponents ?? [])
        .Where(component => component.Kind == LayoutComponentKind.Workpiece && component.IsWorkpiecePresent != false)
        .Select(component => $"{component.WorkpieceInstanceId ?? component.Id} X{component.X:0}")) is { Length: > 0 } products
        ? products : OpenVisionLanguageService.T("R24.None");

    private bool HasSample => _host.CurrentProject.Layouts.SelectMany(layout => layout.Components).Any(component => component.Kind == LayoutComponentKind.Workpiece);

    private LayoutComponentDefinition? FeedPositionFor(string conveyorId) => _host.CurrentProject.Layouts.SelectMany(layout => layout.Components)
        .FirstOrDefault(component => component.Kind == LayoutComponentKind.FeedPosition && component.MaterialConveyorId == conveyorId);

    private RelayCommand? _partCommand;

    /// <summary>단일 부품 확인의 장치 단추(매개변수 ext · ret · run · halt · ioOn · ioOff · placeWp · placeAtSensor · clearWp).</summary>
    public ICommand PartCommand => _partCommand ??= new RelayCommand(
        parameter => _ = RunPartActionAsync(parameter as string),
        parameter => CanRunPartAction(parameter as string),
        useCommandManagerRequery: false);

    private bool CanRunPartAction(string? action)
    {
        if (_disposed || !_host.Commands.CanRunManualAction || Part is not { } part) return false;
        return action switch
        {
            "ext" or "ret" => part.Kind == LayoutComponentKind.PneumaticCylinder && !IsCurrentCylinderInterlocked,
            "run" or "halt" => part.Kind == LayoutComponentKind.Conveyor,
            "ioOn" or "ioOff" => part.Kind == LayoutComponentKind.DigitalIo
                && _host.CurrentProject.Channels.Any(channel => channel.Id == part.BehaviorBindingId && channel.Kind == OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalOutput),
            "placeAtSensor" => part.Kind == LayoutComponentKind.DigitalSensor && HasSample,
            "placeWp" => HasSample && (part.Kind == LayoutComponentKind.FeedPosition || part.Kind == LayoutComponentKind.Conveyor && FeedPositionFor(part.Id) is not null),
            "clearWp" => HasSample,
            _ => false
        };
    }

    private Task RunPartActionAsync(string? action) =>
        action is not null && CanRunPartAction(action) ? _host.Commands.RunManualActionAsync(() => ExecutePartActionAsync(action)) : Task.CompletedTask;

    private Task ExecutePartActionAsync(string action)
    {
        if (Part is not { } part) return Task.CompletedTask;
        switch (action)
        {
            case "ext": case "ret":
                return SetCylinderAsync(action == "ext");
            case "run": case "halt":
                return SetConveyorAsync(action == "run", ConveyorDirection.Forward);
            case "ioOn": case "ioOff":
                return _host.Commands.SendAsync(new SetManualOutputCommand(part.BehaviorBindingId!, action == "ioOn"), "R24.Output", StudioCommandTarget.Equipment);
            default:
                var placement = part.Kind == LayoutComponentKind.Conveyor ? FeedPositionFor(part.Id) : part;
                if (placement is null) return Task.CompletedTask;
                var y = action == "placeAtSensor"
                    ? _host.CurrentProject.Devices.FirstOrDefault(device => device.Id == placement.BehaviorBindingId)?.Sensor?.DetectionCenterY ?? placement.Transform.Y
                    : placement.Transform.Y;
                return _host.Commands.SendAsync(new SetManualSampleCommand(placement.Transform.X, y, action == "clearWp"), "R24.SampleProduct", StudioCommandTarget.Equipment);
        }
    }

    private Task SetSensorForceAsync(bool? forcedValue) => CurrentSensor?.Id is { } sensorId
        ? _host.Commands.SendAsync(new SetDigitalSensorForceCommand(sensorId, forcedValue),
            forcedValue switch { true => "Sensor.ActionForceOn", false => "Sensor.ActionForceOff", null => "Sensor.ActionClearForce" }, StudioCommandTarget.Sensor)
        : Task.CompletedTask;

    private Task SetCylinderAsync(bool extend) => CurrentCylinder?.Id is { } cylinderId
        ? _host.Commands.SendAsync(new SetCylinderCommand(cylinderId, extend), extend ? "Cylinder.ActionExtend" : "Cylinder.ActionRetract", StudioCommandTarget.Cylinder)
        : Task.CompletedTask;

    private Task SetConveyorAsync(bool running, ConveyorDirection direction) => CurrentConveyor?.Id is { } conveyorId
        ? _host.Commands.SendAsync(new SetConveyorCommand(conveyorId, running, direction),
            running ? direction == ConveyorDirection.Forward ? "Conveyor.ActionRunForward" : "Conveyor.ActionRunReverse" : "Conveyor.ActionStop", StudioCommandTarget.Conveyor)
        : Task.CompletedTask;

    private AsyncRelayCommand Create(Func<Task> execute, Func<bool> canExecute)
    {
        var command = new AsyncRelayCommand(_ => execute(), _ => canExecute(), _host.Commands.ReportException, useCommandManagerRequery: false);
        _commands.Add(command);
        return command;
    }

    private void OnHostChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        RaiseAllPropertiesChanged();
        foreach (var command in _commands) command.RaiseCanExecuteChanged();
        _partCommand?.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.RunState.Changed -= OnHostChanged;
        foreach (var command in _commands) command.RaiseCanExecuteChanged();
    }
}
