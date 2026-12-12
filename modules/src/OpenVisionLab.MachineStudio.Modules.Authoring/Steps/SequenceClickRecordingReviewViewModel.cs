using System.Collections.ObjectModel;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record SequenceRecordingPosition(string? StepId, SequenceInsertBranchPath Path, string Caption);

internal sealed class SequenceClickRecordingReviewViewModel : ViewModelBase
{
    private readonly SequenceClickRecorderViewModel _recorder;
    private readonly Func<SequenceDraftInsertion, Func<bool>, bool> _confirm;
    private string _error = string.Empty;

    internal SequenceClickRecordingReviewViewModel(
        SequenceClickRecorderViewModel recorder,
        Func<SequenceDraftInsertion, Func<bool>, bool> confirm)
    {
        _recorder = recorder;
        _confirm = confirm;

        var positions = new List<SequenceRecordingPosition>();
        foreach (var step in recorder.Editor.Steps)
        {
            switch (step.Action)
            {
                case SequenceStepAction.Complete:
                case SequenceStepAction.None:
                    break;
                case SequenceStepAction.BranchInspection:
                case SequenceStepAction.IfSignal:
                case SequenceStepAction.BranchAnalogRange:
                    positions.Add(new(step.Id, SequenceInsertBranchPath.Ok, $"{step.DisplayName} · OK"));
                    positions.Add(new(step.Id, SequenceInsertBranchPath.Ng, $"{step.DisplayName} · NG"));
                    break;
                default:
                    positions.Add(new(step.Id, SequenceInsertBranchPath.None, step.DisplayName));
                    break;
            }
        }
        if (positions.Count == 0) positions.Add(new(null, SequenceInsertBranchPath.None, OpenVisionLanguageService.T("Seq.Record.First")));
        Positions = positions;
        SelectedPosition = positions.FirstOrDefault(position => position.StepId == recorder.Editor.SelectedStep?.Id
            && position.Path == SequenceInsertBranchPath.None);

        ReviewCommand = new RelayCommand(_ => Review());
        DiscardCommand = new RelayCommand(_ =>
        {
            _recorder.Cancel();
            CloseRequested?.Invoke();
        });
    }

    public ObservableCollection<SequenceRecordedDraftEntry> Entries => _recorder.Entries;
    public IReadOnlyList<SequenceRecordingPosition> Positions { get; }
    public SequenceRecordingPosition? SelectedPosition { get; set; }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public ICommand RemoveCommand => _recorder.RemoveCommand;
    public ICommand ReviewCommand { get; }
    public ICommand DiscardCommand { get; }

    internal event Action? CloseRequested;

    private void Review()
    {
        if (!_recorder.TryReview(SelectedPosition?.StepId, SelectedPosition?.Path ?? SequenceInsertBranchPath.None, out var plan, out var error))
        {
            Error = error;
            return;
        }
        if (_confirm(plan!, () => _recorder.Apply(plan!))) CloseRequested?.Invoke();
    }
}
