using System.ComponentModel;
using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 실행 중인 시퀀스 한 줄의 관찰 값을 화면에 내놓는다.
/// 흐름: 스냅샷마다 Create로 새 값을 만들고, 같은 행이면 UpdateFrom으로 기존 객체의 값만 바꾼다.
/// 상태: 행 객체는 목록 구성(시퀀스·유닛)이 바뀔 때까지 유지되고 값 변경은 PropertyChanged로 알린다.
/// 연관 클래스: RuntimeDebuggerViewModel(목록 소유·갱신), SimulationObservationView(행 표시).
/// </summary>
public sealed record SimulationSequenceObservation(
    string ProjectId, long RuntimeGeneration, string RootSequenceId, string SequenceId, string? StepId,
    string? UnitId, string ProcessText, string StepText, string StateText, string DetailText,
    string ValuesText, string TimingText, bool IsFaulted, bool CanOpenStep) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // 값이 바뀌는 속성은 알림이 필요해 명시 선언한다(RootSequenceId·UnitId는 행 식별이라 불변).
    private string _projectId = ProjectId; private long _runtimeGeneration = RuntimeGeneration; private string _sequenceId = SequenceId;
    private string? _stepId = StepId; private string _processText = ProcessText; private string _stepText = StepText;
    private string _stateText = StateText; private string _detailText = DetailText; private string _valuesText = ValuesText;
    private string _timingText = TimingText; private bool _isFaulted = IsFaulted; private bool _canOpenStep = CanOpenStep;

    public string ProjectId { get => _projectId; set => Set(ref _projectId, value); }
    public long RuntimeGeneration { get => _runtimeGeneration; set => Set(ref _runtimeGeneration, value); }
    public string SequenceId { get => _sequenceId; set => Set(ref _sequenceId, value); }
    public string? StepId { get => _stepId; set => Set(ref _stepId, value); }
    public string ProcessText { get => _processText; set => Set(ref _processText, value); }
    public string StepText { get => _stepText; set => Set(ref _stepText, value); }
    public string StateText { get => _stateText; set => Set(ref _stateText, value); }
    public string DetailText { get => _detailText; set => Set(ref _detailText, value); }
    public string ValuesText { get => _valuesText; set => Set(ref _valuesText, value); }
    public string TimingText { get => _timingText; set => Set(ref _timingText, value); }
    public bool IsFaulted { get => _isFaulted; set => Set(ref _isFaulted, value); }
    public bool CanOpenStep { get => _canOpenStep; set => Set(ref _canOpenStep, value); }

    // 시간 예산 막대(시안 #40)용. 위치 인수 생성자를 바꾸지 않으려고 별도 속성으로 둔다. 한도 0 = 한도 없음(막대 숨김).
    private double _budgetElapsedSeconds, _budgetLimitSeconds;
    /// <summary>현재 스텝에서 지난 시간(초).</summary>
    public double BudgetElapsedSeconds { get => _budgetElapsedSeconds; set => Set(ref _budgetElapsedSeconds, value); }
    /// <summary>현재 스텝의 TimeoutMs를 초로 바꾼 값. 한도가 없으면 0.</summary>
    public double BudgetLimitSeconds { get => _budgetLimitSeconds; set => Set(ref _budgetLimitSeconds, value); }

    // 진행 채움(시안 #41)용. 정지 중(Paused)에도 실행 상태는 Running이라 true다. 위치 인수 생성자를 바꾸지 않으려고 별도 속성으로 둔다.
    private bool _isRunning;
    /// <summary>시퀀스 실행 상태가 Running인지 여부.</summary>
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }

    // 진행 카드 대기 줄(사용자 결정 2026-12-05 D1 b)용. 위치 인수 생성자를 바꾸지 않으려고 별도 속성으로 둔다.
    private string _waitText = string.Empty;
    /// <summary>
    /// 현재 스텝이 무엇을 기다리는지 한 줄("도착 센서 · SEN-01 ON 대기 · 지금 OFF · 3.2 / 10.0 s"). 실행 중(일시 정지 포함)이고
    /// 신호 · 축 도착 · 시간 · 비전 결과 · 촬영 트리거 대기 스텝일 때만 값이 있고, 그 밖에는 빈 글이다. 값은 ValuesText와 같은 비교(Compare)에서 온다.
    /// </summary>
    public string WaitText { get => _waitText; set => Set(ref _waitText, value); }

    /// <summary>같은 행(루트 시퀀스·유닛)인지 본다. 같으면 UpdateFrom으로 값만 바꿔도 된다.</summary>
    public bool IsSameRow(SimulationSequenceObservation other) => RootSequenceId == other.RootSequenceId && UnitId == other.UnitId;

    public void UpdateFrom(SimulationSequenceObservation other)
    {
        ProjectId = other.ProjectId; RuntimeGeneration = other.RuntimeGeneration; SequenceId = other.SequenceId; StepId = other.StepId;
        ProcessText = other.ProcessText; StepText = other.StepText; StateText = other.StateText; DetailText = other.DetailText;
        ValuesText = other.ValuesText; TimingText = other.TimingText; IsFaulted = other.IsFaulted; CanOpenStep = other.CanOpenStep;
        BudgetElapsedSeconds = other.BudgetElapsedSeconds; BudgetLimitSeconds = other.BudgetLimitSeconds; IsRunning = other.IsRunning;
        WaitText = other.WaitText;
    }

    // 이벤트 필드가 값 동등성에 끼지 않도록 직접 비교한다.
    public bool Equals(SimulationSequenceObservation? other) => other is not null
        && (ProjectId, RuntimeGeneration, RootSequenceId, SequenceId, StepId, UnitId, ProcessText, StepText, StateText, DetailText, ValuesText, TimingText, IsFaulted, CanOpenStep, BudgetElapsedSeconds, BudgetLimitSeconds, IsRunning, WaitText)
        == (other.ProjectId, other.RuntimeGeneration, other.RootSequenceId, other.SequenceId, other.StepId, other.UnitId, other.ProcessText, other.StepText, other.StateText, other.DetailText, other.ValuesText, other.TimingText, other.IsFaulted, other.CanOpenStep, other.BudgetElapsedSeconds, other.BudgetLimitSeconds, other.IsRunning, other.WaitText);

    public override int GetHashCode() => HashCode.Combine(ProjectId, RuntimeGeneration, RootSequenceId, SequenceId, StepId, UnitId, StateText);

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public bool Matches(SimulationSnapshot snapshot)
    {
        if (snapshot.ProjectId != ProjectId || snapshot.RuntimeGeneration != RuntimeGeneration) return false;
        var execution = snapshot.Sequences.FirstOrDefault(item => item.SequenceId == RootSequenceId);
        return execution is not null && SequenceId == DefinitionSequenceId(execution) && StepId == ObservedStepId(execution);
    }

    internal static IReadOnlyList<SimulationSequenceObservation> Create(MachineProjectDocument? project, SimulationSnapshot? snapshot)
    {
        if (project is null || snapshot?.ProjectId != project.Id) return Array.Empty<SimulationSequenceObservation>();
        return Array.AsReadOnly(snapshot.Sequences.Select(execution => Create(project, snapshot, execution)).ToArray());
    }

    private static SimulationSequenceObservation Create(MachineProjectDocument project, SimulationSnapshot snapshot, SequenceExecutionSnapshot execution)
    {
        string sequenceId = DefinitionSequenceId(execution);
        string? stepId = ObservedStepId(execution);
        var root = project.Sequences.FirstOrDefault(item => item.Id == execution.SequenceId);
        var definition = project.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        var step = definition?.Steps.FirstOrDefault(item => item.Id == stepId);
        string? unitId = execution.UnitId ?? root?.UnitId;
        var units = project.Stations.SelectMany(item => item.Units).ToList();
        var unit = units.FirstOrDefault(item => item.Id == unitId);
        // 사용자 지시 2026-12-03: 시퀀스 · 스텝 ID를 화면 글에 쓰지 않는다. 시퀀스 이름이 없으면 "이름 없는 시퀀스", 스텝은 "#번호 이름"(ScreenNames.Step).
        // 유닛에 속한 시퀀스는 유닛 이름으로만 보인다(ScreenNames.Sequence 규칙). "검사 컨베이어 유닛 · 검사 컨베이어 유닛 시퀀스"처럼 이름이 겹쳐 보였다(시각 QA S-14).
        // 유닛 이름이 비면 유닛 키 대신 라인 순서 "유닛 N"(ScreenNames.UnitLabel)을 쓴다.
        string process = unit is not null ? ScreenNames.UnitLabel(unit, units.IndexOf(unit)) : SequenceLabel(root);
        string stepText = stepId is null ? T("SimObservation.NoStep")
            : definition is null ? T("ScreenName.UnknownStep") : ScreenNames.Step(definition, stepId);
        if (sequenceId != execution.SequenceId) stepText = $"{SequenceLabel(definition)} / {stepText}";
        string state = T($"Equipment.State.{execution.Status}");
        if (execution.Status == SequenceExecutionStatus.Running && snapshot.RunMode == SimulationRunMode.Paused)
            state = T("Shell.Paused");
        string detail = execution.Status == SequenceExecutionStatus.Faulted && execution.LastError is { } error
            ? RuntimeAlarmBandViewModel.AlarmMessage(project, error)
            : execution.Status == SequenceExecutionStatus.Running && step is not null
                ? T($"Sequence.Action.{step.Action}") : string.Empty;
        // 시안 R117b: HW 트리거 입력 OFF로 촬영 스텝이 멈춰 있으면 카메라와 신호 이름을 보인다.
        string? waitingTriggerId = execution.Status == SequenceExecutionStatus.Running && step is { Action: SequenceStepAction.TriggerCamera }
            ? execution.WaitingTriggerInputId : null;
        if (waitingTriggerId is not null)
        {
            string cameraName = Name(snapshot.Cameras.FirstOrDefault(item => item.Id == step!.TargetId)?.Name
                ?? project.Devices.FirstOrDefault(item => item.Id == step!.TargetId)?.Name, ScreenNames.Target(project, step!.TargetId));
            string signalName = Name(snapshot.Signals.FirstOrDefault(item => item.Id == waitingTriggerId)?.Name, ScreenNames.Target(project, waitingTriggerId));
            detail = string.Format(CultureInfo.CurrentCulture, T("Sequence.Observe.WaitingForTrigger"), cameraName, signalName);
        }
        string limit = step?.TimeoutMs > 0 ? $"{Number(step.TimeoutMs / 1000d)} s" : T("SimObservation.NoLimit");
        string timing = string.Format(CultureInfo.CurrentCulture, T("SimObservation.Timing"), Number(execution.ElapsedInStep.TotalSeconds), limit);
        if (execution.WatchdogTimeout > TimeSpan.Zero)
            timing += " · " + string.Format(CultureInfo.CurrentCulture, T("SimObservation.Watchdog"), Number(execution.TotalElapsed.TotalSeconds), Number(execution.WatchdogTimeout.TotalSeconds));
        var comparison = Compare(project, snapshot, step, execution);
        return new(project.Id, snapshot.RuntimeGeneration, execution.SequenceId, sequenceId, stepId, unit?.Id,
            process, stepText, state, detail, Values(step, execution, comparison), timing,
            execution.Status == SequenceExecutionStatus.Faulted, root is not null && step is not null)
        {
            BudgetElapsedSeconds = execution.ElapsedInStep.TotalSeconds,
            BudgetLimitSeconds = step?.TimeoutMs > 0 ? step.TimeoutMs / 1000d : 0,
            IsRunning = execution.Status == SequenceExecutionStatus.Running,
            WaitText = Wait(project, step, execution, comparison, waitingTriggerId)
        };
    }

    private enum CompareKind { None, Delay, Axis, Signal, Camera }

    // 현재 스텝 대상의 실제 값과 목표 값. 관찰 칸 ValuesText와 진행 카드 대기 줄 WaitText가 이 값을 함께 쓴다.
    // Actual은 값만(축 위치 · 신호 ON/OFF · 카메라 상태), ActualState는 축 상태 글(이동 중 등)이다. IsLineScanWait은 라인스캔 카메라가 제품을 기다리는 중인지다.
    private readonly record struct StepComparison(CompareKind Kind, string Target, string Actual, string ActualState, string Expected, bool IsLineScanWait);

    private static StepComparison Compare(MachineProjectDocument project, SimulationSnapshot snapshot, SequenceStepDefinition? step, SequenceExecutionSnapshot execution)
    {
        if (step is null) return new(CompareKind.None, string.Empty, "—", string.Empty, string.Empty, false);
        // 시간 대기는 대상이 없고 경과 · 설정 시간만 비교한다.
        if (step.Action == SequenceStepAction.Delay) return new(CompareKind.Delay, string.Empty, "—", string.Empty, step.Parameter, false);
        // 실행 상태에 이름이 없을 때도 대상 ID 대신 레시피의 이름(없으면 "레시피에 없는 장치", ScreenNames.Target).
        string target = string.IsNullOrEmpty(step.TargetId) ? "—" : ScreenNames.Target(project, step.TargetId);

        string actual = "—";
        string actualState = string.Empty;
        string expected = step.Parameter;
        if (step.Action == SequenceStepAction.MoveAxis || IsAxisWait(step))
        {
            var axis = snapshot.Axes.FirstOrDefault(item => item.Id == step.TargetId);
            var definition = project.Axes.FirstOrDefault(item => item.Id == step.TargetId);
            target = Name(axis?.Name ?? definition?.Name, target);
            string unit = definition?.Unit ?? string.Empty;
            if (axis is not null)
            {
                actual = $"{Number(axis.Position)} {unit}";
                actualState = T($"Equipment.State.{axis.State}");
                if (IsAxisWait(step)) expected = Number(axis.CommandPosition);
            }
            if (!string.IsNullOrWhiteSpace(expected)) expected += $" {unit}";
            return new(CompareKind.Axis, target, actual, actualState, expected, false);
        }
        if (step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal or SequenceStepAction.SetChannel or SequenceStepAction.Wait)
        {
            var signal = snapshot.Signals.FirstOrDefault(item => item.Id == step.TargetId);
            target = Name(signal?.Name, target);
            if (signal is not null) actual = signal.Value ? "ON" : "OFF";
            if (bool.TryParse(step.Parameter.Trim(), out bool value)) expected = value ? "ON" : "OFF";
            else if (step.Parameter.Trim() is "1" or "0") expected = step.Parameter.Trim() == "1" ? "ON" : "OFF";
            return new(CompareKind.Signal, target, actual, actualState, expected, false);
        }
        if (step.Action is SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult)
        {
            var camera = snapshot.Cameras.FirstOrDefault(item => item.Id == step.TargetId);
            target = Name(camera?.Name, target);
            if (camera is not null) actual = T($"Equipment.State.{camera.State}");
            // 라인스캔 촬영 대기(R5Z0): 카메라는 Idle이지만 제품이 시야 가운데로 오기를 기다리는 중이다.
            bool lineScanWait = step.Action == SequenceStepAction.TriggerCamera && execution.Status == SequenceExecutionStatus.Running
                && camera is { State: OpenVisionLab.Machine.Simulation.Camera.VirtualCameraState.Idle }
                && OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.ShouldWait(project, snapshot, step.TargetId);
            if (lineScanWait) actual = T("Sequence.Observe.WaitingForProduct");
            if (step.Action == SequenceStepAction.WaitVisionResult) expected = T("Equipment.State.FrameReady");
            return new(CompareKind.Camera, target, actual, actualState, expected, lineScanWait);
        }
        return new(CompareKind.None, target, actual, actualState, expected, false);
    }

    private static bool IsAxisWait(SequenceStepDefinition step) => step.Action == SequenceStepAction.WaitAxisDone || step.Action == SequenceStepAction.Wait
        && (string.IsNullOrWhiteSpace(step.Parameter) || string.Equals(step.Parameter.Trim(), "axisDone", StringComparison.OrdinalIgnoreCase));

    private static string Values(SequenceStepDefinition? step, SequenceExecutionSnapshot execution, StepComparison comparison)
    {
        if (step is null) return T("SimObservation.NoValues");
        if (comparison.Kind == CompareKind.Delay)
            return string.Format(CultureInfo.CurrentCulture, T("SimObservation.Delay"), Number(execution.ElapsedInStep.TotalSeconds), step.Parameter);
        if (comparison.Kind == CompareKind.None)
            return string.IsNullOrWhiteSpace(comparison.Target) ? T("SimObservation.NoValues") : comparison.Target;
        string actual = comparison.ActualState.Length > 0 ? $"{comparison.Actual} · {comparison.ActualState}" : comparison.Actual;
        return string.Format(CultureInfo.CurrentCulture, T("SimObservation.Values"), comparison.Target, actual,
            string.IsNullOrWhiteSpace(comparison.Expected) ? "—" : comparison.Expected);
    }

    // 사용자 결정 2026-12-05(D1 b): 진행 카드 현재 스텝 줄 아래 한 줄. "대상 · 태그  목표 대기 · 지금 실제 · 경과 / 제한 s".
    // 실행 중(일시 정지 포함)이고 기다리는 스텝일 때만 만든다. 알람 · 완료 · 준비 상태와 바로 끝나는 스텝(신호 쓰기 · 분기 등)은 빈 글이다.
    // 대상 이름은 장치 "이름 · 화면 태그"(ScreenNames.Device, 축은 AxisName · AX-nn)를 쓴다. 시간은 0.1 s 단위로 줄여 틱마다 글자 폭이 흔들리지 않게 한다.
    private static string Wait(MachineProjectDocument project, SequenceStepDefinition? step, SequenceExecutionSnapshot execution, StepComparison comparison, string? waitingTriggerId)
    {
        if (step is null || execution.Status != SequenceExecutionStatus.Running) return string.Empty;
        double elapsed = execution.ElapsedInStep.TotalSeconds;
        double timeout = step.TimeoutMs > 0 ? step.TimeoutMs / 1000d : 0;
        string Time(double limitSeconds) => limitSeconds > 0
            ? string.Format(CultureInfo.CurrentCulture, T("SimView.ProgressWaitTimeLimit"), Tenths(elapsed), Tenths(limitSeconds))
            : string.Format(CultureInfo.CurrentCulture, T("SimView.ProgressWaitTime"), Tenths(elapsed));
        string For(string key) => string.Format(CultureInfo.CurrentCulture, T(key), WaitTarget(project, step.TargetId, comparison.Target),
            string.IsNullOrWhiteSpace(comparison.Expected) ? "—" : comparison.Expected, comparison.Actual, Time(timeout));

        switch (comparison.Kind)
        {
            case CompareKind.Delay:
                double delay = double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0 ? seconds : 0;
                return string.Format(CultureInfo.CurrentCulture, T("SimView.ProgressWaitDelay"), Time(delay));
            case CompareKind.Signal when step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.Wait:
            case CompareKind.Camera when step.Action == SequenceStepAction.WaitVisionResult:
                return For("SimView.ProgressWaitFor");
            case CompareKind.Axis when IsAxisWait(step) || step is { Action: SequenceStepAction.MoveAxis, WaitForAxisCompletion: true }:
                return For("SimView.ProgressWaitArrive");
            case CompareKind.Camera when waitingTriggerId is not null:
                return string.Format(CultureInfo.CurrentCulture, T("Sequence.Observe.WaitingForTrigger"),
                    WaitTarget(project, step.TargetId, comparison.Target), WaitTarget(project, waitingTriggerId, ScreenNames.Target(project, waitingTriggerId))) + " · " + Time(timeout);
            case CompareKind.Camera when comparison.IsLineScanWait:
                return WaitTarget(project, step.TargetId, comparison.Target) + " · " + comparison.Actual + " · " + Time(timeout);
            default:
                return string.Empty;
        }
    }

    // 대기 줄의 대상 이름. 장치 · 장치 채널은 그 장치의 "이름 · 태그"(도착 센서 · SEN-01), 축은 "이름 · AX-nn". 찾지 못하면 관찰 칸과 같은 이름(fallback).
    private static string WaitTarget(MachineProjectDocument project, string? targetId, string fallback)
    {
        if (string.IsNullOrEmpty(targetId)) return fallback;
        if (project.Devices.Any(device => device.Id == targetId)) return ScreenNames.Device(project, targetId);
        if (project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(targetId)) is { } owner) return ScreenNames.Device(project, owner.Id);
        if (project.Axes.Any(axis => axis.Id == targetId))
        {
            string name = ScreenNames.AxisName(project, targetId);
            string tag = DeviceDisplayTag.ForAxis(project, targetId);
            if (string.IsNullOrWhiteSpace(name)) name = fallback;
            return tag.Length > 0 ? $"{name} · {tag}" : name;
        }
        return fallback;
    }

    private static string Tenths(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string DefinitionSequenceId(SequenceExecutionSnapshot execution) =>
        execution.Status == SequenceExecutionStatus.Faulted && execution.LastError is { } error ? error.SequenceId : execution.ActiveSequenceId ?? execution.SequenceId;

    private static string? ObservedStepId(SequenceExecutionSnapshot execution) =>
        execution.Status == SequenceExecutionStatus.Ready ? null
            : execution.Status == SequenceExecutionStatus.Faulted && execution.LastError is { } error ? error.StepId : execution.CurrentStepId;

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Name(string? name, string id) => string.IsNullOrWhiteSpace(name) ? id : name;
    private static string SequenceLabel(SequenceDefinition? sequence) => sequence is null ? T("ScreenName.UnknownSequence")
        : string.IsNullOrWhiteSpace(sequence.Name) ? T("ScreenName.UnnamedSequence") : sequence.Name;
    private static string T(string key) => OpenVisionLanguageService.T(key);
}
