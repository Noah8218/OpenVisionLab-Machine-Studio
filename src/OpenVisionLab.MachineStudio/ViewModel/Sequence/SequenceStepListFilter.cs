using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>왼쪽 스텝 목록의 분야 칩 한 개. Key는 필터 값(전체 = 빈 글), Label은 "이름 개수".</summary>
public sealed record SequenceStepChip(string Key, string Label, string Name = "", string Count = "");

/// <summary>왼쪽 스텝 목록 분야 분류(명세 spec5 "스텝 (N)" 모드, 시안 r66StepCategory). 배출·축 이동 완료 대기는 동작.</summary>
public static class SequenceStepListFilter
{
    public const int PageSize = 40;
    public static readonly string[] Categories = ["detect", "action", "vision", "branch"];

    public static string CategoryOf(SequenceStepAction action) => action switch
    {
        SequenceStepAction.WaitSignal or SequenceStepAction.Wait => "detect",
        SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult => "vision",
        SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.Loop => "branch",
        _ => "action"
    };
}
