using System.Globalization;
using System.Text.RegularExpressions;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>촬영 때 관찰한 제품 중심 · 크기(장면 좌표). CameraX · CameraY는 촬영 때 카메라 시야 중심이고, 모르면(사전 점검) null이다.</summary>
public sealed record CaptureObservation(double ProductX, double ProductY, double ProductLength, double ProductWidth, double? CameraX = null, double? CameraY = null, string? WorkpieceName = null);

/// <summary>
/// 역할: 실행 중 시퀀스 오류와 촬영 빗나감을 점검 항목과 같은 형식(RunCheckItem)의 알람 항목 · 고칠 길로 바꾼다.
/// 흐름: 오류의 시퀀스 · 스텝 찾기 → 대상 정하기 → 오류 종류별 고칠 값 계산(축은 F1 점검과 같은 값, 촬영은 CaptureFitCalculator) → 이동 길을 끝에 붙임.
/// 상태: 없음(static). 프로젝트를 읽기만 한다.
/// 연관 클래스: RunCheckItemBuilder(축 고칠 값), RunCauseStepResolver(원인 스텝), CaptureFitCalculator(촬영 고칠 값), SequenceExecutionError(입력).
/// </summary>
public static class RunAlarmItemBuilder
{
    private const string ScanStoppedMarker = " line scan captures only while the conveyor runs — ";
    private const string NoScanConveyorMarker = " line scan has no conveyor under its field of view";

    public static RunCheckItem FromExecutionError(MachineProjectDocument project, SequenceExecutionError error, int? productRunNumber = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(error);
        var sequence = project.Sequences.FirstOrDefault(item => item is not null && item.Id == error.SequenceId);
        var step = error.StepId is null ? null : sequence?.Steps.FirstOrDefault(item => item is not null && item.Id == error.StepId);
        string detail = $"{error.Code} · {error.Message}" + (error.ContextError is { } context ? $" · {context.Code}: {context.Message}" : "");
        var target = step is not null ? new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence!.Id)
            : sequence is not null ? new RunCheckTarget(RunCheckTargetKind.Unit, sequence.UnitId ?? sequence.Id, sequence.Id)
            : new RunCheckTarget(RunCheckTargetKind.Project, error.SequenceId);
        var fixes = new List<RunCheckFix>();
        List<string> arguments = step is null ? [] : [StepName(sequence, step)];
        RunCheckCauseLine? afterExitLine = null, ejectLine = null, actionLine = null, robotJigLine = null, arrivalLine = null;

