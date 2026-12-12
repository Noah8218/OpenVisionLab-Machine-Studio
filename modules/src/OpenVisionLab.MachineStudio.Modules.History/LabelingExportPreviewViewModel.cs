using System.Globalization;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 내보낼 패키지의 카메라 폴더 한 줄(미리보기). 폴더는 카메라 화면 태그(CAM-01), 설명은 이름 · 장수, 예시는 앞쪽 "촬영 N" 몇 개다.
/// 카메라 · 촬영 ID는 도움말(FolderTip · SampleTip)에만 둔다(사용자 지시 2026-12-03).
/// </summary>
public sealed record LabelingExportFolderLine(string FolderText, string DetailText, string SampleText, string? FolderTip = null, string? SampleTip = null);

/// <summary>
/// 역할: 결과 분석의 [Labeling으로 내보내기…] 창(시안 labelExportDlg)이 보이는 값. 고른 실행 기록 한 건에서 보낼 이미지 수 · 함께 보낼 정보 · 라벨 후보 · 카메라별 폴더 구성을 만든다.
/// 경계: Labeling Studio 수신 규격(공유 Contracts)이 아직 없어 파일을 쓰지 않는다. 폴더 구성은 이 실행의 촬영을 실행 → 카메라로 묶은 미리보기이며 Labeling 저장 형식이 아니다.
/// 기존 촬영 폴더 내보내기 도구가 없으므로 실제 내보내기는 "규격 확정 전" 안내만 보인다.
/// 상태: 만들 때 한 번 계산하고 바뀌지 않는다. 연관: MachineRunRecord, RunAnalysisViewModel(창 열기), LabelingExportPreviewDialog(표시).
/// </summary>
public sealed class LabelingExportPreviewViewModel
{
    private const int SampleCount = 3;

    /// <param name="runNumber">실행 기록 번호(결과 분석 목록의 "실행 #N"). 없으면 "실행"만 보인다.</param>
    internal LabelingExportPreviewViewModel(MachineRunRecord record, MachineProjectDocument project, int? runNumber = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(project);
        var captures = record.Captures;
        var heightMaps = captures.Count(IsHeightMap);
        ItemsText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("이미지 {0}개 ({1}개 2D · {2}개 높이맵)"),
            captures.Count, captures.Count - heightMaps, heightMaps);
        LabelsText = string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.Tr("AI 자동 라벨 후보 {0}개 · 검사 결과에서 만든 결함 위치 후보 {1}개 — 모두 \"확인 전\"으로 표시"),
            captures.Count(capture => HasSetLabels(project, capture)), captures.Count(static capture => HasResultDefects(capture.ResultJson)));
        // 폴더 이름은 Labeling 수신 규격이 정해지지 않아 실제 파일 이름이 아니다(창 안내 "바뀔 수 있습니다"). 그래서 기록 GUID 대신 "실행 #N · 시각"을 보인다.
        RootFolderText = ScreenNames.RunAt(runNumber, record.StartedAtUtc) + "/";
        RootFolderTip = ScreenNames.IdTip(record.Id);
        Folders = captures
            .GroupBy(static capture => capture.CameraId, StringComparer.Ordinal)
            .Select(group => CreateFolder(project, group.Key, group.ToArray()))
            .ToArray();
        HasCaptures = captures.Count > 0;
    }

    public string TitleText => OpenVisionLanguageService.Tr("Labeling으로 내보내기");
    public string ItemsText { get; }
    public string LabelsText { get; }
    /// <summary>패키지 맨 위 폴더("실행 #N · 시각/"). 기록 ID는 <see cref="RootFolderTip"/>에만 둔다.</summary>
    public string RootFolderText { get; }
    /// <summary>맨 위 폴더 도움말 "원래 ID: 〈기록 ID〉"(지원 · 진단용).</summary>
    public string? RootFolderTip { get; }
    public IReadOnlyList<LabelingExportFolderLine> Folders { get; }
    public bool HasCaptures { get; }

    private static LabelingExportFolderLine CreateFolder(MachineProjectDocument project, string cameraId, IReadOnlyList<RunCaptureRecord> captures)
    {
        // 폴더는 카메라 화면 태그(CAM-01 · HMS-01), 태그가 없거나 레시피에 없는 카메라면 화면 이름. 설명 줄은 태그 없는 이름이다.
        var tag = DeviceDisplayTag.ForDevices(project).GetValueOrDefault(cameraId, string.Empty);
        var folder = tag.Length > 0 ? tag : ScreenNames.Device(project, cameraId);
        var heightMaps = captures.Count(IsHeightMap);
        var detail = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0} · 이미지 {1}개 (2D {2} · 높이맵 {3})"),
            ScreenNames.DeviceName(project, cameraId), captures.Count, captures.Count - heightMaps, heightMaps);
        var shown = captures.Take(SampleCount).ToArray();
        var samples = string.Join(", ", shown.Select(static capture => ScreenNames.Capture(capture.AcquisitionId)));
        if (captures.Count > SampleCount)
            samples += " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("외 {0}개"), captures.Count - SampleCount);
        var sampleTip = string.Join(Environment.NewLine, shown.Select(static capture => capture.AcquisitionId).Where(static id => !string.IsNullOrEmpty(id)));
        return new LabelingExportFolderLine(folder + "/", detail, samples, ScreenNames.IdTip(cameraId), sampleTip.Length == 0 ? null : sampleTip);
    }

    private static bool IsHeightMap(RunCaptureRecord capture) => capture.HeightMapMeasurement is not null
        || capture.PixelFormat?.StartsWith("HeightMap", StringComparison.OrdinalIgnoreCase) == true;

    // AI 생성 · 가져온 세트 항목에 결함 위치 라벨(defects)이 있으면 라벨 후보로 센다. 세트가 지워졌으면 세지 않는다.
    private static bool HasSetLabels(MachineProjectDocument project, RunCaptureRecord capture)
    {
        if (capture.ImageSetId is not { Length: > 0 } setId || capture.ImageSetItemIndex is not { } index) return false;
        var set = project.ImageSets?.FirstOrDefault(candidate => string.Equals(candidate.Id, setId, StringComparison.Ordinal));
        return set is not null && index >= 0 && index < set.Items.Count && set.Items[index].Defects is { Count: > 0 };
    }

    // 검사 결과 JSON에 결함 위치 목록(defects)이 하나 이상 있으면 결함 위치 후보로 센다. 지금 내장 · 외부 판정은 위치를 돌려주지 않아 대부분 0이다.
    private static bool HasResultDefects(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(resultJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("defects", out var defects)
                && defects.ValueKind == JsonValueKind.Array && defects.GetArrayLength() > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
