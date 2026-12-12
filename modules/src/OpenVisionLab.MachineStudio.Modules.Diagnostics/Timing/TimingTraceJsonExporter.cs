using System.IO;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Simulation.Analysis;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics.Timing;

/// <summary>
/// 역할: 타이밍 차트의 마지막 기록(SimulationTimingTrace)을 "타이밍 기록 JSON" 형식(version 1)으로 만들고 파일에 쓴다.
/// 흐름: 차트 화면 모델이 저장 대화상자 경로를 받은 뒤 Build로 JSON 문자열을 만들고 TryWrite로 UTF-8(BOM 없음)로 쓴다.
/// 상태: 상태가 없는 정적 클래스이다. wallMs는 표본의 WallMs이고, 기록에 없는 값(단위, 스텝 완료·대기, 사유, 이벤트)은 빈 값 · false · 빈 배열로 채운다.
/// 연관 클래스: SimulationTimingTrace(입력), TimingChartViewModel(마지막 기록 보관), TimingChartViewModel.SaveJsonCommand(저장).
/// </summary>
internal static class TimingTraceJsonExporter
{
    private const int SampleLimit = 12000;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Build(SimulationTimingTrace trace, string runId, string recipeId, int revision, string wallOrigin)
    {
        var document = new
        {
            version = 1,
            runId,
            recipeId,
            revision,
            wallOrigin,
            tracks = trace.Tags.Select(tag => new { id = tag, unit = string.Empty }).ToArray(),
            omittedTracks = Math.Max(0, trace.UnrecordedTagCount),
            samples = trace.Samples.Select(sample => new
            {
                simS = sample.SimulationTime.TotalSeconds,
                wallMs = sample.WallMs,
                // NaN · 무한대는 JSON 숫자로 쓸 수 없으므로 null로 쓴다.
                values = sample.Values.Select(value => double.IsFinite(value) ? (double?)value : null).ToArray(),
                steps = trace.SequenceIds.Select((unit, i) => new
                {
                    unit,
                    index = i < sample.StepIndexes.Count ? sample.StepIndexes[i] : -1,
                    done = false,
                    waiting = false
                }).ToArray(),
                reason = string.Empty
            }).ToArray(),
            limit = SampleLimit,
            truncated = trace.SampleLimitReached,
            events = Array.Empty<object>()
        };
        return JsonSerializer.Serialize(document, Options);
    }

    public static bool TryWrite(string path, string json)
    {
        try
        {
            File.WriteAllText(path, json, new UTF8Encoding(false));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
