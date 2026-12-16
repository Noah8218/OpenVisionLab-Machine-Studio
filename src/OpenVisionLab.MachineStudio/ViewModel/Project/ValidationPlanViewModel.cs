using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Core.Verification;
using OpenVisionLab.Machine.Persistence.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Compares immutable run records. Retests use the edited recipe and the existing verification session.</summary>
internal sealed class ValidationPlanViewModel : ViewModelBase, IDisposable
{
    public sealed record Check(string Label, string Before, string After, bool Failed);
    public sealed class Recommendation(RetestCase target) : ViewModelBase
    {
        private bool _chosen;
        public RetestCase Target { get; } = target;
        public bool Chosen
        {
            get => _chosen;
            set { if (SetProperty(ref _chosen, value)) CommandManager.InvalidateRequerySuggested(); }
        }
    }

    private readonly MainViewModel _main;
    private readonly StudioUiPreferenceStore _preferences = StudioUiPreferenceStore.CreateDefault();
    private readonly string _key;
    private readonly long _revision;
    private readonly RunLimits _defaults;
    private string _seconds = "", _quantity = "", _percent = "";
    private RunHistoryEntry? _before, _after;
    private Check? _selected;
    private string _status = "";
    private bool _disposed;
    private CancellationTokenSource? _operation;

    public ValidationPlanViewModel(MainViewModel main)
    {
        _main = main;
        _revision = main.RecipeRevisionNumber;
        _key = "validation." + main.CurrentProject.Id;
        Runs = main.RunHistory.Runs.Where(run => run.Record.RecipeId == main.CurrentProject.Id)
            .OrderByDescending(run => run.Record.StartedAtUtc).ToArray();
        _after = Runs.FirstOrDefault();
        _before = Runs.Skip(1).FirstOrDefault();
        _defaults = new(6, 1, 0);
        SaveCommand = new RelayCommand(_ => Save(), _ => IsIdle);
        ResetCommand = new RelayCommand(_ => Restore(), _ => IsIdle);
        FirstFailureCommand = new RelayCommand(_ => Selected = Checks.FirstOrDefault(row => row.Failed), _ => Checks.Any(row => row.Failed));
        RerunCommand = new AsyncRelayCommand(_ => RerunAsync(), _ => IsIdle && Recommendations.Any(row => row.Chosen), _ => Status = T("Stale"));
        CancelCommand = new RelayCommand(_ => _operation?.Cancel(), _ => !IsIdle);
        ExportCommand = new AsyncRelayCommand(_ => ExportAsync(), _ => IsIdle && After is not null, _ => Status = T("ExportError"));
        Restore();
        LoadCoverage();
        LoadImpact();
    }

    internal Func<string?>? SelectReportPath { get; set; }
    public IReadOnlyList<RunHistoryEntry> Runs { get; }
    public RunHistoryEntry? Before
    {
        get => _before;
        set { if (value is not null && IsIdle && SetProperty(ref _before, value)) { Evaluate(); LoadImpact(); } }
    }
    public RunHistoryEntry? After
    {
        get => _after;
        set { if (value is not null && IsIdle && SetProperty(ref _after, value)) { Evaluate(); LoadCoverage(); } }
    }
    public string Seconds { get => _seconds; set { if (SetProperty(ref _seconds, value)) Evaluate(); } }
    public string Quantity { get => _quantity; set { if (SetProperty(ref _quantity, value)) Evaluate(); } }
    public string Percent { get => _percent; set { if (SetProperty(ref _percent, value)) Evaluate(); } }
    public IReadOnlyList<Check> Checks { get; private set; } = [];
    public Check? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public string[] Gaps { get; private set; } = [];
    public string[] Changes { get; private set; } = [];
    public string Impact { get; private set; } = "";
    public IReadOnlyList<Recommendation> Recommendations { get; private set; } = [];
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsIdle => _operation is null && !_disposed;
    public ICommand SaveCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand FirstFailureCommand { get; }
    public ICommand RerunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ExportCommand { get; }

    private RunLimits? Input()
    {
        if (!double.TryParse(Seconds, NumberStyles.Float, CultureInfo.CurrentCulture, out var time)
            || !int.TryParse(Quantity, out var count)
            || !double.TryParse(Percent, NumberStyles.Float, CultureInfo.CurrentCulture, out var rate)) return null;
        var limits = new RunLimits(time, count, rate);
        return limits.IsValid() ? limits : null;
    }

