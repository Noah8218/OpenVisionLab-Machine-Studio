using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum SequenceLanePathKind { End, Missing, Loop, Branch, Extra }

/// <summary>한 경로를 따라간 결과. Steps는 경로에 든 스텝(끝 표식 Complete/None은 제외), EndText는 그 경로가 끝난 이유 문구다.</summary>
public sealed record SequenceLanePath(IReadOnlyList<SequenceStepDefinition> Steps, SequenceLanePathKind Kind, string At, string EndText);

/// <summary>
/// 역할: 시퀀스 한 개를 "분기 앞(Pre) / 판정 분기 / OK 경로 / NG 경로 / 합류 뒤(Tail) / 그 밖(Other)"으로 요약한 흐름 모델이다(시안 r44LaneModel).
/// 흐름: SequenceLaneModelBuilder.Build가 만든다. 화면은 아직 연결하지 않았다.
/// 상태: 생성 후 바뀌지 않는다. 저장 데이터가 아니다.
/// </summary>
public sealed class SequenceLaneModel
{
    public IReadOnlyList<SequenceStepDefinition> Pre { get; init; } = [];
    public SequenceStepDefinition? Branch { get; init; }
    public IReadOnlyList<SequenceStepDefinition> Ok { get; init; } = [];
    public IReadOnlyList<SequenceStepDefinition> Ng { get; init; } = [];
    public IReadOnlyList<SequenceStepDefinition> Tail { get; init; } = [];
    public IReadOnlyList<SequenceStepDefinition> Other { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string PreEnd { get; init; } = string.Empty;
    public string OkEnd { get; init; } = string.Empty;
    public string NgEnd { get; init; } = string.Empty;
    public string TailEnd { get; init; } = string.Empty;
}

/// <summary>
/// 역할: 시퀀스의 연결(NextStepId, 분기의 OK/NG)을 따라가 SequenceLaneModel을 만든다(시안 r44Path / r44LaneModel).
/// 흐름: 시작 스텝(Steps[0])에서 따라가다 처음 만난 분기가 레인의 분기다. 분기 뒤는 OK/NG를 각각 따라가 같은 꼬리로 끝나면 합류로 묶는다.
/// 상태: 상태 없는 정적 규칙이다.
/// </summary>
public static class SequenceLaneModelBuilder
{
    private const string EndId = "END";

    public static SequenceLaneModel Build(SequenceDefinition sequence)
    {
        var steps = sequence.Steps;
        var main = Follow(sequence, steps.Count > 0 ? steps[0].Id : EndId);
        var branch = main.Kind == SequenceLanePathKind.Branch ? main.Steps[^1] : null;
        var pre = branch is null ? main.Steps : main.Steps.Take(main.Steps.Count - 1).ToList();
        var ok = (IReadOnlyList<SequenceStepDefinition>)[];
        var ng = (IReadOnlyList<SequenceStepDefinition>)[];
        var tail = (IReadOnlyList<SequenceStepDefinition>)[];
        string okEnd = string.Empty, ngEnd = string.Empty, tailEnd = string.Empty;
        var warnings = new List<string>();

        void Warn(string labelKey, SequenceLanePath path)
        {
            if (path.Kind != SequenceLanePathKind.End)
            {
                warnings.Add(OpenVisionLanguageService.T(labelKey) + ": " + path.EndText);
            }
        }

        if (branch is not null)
        {
            var blocked = pre.Select(s => s.Id).Append(branch.Id).ToList();
            var a = Follow(sequence, NextId(sequence, branch), blocked);
            var b = Follow(sequence, branch.FailureStepId ?? string.Empty, blocked);
            var bIds = b.Steps.Select(s => s.Id).ToHashSet();
            var join = a.Steps.FirstOrDefault(s => bIds.Contains(s.Id));
            var ai = join is null ? -1 : IndexOf(a.Steps, join.Id);
            var bj = join is null ? -1 : IndexOf(b.Steps, join.Id);
            // 합류 판정: 공통 스텝부터 끝까지 양쪽 순서가 같아야 한다. 순서가 다르면 단순 합류로 요약하지 않는다.
            var sameSuffix = join is not null
                && a.Steps.Count - ai == b.Steps.Count - bj
                && Enumerable.Range(0, a.Steps.Count - ai).All(i => a.Steps[ai + i].Id == b.Steps[bj + i].Id);

            if (sameSuffix)
            {
                ok = a.Steps.Take(ai).ToList();
                ng = b.Steps.Take(bj).ToList();
                tail = a.Steps.Skip(ai).ToList();
                okEnd = ngEnd = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Summary.Join"), StepLabel(sequence, join!.Id));
                tailEnd = a.EndText;
                Warn("SequenceGeneration.Summary.WarnJoin", a);
            }
            else
            {
                ok = a.Steps;
                ng = b.Steps;
                okEnd = a.EndText;
                ngEnd = b.EndText;
                Warn("SequenceGeneration.Summary.WarnOk", a);
                Warn("SequenceGeneration.Summary.WarnNg", b);
                if (join is not null)
                {
                    warnings.Add(OpenVisionLanguageService.T("SequenceGeneration.Summary.JoinOrderDiffers"));
                }
            }
        }
        else
        {
            Warn("SequenceGeneration.Summary.WarnStart", main);
        }

        var covered = pre.Concat(branch is null ? [] : [branch]).Concat(ok).Concat(ng).Concat(tail).Select(s => s.Id).ToHashSet();
        var other = steps.Where(s => !covered.Contains(s.Id) && !IsEndMarker(s)).ToList();

        return new SequenceLaneModel
        {
            Pre = pre,
            Branch = branch,
            Ok = ok,
            Ng = ng,
            Tail = tail,
            Other = other,
            Warnings = warnings,
            PreEnd = main.EndText,
            OkEnd = okEnd,
            NgEnd = ngEnd,
            TailEnd = tailEnd
        };
    }

