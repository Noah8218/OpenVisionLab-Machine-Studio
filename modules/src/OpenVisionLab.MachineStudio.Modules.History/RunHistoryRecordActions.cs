using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Verification;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 firstUseRecordActions(실행 비교의 [기록·수정…] 창) · openInputCap · processGoalReport · openEventTrace 제목.
/// 기록과 수정 창은 기존 명령(다시 시험 · 당시 설정 초안 · 기록 삭제 · 카메라 설정)과 MainViewModel이 넣는 이동(스텝 · 응답 타임아웃 · 비전 비교)만 모은다.
/// 보관된 원 기록은 바꾸지 않는다. 삭제와 당시 설정 적용은 기존 확인 절차를 거친다.
/// </summary>
public sealed partial class RunAnalysisViewModel
{
    private bool _recordActionsOpen;
    private RelayCommand? _openRecordActionsCommand;
    private RelayCommand? _closeRecordActionsCommand;
    private RelayCommand? _recordRetryCommand;
    private RelayCommand? _recordPrepareCommand;
    private RelayCommand? _recordDeleteCommand;
    private RelayCommand? _openCaptureStepCommand;
    private RelayCommand? _openResponseTimeoutCommand;
    private RelayCommand? _showGoalDetailsCommand;

    /// <summary>(시퀀스 ID, 스텝 ID)의 현재 스텝 설정을 연다. 열었으면 true. MainViewModel이 넣는다.</summary>
    internal Func<string, string, bool>? OpenStep { get; set; }

    /// <summary>카메라 ID의 검사 응답 타임아웃 설정을 연다. 열었으면 true. MainViewModel이 넣는다.</summary>
    internal Func<string, bool>? OpenResponseTimeout { get; set; }

    public bool IsRecordActionsOpen
    {
        get => _recordActionsOpen;
        private set { if (SetProperty(ref _recordActionsOpen, value)) OnPropertyChanged(nameof(RecordActionsTitle)); }
    }

    /// <summary>지금 레시피의 표시 리비전("Rev.3"). MainViewModel이 넣는다.</summary>
    internal Func<string>? RevisionText { get; set; }

    public string RecordActionsTitle => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Record.Title"), SelectedRunLabel);

    public string RecordActionsLead => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Record.Lead"), RevisionText?.Invoke() ?? T("RunHistory.Record.Recipe"));

    /// <summary>시안 openEventTrace 제목 "실행 #n · 당시 상태".</summary>
    public string SceneTraceTitle => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Scene.TraceTitle"), SelectedRunLabel);

    public RelayCommand OpenRecordActionsCommand => _openRecordActionsCommand ??= new(_ =>
    {
        CloseRerunCards();
        OnPropertyChanged(nameof(RecordActionsLead));
        IsRecordActionsOpen = true;
    }, _ => Selected is not null && !IsBusy);

    public RelayCommand CloseRecordActionsCommand => _closeRecordActionsCommand ??= new(_ => IsRecordActionsOpen = false);

    public ICommand RecordCameraCommand { get; }
    public ICommand? RecordConditionsCommand { get; private set; }
    public ICommand? RecordHomeCommand { get; private set; }

    internal void ConnectRecordNavigation(ICommand conditions, ICommand home)
    {
        RecordConditionsCommand = RecordNavigation(conditions);
        RecordHomeCommand = RecordNavigation(home);
    }

    private RelayCommand RecordNavigation(ICommand target)
    {
        var command = new RelayCommand(parameter =>
        {
            IsRecordActionsOpen = false;
            if (target.CanExecute(parameter)) target.Execute(parameter);
        }, target.CanExecute, useCommandManagerRequery: false);
        target.CanExecuteChanged += (_, _) => command.RaiseCanExecuteChanged();
        return command;
    }

    // 창 안의 명령은 창을 닫고 기존 명령을 그대로 부른다(실행 중 잠금 · 확인 절차는 기존 명령이 맡는다).
    public RelayCommand RecordRetryCommand => _recordRetryCommand ??= new(_ => { IsRecordActionsOpen = false; OpenRetryChoiceCommand.Execute(null); },
        _ => OpenRetryChoiceCommand.CanExecute(null));

    public RelayCommand RecordPrepareCommand => _recordPrepareCommand ??= new(_ => { IsRecordActionsOpen = false; PrepareRerunCommand.Execute(null); },
        _ => PrepareRerunCommand.CanExecute(null));

    public RelayCommand RecordDeleteCommand => _recordDeleteCommand ??= new(_ => { IsRecordActionsOpen = false; DeleteCommand.Execute(null); },
        _ => DeleteCommand.CanExecute(null));

    /// <summary>선택 촬영을 만든 스텝의 현재 설정을 연다(같은 레시피 · 스텝이 남아 있을 때).</summary>
    public RelayCommand OpenCaptureStepCommand => _openCaptureStepCommand ??= new(_ =>
    {
        if (SelectedCapture?.SequenceLocation is not { } location || OpenStep is not { } open) return;
        IsRecordActionsOpen = false;
        open(location.SequenceId, location.StepId);
    }, _ => !IsBusy && _canApply() && IsSameRecipe && SelectedCapture?.SequenceLocation is { } location && OpenStep is not null
        && _project().Sequences.Any(sequence => sequence.Id == location.SequenceId && sequence.Steps.Any(step => step.Id == location.StepId)));

    public RelayCommand OpenResponseTimeoutCommand => _openResponseTimeoutCommand ??= new(_ =>
    {
        if (SelectedCapture is not { } capture || OpenResponseTimeout is not { } open) return;
        IsRecordActionsOpen = false;
        open(capture.CameraId);
    }, _ => !IsBusy && _canApply() && IsSameRecipe && SelectedCapture is { } capture && OpenResponseTimeout is not null
        && _project().Devices.Any(device => device.Id == capture.CameraId && device.Camera is not null));

    /// <summary>시안 resultGoals: 목표 · 현장 확인 상세는 제품 탭(유닛별 결과)으로 간다.</summary>
    public RelayCommand ShowGoalDetailsCommand => _showGoalDetailsCommand ??= new(_ => SelectedEvidenceTabIndex = 0, _ => Selected is not null);

    private void NotifyRecordActions()
    {
        foreach (var name in new[] { nameof(RecordActionsTitle), nameof(SceneTraceTitle) }) OnPropertyChanged(name);
        _openCaptureStepCommand?.RaiseCanExecuteChanged();
        _openResponseTimeoutCommand?.RaiseCanExecuteChanged();
        _recordRetryCommand?.RaiseCanExecuteChanged();
        _recordPrepareCommand?.RaiseCanExecuteChanged();
        _recordDeleteCommand?.RaiseCanExecuteChanged();
        _showGoalDetailsCommand?.RaiseCanExecuteChanged();
    }

}