    private RunLimits? Saved()
    {
        try
        {
            return _preferences.Read().ExtensionData?.GetValueOrDefault(_key) is { ValueKind: JsonValueKind.Object } item
                && item.Deserialize<RunLimits>() is { } limits && limits.IsValid() ? limits : null;
        }
        catch (JsonException) { return null; }
    }

    private void Restore()
    {
        var limits = Saved() ?? _defaults;
        _seconds = N(limits.Seconds);
        _quantity = N(limits.Exits);
        _percent = N(limits.NgPercent);
        Evaluate();
        OnPropertyChanged(nameof(Seconds));
        OnPropertyChanged(nameof(Quantity));
        OnPropertyChanged(nameof(Percent));
    }

    private void Save()
    {
        if (!IsIdle) return;
        if (Input() is not { } limits) { Status = T("Invalid"); return; }
        _preferences.Update(current =>
        {
            var values = current.ExtensionData is null ? new Dictionary<string, JsonElement>() : new Dictionary<string, JsonElement>(current.ExtensionData);
            values[_key] = JsonSerializer.SerializeToElement(limits);
            return current with { ExtensionData = values };
        });
        Status = T(Saved() == limits ? "Saved" : "SaveError");
    }

    private void Evaluate()
    {
        Checks = [];
        var limits = Input();
        if (limits is null) Status = T("Invalid");
        else if (After is null) Status = T("None");
        else if (After == Before) Status = T("Same");
        else
        {
            var before = Before is null ? null : RunAcceptance.Evaluate(Before.Record, Before.AppliedRecipe, limits);
            var after = RunAcceptance.Evaluate(After.Record, After.AppliedRecipe, limits);
            string State(bool? pass) => T(pass switch { true => "Passed", false => "Failed", null => "Unknown" });
            string Cell(RunAcceptance? value, Func<RunAcceptance, bool?> judge, Func<RunAcceptance, string> measure) =>
                value is null ? "—" : $"{measure(value)} · {State(judge(value))}";
            Check Metric(string label, Func<RunAcceptance, bool?> judge, Func<RunAcceptance, string> measure) =>
                new(T(label), Cell(before, judge, measure), Cell(after, judge, measure), judge(after) == false);
            Checks =
            [
                new(T("Outcome"), Before?.Outcome ?? "—", After.Outcome, !after.Completed),
                Metric("Time", run => run.WithinTime, run => N(run.Seconds)),
                Metric("Exits", run => run.CorrectQuantity, run => N(run.Exits)),
                Metric("Rate", run => run.WithinNgLimit, run => N(run.NgPercent)),
                new(T("Result"), before is null ? "—" : State(before.Passed), State(after.Passed), after.Passed == false)
            ];
            Status = after.NgPercent is null ? T("MissingVerdict") : limits == Saved() ? "" : T("Unsaved");
        }
        OnPropertyChanged(nameof(Checks));
        Selected = Checks.FirstOrDefault(row => row.Failed) ?? Checks.LastOrDefault();
        CommandManager.InvalidateRequerySuggested();
    }

    private void LoadCoverage()
    {
        if (After is not { AppliedRecipe: { } recipe } run || run.Record.RecipeId != recipe.Id || run.Record.Steps is not { Count: > 0 })
            Gaps = [T("NoSteps")];
        else
        {
            Gaps = RunAcceptance.Gaps(run.Record, recipe).Select(gap =>
            {
                var step = ScreenNames.Sequence(recipe, gap.SequenceId) + " · " + ScreenNames.Step(recipe, gap.SequenceId, gap.StepId);
                if (gap.Destination is null) return F("Unseen", step);
                var action = recipe.Sequences.First(item => item.Id == gap.SequenceId).Steps.First(item => item.Id == gap.StepId).Action;
                var path = gap.Alarm ? OpenVisionLanguageService.T("R24.Bottom.Alarms")
                    : action is SequenceStepAction.WaitVisionResult or SequenceStepAction.BranchInspection
                        ? gap.Failure ? "NG" : "OK" : T(gap.Failure ? "Alternate" : "Normal");
                return F("Branch", step, path, ScreenNames.Step(recipe, gap.SequenceId, gap.Destination));
            }).ToArray();
            if (Gaps.Length == 0) Gaps = [T("PathClear")];
        }
        OnPropertyChanged(nameof(Gaps));
    }

