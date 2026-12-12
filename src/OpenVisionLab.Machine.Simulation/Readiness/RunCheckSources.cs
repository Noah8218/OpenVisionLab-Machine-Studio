using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 실행 전 점검에 항목을 더하는 기능. 점검기는 공통 점검과 등록된 점검을 <see cref="Order"/> 오름차순으로 부른다
/// (같은 순서 값이면 공통 → 내장 → 모듈 순). 항목 순서는 같은 심각도 안에서 화면 순서가 된다.
/// 공통 점검의 순서 값: 스텝 100, 유닛 시퀀스 200, 실행 대상 300, 센서 영역 400, 카메라 레시피 500, 외부 검사 요청 600,
/// 스캔 컨베이어 700, 하드웨어 트리거 800, 투입 연결 1100, 투입 스텝 1200, 유닛 연결 1300, 배출 위치 1500, 배출 경로 1600,
/// 쓰지 않는 배출 1700, 공유 NG 푸셔 1800, 분기 1900, NG 경로 2000, 자동 생성 비교 2100.
/// </summary>
public interface IRunCheckSource
{
    int Order { get; }
    void AddChecks(RunCheckContext context, List<RunCheckItem> items);
}

/// <summary>점검할 문서. 점검은 문서를 바꾸지 않는다.</summary>
public sealed class RunCheckContext
{
    internal RunCheckContext(MachineProjectDocument project) => Project = project;

    public MachineProjectDocument Project { get; }

    /// <summary>내장 점검이 쓰는 점검기 내부 상태(배치 · 시퀀스 · 생성 결과 캐시). 모듈은 쓰지 않는다.</summary>
    internal object? Scope { get; init; }
}

/// <summary>모듈이 등록한 실행 전 점검. 점검기는 내장 점검 다음에 이 목록을 더한다.</summary>
public static class RunCheckSources
{
    private static IRunCheckSource[] _registered = [];

    public static void Use(IEnumerable<IRunCheckSource> sources) =>
        _registered = sources?.ToArray() ?? throw new ArgumentNullException(nameof(sources));

    internal static IEnumerable<IRunCheckSource> All => RunCheckItemBuilder.BuiltInSources.Concat(_registered);
}

public static partial class RunCheckItemBuilder
{
    // 0-e 내장 등록: 로봇 점검 3종. 1~3단계에서 MaterialHandling 모듈로 옮긴다. 순서 값은 0-e 이전 호출 위치다.
    internal static readonly IRunCheckSource[] BuiltInSources =
    [
        new RobotCheckSource(900, scope => scope.AddNgPlaceMismatchChecks),
        new RobotCheckSource(1000, scope => scope.AddRobotNotOnTableChecks),
        new RobotCheckSource(1400, scope => scope.AddFixedJigOtherRobotChecks),
    ];

    private sealed class RobotCheckSource(int order, Func<Scope, Action<List<RunCheckItem>>> select) : IRunCheckSource
    {
        public int Order => order;

        public void AddChecks(RunCheckContext context, List<RunCheckItem> items)
        {
            if (context.Scope is Scope scope) select(scope)(items);
        }
    }
}
