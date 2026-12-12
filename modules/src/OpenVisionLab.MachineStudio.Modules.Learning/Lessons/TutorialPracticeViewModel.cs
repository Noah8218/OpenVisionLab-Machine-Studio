using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

public sealed class TutorialPracticeViewModel : ViewModelBase, IStudioLesson
{
    // 레벨 2(사용성 평가 2026-12-03, 시안 v22): 시퀀스 자동 생성 → 카메라 추가 → 촬영·검사 → 1사이클의 4과제.
    // 예전 과제 "광전 센서 추가"는 뒤의 자동 생성이 다시 뺐고, "불량 기준 1 mm²로 낮추기"는 최소 검출 면적보다 작은 값을 가르쳐 뺐다.
    private int TaskCount => Industry?.TaskCount ?? (Level == 3 ? TutorialLevelThreeTask.TaskCount : 4);
    private string LevelName => Industry?.Key ?? (Level == 3 ? "LevelThree" : "LevelTwo");
    private string? _feedback;
    internal IndustryLesson? Industry { get; private set; }
    internal int Level { get; private set; } = 2;
    internal TutorialLevelThreeTask? LevelThreeTask { get; private set; }
    internal TutorialLevelThreeFault? LevelThreeFault { get; private set; }
    internal object TaskToken { get; private set; } = new();
    internal string? GradedRunId { get; private set; }
    internal long? LevelThreeResetGeneration { get; private set; }
    internal bool LevelThreeReset => LevelThreeResetGeneration is not null;
    internal bool LevelThreeCleared { get; private set; }

    internal bool IsTask(int level, int step) => Level == level && HasTask && Step == step;
    internal bool IsFaultTask(int step) => HasTask && LevelThreeTask?.Step == step;
    internal bool IsGradedRun => HasTask && (Industry is { Troubleshooting: false } || IsFaultTask(5) || IsFaultTask(8));
    internal bool AcceptsTask(object token, MachineProjectDocument document) =>
        HasTask && ReferenceEquals(TaskToken, token) && Matches(Step, document);

    internal void ObserveLevelThree(TutorialLevelThreeEvidence? evidence)
    {
        if (LevelThreeTask is null || !HasTask || evidence is null) return;
        if (evidence.Fault is { } fault) LevelThreeFault = fault;
        if (IsFaultTask(7)) LevelThreeCleared = true;
        Advance();
    }

    internal void AcceptGradedRun(object token, MachineProjectDocument document, string? runId)
    {
        if (IsGradedRun && AcceptsTask(token, document)) GradedRunId = runId;
    }

    internal void GradeIndustryRun(MachineProjectDocument document, MachineRunRecord record, SimulationSnapshot? snapshot = null)
    {
        if (Industry is null || !IsGradedRun || !Matches(Step, document) || string.IsNullOrEmpty(GradedRunId) ||
            record.Id != GradedRunId || record.RecipeId != document.Id) return;
        if (Industry.Troubleshooting && (!IsFaultTask(8) || !LevelThreeReset || LevelThreeFault?.RunId == record.Id)) return;
        _feedback = Industry.CheckResult(document, record, reject: Step == 2, snapshot);
        if (_feedback is null) Advance();
        else RefreshText();
    }

    internal void MarkLevelThreeReset(object token, MachineProjectDocument document, long generation)
    {
        if (IsFaultTask(8) && LevelThreeCleared && AcceptsTask(token, document))
            LevelThreeResetGeneration = generation;
    }

    private MachineProjectDocument? _document;
    private string? _layoutId;
    private string? _unitId;
    private HashSet<string> _startingParts = [];
    private string? _cameraId;
    private bool _skipped;
    private bool _collapsed;
    private bool _showTasks;
    private object? _attempt;
    private string? _resultId;
    private string? _attemptBaselineAcquisitionId;

    internal TutorialPracticeViewModel()
    {
        EndCommand = new RelayCommand(_ => End());
        SkipCommand = new RelayCommand(_ =>
        {
            if (!HasTask) return;
            _skipped = true;
            Advance();
        });
        RetryCommand = new RelayCommand(_ => { if (HasTask) Prepare(); });
        ShowTasksCommand = new RelayCommand(_ => { _showTasks = !_showTasks; RefreshText(); });
    }

