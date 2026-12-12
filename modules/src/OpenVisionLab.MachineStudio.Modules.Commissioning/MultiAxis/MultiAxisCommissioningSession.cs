using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.MultiAxis;

/// <summary>
/// 다축 이동(1-c4, 셸 MainViewModel에서 옮김): 여러 축 목표의 편집, 묶음 이동 · 정지, 반복 검증과 검증 기록을 묶는다.
/// 셸 실행 세션의 참여자라서 셸마다 하나이고, "전체 장비" 속성의 다축 이동 칸과 검증 기록 탭이 이 객체를 DataContext로 함께 쓴다.
/// </summary>
public sealed class MultiAxisCommissioningSession : ViewModelBase, IStudioSessionParticipant
{
    private const string RunInputProducer = "multi-axis-commissioning-v1";
    private static readonly string[] PresentationProperties =
        [nameof(CanRun), nameof(CanStop), nameof(CanEditTargets), nameof(IsMoving), nameof(StatusText), nameof(HasStatus), nameof(ShowRecords), nameof(ShowDifference), nameof(CanReturnToEditing)];
    private readonly IStudioHost _host;
    private readonly IStudioSessionContext _session;
    private readonly MultiAxisCommissioningExecutionWorkflow _execution;
    private readonly AsyncRelayCommand _runCommand;
    private readonly AsyncRelayCommand _stopCommand;
    private readonly RelayCommand _returnCommand;
    private (bool IsMoving, string Status, bool CanReturn) _shown = (false, string.Empty, false);
    private bool _pauseAtTarget;
    private bool _pauseWhenStopped;

    internal MultiAxisCommissioningSession(IStudioHost host, IStudioSessionContext session)
    {
        _host = host;
        _session = session;
        _execution = new(() => host.RunState.Snapshot!, session.EnqueueAsync, session.SendAxisAsync);
        _runCommand = new(_ => RunAsync(), _ => CanRun, host.Commands.ReportException, useCommandManagerRequery: false);
        _stopCommand = new(_ => StopAsync(), _ => CanStop, host.Commands.ReportException, useCommandManagerRequery: false);
        _returnCommand = new(_ => session.ReturnToEditing(), _ => CanReturnToEditing, useCommandManagerRequery: false);
        RecordsCommand = new RelayCommand(_ => session.ShowValidationRecords());
        Recipe = new(OnRecipeChanged);
        Validation = new(
            Recipe,
            // 검증은 따로 만든 엔진에서 지금 레시피로 돌므로 편집 중에도 된다. 도는 동안 셸이 편집을 막는다(IsBusy).
            () => !session.IsApplyingProject
                  && !session.IsCloseRequested
                  && !session.IsBatchRunning
                  && !host.RunState.IsRunning
                  && Recipe.IsValid
                  && !HasMovingTarget,
            () => session.IsBatchRunning,
            () => host.CurrentProject,
            () => host.CurrentProjectPath,
            session.SerializeProject,
            session.BuildRuntime,
            session.FixedStep,
            session.DispatchAsync,
            session.SetStatus,
            message => session.Log("Motion", message),
            NavigateToMismatch,
            invalidateCommands =>
            {
                session.NotifyChanged(invalidateCommands);
                RaisePresentation();
            },
            host.Commands.ReportException,
            json => session.ComputeRunInput(RunInputProducer, json));
    }

    public MultiAxisCommissioningRecipeEditorViewModel Recipe { get; }
    public MultiAxisCommissioningViewModel Validation { get; }
    public ICommand RunCommand => _runCommand;
    public ICommand StopCommand => _stopCommand;
    public ICommand RecordsCommand { get; }
    public ICommand ReturnToEditingCommand => _returnCommand;

    /// <summary>편집 중이면 누를 때 레시피를 적용하고 실행 모드로 바꾼다. 실행 모드면 수동 조작을 이어 쓴다.</summary>
    public bool CanRun => !_session.IsCloseRequested
        && !_session.IsApplyingProject
        && !_session.IsBatchRunning
        && !Validation.IsValidationRunning
        && (_host.RunState.IsRunMode
            ? !_session.IsRuntimeDefinitionDirty && _host.RunState.ControlOwner != SimulationControlOwner.EmbeddedSequence
            : !_host.RunState.IsRunning)
        && Recipe.IsValid
        && !_session.IsConditionScenarioActive
        && !_host.RunState.IsAutomaticRunActive
        && !_host.RunState.IsSequenceRunning
        && !HasMovingTarget;

