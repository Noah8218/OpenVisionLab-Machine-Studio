using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: "실행 시작 확인" 창의 투입 · 이미지 세트 안내 줄 문구를 프로젝트 값에서 만드는 순수 함수 모음(spec5 R5D5b · R5ZT0).
/// 원천: MaterialFlow(Enabled · TotalFeedCount)와 카메라가 쓰는 이미지 세트(ImageSets · Camera.ImageSetId · Excluded 항목 제외).
/// </summary>
public static class RunStartFeedLines
{
    /// <summary>새 레시피의 반복(투입) 기본값. 투입 장치가 없을 때 TotalFeedCount가 비어 있으면 이 값을 쓴다.</summary>
    public const int DefaultRepeatCount = 5;

    internal static string LaneSummary(int lanes, int each) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.LaneSummary"), each, (long)lanes * each);

    internal static string FeedCount(int count) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(count == 1 ? "R24.FeedCountOne" : "R24.FeedCount"), count);

    /// <summary>투입 장치가 없는 1사이클 창의 반복 안내. 값이 기본값 5이면 "반복 5회(기본값)", 아니면 "설정한 반복 n회". 투입 장치가 있거나 1사이클이 아니면 null.</summary>
    public static string? RepeatNote(MaterialFlowDefinition flow, RunStartKind kind)
    {
        if (kind != RunStartKind.OneCycle || flow.Enabled) return null;
        var count = flow.TotalFeedCount ?? DefaultRepeatCount;
        return string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(count == DefaultRepeatCount ? "Shell.Run.Dialog.RepeatDefault" : "Shell.Run.Dialog.RepeatSet"), count);
    }

    /// <summary>확인 창 [설정대로 실행] 단추 글자(spec5 R5ZT0). 투입 장치가 있으면 "설정대로 실행 (투입 n개)", 없으면 같은 수량을 "설정대로 실행 (반복 n회)"(비어 있으면 5)로 쓴다. 투입 장치가 있고 개수가 정해지지 않았으면 개수 없는 "설정대로 실행".</summary>
    public static string AsConfiguredCaption(MaterialFlowDefinition flow) => AsConfiguredCaption(flow, flow.TotalFeedCount);

    internal static string AsConfiguredCaption(MaterialFlowDefinition flow, int? effectiveCount)
    {
        if (!flow.Enabled)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.AsConfiguredRepeatOption"), flow.TotalFeedCount ?? DefaultRepeatCount);
        return effectiveCount is { } count
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.AsConfigured"), count)
            : OpenVisionLanguageService.T("Shell.Run.AsConfigured");
    }

    /// <summary>
    /// spec5 R5ZD1: 시퀀스에 외부 트리거(I/O 점 블록 디지털 입력)를 기다리는 스텝이 있으면 true. 엔진이 자동 입력하는 대상과 같은 기준이다 —
    /// HW 트리거 카메라(TriggerInputChannelId 연결)를 촬영하는 TriggerCamera 스텝, 또는 그 입력이 ON이 되기를 기다리는 WaitSignal 스텝.
    /// 센서 · 아날로그 · 시뮬레이션이 만드는 신호는 카메라 트리거 입력이 아니므로 세지 않는다.
    /// </summary>
    // shortcut: 실행할 시퀀스를 가리지 않고 프로젝트의 모든 시퀀스를 본다. 쓰지 않는 시퀀스에만 트리거 스텝이 있으면 줄이 잘못 뜬다 — 실행 시퀀스 id를 받도록 바꿀 때 고친다.
    public static bool HasExternalTriggerStep(MachineProjectDocument project)
    {
        var triggerByCamera = project.Devices
            .Where(device => device.Kind == DeviceKind.Camera && device.Camera is { IsHardwareTrigger: true, TriggerInputChannelId.Length: > 0 })
            .ToDictionary(device => device.Id, device => device.Camera!.TriggerInputChannelId!, StringComparer.Ordinal);
        if (triggerByCamera.Count == 0) return false;
        var inputs = triggerByCamera.Values.ToHashSet(StringComparer.Ordinal);
        return project.Sequences.SelectMany(sequence => sequence.Steps ?? []).Any(step => step is not null
            && ((step.Action == SequenceStepAction.TriggerCamera && triggerByCamera.ContainsKey(step.TargetId))
                || (step.Action == SequenceStepAction.WaitSignal && inputs.Contains(step.TargetId)
                    && (bool.TryParse(step.Parameter?.Trim(), out var on) ? on : step.Parameter?.Trim() == "1"))));
    }

    /// <summary>카메라가 쓰는 이미지 세트 중 실행에 쓰는(제외하지 않은) 장수가 가장 많은 세트의 장수. 세트가 없으면 0.</summary>
    public static int ImageSetCount(MachineProjectDocument project) =>
        project.Devices
            .Where(device => device.Kind == DeviceKind.Camera && device.Camera?.ImageSetId is { Length: > 0 })
            .Select(device => project.ImageSets?.FirstOrDefault(set => set is not null && string.Equals(set.Id, device.Camera!.ImageSetId, StringComparison.Ordinal))
                ?.GetRunItems(device.Camera!.ImageSetRunInput).Count ?? 0)
            .DefaultIfEmpty(0)
            .Max();

    /// <summary>제품 1개를 쓰는 실행(1사이클 · 타이밍 기록)에서 세트가 2장 이상이면 "세트 n장 중 1장만 씁니다". 아니면 null.</summary>
    public static string? ImageSetNote(MachineProjectDocument project, RunStartKind kind)
    {
        if (kind == RunStartKind.AsConfigured) return null;
        var count = ImageSetCount(project);
        return count < 2 ? null : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.ImageSetOne"), count);
    }

    /// <summary>
    /// NG 샘플 차례에 합성 결함 이미지로 촬영하는 카메라 이름을 알리는 줄(spec5 1523 R5ZT2). 대상은 촬영 스텝 카메라 중
    /// 고정 파일 카메라, 또는 사용 항목에 Truth NG가 하나도 없는 이미지 세트 카메라다. 대상이 없으면 null.
    /// </summary>
    public static string? NgSampleSynthNote(MachineProjectDocument project)
    {
        var names = new List<string>();
        foreach (var cameraId in RunStartEachNoteBuilder.CameraIds(project))
        {
            var device = project.Devices.FirstOrDefault(candidate => candidate.Kind == DeviceKind.Camera && string.Equals(candidate.Id, cameraId, StringComparison.Ordinal));
            if (device?.Camera is not { } camera) continue;
            bool synthesizes;
            if (camera.ImageSetId is { Length: > 0 } setId)
            {
                var set = project.ImageSets?.FirstOrDefault(candidate => candidate is not null && string.Equals(candidate.Id, setId, StringComparison.Ordinal));
                synthesizes = set is { Generation: null } && !set.GetRunItems(camera.ImageSetRunInput)
                    .Any(item => string.Equals(item.Truth, "NG", StringComparison.OrdinalIgnoreCase));
            }
            else synthesizes = camera.SingleImageSource is not null && camera.NumericalInput is null && camera.Generator is null;
            // 장치 ID · 정의의 기본 이름 대신 화면 이름(장비 배치에서 지은 부품 이름)을 쓴다(역할 실습 웨이퍼 2026-12-06).
            if (synthesizes) names.Add(ScreenNames.DeviceName(project, device.Id));
        }
        return names.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.Dialog.NgSampleSynth"), string.Join(", ", names));
    }

    /// <summary>앱 막대 [실행] 단추의 1사이클 글(spec5 R5G2 · R5P4). 쓰는 이미지 세트가 2장 이상이면 "1사이클 실행 (n장 중 1장)", 세트가 없거나 1장이면 "1사이클 실행".</summary>
    public static string OneCycleCaption(MachineProjectDocument project)
    {
        var count = ImageSetCount(project);
        return count < 2
            ? OpenVisionLanguageService.T("Shell.Run.OneCycleCaption")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Run.OneCycleCaptionImageSet"), count);
    }
}
