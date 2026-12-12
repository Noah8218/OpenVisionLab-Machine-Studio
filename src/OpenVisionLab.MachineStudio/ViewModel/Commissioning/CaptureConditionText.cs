using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>촬영 조건을 한 줄로 설명하는 글(실행 설정 창과 조건별 일괄 실행 창이 같이 쓴다).</summary>
internal static class CaptureConditionText
{
    /// <summary>
    /// 시안 조건 설명: "값 고정(촬영마다 같은 값) · 〈기본값과 다른 항목 이름 값단위〉"(없으면 "바뀌는 값 없음(기본값 그대로)").
    /// 항목 이름은 CaptureCond.Item.* 에서 "제품 "/"Product " 접두어를 뺀 것, 단위는 CaptureConditionItems 표의 것(배 · σ는 붙이지 않는다). 범위 모드(Ranges)는 아직 반영하지 않는다.
    /// </summary>
    internal static string DescribeDeviation(CaptureConditionValues v)
    {
        var d = new CaptureConditionValues();
        var diffs = new List<string>();
        void Add(string key, double value, double basis)
        {
            if (value == basis) return;
            var name = OpenVisionLanguageService.T("CaptureCond.Item." + key);
            foreach (var prefix in new[] { "제품 ", "Product " })
                if (name.StartsWith(prefix, StringComparison.Ordinal)) { name = name[prefix.Length..]; break; }
            var unit = CaptureConditionItems.All.FirstOrDefault(item => item.Key == key)?.Unit;
            if (unit is "배" or "σ") unit = null;
            diffs.Add(name + " " + value.ToString("0.##", CultureInfo.InvariantCulture) + unit);
        }
        Add("wpDx", v.WpDx, d.WpDx); Add("wpDz", v.WpDz, d.WpDz); Add("yaw", v.Yaw, d.Yaw); Add("tilt", v.Tilt, d.Tilt);
        Add("axisErr", v.AxisErr, d.AxisErr); Add("shake", v.Shake, d.Shake); Add("gain", v.Gain, d.Gain);
        Add("noise", v.Noise, d.Noise); Add("blur", v.Blur, d.Blur);
        return OpenVisionLanguageService.T("CondBatch.Fixed") + " · " + (diffs.Count == 0 ? OpenVisionLanguageService.T("CondBatch.NoDeviation") : string.Join(", ", diffs));
    }
}
