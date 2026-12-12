using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SequenceFlowActions
{
    private SequenceEditorViewModel? _editor;
    private readonly RelayCommand _testCardCommand;
    private readonly RelayCommand _deleteCardCommand;

    internal SequenceFlowActions(Action<SequenceEditorViewModel> showCycleDraft, Action<SequenceStepDetailViewModel> showDetails)
    {
        _testCardCommand = new RelayCommand(parameter => RunOnCardStep(parameter, _editor?.TestSelectedStepCommand),
            _ => _editor?.TestSelectedStepCommand.CanExecute(null) == true, useCommandManagerRequery: false);
        _deleteCardCommand = new RelayCommand(parameter => RunOnCardStep(parameter, _editor?.DeleteStepCommand),
            _ => _editor?.DeleteStepCommand.CanExecute(null) == true, useCommandManagerRequery: false);
        ToggleGroupCommand = new RelayCommand(parameter =>
        {
            if (parameter is SequenceTaskGroupViewModel { IsGroup: true } group) group.IsExpanded = !group.IsExpanded;
        });
        OpenCycleDraftCommand = new RelayCommand(_ =>
        {
            if (_editor is { } editor) showCycleDraft(editor);
        });
        ShowStepDetailsCommand = new RelayCommand(parameter =>
        {
            if (parameter is SequenceTaskGroupViewModel { IsGroup: false } group && _editor is { } editor)
                showDetails(new SequenceStepDetailViewModel(editor, group.FirstStep));
        });
        ShowGroupDetailsCommand = new RelayCommand(parameter =>
        {
            if (parameter is SequenceTaskGroupViewModel { IsGroup: true } group && _editor is { } editor)
                showDetails(new SequenceStepDetailViewModel(editor, group.FirstStep));
        });
    }

    public static ICommand ShowSelectedDeviceCommand { get; } = new RelayCommand(parameter =>
    {
        if (parameter is not MainViewModel main || main.Layout.SelectedItem?.Component is not { } selected
            || !main.Navigation.OpenEquipmentWorkspaceCommand.CanExecute(null)) return;

        main.Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
        if (!main.Navigation.IsEquipmentWorkspace) return;
        if (main.Layout.SelectedItem?.Component?.Id != selected.Id) main.Layout.Select(selected.Id);
        if (main.OpenEquipmentPropertiesCommand.CanExecute(null)) main.OpenEquipmentPropertiesCommand.Execute(null);
    });

    public ICommand TestCardCommand => _testCardCommand;
    public ICommand DeleteCardCommand => _deleteCardCommand;
    public ICommand ToggleGroupCommand { get; }
    public ICommand OpenCycleDraftCommand { get; }
    public ICommand ShowStepDetailsCommand { get; }
    public ICommand ShowGroupDetailsCommand { get; }

    internal void AttachEditor(SequenceEditorViewModel? editor)
    {
        if (_editor is not null)
        {
            _editor.TestSelectedStepCommand.CanExecuteChanged -= OnTestCanExecuteChanged;
            _editor.DeleteStepCommand.CanExecuteChanged -= OnDeleteCanExecuteChanged;
        }
        _editor = editor;
        if (editor is not null)
        {
            editor.TestSelectedStepCommand.CanExecuteChanged += OnTestCanExecuteChanged;
            editor.DeleteStepCommand.CanExecuteChanged += OnDeleteCanExecuteChanged;
        }
        _testCardCommand.RaiseCanExecuteChanged();
        _deleteCardCommand.RaiseCanExecuteChanged();
    }

    private void OnTestCanExecuteChanged(object? sender, EventArgs e) => _testCardCommand.RaiseCanExecuteChanged();
    private void OnDeleteCanExecuteChanged(object? sender, EventArgs e) => _deleteCardCommand.RaiseCanExecuteChanged();

    private void RunOnCardStep(object? parameter, ICommand? command)
    {
        if (parameter is not SequenceTaskGroupViewModel { IsGroup: false } group || _editor is not { } editor || command is null) return;

        var previous = editor.SelectedStep;
        bool same = ReferenceEquals(previous, group.FirstStep);
        if (!same)
        {
            if (!editor.SelectOverviewStepCommand.CanExecute(group.FirstStep)) return;
            editor.SelectOverviewStepCommand.Execute(group.FirstStep);
        }
        if (command.CanExecute(null)) command.Execute(null);
        else if (!same && previous is not null && editor.SelectOverviewStepCommand.CanExecute(previous))
            editor.SelectOverviewStepCommand.Execute(previous);
    }

    internal static SequenceTaskRoute[] TableRoutes(SequenceEditorViewModel editor, SequenceStepEditorItem step) =>
        !editor.IsEditable ? [] : editor.ProcessLanes.SelectMany(lane => lane.Routes).Where(route => ReferenceEquals(route.Source, step)
            && !route.IsTerminal && (route.PropertyName == nameof(SequenceStepEditorItem.NextStepId)
                || route.PropertyName == nameof(SequenceStepEditorItem.FailureStepId) && !step.HasLoopRoute)).ToArray();

    internal bool ClearSelection() => _editor?.ClearMultiSelection() == true;
    internal bool SelectAll() => _editor?.SelectAllSteps() == true;

    internal bool SelectWithModifiers(SequenceTaskGroupViewModel? group, bool toggle, bool range) =>
        group is { IsGroup: false } && _editor?.SelectStepWithModifiers(group.FirstStep, toggle, range) == true;

    internal string? ResolveEditorStep(SequenceTaskGroupViewModel group) => _editor is { } editor
        ? group.Steps.FirstOrDefault(step => step.Id == editor.SelectedStep?.Id)?.Id ?? group.FirstStep.Id
        : null;

    internal static string? ShowInsert(SequenceEditorViewModel editor, SequenceStepEditorItem? anchor, MainViewModel? main,
        Func<bool> activateExisting, Action<SequenceStepInsertPopupViewModel> show)
    {
        if (!editor.ClaimStepInsertRequest() || activateExisting()) return null;
        var model = new SequenceStepInsertPopupViewModel(editor, anchor,
            main?.AddJudgmentBranchCommand, editor.TakePendingInsertTargetId(), main is null ? null : main.ShowTowerRedWithoutBranch);
        show(model);
        return model.InsertedValueStepId;
    }

    internal bool CanDragStep(SequenceTaskGroupViewModel group, SequenceTaskLaneViewModel? lane)
    {
        if (group.IsGroup || _editor is not { } editor || lane is null || !ReferenceEquals(lane.Definition, editor.SelectedSequence)) return false;
        int from = editor.Steps.ToList().FindIndex(step => step.Id == group.FirstStep.Id);
        return editor.CanMoveStepTo(group.FirstStep.Id, from == 0 ? 1 : 0);
    }

    internal (string StepId, int TargetIndex)? FindDrop(SequenceTaskGroupViewModel? dragged, SequenceTaskGroupViewModel? target,
        SequenceTaskLaneViewModel? lane, bool after)
    {
        if (dragged is not { IsGroup: false } || target is null || ReferenceEquals(dragged, target) || _editor is not { } editor
            || lane is null || !ReferenceEquals(lane.Definition, editor.SelectedSequence) || !lane.Groups.Contains(dragged)) return null;

        var steps = editor.Steps.ToList();
        int from = steps.FindIndex(step => step.Id == dragged.FirstStep.Id);
        var anchorId = after ? target.Steps[^1].Id : target.FirstStep.Id;
        int anchor = steps.FindIndex(step => step.Id == anchorId);
        if (from < 0 || anchor < 0) return null;

        int to = anchor + (after ? 1 : 0);
        if (from < to) to--;
        return editor.CanMoveStepTo(dragged.FirstStep.Id, to) ? (dragged.FirstStep.Id, to) : null;
    }

    internal void MoveStep(string stepId, int index) => _editor?.MoveStepTo(stepId, index);
}
