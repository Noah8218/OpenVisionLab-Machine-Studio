using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

public sealed class TutorialLevelOneViewModel : ViewModelBase, IStudioLesson
{
    private const int TaskCount = 5;
    private readonly bool[] _skipped = new bool[TaskCount];
    private MachineProjectDocument? _document;
    private string? _documentPath;
    private object? _attempt;
    private string? _copyPath;
    private MachineProjectDocument? _openedCopy;
    private string? _firstSensorId;
    private string? _originalSensorName;
    private bool _collapsed;
    private bool _showTasks;

    internal TutorialLevelOneViewModel()
    {
        EndCommand = new RelayCommand(_ => End());
        SkipCommand = new RelayCommand(_ => { if (HasTask) Move(); });
        RetryCommand = new RelayCommand(_ => { if (HasTask) PrepareTask(); });
        ShowTasksCommand = new RelayCommand(_ => { _showTasks = !_showTasks; RefreshText(); });
    }

    internal event Action? TaskPrepared;
    internal int Step { get; private set; }
    public bool IsVisible { get; private set; }
    public bool HasTask => IsVisible && Step is >= 1 and <= TaskCount;
    public bool IsChoosingExample => HasTask && Step == 1;
    public bool IsRunTask => HasTask && Step == 2;
    public bool IsSelectionTask => HasTask && Step == 3;
    public bool IsRenameTask => HasTask && Step == 4;
    public bool IsSaveTask => HasTask && Step == 5;
    internal string? SensorTargetId => IsSelectionTask ? FirstSensor(_document)?.Id : _firstSensorId;
    public string? SceneSensorTargetId => IsSelectionTask ? SensorTargetId : null;
    public bool ShowTasks => _showTasks;
    public bool IsCollapsed { get => _collapsed; set => SetProperty(ref _collapsed, value); }
    public ICommand EndCommand { get; }
    public ICommand SkipCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand ShowTasksCommand { get; }
    /// <summary>처음 쓰는 사용자에게 권하는 예제가 있는지. 없으면 첫 과제 글이 "아무 예제"로 바뀐다.</summary>
    internal Func<bool> HasStarterExample { get; set; } = () => false;
    public string HeaderText => Format("LevelOneHeader", T("Level1Title"));
    public string ProgressText => HasTask ? Format("LevelOneProgress", Step, TaskCount) : OpenVisionLanguageService.T(StatusKey);
    public string InstructionText => HasTask ? (Step is 3 or 4 && SensorTargetId is null ? T("LevelOneNoSensor") : InstructionFor(Step))
        : T(_skipped.Any(skipped => skipped) ? "LevelOneProcessed" : "LevelOneCompleted");
    public string CheckText => HasTask ? (Step == 4 && _originalSensorName is { } name
        ? Format("LevelOneRenameTarget", name) : T($"LevelOneCheck{Step}")) : string.Empty;
    public IReadOnlyList<string> TaskTexts => Enumerable.Range(1, TaskCount)
        .Select(task => Format("LevelOneTaskListItem", task, InstructionFor(task))).ToArray();

    public string StatusText => OpenVisionLanguageService.T(StatusKey);

    internal string StatusKey => Step switch
    {
        0 => "Tutorial.NotStarted",
        <= TaskCount => "Tutorial.LevelOneInProgress",
        _ => _skipped.Any(skipped => skipped) ? "Tutorial.LevelOneProcessed" : "Tutorial.LevelOneCompleted"
    };

    internal void Start(MachineProjectDocument document, string? path)
    {
        _document = document;
        _documentPath = path;
        Array.Clear(_skipped);
        _collapsed = false;
        _showTasks = false;
        Step = 1;
        IsVisible = true;
        PrepareTask();
    }

    internal void End()
    {
        if (!IsVisible) return;
        IsVisible = false;
        ResetAttempt();
        _document = null;
        _documentPath = null;
        _firstSensorId = _originalSensorName = null;
        RefreshText();
    }

    internal object? BeginAttempt(int step, MachineProjectDocument current)
    {
        if (!MatchesStep(step, current)) return null;
        ResetAttempt();
        return _attempt = new object();
    }

