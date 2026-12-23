using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>"삽입 위치" 목록의 한 줄. AnchorStepId가 null이면 "맨 앞(#01 앞)", 분기 스텝 줄은 Path가 Ok · Ng, 그 밖은 None.</summary>
public sealed record StepInsertPosition(string Label, string? AnchorStepId, SequenceInsertBranchPath Path, bool DeviceOnly = false)
{
    // DeviceOnly는 장치 추가 대화상자의 "장치만 배치" 줄이다(스텝을 넣지 않는다). 앵커가 없어도 "맨 앞"이 아니다.
    public bool IsFirst => AnchorStepId is null && !DeviceOnly;
}

/// <summary>
/// spec5:347-363 [스텝 삽입] 대화상자의 위치 목록 · 기본 선택(A2-5) · 삽입 호출을 한 곳에 둔다(장치 속성 단추와 카드 [스텝 삽입…]이 같이 쓴다).
/// 목록 계산(Build · DefaultPosition)은 스텝 정의만 보는 순수 계산이다. 종료 스텝은 뒤에 넣을 수 없어 목록에 없다.
/// </summary>
public static class StepInsertPositionList
{
    /// <summary>스텝 순서대로 "#번호 이름 뒤"(분기는 OK · NG 두 줄)를 만들고 마지막에 "맨 앞(#01 앞)"을 붙인다. 번호는 목록 위치(1부터)다.</summary>
    public static IReadOnlyList<StepInsertPosition> Build(IReadOnlyList<SequenceStepDefinition> steps) =>
        Build(steps, null, null);

