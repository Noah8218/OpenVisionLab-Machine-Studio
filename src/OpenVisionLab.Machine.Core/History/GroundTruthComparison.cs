namespace OpenVisionLab.Machine.Core.History;

/// <summary>
/// 역할: 완료된 실행 기록 하나에서 정답(Truth)과 판정을 대조한 수를 계산한다. 과검 = 정답 OK를 NG로 판정, 미검 = 정답 NG를 OK로 판정.
/// 흐름: 제품이 있으면 제품별(촬영 정답을 묶어) 대조, 제품이 없으면(고정 지그) 촬영별 대조 → 수 집계.
/// 상태: 없음(순수 함수), 기록을 바꾸지 않는다. 옛 기록(Truth null)은 정답 없음으로 센다.
/// 연관 클래스: MachineRunRecord(입력), SimulationRunRecorder(Truth·VerdictSource를 기록하는 쪽).
/// </summary>
public sealed record GroundTruthComparison(bool ByCapture, int WithTruth, int Correct, int Overkill, int Missed,
    int WithoutTruth, int WithoutVerdict, int PlaceholderVerdicts)
{
    public static GroundTruthComparison From(MachineRunRecord record)
    {
        var byCapture = record.Products.Count == 0;
        var pairs = byCapture
            ? record.Captures.Select(capture => (Truth: capture.Truth, Verdict: Known(capture.Verdict)))
            : record.Products.Select(product => (Truth: ProductTruth(record.Captures.Where(capture => capture.ProductId == product.Id).ToList()), Verdict: Known(product.Verdict)));
        var list = pairs.ToList();
        var withTruth = list.Where(pair => pair.Truth is not null).ToList();
        return new GroundTruthComparison(byCapture, withTruth.Count,
            withTruth.Count(pair => pair.Truth == pair.Verdict),
            withTruth.Count(pair => pair.Truth == "OK" && pair.Verdict == "NG"),
            withTruth.Count(pair => pair.Truth == "NG" && pair.Verdict == "OK"),
            list.Count - withTruth.Count,
            withTruth.Count(pair => pair.Verdict is null),
            record.Captures.Count(capture => capture.Truth is not null && capture.VerdictSource == "placeholder"));
    }

    private static string? Known(string? verdict) => verdict is "OK" or "NG" ? verdict : null;

    private static string? ProductTruth(List<RunCaptureRecord> captures) =>
        captures.Any(capture => capture.Truth == "NG") ? "NG" : captures.Count > 0 && captures.All(capture => capture.Truth == "OK") ? "OK" : null;
}