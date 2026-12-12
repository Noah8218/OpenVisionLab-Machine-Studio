using System.ComponentModel;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 따라 하기 모듈(1-e)에 사용자의 동작을 알리고, 과제를 할 화면으로 옮겨 주는 창구.
public sealed partial class MainViewModel
{
    private ICommand? _scenePickCompletedCommand;

    /// <summary>따라 하기 과제. 모듈이 없으면 null이고 메뉴 항목 · 시작 화면 카드 · 안내 패널도 없다.</summary>
    public IStudioLessons? Lessons { get; private set; }

    public bool HasLessons => Lessons is not null;

    /// <summary>안내 패널이 열려 있으면 참. 패널이 자체 전환 규칙을 가지므로 셸의 자동 편집 복귀 등을 멈춘다.</summary>
    public bool IsLessonVisible => InspectionTrials is { Lesson.IsVisible: true } || Lessons is { IsVisible: true };

    /// <summary>장면에서 선택 없이 부품을 눌렀다(보기 화면).</summary>
    public ICommand ScenePickCompletedCommand => _scenePickCompletedCommand ??= CreateRelayCommand(parameter =>
    {
        if (parameter is LayoutItem item && ReferenceEquals(item, Layout.SelectedItem)) OnLessonScenePick(item.Component);
    });

    private void CreateLessons()
    {
        Lessons = MachineModules.Current.GetAll<IStudioLessonsContribution>().FirstOrDefault()?.Create(StudioHost, new StudioLessonContext(this));
        if (Lessons is null) return;
        Lessons.PropertyChanged += OnLessonsChanged;
        Layout.ScenePickCompleted += OnLessonScenePick;
    }

    private void ObserveLessonActions()
    {
        _layoutAuthoring.ExplicitSequenceGenerated += OnSequenceGeneratedByUser;
        _camera.Frames.PropertyChanged += OnLessonFrameChanged;
        if (Lessons is not { } lessons) return;
        FaultManager.ObserveLessonActions(lessons);
        BeginAlarmListNavigationObservation = () => lessons.BeginAlarmNavigation() is { } observe
            ? location => observe(location.ProjectId, location.Error)
            : null;
        // 레벨 2 과제 3: 장면 촬영 · 샘플 촬영 · 장비 배치 [테스트 촬영](설정대로 촬영)을 모두 받는다. 실제 화면 확인(2026-12-03)에서 시야에
        // 제품을 놓는 센서 단품 확인은 실패했고, 처음 쓰는 사람이 끝낼 수 있는 길은 카메라 [수동 조작] → [테스트 촬영]뿐이었다.
        _camera.CaptureObservationStarting = _ => lessons.BeginCapture(
            _simulationSession.Engine.CurrentSnapshot.Cameras.FirstOrDefault(camera => camera.Id == _camera.SelectedCameraId)?.CurrentAcquisitionId);
        _camera.SceneCaptureAccepted = (token, cameraId, acquisitionId) =>
        {
            lessons.CaptureAccepted(token, cameraId, acquisitionId);
            ShowVerdictToLessons();
        };
    }

    private void DisposeLessons()
    {
        _camera.Frames.PropertyChanged -= OnLessonFrameChanged;
        _camera.CaptureObservationStarting = null;
        _camera.SceneCaptureAccepted = null;
        _layoutAuthoring.ExplicitSequenceGenerated -= OnSequenceGeneratedByUser;
        FaultManager.ObserveLessonActions(null);
        BeginAlarmListNavigationObservation = null;
        if (Lessons is not { } lessons) return;
        Layout.ScenePickCompleted -= OnLessonScenePick;
        lessons.PropertyChanged -= OnLessonsChanged;
        lessons.Dispose();
    }

    private void OnLessonsChanged(object? sender, PropertyChangedEventArgs args) => OnPropertyChanged(nameof(IsLessonVisible));

    private void OnLessonScenePick(OpenVisionLab.Machine.Core.Layouts.LayoutComponentDefinition? picked) =>
        Lessons?.DevicePicked(picked, Layout.SelectedItem?.Component);

    private void OnLessonFrameChanged(object? sender, PropertyChangedEventArgs args) => ShowVerdictToLessons();

