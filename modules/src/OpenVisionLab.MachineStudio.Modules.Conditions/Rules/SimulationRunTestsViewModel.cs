using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record TestStepChoice(string SequenceId, SequenceStepDefinition Step, string Name);
public sealed record TestHoldLocationChoice(string? Id, bool IsUnit, string Name);
public sealed record SavedExecutionTestChoice(SimulationExecutionTest Test, SimulationExecutionTestExpectation Expectation)
{
    public string Name => Expectation.Name;
}

public sealed class SimulationRunTestsViewModel : ViewModelBase, IRunTests
{
    private readonly Func<MachineProjectDocument> _project;
    private readonly Func<SimulationExecutionConditions?> _conditions;
    private readonly Func<bool> _canEdit;
    private readonly Func<bool> _canRun;
    private readonly Action _changed;
    private MachineProjectDocument? _loadedProject;
    private SavedExecutionTestChoice? _selectedTest;
    private ExecutionConditionOption<string>? _camera;
    private TestStepChoice? _step, _decisionStep;
    private TestHoldLocationChoice? _heldLocation;
    private string _heldCount = string.Empty, _heldProductNumber = string.Empty, _exitedCount = string.Empty;
    private string _name = string.Empty, _milliseconds = "5000", _productNumber = string.Empty, _visit = "1", _notice = string.Empty;
    private int _expected;
    private bool _replaceConditions;

    internal SimulationRunTestsViewModel(Func<MachineProjectDocument> project, Func<SimulationExecutionConditions?> conditions,
        Func<bool> canEdit, Func<bool> canRun, Action changed, Func<SimulationExecutionConditions, Task> run)
    {
        _project = project;
        _conditions = conditions;
        _canEdit = canEdit;
        _canRun = canRun;
        _changed = changed;
        NewTestCommand = new RelayCommand(_ => ClearDraft(), _ => _canEdit());
        ApplyTestCommand = new RelayCommand(_ => ApplyTest(), _ => _canEdit());
        RunTestCommand = new AsyncRelayCommand(_ => SelectedTest is { } selected ? run(selected.Test.Conditions) : Task.CompletedTask,
            _ => _canRun() && SelectedTest?.Expectation.HasTarget(_project()) == true);
        ApplyDeadlineCommand = new RelayCommand(_ => ApplyDeadline(), _ => _canEdit() && Camera is not null && DecisionStep is not null);
        RemoveDeadlineCommand = new RelayCommand(_ => RemoveDeadline(), _ => _canEdit() && Camera is { } choice
            && _project().SortDeadlines?.Any(rule => rule.CameraId == choice.Value) == true);
        Refresh();
    }

    public IReadOnlyList<SavedExecutionTestChoice> Tests { get; private set; } = [];
    public IReadOnlyList<TestStepChoice> Steps { get; private set; } = [];
    public IReadOnlyList<TestStepChoice> DecisionSteps { get; private set; } = [];
    public IReadOnlyList<TestHoldLocationChoice> HoldLocations { get; private set; } = [];
    public IReadOnlyList<ExecutionConditionOption<string>> Cameras { get; private set; } = [];
    public ICommand NewTestCommand { get; }
    public ICommand ApplyTestCommand { get; }
    public AsyncRelayCommand RunTestCommand { get; }
    public RelayCommand ApplyDeadlineCommand { get; }
    public RelayCommand RemoveDeadlineCommand { get; }

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Milliseconds { get => _milliseconds; set => SetProperty(ref _milliseconds, value); }
    public string ProductNumber { get => _productNumber; set => SetProperty(ref _productNumber, value); }
    public string Visit { get => _visit; set => SetProperty(ref _visit, value); }
    public string HeldCount { get => _heldCount; set => SetProperty(ref _heldCount, value); }
    public string HeldProductNumber { get => _heldProductNumber; set => SetProperty(ref _heldProductNumber, value); }
    public string ExitedCount { get => _exitedCount; set => SetProperty(ref _exitedCount, value); }
    public TestHoldLocationChoice? HeldLocation { get => _heldLocation; set => SetProperty(ref _heldLocation, value); }
    public int Expected { get => _expected; set => SetProperty(ref _expected, value); }
    public bool ReplaceConditions { get => _replaceConditions; set => SetProperty(ref _replaceConditions, value); }
    public TestStepChoice? Step { get => _step; set => SetProperty(ref _step, value); }
    public TestStepChoice? DecisionStep
    {
        get => _decisionStep;
        set { if (SetProperty(ref _decisionStep, value)) ApplyDeadlineCommand.RaiseCanExecuteChanged(); }
    }
    public string Notice { get => _notice; private set => SetProperty(ref _notice, value); }
    public string TargetNotice => SelectedTest is { } saved && !saved.Expectation.HasTarget(_project())
        || Camera is { } camera && _project().SortDeadlines?.Any(rule => rule.CameraId == camera.Value && !rule.HasTarget(_project())) == true
        ? T("TargetMissing") : string.Empty;
    public string TestSettings => SelectedTest is not { Test.Conditions: var conditions } ? string.Empty
        : $"{OpenVisionLanguageService.T("Sim.Conditions.Seed")} {conditions.Seed.ToString(CultureInfo.CurrentCulture)}\n" +
            string.Join("\n", conditions.Conditions.Select(item =>
                $"{ExecutionConditionsEditorViewModel.EffectName(item.Kind)} · " +
                $"{ScreenNames.ConditionTarget(_project(), item.TargetId) ?? OpenVisionLanguageService.T("Inspector.RuntimeTarget")}"));

