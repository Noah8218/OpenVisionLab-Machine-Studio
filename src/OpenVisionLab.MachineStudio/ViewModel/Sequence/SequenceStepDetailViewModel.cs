using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceStepDetailSetting(string Label, string Value);

/// <summary>스텝 카드 종류 배지의 "〈스텝〉 · 동작·조건·시간 상세" 대화상자(spec5:1050 최소판). 앱이 이미 가진 값만 보여 준다.</summary>
public sealed class SequenceStepDetailViewModel
{
    public SequenceStepDetailViewModel(SequenceEditorViewModel editor, SequenceStepEditorItem step)
    {
        _editor = editor;
        Step = step;
        Title = $"{step.Order}. {step.DisplayName} · {OpenVisionLanguageService.T("Seq.Detail.Title", "동작·조건·시간 상세", "Action, condition and time details")}";
        Settings = new SequenceStepDetailSetting[]
        {
            new(OpenVisionLanguageService.T("Sequence.Action"), step.StepListActionText),
            new(OpenVisionLanguageService.T("Sequence.Target"), step.StepListTargetText),
            new(OpenVisionLanguageService.T("Sequence.Value"), step.StepListParameterText)
        }.Where(row => !string.IsNullOrWhiteSpace(row.Value) && row.Value != "—").ToArray();
        // spec5:925 R5ZD4: 판정 분기 풀이 한 줄. n = 이 스텝 앞 촬영 스텝의 서로 다른 카메라 수.
        int cameras = step.Action == SequenceStepAction.BranchInspection
            ? editor.Steps.Where(item => item.Order < step.Order && item.Action == SequenceStepAction.TriggerCamera && item.TargetId.Length > 0).Select(item => item.TargetId).Distinct(StringComparer.Ordinal).Count() : 0;
        Note = cameras == 0 ? string.Empty : cameras == 1 ? OpenVisionLanguageService.T("R5ZD4.LineOne")
            : string.Format(CultureInfo.InvariantCulture, OpenVisionLanguageService.T("R5ZD4.Line"), cameras);
        LimitText = step.StepTimingText.Length > 0 ? step.StepTimingText
            : SequenceEditorViewModel.EstimateMoveDurationText(editor.Steps, step) ?? OpenVisionLanguageService.T("R24.NoTimeout");
        TimingNote = step.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult
            ? OpenVisionLanguageService.T("Seq.StepTiming.ClockNote") : string.Empty;
        Links = step.IsTerminal
            ? new[] { step.StepListNextText }
            : new[]
            {
                Link("Sequence.Next", step.NextStepId), Link("Sequence.Error", step.ErrorStepId), Link("Sequence.Failure", step.FailureStepId)
            }.Where(text => text.Length > 0).ToArray();
        Issues = editor.ValidationIssues.Where(issue => issue.StepId == step.Id)
            .Select(issue => $"{OpenVisionLanguageService.T("Sequence.Error")} · {issue.Message}")
            .Concat(step.IsUnreachable ? new[] { $"{OpenVisionLanguageService.T("RunCheck.Severity.Warning")} · {step.UnreachableWarningText}" } : [])
            .ToArray();
        // 기존 선택 경로(SelectOverviewStepCommand)를 그대로 쓴다.
        ShowPropertiesCommand = new RelayCommand(_ => editor.SelectOverviewStepCommand.Execute(step), _ => editor.SelectOverviewStepCommand.CanExecute(step));
    }

    private readonly SequenceEditorViewModel _editor;

    public SequenceStepEditorItem Step { get; }
    public string Title { get; }
    public IReadOnlyList<SequenceStepDetailSetting> Settings { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public string LimitText { get; }
    public string TimingNote { get; }
    public bool HasTimingNote => TimingNote.Length > 0;
    public IReadOnlyList<string> Links { get; }
    public IReadOnlyList<string> Issues { get; }
    public bool HasIssues => Issues.Count > 0;
    public ICommand ShowPropertiesCommand { get; }

    private string Link(string labelKey, string targetId) =>
        targetId.Length == 0 ? string.Empty : $"{OpenVisionLanguageService.T(labelKey)} → {StepName(targetId)}";

    // 대상 스텝을 찾으면 "{번호}. {이름}", 없으면(complete 등) Id 그대로.
    private string StepName(string id) => _editor.Steps.FirstOrDefault(item => item.Id == id) is { } target ? $"{target.Order}. {target.DisplayName}" : id;
}
