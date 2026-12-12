using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Sequence.Authoring;

public enum SequenceFlowProblemKind { Cycle, Unreachable }

/// <summary>
/// StepIndex: 문제 스텝의 시퀀스 안 0-기반 위치(화면 번호는 +1). Cycle이면 TargetStepId · TargetIndex가 되돌아가는 앞쪽 스텝이다.
/// Unreachable이면 TargetStepId는 null, TargetIndex는 -1이다.
/// </summary>
public sealed record SequenceFlowProblem(SequenceFlowProblemKind Kind, string StepId, int StepIndex, string? TargetStepId, int TargetIndex);

/// <summary>
/// 역할: 시퀀스 연결만 보고 끝나지 않는 순환과 실행되지 않는 스텝을 찾는다(문제 목록 · 시험용, 프로젝트를 바꾸지 않는다).
/// 연결 규칙은 편집기의 도달 경고(SequenceStepEditorCollection.SetReachability)와 같다: 첫 스텝에서 시작해 다음(비면 목록의 다음) · 실패 갈래 · 오류 연결을 따르고,
/// 사이클 완료(Complete) · None에서 멈춘다.
/// 순환: 첫 스텝에서 깊이 우선으로 따라가다 지금 경로의 앞쪽 스텝으로 돌아가는 연결이 있고, 그 연결의 출발 스텝에서 어떤 연결로도 사이클 완료에 닿지 못하면
/// 끝나지 않는 순환으로 본다(반복 스텝 Loop의 되돌아가는 실패 갈래와 끝으로 나갈 길이 있는 재시도 갈래는 문제로 보지 않는다).
/// </summary>
public static class SequenceFlowProblems
{
    public static IReadOnlyList<SequenceFlowProblem> Find(SequenceDefinition sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var steps = sequence.Steps;
        var problems = new List<SequenceFlowProblem>();
        if (steps.Count == 0) return problems;

        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < steps.Count; i++)
            if (steps[i] is { } step && !string.IsNullOrEmpty(step.Id)) indexById.TryAdd(step.Id, i);

        List<int> Targets(int index)
        {
            var step = steps[index];
            var targets = new List<int>();
            if (step is null || step.Action is SequenceStepAction.Complete or SequenceStepAction.None) return targets;
            string? next = string.IsNullOrWhiteSpace(step.NextStepId) ? (index + 1 < steps.Count ? steps[index + 1]?.Id : null) : step.NextStepId;
            foreach (var id in new[] { next, step.FailureStepId, step.ErrorStepId })
                if (!string.IsNullOrWhiteSpace(id) && indexById.TryGetValue(id, out int target) && !targets.Contains(target)) targets.Add(target);
            return targets;
        }

        var edges = Enumerable.Range(0, steps.Count).Select(Targets).ToList();

        // 끝(사이클 완료 · None)에 닿을 수 있는 스텝: 끝에서 연결을 거꾸로 따라간다.
        var reachesEnd = new bool[steps.Count];
        var incoming = Enumerable.Range(0, steps.Count).Select(_ => new List<int>()).ToList();
        for (int from = 0; from < steps.Count; from++)
            foreach (int to in edges[from]) incoming[to].Add(from);
        var pending = new Stack<int>(Enumerable.Range(0, steps.Count).Where(i => steps[i]?.Action is SequenceStepAction.Complete or SequenceStepAction.None));
        while (pending.Count > 0)
        {
            int index = pending.Pop();
            if (reachesEnd[index]) continue;
            reachesEnd[index] = true;
            foreach (int from in incoming[index]) if (!reachesEnd[from]) pending.Push(from);
        }

        // 첫 스텝에서 깊이 우선: 지금 경로(onPath)의 스텝으로 돌아가는 연결이 되돌아가는 연결이다.
        var state = new byte[steps.Count]; // 0 = 안 감, 1 = 지금 경로, 2 = 끝남
        var stack = new Stack<(int Index, int Edge)>();
        stack.Push((0, 0));
        state[0] = 1;
        while (stack.Count > 0)
        {
            var (index, edge) = stack.Pop();
            if (edge >= edges[index].Count)
            {
                state[index] = 2;
                continue;
            }
            stack.Push((index, edge + 1));
            int target = edges[index][edge];
            if (state[target] == 0)
            {
                state[target] = 1;
                stack.Push((target, 0));
            }
            else if (state[target] == 1 && steps[index]?.Action != SequenceStepAction.Loop && !reachesEnd[index])
            {
                problems.Add(new SequenceFlowProblem(SequenceFlowProblemKind.Cycle, steps[index]!.Id, index, steps[target]?.Id, target));
            }
        }

        for (int i = 0; i < steps.Count; i++)
            if (state[i] == 0 && steps[i] is { } unreachable)
                problems.Add(new SequenceFlowProblem(SequenceFlowProblemKind.Unreachable, unreachable.Id, i, null, -1));
        return problems;
    }
}
