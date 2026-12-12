using System.ComponentModel;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 검사 연동 모듈의 첫 연동 체험 안내 · 외부 검사 과제와의 창구. 모듈이 없으면 안내 카드도 과제도 없다.
public sealed partial class MainViewModel
{
    internal IStudioInspectionTrials? InspectionTrials => InspectionLink?.Trials;

    /// <summary>안내 카드의 화면 모델. 제목 줄 · 도움말 메뉴가 다시 열기 명령을 이름으로 묶는다.</summary>
    public object? FirstUseGuide => InspectionTrials?.Guide;

    /// <summary>결과 화면이 채운다. 실행 기록의 증거 탭 하나를 앞에 보이고, 실제로 보였으면 참을 돌려준다.</summary>
    internal Func<RunEvidenceTab, bool>? ShowRunEvidenceTab { get; set; }

    private bool NeedsTrialEditing => !IsDesignMode && InspectionTrials?.PendingEdit is not null;

    private void ObserveInspectionTrials()
    {
        if (InspectionTrials is not { } trials) return;
        PropertyChanged += (_, _) => trials.RequestRefresh();
        RunHistory.Runs.CollectionChanged += (_, _) => trials.RequestRefresh();
        Navigation.PropertyChanged += (_, _) => trials.RequestRefresh();
        trials.Lesson.PropertyChanged += OnExternalLessonChanged;
        RunHistory.ReadInspectionRequests = trials.ReadRequests;
        _camera.ProjectImageSourceApplied += trials.ImageApplied;
    }

    private void StopInspectionTrials()
    {
        if (InspectionTrials is not { } trials) return;
        _camera.ProjectImageSourceApplied -= trials.ImageApplied;
        RunHistory.ReadInspectionRequests = null;
        trials.EndLesson();
        trials.Lesson.PropertyChanged -= OnExternalLessonChanged;
    }

    private void OnExternalLessonChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName)) OnPropertyChanged(nameof(IsLessonVisible));
    }

    private System.Threading.Channels.ChannelReader<MachineRunRecord> TagTrialRuns(System.Threading.Channels.ChannelReader<MachineRunRecord> source)
    {
        if (InspectionTrials is not { } trials) return source;
        var tagged = System.Threading.Channels.Channel.CreateUnbounded<MachineRunRecord>();
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var record in source.ReadAllAsync().ConfigureAwait(false))
                    await tagged.Writer.WriteAsync(trials.Tag(record)).ConfigureAwait(false);
            }
            finally { tagged.Writer.Complete(); }
        });
        return tagged.Reader;
    }

    private sealed class StudioTrialContext(MainViewModel main) : IStudioTrialContext
    {
        public bool IsStartScreenVisible => main.IsStartupChoiceVisible;
        public string? CurrentUnitId => main.ResolveLessonUnitId();
        public long ProjectRevision => main._projectLifecycle.Revision;
        public bool IsEditLocked => main.IsEditLockedByRun;
        public void NotifyEditLocked() => main.ShowEditLockedHint();
        public IReadOnlyList<MachineRunRecord> RunRecords => main.RunHistory.Runs.Select(run => run.Record).ToArray();
        public bool HasCameraInput => main.Camera.HasSelectedCameraInput || main.Camera.HasCurrentNumericalInput;
        public bool IsInspectionScreen => main.Navigation.IsInspectionWorkspace;
        public bool IsSimulationScreen => main.Navigation.IsSimulationOverviewWorkspace;
        public void ShowSimulation() => main.Navigation.OpenSimulationOverviewWorkspaceCommand.Execute(null);

        public void ShowInspection(bool openStatus)
        {
            if (openStatus) main.Navigation.OpenInspectionStatusCommand.Execute(null);
            else main.Navigation.IsInspectionWorkspace = true;
        }

        public bool ShowComparison(MachineProjectDocument project, string projectPath, string baselineRunId, string selectedRunId)
        {
            var history = main.RunHistory;
            return main.Navigation.OpenResultsWorkspaceCommand.CanExecute(null)
                && history.TrySelectComparison(project, projectPath, baselineRunId, selectedRunId)
                && ShowResults(RunEvidenceTab.Comparison)
                && history.HasComparison && history.Selected?.Record.Id == selectedRunId && history.ComparedRun?.Record.Id == baselineRunId;
        }

        public bool ShowRequests(string runId)
        {
            if (main.RunHistory.Runs.FirstOrDefault(run => run.Record.Id == runId) is not { } entry
                || !main.Navigation.OpenResultsWorkspaceCommand.CanExecute(null)) return false;
            main.RunHistory.Selected = entry;
            return ShowResults(RunEvidenceTab.Inspections) && main.RunHistory.Selected?.Record.Id == runId;
        }

        private bool ShowResults(RunEvidenceTab tab)
        {
            main.Navigation.OpenResultsWorkspaceCommand.Execute(null);
            return main.Navigation.IsResultsWorkspace && main.ShowRunEvidenceTab?.Invoke(tab) == true;
        }

        public bool EditInspection(Action change)
        {
            if (!main._layoutAuthoring.TryApplyDefinitionChange(change)) return false;
            main.MarkProjectChanged();
            main.RefreshDefinitionPresentation(null);
            return true;
        }

        public bool RunOneCycle(FirstUseAttemptRecord attempt)
        {
            if (!main.RunOneCycleCommand.CanExecute(attempt)) return false;
            ShowSimulation();
            main.RunOneCycleCommand.Execute(attempt);
            return true;
        }

        public bool IsDesignMode => main.IsDesignMode;
        public bool CanReset => main.ResetCommand.CanExecute(null);
        public void Reset() => main.ResetCommand.Execute(null);
        public bool CanReturnToEditing => main.CanReturnToEditingForTrial;
        public void ReturnToEditing() => main.ReturnToEditingForTrial();

        public void ShowProjectState()
        {
            if (main.OpenProjectStateCommand.CanExecute(null)) main.OpenProjectStateCommand.Execute(null);
        }
    }
}

/// <summary>실행 기록의 증거 탭.</summary>
internal enum RunEvidenceTab { Inspections, Comparison }
