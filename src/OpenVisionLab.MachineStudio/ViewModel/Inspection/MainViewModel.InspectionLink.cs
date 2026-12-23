using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 검사 연동 모듈(1-f)과의 창구. 모듈이 없으면 모든 카메라가 내장 판정으로 동작한다.
public sealed partial class MainViewModel
{
    /// <summary>외부 검사 연동. 모듈이 없으면 null이고 연동 메뉴 · 설정 · 요청 화면도 없다.</summary>
    public IStudioInspectionLink? InspectionLink { get; private set; }

    /// <summary>연동 화면 모델. 화면이 이름으로 묶는다.</summary>
    public object? Integration => InspectionLink?.Screen;

    public bool HasInspectionLink => InspectionLink is not null;

    private ICommand? _inspectAgainCommand;
    public ICommand InspectAgainCommand => _inspectAgainCommand ??= new RelayCommand(_ =>
        InspectionLink?.InspectAgain(Camera.Frames.InspectionInput),
        _ => InspectionLink?.CanInspectAgain(Camera.Frames.InspectionInput) == true);

    /// <summary>검사 연동 모듈이 올라왔는지(셸 인스턴스 없이 묻는 곳: 판정 방식 선택지 · 화면 이동).</summary>
    internal static bool InspectionLinkAvailable => MachineModules.Current.GetAll<IStudioInspectionLinkContribution>().Count > 0;

    internal bool WaitsForExternalInspection => InspectionLink is { WaitsForResult: true };

    internal string? ActiveRunId => ((ISimulationRunRecordSource)_simulationSession.Engine).ActiveRunId;

    internal string? LatestRunId => ActiveRunId ?? RunHistory?.LatestSessionRunId;

    /// <summary>비전 설정 화면이 채운다(장면 화면이 필요하다).</summary>
    internal Action? ShowLatencyExample { get; set; }

    internal IStudioInspectionContext InspectionContext { get; private set; } = null!;

    private void CreateInspectionLink(string? settingsPath)
    {
        InspectionContext = new StudioInspectionContext(this, settingsPath);
        InspectionLink = MachineModules.Current.GetAll<IStudioInspectionLinkContribution>().FirstOrDefault()
            ?.Create(StudioHost, InspectionContext);
        if (InspectionLink is not { } link) return;
        link.Changed += OnInspectionLinkChanged;
        FaultManager.VisionConditions.Changed += (_, _) => link.Refresh(StudioInspectionRefresh.Conditions);
    }

    private void OnInspectionLinkChanged(bool isRequestChanged)
    {
        if (_disposed) return;
        _runTools?.RefreshDiagnostics();
        UpdateResponseWaitTimer();
        if (isRequestChanged) _camera.RefreshLiveVerdict();
    }

    private Task<bool> PrepareExternalInspectionAsync(CancellationToken cancellationToken) =>
        InspectionLink?.PrepareAsync(cancellationToken) ?? Task.FromResult(false);

