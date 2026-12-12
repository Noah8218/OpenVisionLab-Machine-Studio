namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>시안 v24 E17 문제 목록 행 상태. 변경 취소(초안 버림)면 "적용하면 해결" 행은 다시 "문제 있음"이 된다.</summary>
public enum CameraProblemState
{
    /// <summary>적용된 설정에 문제가 있고, 초안이 없거나 초안으로도 풀리지 않는다.</summary>
    Open,
    /// <summary>적용된 설정에는 문제가 있지만 지금 초안 값이면 풀린다. [변경 적용]을 눌러야 반영된다.</summary>
    ResolvesOnApply,
    /// <summary>앞서 열었을 때 있던 문제가 적용 뒤 다시 점검해 통과했다. 목록을 다시 열면 빠진다.</summary>
    Resolved,
}

/// <summary>고치기 단추 묶음: 같은 뜻(검출 기준 유지 · 요구 변경 · 촬영 간격)의 단추들과 그 앞의 작은 설명 한 줄.</summary>
public sealed record CameraProblemFixGroup(string Caption, IReadOnlyList<CameraProblemFix> Fixes)
{
    public bool HasFixes => Fixes.Count > 0;
}

/// <summary>
/// [문제 목록] 팝업 한 줄. 굵은 줄 = "카메라 이름 · 태그 · 묶음", 오른쪽 = 상태, 아래 = 원인과 고칠 방법(또는 상태 설명), 그 아래 = 고치기 단추(문제 있음일 때만).
/// </summary>
public sealed record CameraProblemRow(CameraSetupProblem Problem, CameraProblemState State)
{
    public string CameraId => Problem.CameraId;

    /// <summary>
    /// "카메라 이름 · 태그 · 묶음 — 원인 한 줄(Short)". 역할 실습 R1(트레이)에서 "… · 위치 / 문제 있음"만 보여 무엇이 문제인지 알 수 없었다.
    /// 자세한 원인 · 고칠 방법은 아래 줄(DetailText)에 그대로 둔다.
    /// </summary>
    public string Title => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26B.RowTitle"),
        GroupText.Length > 0 ? $"{Problem.CameraText} · {GroupText}" : Problem.CameraText, Problem.Short);

    public string GroupText => Problem.Group switch
    {
        "judge" => OpenVisionLanguageService.T("V26B.GroupJudge"),
        "place" => OpenVisionLanguageService.T("V26B.GroupPlace"),
        _ => string.Empty,
    };

    public string StateText => OpenVisionLanguageService.T(State switch
    {
        CameraProblemState.ResolvesOnApply => "V26B.StateOnApply",
        CameraProblemState.Resolved => "V26B.StateResolved",
        _ => "V26B.StateOpen",
    });

    public string DetailText => State switch
    {
        CameraProblemState.ResolvesOnApply => OpenVisionLanguageService.T("V26B.OnApplyNote"),
        CameraProblemState.Resolved => OpenVisionLanguageService.T("V26B.ResolvedNote"),
        _ => Problem.Detail,
    };

    public bool IsOpen => State == CameraProblemState.Open;
    public bool IsResolvesOnApply => State == CameraProblemState.ResolvesOnApply;
    public bool IsResolved => State == CameraProblemState.Resolved;

    /// <summary>문제 있음일 때만 고치기 단추를 보인다. 같은 설명(Note)의 단추를 한 묶음으로 모으고, 글이 없는 제안(범위 밖 안내)은 설명만 남긴다.</summary>
    public IReadOnlyList<CameraProblemFixGroup> FixGroups => !IsOpen ? [] : Problem.Fixes
        .GroupBy(fix => fix.Note)
        .Select(group => new CameraProblemFixGroup(group.Key, group.Where(fix => fix.Label.Length > 0).ToArray()))
        .ToArray();

    public bool HasFixes => FixGroups.Count > 0;
}

/// <summary>
/// 시안 v24 E17 문제 목록 행 만들기. n(상태 줄 "문제 n건")은 적용된 설정 기준이고, 행 상태는 초안과 비교한다.
/// 해결됨: 앞서 목록을 만들 때 있던 문제가 지금 적용값으로 사라졌으면 한 번 보인 뒤 다음 목록부터 빠진다.
/// </summary>
public sealed class CameraProblemListTracker
{
    private Dictionary<string, CameraSetupProblem> _known = new(StringComparer.Ordinal);

    private static string KeyOf(CameraSetupProblem problem) => problem.CameraId + "|" + problem.Key;

    /// <param name="applied">적용된 설정의 문제(ForProject).</param>
    /// <param name="draftProblems">카메라 ID → 그 카메라 초안을 덮어 본 문제. 초안이 없는 카메라는 null.</param>
    public IReadOnlyList<CameraProblemRow> Build(IReadOnlyList<CameraSetupProblem> applied, Func<string, IReadOnlyList<CameraSetupProblem>?> draftProblems)
    {
        var rows = new List<CameraProblemRow>();
        var drafts = new Dictionary<string, IReadOnlyList<CameraSetupProblem>?>(StringComparer.Ordinal);
        foreach (var problem in applied)
        {
            if (!drafts.TryGetValue(problem.CameraId, out var draft)) drafts[problem.CameraId] = draft = draftProblems(problem.CameraId);
            var resolvesOnApply = draft is not null && !draft.Any(candidate => candidate.Key == problem.Key);
            rows.Add(new CameraProblemRow(problem, resolvesOnApply ? CameraProblemState.ResolvesOnApply : CameraProblemState.Open));
        }
        var current = applied.ToDictionary(KeyOf, StringComparer.Ordinal);
        rows.AddRange(_known.Where(pair => !current.ContainsKey(pair.Key)).Select(pair => new CameraProblemRow(pair.Value, CameraProblemState.Resolved)));
        _known = current;
        return rows;
    }
}
