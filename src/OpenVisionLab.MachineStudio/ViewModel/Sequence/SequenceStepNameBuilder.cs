using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// spec5 7.10 자동 스텝 이름. nameMode "auto"인 스텝의 이름을 대상 · 동작으로 다시 만든다.
/// 장치 이름이 34자를 넘으면 33자 + "…", 전체가 60자를 넘으면 57자 + "…". 대상이 없으면 "대상 미지정".
/// 규칙에 없는 동작(분기 · 하위 시퀀스 · 유닛 간 이송 등)은 null을 돌려주어 현재 이름을 그대로 둔다.
/// 실린더 전진 명령 출력(대상의 CylinderName이 있음)은 "〈실린더〉 전진 명령"(ON) · "〈실린더〉 후진 명령"(OFF)으로 만든다.
/// </summary>
internal static class SequenceStepNameBuilder
{
    internal const int DeviceNameLimit = 34;
    internal const int FullNameLimit = 60;

    internal static string? Build(SequenceStepDefinition step, IReadOnlyList<SequenceAuthoringTarget> targets,
        IReadOnlyList<SequenceAuthoringTarget> workpieceTargets, IReadOnlyList<VirtualAxisDefinition> axes)
    {
        string pattern;
        string device;
        switch (step.Action)
        {
            case SequenceStepAction.MoveAxis:
                return MoveName(Device(step.TargetId, targets), axes.FirstOrDefault(axis => axis.Id == step.TargetId), step.Parameter, step.TeachingPositionName);
            case SequenceStepAction.WaitAxisDone: pattern = "Seq.AutoName.WaitAxis"; device = Device(step.TargetId, targets); break;
            case SequenceStepAction.SetSignal when targets.FirstOrDefault(target => target.Id == step.TargetId) is { CylinderName.Length: > 0 } cylinder:
                pattern = Signal(step.Parameter) is false ? "Seq.AutoName.CylinderRetract" : "Seq.AutoName.CylinderExtend";
                device = Truncate(cylinder.CylinderName, DeviceNameLimit);
                break;
            // I/O 블록 출력(부저 · 램프 · 타워램프 색)은 "〈장치 화면 이름(+ 색 · 점)〉 ON/OFF"로, 스텝 추가 팝업이 붙이는 이름과 같다(SequenceAuthoringTargetCatalog.OutputNameOf).
            case SequenceStepAction.SetSignal when targets.FirstOrDefault(target => target.Id == step.TargetId) is { OutputName.Length: > 0 } output:
                pattern = Signal(step.Parameter) is false ? "SequenceGeneration.Step.light-off" : "SequenceGeneration.Step.light-on";
                device = Truncate(output.OutputName, DeviceNameLimit);
                break;
            case SequenceStepAction.SetSignal:
                pattern = Signal(step.Parameter) is false ? "Seq.AutoName.OutputOff" : "Seq.AutoName.OutputOn";
                device = Device(step.TargetId, targets);
                break;
            case SequenceStepAction.WaitSignal:
                pattern = Signal(step.Parameter) is false ? "Seq.AutoName.WaitOff" : "Seq.AutoName.WaitOn";
                // spec5 7.10: 신호 대기는 장치 이름이 아니라 신호 이름("장치 · 라벨")을 쓴다. 장치에 묶이지 않은 채널은 채널 이름.
                device = targets.FirstOrDefault(target => target.Id == step.TargetId) is { SignalName.Length: > 0 } signal
                    ? Truncate(signal.SignalName, DeviceNameLimit)
                    : Device(step.TargetId, targets);
                break;
            case SequenceStepAction.IfSignal:
                pattern = Signal(step.Parameter) is false ? "Seq.AutoName.IfOff" : "Seq.AutoName.IfOn";
                device = targets.FirstOrDefault(target => target.Id == step.TargetId) is { SignalName.Length: > 0 } ifSignal
                    ? Truncate(ifSignal.SignalName, DeviceNameLimit)
                    : Device(step.TargetId, targets);
                break;
            case SequenceStepAction.TriggerCamera: pattern = "Seq.AutoName.Capture"; device = Device(step.TargetId, targets); break;
            case SequenceStepAction.WaitVisionResult: pattern = "Seq.AutoName.Inspect"; device = Device(step.TargetId, targets); break;
            case SequenceStepAction.FeedWorkpiece:
            case SequenceStepAction.FeedUnitWorkpiece: pattern = "Seq.AutoName.Feed"; device = WorkpieceDevice(step, targets, workpieceTargets); break;
            case SequenceStepAction.EjectWorkpiece:
            case SequenceStepAction.EjectUnitWorkpiece: pattern = "Seq.AutoName.Eject"; device = WorkpieceDevice(step, targets, workpieceTargets); break;
            case SequenceStepAction.Delay:
                return Finish(Format("Seq.AutoName.Delay", step.Parameter?.Trim() ?? string.Empty));
            default: return null;
        }
        return Finish(Format(pattern, device));
    }