    internal void ExpectCopyOpen(object? attempt, string path)
    {
        if (IsChoosingExample && IsCurrentAttempt(attempt))
        {
            _copyPath = path;
            _openedCopy = null;
        }
    }

    internal void ObserveProject(MachineProjectDocument project, string? openedPath)
    {
        if (!IsVisible) return;
        if (IsChoosingExample && _copyPath is not null && openedPath is not null && SamePath(_copyPath, openedPath))
        {
            _openedCopy = project;
            return;
        }

        End();
    }

    internal void CompleteCopy(object? attempt, MachineProjectDocument current, string? path, bool copied)
    {
        if (!IsChoosingExample || !IsCurrentAttempt(attempt)) return;
        bool valid = copied && ReferenceEquals(_openedCopy, current) && SamePath(_copyPath, path) &&
            _document is not null && _document.Id != current.Id && current.Devices.Count > 0;
        ResetAttempt();
        if (!valid) return;
        _document = current;
        _documentPath = path;
        Advance();
    }

    internal void CompleteRun(object? attempt, MachineProjectDocument current, bool completed)
    {
        if (completed && MatchesStep(2, current) && IsCurrentAttempt(attempt)) Advance();
    }

    internal void ObservePickedSensor(MachineProjectDocument current, LayoutComponentDefinition? picked, LayoutComponentDefinition? selected)
    {
        if (MatchesStep(3, current) && picked is { Kind: LayoutComponentKind.DigitalSensor } && selected is { Kind: LayoutComponentKind.DigitalSensor } &&
            ActiveLayout(current)?.Components.Any(component => ReferenceEquals(component, selected)) == true)
            Advance();
    }

    internal void ObserveAppliedLayout(MachineProjectDocument current)
    {
        if (MatchesStep(4, current) && ActiveLayout(current)?.Components.FirstOrDefault(component =>
                component.Id == _firstSensorId && component.Kind == LayoutComponentKind.DigitalSensor) is { } sensor &&
            !string.Equals(sensor.Name, _originalSensorName, StringComparison.Ordinal))
            Advance();
    }

    internal void CompleteSave(object? attempt, MachineProjectDocument current, string? currentPath, string? savedPath)
    {
        if (MatchesStep(5, current) && IsCurrentAttempt(attempt) && savedPath is not null &&
            _documentPath is not null && SamePath(_documentPath, currentPath) && SamePath(_documentPath, savedPath))
            Advance();
    }

    internal void RefreshText() => OnPropertyChanged(string.Empty);

    private void Move()
    {
        _skipped[Step - 1] = true;
        Advance();
    }

    private void Advance()
    {
        Step++;
        PrepareTask();
    }

    private void PrepareTask()
    {
        ResetAttempt();
        _firstSensorId = _originalSensorName = null;
        if (IsRenameTask && FirstSensor(_document) is { } sensor)
        {
            _firstSensorId = sensor.Id;
            _originalSensorName = sensor.Name;
        }
        RefreshText();
        if (HasTask) TaskPrepared?.Invoke();
    }

    private void ResetAttempt()
    {
        _attempt = null;
        _copyPath = null;
        _openedCopy = null;
    }

    private bool IsCurrentAttempt(object? attempt) => attempt is not null && ReferenceEquals(attempt, _attempt);
    private bool MatchesStep(int step, MachineProjectDocument current) => HasTask && Step == step && ReferenceEquals(_document, current);
    private static bool SamePath(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument? document) =>
        document?.Layouts.FirstOrDefault(layout => layout.Id == document.Simulation.ActiveLayoutId) ?? document?.Layouts.FirstOrDefault();

    private static LayoutComponentDefinition? FirstSensor(MachineProjectDocument? document) =>
        ActiveLayout(document)?.Components.FirstOrDefault(component => component.Kind == LayoutComponentKind.DigitalSensor);

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);
    private string InstructionFor(int step)
    {
        if (step != 1) return T($"LevelOneInstruction{step}");
        if (!HasStarterExample()) return T("LevelOneChooseAvailable");
        var parcel = T("LevelOneChooseParcel");
        return OpenVisionLanguageService.T("Tutorial.LevelOneInstruction1", parcel, parcel);
    }
    private static string T(string key) => OpenVisionLanguageService.T("Tutorial." + key);
}
