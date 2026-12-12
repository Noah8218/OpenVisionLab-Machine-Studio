using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>촬영 조건 1건(시안 저장 형식). 선택 필드는 null이면 쓰지 않는다. 이상 · 고장 시나리오(ConditionScenario)와 다른 개념이다.</summary>
public sealed class CaptureConditionDefinition
{
    public const string BaselineId = "C-01";
    public const string BaselineName = "기준";
    public const int DefaultSeed = 29;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("v")]
    public CaptureConditionValues V { get; set; } = new();

    /// <summary>항목 키(wpDx 등) → [최솟값, 최댓값]. null이면 쓰지 않는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("ranges")]
    public Dictionary<string, double[]>? Ranges { get; set; }

    /// <summary>"fixed" | "each". null이면 쓰지 않고 읽을 때 fixed로 본다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("sampleMode")]
    public string? SampleMode { get; set; }

    /// <summary>난수 시드. null이면 쓰지 않고 읽을 때 DefaultSeed(29)로 본다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("seed")]
    public int? Seed { get; set; }

    /// <summary>Ghost 편차 초안에서 만든 조건의 출처 기록. null이면 쓰지 않는다(옛 파일 · 직접 만든 조건). 편집 대상이 아니며 적용 때 그대로 보존한다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("r41GhostSource")]
    public CaptureConditionGhostSource? GhostSource { get; set; }

    public static CaptureConditionDefinition CreateBaseline() => new() { Id = BaselineId, Name = BaselineName };

    /// <summary>목록이 없거나 기본값 그대로인 기준 조건 1개뿐이면 true. 이때 레시피에 conditions를 쓰지 않는다.</summary>
    public static bool IsBaselineOnly(IReadOnlyList<CaptureConditionDefinition>? list)
    {
        if (list is null || list.Count == 0) return true;
        if (list.Count != 1) return false;
        var c = list[0];
        return c.Id == BaselineId && c.Name == BaselineName
            && c.V.IsDefault()
            && (c.Ranges is null || c.Ranges.Count == 0)
            && (c.SampleMode is null || c.SampleMode == "fixed")
            && (c.Seed is null || c.Seed == DefaultSeed);
    }

    /// <summary>비어 있는 가장 작은 "C-NN"(두 자리 이상)을 C-02부터 찾는다. C-01은 기준 조건 몫이다.</summary>
    public static string NextId(IEnumerable<string> existing)
    {
        var used = new HashSet<string>(existing, StringComparer.Ordinal);
        for (var n = 2; ; n++)
        {
            var id = $"C-{n:00}";
            if (!used.Contains(id)) return id;
        }
    }
}

/// <summary>
/// Ghost 편차 초안에서 조건을 만들 때 남기는 출처. Values는 초안 원값(x · y · angle · tilt · gain, 모르면 null),
/// Excluded는 복사하지 않은 조건 항목 키(wpDx · wpDz · yaw · tilt · gain). 파일에 저장되는 값이라 UI 언어와 무관한 고정 문구를 쓴다.
/// </summary>
public sealed class CaptureConditionGhostSource
{
    public const string DefaultScope = "영상 변형값의 수치 제안 · 동일 영상/실제 시야(FOV) 미검증";

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("values")]
    public Dictionary<string, double?> Values { get; set; } = new();

    [JsonPropertyName("excluded")]
    public string[] Excluded { get; set; } = [];

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = DefaultScope;
}

/// <summary>촬영 조건 값 9개. 기본값은 시안 기준 조건과 같다.</summary>
public sealed class CaptureConditionValues
{
    [JsonPropertyName("wpDx")] public double WpDx { get; set; }
    [JsonPropertyName("wpDz")] public double WpDz { get; set; }
    [JsonPropertyName("yaw")] public double Yaw { get; set; }
    [JsonPropertyName("tilt")] public double Tilt { get; set; }
    [JsonPropertyName("axisErr")] public double AxisErr { get; set; }
    [JsonPropertyName("shake")] public double Shake { get; set; }
    [JsonPropertyName("gain")] public double Gain { get; set; } = 1;
    [JsonPropertyName("noise")] public double Noise { get; set; } = 2;
    [JsonPropertyName("blur")] public double Blur { get; set; }

    internal bool IsDefault() =>
        WpDx == 0 && WpDz == 0 && Yaw == 0 && Tilt == 0 && AxisErr == 0
        && Shake == 0 && Gain == 1 && Noise == 2 && Blur == 0;
}

/// <summary>촬영 조건 항목 표 한 줄. Key는 저장 키, Unit은 표시 단위.</summary>
public sealed record CaptureConditionItem(string Key, string Unit, double Min, double Max, bool IsInteger = false);

public static class CaptureConditionItems
{
    public static IReadOnlyList<CaptureConditionItem> All { get; } =
    [
        new("wpDx", "mm", -60, 60),
        new("wpDz", "mm", -60, 60),
        new("yaw", "°", -15, 15),
        new("tilt", "°", -5, 5),
        new("axisErr", "mm", -5, 5),
        new("shake", "mm", 0, 3),
        new("gain", "배", 0.5, 1.5),
        new("noise", "σ", 0, 20),
        new("blur", "px", 0, 4, true),
    ];
}
