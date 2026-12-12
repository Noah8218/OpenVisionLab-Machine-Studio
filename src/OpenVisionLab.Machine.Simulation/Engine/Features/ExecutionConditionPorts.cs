using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Engine;

// 조건 엔진 분리 C1(설계: docs/design/MACHINE_STUDIO_CONDITIONS_ENGINE_SPLIT_20261211.md).
// 실행 조건 · 카메라 실행 조건의 동작은 모듈이 맡고, 엔진은 아래 포트만 부른다. 부르는 자리 · 순서 · 인자는 포트로 바꾸기 전과 같다.
// 포트는 엔진 내부 형식(로봇 · 컨베이어 미끄럼)을 주고받으므로 internal이다. 모듈은 전체판 빌드에서만 엔진 내부를 본다(InternalsVisibleTo).

/// <summary>실행 조건이 판정하는 스텝 자리(시퀀스 · 스텝). 조건 하나가 이 자리에서 몇 번째 사건인지 셀 때 쓴다.</summary>
internal readonly record struct StepLocation(string? SequenceId, string? StepId);

/// <summary>실행 조건 하나가 사건 하나에 내린 결정. 엔진은 적용 여부와 조건 값만 읽고 나머지는 포트에 그대로 돌려준다.</summary>
internal interface IExecutionConditionDecision
{
    double ExposureOffset { get; }
    bool Applied { get; }
}

/// <summary>실행 조건 동작. 실행 하나 동안 엔진이 하나를 들고 있다. 없으면(공개판) 실행 조건 없이 돈다.</summary>
internal interface IExecutionConditionPort
{
    bool HasAnalogConditions { get; }
    bool UsesPlacement { get; }
    void SetBoundary(long tick, TimeSpan time);
    void Advance(long tick, TimeSpan time);
    void Clear();
    bool HasPendingOutput(string channelId);
    void ObserveRead(string signalId, bool delivered, StepLocation location, string? instanceId);
    void DelayMotion(ServoAxisComponent axis, double target, StepLocation location);
    SignalWriteResult WriteOutput(string channelId, bool value, StepLocation location, string? instanceId);
    void OnEquipmentOutputDelivered(string signalId, bool value, StepLocation location, string? instanceId, bool atPhysicalTick = false);
    void ApplyMotionFaults(ServoAxisComponent axis, double target, StepLocation location, string? instanceId);
    void ApplyOriginOffset(ServoAxisComponent axis, double target, StepLocation location, string? instanceId);
    void BeginAnalogStep(CompiledSequenceStep step, StepLocation location, string? product);
    void ObserveAnalogComparison(string channelId, double? observed, double minimum, double maximum, bool? inRange, StepLocation location, string? product);
    bool OwnsAnalog(string channelId);
    (double X, double Y, double Rotation) Seat(string unitId, string instanceId, StepLocation location);
    IReadOnlyList<IExecutionConditionDecision> PrepareExposure(string cameraId, StepLocation location);
    void CommitExposure(IExecutionConditionDecision decision, string acquisitionId, double original, double applied);
    void ObserveRobotCommand(string signalId, bool value, StepLocation location);
    IReadOnlyList<IExecutionConditionDecision> PrepareRobotPickup(IRobotRuntime robot);
    void ClearRobotPickupFeedback(IRobotRuntime robot);
    void RecordRobotPickup(IRobotRuntime robot, string instanceId, IReadOnlyList<IExecutionConditionDecision> decisions);
    (IExecutionConditionDecision Decision, double X, double Y)? EvaluateRobotCarry(IRobotRuntime robot);
    void RecordRobotCarryDrop(IExecutionConditionDecision decision, IRobotRuntime robot, string instanceId, (double X, double Y) position);
    bool OmitHandoffAcknowledgement(string senderUnitId, string instanceId, StepLocation location);
    IReadOnlyList<ConveyorMaterialSlip> SelectConveyorSlip(ConveyorMaterialTravel travel, Func<string, IReadOnlyList<StepLocation>> steps);
    void ObserveConveyorSlip(ConveyorMaterialSlipObservation observation);
}

/// <summary>실행 조건 포트를 만들 때 엔진이 넘기는 도구. 이름 · 뜻은 포트로 바꾸기 전 생성자 인자와 같다.</summary>
internal sealed record ExecutionConditionPortContext(
    DeterministicSignalHub Hub,
    Func<string, IReadOnlyList<StepLocation>> SignalSteps,
    Func<string, bool?, bool> Force,
    Action<long, TimeSpan, string, string, object> Record,
    MachineLayoutRuntimeConfiguration? Layout,
    Func<string, string?> RobotMoveProduct,
    Func<object, string, bool, bool> SetFault,
    Func<string, bool> HasAnalogFault,
    Action<string> PublishPressure,
    Action<string, StepLocation> DeliveredOutput);

