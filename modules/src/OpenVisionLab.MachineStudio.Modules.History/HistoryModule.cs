using System.Windows;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.View.Diagnostics;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.History;

/// <summary>실행 기록 분석 모듈. 없으면 결과 화면에 이번 세션의 제품 판정과 촬영 이미지만 있다.</summary>
public sealed class HistoryModule : IMachineModule
{
    public string Id => "openvisionlab.history";
    public string DisplayNameKey => "Module.History.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IHistoryShellModule>(new Shell());
        registry.Add<IShellViews>(new Views());
    }

    private sealed class Views : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => slot switch
        {
            "results.history" => new RunHistoryView(),
            "simulation.condition-history" => new RunExecutionConditionRecordsView { ShowRunPicker = true },
            _ => null
        };
    }

    private sealed class Shell : IHistoryShellModule
    {
        public RunHistoryFactory Factory(MainViewModel main) => (store, project, canApply, dispatch, inspections, report, open, canOpen) =>
            new RunAnalysisViewModel(store, project, canApply, main.ApplyHistoricalRecipeDraftAsync, dispatch, inspections, report, open, canOpen);

        public void Connect(MainViewModel main)
        {
            var history = (RunAnalysisViewModel)main.RunHistory;
            history.CanStartRerun = () => main.CanEditExecutionConditions && main.CanNavigateSequenceUnits
                && !main.HasPendingPropertyInput && !main.SequenceEditor.HasPendingStepDraft;
            // [다시 시험·비교…]: 새 이미지 · 저장 이미지 재실행은 지금 설정으로 그 실행의 투입 수만큼 실행한다(확인 창은 평소 실행과 같다).
            history.RunAgain = feed => main.RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false, feedCountOverride: feed);
            history.ShowRetestResults = () =>
            {
                if (main.Navigation.OpenResultsWorkspaceCommand.CanExecute(null))
                    main.Navigation.OpenResultsWorkspaceCommand.Execute(null);
            };
            history.RunWithRecordedConditions = (feed, conditions) => main.RunByQuantityAsync(SimulationRunQuantity.AsConfigured,
                timeLimit: null, recordTiming: false, feedCountOverride: feed, conditionSource: ExecutionConditionSource.Record, recordedExecutionConditions: conditions,
                onStarted: history.CaptureRetest());
            // 저장 이미지 재실행: 레시피는 그대로 두고 이번 실행의 런타임 카메라 입력만 재생 세트로 바꾼다.
            history.RunReplay = (feed, replay) => main.RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false, feedCountOverride: feed, replay: replay, onStarted: history.CaptureRetest());
            history.RunSampleOrder = input => main.RunByQuantityAsync(SimulationRunQuantity.AsConfigured,
                timeLimit: null, recordTiming: false, feedCountOverride: input.FeedCount, replay: input, onStarted: history.CaptureRetest());
            history.LocateExecutionCondition = main.LocateRecordedExecutionCondition;
            history.ProjectPath = () => main.CurrentProjectPath;
            history.ConnectRecordNavigation(main.Navigation.OpenFaultConditionTestCommand, main.Navigation.ReturnFromResultsCommand);
            history.OpenStep = main.NavigateVerificationStep;
            history.OpenResponseTimeout = main.TryOpenCameraIntegrationSettings;
            history.RevisionText = () => main.ProjectRevisionText;
        }
    }
}
