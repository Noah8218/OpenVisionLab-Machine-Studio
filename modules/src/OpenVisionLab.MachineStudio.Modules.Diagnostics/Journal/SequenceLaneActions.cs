using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SequenceLaneActions
{
    private readonly Func<SequenceEditorViewModel?> _editor;
    private readonly Func<MainViewModel?> _main;
    private readonly Action<ISequenceEditingShellModule, SequenceStepInsertPopupViewModel> _showInsert;
    private readonly Func<string, bool> _showWarnings;

    internal SequenceLaneActions(Func<SequenceEditorViewModel?> editor, Func<MainViewModel?> main,
        Action<ISequenceEditingShellModule, SequenceStepInsertPopupViewModel> showInsert, Func<string, bool> showWarnings)
    {
        _editor = editor;
        _main = main;
        _showInsert = showInsert;
        _showWarnings = showWarnings;
        InsertNextCommand = new RelayCommand(item => Insert(item, SequenceInsertBranchPath.None));
        InsertOkCommand = new RelayCommand(item => Insert(item, SequenceInsertBranchPath.Ok));
        InsertNgCommand = new RelayCommand(item => Insert(item, SequenceInsertBranchPath.Ng));
        OpenFullFlowCommand = new RelayCommand(_ => OpenFullFlow());
        ShowWarningsCommand = new RelayCommand(ShowWarnings);
    }

    public ICommand InsertNextCommand { get; }
    public ICommand InsertOkCommand { get; }
    public ICommand InsertNgCommand { get; }
    public ICommand OpenFullFlowCommand { get; }
    public ICommand ShowWarningsCommand { get; }

    private void Insert(object? parameter, SequenceInsertBranchPath path)
    {
        if (parameter is not SequenceLaneStepItem item || _editor() is not { } editor || _main() is not { } main) return;
        var step = editor.Steps.FirstOrDefault(candidate => string.Equals(candidate.Id, item.StepId, StringComparison.Ordinal));
        if (step is null || !editor.RequestStepInsertCommand.CanExecute(step) || editor.IsStepTestBusy) return;
        if (MachineModules.Current.Get<ISequenceEditingShellModule>() is not { } sequenceEditing || sequenceEditing.ActivateOpenStepInsert()) return;

        var model = new SequenceStepInsertPopupViewModel(editor, step, main.AddJudgmentBranchCommand,
            showTowerRedWithoutBranch: main.ShowTowerRedWithoutBranch);
        if (path != SequenceInsertBranchPath.None)
        {
            var branch = model.BranchOptions.FirstOrDefault(option => option.StepId == step.Id && option.Path == path);
            if (branch is null) return;
            model.SelectedBranchOption = branch;
        }
        _showInsert(sequenceEditing, model);
    }

    private void ShowWarnings(object? parameter)
    {
        if (parameter is not DockSequenceLaneViewModel { HasWarnings: true } lane) return;
        var message = string.Join(Environment.NewLine, lane.Warnings.Select(reason => "• " + reason)) + Environment.NewLine + Environment.NewLine
            + OpenVisionLanguageService.Tr("현재 목록은 작성 노드 전체이며 실행 순서를 뜻하지 않습니다. 전체 스텝 흐름도에서 연결을 수정하세요.");
        if (_showWarnings(message)) OpenFullFlow();
    }

    private void OpenFullFlow()
    {
        if (_main()?.Navigation.OpenProcessWorkspaceCommand is { } command && command.CanExecute(null)) command.Execute(null);
    }
}