    // 움직이는 축은 레시피를 고친 뒤(엔진 미적용)에도 세울 수 있어야 하므로 IsRuntimeDefinitionDirty는 보지 않는다.
    public bool CanStop => _host.RunState.IsRunMode
        && !_session.IsApplyingProject
        && !_session.IsBatchRunning
        && !Validation.IsValidationRunning
        && _host.RunState.ControlOwner == SimulationControlOwner.Manual
        && HasMovingTarget;

    /// <summary>목표를 고칠 수 있는지(편집 중이고 검증 중이 아님).</summary>
    public bool CanEditTargets => _host.Editing.CanEdit && !Validation.IsValidationRunning;

    /// <summary>이동이 끝났거나 정지한 뒤 [처음 위치로 되돌리고 편집]을 보일지.</summary>
    public bool CanReturnToEditing => !HasMovingTarget && _session.CanReturnToEditing;

    public bool IsMoving => _host.RunState.IsRunMode && HasMovingTarget;

    /// <summary>단추 아래 한 줄: 검증 진행 · 이동 중 · 도착 · 마지막 검증 결과. 보일 것이 없으면 빈 글.</summary>
    public string StatusText => !Recipe.IsConfigured ? string.Empty
        : Validation.IsValidationRunning ? Validation.ValidationStatusText
        : IsMoving ? OpenVisionLanguageService.T("Axis.RecipeMoving")
        : _host.RunState is { IsRunMode: true, ControlOwner: SimulationControlOwner.Manual } && Recipe.Targets.All(target => target.IsAtTarget)
            ? OpenVisionLanguageService.T("Axis.RecipeAtTarget")
        : ShowRecords ? Validation.ValidationStatusText + (Validation.AcceptedBaseline is null ? string.Empty : " · " + Validation.BaselineStatusText)
        : string.Empty;

    public bool HasStatus => StatusText.Length > 0;
    public bool ShowRecords => Recipe.IsConfigured && !IsMoving && !Validation.IsValidationRunning && Validation.HasCurrentResult && !Validation.HasDifference;
    public bool ShowDifference => Recipe.IsConfigured && !IsMoving && Validation.HasCurrentResult && Validation.HasDifference;

    private bool HasMovingTarget => Recipe.Targets.Any(target => target.RuntimeState == AxisState.Moving);

    bool IStudioSessionParticipant.IsBusy => Validation.IsValidationRunning;
    Task? IStudioSessionParticipant.CurrentTask => Validation.ValidationTask;

    async Task<StudioSessionParticipantResult> IStudioSessionParticipant.ObserveAsync(TimeSpan timeout)
    {
        var result = await Validation.ObserveAsync(timeout);
        return new(result.Outcome switch
        {
            MultiAxisCommissioningParticipantOutcome.Idle => StudioSessionParticipantOutcome.Idle,
            MultiAxisCommissioningParticipantOutcome.Completed => StudioSessionParticipantOutcome.Completed,
            MultiAxisCommissioningParticipantOutcome.Cancelled => StudioSessionParticipantOutcome.Cancelled,
            MultiAxisCommissioningParticipantOutcome.TimedOut => StudioSessionParticipantOutcome.TimedOut,
            _ => StudioSessionParticipantOutcome.Failed,
        }, result.Exception);
    }

    void IStudioSessionParticipant.Cancel() => Validation.CancelValidation();

    public void InvalidatePendingCommands()
    {
        _pauseAtTarget = _pauseWhenStopped = false;
        _execution.InvalidatePendingExecution();
    }

    void IStudioSessionParticipant.LoadProject(MachineProjectDocument project)
    {
        Recipe.Load(project);
        RaisePresentation();
    }

    void IStudioSessionParticipant.ResetEvidence() => Validation.Reset();
    void IStudioSessionParticipant.RestoreEvidence() => Validation.Restore();
    void IStudioSessionParticipant.PersistForProjectPath(string projectPath) => Validation.PersistForProjectPath(projectPath);

    void IStudioSessionParticipant.NotifyDefinitionChanged(SimulationSnapshot snapshot)
    {
        Validation.InvalidateContextIfResult();
        Recipe.ApplyAxisSnapshots(snapshot.Axes);
        Validation.NotifyRuntimeChanged(invalidateCommands: false);
    }

