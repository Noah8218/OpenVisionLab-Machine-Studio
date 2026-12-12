using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Engine.Features;

/// <summary>틱 하나의 시각. 갈고리에 넘기는 값이며 엔진 상태를 바꾸지 않는다.</summary>
public readonly record struct SimulationTickPoint(long TickIndex, TimeSpan SimulationTime);

/// <summary>
/// 시퀀스 하나가 이번 틱에 실행되기 직전의 상태. <see cref="Snapshot"/>은 실행 전 스냅숏이고
/// <see cref="ActiveProgram"/>은 지금 실행 중인 프로그램(하위 시퀀스 포함)의 컴파일 결과다.
/// </summary>
public readonly record struct SimulationSequenceStepTick(
    SimulationTickPoint Tick,
    string SequenceId,
    string ActiveProgramId,
    CompiledSequence? ActiveProgram,
    string? UnitId,
    SequenceExecutionSnapshot Snapshot,
    string? ProductBefore);

/// <summary>인터록처럼 이번 틱을 멈추게 하는 기능이 돌려주는 중단 사유.</summary>
/// <param name="Message">자동 실행 고장과 SequenceFaulted 이벤트에 남길 문구.</param>
/// <param name="CancelReason">라인 스캔 취소에 남길 짧은 사유.</param>
/// <param name="StopRunningSequences">엔진이 축을 멈춘 직후 부르는 처리. 실행 중인 시퀀스를 기능 고유 방식으로 멈춘다.</param>
public sealed record SimulationTickInterruption(string Message, string CancelReason, Action? StopRunningSequences);

/// <summary>
/// 자동 실행 시작 요청에 대한 기능의 답. 거절이면 <see cref="RejectionMessage"/>, 받아들이면 실행이 실제로
/// 시작되는 시점(자동 실행 명령 처리기 안)에 부를 <see cref="Activate"/>를 둔다.
/// </summary>
public sealed record SimulationRunStart(string? RejectionMessage, Action? Activate)
{
    public static SimulationRunStart None { get; } = new(null, null);
    public static SimulationRunStart Rejected(string message) => new(message, null);
    public static SimulationRunStart Activating(Action activate) => new(null, activate);
}

/// <summary>
/// 엔진 한 인스턴스에 붙는 시뮬레이션 기능. 엔진은 <see cref="Order"/> 오름차순으로 갈고리를 부른다.
/// 등록 순서가 아니라 순서 값으로 정렬하므로 모듈 로드 순서가 바뀌어도 재생 결과는 같다.
/// 갈고리는 엔진의 실행 스레드에서만 불린다.
/// </summary>
public interface ISimulationFeature
{
    int Order { get; }

    /// <summary>물리 틱(축·실린더·카메라 진행) 전.</summary>
    void BeforePhysicalTick(in SimulationTickPoint tick) { }

    /// <summary>
    /// 물리 틱 전, <see cref="BeforePhysicalTick"/> 뒤. 중단 사유를 돌려주면 엔진은 이번 틱을 여기서 끝내고
    /// 실행을 고장 상태로 멈춘다. 첫 번째로 중단을 돌려준 기능에서 멈추고 나머지는 부르지 않는다.
    /// </summary>
    SimulationTickInterruption? TryInterrupt(in SimulationTickPoint tick) => null;

    /// <summary>물리 틱 직후, 외부 검사 대기·자동 반복 처리 전.</summary>
    void AfterPhysicalTick(in SimulationTickPoint tick) { }

    /// <summary>실행 중인 시퀀스 하나가 이번 틱을 실행하기 직전.</summary>
    void BeforeSequenceStep(in SimulationSequenceStepTick step) { }

    /// <summary>같은 시퀀스의 실행 직후. 단계 전환 이벤트를 내기 전이다.</summary>
    void AfterSequenceTick(in SimulationSequenceStepTick step, SequenceExecutionResult execution, string? productAfter) { }

