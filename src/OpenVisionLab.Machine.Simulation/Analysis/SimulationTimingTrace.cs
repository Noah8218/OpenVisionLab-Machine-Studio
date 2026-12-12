using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.Analysis;

/// <summary>
/// 역할: 타이밍 기록의 표본 한 건(태그 값과 시퀀스 스텝 번호)을 담는다.
/// 흐름: 기록기가 조건에 맞는 스냅숏마다 만들어 목록에 더한다.
/// 상태: 값만 가진 불변 record이며 Values는 Tags 순서, StepIndexes는 SequenceIds 순서다.
/// WallMs는 기록 시작(Reset) 이후 실제 경과 ms이며 표시·내보내기 전용이다(판정·시뮬레이션에 쓰지 않는다).
/// 연관 클래스: 기록기가 생성하고 SimulationTimingTrace가 목록으로 묶는다.
/// </summary>
public sealed record TimingTraceSample(long TickIndex, TimeSpan SimulationTime, IReadOnlyList<double> Values, IReadOnlyList<int> StepIndexes, double WallMs = 0)
{
    // 벽시계 값은 결정론 비교에서 제외한다. Values·StepIndexes는 순서·값으로 비교한다.
    public bool Equals(TimingTraceSample? other) =>
        other is not null && TickIndex == other.TickIndex && SimulationTime == other.SimulationTime
        && SequenceEqualOrNull(Values, other.Values) && SequenceEqualOrNull(StepIndexes, other.StepIndexes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(TickIndex);
        hash.Add(SimulationTime);
        if (Values is not null) foreach (var value in Values) hash.Add(value);
        if (StepIndexes is not null) foreach (var step in StepIndexes) hash.Add(step);
        return hash.ToHashCode();
    }

    private static bool SequenceEqualOrNull<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        left is null || right is null ? left is null && right is null : left.SequenceEqual(right);
}

/// <summary>
/// 역할: 카메라 촬영 시점과 그때 축이 이동 중이었는지를 담는다.
/// 흐름: 기록기가 새 촬영 id를 처음 볼 때 한 건씩 만든다.
/// 상태: 값만 가진 불변 record이다.
/// 연관 클래스: 기록기가 생성하고 SimulationTimingTrace가 목록으로 묶는다.
/// </summary>
public sealed record TimingTraceCapture(long TickIndex, TimeSpan SimulationTime, string CameraId, string AcquisitionId, bool AxisMoving);

/// <summary>
/// 역할: 입력 강제가 수락된 시점과 강제값을 담는다.
/// 흐름: 엔진이 SetVirtualInputForceCommand를 수락하면 기록기.RecordForce가 한 건씩 만든다.
/// 상태: 값만 가진 불변 record이다. 해제(강제 없음)는 기록하지 않는다.
/// 연관 클래스: 기록기가 생성하고 SimulationTimingTrace가 목록으로 묶는다.
/// </summary>
public sealed record TimingTraceForce(long TickIndex, TimeSpan SimulationTime, string ChannelId, bool Value);

/// <summary>
/// 역할: 한 실행의 타이밍 기록 결과(태그, 시퀀스, 표본, 촬영)를 담는다.
/// 흐름: 기록기.ToTrace()가 내부 목록을 배열로 복사해 돌려준다.
/// 상태: 값만 가진 불변 record이며 기록기의 이후 변경에 영향받지 않는다.
/// 연관 클래스: 기록기가 생성하고 TimingTraceSample, TimingTraceCapture를 담는다.
/// </summary>
public sealed record SimulationTimingTrace(IReadOnlyList<string> Tags, IReadOnlyList<string> SequenceIds,
    IReadOnlyList<TimingTraceSample> Samples, IReadOnlyList<TimingTraceCapture> Captures, int UnrecordedTagCount, bool SampleLimitReached,
    IReadOnlyList<TimingTraceForce>? Forces = null);
