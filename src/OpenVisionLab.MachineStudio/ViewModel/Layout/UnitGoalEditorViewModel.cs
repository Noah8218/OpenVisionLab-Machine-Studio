using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Localization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Core.Verification;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record UnitGoalOption(string Id, string Text, bool IsEnabled = true);

/// <summary>유닛 검증 목표 편집(시안 goalInspector · planGoalChange, spec5 R5D0b). 반영하면 userSet=true로 저장하고 레이아웃 편집 기록 한 건("검증 목표 설정")으로 남긴다.</summary>
public sealed class UnitGoalEditorViewModel : ViewModelBase
{
    private readonly Func<MachineProjectDocument?> _project;
    private readonly Func<string?> _unitId;
    private readonly Func<Action, bool> _applyEdit;
    private string _kind = "none";
    private string _axis = string.Empty;
    private string _positionsText = string.Empty;
    private string _error = string.Empty;
    private string? _loadedUnitId;
    private bool _dirty;
    private bool _loading;

    internal UnitGoalEditorViewModel(MachineLayoutViewModel layout, Func<MachineProjectDocument?> project, Func<string?> unitId, Func<Action, bool> applyEdit)
    {
        _project = project;
        _unitId = unitId;
        _applyEdit = applyEdit;
        ApplyCommand = new RelayCommand(_ => Apply());
        ImportCommand = new RelayCommand(_ => Import());
        layout.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MachineLayoutViewModel.ActiveUnitId)) Reload(); };
        layout.DefinitionChanged += (_, _) => Reload();
        Reload();
    }

    public ICommand ApplyCommand { get; }
    public ICommand ImportCommand { get; }
    public string WarningText { get; private set; } = string.Empty;
    public bool HasWarning => WarningText.Length > 0;
    public ObservableCollection<UnitGoalOption> Kinds { get; } = new();
    public ObservableCollection<UnitGoalOption> Axes { get; } = new();

    public string Title { get; private set; } = string.Empty;
    public string AutoLabelText { get; private set; } = string.Empty;
    public bool HasAutoLabel => AutoLabelText.Length > 0;
    public bool HasUnit { get; private set; }

    public string Kind
    {
        get => _kind;
        set { if (SetProperty(ref _kind, value ?? "none")) { MarkDirty(); Error = string.Empty; OnPropertyChanged(nameof(IsAxis)); OnPropertyChanged(nameof(KindHint)); } }
    }

    public string Axis { get => _axis; set { if (SetProperty(ref _axis, value ?? string.Empty)) { MarkDirty(); Error = string.Empty; } } }
    public string PositionsText { get => _positionsText; set { if (SetProperty(ref _positionsText, value ?? string.Empty)) { MarkDirty(); Error = string.Empty; } } }
    // 입력 중인 초안은 같은 유닛의 정의 변경(DefinitionChanged)으로 덮어쓰지 않는다. 로드 중 바인딩이 되돌려 쓰는 값은 초안이 아니다.
    private void MarkDirty() { if (!_loading) _dirty = true; }
    public string Error { get => _error; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;
    public bool IsAxis => _kind == "axis";
    public string KindHint => _kind == "axis" ? string.Empty : OpenVisionLanguageService.T("R5D0b.Edit.Hint." + _kind);

    /// <summary>시안 planGoalChange. none은 목표 지움(goal=null), 그 밖은 userSet=true. 오류면 false와 시안 문구.</summary>
    public static bool TryPlan(MachineProjectDocument project, string? unitId, string? kind, string? axisId, string? positionsText, out UnitProcessGoalDefinition? goal, out string error)
    {
        goal = null;
        error = string.Empty;
        if (project.Stations.SelectMany(station => station.Units).All(unit => unit.Id != unitId)) { error = OpenVisionLanguageService.T("R5D0b.Edit.Error.Unit"); return false; }
        kind = string.IsNullOrEmpty(kind) ? "none" : kind;
        if (kind is not ("none" or "axis" or "transfer" or "common" or "sort")) { error = OpenVisionLanguageService.T("R5D0b.Edit.Error.Kind"); return false; }
        if (kind == "none") return true;
        if (kind != "axis") { goal = new UnitProcessGoalDefinition { Kind = kind, UserSet = true }; return true; }

        var matches = AxesOf(project, unitId!).Where(item => item.Id == axisId).ToList();
        if (matches.Count == 0) { error = OpenVisionLanguageService.T("R5D0b.Edit.Error.Axis"); return false; }
        var axis = matches[0];
        var raw = (positionsText ?? string.Empty).Trim();
        var segments = raw.Split(',', '→').Select(text => text.Trim()).ToList();
        var positions = new List<double>();
        foreach (var segment in segments)
        {
            if (!double.TryParse(segment, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)
                || (axis.Min is { } min && value < min) || (axis.Max is { } max && value > max))
            {
                error = OpenVisionLanguageService.T("R5D0b.Edit.Error.Positions");
                return false;
            }
            positions.Add(value);
        }

        if (raw.Length == 0) { error = OpenVisionLanguageService.T("R5D0b.Edit.Error.Positions"); return false; }
        goal = new UnitProcessGoalDefinition { Kind = "axis", Axis = axis.Id, Positions = positions, UserSet = true };
        return true;
    }

    // 유닛의 축 = 그 유닛 스테이지 부품이 묶은 축(BehaviorBindingId). 범위는 소프트 리밋(없으면 제한 없음).
    internal static IReadOnlyList<(string Id, string Name, double? Min, double? Max)> AxesOf(MachineProjectDocument project, string unitId) =>
        project.Layouts.SelectMany(layout => layout.Components)
            .Where(part => part.UnitId == unitId && part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage && !string.IsNullOrEmpty(part.BehaviorBindingId))
            .Select(part => part.BehaviorBindingId!)
            .Distinct()
            .Select(id => project.Axes.FirstOrDefault(axis => axis.Id == id))
            .OfType<Machine.Core.Axes.VirtualAxisDefinition>()
            .Select(axis => (axis.Id, axis.Name, axis.SoftLimitMin, axis.SoftLimitMax))
            .ToList();

    /// <summary>시안 "현재 스텝의 목표값 가져오기": 유닛 스텝을 차례로 보며 그 축을 가리키는 MoveAxis(Parameter=값) · WaitAxisDone(Parameter가 숫자일 때)의 값.</summary>
    internal static IReadOnlyList<double> StepPositions(MachineProjectDocument project, string unitId, string axisId) =>
        project.Sequences.Where(sequence => sequence.UnitId == unitId).SelectMany(sequence => sequence.Steps)
            .Where(step => step.TargetId == axisId && step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone)
            .Select(step => double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? (double?)value : null)
            .OfType<double>()
            .ToList();

    private static string Join(IEnumerable<double> values, string separator) => string.Join(separator, values.Select(value => value.ToString("R", CultureInfo.InvariantCulture)));

    private void Import()
    {
        var project = _project();
        var unitId = _unitId();
        if (project is null || unitId is null) return;
        PositionsText = Join(StepPositions(project, unitId, _axis), ", ");
    }

    private void Apply()
    {
        var project = _project();
        var unitId = _unitId();
        if (project is null) return;
        if (!TryPlan(project, unitId, _kind, _axis, _positionsText, out var goal, out var error)) { Error = error; return; }
        var unit = project.Stations.SelectMany(station => station.Units).First(candidate => candidate.Id == unitId);
        if (_applyEdit(() => unit.Goal = goal)) { _dirty = false; Reload(); }
    }

    public void Reload()
    {
        var project = _project();
        var unit = project?.Stations.SelectMany(station => station.Units).FirstOrDefault(candidate => candidate.Id == _unitId());
        if (_dirty && unit is not null && unit.Id == _loadedUnitId) return;
        _dirty = false;
        _loadedUnitId = unit?.Id;
        _loading = true;
        try { ReloadCore(project, unit); }
        finally { _loading = false; }
    }

    private void ReloadCore(MachineProjectDocument? project, MachineUnitDefinition? unit)
    {
        HasUnit = unit is not null;
        Kinds.Clear();
        Axes.Clear();
        var hasAxis = project is not null && unit is not null && AxesOf(project, unit.Id).Count > 0;
        foreach (var id in new[] { "none", "transfer", "common", "sort", "axis" })
            Kinds.Add(new UnitGoalOption(id, OpenVisionLanguageService.T("R5D0b.Edit.Kind." + id), id != "axis" || hasAxis));
        WarningText = string.Empty;
        if (project is null || unit is null)
        {
            Title = string.Empty;
            AutoLabelText = string.Empty;
        }
        else
        {
            foreach (var axis in AxesOf(project, unit.Id)) Axes.Add(new UnitGoalOption(axis.Id, axis.Name));
            Title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D0b.Edit.Title"), unit.Name);
            var goal = unit.Goal;
            _kind = string.IsNullOrEmpty(goal?.Kind) ? "none" : goal!.Kind;
            _axis = goal?.Axis ?? Axes.FirstOrDefault()?.Id ?? string.Empty;
            _positionsText = string.Join(", ", (goal?.Positions ?? []).Select(value => value.ToString("R", CultureInfo.InvariantCulture)));
            if (goal is { Kind: "axis", Axis: { Length: > 0 } goalAxis } && goal.Positions is { Count: > 0 } saved)
            {
                var current = StepPositions(project, unit.Id, goalAxis);
                if (current.Count > 0 && !current.SequenceEqual(saved))
                    WarningText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D0b.Edit.Warn.Diff"), Join(current, " → "), Join(saved, " → ")) + "\n" + OpenVisionLanguageService.T("R5D0b.Edit.Warn.Check");
            }
            AutoLabelText = goal is null ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D0b.Edit.Auto"), AutoLabel(project, unit)) : string.Empty;
        }

        _error = string.Empty;
        foreach (var name in new[] { nameof(Title), nameof(AutoLabelText), nameof(HasAutoLabel), nameof(HasUnit), nameof(Kind), nameof(Axis), nameof(PositionsText), nameof(Error), nameof(HasError), nameof(IsAxis), nameof(KindHint), nameof(WarningText), nameof(HasWarning) })
            OnPropertyChanged(name);
    }

    // 자동 목표: 실행 결과 표시(ProcessGoalDisplay)와 같은 규칙으로 유닛 스텝 · 배출 위치 경로에서 모양을 정한다.
    private static string AutoLabel(MachineProjectDocument project, MachineUnitDefinition unit)
    {
        var steps = project.Sequences.Where(sequence => sequence.UnitId == unit.Id).SelectMany(sequence => sequence.Steps);
        var routes = new Dictionary<string, string?>();
        foreach (var part in project.Layouts.SelectMany(layout => layout.Components).Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == unit.Id))
            routes[part.Id] = part.MaterialRoute;
        return OpenVisionLanguageService.T("R5D0b.Auto." + ProcessGoalEvaluator.Shape(steps, routes));
    }
}