    internal event Action? TaskPrepared;
    internal int Step { get; private set; }
    internal string? CameraId => _cameraId;
    internal string? ExpectedRunId => IsRunTask ? _resultId : null;
    public bool IsVisible { get; private set; }
    public bool HasTask => IsVisible && Step >= 1 && Step <= TaskCount;
    public bool IsRunTask => IsTask(2, 4);
    public bool ShowTasks => _showTasks;
    public bool IsCollapsed { get => _collapsed; set => SetProperty(ref _collapsed, value); }
    public ICommand EndCommand { get; }
    public ICommand SkipCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand ShowTasksCommand { get; }
    public string HeaderText => Industry is null ? Format(LevelName + "Header", T($"Level{Level}Title")) : T(LevelName + "Title");
    public string ProgressText => HasTask ? Format("LevelOneProgress", Step, TaskCount) : OpenVisionLanguageService.T(StatusKey);
    public string InstructionText => HasTask ? TaskInstruction(Step) : OpenVisionLanguageService.T(StatusKey);
    public string CheckText => HasTask ? T(_feedback ?? $"{LevelName}Check{Step}") : string.Empty;
    public IReadOnlyList<string> TaskTexts => Enumerable.Range(1, TaskCount)
        .Select(task => Format("LevelOneTaskListItem", task, TaskInstruction(task))).ToArray();

    public string StatusText => OpenVisionLanguageService.T(StatusKey);

    internal string StatusKey => Step switch
    {
        0 => "Tutorial.NotStarted",
        _ when Step <= TaskCount => "Tutorial.LevelOneInProgress",
        _ => _skipped ? "Tutorial.LevelOneProcessed" : Industry is not null ? "Tutorial.IndustryPassed" : "Tutorial." + LevelName + "Completed"
    };

    internal bool Start(MachineProjectDocument document, string? unitId, int level = 2)
    {
        var layout = ActiveLayout(document);
        var industry = level == IndustryLesson.Level ? IndustryLesson.For(document) : null;
        if (level == IndustryLesson.Level && (industry is null || industry.UnitId != unitId)) return false;
        if (layout is null || unitId is null ||
            !document.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == unitId))
            return false;