    public SavedExecutionTestChoice? SelectedTest
    {
        get => _selectedTest;
        set
        {
            if (!SetProperty(ref _selectedTest, value)) return;
            OnPropertyChanged(nameof(TargetNotice));
            OnPropertyChanged(nameof(TestSettings));
            RunTestCommand.RaiseCanExecuteChanged();
            if (value is not { Expectation: var expected }) return;
            Name = expected.Name;
            ProductNumber = expected.ProductNumber?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            Visit = expected.Visit.ToString(CultureInfo.CurrentCulture);
            Milliseconds = expected.WaitMilliseconds.ToString(CultureInfo.CurrentCulture);
            Expected = (int)expected.End;
            Step = Find(Steps, expected.SequenceId, expected.StepId);
            HeldLocation = expected.Material is { HeldLocationId: { } id } material
                ? HoldLocations.FirstOrDefault(location => location.Id == id && location.IsUnit == material.IsUnitLocation)
                : HoldLocations.FirstOrDefault();
            HeldCount = NumberText(expected.Material?.HeldCount);
            HeldProductNumber = NumberText(expected.Material?.HeldProductNumber);
            ExitedCount = NumberText(expected.Material?.ExitedCount);
            ReplaceConditions = false;
        }
    }

    public ExecutionConditionOption<string>? Camera
    {
        get => _camera;
        set
        {
            if (!SetProperty(ref _camera, value)) return;
            var rule = _project().SortDeadlines?.FirstOrDefault(item => item.CameraId == value?.Value);
            DecisionStep = rule?.HasTarget(_project()) == true ? Find(DecisionSteps, rule.SequenceId, rule.StepId) : null;
            OnPropertyChanged(nameof(TargetNotice));
            ApplyDeadlineCommand.RaiseCanExecuteChanged();
            RemoveDeadlineCommand.RaiseCanExecuteChanged();
        }
    }

    public void Refresh()
    {
        var project = _project();
        bool sameProject = ReferenceEquals(project, _loadedProject);
        string? selectedId = sameProject ? SelectedTest?.Test.Id : null;
        var priorStep = sameProject ? Step : null;
        var priorDecision = sameProject ? DecisionStep : null;
        var priorLocation = sameProject && selectedId is null ? HeldLocation : null;
        string? camera = sameProject ? Camera?.Value : null;
        _loadedProject = project;
        if (!sameProject) ClearDraft();
        Steps = project.Sequences.SelectMany(sequence => sequence.Steps.Select(step =>
            new TestStepChoice(sequence.Id, step, $"{ScreenNames.UnitOrSequence(project, sequence.UnitId, sequence.Id)} · {ScreenNames.Step(project, sequence.Id, step.Id)}"))).ToArray();
        DecisionSteps = Steps.Where(choice => SortDeadlineDefinition.Supports(choice.Step)).ToArray();
        HoldLocations = [
            new(null, false, T("HoldUnspecified")),
            .. project.Stations.SelectMany(station => station.Units)
                .Select(unit => new TestHoldLocationChoice(unit.Id, true, string.Format(CultureInfo.CurrentCulture,
                    T("UnitHoldLocation"), ScreenNames.UnitOrSequence(project, unit.Id, null)))),
            .. project.Layouts.SelectMany(layout => layout.Components)
                .Where(part => part.Kind == LayoutComponentKind.FeedPosition && part.MaterialSlots is not null)
                .Select(part => new TestHoldLocationChoice(part.Id, false, ScreenNames.TryTarget(project, part.Id) ?? T("HoldUnknownLocation")))
        ];
        Cameras = project.Devices.Where(device => device.Camera is not null).Select(device =>
            new ExecutionConditionOption<string>(device.Id, RunResultSummaryViewModel.CameraName(project, device.Id))).ToArray();
        Tests = (project.GetExecutionTests() ?? []).Where(test => test.Conditions?.TestExpectation is not null)
            .Select(test => new SavedExecutionTestChoice(test, test.Conditions.TestExpectation!)).ToArray();
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(DecisionSteps));
        OnPropertyChanged(nameof(HoldLocations));
        OnPropertyChanged(nameof(Cameras));
        OnPropertyChanged(nameof(Tests));
        // Restore the selected rows after ItemsSource replaces the old choice instances.
        SelectedTest = Tests.FirstOrDefault(test => test.Test.Id == selectedId);
        if (SelectedTest is null)
            HeldLocation = HoldLocations.FirstOrDefault(location => location.Id == priorLocation?.Id && location.IsUnit == (priorLocation?.IsUnit ?? false));
        if (priorStep is not null) Step = Find(Steps, priorStep.SequenceId, priorStep.Step.Id);
        Camera = Cameras.FirstOrDefault(item => item.Value == camera);
        if (priorDecision is not null) DecisionStep = Find(DecisionSteps, priorDecision.SequenceId, priorDecision.Step.Id);
        OnPropertyChanged(nameof(TargetNotice));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ClearDraft()
    {
        SelectedTest = null;
        Name = Notice = string.Empty;
        Milliseconds = "5000";
        ProductNumber = string.Empty;
        HeldLocation = HoldLocations.FirstOrDefault();
        HeldCount = HeldProductNumber = ExitedCount = string.Empty;
        Visit = "1";
        Expected = 0;
        Step = null;
        ReplaceConditions = false;
    }

