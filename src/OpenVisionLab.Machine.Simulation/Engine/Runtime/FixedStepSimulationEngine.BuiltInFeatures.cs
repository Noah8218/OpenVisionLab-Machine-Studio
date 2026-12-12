using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine.Features;

namespace OpenVisionLab.Machine.Simulation.Engine;

// 0-d: 예전에 Tick()과 ApplyCommand()에 직접 쓰여 있던 기능을 (가상 작업자 인터록 300은 3-e에서 Safety 모듈로 옮겼다) 순서 값이 붙은 갈고리로 옮긴 내장 등록.
// 지금은 엔진의 private 상태를 그대로 쓰도록 엔진 안의 중첩 클래스로 둔다. 1~3단계에서 모듈로 옮길 때
// ISimulationFeatureHost를 필요한 만큼 넓히고 이 클래스들을 모듈 DLL로 뺀다.
// 순서 값은 0-d 이전 Tick()의 호출 순서를 그대로 옮긴 것이다. 바꾸면 고장 시나리오 재생 결과가 달라진다.
public sealed partial class FixedStepSimulationEngine
{
    private IEnumerable<ISimulationFeature> CreateBuiltInFeatures() =>
    [
        new ExecutionConditionsFeature(this),
        new ConditionScenarioFeature(this),
        new CameraExecutionConditionsFeature(this),
        new AnalogConditionStepFeature(this),
        new TimingTraceFeature(this),
        new FaultAndConditionCommandsFeature(this),
    ];

    private sealed class FeatureHost(FixedStepSimulationEngine engine) : ISimulationFeatureHost
    {
        public void Emit(string category, string code, string message, long tickIndex, TimeSpan simulationTime) =>
            engine.Emit(category, code, message, tickIndex: tickIndex, simulationTime: simulationTime);

        public IReadOnlyDictionary<string, OpenVisionLab.Machine.Sequence.Compilation.CompiledSequence> CompiledSequences => engine.SequenceRuntime.CompiledSequences;

        public IReadOnlyDictionary<string, DeterministicSequenceExecutor> SequenceExecutors => engine.SequenceRuntime.SequenceExecutors;

        public SequenceSignalReadResult ReadDigitalInput(string signalId) => engine.ReadOperatorInput(signalId);
    }

    /// <summary>실행 조건: 실행 시작 검사·활성화, 틱마다 경계 설정과 진행, 실행 종료 때 비우기. 100</summary>
    private sealed class ExecutionConditionsFeature(FixedStepSimulationEngine engine) : ISimulationFeature
    {
        public int Order => 100;

        public SimulationRunStart OnRunStarting(StartAutomaticRunCommand command) => engine.PrepareExecutionConditions(command);

        public void OnRunStartFailed()
        {
            engine.ClearExecutionConditions();
            engine._runRecorder.DiscardUnstartedExecutionConditions();
        }

        public void OnRunStarted(StartAutomaticRunCommand command)
        {
            if (engine._executionConditions?.UsesPlacement == true
                && engine.MachineLayout is { } layout && engine._runtimeState.UnitMaterialFlow is { } material)
                layout.MaterialPlacement = material.Placement;
        }

        public void OnRunClosed() => engine.ClearExecutionConditions();

        public void BeforePhysicalTick(in SimulationTickPoint tick)
        {
            if (engine._executionConditions is null) return;
            engine.SetExecutionConditionBoundary(tick.TickIndex, tick.SimulationTime);
            engine._executionConditions.Advance(tick.TickIndex, tick.SimulationTime);
        }
    }

    /// <summary>조건 실행(시나리오 진행과 예약 고장 주입·해제). 200</summary>
    private sealed class ConditionScenarioFeature(FixedStepSimulationEngine engine) : ISimulationFeature
    {
        public int Order => 200;

        public void BeforePhysicalTick(in SimulationTickPoint tick) =>
            engine.AdvanceConditionScenario(tick.TickIndex, tick.SimulationTime);
    }

    /// <summary>카메라 실행 조건(지연 응답, 로컬 응답기). 400</summary>
    private sealed class CameraExecutionConditionsFeature(FixedStepSimulationEngine engine) : ISimulationFeature
    {
        public int Order => 400;

        public void AfterPhysicalTick(in SimulationTickPoint tick) =>
            engine._cameraExecutionConditions?.Advance(tick.TickIndex, tick.SimulationTime, engine.Cameras,
                new SimulationRuntimeIdentity(engine.ProjectId, engine.RuntimeGeneration),
                command => engine.ApplyExternalInspectionResult(command, localResponse: true));
    }

    /// <summary>아날로그 실행 조건: 단계에 처음 들어온 틱에 비교 구간을 연다. 500</summary>
    private sealed class AnalogConditionStepFeature(FixedStepSimulationEngine engine) : ISimulationFeature
    {
        public int Order => 500;

        public void BeforeSequenceStep(in SimulationSequenceStepTick step)
        {
            if (engine._executionConditions is { HasAnalogConditions: true } analog && step.Snapshot.ElapsedInStep == TimeSpan.Zero
                && step.Snapshot.CurrentStepId is { } stepId
                && step.ActiveProgram?.TryGetStep(stepId, out var compiled) == true)
                analog.BeginAnalogStep(compiled, new StepLocation(step.ActiveProgramId, stepId),
                    step.ProductBefore);
        }
    }

    /// <summary>실행 기록의 단계별 타이밍. 600</summary>
    private sealed class TimingTraceFeature(FixedStepSimulationEngine engine) : ISimulationFeature
    {
        public int Order => 600;

        public void AfterSequenceTick(in SimulationSequenceStepTick step, SequenceExecutionResult execution, string? productAfter)
        {
            if (engine._runRecorder.Timing is { } timing && step.Snapshot.CurrentStepId is { } stepId
                && step.ActiveProgram?.TryGetStep(stepId, out var observed) == true)
                timing.Step(observed, step.ActiveProgramId, step.UnitId, step.ProductBefore, productAfter, execution,
                    step.Tick.TickIndex, step.Tick.SimulationTime);
        }
    }

    /// <summary>고장 주입·해제와 조건 실행 시작·정지 명령.</summary>
    private sealed class FaultAndConditionCommandsFeature(FixedStepSimulationEngine engine) : ISimulationFeature, ISimulationCommandHandler
    {
        public int Order => 1000;

        public bool TryApply(SimulationCommand command, out SimulationCommandResult result)
        {
            switch (command)
            {
                case var fault when engine.FaultRuntime.Handles(fault):
                    result = engine.ApplyFaultCommand(command);
                    return true;
                case var start when engine._conditionScenarioHandlers?.Start.Handles(start) == true:
                    result = engine.ApplyConditionScenarioCommand(command);
                    return true;
                case var stop when engine._conditionScenarioHandlers?.Stop.Handles(stop) == true:
                    result = engine.ApplyStopConditionScenario(command);
                    return true;
                default:
                    result = null!;
                    return false;
            }
        }
    }
}
