using System.Globalization;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Simulation.Axis;

namespace OpenVisionLab.Machine.Simulation.Layout;

/// <summary>
/// Turns the bound rotary axis by one division per rising edge of the index output and reports in-position and home.
/// The edge is read before the axis tick; feedback is written during the layout tick. Owned by the simulation thread.
/// </summary>
internal sealed class IndexTableRuntimeState : IIndexTableRuntime
{
    private const double Tolerance = 0.01;
    private readonly DeterministicSignalHub _signalHub;
    private bool _previousCommand;
    private bool _indexInProgress;
    // 마지막으로 받아들인 인덱스의 목표 각도. 축이 이 각도에 서지 못하고 멈추면(회전 중 알람) 위치 도달을 내지 않는다.
    // 인덱스가 아닌 이동(수동 조그 등)이 시작되면 지운다.
    private double? _indexTarget;
    // 마지막 인덱스 명령을 축이 거부한 이유(소프트 리밋 · 인터록 등). 다음 인덱스를 받아들이거나, 인덱스가 아닌 이동이 시작되거나, 초기화하면 지운다.
    private AxisCommandErrorCode? _rejectedIndex;

    public IndexTableRuntimeState(IndexTableRuntimeConfiguration configuration, DeterministicSignalHub signalHub)
    {
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _signalHub = signalHub ?? throw new ArgumentNullException(nameof(signalHub));
        Reset();
    }

    public IndexTableRuntimeConfiguration Configuration { get; }

    /// <summary>테이블이 칸에 설 수 없는 이유(엔진 영어 문구)이고, 정상이면 null. 축 알람 · 인덱스 거부 · 칸 사이 정지일 때 채운다.
    /// 위치 도달 입력을 기다리는 스텝은 이 값이 있으면 시간 초과를 기다리지 않고 그 축을 원인으로 멈춘다. 레이아웃 틱에서만 바뀐다.</summary>
    public string? Fault { get; private set; }

    public void ApplyIndexCommand(ServoAxisComponent axis)
    {
        SignalReadResult read = _signalHub.ReadDigitalSignal(Configuration.IndexCommandChannelId);
        if (!read.IsAccepted || read.Kind != ChannelKind.DigitalOutput)
        {
            throw new InvalidOperationException(
                $"Index table '{Configuration.DeviceId}' could not read index command '{Configuration.IndexCommandChannelId}'.");
        }

        bool command = read.Value == true;
        bool risingEdge = command && !_previousCommand;
        _previousCommand = command;
        if (!risingEdge || _indexInProgress || axis.State == AxisState.Moving)
        {
            return;
        }

        // A rejected move turns in-position off and is reported through Fault until the next accepted index or reset.
        double target = axis.Position + 360.0 / Configuration.StationCount;
        AxisCommandResult move = axis.MoveMachineAbsolute(target);
        _indexInProgress = move.IsAccepted;
        if (move.IsAccepted)
        {
            _indexTarget = target;
            _rejectedIndex = null;
        }
        else
        {
            _rejectedIndex = move.ErrorCode;
        }
    }

    public void WriteFeedback(AxisSnapshot axis)
    {
        bool stopped = axis.State != AxisState.Moving;
        if (!stopped && !_indexInProgress)
        {
            _indexTarget = null;
            _rejectedIndex = null;
        }

        if (stopped)
        {
            _indexInProgress = false;
        }

        // 서보 알람 · 이동 막힘은 명령 위치를 지금 위치로 맞추므로, 명령 = 실제만 보면 움직이지 않은 축도 도달로 읽힌다.
        Fault = axis.State == AxisState.Error || axis.DriveAlarmActive
            ? $"Index table axis '{axis.Name}' is in alarm."
            : _rejectedIndex is { } rejected
                ? $"Index table axis '{axis.Name}' rejected the index move: {rejected}."
                : stopped && _indexTarget is { } target && Math.Abs(axis.Position - target) >= Tolerance
                    ? string.Create(CultureInfo.InvariantCulture, $"Index table axis '{axis.Name}' stopped at {axis.Position:0.###} before the index target {target:0.###}.")
                    : null;
        double offset = Math.Abs(axis.Position - Math.Round(axis.Position / 360.0) * 360.0);
        WriteInput(Configuration.InPositionChannelId, stopped && Fault is null && Math.Abs(axis.CommandPosition - axis.Position) < Tolerance);
        WriteInput(Configuration.HomeChannelId, stopped && offset < Tolerance);
    }

    public void Reset()
    {
        _previousCommand = false;
        _indexInProgress = false;
        _indexTarget = null;
        _rejectedIndex = null;
        Fault = null;
        // Same initial state as an axis at its start: stopped at position 0.
        WriteInput(Configuration.InPositionChannelId, true);
        WriteInput(Configuration.HomeChannelId, true);
    }

    private void WriteInput(string channelId, bool value)
    {
        SignalWriteResult write = _signalHub.SetDigitalInput(channelId, value, SignalWriteOwner.SimulationComponent);
        if (!write.IsAccepted)
        {
            throw new InvalidOperationException(
                $"Index table '{Configuration.DeviceId}' could not write feedback '{channelId}': {write.ErrorCode}.");
        }
    }
}
