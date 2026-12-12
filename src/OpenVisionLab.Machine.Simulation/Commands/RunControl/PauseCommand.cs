namespace OpenVisionLab.Machine.Simulation.Commands;

public sealed class PauseCommand : SimulationCommand
{
    /// <summary>사용자가 일시정지 단추로 요청한 경우만 true. 자동 일시정지와 이벤트 문구를 구분한다.</summary>
    public bool IsUserRequest { get; init; }

    /// <summary>자동 실행이 정상 완료되어 보내는 정지. 일시정지 이유를 사용자 정지가 아니라 완료(SequenceCompleted)로 기록한다. 명령 추적에는 저장하지 않는다.</summary>
    public bool IsRunCompletion { get; init; }
}
