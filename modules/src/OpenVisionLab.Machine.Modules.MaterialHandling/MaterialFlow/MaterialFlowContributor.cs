using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;

/// <summary>배치 규칙보다 먼저(순서 100) 자재 흐름 유닛을 고른다. 0-e 이전 Generate() 맨 앞 분기와 같은 자리다.</summary>
internal sealed class MaterialFlowContributor : IUnitSequenceGenerationContributor
{
    public UnitSequenceGenerationStage Stage => UnitSequenceGenerationStage.BeforeLayoutRules;
    public int Order => 100;
    public UnitSequenceGenerationResult? TryGenerate(UnitSequenceGenerationContext context) =>
        MaterialFlowSequenceBuilder.TryGenerate(context.Project, context.UnitId, context.StepName);
}
