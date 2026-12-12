using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Engine;

internal sealed record SimulationConditionScenarioStartState(
    object Profile,
    object StateMachine,  // 실행 조건 모듈의 상태 기계(C5a). 엔진은 내용을 보지 않고 모듈 상태에 넘긴다.
    bool IsActive);

internal sealed record SimulationConditionScenarioCommandContext(
    bool ScenarioActive,
    SimulationSnapshot RuntimeSnapshot,
    IReadOnlyDictionary<string, DeterministicSequenceExecutor> SequenceExecutors,
    long CommandBoundaryTick,
    TimeSpan CommandBoundaryTime);

internal sealed record SimulationConditionScenarioCommandEvent(
    string Category,
    string Code,
    string Message);

internal sealed record SimulationConditionScenarioCommandOutcome(
    SimulationCommandResult Result,
    SimulationConditionScenarioStartState? State = null,
    IReadOnlyList<SimulationConditionScenarioCommandEvent>? Events = null);

