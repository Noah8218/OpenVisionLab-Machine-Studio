using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Sequence.Authoring;

/// <summary>자동 생성 기여가 불리는 시점.</summary>
public enum UnitSequenceGenerationStage
{
    /// <summary>배치 규칙(컨베이어 · 축 · 카메라 배치를 읽는 기본 생성)을 만들기 전. 유닛 전체를 다른 규칙으로 만들 때 쓴다.</summary>
    BeforeLayoutRules,
    /// <summary>배치 규칙을 읽은 뒤, 기본 생성 대신 유닛 전체를 만들 때. 실행 전 점검의 값 출처 조회도 이 단계까지 거친다.</summary>
    LayoutRules,
}

/// <summary>
/// 유닛 시퀀스 자동 생성에 끼어드는 기능. 결과를 돌려주면 그 결과가 유닛의 생성 결과가 되고, null이면 다음 기여나 기본 생성으로 넘어간다.
/// 같은 시점의 기여는 <see cref="Order"/> 오름차순(같으면 등록 순)으로 부른다.
/// </summary>
public interface IUnitSequenceGenerationContributor
{
    UnitSequenceGenerationStage Stage { get; }
    int Order { get; }
    UnitSequenceGenerationResult? TryGenerate(UnitSequenceGenerationContext context);
}

/// <summary>생성할 유닛과 그 유닛의 활성 배치 부품. 기여는 문서를 바꾸지 않는다.</summary>
public sealed class UnitSequenceGenerationContext
{
    internal UnitSequenceGenerationContext(MachineProjectDocument project, string unitId, MachineUnitDefinition unit,
        IReadOnlyList<LayoutComponentDefinition> parts, IReadOnlyCollection<string>? declinedProposalKeys, Func<string, string, string>? stepName)
    {
        Project = project;
        UnitId = unitId;
        Unit = unit;
        Parts = parts;
        DeclinedProposalKeys = declinedProposalKeys;
        StepName = stepName;
    }

    public MachineProjectDocument Project { get; }
    public string UnitId { get; }
    public MachineUnitDefinition Unit { get; }
    public IReadOnlyList<LayoutComponentDefinition> Parts { get; }
    public IReadOnlyCollection<string>? DeclinedProposalKeys { get; }
    /// <summary>스텝 이름 규칙(화면 언어). null이면 생성기의 기본 이름을 쓴다.</summary>
    public Func<string, string, string>? StepName { get; }

    /// <summary>배치 규칙 단계에서 해당 유닛의 생성기가 쓰는 상태.</summary>
    internal object? LayoutRules { get; init; }
}

/// <summary>모듈이 등록한 자동 생성 기여.</summary>
public static class UnitSequenceGenerationContributors
{
    private static IUnitSequenceGenerationContributor[] _registered = [];

    public static void Use(IEnumerable<IUnitSequenceGenerationContributor> contributors) =>
        _registered = contributors?.ToArray() ?? throw new ArgumentNullException(nameof(contributors));

    internal static IEquipmentSequenceContributor? Equipment => _registered.OfType<IEquipmentSequenceContributor>().SingleOrDefault();

    internal static IEnumerable<IUnitSequenceGenerationContributor> For(UnitSequenceGenerationStage stage) =>
        _registered
            .Where(contributor => contributor.Stage == stage)
            .OrderBy(contributor => contributor.Order);
}

internal interface IEquipmentSequenceContributor : IUnitSequenceGenerationContributor
{
    UnitSequenceGenerator.Builder CreateBuilder(MachineProjectDocument project, MachineUnitDefinition unit,
        List<LayoutComponentDefinition> parts, IReadOnlyCollection<string>? declined, Func<string, string, string>? stepName);
}