    private void ShowVerdictToLessons()
    {
        if (!_disposed && Lessons is { IsVisible: true } lessons &&
            _camera.Frames is { HasInspectableFrame: true, IsDisplayedArchived: false, InspectionInput: { } shown } &&
            // 출처는 보지 않는다: 장비 배치 [테스트 촬영](설정대로 촬영)은 촬영 입력이 없어 CaptureOrigin이 비어 있다. 새 촬영인지는 모듈이 본다.
            shown.Key.ProjectId == CurrentProject.Id && shown.Capture is { Verdict: "OK" or "NG" })
            lessons.VerdictShown(shown.Key.CameraId, shown.Key.AcquisitionId);
    }

    /// <summary>사용자가 시퀀스를 자동 생성하면 시퀀스 화면을 연다. 따라 하기 과제 중이면 화면을 두고 실행 점검 결과만 알린다.</summary>
    private async void OnSequenceGeneratedByUser(string unitId)
    {
        if (Lessons?.BeginSequenceCheck(unitId) is not { } completed)
        {
            bool dragHintShown = _dragHintShown;
            _dragHintShown = true;
            try
            {
                if (Navigation.OpenSequenceEditorCommand.CanExecute(null)) Navigation.OpenSequenceEditorCommand.Execute(null);
            }
            finally { _dragHintShown = dragHintShown; }
            return;
        }
        var document = CurrentProject;
        var revision = _projectLifecycle.Revision;
        try
        {
            var (items, _) = await FindRunStartCheckItemsAsync(strict: true);
            if (_disposed || !ReferenceEquals(document, CurrentProject) || revision != _projectLifecycle.Revision) return;
            completed(items.Count(item => item.Severity == ProjectDocumentDiagnosticSeverity.Error));
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _runtimeObservabilityJournal.Log("Project", $"Lesson run check failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private string? ResolveLessonUnitId()
    {
        var unitId = ResolveLayoutAuthoringUnitId() ?? ResolveActiveEquipmentUnitId();
        if (unitId is not null) return unitId;

        var units = CurrentProject.Stations.SelectMany(station => station.Units).Take(2).ToArray();
        return units.Length == 1 ? units[0].Id : null;
    }

    private sealed class StudioLessonContext(MainViewModel main) : IStudioLessonContext
    {
        private ISimulationRunRecordSource Runs => (ISimulationRunRecordSource)main._simulationSession.Engine;

        public bool IsStartScreenVisible => main.IsStartupChoiceVisible;
        public IStudioRecipeGallery? Gallery => main.RecipeGallery;
        public string? AuthoringUnitId => main.ResolveLayoutAuthoringUnitId();
        public string? CurrentUnitId => main.ResolveLessonUnitId();
        public void ShowUnit(string unitId) => main.Layout.ShowUnit(unitId);

        public void ShowEquipment(bool openInspector)
        {
            main.Navigation.EnterEquipmentAuthoring();
            if (openInspector) main.Navigation.IsInspectorOpen = true;
        }

        public void ShowProcess() => main.Navigation.IsProcessWorkspace = true;
        public void ShowSimulation() => main.Navigation.IsSimulationOverviewWorkspace = true;

        public void EnterEditing()
        {
            if (!main.IsDesignMode && !main.IsRunning && !main.HasActiveSimulationRun) main.IsDesignMode = true;
        }

        public void SelectDevice(string componentId) => main.Layout.Select(componentId, singleDevice: true);

        public void SelectCamera(string cameraId)
        {
            main._camera.SelectedCameraId = cameraId;
            if (main.Layout.Items.FirstOrDefault(item => item.Component?.BehaviorBindingId == cameraId) is not { } camera) return;
            main.Layout.Select(camera.Id, singleDevice: true);
            main.Navigation.IsInspectorOpen = true;
        }

        public bool IsObservingSimulation => main.Navigation.IsSimulationOverviewWorkspace && !main.IsSceneEditable;
        public string? ActiveRunId => Runs.ActiveRunId;
        public SimulationRunTerminal? LastTerminalRun => Runs.LastTerminalRun;
        public MachineRunRecord? FindRun(string runId) =>
            main.RunHistory.Runs.FirstOrDefault(entry => entry.Record.Id == runId && entry.Record.RecipeId == main.CurrentProject.Id)?.Record;
        public StudioSequenceLocation? SelectedStep => main.Navigation.IsSequenceWorkspace
            ? new(main.SequenceEditor.SelectedSequence?.UnitId, main.SequenceEditor.SelectedSequence?.Id, main.SequenceEditor.SelectedStep?.Id)
            : null;
        public IStudioLesson? ExternalInspection => main.InspectionTrials?.Lesson;
        public bool StartExternalInspection() => main.InspectionTrials?.StartLesson() == true;
    }
}