    internal static bool? Signal(string? parameter) => parameter?.Trim() switch
    {
        "1" => true,
        "0" => false,
        { } text when bool.TryParse(text, out bool value) => value,
        _ => null
    };

    private static string WorkpieceDevice(SequenceStepDefinition step, IReadOnlyList<SequenceAuthoringTarget> targets, IReadOnlyList<SequenceAuthoringTarget> workpieceTargets)
        => string.IsNullOrWhiteSpace(step.TargetId) && !string.IsNullOrWhiteSpace(step.WorkpieceComponentId)
            ? Device(step.WorkpieceComponentId, workpieceTargets)
            : Device(step.TargetId, targets);

    private static string Device(string? id, IReadOnlyList<SequenceAuthoringTarget> targets)
    {
        if (string.IsNullOrWhiteSpace(id)) return OpenVisionLanguageService.T("Seq.AutoName.NoTarget");
        string name = targets.FirstOrDefault(target => target.Id == id) is { } found ? SequenceAuthoringTargetCatalog.GetName(found) : id;
        return Truncate(name, DeviceNameLimit);
    }

    /// <summary>
    /// 축 이동 스텝 이름. 역할 검증 2회차(SPI 6곳 · 파우치 3곳)에서 같은 축의 이동 스텝이 모두 같은 이름이라 구분하지 못했다.
    /// 목표가 티칭 위치(고른 위치 이름, 또는 값이 위치 하나와 같음)이면 "〈축〉 · 〈위치〉 이동 명령", 아니면 "〈축〉 → 〈값〉 〈단위〉".
    /// </summary>
    internal static string MoveName(string device, VirtualAxisDefinition? axis, string? parameter, string? teachingName)
    {
        device = Truncate(device, DeviceNameLimit);
        if (TeachingName(axis, parameter, teachingName) is { } position)
            return Finish(Format("Seq.AutoName.MoveTeach", device, Truncate(position, DeviceNameLimit)));
        string unit = axis?.Unit is { Length: > 0 } axisUnit ? axisUnit : "mm";
        return Finish(Format("Seq.AutoName.Move", device, parameter?.Trim() ?? string.Empty, unit));
    }

    /// <summary>이동 목표의 티칭 위치 이름: 고른 위치 이름이 축에 있으면 그 이름, 없으면 값이 같은 위치가 하나일 때 그 이름. 아니면 null.</summary>
    internal static string? TeachingName(VirtualAxisDefinition? axis, string? parameter, string? teachingName)
    {
        if (axis?.TeachingPositions is not { Count: > 0 } positions) return null;
        if (teachingName is { Length: > 0 } && positions.ContainsKey(teachingName)) return teachingName;
        if (!double.TryParse(parameter?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return null;
        var matches = positions.Where(position => Math.Abs(position.Value - value) < 1e-9).Select(position => position.Key).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// 자동 생성이 축 이동 스텝에 붙인 고정 이름("〈축〉 원점으로 복귀" · "〈축〉 촬영 위치로 이동")인가. 지금 언어의 문구로만 견준다.
    /// 다른 언어로 만든 이름이나 nameMode가 생기기 전에 사용자가 지은 이름은 맞지 않아 그대로 남는다.
    /// </summary>
    internal static bool IsGeneratedMoveName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (string key in new[] { "SequenceGeneration.Step.home-move", "SequenceGeneration.Step.inspect-move" })
        {
            string pattern = OpenVisionLanguageService.T(key);
            int slot = pattern.IndexOf("{0}", StringComparison.Ordinal);
            if (slot < 0) continue;
            string head = pattern[..slot], tail = pattern[(slot + 3)..];
            if (name.Length > head.Length + tail.Length && name.StartsWith(head, StringComparison.Ordinal) && name.EndsWith(tail, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string Format(string key, params string[] arguments)
        => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);

    private static string Finish(string name) => Truncate(name, FullNameLimit);

    // limit자를 넘으면 앞 limit-1자 + "…".
    private static string Truncate(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "…";
}
