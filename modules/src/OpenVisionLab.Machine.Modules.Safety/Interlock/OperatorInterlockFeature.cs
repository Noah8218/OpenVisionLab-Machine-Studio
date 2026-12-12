using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine.Features;

namespace OpenVisionLab.Machine.Modules.Safety.Interlock;

/// <summary>
/// 가상 작업자 인터록(순서 300, 엔진 내장이던 때와 같은 자리). 감시 단계(WaitSignal의 InterlockSignalId)가 있는 실행이 시작되면
/// 커튼 · 복귀 신호를 감시하고, 실행 중 커튼이 끊기면 그 틱을 멈추고 래치한다. 래치 중에는 시작 계열 명령을 거절하고,
/// 커튼이 정상일 때 복귀 신호가 올라오면 런타임 초기화를 요청한다.
/// </summary>
internal sealed class OperatorInterlockFeature(ISimulationFeatureHost host) : ISimulationFeature
{
    private const string Message = "Virtual operator interlock interrupted automatic execution.";
    private readonly SimulationOperatorInterlock _interlock = new();
    private DeterministicSequenceExecutor[] _operatorExecutors = [];

    public int Order => 300;

    public SimulationTickInterruption? TryInterrupt(in SimulationTickPoint tick)
    {
        bool operatorRunActive = false;
        foreach (var executor in _operatorExecutors) operatorRunActive |= executor.IsRunning;
        if (!operatorRunActive || _interlock.Check(host.ReadDigitalInput) is not { } interruptedSignal)
            return null;

        return new SimulationTickInterruption(Message, "virtual operator interlock", () =>
        {
            foreach (var executor in host.SequenceExecutors.Values)
                if (executor.CaptureSnapshot().Status == SequenceExecutionStatus.Running)
                    executor.Interrupt(Message, "Alarm.Msg.OperatorInterlock", new SequenceContextError(SequenceContextErrorCode.Rejected, interruptedSignal));
        });
    }

    public string? RejectCommand(SimulationCommand command) =>
        _interlock.IsLatched && command is StartSequenceCommand or StartAutomaticRunCommand or RetrySequenceCommand or PlayCommand
            or FastForwardCommand or StepCommand or StepSequenceCommand
            ? "Virtual operator interlock is latched. Restore the curtain, reset explicitly, then start a new run."
            : null;

    public string? RejectReset(ResetCommand command) =>
        _interlock.IsLatched && !_interlock.CanReset(host.ReadDigitalInput) ? "The virtual curtain must be clear before reset." : null;

    public void OnSequenceRunStarted(string rootSequenceId)
    {
        var catalog = host.CompiledSequences;
        _interlock.Arm(rootSequenceId, catalog, host.ReadDigitalInput);
        _operatorExecutors = !_interlock.IsArmed ? [] : catalog.Values
            .Where(sequence => sequence.Id == rootSequenceId || catalog[rootSequenceId].UnitId is not null && sequence.UnitId is not null)
            .Select(sequence => host.SequenceExecutors[sequence.Id]).ToArray();
    }

    public string? RequestRuntimeReset(SimulationCommand command) =>
        _interlock.ObserveReset(host.ReadDigitalInput) ? "Virtual operator reset accepted; a separate start is required." : null;

    public void OnRuntimeReset()
    {
        _interlock.Reset();
        _operatorExecutors = [];
    }

    public void AppendSnapshotExtensions(IDictionary<string, object> extensions)
    {
        if (_interlock.CaptureSnapshot() is { } state) extensions.Add(OperatorInterlockSnapshot.Key, state);
    }
}

internal sealed class OperatorInterlockFeatureFactory : ISimulationFeatureFactory
{
    public ISimulationFeature Create(ISimulationFeatureHost host) => new OperatorInterlockFeature(host);
}
