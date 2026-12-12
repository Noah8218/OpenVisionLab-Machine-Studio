using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

/// <summary>
/// 따라 하기 1~3의 진행. 셸이 알린 동작을 지금 과제의 화면 모델에 넘기고, 과제가 바뀌면 그 과제를 할 화면으로 옮긴다.
/// 레벨 4(외부 검사 연동)는 셸의 검사 연동이 진행하고, 여기서는 레벨 창과 안내 패널만 함께 쓴다.
/// </summary>
internal sealed class StudioLessons : ViewModelBase, IStudioLessons
{
    private readonly IStudioHost _host;
    private readonly IStudioLessonContext _context;
    private bool _disposed;

    internal StudioLessons(IStudioHost host, IStudioLessonContext context)
    {
        _host = host;
        _context = context;
        LevelOne = new() { HasStarterExample = () => _context.Gallery is { HasStarterExample: true } };
        LevelOne.TaskPrepared += PrepareLevelOne;
        Practice.TaskPrepared += PreparePractice;
        LevelOne.PropertyChanged += OnLessonChanged;
        Practice.PropertyChanged += OnLessonChanged;
        if (_context.ExternalInspection is { } external) external.PropertyChanged += OnLessonChanged;
        OpenCommand = new RelayCommand(_ => ShowLevels());
    }

    internal TutorialLevelOneViewModel LevelOne { get; }
    internal TutorialPracticeViewModel Practice { get; } = new();
    private MachineProjectDocument Project => _host.CurrentProject;

    public ICommand OpenCommand { get; }
    public bool IsVisible => LevelOne.IsVisible || Practice.IsVisible || _context.ExternalInspection is { IsVisible: true };
    public bool IsChoosingExample => LevelOne.IsChoosingExample;
    public bool HighlightsRun => LevelOne.IsRunTask || Practice.IsRunTask || Practice.IsGradedRun;
    public bool HighlightsSave => LevelOne.IsSaveTask;
    public string? HighlightedDeviceId => LevelOne.SceneSensorTargetId;
    public IStudioLesson Current => _context.ExternalInspection is { IsVisible: true } external ? external : Practice.IsVisible ? Practice : LevelOne;

    public FrameworkElement CreatePanel() => LearningModule.CreateLessonPanel(this);

    public void RefreshLocalization()
    {
        LevelOne.RefreshText();
        Practice.RefreshText();
    }

    private void ShowLevels()
    {
        if (LearningModule.ChooseLesson(_host, AvailableLevels()) is int number) Start(number);
    }

    internal IReadOnlyList<TutorialLevelItem> AvailableLevels()
    {
        var levels = TutorialLevelItem.DefaultLevels.Where(item => item.Number != 4 || _context.ExternalInspection is not null).Select(item => item.Number switch
        {
            1 => item with { Status = LevelOne.StatusText },
            4 => item with { Status = _context.ExternalInspection!.StatusText },
            _ when item.Number == Practice.Level => item with { Status = Practice.StatusText },
            _ => item
        }).ToList();
        if (!_context.IsStartScreenVisible && IndustryLesson.For(Project) is { } lesson)
        {
            var status = Practice.Industry == lesson ? Practice.StatusText : "Tutorial.NotStarted";
            levels.Add(new(levels.Count + 1, $"Tutorial.{lesson.Key}Title", $"Tutorial.{lesson.Key}Detail", status));
        }
        return levels;
    }

    internal void Start(int level)
    {
        switch (level)
        {
            case 1:
                Practice.End();
                _context.ExternalInspection?.EndCommand.Execute(null);
                LevelOne.Start(Project, _host.CurrentProjectPath);
                break;
            case 4 when _context.ExternalInspection is null:
            case IndustryLesson.Level:
                StartPractice(IndustryLesson.Level);
                break;
            case 4:
                if (!_context.StartExternalInspection()) break;
                LevelOne.End();
                Practice.End();
                break;
            case 2 or 3:
                StartPractice(level);
                break;
        }
    }

