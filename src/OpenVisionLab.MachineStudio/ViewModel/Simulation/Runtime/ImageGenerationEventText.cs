using System.Globalization;
using System.Text.RegularExpressions;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 촬영마다 생성하는 이미지 기다림이 닫힐 때 엔진이 내는 원문을 화면 문구로 옮긴다(실행 로그 · 타임라인 · 실행 기록의 보관 장면 공용).
/// 대상 원문은 "Image generation failed: camera=…; acquisition=…; message=코드: 사유", "Image generation timed out: …; camera=…; …; limitMs=…."와
/// "Automatic sequence '…' was aborted after the image generation closed."다.
/// 카메라는 장치 "이름 · 화면 태그"(ScreenNames.Device), 시퀀스는 유닛 이름(ScreenNames.Sequence)으로 보이고 촬영 ID와 오류 코드는 넣지 않는다.
/// 엔진 원문은 바꾸지 않는다(시험과 실행 기록이 읽는다). 원문은 도움말 · 진단 기록 · 파일 로그에 그대로 남는다.
/// 레시피를 모르면 이름을 찾을 수 없으므로 null을 돌려주고, 호출한 쪽이 원래 처리를 쓴다.
/// </summary>
internal static class ImageGenerationEventText
{
    // shortcut: FixedStepSimulationEngine의 문구 형식(ApplyGeneratedImage · FailImageGenerationTimeout · CloseImageGeneration)에 의존한다.
    // 엔진 이벤트가 카메라 · 사유를 따로 가지게 되면 그 값으로 바꾼다.
    private static readonly Regex Failed = new(
        @"^Image generation failed: camera=(?<camera>[^;]*); acquisition=[^;]*; message=(?<message>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex TimedOut = new(
        @"^Image generation timed out: .*?\bcamera=(?<camera>[^;]*);.*\blimitMs=(?<limit>\d+(?:\.\d+)?)\.?$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex Aborted = new(
        @"^Automatic sequence '(?<sequence>[^']*)' was aborted after the image generation closed\.$",
        RegexOptions.CultureInvariant);

    // 생성 쪽 실패 사유는 "코드: 사유"(ImageGenerationWorkflow.SendFailureAsync)다. 코드는 화면에 쓰지 않는다.
    private static readonly Regex CodedReason = new(
        @"^(?<code>[A-Za-z][\w.\-]*):(?: (?<reason>.*))?$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    internal static string? TryLocalize(string? message, MachineProjectDocument? project)
    {
        if (project is null || string.IsNullOrEmpty(message))
        {
            return null;
        }

        if (Failed.Match(message) is { Success: true } failed)
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                T("Runtime.AlarmMessage.ImageGenerationFailed"),
                ScreenNames.Device(project, failed.Groups["camera"].Value),
                Reason(project, failed.Groups["message"].Value));
        }

        if (TimedOut.Match(message) is { Success: true } timedOut
            && double.TryParse(timedOut.Groups["limit"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var limitMilliseconds))
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                T("Runtime.AlarmMessage.ImageGenerationTimedOut"),
                ScreenNames.Device(project, timedOut.Groups["camera"].Value),
                (limitMilliseconds / 1000).ToString("0.#", CultureInfo.CurrentCulture));
        }

        if (Aborted.Match(message) is { Success: true } aborted)
        {
            var sequenceId = aborted.Groups["sequence"].Value;
            return string.Format(
                CultureInfo.CurrentCulture,
                T("Runtime.ImageGenerationRunAborted"),
                sequenceId.Length == 0 ? T("ScreenName.Run") : ScreenNames.Sequence(project, sequenceId));
        }

        return null;
    }

    // 사유만 보인다. 판정 불가(ImageNotJudgeable)는 사유도 코드이므로 실행 기록의 다시 판정과 같은 "판정 불가: …" 문구로 바꾼다.
    // 그 밖의 사유는 생성 프로그램이 쓴 글이며, 섞인 장치 · 시퀀스 ID만 이름으로 바꾼다.
    private static string Reason(MachineProjectDocument project, string message)
    {
        var text = message.Trim();
        if (CodedReason.Match(text) is { Success: true } coded)
        {
            var reason = coded.Groups["reason"].Value.Trim();
            if (coded.Groups["code"].Value == "ImageNotJudgeable")
            {
                var reasonText = OpenVisionLanguageService.T("RunHistory.Reinspect.Reason." + reason, string.Empty, string.Empty);
                return string.Format(
                    CultureInfo.CurrentCulture,
                    T("RunHistory.Reinspect.NotMeasurable"),
                    reasonText.Length > 0 ? reasonText : T("RunHistory.Reinspect.Reason.Unknown"));
            }

            text = reason;
        }

        return text.Length == 0 ? T("RunHistory.Missing") : ScreenNames.ReplaceIds(project, text);
    }

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
