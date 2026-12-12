using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.Machine.Sequence.Extensions
{
    internal sealed class MarkWorkpieceStepHandler : ISequenceStepHandler
    {
        public SequenceStepAction Action => SequenceStepAction.MarkWorkpiece;

        public Compilation.CompiledSequenceStep? Compile(SequenceStepCompileContext context)
        {
            var source = context.Source;
            var camera = context.RequireTarget();
            if (camera is not null) context.ValidateCamera(camera);
            context.ValidateNoTimeout();
            if (source.MarkText is not { Length: >= 1 and <= 24 } text || text.Any(character => character is not (>= 'A' and <= 'Z') and not (>= '0' and <= '9') and not '-'))
            {
                context.AddError(Compilation.SequenceCompilationErrorCode.UnexpectedParameter, "Virtual marking requires 1–24 uppercase letters, digits or hyphens.");
                return null;
            }
            return camera is not null ? new Compilation.MarkWorkpieceStep(source.Id, context.Name, camera, text, context.NextStepId, context.ErrorStepId) : null;
        }
    }

    internal sealed class CorrectPoseStepHandler : ISequenceStepHandler
    {
        public SequenceStepAction Action => SequenceStepAction.CorrectPose;

        public Compilation.CompiledSequenceStep? Compile(SequenceStepCompileContext context)
        {
            var source = context.Source;
            var camera = context.RequireTarget();
            if (camera is not null) context.ValidateCamera(camera);
            var timeout = context.ParseWaitTimeout();
            int maximum = source.MaxCorrections ?? 2;
            if (maximum is < 0 or > 100)
                context.AddError(Compilation.SequenceCompilationErrorCode.InvalidNumericParameter, "Maximum pose corrections must be between 0 and 100.");
            return camera is not null && timeout.HasValue && context.FailureStepId is { } failure && source.CorrectionCaptureStepId is { Length: > 0 } capture
                ? new Compilation.CorrectPoseStep(source.Id, context.Name, camera, capture, maximum, failure, context.NextStepId, context.ErrorStepId, timeout.Value) : null;
        }
    }

    internal sealed class AnalogRangeStepHandler(SequenceStepAction action) : ISequenceStepHandler
    {
        public SequenceStepAction Action => action;

        public Compilation.CompiledSequenceStep? Compile(SequenceStepCompileContext context)
        {
            int initialErrors = context.ErrorCount;
            var channel = context.RequireTarget();
            if (channel is not null && context.Targets is not null && (!context.Targets.TryGetChannelKind(channel, out var kind) || kind != OpenVisionLab.Machine.Core.Channels.ChannelKind.AnalogInput))
                context.AddError(Compilation.SequenceCompilationErrorCode.InvalidSignalKind, "Select an analog input channel.", "Sequence.AnalogInputRequired");
            if (!AnalogSequenceRange.TryParse(context.Source.Parameter, out var range))
                context.AddError(Compilation.SequenceCompilationErrorCode.InvalidNumericParameter, "Enter finite range limits with the minimum at or below the maximum.", "Sequence.AnalogRangeInvalid");

            var timeout = action == SequenceStepAction.WaitAnalogRange
                ? context.ParsePositiveTimeout()
                : TimeSpan.Zero;
            if (action == SequenceStepAction.BranchAnalogRange) context.ValidateNoTimeout();

            return channel is not null && timeout is not null && context.ErrorCount == initialErrors
                ? new Compilation.AnalogRangeStep(context.Source.Id, context.Name, channel, range, context.FailureStepId, context.NextStepId, context.ErrorStepId, timeout.Value)
                : null;
        }
    }
}

namespace OpenVisionLab.Machine.Sequence.Compilation
{
    public sealed record MarkWorkpieceStep(string Id, string Name, string CameraId, string Text, string? NextStepId, string? ErrorStepId)
        : ExtensionSequenceStep(Id, Name, NextStepId, ErrorStepId, TimeSpan.Zero)
    {
        public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.MarkWorkpiece;

        public override SequenceExecutionResult Tick(ISequenceStepExecution execution, ISequenceRuntimeContext context)
        {
            var result = context.MarkWorkpiece(CameraId, Text);
            return result.IsSuccess ? execution.Advance(this)
                : execution.RouteOrFault(this, SequenceExecutionErrorCode.WorkpieceOperationFailed, "Virtual marking failed.", result.Error);
        }
    }

