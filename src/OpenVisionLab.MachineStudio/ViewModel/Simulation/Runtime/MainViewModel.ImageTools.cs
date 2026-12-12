using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 이미지 세트 모듈(1-g)과의 창구. 모듈이 없으면 메뉴 항목과 본문 화면이 없다.
public sealed partial class MainViewModel
{
    public IStudioImageTools? ImageTools { get; private set; }

    public bool HasImageTools => ImageTools is not null;

    /// <summary>메뉴가 이름으로 묶는 화면 모델. 모듈 본체 형식은 공개가 아니라 바인딩이 그 안의 속성을 찾지 못하므로 여기서 꺼내 준다.</summary>
    public object? ImageSetBatch => ImageTools?.ImageSetBatch;
    public object? LineBuffer => ImageTools?.LineBuffer;

    /// <summary>셸 창이 채운다(촬영 조건 편집 화면이 필요하다).</summary>
    internal Action? ShowCaptureConditionEditor { get; set; }

    private void CreateImageTools() => ImageTools = MachineModules.Current.GetAll<IStudioImageToolsContribution>().FirstOrDefault()
        ?.Create(StudioHost, new StudioImageToolsContext(this));

    private (CameraCaptureSelection?, NumericalCameraInput?, string?) ReadImageSetCapture()
    {
        if (_disposed || _sessionCloseRequested || _isApplyingProject || _camera.SelectedCameraId is not { } cameraId
            || !CurrentProject.Devices.Any(device => device.Id == cameraId && device.Kind == DeviceKind.Camera))
            return (null, null, "ImgBatch.SelectCapture");

        var source = ReadDisplayedCapture(_camera.Frames);
        if (source.Selection is not { } selected) return source;
        if (selected.Key.ProjectId != CurrentProject.Id || selected.Key.CameraId != cameraId
            || !string.Equals(selected.ProjectPath, CurrentProjectPath, StringComparison.OrdinalIgnoreCase)
            || selected.SessionId != _projectLifecycle.SessionId || selected.DocumentRevision != _projectLifecycle.Revision
            || selected.RuntimeGeneration != _simulationSession.Engine.CurrentSnapshot.RuntimeGeneration
            || (selected.Key.ScopeId.StartsWith("runtime:", StringComparison.Ordinal)
                && selected.Key.ScopeId != $"runtime:{selected.SessionId}:{selected.RuntimeGeneration}"))
            return (null, null, "ImgBatch.SelectCapture");

        return source;
    }

    internal static (CameraCaptureSelection? Selection, NumericalCameraInput? Input, string? ErrorKey) ReadDisplayedCapture(CameraFrameSelectionViewModel frames)
    {
        var state = frames.StateText;
        if (state == OpenVisionLanguageService.T("Camera.FrameLoading")) return (null, null, "Camera.FrameLoading");
        if (frames.InspectionInput is not { } selected) return (null, null, "ImgBatch.SelectCapture");
        if (state == OpenVisionLanguageService.T("Camera.FrameUnsupported")) return (null, null, "ImgBatch.UnsupportedCapture");
        // A failed archive read can restore the previous pin and keep its payload visible. StateText still reports that read failure.
        if (state != OpenVisionLanguageService.T("Camera.FrameRecorded")) return (null, null, "Camera.FrameBytesUnavailable");
        return (selected, frames.NumericalInput, null);
    }

    private bool AddLineLink(string fromId, string toId, int capacity)
    {
        var source = CurrentProject.Stations.Find(station => station.Id == fromId);
        if (IsEditLockedByRun || source is null || fromId == toId || capacity is < 1 or > 100
            || !CurrentProject.Stations.Any(station => station.Id == toId)
            || source.LineBufferLinks?.Any(link => link?.To == toId) == true) return false;
        return _layoutAuthoring.TryApplyDefinitionChange(
            () => (source.LineBufferLinks ??= []).Add(new(toId, capacity)), includeStations: true);
    }

    private bool OpenLineStepDetails(string stationId)
    {
        var unit = CurrentProject.Stations.FirstOrDefault(station => station.Id == stationId)?.Units.FirstOrDefault();
        if (unit is null || !CanNavigateSequenceUnits || !TryResolvePendingPlacementDraft()) return false;

        Navigation.SelectSimulationTab(1);
        if (!Navigation.IsSequenceWorkspace) return false;

        string key = $"unit:{unit.Id}";
        SelectSequenceNavigationItem(key, refreshUnitScope: true);
        if (SelectedSequenceNavigationKey != key || Layout.ActiveUnitId != unit.Id) return false;
        SequenceEditor.SelectedStep = null;
        return true;
    }

    private sealed class StudioImageToolsContext(MainViewModel main) : IStudioImageToolsContext
    {
        public (CameraCaptureSelection? Selection, NumericalCameraInput? Input, string? ErrorKey) ReadDisplayedCapture() => main.ReadImageSetCapture();
        public bool CanAddCaptureCondition => main.MaterialFlowSettings.CaptureConditionEditor?.CanAdd == true;
        public void AddCaptureCondition() => main.ShowCaptureConditionEditor?.Invoke();
        public bool AddStationLink(string fromId, string toId, int capacity) => main.AddLineLink(fromId, toId, capacity);
        public bool OpenStationSteps(string stationId) => main.OpenLineStepDetails(stationId);

        public void OpenEquipment()
        {
            var open = main.Navigation.OpenEquipmentWorkspaceCommand;
            if (open.CanExecute(null)) open.Execute(null);
        }
    }
}
