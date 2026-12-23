using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 흐름도의 단계 컬럼 하나(머리 이름, 소속 노드, 가로 깊이)를 나타낸다.
/// 흐름: SequenceFlowColumnBuilder가 만들고 SequenceTaskLaneViewModel.Columns로 View에 전달된다.
/// 상태: 생성 후 바뀌지 않는다. 저장 데이터가 아니다.
/// 연관 클래스: SequenceTaskGroupViewModel(노드).
/// </summary>
public sealed record SequenceFlowColumn(string Name, int Depth, IReadOnlyList<SequenceTaskGroupViewModel> Groups)
{
    public int StepCount => Groups.Sum(group => group.Steps.Count);
    public string StepCountText => string.Format(OpenVisionLanguageService.T(StepCount == 1 ? "Seq.Flow.OneStep" : "Seq.Flow.StepCount"), StepCount);
    // 노드는 두 하위 열에 열 우선으로 채운다(시안 상태 20: 4개 = 2행, 7개 = 4행).
    public int SubColumns => Groups.Count > 1 ? 2 : 1;
    public int Rows => (Groups.Count + 1) / 2;
}

/// <summary>
/// 역할: 한 시퀀스 레인의 노드를 "투입·준비 / 이동·촬영 / 판정 분기 / OK 경로 / NG 경로" 컬럼으로 나눈다.
/// 흐름: 판정 분기 앞은 동작 종류로 두 컬럼, 분기는 한 컬럼, 분기 뒤는 OK 도달(다음 경로만 따라감)과 NG 도달(분기·분기 뒤 모든 실패 경로에서 시작) 여부로 나누고 컬럼당 MaxNodes개를 넘으면 "(계속)"으로 잇는다.
/// 상태: 상태 없는 정적 규칙이다.
/// 연관 클래스: SequenceTaskLaneViewModel(호출, Routes 설정 뒤), SequenceFlowColumn(결과).
/// </summary>
public static class SequenceFlowColumnBuilder
{
    public const int MaxNodes = 8;

    public static IReadOnlyList<SequenceFlowColumn> Build(IReadOnlyList<SequenceTaskGroupViewModel> groups, bool showStepList = false)
    {
        var columns = new List<SequenceFlowColumn>();
        if (showStepList)
        {
            Add("Seq.Flow.FallbackList", 0, groups);
            return columns;
        }

        var mainPath = new HashSet<SequenceTaskGroupViewModel>();
        SequenceTaskGroupViewModel? decision = null;
        for (var node = groups.FirstOrDefault(); node is not null && mainPath.Add(node);
             node = node.Routes.FirstOrDefault(route => route.PropertyName == nameof(SequenceStepEditorItem.NextStepId))?.Target)
        {
            // Some inspection waits continue to the same step for either result. They do not split the displayed flow.
            if (node.Routes.Any(failure => failure.PropertyName == nameof(SequenceStepEditorItem.FailureStepId)
                && failure.IsValid && failure.Source.HasFailureRoute && !string.IsNullOrWhiteSpace(failure.Source.FailureStepId)
                && node.Routes.Any(next => next.Source == failure.Source && next.PropertyName == nameof(SequenceStepEditorItem.NextStepId)
                    && next.IsValid && next.TargetId != failure.TargetId)))
            {
                decision = node;
                break;
            }
        }
        int branch = decision is null ? -1 : IndexWhere(groups, 0, group => ReferenceEquals(group, decision));
        var before = branch < 0 ? groups : groups.Take(branch).ToArray();
        int move = IndexWhere(before, 0, group => group.Steps.Any(step => step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone or SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult));
        Add("Seq.Flow.Prepare", 0, move < 0 ? before : before.Take(move));
        if (move >= 0) Add("Seq.Flow.MoveCapture", 0, before.Skip(move));
        if (branch < 0) return columns;

        Add("Seq.Flow.Branch", 1, new[] { groups[branch] });
        var after = groups.Skip(branch + 1).ToArray();
        var failureStarts = after.Where(group => group.Steps.Any(step => step.HasFailureRoute)).Prepend(groups[branch]).ToArray();
        var ngOnly = Reach(failureStarts, nameof(SequenceStepEditorItem.FailureStepId), null, after);
        ngOnly.ExceptWith(Reach(new[] { groups[branch] }, nameof(SequenceStepEditorItem.NextStepId), nameof(SequenceStepEditorItem.NextStepId), after));
        bool analog = groups[branch].Steps.Any(step => step.Action == SequenceStepAction.BranchAnalogRange);
        Add(analog ? "Sequence.AnalogInRange" : "Seq.Flow.Ok", 2, after.Where(group => !ngOnly.Contains(group)));
        Add(analog ? "Sequence.AnalogOutsideRange" : "Seq.Flow.Ng", 2, after.Where(ngOnly.Contains));
        return columns;

        void Add(string key, int depth, IEnumerable<SequenceTaskGroupViewModel> members)
        {
            var list = members.ToArray();
            for (int start = 0; start < list.Length; start += MaxNodes)
                columns.Add(new SequenceFlowColumn(OpenVisionLanguageService.T(key) + (start > 0 ? " " + OpenVisionLanguageService.T("Seq.Flow.Continued") : string.Empty), depth, list.Skip(start).Take(MaxNodes).ToArray()));
        }
    }

    private static int IndexWhere(IReadOnlyList<SequenceTaskGroupViewModel> groups, int from, Func<SequenceTaskGroupViewModel, bool> match)
    {
        for (int index = from; index < groups.Count; index++) if (match(groups[index])) return index;
        return -1;
    }

    // 시작 그룹들의 startProperty 경로에서 앞으로만 따라가며 닿는 분기 뒤 그룹. followProperty가 null이면 터미널이 아닌 모든 경로를 따라간다.
    private static HashSet<SequenceTaskGroupViewModel> Reach(IEnumerable<SequenceTaskGroupViewModel> starts, string startProperty, string? followProperty, IReadOnlyList<SequenceTaskGroupViewModel> after)
    {
        var reached = new HashSet<SequenceTaskGroupViewModel>();
        var pending = new Stack<SequenceTaskGroupViewModel>(starts.SelectMany(start => start.Routes).Where(route => route.PropertyName == startProperty && route.Target is not null).Select(route => route.Target!));
        while (pending.Count > 0)
        {
            var group = pending.Pop();
            if (!after.Contains(group) || !reached.Add(group)) continue;
            foreach (var route in group.Routes) if (route.Target is not null && !route.IsTerminal && (followProperty is null || route.PropertyName == followProperty)) pending.Push(route.Target);
        }
        return reached;
    }
}
