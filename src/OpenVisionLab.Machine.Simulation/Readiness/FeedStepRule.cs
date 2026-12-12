using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 역할: 제품 투입 스텝(레시피의 시작)을 알아보고, 지우기 확인과 "투입 스텝 없음" 경고가 같은 규칙을 쓰게 한다(사용자 결정 2026-12-05).
/// 투입 스텝은 이름이 아니라 동작으로 정한다: FeedUnitWorkpiece(유닛 제품 투입), FeedWorkpiece(옛 작업물 투입).
/// 투입 스텝이 있어야 하는 시퀀스(<see cref="MissingFeed"/>): 자재 흐름이 켜진 레시피에서
/// ① 유닛에 속한 시퀀스이고 ② 실행할 스텝이 있으며 ③ 앞 유닛에서 제품을 받지 않고(받을 유닛 지정 · 받기 스텝 · 다른 유닛의 넘기기 대상이 모두 아님)
/// ④ 유닛에 고정 제품 부품이 없고 ⑤ 제품을 다루는 유닛(투입 위치 · 고정 지그 · 배출 · 넘기기 · 촬영 · 판정 스텝 중 하나가 있음)인데 투입 스텝이 없다.
/// 유닛에 속하지 않은 시퀀스(하위 시퀀스 · 옛 자동 사이클)와 받는 유닛은 투입이 없어도 정상이라 경고하지 않는다.
/// 자재 흐름이 꺼져 있으면 런타임이 투입 스텝을 거부하므로(UnitMaterialFlowRuntime) 투입이 없어도 경고하지 않는다.
/// 상태: 없음(static). 프로젝트를 읽기만 한다.
/// 연관 클래스: RunCheckItemBuilder(점검 항목), Studio SequenceProblemRow(문제 목록) · SequenceEditorViewModel(지우기 확인).
/// </summary>
public static class FeedStepRule
{
    public static bool IsFeedStep(SequenceStepDefinition? step) =>
        step is { Action: SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.FeedWorkpiece };

    /// <summary>지우려는 스텝에 투입 스텝이 있고, 지운 뒤 남는 스텝에 투입 스텝이 하나도 없으면 true(다른 투입 스텝이 남으면 제품은 계속 들어온다).</summary>
    public static bool RemovesLastFeed(SequenceDefinition? sequence, IReadOnlyCollection<string> deletedStepIds)
    {
        ArgumentNullException.ThrowIfNull(deletedStepIds);
        if (sequence?.Steps is not { } steps || deletedStepIds.Count == 0) return false;
        bool deletesFeed = false;
        foreach (var step in steps)
        {
            if (!IsFeedStep(step)) continue;
            if (!deletedStepIds.Contains(step.Id)) return false;
            deletesFeed = true;
        }
        return deletesFeed;
    }

    /// <summary>투입 스텝이 있어야 하는데 없는 유닛 시퀀스(레시피 순서). 규칙은 클래스 설명을 본다.</summary>
    public static IReadOnlyList<SequenceDefinition> MissingFeed(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!project.MaterialFlow.Enabled) return [];
        var units = new Dictionary<string, MachineUnitDefinition>(StringComparer.Ordinal);
        foreach (var unit in project.Stations.SelectMany(station => station.Units)) units.TryAdd(unit.Id, unit);
        var sequences = project.Sequences.Where(sequence => sequence?.Steps is not null).ToList();
        var allParts = project.Layouts.SelectMany(layout => layout.Components).ToList();
        var active = project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var activeParts = active?.Components ?? [];

        var missing = new List<SequenceDefinition>();
        foreach (var sequence in sequences)
        {
            if (sequence.UnitId is not { Length: > 0 } unitId || !units.TryGetValue(unitId, out var unit)) continue;
            var steps = sequence.Steps.Where(step => step is not null).ToList();
            // 빈 시퀀스는 컴파일 오류(스텝 없음)가 따로 알린다.
            if (!steps.Any(step => step.Action is not (SequenceStepAction.None or SequenceStepAction.Complete)) || steps.Any(IsFeedStep)) continue;
            bool receives = !string.IsNullOrEmpty(unit.ReceiveFromUnitId)
                || steps.Any(step => step.Action == SequenceStepAction.ReceiveUnitWorkpiece)
                || sequences.Any(other => other.UnitId != unitId
                    && other.Steps.Any(step => step is { Action: SequenceStepAction.TransferUnitWorkpiece } && step.DestinationUnitId == unitId));
            if (receives || allParts.Any(part => part.Kind == LayoutComponentKind.Workpiece && part.UnitId == unitId)) continue;
            bool handlesProducts = unit.FixedJigEnabled == true
                || activeParts.Any(part => part.Kind == LayoutComponentKind.FeedPosition && part.UnitId == unitId)
                || steps.Any(step => step.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece
                    or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult
                    or SequenceStepAction.BranchInspection);
            if (handlesProducts) missing.Add(sequence);
        }
        return missing;
    }
}