    private static string[] Settings(MachineProjectDocument? before, MachineProjectDocument? after) =>
        before is null || after is null || before.Id != after.Id ? []
            : RevisionChange.Compare(before, after, forRunStart: true).Select(row => $"{row.Item} · {row.Before} → {row.Current}").ToArray();

    private void LoadImpact(IReadOnlySet<string>? chosen = null)
    {
        var previous = Before is null ? _main._projectLifecycle.ReadSavedRecipe(true) : Before.AppliedRecipe;
        var current = _main.CurrentProject;
        Recommendations = [];
        Changes = Settings(previous, current);
        Impact = T(Before is null ? "LastSaved" : "Baseline");
        if (previous is null || previous.Id != current.Id) Impact = T("NoBaseline");
        else if (_main.VerificationCases is not { } source) Impact += " " + T("Module");
        else
        {
            var available = source.RetestCases();
            var affected = RunAcceptance.Affected(previous, current, available.Select(item => item.Case));
            Recommendations = available.Where(item => affected.Contains(item.Case.Id))
                .Select(item => new Recommendation(item) { Chosen = chosen?.Contains(item.Case.Id) == true }).ToArray();
            if (Recommendations.Count == 0) Impact += " " + T("NoImpact");
        }
        OnPropertyChanged(nameof(Impact));
        OnPropertyChanged(nameof(Recommendations));
        OnPropertyChanged(nameof(Changes));
        CommandManager.InvalidateRequerySuggested();
    }

    internal async Task RerunAsync()
    {
        if (!IsIdle || _main.VerificationCases is not { } source) return;
        var ids = Recommendations.Where(row => row.Chosen).Select(row => row.Target.Case.Id).ToList();
        if (ids.Count == 0) { Status = T("Select"); return; }
        if (_main.IsEditLockedByRun || _revision != _main.RecipeRevisionNumber) { Status = T("Stale"); return; }
        using var operation = Begin();
        Status = T("Working");
        try
        {
            bool ran = await source.RunRetestAsync(ids, operation.Token);
            if (_disposed) return;
            LoadImpact(ids.ToHashSet(StringComparer.Ordinal));
            Status = operation.IsCancellationRequested ? T("Cancelled") : ran && _revision == _main.RecipeRevisionNumber
                ? F("Done", ids.Count) : T("Stale");
        }
        finally { End(); }
    }

    internal async Task ExportAsync()
    {
        if (!IsIdle || After is null) return;
        if (Input() is not { } limits) { Status = T("Invalid"); return; }
        if (After == Before) { Status = T("Same"); return; }
        if (SelectReportPath?.Invoke() is not { } path) return;
        var report = new ValidationReport(T("Report") + " · " + After.Record.RecipeName,
            F("Metrics", N(limits.Seconds), limits.Exits, N(limits.NgPercent)),
            [T("Check"), T("Before") + " · " + (Before?.RunLabel ?? "—"), T("After") + " · " + After.RunLabel],
            Checks.Select(check => new[] { check.Label, check.Before, check.After }).ToArray(),
            [
                (T("Changes"), Settings(Before?.AppliedRecipe, After.AppliedRecipe)),
                (T("Paths"), Gaps),
                (T("Impact"), [Impact, .. Changes, .. Recommendations.Select(row => row.Target.Title + " · " + row.Target.Status)])
            ]);
        using var operation = Begin();
        try
        {
            await report.SaveAsync(path, operation.Token);
            if (!_disposed) Status = T("Exported");
        }
        finally { End(); }
    }

    private CancellationTokenSource Begin()
    {
        _operation = new();
        OnPropertyChanged(nameof(IsIdle));
        CommandManager.InvalidateRequerySuggested();
        return _operation;
    }

    private void End()
    {
        _operation = null;
        OnPropertyChanged(nameof(IsIdle));
        CommandManager.InvalidateRequerySuggested();
    }

    public void Dispose()
    {
        _disposed = true;
        _operation?.Cancel();
    }

    private static string N(double? number) => number?.ToString("0.######", CultureInfo.CurrentCulture) ?? "—";
    private static string T(string key) => OpenVisionLanguageService.T("Validation." + key);
    private static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