    internal static IReadOnlyList<StepInsertPosition> Build(IReadOnlyList<SequenceStepDefinition> steps, string? sequenceId, string? exampleSource)
    {
        var positions = new List<StepInsertPosition>();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (IsTerminal(step)) continue;
            var number = (index + 1).ToString("00", CultureInfo.InvariantCulture);
            var name = ScreenNames.StepLabel(step, sequenceId, exampleSource);
            if (IsBranch(step))
            {
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("StepInsertPos.OkPath", "#{0} {1} (OK 경로 뒤)", "#{0} {1} (OK 경로 뒤)"), number, name), step.Id, SequenceInsertBranchPath.Ok));
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("StepInsertPos.NgPath", "#{0} {1} (NG 경로 뒤)", "#{0} {1} (NG 경로 뒤)"), number, name), step.Id, SequenceInsertBranchPath.Ng));
            }
            else
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("StepInsertPos.After", "#{0} {1} 뒤", "#{0} {1} 뒤"), number, name), step.Id, SequenceInsertBranchPath.None));
        }
        positions.Add(new(OpenVisionLanguageService.T("StepInsertPos.First", "맨 앞(#01 앞)", "맨 앞(#01 앞)"), null, SequenceInsertBranchPath.None));
        return positions;
    }

    /// <summary>
    /// A2-5 기본 선택: 지금 고른 스텝이 분기가 아니면 그 스텝 "뒤". 고른 스텝이 없거나 분기 스텝이면 맨 뒤 스텝 뒤(맨 뒤 스텝이 분기면 "OK 경로 뒤").
    /// 스텝이 하나도 없으면 "맨 앞"이다.
    /// </summary>
    public static StepInsertPosition? DefaultPosition(IReadOnlyList<StepInsertPosition> positions, IReadOnlyList<SequenceStepDefinition> steps, string? selectedStepId)
    {
        var selected = selectedStepId is null ? null : steps.FirstOrDefault(step => step.Id == selectedStepId);
        if (selected is { } && !IsTerminal(selected) && !IsBranch(selected))
            return positions.FirstOrDefault(position => position.AnchorStepId == selected.Id);
        var last = steps.LastOrDefault(step => !IsTerminal(step));
        return last is null
            ? positions.FirstOrDefault(position => position.IsFirst)
            : positions.FirstOrDefault(position => position.AnchorStepId == last.Id && position.Path != SequenceInsertBranchPath.Ng);
    }

    /// <summary>
    /// 고른 줄 뒤에 그 장치의 기본 스텝(LibraryDefaultSteps.BuildKindSteps)을 편집 1건으로 넣고 첫 새 스텝 id를 돌려준다.
    /// 넣을 스텝이 없거나(채널 없음 · 타워램프) 편집기가 거절하면 null이며, 거절 사유는 editor.StructuralEditStatus에 남는다.
    /// </summary>
    internal static string? Insert(SequenceEditorViewModel editor, MachineProjectDocument project, LayoutComponentDefinition part, StepInsertPosition position)
    {
        if (editor.SelectedSequence is not { } sequence) return null;
        string? firstId = null;
        Func<int, IReadOnlyList<SequenceStepDefinition>> build = _ =>
        {
            var chain = LibraryDefaultSteps.BuildKindSteps(project, sequence, part);
            firstId = chain.FirstOrDefault()?.Id;
            return chain;
        };
        var inserted = position.IsFirst
            ? editor.InsertStepsAtFront(build)
            : editor.InsertStepsAt(editor.Steps.FirstOrDefault(step => step.Id == position.AnchorStepId), build, position.Path);
        return inserted ? firstId : null;
    }

    /// <summary>
    /// spec5:354-361 장치 추가 대화상자의 "시퀀스 편집 위치" 목록. 스텝이 있으면 "#번호 이름 뒤에 삽입"(분기는 OK · NG 두 줄) + "맨 앞(#01 앞)에 삽입" + "장치만 배치 (스텝 미삽입)",
    /// 종료 스텝뿐이거나 스텝이 없으면 "첫 스텝으로 생성" + "장치만 배치". L25 창(Build)과 문구가 달라 따로 만든다.
    /// </summary>
    public static IReadOnlyList<StepInsertPosition> BuildForDialog(IReadOnlyList<SequenceStepDefinition> steps) =>
        BuildForDialog(steps, null, null);

    internal static IReadOnlyList<StepInsertPosition> BuildForDialog(IReadOnlyList<SequenceStepDefinition> steps, string? sequenceId, string? exampleSource)
    {
        var positions = new List<StepInsertPosition>();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (IsTerminal(step)) continue;
            var number = (index + 1).ToString("00", CultureInfo.InvariantCulture);
            var name = ScreenNames.StepLabel(step, sequenceId, exampleSource);
            if (IsBranch(step))
            {
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("EquipLib.Pos.OkPath", "#{0} {1} (OK 경로 뒤)에 삽입", "#{0} {1} (OK 경로 뒤)에 삽입"), number, name), step.Id, SequenceInsertBranchPath.Ok));
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("EquipLib.Pos.NgPath", "#{0} {1} (NG 경로 뒤)에 삽입", "#{0} {1} (NG 경로 뒤)에 삽입"), number, name), step.Id, SequenceInsertBranchPath.Ng));
            }
            else
                positions.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("EquipLib.Pos.After", "#{0} {1} 뒤에 삽입", "#{0} {1} 뒤에 삽입"), number, name), step.Id, SequenceInsertBranchPath.None));
        }

        if (positions.Count > 0)
        {
            positions.Add(new(OpenVisionLanguageService.T("EquipLib.Pos.First", "맨 앞(#01 앞)에 삽입", "맨 앞(#01 앞)에 삽입"), null, SequenceInsertBranchPath.None));
            positions.Add(new(OpenVisionLanguageService.T("EquipLib.Pos.DeviceOnlyWithSteps", "장치만 배치 (스텝 미삽입)", "장치만 배치 (스텝 미삽입)"), null, SequenceInsertBranchPath.None, DeviceOnly: true));
        }
        else
        {
            positions.Add(new(OpenVisionLanguageService.T("EquipLib.Pos.CreateFirst", "첫 스텝으로 생성", "첫 스텝으로 생성"), null, SequenceInsertBranchPath.None));
            positions.Add(new(OpenVisionLanguageService.T("EquipLib.Pos.DeviceOnly", "장치만 배치", "장치만 배치"), null, SequenceInsertBranchPath.None, DeviceOnly: true));
        }
        return positions;
    }

    /// <summary>
    /// spec5:357 대화상자 기본 선택: 첫 inspect(WaitVisionResult) → 첫 wait(WaitSignal) → 끝에서 두 번째 → 마지막. 기존 장치 추가의 앵커 규칙(FindAnchorStep)과 같고,
    /// 고른 스텝이 분기면 OK 경로 줄이다. 자리 스텝을 못 찾으면(스텝 없음 · 종료 스텝뿐) 맨 앞(첫 스텝으로 생성)이다. L25 창의 A2-5 기본 규칙(DefaultPosition)과 다르다.
    /// </summary>
    public static StepInsertPosition? DefaultPositionForDialog(IReadOnlyList<StepInsertPosition> positions, IReadOnlyList<SequenceStepDefinition> steps)
    {
        if (LayoutAuthoringHistoryViewModel.FindAnchorStep(steps) is { } anchor && !IsTerminal(anchor)
            && positions.FirstOrDefault(position => position.AnchorStepId == anchor.Id && position.Path != SequenceInsertBranchPath.Ng) is { } chosen)
            return chosen;
        return positions.FirstOrDefault(position => position.IsFirst);
    }

    /// <summary>
    /// 장치 추가 대화상자용 삽입: 편집기 화면 상태와 무관하게 유닛 시퀀스 모델에 고른 줄 뒤(맨 앞이면 맨 앞)로 기본 스텝을 넣고 새 스텝을 돌려준다.
    /// 되돌리기 기록은 부르는 쪽(LayoutAuthoringMutationWorkflow.TryAdd)이 장치 추가와 한 건으로 묶는다. 장치만 배치 · 스텝 없음 · 만들 스텝 없음 · 편집기 거절이면 빈 목록이며,
    /// 거절하면 시퀀스를 넣기 전 모습으로 되돌린다.
    /// </summary>
    internal static IReadOnlyList<SequenceStepDefinition> InsertIntoSequence(MachineProjectDocument project, SequenceDefinition sequence, LayoutComponentDefinition part, StepInsertPosition position)
    {
        if (position.DeviceOnly || sequence.Steps.Count == 0) return [];
        var chain = LibraryDefaultSteps.BuildKindSteps(project, sequence, part);
        if (chain.Count == 0) return [];
        var snapshot = System.Text.Json.JsonSerializer.Serialize(sequence.Steps);
        foreach (var added in chain) added.NameMode = SequenceStepNameMode.Auto;
        var editor = new SequenceDefinitionEditor();
        SequenceEditResult After(string afterId, SequenceStepDefinition step, SequenceInsertBranchPath path) =>
            SequenceDefinitionEditor.IsStrictLinear(sequence) ? editor.InsertAfter(sequence, afterId, step) : editor.InsertAfterKeepingLinks(sequence, afterId, step, path);
        var result = position.IsFirst ? editor.InsertAtFront(sequence, chain[0]) : After(position.AnchorStepId!, chain[0], position.Path);
        for (var index = 1; result.IsAccepted && index < chain.Count; index++)
            result = After(chain[index - 1].Id, chain[index], SequenceInsertBranchPath.None);
        if (result.IsAccepted) return chain;
        var restored = System.Text.Json.JsonSerializer.Deserialize<List<SequenceStepDefinition>>(snapshot)!;
        sequence.Steps.Clear();
        sequence.Steps.AddRange(restored);
        return [];
    }

    private static bool IsTerminal(SequenceStepDefinition step) => step.Action is SequenceStepAction.Complete or SequenceStepAction.None;

    private static bool IsBranch(SequenceStepDefinition step) => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange;
}