    void IStudioSessionParticipant.ApplySnapshot(SimulationSnapshot snapshot)
    {
        Recipe.ApplyAxisSnapshots(snapshot.Axes);
        if (_shown != (IsMoving, StatusText, CanReturnToEditing)) RaisePresentation();
        if (_pauseAtTarget && Recipe.Targets.All(target => target.IsAtTarget) || _pauseWhenStopped && !HasMovingTarget)
        {
            _pauseAtTarget = _pauseWhenStopped = false;
            _ = PauseAsync();
        }
    }

    void IStudioSessionParticipant.Refresh(bool invalidateCommands) => Validation.NotifyRuntimeChanged(invalidateCommands);

    void IStudioSessionParticipant.RefreshCommands()
    {
        _runCommand.RaiseCanExecuteChanged();
        _stopCommand.RaiseCanExecuteChanged();
        Validation.InvalidateCommands();
    }

    void IStudioSessionParticipant.RefreshLocalization()
    {
        Recipe.RefreshLocalization();
        Validation.RefreshLocalization();
    }

    private void RaisePresentation()
    {
        _shown = (IsMoving, StatusText, CanReturnToEditing);
        foreach (var name in PresentationProperties) OnPropertyChanged(name);
        _returnCommand.RaiseCanExecuteChanged();
        _runCommand.RaiseCanExecuteChanged();
        _stopCommand.RaiseCanExecuteChanged();
    }

    private void OnRecipeChanged()
    {
        if (!_session.MarkProjectChanged()) return;
        Validation.NotifyRecipeChanged();
        _session.SetStatus(OpenVisionLanguageService.T("Shell.Status.MultiAxisRecipeChanged"));
    }

    private async Task RunAsync()
    {
        if (!CanRun) return;
        if (!_host.RunState.IsRunMode && (!await _session.PrepareRunAsync() || !CanRun)) return;

        var executionVersion = _execution.ExecutionVersion;
        var isRunContextCurrent = _session.CaptureRunContext();
        bool IsContextCurrent() => _execution.ExecutionVersion == executionVersion && isRunContextCurrent();

        var result = await _execution.ExecuteAsync(
            Recipe.Targets.Select(target => new AxisMoveTarget(target.AxisId, target.TargetPosition)), IsContextCurrent);
        if (result.Outcome == MultiAxisCommissioningExecutionOutcome.Interrupted || !IsContextCurrent()) return;
        if (result.PausedBeforeExecution) _session.SetRunning(false);
        if (result is { Outcome: MultiAxisCommissioningExecutionOutcome.PauseRejected, RejectedCommand: { } pause })
        {
            _session.Log("Motion", $"Recipe preparation rejected · {pause.ErrorCode}: {pause.Detail}");
            return;
        }

        if (!result.IsAccepted) return;
        _pauseAtTarget = true;
        _session.SetRunning(true);
    }

    private async Task StopAsync()
    {
        InvalidatePendingCommands();
        var stop = await _session.SendAxisAsync(new StopAxesCommand(Recipe.Targets.Select(target => target.AxisId)), "Axis.ActionStopRecipe");
        _pauseWhenStopped = stop.IsAccepted;
    }

    // 도착하거나 정지한 뒤 엔진 시간이 계속 가면 셸이 "실행 중"으로 남아 편집으로 돌아갈 수 없다. 멈춰 두면 [처음 위치로 되돌리고 편집]이 보인다.
    private async Task PauseAsync()
    {
        var isCurrent = _session.CaptureRunContext();
        try
        {
            if (_host.RunState.Snapshot?.RunMode != SimulationRunMode.Paused
                && (await _session.EnqueueAsync(new PauseCommand())).IsAccepted && isCurrent()) _session.SetRunning(false);
        }
        catch (Exception exception)
        {
            // 레시피 교체 · 종료 뒤에 온 실패는 지난 이동의 것이라 알리지 않는다.
            if (isCurrent()) _host.Commands.ReportException(exception);
        }
    }

    internal void NavigateToMismatch(DeterministicCommissioningMismatch mismatch)
    {
        if (!_session.ShowDevice(mismatch.TargetId)) return;
        _session.SetStatus(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Axis.RecipeMismatchNavigationStatus"),
            MultiAxisCommissioningRecipeEditorViewModel.AxisName(_host.CurrentProject, mismatch.TargetId), Validation.SecondsText(mismatch.TickIndex)));
        _session.Log("Motion", $"Commissioning mismatch selected · {mismatch.TargetId} · Tick {mismatch.TickIndex}");
    }

    public void Dispose()
    {
        _execution.Dispose();
        Validation.Dispose(); // 레시피 편집기도 함께 닫는다.
    }
}
