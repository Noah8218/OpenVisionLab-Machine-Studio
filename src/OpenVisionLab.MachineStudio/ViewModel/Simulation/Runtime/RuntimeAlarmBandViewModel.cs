using OpenVisionLab.Machine.Extensibility;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 실행이 알람으로 끝났을 때의 한 줄 제목. 시뮬레이션 요약 카드와 상태 줄 문제 목록이 쓴다.
/// 원인 줄 · 고칠 단추가 있는 알람 띠는 진단 모듈의 파생 형식이 더한다.
/// </summary>
public class RuntimeAlarmBandViewModel : ViewModelBase
{
    private static readonly RelayCommand Unavailable = new(_ => { }, _ => false);
    private protected readonly RuntimeDebuggerViewModel _debugger;
    private protected readonly Func<MachineProjectDocument> _getProject;
    private bool _isVisible;
    private string _titleText = string.Empty;
    private bool _canGoToCause;

    public RuntimeAlarmBandViewModel(RuntimeDebuggerViewModel debugger, Func<MachineProjectDocument> getProject)
    {
        _debugger = debugger ?? throw new ArgumentNullException(nameof(debugger));
        _getProject = getProject ?? throw new ArgumentNullException(nameof(getProject));
        // VM 수명이 앱 전체라 구독 해제는 두지 않는다.
        _debugger.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(RuntimeDebuggerViewModel.LastSequenceError) or nameof(RuntimeDebuggerViewModel.CylinderStop)) OnAlarmChanged();
        };
    }

    public bool IsVisible { get => _isVisible; private protected set { if (SetProperty(ref _isVisible, value)) OnVisibleChanged(); } }
    public string TitleText { get => _titleText; private protected set => SetProperty(ref _titleText, value); }
    public bool CanGoToCause { get => _canGoToCause; private protected set => SetProperty(ref _canGoToCause, value); }
    /// <summary>작업면 위 알람 띠가 자리를 차지하는지. 띠는 모듈 화면이다.</summary>
    public virtual bool ShowAlarmOrRecovery => false;
    public virtual ICommand GoToCauseCommand => Unavailable;

    private protected virtual void OnVisibleChanged() { }
    private protected virtual void OnAlarmChanged() => Refresh();
    internal virtual void RefreshEditState() => Refresh();
    internal virtual void RefreshResetAvailability() { }
    internal virtual void ShowInternalError(RunCheckItem item) { }
    internal virtual void ClearInternalError() { }

    internal virtual void Refresh()
    {
        var project = _getProject();
        var location = _debugger.LastSequenceError is { } last && last.ProjectId == project.Id ? last : null;
        TitleText = location is null ? string.Empty : Title(BuildStepLabel(project, location.Error.SequenceId, location.Error.StepId), AlarmMessage(project, location.Error));
        IsVisible = location is not null;
    }

    internal static string Title(string? stepLabel, string message) => stepLabel is null
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandTitleNoStep"), message)
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Alarm.BandTitle"), stepLabel, message);

    // R5H3: 외부 검사 알람이고 실행 시작 때 "검사 중 연결 끊김" 응답 모드가 켜져 있었으면 알람 이름을 "연결 끊김 (검사 중)", 처음부터 연결 안 됨이면 "(요청 전송 실패)"로 보인다. 알람 코드 · 오류는 그대로.
    internal static string? DisconnectAlarmName(SequenceExecutionErrorCode code, VisionConditionsSnapshot? start)
    {
        if (start is null || !IsExternalInspectionCode(code)) return null;
        if (start.Mode == InspectionResponseMode.DisconnectDuringInspection) return OpenVisionLanguageService.T("Alarm.Name.DisconnectDuring");
        return start.NeverConnected ? OpenVisionLanguageService.T("Alarm.Name.DisconnectSendFailed") : null;
    }

    // 외부 검사 오류 3종(처리 오류 · 요청 거부 · 응답 제한 초과)에 해당하는 엔진 알람 코드. 알람 띠와 검증 TC의 [원인 수정 →]이 같은 집합을 쓴다.
    internal static bool IsExternalInspectionCode(SequenceExecutionErrorCode code) =>
        code is SequenceExecutionErrorCode.CameraTriggerFailed or SequenceExecutionErrorCode.VisionResultFaulted or SequenceExecutionErrorCode.VisionResultTimedOut;

    // 검증 결과는 Core 계층이라 코드를 enum 이름 문자열로 싣는다. 없거나(옛 결과) 모르는 이름이면 false.
    internal static bool IsExternalInspectionCode(string? codeName) =>
        Enum.TryParse<SequenceExecutionErrorCode>(codeName, out var code) && IsExternalInspectionCode(code);

    /// <summary>
    /// 알람 띠 제목의 결론(엔진 영어 원문 대신). 대기 스텝 시간 초과는 기다린 상태와 제한 시간, 그 밖의 알람은 종류별 한 줄.
    /// 예: "5초 안에 감지되지 않음", "트리거 입력 외부 트리거 신호가 10초 안에 ON 되지 않음", "축이 움직이지 않음".
    /// </summary>
    internal static string AlarmMessage(MachineProjectDocument project, SequenceExecutionError error)
    {
        var step = project.Sequences.FirstOrDefault(item => item.Id == error.SequenceId)?.Steps.FirstOrDefault(item => item.Id == error.StepId);
        double? limitMs = error.LimitMilliseconds ?? (step is { TimeoutMs: > 0 } ? step.TimeoutMs : null);
        string Seconds(double milliseconds) => (milliseconds / 1000d).ToString("0.###", CultureInfo.CurrentCulture);
        string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
        switch (error.Code)
        {
            case SequenceExecutionErrorCode.StepTimedOut when step is { Action: SequenceStepAction.WaitSignal } wait && limitMs is { } waitLimit:
                var on = WaitsOn(wait);
                if (project.Devices.Any(device => device.Sensor?.OutputChannelId == wait.TargetId))
                    return F(on ? "Alarm.Msg.SensorOnTimeout" : "Alarm.Msg.SensorOffTimeout", Seconds(waitLimit));
                // 역할 실습 R2(두 로봇, 2026-12-06): 화면 태그("RB-02.gripped") 대신 스텝 표와 같은 신호 이름(ScreenNames.Signal).
                return F("Alarm.Msg.SignalTimeout", Seconds(waitLimit), ScreenNames.Signal(project, wait.TargetId),
                    OpenVisionLanguageService.T(on ? "Shell.SignalOn" : "Shell.SignalOff"));
            case SequenceExecutionErrorCode.StepTimedOut:
                return limitMs is { } stepLimit ? F("Alarm.Msg.StepTimeout", Seconds(stepLimit)) : OpenVisionLanguageService.T("Alarm.Msg.StepTimeoutNoLimit");
            case SequenceExecutionErrorCode.TriggerInputTimedOut:
                var triggerId = project.Devices.FirstOrDefault(device => device.Id == step?.TargetId)?.Camera?.TriggerInputChannelId;
                return F("Alarm.Msg.TriggerTimeout", string.IsNullOrEmpty(triggerId) ? OpenVisionLanguageService.T("ScreenName.UnknownDevice") : ScreenNames.Signal(project, triggerId),
                    Seconds(error.LimitMilliseconds ?? 10000));
            case SequenceExecutionErrorCode.AxisMoveFailed: return OpenVisionLanguageService.T("Alarm.Msg.AxisMoveFailed");
            case SequenceExecutionErrorCode.AxisFaulted: return OpenVisionLanguageService.T("Alarm.Msg.AxisFaulted");
            case SequenceExecutionErrorCode.AxisStateReadFailed: return OpenVisionLanguageService.T("Alarm.Msg.AxisStateReadFailed");
            case SequenceExecutionErrorCode.VisionResultTimedOut:
                return limitMs is { } visionLimit ? F("Alarm.Msg.VisionTimeout", Seconds(visionLimit)) : OpenVisionLanguageService.T("Alarm.Msg.VisionTimeoutNoLimit");
            case SequenceExecutionErrorCode.VisionResultFaulted: return OpenVisionLanguageService.T("Alarm.Msg.VisionFaulted");
            case SequenceExecutionErrorCode.VisionResultNotTriggered: return OpenVisionLanguageService.T("Alarm.Msg.VisionNotTriggered");
            case SequenceExecutionErrorCode.VisionResultReadFailed:
                return error.ContextError?.HeightAcquisitionFault is { } height
                    ? ApprovedCameraInputPresentation.HeightFaultText(project, height) : OpenVisionLanguageService.T("Alarm.Msg.VisionReadFailed");
            case SequenceExecutionErrorCode.CameraTriggerFailed:
                if (error.ContextError?.CameraTriggerOmitted == true)
                    return F("Alarm.Msg.CameraTriggerOmitted", RunResultSummaryViewModel.CameraName(project, error.ContextError.CameraTriggerCameraId ?? step?.TargetId ?? string.Empty));
                if (error.ContextError?.CaptureRejectionReason is "ProductSampleApprovedViewMissing")
                    return OpenVisionLanguageService.T("Vision.ProductSample.ApprovedViewMissing");
                if (error.ContextError?.CaptureRejectionReason is "ProductSampleIdentityUnavailable")
                    return OpenVisionLanguageService.T("Vision.ProductSample.IdentityUnavailable");
                if (error.ContextError?.CaptureRejectionReason is "IndustrialSampleUnavailable")
                    return OpenVisionLanguageService.T("Camera.Industry.DrawFailed");
                return OpenVisionLanguageService.T(error.ContextError?.Code == SequenceContextErrorCode.FieldOfViewBoundary ? "Alarm.Msg.CaptureOutsideView" : "Alarm.Msg.CaptureFailed");
            case SequenceExecutionErrorCode.WorkpieceOperationFailed:
                return OpenVisionLanguageService.T(step?.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece ? "Alarm.Msg.EjectFailed" : "Alarm.Msg.WorkpieceFailed");
            case SequenceExecutionErrorCode.SequenceWatchdogTimedOut: return OpenVisionLanguageService.T("Alarm.Msg.Watchdog");
            case SequenceExecutionErrorCode.FeatureInterrupted when error.UserMessageKey is { } key: return OpenVisionLanguageService.T(key);
            case SequenceExecutionErrorCode.SignalReadFailed: return OpenVisionLanguageService.T("Alarm.Msg.SignalReadFailed");
            case SequenceExecutionErrorCode.SignalWriteFailed: return OpenVisionLanguageService.T("Alarm.Msg.SignalWriteFailed");
            case SequenceExecutionErrorCode.BranchInspectionMissing: return OpenVisionLanguageService.T("Alarm.Msg.BranchInspectionMissing");
            default: return OpenVisionLanguageService.T("Alarm.Msg.Stopped");
        }
    }

    internal static bool WaitsOn(SequenceStepDefinition step) => step.Parameter?.Trim().ToLowerInvariant() is not ("false" or "0" or "off");

    // 화면 번호는 SequenceTaskGroupViewModel.NumberText와 같게 시퀀스 안 스텝의 1-기반 위치(Populate의 index + 1)를 쓴다.
    internal static string? BuildStepLabel(MachineProjectDocument project, string sequenceId, string? stepId)
    {
        if (stepId is null) return null;
        var sequence = project.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        var index = sequence?.Steps.FindIndex(step => step.Id == stepId) ?? -1;
        if (sequence is null || index < 0) return null;
        var label = $"{index + 1:00} {sequence.Steps[index].Name}".TrimEnd();
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        if (string.IsNullOrEmpty(sequence.UnitId) || units.Count < 2) return label;
        var unitName = units.FirstOrDefault(unit => unit.Id == sequence.UnitId)?.Name;
        return string.IsNullOrEmpty(unitName) ? label : $"{unitName} · {label}";
    }

    internal static (string SequenceId, string? StepId, string Message) KeyOf(RuntimeSequenceErrorLocation location) =>
        (location.Error.SequenceId, location.Error.StepId, location.Error.Message);

}