    /// <summary>startId부터 연결을 따라간다. blocked에 든 Id는 이미 지난 스텝으로 보고 순환으로 끊는다.</summary>
    internal static SequenceLanePath Follow(SequenceDefinition sequence, string startId, IEnumerable<string>? blocked = null)
    {
        var list = new List<SequenceStepDefinition>();
        var seen = new HashSet<string>(blocked ?? []);
        var id = startId;
        while (true)
        {
            if (id == EndId)
            {
                return new(list, SequenceLanePathKind.End, id, OpenVisionLanguageService.T("R24.CycleEnd"));
            }

            if (string.IsNullOrEmpty(id))
            {
                return new(list, SequenceLanePathKind.Missing, string.Empty, OpenVisionLanguageService.T("SequenceGeneration.Summary.Missing"));
            }

            var step = sequence.Steps.FirstOrDefault(s => s.Id == id);
            if (step is null)
            {
                return new(list, SequenceLanePathKind.Missing, id,
                    string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Summary.UnknownStep"), id));
            }

            // Complete/None은 사이클 끝 표식이라 경로에 넣지 않는다.
            if (IsEndMarker(step))
            {
                return new(list, SequenceLanePathKind.End, id, OpenVisionLanguageService.T("R24.CycleEnd"));
            }

            if (!seen.Add(id))
            {
                return new(list, SequenceLanePathKind.Loop, id,
                    string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Summary.LoopEnd"), StepLabel(sequence, id)));
            }

            list.Add(step);
            if (step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
            {
                return new(list, SequenceLanePathKind.Branch, id,
                    string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Summary.NestedBranch"), StepLabel(sequence, id)));
            }

            var next = NextId(sequence, step);
            // 앱 생성기는 판정 대기 스텝의 실패 연결을 다음 스텝과 같게 채우므로, 다음과 다른 대체 연결일 때만 멈춘다(시안은 판정 대기이면 항상 멈춤).
            if (Diverges(step.FailureStepId, next) || Diverges(step.ErrorStepId, next))
            {
                return new(list, SequenceLanePathKind.Extra, id,
                    string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SequenceGeneration.Summary.Alternate"), StepLabel(sequence, id)));
            }

            id = next;
        }
    }

    /// <summary>"N. 이름"(목록 안 1부터). 끝 표식 스텝은 "사이클 종료". 목록에 없는 Id는 Id 그대로 돌려준다.</summary>
    public static string StepLabel(SequenceDefinition sequence, string id)
    {
        if (id == EndId)
        {
            return OpenVisionLanguageService.T("R24.CycleEnd");
        }

        var index = sequence.Steps.FindIndex(s => s.Id == id);
        if (index < 0)
        {
            return id;
        }

        return IsEndMarker(sequence.Steps[index])
            ? OpenVisionLanguageService.T("R24.CycleEnd")
            : (index + 1).ToString(CultureInfo.InvariantCulture) + ". " + sequence.Steps[index].Name;
    }

    private static bool IsEndMarker(SequenceStepDefinition step) => step.Action is SequenceStepAction.Complete or SequenceStepAction.None;

    private static bool Diverges(string? alternate, string next) => !string.IsNullOrEmpty(alternate) && alternate != next;

    // 다음 = NextStepId, 비면 목록상 다음 스텝, 그것도 없으면 끝.
    private static string NextId(SequenceDefinition sequence, SequenceStepDefinition step)
    {
        if (!string.IsNullOrEmpty(step.NextStepId))
        {
            return step.NextStepId;
        }

        var index = sequence.Steps.IndexOf(step);
        return index >= 0 && index + 1 < sequence.Steps.Count ? sequence.Steps[index + 1].Id : EndId;
    }

    private static int IndexOf(IReadOnlyList<SequenceStepDefinition> steps, string id)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }
}
