namespace OpenVisionLab.Machine.Simulation.Engine;

/// <summary>조건 실행 진행이 낸 사건. 진행 처리 자체는 실행 조건 모듈에 있다(C5a, IConditionScenarioState.Advance).</summary>
internal sealed record SimulationConditionScenarioProgressEvent(
    string Category,
    string Code,
    string Message);
