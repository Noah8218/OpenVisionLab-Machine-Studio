using System.Globalization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class SequenceValueReview
{
    private readonly string _unitId;
    private readonly string _sequenceId;
    private readonly string _inputFingerprint;

    private SequenceValueReview(string unitId, string sequenceId, string inputFingerprint, SequenceValueRow[] rows)
    {
        _unitId = unitId;
        _sequenceId = sequenceId;
        _inputFingerprint = inputFingerprint;
        Rows = Array.AsReadOnly(rows);
        ConfirmCommand = new RelayCommand(_ => CloseRequested?.Invoke());
    }

    internal event Action? CloseRequested;

    public string ConfirmationText { get; internal set; } = string.Empty;
    public IReadOnlyList<SequenceValueRow> Rows { get; }
    public bool HasSelection => Rows.Any(row => row.UseGenerated);
    public RelayCommand ConfirmCommand { get; }

    internal static SequenceValueReview? Create(MachineProjectDocument project, MachineProjectDocument trial, string unitId)
    {
        var before = FindSequence(project, unitId);
        var after = FindSequence(trial, unitId);
        if (before is null || after is null || before.Id != after.Id
            || FindBaseline(project, unitId) is not { Count: > 0 } previous
            || FindBaseline(trial, unitId) is not { Count: > 0 } generated) return null;

        var rows = UnitSequenceGenerator.ReviewManualValues(previous, before.Steps, generated)
            .Where(choice => PrepareReplacement(after, generated, choice) is not null)
            .Select(choice => new SequenceValueRow(ScreenNames.Step(before, choice.StepId), choice,
                project.Axes.FirstOrDefault(axis => axis.Id == choice.TargetId)?.ResolveUnit()))
            .ToArray();
        return rows.Length == 0 ? null : new SequenceValueReview(unitId, before.Id, Fingerprint(project), rows);
    }

    public bool IsCurrent(MachineProjectDocument project) => _inputFingerprint == Fingerprint(project);

    public bool TryApply(MachineProjectDocument project)
    {
        var selected = Rows.Where(row => row.UseGenerated).ToArray();
        if (selected.Length == 0) return true;

        if (FindSequence(project, _unitId) is not { } sequence || sequence.Id != _sequenceId
            || FindBaseline(project, _unitId) is not { Count: > 0 } baseline) return false;

        var replacements = new List<(SequenceStepDefinition Retained, SequenceStepDefinition Replacement)>(selected.Length);
        foreach (var row in selected)
        {
            if (PrepareReplacement(sequence, baseline, row.Choice) is not { } replacement) return false;
            replacements.Add(replacement);
        }

        foreach (var (retained, replacement) in replacements)
        {
            if (retained.Action == SequenceStepAction.MoveAxis)
                (retained.Parameter, retained.TeachingPositionName) = (replacement.Parameter, replacement.TeachingPositionName);
            else
                retained.TimeoutMs = replacement.TimeoutMs;
        }
        return true;
    }

    private static (SequenceStepDefinition Retained, SequenceStepDefinition Replacement)? PrepareReplacement(
        SequenceDefinition sequence, IReadOnlyList<SequenceStepDefinition> baseline, UnitSequenceValueChoice choice)
    {
        var generated = Unique(baseline.Where(step => step.Id == choice.GeneratedStepId));
        var retained = Unique(sequence.Steps.Where(step => step.Id == choice.GeneratedStepId));
        if (generated is null || retained is null || generated.Action != choice.Action || generated.TargetId != choice.TargetId)
            return null;
        bool matchesGenerated = choice.Action == SequenceStepAction.MoveAxis
            ? generated.Parameter == choice.Generated && generated.TeachingPositionName == choice.GeneratedTeachingName
            : generated.TimeoutMs.ToString(CultureInfo.InvariantCulture) == choice.Generated;
        if (!matchesGenerated) return null;

        var replacement = new SequenceStepDefinition
        {
            Id = retained.Id,
            Action = retained.Action,
            TargetId = retained.TargetId,
            Parameter = retained.Parameter,
            TeachingPositionName = retained.TeachingPositionName,
            TimeoutMs = retained.TimeoutMs
        };
        return UnitSequenceGenerator.TryUseGeneratedValue(replacement, choice) ? (retained, replacement) : null;
    }

    private static SequenceDefinition? FindSequence(MachineProjectDocument project, string unitId) =>
        Unique(project.Sequences.Where(sequence => sequence.UnitId == unitId));

    private static IReadOnlyList<SequenceStepDefinition>? FindBaseline(MachineProjectDocument project, string unitId) =>
        Unique(project.Stations.SelectMany(station => station.Units).Where(unit => unit.Id == unitId))?.SequenceGeneration?.Baseline;

    private static T? Unique<T>(IEnumerable<T> matches) where T : class
    {
        using var iterator = matches.GetEnumerator();
        if (!iterator.MoveNext()) return null;
        var first = iterator.Current;
        return iterator.MoveNext() ? null : first;
    }

    private static string Fingerprint(MachineProjectDocument project) => ProjectRunInput.Compute(nameof(SequenceValueReview), project);
}

public sealed class SequenceValueRow : ViewModelBase
{
    private bool _useGenerated;

    internal SequenceValueRow(string step, UnitSequenceValueChoice choice, string? unit)
    {
        Step = step;
        Choice = choice;
        Field = OpenVisionLanguageService.T(choice.Action == SequenceStepAction.MoveAxis ? "Revision.MoveTarget" : "Revision.WaitLimit");
        Previous = FormatValue(choice.Previous, choice.PreviousTeachingName);
        Current = FormatValue(choice.Current, choice.CurrentTeachingName);
        Generated = FormatValue(choice.Generated, choice.GeneratedTeachingName);

        string FormatValue(string value, string? teachingName)
        {
            if (choice.Action != SequenceStepAction.MoveAxis)
            {
                int milliseconds = int.Parse(value, CultureInfo.InvariantCulture);
                return milliseconds <= 0 ? OpenVisionLanguageService.T("SimObservation.NoLimit") : $"{milliseconds / 1000m:0.###} s";
            }

            double position = double.Parse(value, CultureInfo.InvariantCulture);
            string formatted = $"{position} {unit}".TrimEnd();
            return string.IsNullOrWhiteSpace(teachingName) ? formatted : $"{formatted} · {teachingName}";
        }
    }

    internal UnitSequenceValueChoice Choice { get; }
    public string Step { get; }
    public string Field { get; }
    public string Previous { get; }
    public string Current { get; }
    public string Generated { get; }
    public string Result => UseGenerated ? Generated : Current;

    public bool UseGenerated
    {
        get => _useGenerated;
        set
        {
            if (SetProperty(ref _useGenerated, value)) OnPropertyChanged(nameof(Result));
        }
    }
}