    private void StartPractice(int level)
    {
        // 실제 화면 확인 2026-12-03: 레벨 2는 장비 배치에서 유닛을 고른 상태여야만 시작해, "전체 라인" 보기에서는 유닛이 하나뿐인
        // 레시피가 열려 있어도 "장비와 유닛이 있는 레시피를 먼저 여세요"가 떴다. 레벨 3처럼 유닛이 하나면 그 유닛으로 시작하고,
        // 넣는 장치가 그 유닛에 들어가도록 장면을 그 유닛으로 맞춘다.
        var authoringUnit = _context.AuthoringUnitId;
        var unit = level == 2 ? authoringUnit ?? _context.CurrentUnitId : _context.CurrentUnitId;
        if (_context.IsStartScreenVisible || !Practice.Start(Project, unit, level))
        {
            _host.Notify(OpenVisionLanguageService.T(level switch
            {
                IndustryLesson.Level => "Tutorial.IndustryNeedsRecipe",
                3 => "Tutorial.LevelThreeRequiresRecipe",
                _ => "Tutorial.LevelTwoNeedsDocument"
            }));
            return;
        }
        if (level == 2 && unit is not null && authoringUnit is null) _context.ShowUnit(unit);
        LevelOne.End();
        _context.ExternalInspection?.EndCommand.Execute(null);
    }

    private void PrepareLevelOne()
    {
        if (LevelOne.IsChoosingExample)
        {
            _context.Gallery?.OpenCommand.Execute(null);
        }
        else if (LevelOne.IsRunTask || LevelOne.IsSelectionTask)
        {
            if (_context.Gallery is { IsOpen: true, IsBusy: false } gallery) gallery.CloseCommand.Execute(null);
            _context.ShowSimulation();
        }
        else if (LevelOne.IsRenameTask)
        {
            _context.ShowEquipment(openInspector: true);
            _context.EnterEditing();
            if (LevelOne.SensorTargetId is { } id) _context.SelectDevice(id);
        }
    }

    private void PreparePractice()
    {
        if (Practice.Industry is not null)
        {
            if (!Practice.IsFaultTask(6)) _context.ShowSimulation();
            return;
        }
        if (Practice.Level == 3)
        {
            if (Practice.Step is 1 or 2) _context.ShowEquipment();
            else if (Practice.Step == 3) _context.ShowProcess();
            else if (Practice.Step is 4 or 5 or 8) _context.ShowSimulation();
            return;
        }
        // 레벨 2(시안 v22): 1 시퀀스 자동 생성 → 2 카메라 추가 → 3 촬영·검사 → 4 1사이클.
        switch (Practice.Step)
        {
            case 1: _context.ShowProcess(); break;
            case 2: _context.ShowEquipment(); break;
            case 3:
                // 촬영은 장비 배치의 카메라 [수동 조작] → [테스트 촬영]에서 한다(비전 설정 [촬영·검사 실행]은 수동 조작 중에만 켜진다).
                _context.ShowEquipment();
                if (Practice.CameraId is { } camera) _context.SelectCamera(camera);
                break;
            case 4: _context.ShowSimulation(); break;
        }
    }

    public IStudioLessonExampleCopy? BeginExampleCopy() =>
        LevelOne.IsChoosingExample && LevelOne.BeginAttempt(1, Project) is { } attempt ? new ExampleCopy(this, attempt) : null;

    public void ProjectReplaced(MachineProjectDocument project, string? openedPath)
    {
        LevelOne.ObserveProject(project, openedPath);
        Practice.End();
    }

    public IStudioLessonRun? BeginRun(bool isPlainOneCycle) => new LessonRun(this, isPlainOneCycle);

    public void RunRecorded()
    {
        if (_disposed) return;
        if (Practice.IsGradedRun && Practice.GradedRunId is { } gradedRun && _context.LastTerminalRun is { } terminal && terminal.RunId == gradedRun
            && _host.RunState.Snapshot is { } snapshot && terminal.RuntimeGeneration == snapshot.RuntimeGeneration
            && _context.FindRun(gradedRun) is { } gradedRecord
            && string.Equals(gradedRecord.ProjectPath, _host.CurrentProjectPath, StringComparison.OrdinalIgnoreCase))
        {
            if (Practice.Industry is not null && !Practice.IsFaultTask(5))
                Practice.GradeIndustryRun(Project, gradedRecord, snapshot);
            else
                Practice.ObserveLevelThree(Practice.LevelThreeTask?.ObserveRun(Practice.TaskToken, Project, gradedRun, gradedRecord,
                    terminal.RuntimeGeneration, terminal.Sequences, terminal.GetFaults(), Practice.LevelThreeFault));
        }

        if (Practice.ExpectedRunId is { } runId && _context.FindRun(runId) is { } record)
            Practice.ObserveRun(Project, record.Id, completed: record.Outcome == "Completed");
    }