/// <summary>실행 조건 포트 공장. 모듈이 구현한다.</summary>
internal interface IExecutionConditionFactory
{
    IExecutionConditionPort CreatePort(object options, TimeSpan fixedStep, ExecutionConditionPortContext context);
    ICameraExecutionConditionPort CreateCameraPort(IExecutionConditionPort port, object options, SimulationRuntimeConfiguration configuration);
    ExecutionOptionDetails? DescribeOptions(object? options);
    bool CanUseLocalResponder(SimulationRuntimeConfiguration configuration, object options);
    IReadOnlyList<string> ValidateOptions(SimulationRuntimeConfiguration configuration, object options);
    IEnumerable<(string TargetId, IReadOnlySet<StepLocation> Steps)> GetConveyorSlipTargets(SimulationRuntimeConfiguration configuration);
    IEnumerable<(string TargetId, StepLocation Step, bool IsSeating)> GetRecordingTargets(SimulationRuntimeConfiguration configuration);
    object CaptureRunSettings(SimulationSnapshot snapshot);
    (object Scenario, IEnumerable<object> Faults) GetSnapshotEvidence(SimulationSnapshot snapshot);
    bool ReadsInput(CompiledSequenceStep step, string signalId);
    IFaultRuntimePort CreateFaultRuntime();
    ConditionScenarioHandlers CreateConditionScenarioHandlers();
    IConditionScenarioState CreateConditionScenarioState();
}

/// <summary>모듈이 등록하는 실행 조건 공급자 표지. 같은 객체가 엔진 내부의 공장(IExecutionConditionFactory)도 구현해야 쓰인다.</summary>
public interface IExecutionConditionProvider
{
}

/// <summary>등록된 실행 조건 공급자. 없으면 실행 조건이 있는 실행 시작을 거절한다.</summary>
public static class ExecutionConditionProviders
{
    private static IExecutionConditionFactory? _factory;

    public static void Use(IExecutionConditionProvider? provider) => _factory = provider as IExecutionConditionFactory;

    internal static IExecutionConditionFactory? Factory => _factory;
}

/// <summary>카메라 트리거 전 판정. 막혔으면 Blocked, 통과면 이 트리거의 번호.</summary>
internal readonly record struct CameraTriggerGate(OpenVisionLab.Machine.Sequence.Runtime.SequenceCameraTriggerResult? Blocked, Guid? TriggerId);

/// <summary>카메라 실행 조건(트리거 지연 · 누락, 로컬 외부 검사 응답기). 실행 조건 포트와 같은 모듈이 만든다.</summary>
internal interface ICameraExecutionConditionPort
{
    bool UsesLocalExternalResponder { get; }
    bool UsesLocalCamera(DeterministicVirtualCamera camera);
    CameraTriggerGate BeforeTrigger(DeterministicVirtualCamera camera, StepLocation location, TimeSpan entry, TimeSpan now, string? productId, string basis);
    void CameraTriggered(DeterministicVirtualCamera camera, StepLocation location, TimeSpan now, Guid? triggerId, string acquisitionId, string? productId, string basis);
    void Advance(long tick, TimeSpan time, IReadOnlyList<DeterministicVirtualCamera> cameras, SimulationRuntimeIdentity identity,
        Func<ApplyExternalInspectionResultCommand, SimulationCommandResult> receive);
    string? RejectionReason(ApplyExternalInspectionResultCommand command, DeterministicVirtualCamera camera);
    void Clear();
}

/// <summary>Module hook for fault commands used by the engine and scheduled scenarios.</summary>
internal interface IFaultCommandPort
{
    SimulationFaultCommandOutcome Apply(SimulationCommand command, SimulationFaultCommandContext context);
}

/// <summary>Fault state and effects owned by the conditions module for one simulation runtime.</summary>
internal interface IFaultRuntimePort : IFaultCommandPort
{
    bool HasActiveFaults => false;
    bool Handles(SimulationCommand command) => false;
    void AppendSnapshotExtensions(IDictionary<string, object> extensions) { }
    void Clear() { }

    (SimulationCommandErrorCode Code, string Detail)? RejectDigitalInputForce(string channelId, string? sensorId = null) => null;
    (SimulationCommandErrorCode Code, string Detail)? RejectCylinderTravel(string cylinderId) => null;
    (SimulationCommandErrorCode Code, string Detail)? RejectSequenceRetry() => null;
    (IReadOnlySet<string>? TravelBlocked, IReadOnlySet<string>? ExtendedSensorLost) GetCylinderEffects() => default;

    bool ControlsAnalogInput(string signalId) => false;
    bool ApplyConditionInputForce(string signalId, bool? value, SimulationFaultCommandContext context) => false;
    bool ApplyConditionEquipmentFault(object kind, string id, bool activate, SimulationFaultCommandContext context) => false;
    void ReleaseConditionOwnership() { }
}

/// <summary>The core edition rejects fault commands when the module is absent.</summary>
internal sealed class UnavailableFaultCommands : IFaultRuntimePort
{
    internal static UnavailableFaultCommands Instance { get; } = new();

