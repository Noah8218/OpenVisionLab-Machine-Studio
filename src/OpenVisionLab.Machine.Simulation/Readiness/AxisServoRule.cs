using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>서보 ON 출력이 꺼진 원인. OffStep = 경로에서 마지막으로 끈 SetSignal 스텝(없으면 null), InitialOff = 채널 처음 값이 0이라 꺼져 있음.</summary>
internal sealed record AxisServoOff(string AxisId, string ChannelId, SequenceStepDefinition? OffStep, bool InitialOff);

/// <summary>
/// 역할: 축 이동 스텝 앞에서 그 축의 서보 ON 출력이 꺼져 있는지 찾고, 켜는 고칠 길을 만든다.
/// 흐름: 축의 서보 채널 확인 → 스텝 앞 경로에서 그 채널의 마지막 SetSignal 값 확인 → 쓰기가 없으면 채널 처음 값 확인 → 고칠 길 구성.
/// 상태: 없음(static). 프로젝트를 읽기만 한다.
/// 연관 클래스: RunCheckItemBuilder(점검), RunAlarmItemBuilder(알람), RunCauseStepResolver(경로 PathTo).
/// </summary>
internal static class AxisServoRule
{
    /// <summary>알람 문맥 오류 메시지에서 서보 꺼짐을 알아보는 축 명령 코드 이름.</summary>
    internal const string ServoOffReason = "ServoOff";

    internal static AxisServoOff? Find(MachineProjectDocument project, SequenceDefinition sequence, string stepId, string axisId)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sequence);
        string? channelId = project.Axes.FirstOrDefault(axis => axis.Id == axisId)?.DriveSignals?.ServoOnChannelId;
        if (string.IsNullOrEmpty(channelId)) return null;

        IEnumerable<SequenceStepDefinition> before;
        if (RunCauseStepResolver.PathTo(sequence, stepId) is { } path) before = path.Take(path.Count - 1);
        else before = sequence.Steps.Where(item => item is not null).TakeWhile(item => item.Id != stepId);

        var lastWrite = before.LastOrDefault(item => item.Action == SequenceStepAction.SetSignal && item.TargetId == channelId && ParseBool(item.Parameter) is not null);
        if (lastWrite is not null) return ParseBool(lastWrite.Parameter) == false ? new AxisServoOff(axisId, channelId, lastWrite, false) : null;
        return project.Channels.FirstOrDefault(channel => channel.Id == channelId)?.InitialValue == 0 ? new AxisServoOff(axisId, channelId, null, true) : null;
    }

    internal static IReadOnlyList<RunCheckFix> Fixes(MachineProjectDocument project, SequenceDefinition sequence, AxisServoOff servo)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(servo);
        if (servo.OffStep is { } step)
        {
            var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id, "Parameter");
            string name = RunCheckItemBuilder.StepText(sequence, step); // 이름이 빈 스텝은 스텝 ID 대신 "#NN"
            return
            [
                new RunCheckFix(RunCheckFixKind.SetValue, "SetServoOn", [name, "OFF", "ON"], target, "true"),
                new RunCheckFix(RunCheckFixKind.GoToTarget, "GoToCauseStep", [], target with { Field = null })
            ];
        }

        if (!servo.InitialOff) return [];
        // 이름이 빈 채널은 채널 ID를 넘기고 Studio가 "장치 이름 · 채널 태그"로 바꾼다(RunCheckItem 인자 규칙).
        string channelName = project.Channels.FirstOrDefault(channel => channel.Id == servo.ChannelId)?.Name is { Length: > 0 } text ? text : servo.ChannelId;
        return [new RunCheckFix(RunCheckFixKind.SetValue, "SetServoOnInitial", [channelName, "0", "1"],
            new RunCheckTarget(RunCheckTargetKind.Setting, servo.ChannelId, Field: "Channel.InitialValue"), "1")];
    }

    private static bool? ParseBool(string text) => text.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
}