    /// <summary>자동 실행 시작 명령을 받았을 때, 엔진 자체 검사보다 먼저. 첫 거절에서 멈춘다.</summary>
    SimulationRunStart OnRunStarting(StartAutomaticRunCommand command) => SimulationRunStart.None;

    /// <summary>자동 실행 시작 명령이 거절되어 실행이 시작되지 않았을 때.</summary>
    void OnRunStartFailed() { }

    /// <summary>자동 실행 시작 명령이 받아들여진 직후, 자재 흐름 덮어쓰기 값을 넣기 전.</summary>
    void OnRunStarted(StartAutomaticRunCommand command) { }

    /// <summary>실행이 끝나거나 취소·고장·초기화·런타임 교체·엔진 종료로 실행 상태를 비울 때.</summary>
    void OnRunClosed() { }

    /// <summary>명령을 처리하기 전(런타임 식별 확인보다 먼저). 거절 문구를 돌려주면 엔진은 InvalidRunMode로 거절한다. 첫 거절에서 멈춘다.</summary>
    string? RejectCommand(SimulationCommand command) => null;

    /// <summary>초기화 명령을 처리하기 직전. 거절 문구를 돌려주면 엔진은 InvalidRunMode로 거절한다.</summary>
    string? RejectReset(ResetCommand command) => null;

    /// <summary>시퀀스 · 자동 실행 · 재시도 시작 명령이 받아들여진 직후, 실행 중인 최상위 시퀀스 ID와 함께.</summary>
    void OnSequenceRunStarted(string rootSequenceId) { }

    /// <summary>
    /// 받아들여진 명령 하나가 끝난 뒤. 문구를 돌려주면 엔진은 런타임을 초기화하고 그 문구로 RuntimeReset 이벤트를 낸다
    /// (예: 인터록 복귀 버튼). 첫 요청에서 멈춘다.
    /// </summary>
    string? RequestRuntimeReset(SimulationCommand command) => null;

    /// <summary>런타임 초기화 · 런타임 교체로 실행 상태를 모두 비울 때. <see cref="OnRunClosed"/>와 달리 실행 종료 · 고장에서는 부르지 않는다.</summary>
    void OnRuntimeReset() { }

    void AppendSnapshotExtensions(IDictionary<string, object> extensions) { }
}

/// <summary>엔진이 직접 다루지 않는 명령을 처리하는 기능. 엔진은 자기 명령 분기에 없는 명령만 넘긴다.</summary>
public interface ISimulationCommandHandler
{
    bool TryApply(SimulationCommand command, out SimulationCommandResult result);
}

/// <summary>모듈이 기능 객체를 엔진마다 하나씩 만들 때 쓰는 공장.</summary>
public interface ISimulationFeatureFactory
{
    ISimulationFeature Create(ISimulationFeatureHost host);
}

/// <summary>모듈 기능이 엔진에 요청할 수 있는 일. 1~3단계에서 모듈을 옮기며 필요한 만큼 넓힌다.</summary>
public interface ISimulationFeatureHost
{
    void Emit(string category, string code, string message, long tickIndex, TimeSpan simulationTime);

    /// <summary>지금 런타임의 컴파일된 시퀀스(하위 시퀀스 포함).</summary>
    IReadOnlyDictionary<string, CompiledSequence> CompiledSequences { get; }

    /// <summary>지금 런타임의 시퀀스 실행기.</summary>
    IReadOnlyDictionary<string, DeterministicSequenceExecutor> SequenceExecutors { get; }

    /// <summary>디지털 신호 하나를 읽는다. 읽지 못하면 실패 결과(Unavailable).</summary>
    SequenceSignalReadResult ReadDigitalInput(string signalId);
}

/// <summary>모듈이 등록한 기능 공장. 엔진은 만들어질 때 이 목록으로 기능을 만든다.</summary>
public static class SimulationFeatures
{
    private static ISimulationFeatureFactory[] _factories = [];