    public sealed record AnalogRangeStep(string Id, string Name, string ChannelId, AnalogSequenceRange Range,
        string? FailureStepId, string? NextStepId, string? ErrorStepId, TimeSpan Timeout)
        : ExtensionSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout), IAnalogInputStep
    {
        private const string LastInRangeKey = "analog.lastInRange";

        public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.AnalogRange;
        public bool IsBranch => FailureStepId is not null;
        [System.Text.Json.Serialization.JsonIgnore]
        public override string? BranchStepId => FailureStepId;

        // 아날로그 범위: 대기형은 범위 안 값이 나올 때까지 머물고, 분기형은 한 번 읽어 범위 안이면 OK(NextStepId), 밖이면 NG(FailureStepId)로 간다.
        // 비교 기록은 첫 틱 · 결과가 바뀐 틱 · 분기 · 시간 초과 틱에만 남긴다. 직전 결과는 실행 프레임 단위로 둔다(등록 전과 같은 범위).
        public override SequenceExecutionResult Tick(ISequenceStepExecution execution, ISequenceRuntimeContext context)
        {
            var observed = context.ReadAnalogInput(ChannelId);
            if (observed is { } sample && !double.IsFinite(sample)) observed = null;
            bool? inRange = observed is { } value ? Range.Contains(value) : null;
            if (IsBranch || execution.IsFirstTick || execution.GetState<bool?>(LastInRangeKey) != inRange
                || Timeout > TimeSpan.Zero && execution.ElapsedInStep >= Timeout)
            {
                context.RecordAnalogComparison(ChannelId, Name, observed, Range.Minimum, Range.Maximum, inRange);
                execution.SetState(LastInRangeKey, inRange);
            }

            if (inRange == true) return execution.Advance(this);
            if (!IsBranch) return execution.Wait(this);
            return inRange == false ? execution.AdvanceTo(this, FailureStepId)
                : execution.RouteOrFault(this, SequenceExecutionErrorCode.SignalReadFailed, "No analog input value was observed.");
        }
    }

    public sealed record CorrectPoseStep(string Id, string Name, string CameraId, string CaptureStepId, int MaxCorrections,
        string FailureStepId, string? NextStepId, string? ErrorStepId, TimeSpan Timeout)
        : ExtensionSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
    {
        private const string ActiveCorrectionKey = "pose.active";

        public override CompiledSequenceStepKind Kind => CompiledSequenceStepKind.CorrectPose;
        [System.Text.Json.Serialization.JsonIgnore]
        public override string? BranchStepId => FailureStepId;

        // 측정 자세 보정: 측정값이 허용 범위 밖이면 X · θ 축을 보정 이동하고 촬영 단계로 되돌아간다. 최대 횟수를 넘기면 NG 갈래로 간다.
        public override SequenceExecutionResult Tick(ISequenceStepExecution execution, ISequenceRuntimeContext context)
        {
            var countKey = "pose.count:" + Id;
            if (execution.ActionIssued && execution.GetState<SequencePoseCorrection>(ActiveCorrectionKey) is { } moving)
            {
                var x = context.ReadAxisMotionState(moving.XAxisId);
                var theta = context.ReadAxisMotionState(moving.ThetaAxisId);
                if (!x.IsSuccess || !theta.IsSuccess || x.State == SequenceAxisMotionState.Faulted || theta.State == SequenceAxisMotionState.Faulted)
                    return execution.RouteOrFault(this, SequenceExecutionErrorCode.AxisFaulted, "Measured correction motion failed.", x.Error ?? theta.Error);
                if (x.State != SequenceAxisMotionState.Completed || theta.State != SequenceAxisMotionState.Completed) return execution.Wait(this);
                execution.RemoveState(ActiveCorrectionKey);
                return execution.AdvanceTo(this, CaptureStepId);
            }
            if (!execution.TryGetCameraAcquisition(CameraId, out var acquisition))
                return execution.RouteOrFault(this, SequenceExecutionErrorCode.VisionResultNotTriggered, "Pose correction requires this sequence's camera acquisition.");
            var read = context.ReadPoseCorrection(CameraId, acquisition);
            if (read.IsWaiting) return execution.Wait(this);
            if (!read.IsSuccess || read.Correction is not { } correction)
                return execution.RouteOrFault(this, SequenceExecutionErrorCode.VisionResultFaulted, "Pose measurement is not eligible for motion.", read.Error);
            int count = execution.GetState<int>(countKey);
            if (correction.WithinTolerance || count >= MaxCorrections)
            {
                context.RecordPoseCorrectionResult(CameraId, acquisition, correction.WithinTolerance,
                    !correction.WithinTolerance && !string.Equals(FailureStepId, NextStepId, StringComparison.Ordinal));
                execution.RemoveState(countKey);
                return correction.WithinTolerance ? execution.Advance(this) : execution.AdvanceTo(this, FailureStepId);
            }
            var move = context.RequestPoseCorrection(correction);
            if (!move.IsSuccess) return execution.RouteOrFault(this, SequenceExecutionErrorCode.AxisMoveFailed, "Measured correction was rejected before motion.", move.Error);
            execution.SetState(countKey, count + 1);
            execution.SetState(ActiveCorrectionKey, correction);
            execution.ActionIssued = true;
            return execution.Wait(this);
        }
    }
}