    public SimulationFaultCommandOutcome Apply(SimulationCommand command, SimulationFaultCommandContext context) =>
        new(SimulationCommandResult.Rejected(command, context.CommandBoundaryTick, context.CommandBoundaryTime,
            SimulationCommandErrorCode.UnsupportedCommand, "Fault injection needs the execution-condition module."));
}

// 조건 실행(C4): 시작 · 정지 명령과 예약 고장 주입 · 복구 처리기. 진행 상태 · 상태 기계 · 재생기는 C5a에서 모듈로 옮겼다.
// 프로파일 · 재생 결과 · 스냅숏 형식은 아직 공개 계약이다(C5d에서 감춤).
internal interface IConditionScenarioStartPort
{
    bool Handles(SimulationCommand command);
    SimulationConditionScenarioCommandOutcome Apply(SimulationCommand command, SimulationConditionScenarioCommandContext context);
}

internal interface IConditionScenarioStopPort
{
    bool Handles(SimulationCommand command);
    SimulationConditionScenarioStopOutcome Apply(SimulationCommand command, SimulationConditionScenarioStopContext context);
}

internal interface IScheduledFaultInjectionPort
{
    SimulationConditionScheduledFaultInjectionOutcome Apply(SimulationConditionScheduledFaultInjectionContext context);
}

internal interface IScheduledFaultRecoveryPort
{
    SimulationConditionScheduledFaultRecoveryOutcome Apply(SimulationConditionScheduledFaultRecoveryContext context);
}

/// <summary>조건 실행 처리기 묶음. 실행 조건 모듈이 만든다. 없으면(공개판) 조건 실행 시작 · 정지 명령을 거절한다.</summary>
internal sealed record ConditionScenarioHandlers(
    IConditionScenarioStartPort Start,
    IConditionScenarioStopPort Stop,
    IScheduledFaultInjectionPort Inject,
    IScheduledFaultRecoveryPort Recover);

/// <summary>
/// 조건 실행 진행 상태(C5a). 실행 조건 모듈이 만든다. 모듈이 없으면(공개판) <see cref="InactiveConditionScenarioState"/>를 써서
/// 스냅숏은 예전과 같이 NotConfigured이고 진행은 없다.
/// </summary>
internal interface IConditionScenarioState
{
    object? Profile { get; }
    object? Schedule { get; }
    long? ScheduledInjectionTick { get; }
    long? ScheduledRecoveryTick { get; }
    string? ResetMessage { get; }
    bool IsActive { get; }
    bool ScheduledFaultActive { get; }
    bool ScheduledFaultInterruptedAutomaticRun { get; }
    long ExecutedTicks { get; }
    void ApplyStartState(SimulationConditionScenarioStartState state);
    void ApplyStopState(SimulationConditionScenarioStopState state);
    void SetActive(bool isActive);
    void ApplyScheduledFaultInjectionOutcome(SimulationConditionScheduledFaultInjectionOutcome outcome);
    void ApplyScheduledFaultRecoveryState(bool scheduledFaultActive, bool interruptedAutomaticRun);
    void CaptureAutomaticRunInterruption(string? activeSequenceId);
    void SetAutomaticRunInterruption(bool interruptedAutomaticRun);
    IReadOnlyList<SimulationConditionScenarioProgressEvent> Advance();
    void AppendSnapshotExtensions(IDictionary<string, object> extensions);
    void Reset();
    void Clear();
}

/// <summary>모듈이 없을 때의 조건 실행 상태. 시작 명령이 거절되므로 늘 비활성이다.</summary>
internal sealed class InactiveConditionScenarioState : IConditionScenarioState
{
    public object? Profile => null;
    public object? Schedule => null;
    public long? ScheduledInjectionTick => null;
    public long? ScheduledRecoveryTick => null;
    public string? ResetMessage => null;
    public bool IsActive => false;
    public bool ScheduledFaultActive => false;
    public bool ScheduledFaultInterruptedAutomaticRun => false;
    public long ExecutedTicks => 0;
    public void ApplyStartState(SimulationConditionScenarioStartState state) { }
    public void ApplyStopState(SimulationConditionScenarioStopState state) { }
    public void SetActive(bool isActive) { }
    public void ApplyScheduledFaultInjectionOutcome(SimulationConditionScheduledFaultInjectionOutcome outcome) { }
    public void ApplyScheduledFaultRecoveryState(bool scheduledFaultActive, bool interruptedAutomaticRun) { }
    public void CaptureAutomaticRunInterruption(string? activeSequenceId) { }
    public void SetAutomaticRunInterruption(bool interruptedAutomaticRun) { }
    public IReadOnlyList<SimulationConditionScenarioProgressEvent> Advance() => [];
    public void AppendSnapshotExtensions(IDictionary<string, object> extensions) { }
    public void Reset() { }
    public void Clear() { }
}