    public static void Use(IEnumerable<ISimulationFeatureFactory> factories) =>
        _factories = factories?.ToArray() ?? throw new ArgumentNullException(nameof(factories));

    internal static IReadOnlyList<ISimulationFeatureFactory> Factories => _factories;
}

/// <summary>순서 값으로 정렬한 기능 목록과 갈고리 호출.</summary>
internal sealed class SimulationFeaturePipeline
{
    private readonly ISimulationFeature[] _features;
    private readonly ISimulationCommandHandler[] _commandHandlers;

    internal SimulationFeaturePipeline(IEnumerable<ISimulationFeature> features)
    {
        // OrderBy는 안정 정렬이라 같은 순서 값은 넣은 순서(내장 → 모듈)를 지킨다.
        _features = features.OrderBy(feature => feature.Order).ToArray();
        _commandHandlers = _features.OfType<ISimulationCommandHandler>().ToArray();
    }

    internal void BeforePhysicalTick(in SimulationTickPoint tick)
    {
        foreach (var feature in _features) feature.BeforePhysicalTick(tick);
    }

    internal SimulationTickInterruption? TryInterrupt(in SimulationTickPoint tick)
    {
        foreach (var feature in _features)
            if (feature.TryInterrupt(tick) is { } interruption) return interruption;
        return null;
    }

    internal void AfterPhysicalTick(in SimulationTickPoint tick)
    {
        foreach (var feature in _features) feature.AfterPhysicalTick(tick);
    }

    internal void BeforeSequenceStep(in SimulationSequenceStepTick step)
    {
        foreach (var feature in _features) feature.BeforeSequenceStep(step);
    }

    internal void AfterSequenceTick(in SimulationSequenceStepTick step, SequenceExecutionResult execution, string? productAfter)
    {
        foreach (var feature in _features) feature.AfterSequenceTick(step, execution, productAfter);
    }

    internal SimulationRunStart OnRunStarting(StartAutomaticRunCommand command)
    {
        Action? activate = null;
        foreach (var feature in _features)
        {
            var start = feature.OnRunStarting(command);
            if (start.RejectionMessage is not null) return start;
            if (start.Activate is { } next) activate = activate is null ? next : activate + next;
        }
        return activate is null ? SimulationRunStart.None : SimulationRunStart.Activating(activate);
    }

    internal void OnRunStartFailed()
    {
        foreach (var feature in _features) feature.OnRunStartFailed();
    }

    internal void OnRunStarted(StartAutomaticRunCommand command)
    {
        foreach (var feature in _features) feature.OnRunStarted(command);
    }

    internal void OnRunClosed()
    {
        foreach (var feature in _features) feature.OnRunClosed();
    }

    internal string? RejectCommand(SimulationCommand command)
    {
        foreach (var feature in _features)
            if (feature.RejectCommand(command) is { } rejection) return rejection;
        return null;
    }

    internal string? RejectReset(ResetCommand command)
    {
        foreach (var feature in _features)
            if (feature.RejectReset(command) is { } rejection) return rejection;
        return null;
    }

    internal void OnSequenceRunStarted(string rootSequenceId)
    {
        foreach (var feature in _features) feature.OnSequenceRunStarted(rootSequenceId);
    }

    internal string? RequestRuntimeReset(SimulationCommand command)
    {
        foreach (var feature in _features)
            if (feature.RequestRuntimeReset(command) is { } message) return message;
        return null;
    }

    internal void OnRuntimeReset()
    {
        foreach (var feature in _features) feature.OnRuntimeReset();
    }

    internal void AppendSnapshotExtensions(IDictionary<string, object> extensions)
    {
        foreach (var feature in _features) feature.AppendSnapshotExtensions(extensions);
    }

    internal bool TryApplyCommand(SimulationCommand command, out SimulationCommandResult result)
    {
        foreach (var handler in _commandHandlers)
            if (handler.TryApply(command, out result)) return true;
        result = null!;
        return false;
    }
}