    public Action<SimulationSnapshot, SimulationSnapshot>? BeginReset()
    {
        if (!Practice.IsVisible) return null;
        var token = Practice.TaskToken;
        var document = Project;
        return (before, after) =>
        {
            if (Practice.IsFaultTask(8) && Practice.LevelThreeFault is { } fault && Practice.LevelThreeCleared && ReferenceEquals(document, Project)
                && before.RuntimeGeneration >= fault.RuntimeGeneration && after.RuntimeGeneration > before.RuntimeGeneration
                && (before.ResetRetrySequenceId == fault.SequenceId || before.Sequences.Any(sequence =>
                    sequence.SequenceId == fault.SequenceId && sequence.Status == SequenceExecutionStatus.Faulted))
                && after.ResetRetrySequenceId == fault.SequenceId && !after.AutomaticRun.IsActive
                && after.Sequences.Any(sequence => sequence.SequenceId == fault.SequenceId && sequence.Status == SequenceExecutionStatus.Ready)
                && after.GetFaults().Count == 0)
                Practice.MarkLevelThreeReset(token, document, after.RuntimeGeneration);
        };
    }

    public StudioLessonRestart? Restart
    {
        get
        {
            if (!Practice.IsFaultTask(8) || Practice.LevelThreeFault is not { } fault
                || Practice.LevelThreeResetGeneration is not { } generation || generation <= fault.RuntimeGeneration)
                return null;
            var token = Practice.TaskToken;
            return new(fault.SequenceId, generation, OpenVisionLanguageService.T("Tutorial.LevelThreeStartNewCycle"),
                OpenVisionLanguageService.T("Tutorial.LevelThreeReplaceRetry"),
                () => !_disposed && Practice.AcceptsTask(token, Project) && Practice.LevelThreeResetGeneration == generation);
        }
    }

    public Action<string?>? BeginSave() => LevelOne.BeginAttempt(5, Project) is { } attempt
        ? savedPath => LevelOne.CompleteSave(attempt, Project, _host.CurrentProjectPath, savedPath)
        : null;

    public void DevicePicked(LayoutComponentDefinition? picked, LayoutComponentDefinition? selected)
    {
        if (_context.IsObservingSimulation) LevelOne.ObservePickedSensor(Project, picked, selected);
    }

    public void LayoutApplied() => LevelOne.ObserveAppliedLayout(Project);

    public void DeviceAdded(string componentId)
    {
        Practice.ObserveLibraryAdd(Project, componentId);
        Practice.ObserveLevelThree(Practice.LevelThreeTask?.ObserveLibraryAddition(Practice.TaskToken, Project, componentId));
    }

    public Action<int>? BeginSequenceCheck(string unitId)
    {
        var document = Project;
        var attempt = Practice.BeginAttempt(1, document);
        var levelThree = Practice.IsTask(3, 3) ? Practice.LevelThreeTask : null;
        var token = Practice.TaskToken;
        if (attempt is null && levelThree is null) return null;
        return errors =>
        {
            if (!ReferenceEquals(document, Project) || !Practice.AcceptsTask(token, document)) return;
            if (Practice.IsCurrentAttempt(attempt)) Practice.ObserveGeneratedSequence(document, unitId, errors);
            else if (ReferenceEquals(levelThree, Practice.LevelThreeTask))
                Practice.ObserveLevelThree(levelThree?.ObserveGeneration(token, document, [unitId], errors));
        };
    }

    public object? BeginCapture(string? currentAcquisitionId) =>
        Practice.BeginAttempt(3, Project, qualifies: true, currentAcquisitionId);

    public void CaptureAccepted(object? token, string cameraId, string acquisitionId) =>
        Practice.AcceptCapture(token, Project, cameraId, acquisitionId);

    public void VerdictShown(string cameraId, string acquisitionId)
    {
        if (!_disposed && Practice.IsTask(2, 3)) Practice.ObserveCapture(Project, cameraId, acquisitionId, displayedVerdict: true);
    }

    public Action<string, string, bool?>? BeginFaultToggle()
    {
        if (!Practice.IsFaultTask(4)) return null;
        var document = Project;
        var token = Practice.TaskToken;
        return (kind, channel, forcedValue) =>
        {
            if (Practice.AcceptsTask(token, document) && ReferenceEquals(document, Project) && Enum.TryParse<SimulationFaultKind>(kind, out var faultKind))
                Practice.ObserveLevelThree(Practice.LevelThreeTask?.ObserveQuickMode(token, document, faultKind, channel, forcedValue));
        };
    }