        string code = $"Alarm.{error.Code}";
        if (step is not null)
        {
            var sensorWait = error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal
                ? SensorFlowRule.Analyze(project, sequence!)?.Waits.FirstOrDefault(wait => wait.Step == step) : null;
            if (error.Code is SequenceExecutionErrorCode.AxisMoveFailed or SequenceExecutionErrorCode.AxisFaulted && step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone)
            {
                var servo = AxisServoRule.Find(project, sequence!, step.Id, step.TargetId);
                // shortcut: 문맥 오류 메시지에 축 명령 코드 이름(ServoOff)이 실려 오는 것을 읽는다, 문맥 오류가 축 명령 코드를 따로 가지면 그 값으로 바꾼다.
                bool servoOffMessage = error.ContextError?.Message.Contains(AxisServoRule.ServoOffReason, StringComparison.Ordinal) == true;
                if (servo is not null || servoOffMessage)
                {
                    code = "Alarm.AxisServoOff";
                    string axisName = project.Axes.FirstOrDefault(item => item.Id == step.TargetId)?.Name is { Length: > 0 } name ? name : step.TargetId;
                    arguments = [StepName(sequence, step), axisName];
                    if (servo is not null) fixes.AddRange(AxisServoRule.Fixes(project, sequence!, servo));
                    else if (project.Axes.FirstOrDefault(item => item.Id == step.TargetId)?.DriveSignals?.ServoOnChannelId is { Length: > 0 } channelId)
                    {
                        var setting = new RunCheckTarget(RunCheckTargetKind.Setting, channelId);
                        fixes.Add(new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenLiveIo", [], setting));
                    }
                }
            }

            if (error.Code == SequenceExecutionErrorCode.AxisMoveFailed && step.Action == SequenceStepAction.MoveAxis)
            {
                fixes.AddRange(RunCheckItemBuilder.AxisTargetFixes(project, sequence!, step));
                if (project.Axes.FirstOrDefault(item => item.Id == step.TargetId) is { } axis)
                {
                    string value = double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? Format(number) : step.Parameter;
                    string min = axis.SoftLimitMin is null ? "" : Format(axis.SoftLimitMin.Value), max = axis.SoftLimitMax is null ? "" : Format(axis.SoftLimitMax.Value);
                    if (code == $"Alarm.{error.Code}") arguments = [StepName(sequence, step), value, min, max];
                    // 실행 중 고장 원문에 축 · 값 · 리밋이 없어 여기서 덧붙인다.
                    detail += $" · axis {axis.Id} target {value} limit {min}..{max}";
                }
            }
            // 역할 실습 R2(로봇 두 대, 2026-12-06) 결함 2: 고정 지그 제품은 유닛의 고정 지그 로봇만 집는다. 다른 로봇의 집기 확인 대기가 시간 초과로 멈추면
            // 제한 시간 늘리기(SetTimeout)는 고치는 길이 아니라 내지 않고, 원인(그 로봇에는 집을 제품이 없음)과 조치(집기 · 놓기를 고정 지그 로봇 스텝으로) 줄을 보인다.
            else if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal
                && RunCheckItemBuilder.OtherRobotOnFixedJig(project, sequence!.UnitId, step.TargetId) is { } notPicker)
            {
                robotJigLine = new RunCheckCauseLine("Alarm.BandCauseRobotNotJigPicker", [notPicker.Robot.Name, notPicker.JigRobot.Name]);
                actionLine = new RunCheckCauseLine("Alarm.BandFixRobotNotJigPicker", [notPicker.JigRobot.Name]);
                fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, notPicker.Robot.Id)));
            }
            // 복제 센서 감지 대기: 앞 스텝이 같은 신호를 이미 기다리면 이 스텝을 빼는 단추(편집 1건). 앞 스텝 판정은 실행 경로 기준이다.
            else if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal && HasEarlierSameWait(sequence!, step))
            {
                fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "RemoveStep", [StepName(sequence, step)], target));
            }
            else if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal
                && sensorWait?.Issue is null && sensorWait?.Previous is null && TimeoutFix(project, sequence!, step) is { } seconds)
            {
                string timeoutValue = Format(seconds * 1000);
                fixes.Add(new RunCheckFix(RunCheckFixKind.SetValue, "SetTimeout", [StepName(sequence, step), Format(step.TimeoutMs / 1000d), Format(seconds)],
                    new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence!.Id, "TimeoutMs"), timeoutValue));
            }
            // 입력 대기(ON)가 I/O 점 블록의 디지털 입력을 기다리다 멈춘 경우: 그 입력을 세션 강제 ON으로 두는 고칠 길(레시피 데이터 아님). 장치 · 축이 구동하는 채널은 제외한다.
            else if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal
                && step.Parameter?.Trim().ToLowerInvariant() is "true" or "1"
                && project.Channels.FirstOrDefault(item => item is not null && item.Id == step.TargetId) is { Kind: OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalInput } inputChannel
                && !project.Devices.Any(device => DeviceChannels(device).Contains(step.TargetId))
                && !project.Axes.Any(axis => AxisChannels(axis).Contains(step.TargetId)))
            {
                fixes.Add(new RunCheckFix(RunCheckFixKind.SendInput, "SendTriggerInput", [string.IsNullOrWhiteSpace(inputChannel.Name) ? inputChannel.Id : inputChannel.Name], target, inputChannel.Id));
            }
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed
                && error.ContextError?.Message.Contains(DeterministicSequenceRuntimeContext.AxisScanTravelUnavailableMarker, StringComparison.Ordinal) == true
                && project.Devices.FirstOrDefault(device => device.Id == step.TargetId) is { Camera: { ScanLength: { } requestedLength } } rangeCamera
                && MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, step.TargetId).ScanAxisId is { } rangeAxisId
                && project.Axes.FirstOrDefault(axis => axis.Id == rangeAxisId) is { } rangeAxis)
            {
                code = "Alarm.ScanAxisTravelUnavailable";
                var rangeCameraPart = ScanConveyorRule.ScanCameraPart(project, step.TargetId);
                var rangeAxisPart = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.BehaviorBindingId == rangeAxisId);
                arguments = [rangeCameraPart?.Name ?? rangeCamera.Name, Format(requestedLength), rangeAxisPart?.Name ?? rangeAxis.Name];
                if (rangeCameraPart is not null) fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, rangeCameraPart.Id)));
            }
            // shortcut: 시야 경계 값을 문맥 오류 메시지의 key=value에서 읽는다(FieldOfViewBoundaryMessage 형식에 의존), 문맥 오류가 값을 구조화해 가지면 그 값으로 바꾼다.
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed && error.ContextError is { Code: SequenceContextErrorCode.FieldOfViewBoundary } boundary
                && FieldOfViewBoundaryMessage.TryParse(boundary.Message, out var values) && BoundaryObservation(values) is { } observation)
            {
                return FromCaptureMiss(project, sequence!.Id, step.Id, observation) with { Detail = detail };
            }
            // shortcut: 스캔 촬영 실패 원인을 문맥 오류 메시지에서 읽는다(DeterministicSequenceRuntimeContext.cs의 문구 형식에 의존), 문맥 오류가 원인 코드 · 채널을 따로 가지면 그 값으로 바꾼다.
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed && error.ContextError?.Message is { } scanMessage && scanMessage.Contains(ScanStoppedMarker, StringComparison.Ordinal))
            {
                string rest = scanMessage[(scanMessage.IndexOf(ScanStoppedMarker, StringComparison.Ordinal) + ScanStoppedMarker.Length)..];
                int end = rest.IndexOf(" run output OFF", StringComparison.Ordinal);
                string channelId = end >= 0 ? rest[..end].Trim() : "";
                var conveyorPart = channelId.Length == 0 ? null : project.Layouts.SelectMany(layout => layout.Components)
                    .Where(part => part.Kind == LayoutComponentKind.Conveyor && DeviceOf(project, part)?.Conveyor?.RunCommandChannelId == channelId)
                    .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault();
                string conveyorName = conveyorPart is null ? channelId : PartName(conveyorPart, channelId);
                var cameraPart = CameraPartOf(project, step.TargetId);
                code = "Alarm.ScanConveyorStopped";
                arguments = [cameraPart is null ? step.TargetId : PartName(cameraPart, step.TargetId), conveyorName];

                // 끈 스텝 = 촬영 앞 실행 경로에서 그 채널에 쓰는 마지막 SetSignal이 OFF인 스텝. 없으면 켜는 스텝을 넣을 자리로 촬영 스텝을 가리킨다.
                var before = RunCauseStepResolver.PathTo(sequence!, step.Id) ?? sequence!.Steps.Where(item => item is not null).TakeWhile(item => item.Id != step.Id).ToList();
                var lastWrite = before.LastOrDefault(item => item.Action == SequenceStepAction.SetSignal && item.TargetId == channelId && item.Id != step.Id);
                bool stoppedHere = lastWrite is not null && lastWrite.Parameter.Trim().ToLowerInvariant() is "false" or "0";
                var runStepTarget = new RunCheckTarget(RunCheckTargetKind.Step, stoppedHere ? lastWrite!.Id : step.Id, sequence!.Id);
                // 값을 바꾸는 고칠 길은 넣지 않는다: 끈 스텝을 켜면 다른 흐름이 바뀔 수 있어 사용자가 판단한다.
                fixes.Add(new RunCheckFix(RunCheckFixKind.GoToTarget, "GoToConveyorRunStep", [conveyorName], runStepTarget));
                if (cameraPart is not null) fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id)));
            }
            // shortcut: 스캔 컨베이어 없음을 문맥 오류 메시지에서 읽는다(DeterministicSequenceRuntimeContext.cs의 문구 형식에 의존, 세 문제 모두 같은 문구), 문맥 오류가 원인 코드를 따로 가지면 그 값으로 바꾼다.
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed && error.ContextError?.Message is { } noConveyorMessage && noConveyorMessage.Contains(NoScanConveyorMarker, StringComparison.Ordinal))
            {
                // 문구는 문제 종류를 가리지 않아 지금 프로젝트로 다시 판정한다. 실행 뒤 프로젝트가 바뀌어 없음 · 스캔 카메라 아님이면 엔진 문구대로 컨베이어 없음으로 본다.
                var resolution = MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, step.TargetId);
                if (resolution.Problem is ScanConveyorProblem.None or ScanConveyorProblem.NotScanCamera) resolution = resolution with { Problem = ScanConveyorProblem.NoConveyorUnderView };
                code = $"Alarm.Scan{resolution.Problem}";
                var scanCameraPart = ScanConveyorRule.ScanCameraPart(project, step.TargetId);
                arguments = scanCameraPart is null ? [step.TargetId] : [.. ScanConveyorRule.Arguments(project, resolution, scanCameraPart)];
                if (scanCameraPart is not null) fixes.AddRange(ScanConveyorRule.Fixes(project, resolution, scanCameraPart));
            }
            // R5N1: 촬영 때 제품이 없는 거절(DeterministicSequenceRuntimeContext.cs의 "has no active workpiece" · "has no active instance")이면 제품이 들어올 곳이 없는지 본다.
            // shortcut: 문맥 오류 메시지 문구에 의존한다, 문맥 오류가 원인 코드를 따로 가지면 그 값으로 바꾼다.
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed && error.ContextError is { Code: SequenceContextErrorCode.Rejected } noProductContext
                && (noProductContext.Message.Contains("has no active workpiece", StringComparison.Ordinal) || noProductContext.Message.Contains("has no active instance", StringComparison.Ordinal))
                && FromNoProductSource(project, sequence!, step, target, arguments, detail) is { } noProductSource)
            {
                return noProductSource;
            }
            // R5ZR3: 제품이 들어올 곳은 있는데 촬영 스텝이 같은 유닛의 첫 배출 스텝보다 뒤에 있으면 제품이 이미 나간 뒤에 찍는 것이다. 촬영을 배출 앞으로 옮기는 단추를 앞에 둔다.
            // shortcut: 문맥 오류 메시지 문구에 의존한다(위와 같음), 문맥 오류가 원인 코드를 따로 가지면 그 값으로 바꾼다.
            else if (error.Code == SequenceExecutionErrorCode.CameraTriggerFailed && error.ContextError is { Code: SequenceContextErrorCode.Rejected } afterExitContext
                && (afterExitContext.Message.Contains("has no active workpiece", StringComparison.Ordinal) || afterExitContext.Message.Contains("has no active instance", StringComparison.Ordinal))
                && sequence!.UnitId is { Length: > 0 } afterExitUnitId && CaptureStepMover.CanMove(sequence, step.TargetId))
            {
                fixes.Add(new RunCheckFix(RunCheckFixKind.SetValue, "MoveCaptureBeforeExit", [], new RunCheckTarget(RunCheckTargetKind.Unit, afterExitUnitId, sequence.Id, "MoveCaptureBeforeExit"), step.TargetId));
                if (CameraPartOf(project, step.TargetId) is { } afterExitCameraPart) fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, afterExitCameraPart.Id)));
                afterExitLine = new RunCheckCauseLine("Alarm.BandCauseCaptureAfterExit", []);
            }
            // 유닛 배출이 "검사가 끝나야 배출 가능"으로 거절되고 그 유닛 시퀀스에 판정 분기(BranchInspection) 스텝이 없으면 [판정 분기 만들기]를 낸다. 적용은 MainViewModel의 AddBranch 경로.
            else if (error.Code == SequenceExecutionErrorCode.WorkpieceOperationFailed && step.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece
                && error.ContextError?.Message is { } incomplete
                && (incomplete == UnitMaterialFlowRuntime.IncompleteInspectionEjectMessage
                    || incomplete.Contains("Every required inspection must finish before ejection", StringComparison.Ordinal))
                && sequence!.UnitId is { Length: > 0 } ejectUnitId
                && !project.Sequences.Any(item => item is not null && item.UnitId == ejectUnitId && item.Steps.Any(other => other is not null && other.Action == SequenceStepAction.BranchInspection)))
            {
                fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "AddBranch", [], new RunCheckTarget(RunCheckTargetKind.Unit, ejectUnitId, sequence.Id), "alarm"));
            }
            // 카메라 하드웨어 트리거 입력이 시간 안에 ON 되지 않은 경우: 그 입력 채널을 세션 강제 ON으로 두는 고칠 길을 카메라로 가기보다 앞에 둔다.
            else if (error.Code == SequenceExecutionErrorCode.TriggerInputTimedOut
                && project.Devices.FirstOrDefault(device => device.Id == step.TargetId && device.Camera is not null)?.Camera?.TriggerInputChannelId is { Length: > 0 } triggerChannelId
                && project.Channels.FirstOrDefault(item => item is not null && item.Id == triggerChannelId) is { Kind: OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalInput } triggerChannel)
            {
                fixes.Add(new RunCheckFix(RunCheckFixKind.SendInput, "SendTriggerInput", [string.IsNullOrWhiteSpace(triggerChannel.Name) ? triggerChannel.Id : triggerChannel.Name], target, triggerChannel.Id));
                if (CameraPartOf(project, step.TargetId) is { } triggerCameraPart)
                    fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, triggerCameraPart.Id)));
            }
            else if (error.Code is SequenceExecutionErrorCode.CameraTriggerFailed or SequenceExecutionErrorCode.TriggerInputTimedOut or SequenceExecutionErrorCode.VisionResultNotTriggered or SequenceExecutionErrorCode.VisionResultReadFailed
                or SequenceExecutionErrorCode.VisionResultFaulted or SequenceExecutionErrorCode.VisionResultTimedOut
                && CameraPartOf(project, step.TargetId) is { } cameraPart)
            {
                fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id)));
            }
            else if (error.Code == SequenceExecutionErrorCode.WorkpieceOperationFailed && step.Action == SequenceStepAction.EjectUnitWorkpiece)
            {
                code = "Alarm.WorkpieceEjectFailed";
                if (error.ContextError?.Message is { Length: > 0 } ejectMessage)
                {
                    var observed = error.ContextError.ExitZone;
                    ejectLine = observed is null ? new RunCheckCauseLine("Alarm.BandCauseEjectFailure", [ejectMessage])
                        : ExitZoneCauseLine(project, observed, productRunNumber);
                    if (observed?.ExitId is { } exitId)
                        fixes.Add(GoTo("OpenExitZone", new RunCheckTarget(RunCheckTargetKind.Component, exitId, Field: "zone")));
                    if (EjectTransportFix(project, sequence!, step, ejectMessage, observed) is { } transportFix) fixes.Add(transportFix);
                    actionLine = EjectActionLine(sequence!, step, ejectMessage);
                }
            }
            // 인덱스 테이블 위치 도달 대기가 회전축 알람 · 인덱스 거부 · 칸 사이 정지로 멈춘 경우(테이블 실행 상태의 Fault): 원인을 그 회전축으로 보인다.
            else if (error.Code == SequenceExecutionErrorCode.AxisFaulted && step.Action == SequenceStepAction.WaitSignal
                && project.Devices.FirstOrDefault(device => device?.IndexTable?.InPositionChannelId == step.TargetId)?.IndexTable is { } table)
            {
                var stage = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == table.RotaryStageComponentId);
                string axisId = stage?.BehaviorBindingId ?? table.RotaryStageComponentId;
                string axisName = project.Axes.FirstOrDefault(item => item.Id == axisId)?.Name is { Length: > 0 } name ? name : PartName(stage, axisId);
                arguments = [StepName(sequence, step), axisName];
                if (stage is not null) fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, stage.Id)));
                fixes.Add(GoTo("GoToStep", target));
                return new RunCheckItem("Alarm.IndexTableAxisFaulted", ProjectDocumentDiagnosticSeverity.Error, arguments, target, fixes, detail)
                {
                    CauseLines = [new RunCheckCauseLine("Alarm.BandCauseIndexTableAxis", [axisName])]
                };
            }
            // 역할 실습 R1(웨이퍼, 2026-12-06): 센서 감지 대기 시간 초과는 원인(제한 안에 바뀌지 않음)만 보여 고칠 곳을 알 수 없었다.
            // 센서를 켜는 것은 제품의 도착이라 그 앞 이송 · 축 · 로봇 스텝을 보라는 조치 한 줄과, 흐름만 볼 때 쓰는 라이브 I/O(강제 인가) 열기를 붙인다.
            if (error.Code == SequenceExecutionErrorCode.StepTimedOut && step.Action == SequenceStepAction.WaitSignal
                && WaitCondition(step) is "true" or "1"
                && project.Devices.FirstOrDefault(device => device.Sensor?.OutputChannelId == step.TargetId) is { } sensorDevice)
            {
                var sensorPart = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.BehaviorBindingId == sensorDevice.Id);
                if (sensorWait?.FromFeedSeconds is { } arrival && double.IsFinite(arrival))
                    arrivalLine = new RunCheckCauseLine("Alarm.FlowReadiness.Estimate", [Format(arrival)]);
                actionLine = sensorWait is null
                    ? new RunCheckCauseLine("Alarm.BandFixSensorWait", [PartName(sensorPart, string.IsNullOrWhiteSpace(sensorDevice.Name) ? sensorDevice.Id : sensorDevice.Name)])
                    : new RunCheckCauseLine("Alarm.FlowReadiness." + (sensorWait.Issue?.ToString() ?? "Check"), []);
                if (!fixes.Any(fix => fix.Kind == RunCheckFixKind.OpenSettings && fix.Code == "OpenLiveIo"))
                    fixes.Add(new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenLiveIo", [], new RunCheckTarget(RunCheckTargetKind.Setting, step.TargetId)));
            }
        }

        fixes.Add(GoTo(step is not null ? "GoToStep" : "GoToSequence", target));
        var causeLine = afterExitLine ?? ejectLine ?? robotJigLine;
        RunCheckCauseLine[] causeLines = [.. new[] { causeLine, arrivalLine, actionLine }.OfType<RunCheckCauseLine>()];
        return new RunCheckItem(code, ProjectDocumentDiagnosticSeverity.Error, arguments, target, fixes, detail) { CauseLines = causeLines };
    }

    /// <summary>오류를 보고한 스냅샷의 센서와 해당 유닛의 제품 하나가 모두 있을 때만 장면 좌표를 기록한다.</summary>
    public static RunCheckCauseLine? ObserveSensorStop(MachineProjectDocument project, SequenceExecutionError error, SimulationSnapshot snapshot)
    {
        if (error.Code != SequenceExecutionErrorCode.StepTimedOut || snapshot.ProjectId != project.Id
            || !snapshot.Sequences.Any(item => item.Status == SequenceExecutionStatus.Faulted && item.LastError == error)
            || project.Sequences.FirstOrDefault(item => item.Id == error.SequenceId) is not { UnitId: { } unitId } sequence
            || sequence.Steps.FirstOrDefault(item => item.Id == error.StepId) is not { Action: SequenceStepAction.WaitSignal } step
            || WaitCondition(step) is not ("true" or "1")
            || project.Devices.Where(device => device.Sensor?.OutputChannelId == step.TargetId).ToArray() is not [var device]
            || UnitBlueprintCloner.ActiveLayout(project)?.Components.Where(part => part.UnitId == unitId
                && part.Kind == LayoutComponentKind.DigitalSensor && part.BehaviorBindingId == device.Id).ToArray() is not [var part]
            || snapshot.LayoutComponents.FirstOrDefault(component => component.Id == part.Id) is not { } sensor
            || snapshot.UnitMaterialSlots.Where(slot => slot.UnitId == unitId).ToArray()
                is not [{ State: "Occupied", InstanceId.Length: > 0, X: { } x } slot]
            || !double.IsFinite(sensor.X) || !double.IsFinite(x + slot.PlacementX)) return null;
        return new RunCheckCauseLine("Alarm.FlowReadiness.Observed", [Format(sensor.X), Format(x + slot.PlacementX)]);
    }

    private static RunCheckCauseLine ExitZoneCauseLine(MachineProjectDocument project, SequenceExitZoneObservation observed, int? productRunNumber)
    {
        string product = observed.ProductId[(observed.ProductId.LastIndexOf('/') + 1)..];
        if (!product.StartsWith("WP", StringComparison.Ordinal) || !int.TryParse(product.AsSpan(2), out _))
            product = project.MaterialFlow.WorkpieceName;
        else if (productRunNumber is > 0)
            product = $"R{productRunNumber}-{product}";
        string exit = string.IsNullOrWhiteSpace(observed.ExitName) ? observed.ExitId ?? string.Empty : observed.ExitName;
        return new RunCheckCauseLine("Alarm.ExitZoneObserved",
            [product, Format(observed.ProductX), Format(observed.ProductY), exit,
             Format(observed.ExitX - observed.Width / 2), Format(observed.ExitX + observed.Width / 2),
             Format(observed.ExitY - observed.Height / 2), Format(observed.ExitY + observed.Height / 2), Format(observed.ExitX), Format(observed.ExitY)]);
    }

    private static string WaitCondition(SequenceStepDefinition step) => step.Parameter.Trim().ToLowerInvariant();

    private static List<SequenceStepDefinition> StepsBefore(SequenceDefinition sequence, SequenceStepDefinition step) =>
        (RunCauseStepResolver.PathTo(sequence, step.Id) ?? sequence.Steps.Where(item => item is not null).ToList()).TakeWhile(item => item.Id != step.Id).ToList();

    private static bool HasEarlierSameWait(SequenceDefinition sequence, SequenceStepDefinition step) =>
        StepsBefore(sequence, step).Any(item => item.Action == SequenceStepAction.WaitSignal && item.TargetId == step.TargetId && WaitCondition(item) == WaitCondition(step));

    // 엔진 문구: "{이름} 배출 영역에 제품이 없습니다 (제품 X {x} mm, 영역 X {lo}~{hi} mm)" (InvariantCulture, 0.#).
    private static readonly Regex EjectZoneMessage = new(@"제품 X (?<x>-?\d+(?:\.\d+)?) mm, 영역 X (?<lo>-?\d+(?:\.\d+)?)~(?<hi>-?\d+(?:\.\d+)?) mm", RegexOptions.CultureInvariant);

    // 제품 X가 영역 시작보다 작을 때만: t = (영역 시작 − 제품 X) ÷ 배출 컨베이어 속도(0.1 s 올림, 120 s 이하). 배출 앞 이송 타이머가 있으면 그 값에 더하고, 없으면 이송 3스텝 넣기.
    private static RunCheckFix? EjectTransportFix(MachineProjectDocument project, SequenceDefinition sequence, SequenceStepDefinition step,
        string message, SequenceExitZoneObservation? observed)
    {
        double productX, zoneStart;
        if (observed is not null)
        {
            productX = observed.ProductX;
            zoneStart = observed.ExitX - observed.Width / 2;
        }
        else
        {
            // 이전 기록에는 배출 구역 관측값 없이 진단 문장만 남는다.
            var match = EjectZoneMessage.Match(message);
            if (!match.Success) return null;
            productX = double.Parse(match.Groups["x"].Value, CultureInfo.InvariantCulture);
            zoneStart = double.Parse(match.Groups["lo"].Value, CultureInfo.InvariantCulture);
        }
        if (!(productX < zoneStart)) return null;
        var parts = project.Layouts.SelectMany(layout => layout.Components).ToList();
        var exit = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.Id == (observed?.ExitId ?? step.TargetId))
            ?? parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == sequence.UnitId && part.MaterialConveyorId is not null)
                .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault();
        var conveyorPart = exit?.MaterialConveyorId is { } conveyorId ? parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.Id == conveyorId) : null;
        var conveyor = conveyorPart is null ? null : DeviceOf(project, conveyorPart)?.Conveyor;
        if (conveyorPart is null || conveyor is null || !(conveyor.SpeedUnitsPerSecond > 0)) return null;
        double seconds = Math.Max(0.1, Math.Ceiling((zoneStart - productX) / conveyor.SpeedUnitsPerSecond * 10 - 1e-9) / 10);
        if (seconds > 120) return null;

        var path = StepsBefore(sequence, step);
        // 푸셔 동작 뒤에 이송을 넣으면 제품이 도착하기 전에 푸셔가 이미 복귀한다.
        // 실제 배출구와 대기·정지·실린더 완료가 모두 확인된 경우만 기존 타이머를 제안한다.
        if (observed is not null && observed.ExitId == exit?.Id && step.Parameter == "NG")
        {
            int stop = path.Count - 1;
            while (stop >= 3 && IsCylinderCycle(project, path, stop)) stop -= 4;
            if (stop < path.Count - 1 && stop >= 2 && path[stop - 1].Action == SequenceStepAction.Delay
                && path[stop].Action == SequenceStepAction.SetSignal && path[stop].TargetId == conveyor.RunCommandChannelId
                && WaitCondition(path[stop]) is "false" or "0"
                && path[stop - 2].Action == SequenceStepAction.SetSignal && path[stop - 2].TargetId == conveyor.RunCommandChannelId
                && WaitCondition(path[stop - 2]) is "true" or "1"
                && double.TryParse(path[stop - 1].Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double prior))
            {
                var duration = Math.Round(prior + (observed.ExitX - productX) / conveyor.SpeedUnitsPerSecond, 1, MidpointRounding.AwayFromZero);
                var predicted = productX + (duration - prior) * conveyor.SpeedUnitsPerSecond;
                if (prior >= 0 && duration > prior && duration <= 120 && Math.Abs(predicted - observed.ExitX) <= observed.Width / 2)
                    return new RunCheckFix(RunCheckFixKind.SetValue, "AddEjectTransport", [Format(duration - prior)],
                        StepTarget(path[stop - 1], sequence.Id, "Parameter"), Tenth(duration));
            }
        }
        var on = new bool[path.Count];
        bool running = false;
        for (int index = 0; index < path.Count; index++)
        {
            on[index] = running;
            if (path[index].Action == SequenceStepAction.SetSignal && path[index].TargetId == conveyor.RunCommandChannelId && WaitCondition(path[index]) is "true" or "1" or "false" or "0") running = WaitCondition(path[index]) is "true" or "1";
        }
        for (int index = path.Count - 1; index >= 0; index--)
        {
            var candidate = path[index];
            if (candidate.Action == SequenceStepAction.SetSignal) continue;
            if (candidate.Action != SequenceStepAction.Delay || !on[index]) break;
            if (!double.TryParse(candidate.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double current)) return null;
            return new RunCheckFix(RunCheckFixKind.SetValue, "AddEjectTransport", [Tenth(seconds)], StepTarget(candidate, sequence.Id, "Parameter"), Tenth(Math.Ceiling((current + seconds) * 10 - 1e-9) / 10));
        }
        return new RunCheckFix(RunCheckFixKind.RegenerateSequence, "AddEjectTransport", [Tenth(seconds), conveyor.RunCommandChannelId, PartName(conveyorPart, conveyorPart.Id)],
            new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id), Tenth(seconds));
    }

    private static bool IsCylinderCycle(MachineProjectDocument project, IReadOnlyList<SequenceStepDefinition> path, int end)
    {
        var extend = path[end - 3];
        var extended = path[end - 2];
        var retract = path[end - 1];
        var retracted = path[end];
        return extend.Action == SequenceStepAction.SetSignal && WaitCondition(extend) is "true" or "1"
            && extended.Action == SequenceStepAction.WaitSignal && WaitCondition(extended) is "true" or "1"
            && retract.Action == SequenceStepAction.SetSignal && WaitCondition(retract) is "false" or "0"
            && retracted.Action == SequenceStepAction.WaitSignal && WaitCondition(retracted) is "true" or "1"
            && extend.TargetId == retract.TargetId && project.Devices.Any(device => device.Cylinder is { } cylinder
                && cylinder.ExtendCommandChannelId == extend.TargetId && cylinder.ExtendedSensorChannelId == extended.TargetId
                && cylinder.RetractedSensorChannelId == retracted.TargetId);
    }

    private static string Tenth(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    // 역할 실습 R1(웨이퍼, 2026-12-06): 배출 영역 밖 알람은 원인 문장(제품 X · 영역 X)만 있고 고칠 곳이 없었다. 조치 한 줄을 만든다.
    // 이 유닛 시퀀스에 실행되지 않는 스텝이 있으면 이송 스텝이 건너뛰어져 제품이 덜 간 것일 수 있어 그 번호를 먼저 알린다(실습에서 실제 원인).
    // 그 밖에는 제품이 영역 앞에서 멈췄으면 배출 위치를 옮기거나 배출 앞 이송 시간을 늘리라고, 지나쳤으면 줄이라고 적는다.
    private static RunCheckCauseLine? EjectActionLine(SequenceDefinition sequence, SequenceStepDefinition step, string message)
    {
        var match = EjectZoneMessage.Match(message);
        if (!match.Success) return null;
        double productX = double.Parse(match.Groups["x"].Value, CultureInfo.InvariantCulture);
        double zoneStart = double.Parse(match.Groups["lo"].Value, CultureInfo.InvariantCulture), zoneEnd = double.Parse(match.Groups["hi"].Value, CultureInfo.InvariantCulture);
        var unreachable = OpenVisionLab.Machine.Sequence.Authoring.SequenceFlowProblems.Find(sequence)
            .Where(problem => problem.Kind == OpenVisionLab.Machine.Sequence.Authoring.SequenceFlowProblemKind.Unreachable)
            .Select(problem => (problem.StepIndex + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
        if (productX < zoneStart && unreachable.Length > 0)
            return new RunCheckCauseLine("Alarm.BandFixEjectUnreachable", [string.Join(", ", unreachable)]);
        if (productX < zoneStart) return new RunCheckCauseLine("Alarm.BandFixEjectShort", [Format(productX)]);
        if (productX > zoneEnd) return new RunCheckCauseLine("Alarm.BandFixEjectPassed", [Format(productX)]);
        return null;
    }

    // RunCaptureFitCheck도 드라이런이 기록한 시야 경계 거절을 같은 값으로 읽는다.
    internal static CaptureObservation? BoundaryObservation(Dictionary<string, string> values)
    {
        double[] read = new double[6];
        string[] keys = ["productX", "productY", "length", "width", "cameraX", "cameraY"];
        for (int index = 0; index < keys.Length; index++)
            if (!values.TryGetValue(keys[index], out string? text) || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out read[index]) || !double.IsFinite(read[index])) return null;
        return new CaptureObservation(read[0], read[1], read[2], read[3], read[4], read[5], values.GetValueOrDefault("workpiece"));
    }

    public static RunCheckItem FromCaptureMiss(MachineProjectDocument project, string sequenceId, string captureStepId, CaptureObservation observation)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(observation);
        string code = "Alarm.CaptureOutsideFov";
        var sequence = project.Sequences.FirstOrDefault(item => item is not null && item.Id == sequenceId);
        var step = sequence?.Steps.FirstOrDefault(item => item is not null && item.Id == captureStepId);
        var device = step is null ? null : project.Devices.FirstOrDefault(item => item.Id == step.TargetId && item.Camera is not null);
        var cameraPart = step is null ? null : CameraPartOf(project, step.TargetId);
        string detail = $"Capture {captureStepId}: product X {Format(observation.ProductX)} L {Format(observation.ProductLength)} outside FOV";
        if (sequence is null || step is null || device is null || cameraPart is null)
            return new RunCheckItem(code, ProjectDocumentDiagnosticSeverity.Error, [], new RunCheckTarget(RunCheckTargetKind.Project, sequenceId), [], detail);

        var camera = device.Camera!;
        double fov = camera.Geometry?.FieldOfViewWidth ?? camera.NumericalInput?.FieldOfView ?? 120;
        int resolution = camera.Geometry?.ResolutionWidth ?? camera.NumericalInput?.ResolutionWidth ?? 0;
        string? axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
        double offsetX = camera.Geometry?.OffsetX ?? camera.NumericalInput?.CameraOffsetX ?? 0;
        bool axisMounted = !string.IsNullOrEmpty(axisId) && project.Axes.Any(axis => axis.Id == axisId);
        var cause = RunCauseStepResolver.Resolve(project, sequenceId, captureStepId);
        var causeStep = cause is null ? null : sequence.Steps.FirstOrDefault(item => item is not null && item.Id == cause.StepId);
        var cameraTarget = new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id);
        var fixes = new List<RunCheckFix>();

        // 시야(라인스캔은 스캔 길이)를 넓히는 고칠 길(R5X6 · R5Z1 · R5ZS2). 카메라 자리와 시야 중심은 그대로 두고 어긋남 d를 더해 계산한다.
        // 제품이 가로 범위 − 여유보다 크면(어떤 위치에서도 못 담음) 위치 고칠 길보다 앞에, 크기는 맞지만 어긋나서 걸린 경우와 세로는 위치 고칠 길 뒤에 둔다.
        double fovHeight = camera.Geometry?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfViewHeight ?? fov;
        int resolutionHeight = camera.Geometry?.ResolutionHeight ?? camera.NumericalInput?.ResolutionHeight ?? 0;
        // 카메라 자리를 모르면(사전 점검) 고정 카메라는 배치 좌표로, 축에 단 카메라는 어긋남 0으로 본다.
        var (cameraX, cameraY) = observation.CameraX is { } knownX && observation.CameraY is { } knownY ? (knownX, knownY)
            : axisMounted || cameraPart.MountedOnComponentId is not null ? (observation.ProductX, observation.ProductY)
            : LayoutMountResolver.ResolveCameraPosition(project.Layouts.SelectMany(layout => layout.Components).ToArray(), LayoutMountResolver.AxisPositions(project.Axes, []), cameraPart, camera, cameraPart.Transform.X);
        double dx = observation.ProductX - cameraX, dy = observation.ProductY - cameraY;
        bool lineScan = camera.ScanLength is not null && MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, device.Id) is { Problem: ScanConveyorProblem.None, ScanAxisId: null };
        double rangeHalf = ((lineScan ? camera.ScanLength!.Value : fov) - observation.ProductLength) / 2 - CaptureFitCalculator.Margin(fov, resolution);
        RunCheckFix? xFix = null, yFix = null;
        if (Math.Abs(dx) > rangeHalf)
        {
            if (lineScan)
            {
                if (CaptureFitCalculator.ScanLengthFor(observation.ProductLength, dx, fov, resolution) is { } scanLength)
                    xFix = SetValue("SetScanLength", cameraTarget with { Field = "ScanLength" }, Format(scanLength), null, [cameraPart.Name, Format(camera.ScanLength!.Value), Format(scanLength)]);
            }
            else if (CaptureFitCalculator.FovWidthFor(observation.ProductLength, resolution, dx) is { } width)
                xFix = SetValue("SetFovWidth", cameraTarget with { Field = "Geometry.FieldOfViewWidth" }, Format(width), null, [cameraPart.Name, Format(fov), Format(width)]);
        }
        double halfHeight = (fovHeight - observation.ProductWidth) / 2;
        if (Math.Abs(dy) > halfHeight && halfHeight - CaptureFitCalculator.Margin(fovHeight, resolutionHeight) < 0
            && CaptureFitCalculator.FovWidthFor(observation.ProductWidth, resolutionHeight, dy) is { } height)
            yFix = SetValue("SetFovHeight", cameraTarget with { Field = "Geometry.FieldOfViewHeight" }, Format(height), null, [cameraPart.Name, Format(fovHeight), Format(height)]);
        // R5Z2: 카메라와 그 유닛 고정 지그 제품이 같은 축의 이송대에 실려 함께 움직이면 이동 값을 고쳐도 둘의 상대 위치가 안 바뀌므로, 장착 풀기를 모든 값 고칠 길보다 앞에 둔다.
        if (axisMounted && JigRidesAxis(project, cameraPart, axisId!))
        {
            code = "Alarm.CaptureOutsideFovSameAxis";
            fixes.Add(new RunCheckFix(RunCheckFixKind.ReleaseCameraMount, "ReleaseCameraMount", [cameraPart.Name], cameraTarget, device.Id));
        }

        // R5P1: 축을 리밋 안 어디로 움직여도 제품 전체가 시야에 안 들어오면(제품은 시야에 들어갈 크기이고 Y는 시야 안) 원인은 축 이동 값이 아니라 카메라 오프셋이다.
        // 알람 시점의 시야 중심(observation.CameraX)을 알 때만 판정한다. 사전 점검은 기존 동작이다.
        // shortcut: 축 위치 오차는 0으로 본다(축 모델에 위치 오차 필드가 없음), 위치 오차 값이 생기면 구간 양끝에 더한다.
        RunCheckCauseLine? offsetLine = null;
        if (code == "Alarm.CaptureOutsideFov" && !lineScan && axisMounted && observation.CameraX is { } viewX && rangeHalf >= 0 && Math.Abs(dy) <= halfHeight
            && RunCauseStepResolver.ResolveAxisBasis(project, axisId!) is { SoftLimitMin: { } axisMin, SoftLimitMax: { } axisMax } offsetBasis
            && offsetBasis.Direction == (1, 0)
            // 반올림 전 구간으로 겹침을 판정한다(명세 1688): 0.1 mm 미만만 겹쳐도 축 이동 스텝 단추가 맞다.
            && !CaptureFitCalculator.AxisRangeReachesProduct(observation.ProductX, observation.ProductLength, offsetBasis.StageOriginX, offsetX, fov, resolution, axisMin, axisMax))
        {
            const double offsetLimit = 1000;
            // 지금 축 위치에서 오프셋 구간: 시야 중심 = 축 위치 + 스테이지 X + 오프셋이므로 (스테이지 X + 축 위치)는 viewX − offsetX다.
            double stageX = offsetBasis.StageOriginX, axisPosition = viewX - stageX - offsetX;
            var offsetFit = CaptureFitCalculator.AxisTarget(observation.ProductX, observation.ProductLength, viewX - offsetX, 0, fov, resolution, -offsetLimit, offsetLimit, offsetX);
            bool hasValue = offsetFit is { } candidate && Math.Abs(candidate.Value - offsetX) >= 0.05;
            if (hasValue)
            {
                var offsetValue = offsetFit!;
                bool hasRange = offsetValue.Max - offsetValue.Min >= 0.1 - 1e-9;
                fixes.Add(new RunCheckFix(RunCheckFixKind.SetValue, "SetCameraOffset", hasRange
                        ? [cameraPart.Name, Format(offsetX), Format(offsetValue.Value), Format(offsetValue.Min), Format(offsetValue.Max)]
                        : [cameraPart.Name, Format(offsetX), Format(offsetValue.Value)],
                    cameraTarget with { Field = "Camera.OffsetX" }, Format(offsetValue.Value), hasRange ? $"{Format(offsetValue.Min)}~{Format(offsetValue.Max)}" : null));
            }
            string axisName = project.Axes.First(item => item.Id == axisId).Name is { Length: > 0 } name ? name : axisId!;
            double centerOffset = stageX + offsetX;
            offsetLine = new RunCheckCauseLine("Alarm.BandCauseNoOffsetFit",
                [Mm(offsetX), axisName, Mm(stageX), Mm(axisMin), Mm(axisMax), Mm(centerOffset + axisMin), Mm(centerOffset + axisMax), Mm(observation.ProductX)],
                hasValue ? "Alarm.BandCauseNoOffsetFitFix" : null, hasValue ? [Mm(offsetFit!.Value), Mm(axisPosition)] : null);
        }
        bool offsetCause = offsetLine is not null;

        if (rangeHalf < 0 && xFix is not null) fixes.Add(xFix);

        if (cause is { Kind: RunCauseKind.AxisMove } && causeStep is not null)
        {
            // 원인 축이 카메라 축일 때만 계산이 맞다. 제품을 실은 축이면 제품이 축과 함께 움직인다. R5P1이면 축 이동 값으로는 못 고친다.
            if (!offsetCause && cause.AxisId == axisId && RunCauseStepResolver.ResolveAxisBasis(project, cause.AxisId!) is { } basis)
            {
                double current = double.TryParse(causeStep.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : double.NaN;
                // A target outside the travel limits cannot be the axis position at capture.
                bool outsideTravel = current < basis.SoftLimitMin || current > basis.SoftLimitMax;
                bool useObservedPose = observation.CameraX is not null && observation.CameraY is not null
                    && !(outsideTravel && basis.Direction == (1, 0) && Math.Abs(dy) <= halfHeight);
                var targetFit = useObservedPose
                    ? CaptureFitCalculator.AxisTargetAtPose(observation, fov, fovHeight, resolution, basis.Direction, basis.SoftLimitMin, basis.SoftLimitMax, current)
                    : basis.Direction == (1, 0) ? CaptureFitCalculator.AxisTarget(observation.ProductX, observation.ProductLength, basis.StageOriginX, offsetX, fov, resolution, basis.SoftLimitMin, basis.SoftLimitMax, current) : null;
                if (targetFit is { } fit)
                    fixes.Add(SetValue("SetAxisTarget", StepTarget(causeStep, sequenceId, "Parameter"), Format(fit.Value), $"{Format(fit.Min)}~{Format(fit.Max)}", [StepName(sequence, causeStep), double.IsNaN(current) ? causeStep.Parameter : Format(current), Format(fit.Value)]));
            }
        }
        else if (cause is { Kind: RunCauseKind.Timer } && causeStep is not null && !axisMounted)
        {
            var conveyor = PartsOfUnit(project, sequence).FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor);
            double speed = conveyor is null ? 0 : DeviceOf(project, conveyor)?.Conveyor?.SpeedUnitsPerSecond ?? 0;
            if (speed > 0 && double.TryParse(causeStep.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
                && CaptureFitCalculator.TransportSeconds(observation.ProductX - speed * seconds, speed, observation.ProductLength, cameraPart.Transform.X, fov, resolution, seconds) is { } fit)
                fixes.Add(SetValue("SetTransportTime", StepTarget(causeStep, sequenceId, "Parameter"), Format(fit.Value), $"{Format(fit.Min)}~{Format(fit.Max)}", [StepName(sequence, causeStep), Format(seconds), Format(fit.Value)]));
        }
        else if (cause is not { Kind: RunCauseKind.AxisMove or RunCauseKind.Timer } && !axisMounted
            && CaptureFitCalculator.CameraX(observation.ProductX, observation.ProductLength, fov, resolution) is { } cameraFit)
        {
            fixes.Add(SetValue("SetCameraX", cameraTarget with { Field = "Transform.X" }, Format(cameraFit.Value), $"{Format(cameraFit.Min)}~{Format(cameraFit.Max)}", [cameraPart.Name, Format(cameraPart.Transform.X), Format(cameraFit.Value)]));
        }

        if (rangeHalf >= 0 && xFix is not null) fixes.Add(xFix);
        if (yFix is not null) fixes.Add(yFix);
        // R5ZD6 · R5Z63: 카메라 위치(Transform.Y)는 두고 시야 중심 Y(Geometry.CenterY)만 어긋남 dy만큼 옮긴다. 라인스캔은 제외.
        bool outsideY = Math.Abs(dy) > halfHeight;
        if (!lineScan && outsideY && dy != 0 && camera.Geometry is { } viewGeometry)
            fixes.Add(SetValue("SetViewCenterY", cameraTarget with { Field = "Geometry.CenterY" }, Format(viewGeometry.CenterY + dy), null,
                [cameraPart.Name, Format(viewGeometry.CenterY), Format(viewGeometry.CenterY + dy)]));
        // R5P1이면 원인 스텝(축 이동)을 고르지 않는다: 알람의 촬영 스텝 [GoToStep]만 둔다.
        if (cause is not null && cause.Kind != RunCauseKind.Self && !(offsetCause && cause.Kind == RunCauseKind.AxisMove))
            fixes.Add(GoTo("GoToCauseStep", cause.Kind == RunCauseKind.Sensor && cause.ComponentId is { } sensorId
                ? new RunCheckTarget(RunCheckTargetKind.Component, sensorId) : new RunCheckTarget(RunCheckTargetKind.Step, cause.StepId, sequenceId)));
        // shortcut: X(이송 방향)만 고친다, 제품 Y가 시야 밖인 경우는 시야 중심 Y 고칠 값을 더할 때 바꾼다.
        var stepTarget = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id);
        fixes.Add(GoTo("GoToStep", stepTarget));
        // R5ZD5 · R5Z63: 띠 원인 줄에 보일 카탈로그 키. 측면 카메라 안내가 먼저, 시야 밖이면 카메라를 옮겨도 소용없다는 힌트가 뒤.
        var notes = new List<string>();
        if (camera.Geometry?.View is CameraViewDirection.Front or CameraViewDirection.Back or CameraViewDirection.Left or CameraViewDirection.Right) notes.Add("Alarm.BandSideCameraNotice");
        // 역할 2회차(파우치 셔틀): 예전에는 "카메라를 옮기면 시야도 같이 움직입니다" 한 줄만 붙어, 시야 중심 Y가 제품과 어긋난 실제 원인을 말하지 못했다.
        // 어느 방향(X · Y)이 얼마나 벗어났는지와 고칠 칸을 원인 줄로 낸다. 숫자는 알람 계산에 쓴 값(dx · dy, 시야 크기) 그대로다.
        var viewLines = new List<RunCheckCauseLine>();
        double xWidth = lineScan ? camera.ScanLength!.Value : fov;
        // 고칠 칸은 원인 줄 바로 아래 줄로 둔다(카탈로그 값은 앞뒤 공백이 잘려 접미 글로 붙이면 띄어쓰기가 빠진다).
        if (Math.Abs(dx) > (xWidth - observation.ProductLength) / 2)
        {
            viewLines.Add(new RunCheckCauseLine(lineScan ? "Alarm.BandCauseViewXScan" : "Alarm.BandCauseViewX",
                [Mm(cameraX), Mm(observation.ProductX), Mm(Math.Abs(dx)), Mm(xWidth)]));
            viewLines.Add(new RunCheckCauseLine(axisMounted ? "Alarm.BandCauseViewXFixAxis" : "Alarm.BandCauseViewXFixCamera", [cameraPart.Name]));
        }
        if (outsideY)
        {
            double centerY = camera.Geometry?.CenterY ?? cameraY;
            viewLines.Add(new RunCheckCauseLine("Alarm.BandCauseViewY", [Mm(cameraY), Mm(observation.ProductY), Mm(Math.Abs(dy)), Mm(fovHeight)]));
            if (!lineScan) viewLines.Add(new RunCheckCauseLine("Alarm.BandCauseViewYFix", [cameraPart.Name, Mm(centerY), Mm(centerY + dy)]));
        }
        // R5ZH0: 알람 때 관찰한 제품(이름이 있는 경우)만 "지금 자리"를 낸다. 사전 점검은 이름이 없어 null이다.
        // X 어긋남은 시야 가로 반폭 밖일 때만 부호 있게 남긴다(dx < 0이면 시야 앞 = 음수). Y는 세로 반폭 밖일 때만 양수.
        NearestProductPlace? nearest = null;
        if (!string.IsNullOrWhiteSpace(observation.WorkpieceName))
        {
            double xHalf = (lineScan ? camera.ScanLength!.Value : fov) / 2;
            double xGap = Math.Abs(dx) > xHalf ? Math.Sign(dx) * (Math.Abs(dx) - xHalf) : 0;
            double yGap = Math.Max(0, Math.Abs(dy) - fovHeight / 2);
            nearest = new NearestProductPlace(observation.WorkpieceName, observation.ProductX, observation.ProductY, xGap, yGap);
        }
        // 축 오프셋 원인 줄(R5P1)이 있으면 그 줄이 X 원인을 이미 설명하므로 X 줄은 빼고 Y 줄만 더한다.
        IReadOnlyList<RunCheckCauseLine> causeLines = offsetLine is null ? viewLines : [offsetLine, .. viewLines.Where(line => line.Key.StartsWith("Alarm.BandCauseViewY", StringComparison.Ordinal))];
        return new RunCheckItem(code, ProjectDocumentDiagnosticSeverity.Error, [StepName(sequence, step), cameraPart.Name], stepTarget, fixes, detail) { Notes = notes, NearestProduct = nearest, CauseLines = causeLines };
    }

    // R5N1: 촬영 때 제품이 없는데 그 유닛에 투입 위치 스텝 · 앞 유닛에서 받기 · 고정 지그 제품이 모두 없으면, 카메라 · 축 값이 아니라 제품이 들어올 곳이 없는 것이 원인이다.
    // 해당하지 않거나 고칠 자리를 못 구하면 null(기존 알람 동작).
    private static RunCheckItem? FromNoProductSource(MachineProjectDocument project, SequenceDefinition sequence, SequenceStepDefinition step, RunCheckTarget target, List<string> arguments, string detail)
    {
        if (sequence.UnitId is not { Length: > 0 } unitId
            || project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item is not null && item.Id == unitId) is not { } unit
            || !string.IsNullOrEmpty(unit.ReceiveFromUnitId) || unit.FixedJigEnabled == true
            || project.Sequences.Any(item => item is not null && item.UnitId == unitId
                && item.Steps.Any(other => other is not null && other.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.FeedWorkpiece))) return null;
        var parts = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).ToList();
        if (parts.Any(part => part.Kind == LayoutComponentKind.Workpiece)) return null;

        var cameraPart = CameraPartOf(project, step.TargetId);
        var carrier = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor)
            ?? parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));
        RunCheckFix primary;
        if (carrier is not null)
        {
            // 준비 점검의 [투입 위치 추가]와 같은 제안 부품: 컨베이어는 왼쪽 끝, 회전 테이블은 반지름 위.
            double radius = carrier.Kind == LayoutComponentKind.RotaryStage ? project.Devices.FirstOrDefault(device => device.IndexTable?.RotaryStageComponentId == carrier.Id)?.IndexTable?.Radius ?? 0 : 0;
            var proposal = new LayoutComponentDefinition
            {
                Kind = LayoutComponentKind.FeedPosition,
                UnitId = unitId,
                MaterialConveyorId = carrier.Id,
                Transform = new Transform2D { X = carrier.Kind == LayoutComponentKind.Conveyor ? carrier.Transform.X - carrier.Size.Width / 2 : carrier.Transform.X + radius, Y = carrier.Transform.Y },
                Size = new Size2D { Width = 80, Height = 40 }
            };
            primary = new RunCheckFix(RunCheckFixKind.AddComponent, "AddFeedPositionAlarm", [], new RunCheckTarget(RunCheckTargetKind.Unit, unitId, sequence.Id), $"feed:{unitId}", null, proposal);
        }
        else
        {
            var camera = cameraPart is null ? null : project.Devices.FirstOrDefault(device => device.Id == step.TargetId)?.Camera;
            if (cameraPart is null || camera is null) return null;
            // 알람 시점 카메라 시야 중심. shortcut: 축에 단 카메라는 홈 위치 기준 자리로 본다, 알람 때 축 위치를 알람 항목이 받으면 그 값으로 바꾼다.
            var (centerX, centerY) = LayoutMountResolver.ResolveCameraPosition(project.Layouts.SelectMany(layout => layout.Components).ToArray(), LayoutMountResolver.AxisPositions(project.Axes, []), cameraPart, camera, cameraPart.Transform.X);
            primary = new RunCheckFix(RunCheckFixKind.SetValue, "TurnOnFixedJig", [], new RunCheckTarget(RunCheckTargetKind.Unit, unitId, sequence.Id, "FixedJig"), $"{Format(Math.Round(centerX, 1))};{Format(Math.Round(centerY, 1))}");
        }

        var fixes = new List<RunCheckFix> { primary };
        if (cameraPart is not null) fixes.Add(GoTo("GoToComponent", new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id)));
        fixes.Add(GoTo("GoToStep", target));
        return new RunCheckItem("Alarm.CameraTriggerFailed", ProjectDocumentDiagnosticSeverity.Error, arguments, target, fixes, detail)
        {
            CauseLines = [new RunCheckCauseLine("Alarm.BandCauseNoProductSource", [], carrier is not null ? "Alarm.BandCauseNoProductSourceFeed" : "Alarm.BandCauseNoProductSourceJig", [])]
        };
    }

    private static string Mm(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    // 카메라 유닛의 고정 지그 제품(같은 UnitId의 Workpiece)이 axisId 축의 이송대(LinearStage)에 얹혀 있는지.
    private static bool JigRidesAxis(MachineProjectDocument project, LayoutComponentDefinition cameraPart, string axisId)
    {
        var parts = project.Layouts.SelectMany(layout => layout.Components).ToList();
        var stageIds = parts.Where(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId).Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
        return parts.Any(part => part.Kind == LayoutComponentKind.Workpiece && string.Equals(part.UnitId, cameraPart.UnitId, StringComparison.Ordinal)
            && part.MountedOnComponentId is { } mountedOn && stageIds.Contains(mountedOn));
    }

    public static RunCheckItem FromAxisAlarm(MachineProjectDocument project, string axisId, bool driveAlarm)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(axisId);
        var part = FaultPart(project, axisId);
        return FaultItem(driveAlarm ? "Alarm.AxisDriveAlarm" : "Alarm.AxisError", part, axisId, PartName(part, axisId), [], $"Axis {axisId} drive alarm={driveAlarm}");
    }

    public static RunCheckItem FromCylinderFault(MachineProjectDocument project, string componentId)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(componentId);
        var part = FaultPart(project, componentId);
        return FaultItem("Alarm.CylinderFault", part, componentId, PartName(part, componentId), [], $"Cylinder {componentId} fault");
    }

    // 엔진 런타임 이벤트(외부 검사 타임아웃 · 실패, AI 생성 타임아웃 · 실패)를 알람 항목으로 바꾼다. 모르는 코드와 같은 타임아웃의 중복 FailedClosed는 null.
    public static RunCheckItem? FromRuntimeEvent(MachineProjectDocument project, string eventCode, string message)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(eventCode);
        ArgumentNullException.ThrowIfNull(message);
        const string timedOutPrefix = "Automatic external inspection timed out";
        if (eventCode == "AutomaticExternalInspectionFailedClosed" && message.StartsWith(timedOutPrefix, StringComparison.Ordinal)) return null;
        string? code = eventCode switch
        {
            "AutomaticExternalInspectionTimedOut" => "Alarm.ExternalInspectionTimedOut",
            "AutomaticExternalInspectionFailedClosed" => "Alarm.ExternalInspectionFailedClosed",
            "ImageGenerationTimedOut" => "Alarm.ImageGenerationTimedOut",
            "ImageGenerationFailed" => "Alarm.ImageGenerationFailed",
            _ => null
        };
        if (code is null) return null;

        // shortcut: 엔진 이벤트 메시지의 키=값을 읽는다, 이벤트가 구조화된 필드를 가지면 그 필드로 바꾼다.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string piece in message.Split("; "))
        {
            int equals = piece.IndexOf('=');
            if (equals <= 0) continue;
            string key = piece[..equals];
            values[key[(key.LastIndexOf(' ') + 1)..]] = piece[(equals + 1)..].Trim().TrimEnd('.');
        }
        string cameraValue = values.GetValueOrDefault("camera", "");
        if (cameraValue.Length == 0 && message.IndexOf("camera '", StringComparison.Ordinal) is int quoted and >= 0)
        {
            int start = quoted + "camera '".Length, end = message.IndexOf('\'', start);
            if (end > start) cameraValue = message[start..end];
        }

        bool external = code.StartsWith("Alarm.ExternalInspection", StringComparison.Ordinal);
        var cameraPart = cameraValue.Length == 0 ? null : project.Layouts.SelectMany(layout => layout.Components).Where(part => part.BehaviorBindingId == cameraValue)
            .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault();
        SequenceStepDefinition? step = null;
        SequenceDefinition? sequence = null;
        if (external && values.TryGetValue("sequence", out string? sequenceId) && values.TryGetValue("step", out string? stepId))
        {
            sequence = project.Sequences.FirstOrDefault(item => item is not null && item.Id == sequenceId);
            step = sequence?.Steps.FirstOrDefault(item => item is not null && item.Id == stepId);
        }

        var cameraTarget = cameraPart is null ? null : new RunCheckTarget(RunCheckTargetKind.Component, cameraPart.Id);
        var target = step is not null ? new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence!.Id) : cameraTarget ?? new RunCheckTarget(RunCheckTargetKind.Project, cameraValue.Length == 0 ? null : cameraValue);
        var fixes = new List<RunCheckFix>();
        if (external)
        {
            if (cameraTarget is not null) fixes.Add(new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenIntegrationSettings", [], cameraTarget));
            if (step is not null) fixes.Add(GoTo("GoToStep", target));
        }
        else if (cameraTarget is not null)
        {
            // 시안의 [타임아웃을 n s로 (지연보다 크게)]는 넣지 않는다: 본 프로그램에는 "생성 지연" 시험 값이 없어 n을 정할 근거가 없음 — 값을 지어내지 않음.
            fixes.Add(new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenImageGeneration", [], cameraTarget));
            fixes.Add(new RunCheckFix(RunCheckFixKind.OpenSettings, "UseSyntheticInput", [], cameraTarget));
            fixes.Add(GoTo("GoToComponent", cameraTarget));
        }

        string name = cameraPart is null ? cameraValue : PartName(cameraPart, cameraValue);
        List<string> arguments = code.EndsWith("TimedOut", StringComparison.Ordinal) ? [name, Seconds(values, "elapsedMs"), Seconds(values, "limitMs")] : [name];
        return new RunCheckItem(code, ProjectDocumentDiagnosticSeverity.Error, arguments, target, fixes, message);
    }

    private static string Seconds(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double milliseconds) ? Format(milliseconds / 1000) : "";

    internal static RunCheckItem FaultItem(string code, LayoutComponentDefinition? part, string targetId, string name, List<RunCheckFix> fixes, string detail)
    {
        var target = part is null ? new RunCheckTarget(RunCheckTargetKind.Project, targetId) : new RunCheckTarget(RunCheckTargetKind.Component, part.Id);
        if (part is not null) fixes.Add(GoTo("GoToComponent", target));
        return new RunCheckItem(code, ProjectDocumentDiagnosticSeverity.Error, [name], target, fixes, detail);
    }

    // 이름이 비면 부품(또는 대신 받은 장치 · 축 · 채널) ID를 인자 하나로 넘긴다. Studio가 문구를 만들 때 화면 이름으로 바꾼다(RunCheckItem 인자 규칙).
    internal static string PartName(LayoutComponentDefinition? part, string fallback) => part is null ? fallback : string.IsNullOrWhiteSpace(part.Name) ? part.Id : part.Name;

    // 부품 ID → 장치 · 축 ID(BehaviorBindingId) → 채널 ID를 가진 장치 · 축의 부품 순으로 찾는다.
    internal static LayoutComponentDefinition? FaultPart(MachineProjectDocument project, string targetId)
    {
        var parts = project.Layouts.SelectMany(layout => layout.Components).OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).ToList();
        var found = parts.FirstOrDefault(part => part.Id == targetId) ?? parts.FirstOrDefault(part => part.BehaviorBindingId == targetId);
        if (found is not null) return found;
        var owners = project.Devices.Where(device => DeviceChannels(device).Contains(targetId)).Select(device => device.Id)
            .Concat(project.Axes.Where(axis => AxisChannels(axis).Contains(targetId)).Select(axis => axis.Id)).ToHashSet(StringComparer.Ordinal);
        return parts.FirstOrDefault(part => part.BehaviorBindingId is { } binding && owners.Contains(binding));
    }

    // 장치가 내는(구동하는) 채널. 여기에 든 입력을 기다리다 멈춘 알람에는 [트리거 입력 보내기]를 내지 않는다.
    // 로봇 위치 도달 · 흡착 확인과 인덱스 테이블 위치 도달 · 원점은 장치가 켜는 입력이라 함께 넣는다(예전에는 빠져 흡착 · 위치 도달 알람을 트리거 입력으로 오진했다).
    // I/O 블록이 아닌 장치의 채널 목록도 장치 소유로 본다.
    private static IEnumerable<string?> DeviceChannels(DeviceDefinition device) =>
    [
        device.Sensor?.OutputChannelId,
        device.Cylinder?.ExtendCommandChannelId, device.Cylinder?.ExtendedSensorChannelId, device.Cylinder?.RetractedSensorChannelId,
        device.Conveyor?.RunCommandChannelId, device.Conveyor?.ReverseCommandChannelId,
        device.Robot?.InPositionChannelId, device.Robot?.GrippedChannelId,
        device.IndexTable?.InPositionChannelId, device.IndexTable?.HomeChannelId,
        .. (device.Kind is DeviceKind.IoBlock or DeviceKind.Camera ? Enumerable.Empty<string>() : device.ChannelIds)
    ];

    private static IEnumerable<string?> AxisChannels(VirtualAxisDefinition axis) =>
        [axis.DriveSignals?.ServoOnChannelId, axis.DriveSignals?.InPositionChannelId, axis.DriveSignals?.AlarmChannelId, axis.DriveSignals?.HomedChannelId];

    private static int? TimeoutFix(MachineProjectDocument project, SequenceDefinition sequence, SequenceStepDefinition step)
    {
        var parts = PartsOfUnit(project, sequence);
        var sensor = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.DigitalSensor && DeviceOf(project, part)?.Sensor?.OutputChannelId == step.TargetId);
        var feed = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.FeedPosition);
        var conveyor = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && DeviceOf(project, part)?.Conveyor?.SpeedUnitsPerSecond > 0);
        if (sensor is null || feed is null || conveyor is null) return null;
        double arrival = Math.Abs(sensor.Transform.X - feed.Transform.X) / DeviceOf(project, conveyor)!.Conveyor!.SpeedUnitsPerSecond;
        if (feed.MaterialConveyorId is { } carrierId
            && parts.FirstOrDefault(part => part.Id == carrierId && part.Kind == LayoutComponentKind.Conveyor) is { } carrier
            && DeviceOf(project, carrier) is { Conveyor: { } transport } device
            && double.TryParse(device.Properties?.GetValueOrDefault("materialProductLengthMm"), NumberStyles.Float, CultureInfo.InvariantCulture, out var length)
            && double.IsFinite(length) && length > 0)
        {
            if (ExplicitForwardSensorArrival(project, sequence, step, feed, carrier, transport, sensor, length) is not { } forwardArrival
                || step.TimeoutMs >= (forwardArrival - .05) * 1000) return null;
            arrival = forwardArrival;
        }
        double seconds = Math.Ceiling(arrival) + 1;
        return seconds <= 120 && seconds * 1000 > step.TimeoutMs ? (int)seconds : null;
    }

    private static double? ExplicitForwardSensorArrival(MachineProjectDocument project, SequenceDefinition sequence, SequenceStepDefinition step,
        LayoutComponentDefinition feed, LayoutComponentDefinition carrier, ConveyorDefinition transport, LayoutComponentDefinition sensor, double length)
    {
        if (carrier.Transform.RotationDegrees != 0 || sensor.Transform.RotationDegrees != 0
            || !double.IsFinite(transport.SpeedUnitsPerSecond) || transport.SpeedUnitsPerSecond <= 0
            || DeviceOf(project, sensor)?.Sensor is not { } detector || WaitCondition(step) is not ("true" or "1")) return null;

        var path = StepsBefore(sequence, step);
        int feedIndex = path.FindLastIndex(item => item.Action == SequenceStepAction.FeedUnitWorkpiece && item.TargetId == sequence.UnitId
            || item.Action == SequenceStepAction.FeedWorkpiece && item.TargetId == feed.Id);
        if (feedIndex < 0) return null;
        var commands = path.Skip(feedIndex + 1).ToArray();
        if (commands.Any(item => item.Action != SequenceStepAction.SetSignal)
            || commands.LastOrDefault(item => item.TargetId == transport.RunCommandChannelId) is not { } run || WaitCondition(run) is not ("true" or "1")
            || commands.Any(item => item.TargetId == transport.ReverseCommandChannelId && WaitCondition(item) is ("true" or "1"))
            || project.Channels.Any(channel => channel.Id == transport.ReverseCommandChannelId && channel.InitialValue != 0)) return null;

        var carrierStart = carrier.Transform.X - carrier.Size.Width / 2;
        var carrierEnd = carrier.Transform.X + carrier.Size.Width / 2;
        var sensorStart = sensor.Transform.X - sensor.Size.Width / 2;
        var sensorEnd = sensor.Transform.X + sensor.Size.Width / 2;
        var detectionY = detector.DetectionCenterY ?? sensor.Transform.Y;
        if (sensorStart > carrierEnd || sensorEnd < carrierStart || feed.Transform.X < carrierStart || feed.Transform.X > sensorEnd + length / 2
            || Math.Abs(feed.Transform.Y - detectionY) > sensor.Size.Height / 2) return null;

        var arrival = Math.Max(0, sensorStart - length / 2 - feed.Transform.X) / transport.SpeedUnitsPerSecond;
        return arrival + Math.Max(0, detector.OnDelayMilliseconds) / 1000d;
    }

    private static List<LayoutComponentDefinition> PartsOfUnit(MachineProjectDocument project, SequenceDefinition sequence) =>
        sequence.UnitId is null ? [] : project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == sequence.UnitId)
            .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).ToList();

    // R371: 연동 늦음(응답 제한 초과) 알람의 원인이 응답 지연이고 지연 ≥ 응답 제한이면 [응답 제한을 n s로 (지연 d s보다 크게)]. n = 올림(지연) + 1.
    // 스텝 타임아웃(SetTimeout)과 달리 그 카메라의 insp.timeout(Inspection.TimeoutSeconds, 1~120)을 바꾼다. 해당하지 않거나 n이 120을 넘으면 null.
    public static RunCheckFix? ResponseLimitFix(MachineProjectDocument project, string cameraId, double delaySeconds)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!double.IsFinite(delaySeconds) || CameraPartOf(project, cameraId) is not { } part
            || project.Devices.FirstOrDefault(device => device.Id == cameraId)?.Camera?.Inspection is not { } inspection
            || delaySeconds < inspection.EffectiveTimeoutSeconds) return null;
        double limit = Math.Ceiling(delaySeconds) + 1;
        if (limit > 120) return null;
        return new RunCheckFix(RunCheckFixKind.SetValue, "SetInspectionTimeout", [Format(delaySeconds), Format(limit)],
            new RunCheckTarget(RunCheckTargetKind.Component, part.Id, null, "Inspection.TimeoutSeconds"), Format(limit));
    }

    private static LayoutComponentDefinition? CameraPartOf(MachineProjectDocument project, string deviceId) =>
        project.Devices.Any(device => device.Id == deviceId && device.Camera is not null)
            ? project.Layouts.SelectMany(layout => layout.Components).Where(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == deviceId)
                .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault()
            : null;

    private static DeviceDefinition? DeviceOf(MachineProjectDocument project, LayoutComponentDefinition part) =>
        project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

    private static RunCheckTarget StepTarget(SequenceStepDefinition step, string sequenceId, string field) => new(RunCheckTargetKind.Step, step.Id, sequenceId, field);

    // 이름이 빈 스텝은 스텝 ID 대신 "#NN"(점검 창과 같은 규칙).
    private static string StepName(SequenceDefinition? sequence, SequenceStepDefinition step) => RunCheckItemBuilder.StepText(sequence, step);

    private static RunCheckFix GoTo(string code, RunCheckTarget target) => new(RunCheckFixKind.GoToTarget, code, [], target);

    private static RunCheckFix SetValue(string code, RunCheckTarget target, string value, string? acceptedRange, IReadOnlyList<string> arguments) =>
        new(RunCheckFixKind.SetValue, code, arguments, target, value, acceptedRange);

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
