namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the camera-workspace side effects of an image-source application result.
/// Draft state, path validation, and camera mutation remain in the editor.
/// </summary>
internal sealed class CameraImageSourceApplicationWorkflow
{
    private readonly Action _markProjectChanged;
    private readonly Action<string> _setStatus;
    private readonly Action<string, string> _log;
    private readonly Action _refreshVisionEvidence;
    private readonly Action _notifyCameraCommissioningChanged;
    private readonly Func<string, string> _localize;

    internal CameraImageSourceApplicationWorkflow(
        Action markProjectChanged,
        Action<string> setStatus,
        Action<string, string> log,
        Action refreshVisionEvidence,
        Action notifyCameraCommissioningChanged,
        Func<string, string> localize)
    {
        _markProjectChanged = markProjectChanged ?? throw new ArgumentNullException(nameof(markProjectChanged));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _refreshVisionEvidence = refreshVisionEvidence ?? throw new ArgumentNullException(nameof(refreshVisionEvidence));
        _notifyCameraCommissioningChanged = notifyCameraCommissioningChanged
            ?? throw new ArgumentNullException(nameof(notifyCameraCommissioningChanged));
        _localize = localize ?? throw new ArgumentNullException(nameof(localize));
    }

    internal Action? RecordedSourceChanged { get; set; }

    internal void Apply(CameraImageSourceApplicationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.IsApplied || string.IsNullOrWhiteSpace(result.CameraId))
        {
            _setStatus(_localize("Camera.SourceMustBeProjectOwned"));
            _log("Camera", $"Image source selection rejected · {result.Detail}");
            return;
        }

        // 정의 변경 경로(TryApplyDefinitionChange)는 실행 취소 기록만 남기고 저장 안 한 변경 표시는 갱신하지 않으므로
        // DefinitionChangeRecorded여도 프로젝트 변경을 알려야 HasUnsavedChanges가 true가 된다.
        if (result.DefinitionChangeRecorded && RecordedSourceChanged is { } recorded) recorded();
        else _markProjectChanged();
        _setStatus(_localize("Camera.SourceAppliedSave"));
        _log("Camera", $"Image source applied · {result.CameraId} · {result.Detail}");
        _refreshVisionEvidence();
        _notifyCameraCommissioningChanged();
    }
}
