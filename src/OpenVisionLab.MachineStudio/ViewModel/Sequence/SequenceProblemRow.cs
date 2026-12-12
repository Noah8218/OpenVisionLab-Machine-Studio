using System.Globalization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// [문제 목록]의 시퀀스 한 줄(G 3장 1번: 흐름도에는 "⚠ 2"가 떴는데 목록은 "문제가 없습니다"였다).
/// 굵은 줄 = "유닛(시퀀스) 이름 · 스텝 번호 이름", 아래 = 원인과 고칠 방법. 누르면 그 스텝으로 간다(SequenceId · StepId는 이동에만 쓰고 화면에 보이지 않는다).
/// </summary>
public sealed record SequenceProblemRow(string Title, string DetailText, string SequenceId, string StepId)
{
    public string StateText => OpenVisionLanguageService.T("V26B.StateOpen");

    /// <summary>
    /// 레시피의 모든 시퀀스에서 제품 투입 스텝이 있어야 하는데 없는 유닛 시퀀스(시퀀스마다 한 줄, FeedStepRule), 끝나지 않는 순환(되돌아가는 연결마다 한 줄)과
    /// 실행되지 않는 스텝(시퀀스마다 한 줄, 앞 5개 번호 · 이름)을 행으로 만든다.
    /// 스텝 번호는 알람 띠 · 스텝 목록과 같은 시퀀스 안 1-기반 위치(두 자리)다.
    /// </summary>
    public static IReadOnlyList<SequenceProblemRow> Build(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var rows = new List<SequenceProblemRow>();
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var missingFeed = FeedStepRule.MissingFeed(project).ToHashSet();
        foreach (var sequence in project.Sequences)
        {
            if (sequence is null) continue;
            var owner = units.FirstOrDefault(unit => unit.Id == sequence.UnitId)?.Name is { Length: > 0 } unitName ? unitName : sequence.Name;
            // 사용자 결정 2026-12-05: 투입 스텝이 없으면 실행해도 제품이 들어오지 않는다. 누르면 시퀀스 첫 스텝(투입 스텝을 넣을 자리)을 연다.
            if (missingFeed.Contains(sequence) && sequence.Steps.FirstOrDefault(step => step is not null) is { } first)
                rows.Add(new SequenceProblemRow(
                    Format("Shell.Problems.SeqTitle", owner, OpenVisionLanguageService.T("Shell.Problems.SeqNoFeedTitle")),
                    OpenVisionLanguageService.T("Shell.Problems.SeqNoFeed"),
                    sequence.Id, first.Id));

            var problems = SequenceFlowProblems.Find(sequence);
            if (problems.Count == 0) continue;
            string Label(int index) => $"{index + 1:00} {sequence.Steps[index].Name}".TrimEnd();

            foreach (var cycle in problems.Where(problem => problem.Kind == SequenceFlowProblemKind.Cycle))
                rows.Add(new SequenceProblemRow(
                    Format("Shell.Problems.SeqTitle", owner, Label(cycle.StepIndex)),
                    Format("Shell.Problems.SeqCycle", Label(cycle.StepIndex), Label(cycle.TargetIndex)),
                    sequence.Id, cycle.StepId));

            var unreachable = problems.Where(problem => problem.Kind == SequenceFlowProblemKind.Unreachable).ToList();
            if (unreachable.Count == 0) continue;
            const int shownLimit = 5;
            var shown = string.Join(", ", unreachable.Take(shownLimit).Select(problem => Label(problem.StepIndex)));
            if (unreachable.Count > shownLimit) shown += " " + Format("R5A0.More", unreachable.Count - shownLimit);
            rows.Add(new SequenceProblemRow(
                Format("Shell.Problems.SeqTitle", owner, Format("Shell.Problems.SeqUnreachableCount", unreachable.Count)),
                Format("Shell.Problems.SeqUnreachable", shown),
                sequence.Id, unreachable[0].StepId));
        }
        return rows;
    }

    private static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);
}