    public Action<int>? BeginFaultClearAll()
    {
        if (!Practice.IsFaultTask(7) || _host.RunState.Snapshot?.RuntimeGeneration is not { } generation) return null;
        var document = Project;
        var token = Practice.TaskToken;
        return pending =>
        {
            if (Practice.AcceptsTask(token, document) && ReferenceEquals(document, Project)
                && _host.RunState.Snapshot is { } snapshot && snapshot.RuntimeGeneration == generation)
                Practice.ObserveLevelThree(Practice.LevelThreeTask?.ObserveQuickClearAll(token, document, pending, snapshot.GetFaults()));
        };
    }

    public Action<string, SequenceExecutionError>? BeginAlarmNavigation()
    {
        if (!Practice.IsFaultTask(6) || Practice.GradedRunId is not { } runId) return null;
        var document = Project;
        var token = Practice.TaskToken;
        return (projectId, error) =>
        {
            if (!Practice.AcceptsTask(token, document) || !ReferenceEquals(document, Project)
                || _context.ActiveRunId is not null || _context.LastTerminalRun?.RunId != runId
                || _host.RunState.Snapshot is not { } snapshot) return;
            var selected = _context.SelectedStep;
            Practice.ObserveLevelThree(Practice.LevelThreeTask?.ObserveAlarmListNavigation(token, document, Practice.LevelThreeFault, runId,
                snapshot.RuntimeGeneration, projectId, error, selected is not null, selected?.UnitId, selected?.SequenceId, selected?.StepId));
        };
    }

    private void OnLessonChanged(object? sender, PropertyChangedEventArgs args)
    {
        // 접기처럼 이름이 있는 변경은 패널 바인딩이 직접 받는다.
        if (string.IsNullOrEmpty(args.PropertyName)) RaiseAllPropertiesChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LevelOne.PropertyChanged -= OnLessonChanged;
        Practice.PropertyChanged -= OnLessonChanged;
        if (_context.ExternalInspection is { } external) external.PropertyChanged -= OnLessonChanged;
        LevelOne.TaskPrepared -= PrepareLevelOne;
        Practice.TaskPrepared -= PreparePractice;
        LevelOne.End();
        Practice.End();
    }

    private sealed class ExampleCopy(StudioLessons owner, object attempt) : IStudioLessonExampleCopy
    {
        public void Opening(string path) => owner.LevelOne.ExpectCopyOpen(attempt, path);
        public void Complete(bool copied) => owner.LevelOne.CompleteCopy(attempt, owner.Project, owner._host.CurrentProjectPath, copied);
    }

    private sealed class LessonRun : IStudioLessonRun
    {
        private readonly StudioLessons _owner;
        private bool _isPlain;
        private readonly object? _levelOne, _practice;
        private readonly object _task;
        private bool _gradeRun;
        private string? _runId;

        internal LessonRun(StudioLessons owner, bool isPlain)
        {
            _owner = owner;
            _levelOne = owner.LevelOne.BeginAttempt(2, owner.Project);
            _practice = owner.Practice.BeginAttempt(4, owner.Project, isPlain);
            _task = owner.Practice.TaskToken;
            _gradeRun = isPlain && owner.Practice.IsGradedRun && (!owner.Practice.IsFaultTask(8) || owner.Practice.LevelThreeReset);
        }

        public void Confirmed(bool isPlainOneCycle, bool asRequested)
        {
            _isPlain = isPlainOneCycle;
            _gradeRun &= asRequested && isPlainOneCycle;
        }

        public void Started(string? runId)
        {
            _runId = runId;
            var practice = _owner.Practice;
            if (!practice.IsGradedRun || !practice.AcceptsTask(_task, _owner.Project)) return;
            practice.AcceptGradedRun(_task, _owner.Project, _gradeRun ? runId : null);
            _owner.RunRecorded();
        }

        public void Finished(bool completed)
        {
            if (!_isPlain || (_levelOne is null && _practice is null) || _owner._disposed) return;
            _owner.LevelOne.CompleteRun(_levelOne, _owner.Project, completed);
            _owner.Practice.AcceptCompletedRun(_practice, _owner.Project, _runId, completed);
            _owner.RunRecorded();
        }
    }
}