    private async Task<SimulationCommandResult?> QualifyAutomaticStartAsync(
        Func<CancellationToken, Task<SimulationCommandResult>> submitStart, CancellationToken cancellationToken)
    {
        var document = CurrentProject;
        var revision = _projectLifecycle.Revision;
        var path = CurrentProjectPath;
        var provider = MachineModules.Current.Get<IStudioLineStartQualification>();
        if (provider is null || document.ExtensionData?.GetValueOrDefault(IStudioLineStartQualification.ProjectMarker).ValueKind != JsonValueKind.True)
        {
            StatusMessage = OpenVisionLanguageService.T("Shell.Status.LineQualificationUnavailable");
            return null;
        }

        if (path is null || HasUnsavedChanges)
        {
            StatusMessage = OpenVisionLanguageService.T("Shell.Status.LineQualificationSave");
            return null;
        }

        SimulationCommandResult? result = null;
        StatusMessage = OpenVisionLanguageService.T("Shell.Status.LineQualificationChecking");
        try
        {
            string loaded = new ProjectDocumentStore().SerializeForSaveEvidence(document);
            var report = await provider.StartAsync(path, loaded, token => _mainWpfInteractionHost.DispatchOnUiThreadAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                if (_disposed || _simulationSession.IsShutdownRequested || !ReferenceEquals(document, CurrentProject)
                    || revision != _projectLifecycle.Revision || path != CurrentProjectPath || HasUnsavedChanges)
                    throw new InvalidOperationException("The selected recipe changed during qualification.");

                result = await submitStart(token);
            }), cancellationToken);
            if (result is { IsAccepted: true }) return result;
            if (report is not null) _runtimeObservabilityJournal.Log("Vision", $"Reference-part qualification held · {report}");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ProjectDocumentLoadException or InvalidOperationException or ArgumentException)
        {
            _runtimeObservabilityJournal.Log("Vision", $"Reference-part qualification held · {exception.Message}");
        }

        StatusMessage = OpenVisionLanguageService.T("Shell.Status.LineQualificationHeld");
        return result;
    }

    // 레시피가 외부 검사를 요구하면 시작 조건을 확인한다. 연동이 없으면 실행을 막고 카메라 판정을 바꾸도록 알린다.
    private AuthoredAutomaticStart? ReadAuthoredAutomaticStart()
    {
        if (SimulationRunControlAdmissionPolicy.FindAuthoredExternalRequirement(CurrentProject) is not { } requirement) return null;
        var readiness = InspectionLink?.CheckReadiness(requirement.SequenceId, requirement.StepId, requirement.CameraId,
                requirement.Provider == CameraInspectionProvider.External3D, requirement.Supported)
            ?? new(false, string.Empty, OpenVisionLanguageService.T("RunCheck.InspectionUnavailable"));
        return new(_projectLifecycle.SessionId, _projectLifecycle.Revision, requirement, readiness.IsFileDrop, readiness.Directory, readiness.BlockReason);
    }

    private (InspectionResponseMode? Mode, SequenceExecutionErrorCode? Error) CaptureWaitInput()
    {
        // 실행 기록 Faults에는 코드가 없어 엔진 스냅샷의 실패 시퀀스를 먼저 보고, 없으면 알람 띠가 읽는 마지막 시퀀스 오류를 쓴다.
        var error = _simulationSession.Engine.CurrentSnapshot.Sequences.FirstOrDefault(sequence =>
                sequence.Status == SequenceExecutionStatus.Faulted && sequence.LastError is not null)?.LastError
            ?? (RuntimeDebugger.LastSequenceError is { } location && location.ProjectId == CurrentProject.Id ? location.Error : null);
        return (_visionConditionsAtRunStart?.Mode, error?.Code);
    }

    private MachineRunRecord WithInspectionWaits(MachineRunRecord record)
    {
        if (InspectionLink is not { } link) return record;
        try
        {
            var input = CaptureWaitInput();
            return link.AttachWaits(record, input.Mode, input.Error);
        }
        catch (Exception exception)
        {
            _runtimeObservabilityJournal.Log("RunHistory", $"InspectionWaits skipped · {exception.Message}");
            return record;
        }
    }

    private void DisposeInspectionLink()
    {
        if (InspectionLink is not { } link) return;
        link.Changed -= OnInspectionLinkChanged;
        link.Dispose();
    }

    private sealed class StudioInspectionContext(MainViewModel main, string? settingsPath) : IStudioInspectionContext
    {
        // 팔레트 카드 식별은 PickLineForm · LineFormCatalog와 같은 Spec.Name을 쓴다.
        private const string TwoDCameraCardName = "2D 에어리어 카메라";

        public Assembly ApplicationAssembly => typeof(BuildIdentity).Assembly;
        public StudioBuildInfo Build => new(BuildIdentity.Current, BuildIdentity.Compact, BuildIdentity.SourceCommit, BuildIdentity.SourceState, BuildIdentity.IsExactCommit);
        public string? SettingsPath => settingsPath;
        public IStudioResponseConditions Conditions => main.FaultManager.VisionConditions;
        public Task DispatchAsync(Func<Task> action) => main._mainWpfInteractionHost.DispatchOnUiThreadAsync(action);
        public Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command, CancellationToken cancellationToken) =>
            main._simulationSession.Engine.EnqueueCommandAsync(command, cancellationToken);
        public Task AbortSequenceAsync() => main._simulationSession.RunControl.AbortSequenceAsync();
        public bool IsShutdownRequested => main._disposed || main._simulationSession.IsShutdownRequested;
        public string? ActiveRunId => main.ActiveRunId;
        public string? LatestRunId => main.LatestRunId;

        // 기록 ID · 스텝 ID 대신 화면 공통 실행 번호(보관 기록 순번, 진행 중은 +1)와 "#번호 스텝 이름"(사용자 지시 2026-12-03).
        public string? RunNumberText(string runId) => runId == main.ActiveRunId
            ? "#" + (main.RunHistory?.ActiveRunNumber ?? 1).ToString(CultureInfo.CurrentCulture)
            : main.RunHistory?.RunNumber(runId) is { } number ? "#" + number.ToString(CultureInfo.CurrentCulture) : null;
        public string? StepLabel(string stepId) =>
            main.CurrentProject.Sequences.FirstOrDefault(sequence => sequence.Steps.Any(step => step.Id == stepId)) is { } owner ? ScreenNames.Step(owner, stepId) : null;
        public string CaptureName(string? acquisitionId) => ScreenNames.Capture(acquisitionId);

        public string? SelectedCameraId { get => main._camera.SelectedCameraId; set => main._camera.SelectedCameraId = value; }
        public string SelectedCameraRecipe { get => main._camera.SelectedCameraRecipe ?? string.Empty; set => main._camera.SelectedCameraRecipe = value; }
        public DeviceDefinition? SelectedCamera => main._camera.SelectedVirtualCamera;
        public DeviceDefinition? RuntimeCamera => main._runtimeProjectionCoordinator is null ? null : main.CurrentCameraDefinition;
        public VirtualCameraSnapshot? SelectedCameraState => main._runtimeProjectionCoordinator?.CurrentProjection.CurrentCamera;
        public CameraCaptureSelection? DisplayedCapture => main._camera.Frames.InspectionInput;
        public bool IsCapturePinned => main._camera.Frames.IsPinned;

        public async Task<VirtualCameraExternalSource> AcquireSourceAsync(string cameraId, string recipe, CancellationToken cancellationToken)
        {
            var camera = main.CurrentProject.Devices.First(device => device.Id == cameraId).Camera!;
            var source = camera.SingleImageSource!;
            var snapshot = main._simulationSession.Engine.CurrentSnapshot;
            var frame = await main._camera.AcquireFrameAsync(new VirtualCameraInspectionRequest(main.CurrentProjectPath!, cameraId, recipe,
                snapshot.Cameras.First(item => item.Id == cameraId).AcquisitionOrdinal, camera.PlaceholderDecision,
                source.SourceRelativePath, source.Width, source.Height, source.PixelFormat, snapshot.TickIndex, snapshot.SimulationTime,
                main.CurrentProject.Simulation.Seed, snapshot.Axes.ToDictionary(axis => axis.Id, axis => axis.Position, StringComparer.Ordinal)),
                cancellationToken).ConfigureAwait(true);
            return new(frame.SourceRelativePath, frame.ContentSha256, frame.ContentLength, frame.Width, frame.Height, frame.PixelFormat);
        }

        public bool IsSelectedCameraBuiltIn => main.HasCameraDevice && main._camera.CaptureEditor.SavedProviderIsBuiltIn;
        public void NotifyBuiltInJudgement() => main.ShowToast(OpenVisionLanguageService.T("Vision.BuiltInRequestNotice"),
            OpenVisionLanguageService.T("Vision.ExternalTwoD"), () => main._camera.CaptureEditor.UseExternalTwoDCommand.Execute(null));
        public string? TimedOutCameraId => main.RuntimeDebugger?.LastSequenceError is { Error.Code: SequenceExecutionErrorCode.VisionResultTimedOut } location
            && location.ProjectId == main.CurrentProject.Id ? location.TargetId : null;
        public void OpenCameraSettings(string cameraId) => main.OpenCameraIntegrationSettings(cameraId);
        public void ShowConnectionSettings() => main.Navigation.OpenInspectionConnectionTabCommand.Execute(null);
        public void ShowLatencyExample() => main.ShowLatencyExample?.Invoke();
        public void SaveProject() { if (main.SaveProjectCommand.CanExecute(null)) main.SaveProjectCommand.Execute(null); }
        public string RecipeTitle => main.RecipeIdentityText;
        public StudioCameraAvailability CameraAvailability => main.HasCameraDevice ? StudioCameraAvailability.Present
            : main.IsSceneEditable && !main.IsEditLockedByRun ? StudioCameraAvailability.MissingCanAdd
            : StudioCameraAvailability.MissingEditLocked;

        public bool AddTwoDCamera()
        {
            if (main.EquipmentPaletteCardGroups.SelectMany(group => group.Cards).FirstOrDefault(card => card.Spec.Name == TwoDCameraCardName) is not { } camera) return false;
            var wasEquipmentWorkspace = main.Navigation.IsEquipmentWorkspace;
            if (!wasEquipmentWorkspace) main.Navigation.IsEquipmentWorkspace = true;
            if (main.AddEquipmentPaletteCardCommand.CanExecute(camera)) main.AddEquipmentPaletteCardCommand.Execute(camera);
            if (main.HasCameraDevice) return true;
            // 실패하면 이 시도로 바꾼 작업공간 전환을 되돌린다.
            if (!wasEquipmentWorkspace) main.Navigation.IsEquipmentWorkspace = false;
            return false;
        }

        public IStudioTrialContext Trials { get; } = new StudioTrialContext(main);
        public void Log(string category, string message) => main._runtimeObservabilityJournal.Log(category, message);
    }
}
