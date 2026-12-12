using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Engine;
// 고장 명령 처리의 입력 · 결과 형식. 처리기 자체는 실행 조건 모듈에 있다(C3, IFaultCommandPort).

internal sealed record SimulationFaultCommandContext(
    IList<ServoAxisComponent> Axes,
    DeterministicSignalHub SignalHub,
    DeterministicMachineLayout? MachineLayout,
    long CommandBoundaryTick,
    TimeSpan CommandBoundaryTime,
    Func<string, bool>? IsAnalogInputOwned = null);

internal sealed record SimulationFaultCommandEvent(
    string Category,
    string Code,
    string Message);

internal sealed record SimulationFaultCommandOutcome(
    SimulationCommandResult Result,
    IReadOnlyList<SimulationFaultCommandEvent>? Events = null);
