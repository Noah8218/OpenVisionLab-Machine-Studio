using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 역할: 촬영 스텝(TriggerCamera + 바로 뒤 판정 대기 WaitVisionResult)이 첫 배출 스텝보다 뒤에 있을 때 첫 판정 분기 · 배출 스텝 바로 앞으로 옮긴다(spec5 R5ZR3).
/// 흐름: 계획 찾기(첫 배출 · 촬영 · 묶음 길이 · 들어갈 자리) → 묶음에 들어오던 연결을 묶음 다음 스텝으로 잇기 → 들어갈 자리로 들어오던 연결을 묶음으로 돌리기 → 목록 순서 바꾸기.
/// 상태: 없음(static). 스텝 id는 바꾸지 않는다. 옮길 것이 없으면 false를 돌려주고 시퀀스를 바꾸지 않는다.
/// 연관 클래스: RunAlarmItemBuilder(단추를 만들 때 CanMove), 값 고치기 구현(적용할 때 TryMove).
/// </summary>
public static class CaptureStepMover
{
    private sealed record Plan(int CaptureIndex, int GroupLength, int TargetIndex);

    public static bool CanMove(SequenceDefinition sequence, string cameraId) => Find(sequence, cameraId) is not null;

    public static bool TryMove(SequenceDefinition sequence, string cameraId)
    {
        if (Find(sequence, cameraId) is not { } plan) return false;
        var steps = sequence.Steps;
        int last = plan.CaptureIndex + plan.GroupLength - 1;
        var group = steps.GetRange(plan.CaptureIndex, plan.GroupLength);
        string firstId = group[0].Id, targetId = steps[plan.TargetIndex].Id, afterId = NextOf(steps, last)!;

        // 목록 순서를 바꾸면 달라지는 암묵 연결(NextStepId 없음)을 먼저 명시한다: 묶음 앞 스텝 · 묶음 끝 · 들어갈 자리 앞 스텝.
        foreach (int index in new[] { plan.CaptureIndex - 1, last, plan.TargetIndex - 1 })
            if (index >= 0 && steps[index].Action is not (SequenceStepAction.Complete or SequenceStepAction.None) && string.IsNullOrEmpty(steps[index].NextStepId))
                steps[index].NextStepId = NextOf(steps, index);
        // 묶음 판정 대기의 실패 연결이 성공 연결과 같으면(다음 스텝으로 흘러감) 새 다음 스텝을 따라가게 한다.
        bool lastFailsThrough = group[^1].FailureStepId == afterId;

        // 1) 묶음을 빼며 묶음으로 들어오던 연결을 묶음 다음 스텝으로 잇는다.
        foreach (var other in steps.Where(item => item is not null && !group.Contains(item))) Redirect(other, firstId, afterId);
        // 2) 묶음 끝을 들어갈 자리로 잇고, 들어갈 자리로 들어오던 연결은 묶음 처음으로 돌린다.
        group[^1].NextStepId = targetId;
        if (lastFailsThrough) group[^1].FailureStepId = targetId;
        foreach (var other in steps.Where(item => item is not null && !group.Contains(item))) Redirect(other, targetId, firstId);

        steps.RemoveRange(plan.CaptureIndex, plan.GroupLength);
        steps.InsertRange(plan.TargetIndex, group);
        return true;
    }

    // shortcut: 목록 순서로 "배출보다 뒤"를 판단하고 같은 카메라의 첫 뒤쪽 촬영 스텝을 옮긴다, 같은 카메라 촬영이 여럿이고 경로가 갈라지면 실행 경로 기준으로 바꾼다.
    private static Plan? Find(SequenceDefinition sequence, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var steps = sequence.Steps;
        int firstEject = steps.FindIndex(item => item is { Action: SequenceStepAction.EjectWorkpiece or SequenceStepAction.EjectUnitWorkpiece });
        if (firstEject < 0) return null;
        int capture = steps.FindIndex(firstEject + 1, item => item is { Action: SequenceStepAction.TriggerCamera } && item.TargetId == cameraId);
        if (capture < 0) return null;
        int branch = steps.FindIndex(item => item is { Action: SequenceStepAction.BranchInspection });
        int target = branch >= 0 && branch < firstEject ? branch : firstEject;

        int length = 1;
        while (capture + length < steps.Count && steps[capture + length] is { Action: SequenceStepAction.WaitVisionResult } wait && NextOf(steps, capture + length - 1) == wait.Id) length++;
        // 묶음 다음 스텝이 없거나 이미 들어갈 자리면 이을 곳이 없다.
        string? after = NextOf(steps, capture + length - 1);
        if (string.IsNullOrEmpty(after) || after == steps[target].Id) return null;
        return new Plan(capture, length, target);
    }

    private static string? NextOf(List<SequenceStepDefinition> steps, int index) =>
        string.IsNullOrEmpty(steps[index].NextStepId) ? index + 1 < steps.Count ? steps[index + 1].Id : null : steps[index].NextStepId;

    private static void Redirect(SequenceStepDefinition step, string from, string to)
    {
        if (step.NextStepId == from) step.NextStepId = to;
        if (step.FailureStepId == from) step.FailureStepId = to;
        if (step.ErrorStepId == from) step.ErrorStepId = to;
    }
}