    private void ApplyTest()
    {
        var project = _project();
        var old = SelectedTest?.Test;
        var conditions = old is not null && !ReplaceConditions ? old.Conditions : _conditions();
        bool hasProduct = !string.IsNullOrWhiteSpace(ProductNumber);
        int product = 0;
        if (Step is not { } selected || conditions is null || string.IsNullOrWhiteSpace(Name)
            || hasProduct && !ReadNumber(ProductNumber, 1, out product) || !ReadNumber(Visit, 1, out int visit)
            || !ReadNumber(Milliseconds, 0, out int duration) || Expected is not (0 or 1))
        {
            Notice = T("TestIncomplete");
            return;
        }
        var expected = new SimulationExecutionTestExpectation(Name.Trim(), selected.SequenceId, selected.Step.Id,
            hasProduct ? product : null, visit, (ExecutionTestExpectedEnd)Expected, duration);
        if (!ReadOptionalNumber(HeldCount, 0, out int? heldCount)
            || !ReadOptionalNumber(HeldProductNumber, 1, out int? heldProduct)
            || !ReadOptionalNumber(ExitedCount, 0, out int? exited)
            || (HeldLocation?.Id is not null) != (heldCount is not null || heldProduct is not null)
            || heldCount == 0 && heldProduct is not null)
        {
            Notice = T("MaterialExpectationIncomplete");
            return;
        }
        if (heldCount is not null || heldProduct is not null || exited is not null)
            expected = expected with { Material = new(HeldLocation?.Id, HeldLocation?.IsUnit == true, heldCount, heldProduct, exited) };
        if (!expected.HasTarget(project))
        {
            Notice = T("TargetMissing");
            return;
        }
        var tests = project.GetExecutionTests() ?? [];
        if (tests.Any(test => test.Id != old?.Id
            && string.Equals(test.Conditions?.TestExpectation?.Name, expected.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            Notice = T("Duplicate");
            return;
        }
        var updated = new SimulationExecutionTest(old?.Id ?? Guid.NewGuid().ToString("N"), new(conditions.Seed, conditions.Conditions)
        {
            TestExpectation = expected,
            UseLocalExternalResponder = conditions.UseLocalExternalResponder
        });
        project.SetExecutionTests([.. tests.Where(test => test.Id != updated.Id), updated]);
        _changed();
        Refresh();
        SelectedTest = Tests.First(test => test.Test.Id == updated.Id);
        Notice = T("Applied");
    }

    private void ApplyDeadline()
    {
        if (Camera is not { } camera || DecisionStep is not { } step) return;
        var project = _project();
        var rule = new SortDeadlineDefinition(camera.Value, step.SequenceId, step.Step.Id, SortDeadlineDefinition.Signal(step.Step));
        if (!rule.HasTarget(project))
        {
            Notice = T("TargetMissing");
            return;
        }
        project.SortDeadlines = [.. (project.SortDeadlines ?? []).Where(item => item.CameraId != rule.CameraId), rule];
        _changed();
        Refresh();
        Notice = T("Applied");
    }

    private void RemoveDeadline()
    {
        var project = _project();
        var remaining = project.SortDeadlines?.Where(rule => rule.CameraId != Camera?.Value).ToList();
        project.SortDeadlines = remaining is { Count: > 0 } ? remaining : null;
        DecisionStep = null;
        _changed();
        Refresh();
        Notice = T("Applied");
    }

    private static TestStepChoice? Find(IReadOnlyList<TestStepChoice> choices, string sequence, string step) =>
        choices.FirstOrDefault(item => item.SequenceId == sequence && item.Step.Id == step);

    private static bool ReadNumber(string text, int minimum, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value) && value >= minimum;

    private static bool ReadOptionalNumber(string text, int minimum, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!ReadNumber(text, minimum, out int number)) return false;
        value = number;
        return true;
    }

    private static string NumberText(int? number) => number?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    private static string T(string suffix) => OpenVisionLanguageService.T($"Sim.RunEvidence.{suffix}");
}