        Level = level;
        Industry = industry;
        LevelThreeFault = null;
        GradedRunId = null;
        LevelThreeResetGeneration = null;
        LevelThreeCleared = false;
        _document = document;
        _layoutId = layout.Id;
        _unitId = unitId;
        _collapsed = _showTasks = _skipped = false;
        Step = 1;
        IsVisible = true;
        Prepare();
        return true;
    }

    internal void End()
    {
        if (!IsVisible) return;
        IsVisible = false;
        _document = null;
        _layoutId = _unitId = _cameraId = null;
        LevelThreeTask = null;
        LevelThreeFault = null;
        GradedRunId = null;
        LevelThreeResetGeneration = null;
        LevelThreeCleared = false;
        TaskToken = new();
        ResetAttempt();
        if (Industry is not null)
        {
            Industry = null;
            Step = 0;
            Level = 2;
        }
        RefreshText();
    }

    // 과제 2: 이 유닛에 넣은 2D 카메라를 대상으로 하는 촬영 스텝이 시퀀스에 있으면 넘어간다.
    // 과제 1에서 자동 생성으로 바꿔 두었으므로 카메라를 넣으면 생성기가 촬영 · 검사 스텝을 함께 만든다.
    internal void ObserveLibraryAdd(MachineProjectDocument document, string componentId)
    {
        if (Level != 2 || !Matches(2, document) || _startingParts.Contains(componentId)) return;
        var component = ActiveLayout(document)?.Components.SingleOrDefault(part => part.Id == componentId && part.UnitId == _unitId);
        if (component is not null && CameraFor(document, component) is { } camera &&
            UnitSequence(document)?.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera && step.TargetId == camera.Id) == true)
            Advance();
    }

    // 과제 1: 사용자가 이 유닛의 시퀀스 자동 생성을 마치고 실행 점검 오류가 0이면 넘어간다. 예제 시퀀스가 생성 결과와 같아
    // 스텝이 바뀌지 않아도 사용자가 생성을 실행했으면 과제는 끝난다(이후 장치를 넣으면 생성기가 스텝을 따라 만든다).
    internal void ObserveGeneratedSequence(MachineProjectDocument document, string unitId, int? errorCount)
    {
        if (Level != 2 || !Matches(1, document) || unitId != _unitId || errorCount != 0 || UnitSequence(document) is null)
            return;
        Advance();
    }

    internal object? BeginAttempt(int step, MachineProjectDocument document, bool qualifies = true, string? baselineAcquisitionId = null)
    {
        if (Level != 2 || !Matches(step, document)) return null;
        ResetAttempt();
        _attemptBaselineAcquisitionId = baselineAcquisitionId;
        return qualifies ? _attempt = new object() : null;
    }

    internal void AcceptCapture(object? attempt, MachineProjectDocument document, string cameraId, string acquisitionId)
    {
        if (Level == 2 && Matches(3, document) && IsCurrentAttempt(attempt) && cameraId == _cameraId && !string.IsNullOrEmpty(acquisitionId))
            _resultId = acquisitionId;
    }

    internal void ObserveCapture(MachineProjectDocument document, string cameraId, string acquisitionId, bool displayedVerdict)
    {
        if (Level != 2 || !Matches(3, document) || !displayedVerdict || cameraId != _cameraId) return;
        if (_resultId is not null ? acquisitionId == _resultId
            // 실제 화면 확인 2026-12-03: 장비 배치 [테스트 촬영]은 일시정지 뒤 재개해야 촬영이 접수되어, 누른 직후의 접수 알림(AcceptCapture)이 오지 않는다.
            // 현재 시도가 있고 시도를 시작할 때의 마지막 촬영과 다른 새 촬영의 판정이 보이면 그 촬영으로 본다.
            : _attempt is not null && !string.IsNullOrEmpty(acquisitionId) && acquisitionId != _attemptBaselineAcquisitionId)
            Advance();
    }

    internal void AcceptCompletedRun(object? attempt, MachineProjectDocument document, string? runId, bool completed)
    {
        if (Level == 2 && Matches(4, document) && IsCurrentAttempt(attempt) && completed) _resultId = runId;
    }

    internal void ObserveRun(MachineProjectDocument document, string? runId, bool completed)
    {
        if (Level == 2 && Matches(4, document) && completed && _resultId is not null && runId == _resultId)
            Advance();
    }

    internal void RefreshText() => OnPropertyChanged(string.Empty);

    private void Advance()
    {
        Step++;
        Prepare();
    }

    private void Prepare()
    {
        ResetAttempt();
        TaskToken = new();
        _feedback = null;
        // 물류 과제는 분기 장치 추가 없이 레벨 3의 센서 고장 재현부터 시작한다.
        var faultStep = Industry is { Troubleshooting: true } ? Step + 3 : Level == 3 ? Step : 0;
        if (faultStep is 5 or 8 || Industry is { Troubleshooting: false })
        {
            GradedRunId = null;
            LevelThreeResetGeneration = null;
        }
        LevelThreeTask = faultStep > 0 && _document is { } document && _unitId is { } unit
            ? TutorialLevelThreeTask.Capture(faultStep, document, unit, TaskToken)
            : null;
        var layout = ActiveLayout(_document);
        if (Level == 2 && Step == 2)
            _startingParts = layout?.Components.Select(part => part.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        else if (Level == 2 && Step == 3 && _document is { } project)
            _cameraId = layout?.Components.Where(part => part.UnitId == _unitId)
                .Select(part => CameraFor(project, part)).FirstOrDefault(camera => camera is not null)?.Id;
        RefreshText();
        if (HasTask) TaskPrepared?.Invoke();
    }

    private bool Matches(int step, MachineProjectDocument document) => HasTask && Step == step &&
        ReferenceEquals(document, _document) && ActiveLayout(document)?.Id == _layoutId;

    internal bool IsCurrentAttempt(object? attempt) => attempt is not null && ReferenceEquals(attempt, _attempt);

    private void ResetAttempt()
    {
        _attempt = null;
        _resultId = null;
        _attemptBaselineAcquisitionId = null;
    }

    private SequenceDefinition? UnitSequence(MachineProjectDocument? document) =>
        document?.Sequences.FirstOrDefault(sequence => sequence.UnitId == _unitId);

    private static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument? document) =>
        document?.Layouts.FirstOrDefault(layout => layout.Id == document.Simulation.ActiveLayoutId) ?? document?.Layouts.FirstOrDefault();

    private static DeviceDefinition? CameraFor(MachineProjectDocument document, LayoutComponentDefinition part) =>
        part.Kind == LayoutComponentKind.Camera
            ? document.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId &&
                device.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.Image2D)
            : null;

    private string TaskInstruction(int step) => T($"{LevelName}Instruction{step}");

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);
    private static string T(string key) => OpenVisionLanguageService.T("Tutorial." + key);
}
