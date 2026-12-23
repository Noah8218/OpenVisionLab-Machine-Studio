using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record SequenceCycleDraftReview(SequenceDraftInsertion Plan, IReadOnlyList<string> Notes, Func<bool> Apply, Func<string> Rejection);

internal sealed class CycleDraftRole(string key, string title, IReadOnlyList<LayoutPropertyOption> choices, string selectedId) : ViewModelBase
{
    private string _selectedId = selectedId;
    public string Key { get; } = key;
    public string Title { get; } = title;
    public IReadOnlyList<LayoutPropertyOption> Choices { get; } = choices;
    public string SelectedId { get => _selectedId; set => SetProperty(ref _selectedId, value ?? string.Empty); }
}

internal sealed class SequenceCycleDraftDialogViewModel : ViewModelBase
{
    private readonly SequenceEditorViewModel _editor;
    private readonly MachineProjectDocument _project;
    private readonly string _unitId;
    private string _error = string.Empty;
    public IReadOnlyList<CycleDraftRole> Roles { get; }
    internal SequenceCycleDraftResult Result { get; private set; } = new([], null, string.Empty);
    public IReadOnlyList<SequenceStepDefinition> Steps => Result.Steps;
    public string Preview => Result.Metadata is null ? string.Join(Environment.NewLine,
        Roles.Where(role => role.Choices.Count > 2 && role.SelectedId.Length == 0 && role.Key is not ("axis" or "cylinder"))
            .Select(role => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Draft.AmbiguousRole"), role.Title, role.Choices.Count - 1))
            .Prepend(Result.Error)) :
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Draft.PreviewCount"), Result.Steps.Count);

    private SequenceCycleDraftDialogViewModel(SequenceEditorViewModel editor, string unitId)
    {
        _editor = editor;
        _project = editor.Project;
        ReviewCommand = new RelayCommand(_ => Review(), useCommandManagerRequery: false);
        _unitId = unitId;
        var candidates = SequenceDraftActions.Parts(editor.Project, unitId);
        var labels = ScreenNames.LayoutPartLabels(editor.Project);
        CycleDraftRole Role(string key, LayoutComponentKind kind, bool auto = true)
        {
            var parts = candidates.Where(part => part.Kind == kind).ToArray();
            var choices = new List<LayoutPropertyOption> { new(string.Empty, OpenVisionLanguageService.T("Seq.Draft.NoRole")) };
            choices.AddRange(parts.Select(part => new LayoutPropertyOption(part.Id, labels.GetValueOrDefault(part.Id, part.Name))));
            return new(key, OpenVisionLanguageService.T("Seq.Draft.Role." + key), choices,
                auto && parts.Length == 1 ? parts[0].Id : string.Empty);
        }
        var camera = Role("camera", LayoutComponentKind.Camera);
        var axis = Role("axis", LayoutComponentKind.LinearStage, auto: false);
        if (candidates.FirstOrDefault(part => part.Id == camera.SelectedId) is { } selectedCamera)
        {
            var axisId = SequenceDraftActions.Device(editor.Project, selectedCamera)?.Camera?.Geometry?.AxisId;
            axis.SelectedId = candidates.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage &&
                (part.Id == selectedCamera.MountedOnComponentId || axisId is not null && part.BehaviorBindingId == axisId))?.Id ?? string.Empty;
        }
        Roles = [Role("feeder", LayoutComponentKind.FeedPosition), Role("conveyor", LayoutComponentKind.Conveyor),
            Role("sensor", LayoutComponentKind.DigitalSensor), axis, camera, Role("cylinder", LayoutComponentKind.PneumaticCylinder),
            Role("exit", LayoutComponentKind.ExitPosition)];
        foreach (var role in Roles) role.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    internal event Action<SequenceCycleDraftReview>? ReviewRequested;

    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public ICommand ReviewCommand { get; }

    internal static SequenceCycleDraftDialogViewModel? Create(SequenceEditorViewModel editor)
    {
        if (!editor.CanOfferCycleDraft || !editor.CanOpenSequenceDraft() || editor.GetCycleDraftSequence()?.UnitId is not { } unitId) return null;
        return new SequenceCycleDraftDialogViewModel(editor, unitId);
    }

    private void Review()
    {
        var sequence = _editor.GetCycleDraftSequence();
        if (!ReferenceEquals(_project, _editor.Project) || sequence?.UnitId != _unitId || _editor.StepCount != 0)
        {
            Error = OpenVisionLanguageService.T("Seq.Draft.Stale");
            return;
        }

        Refresh();
        Error = Result.Error;
        if (Result.Metadata is not { } metadata) return;
        if (!SequenceDraftInsertion.TryCreate(_editor.Project, sequence, null, default,
                Result.Steps, out var plan, out var error, _editor.DraftRevision, allowNewSequence: true))
        {
            Error = error;
            return;
        }

        ReviewRequested?.Invoke(new SequenceCycleDraftReview(plan!, metadata.Notes,
            () => _editor.TryApplySequenceDraft(plan!, OpenVisionLanguageService.T("Seq.Draft.CycleEditName"),
                OpenVisionLanguageService.T("Seq.Draft.CycleApplied"), metadata),
            () => _editor.StructuralEditStatus));
    }

    private void Refresh()
    {
        Result = SequenceCycleDraftPlanner.Build(_editor.Project, _unitId, Roles.ToDictionary(role => role.Key, role => role.SelectedId));
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(Preview));
    }
}
