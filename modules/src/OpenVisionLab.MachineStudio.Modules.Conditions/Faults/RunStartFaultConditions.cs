using OpenVisionLab.Machine.Extensibility;
using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: "실행 시작 확인" 창의 이상 조건 줄(목록 · 응답 지연 경고)을 만들고 모두 해제한다.
/// 원천: 앱 막대 배지와 같다. 켜 둔 고장(FaultManager.ActiveFaults)과 기본값과 다른 비전 응답 조건(VisionConditions)이며, 비전 항목은 ActiveCount와 같은 기준이다.
/// </summary>
internal static class RunStartFaultConditions
{
    /// <summary>켜 둔 고장 문구와, 기본과 다른 비전 응답 조건(응답 결과 · 응답 지연 · 요청 거부 · 연결 끊김)을 이 순서로 한 줄씩 돌려준다. 지연 값은 별도 경고 줄에 쓴다.</summary>
    public static IReadOnlyList<string> Build(EquipmentFaultsViewModel faults)
    {
        // 엔진에 걸린 조건과 편집 중에 켜 둔 보류 조건을 함께 장치 이름으로 적는다(보류 조건만 있을 때 "이상 조건 없음"으로 보이던 문제).
        var lines = faults.ConditionLines().ToList();
        var vision = faults.VisionConditions;
        if (vision.ResponseMode != InspectionResponseMode.FollowRecipe)
        {
            var modeName = vision.ResponseModes.First(option => option.Mode == vision.ResponseMode).Name;
            lines.Add($"{OpenVisionLanguageService.T("Verify.VisionResetNameMode")}: {modeName}");
        }

        if (vision.DelaySeconds > VisionResponseConditionsViewModel.DefaultDelaySeconds) lines.Add(OpenVisionLanguageService.T("Verify.VisionResetNameDelay"));
        if (vision.RejectRequest) lines.Add(OpenVisionLanguageService.T("Verify.VisionResetNameReject"));
        if (vision.NeverConnected) lines.Add(OpenVisionLanguageService.T("Verify.VisionResetNameDisconnect"));
        return lines;
    }

    /// <summary>응답 지연이 기본값보다 크면 "응답 지연 {d} s (기본 0.8 s)", 아니면 null.</summary>
    public static string? DelayWarning(EquipmentFaultsViewModel faults)
    {
        var delay = faults.VisionConditions.DelaySeconds;
        var defaultDelay = VisionResponseConditionsViewModel.DefaultDelaySeconds;
        return delay > defaultDelay
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.CondDelay"), delay.ToString("0.#", CultureInfo.CurrentCulture), defaultDelay.ToString("0.#", CultureInfo.CurrentCulture))
            : null;
    }

    /// <summary>[이상 조건 모두 해제]. 고장 전부 해제(비동기 명령)와 비전 응답 조건 기본값 복원을 부른다. 각 명령이 지금 실행할 수 없으면 건너뛴다.</summary>
    public static void Clear(EquipmentFaultsViewModel faults)
    {
        if (faults.ClearAllCommand.CanExecute(null)) faults.ClearAllCommand.Execute(null);
        // 엔진에 아직 보내지 않은 보류 조건만 있으면 ClearAll은 꺼져 있다. 띠의 [모두 해제]와 같은 명령으로 보류 조건도 지운다.
        else if (faults.ConditionLines().Count > 0 && faults.QuickClearAllCommand.CanExecute(null)) faults.QuickClearAllCommand.Execute(null);
        if (faults.ResetVisionConditionsCommand.CanExecute(null)) faults.ResetVisionConditionsCommand.Execute(null);
    }
}
