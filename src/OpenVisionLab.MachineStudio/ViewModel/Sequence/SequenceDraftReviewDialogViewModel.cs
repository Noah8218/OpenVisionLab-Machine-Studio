using System.Windows.Input;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.View.Dialogs;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class SequenceDraftReviewDialogViewModel : ViewModelBase
{
    private string _error = string.Empty;

    public SequenceDraftReviewDialogViewModel(SequenceDraftInsertion plan, string titleKey, IReadOnlyList<string> notes,
        Func<bool> apply, Func<string> rejection)
    {
        Title = OpenVisionLanguageService.T(titleKey);
        IsCycleReview = titleKey == "Seq.Draft.CycleReviewTitle";
        Steps = plan.Added.Select(step => CreateRow(plan, step)).ToArray();
        Notes = notes;
        ApplyCommand = new RelayCommand(_ =>
        {
            if (apply())
            {
                Applied?.Invoke();
                return;
            }
            string reason = rejection();
            Error = string.IsNullOrWhiteSpace(reason) ? OpenVisionLanguageService.T("Seq.Draft.Stale") : reason;
        });
    }

    internal event Action? Applied;
    public string Title { get; }
    public bool IsCycleReview { get; }
    public IReadOnlyList<SequenceDraftReviewRow> Steps { get; }
    public IReadOnlyList<string> Notes { get; }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public ICommand ApplyCommand { get; }

    private static SequenceDraftReviewRow CreateRow(SequenceDraftInsertion plan, SequenceStepDefinition step)
    {
        var target = string.IsNullOrWhiteSpace(step.TargetId) ? null
            : ScreenNames.TryTarget(plan.Project, step.TargetId) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice");
        var source = OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(plan.Project);
        var next = string.IsNullOrWhiteSpace(step.NextStepId) ? null : "→  " + ScreenNames.StepWithSource(plan.Definition, step.NextStepId, source);
        var detail = string.Join("  ", new[] { target, string.IsNullOrWhiteSpace(step.Parameter) ? null : step.Parameter, next }.Where(part => part is not null));
        var ids = string.Join(" · ", new[] { step.TargetId, step.NextStepId }.Where(id => !string.IsNullOrWhiteSpace(id)));
        return new(ScreenNames.StepLabel(step, plan.Definition.Id, source), detail, ScreenNames.IdTip(ids));
    }
}
