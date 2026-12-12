using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>Recipe geometry and confirmation inputs; run-time occupants and cursors are never saved here.</summary>
public sealed class MaterialSlotDefinition
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public const double MinimumBufferPitch = 40;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MaterialSlotKind Kind { get; set; }
    public int Rows { get; set; } = 1;
    public int Columns { get; set; } = 1;
    public int InitialCount { get; set; } = 1;
    public double PitchX { get; set; } = 20;
    public double PitchY { get; set; } = 30;
    public bool ColumnFirst { get; set; }
    public bool ReverseRows { get; set; }
    public bool ReverseColumns { get; set; }
    public double FirstHeight { get; set; } = 10;
    public double SlotPitch { get; set; } = 10;
    public string? AxisId { get; set; }
    public string? PresentInputId { get; set; }
    public string? TransferInputId { get; set; }
    public string? RetractedInputId { get; set; }
    public string? ConfirmationInputId { get; set; }
    public string? ReceivingUnitId { get; set; }
    public string? ReceivingRobotId { get; set; }
    /// <summary>Optional finite source sample plan: empty = normal, * = all cameras, otherwise the camera that receives the NG sample.</summary>
    public string[]? SampleCameraIds { get; set; }

    [JsonIgnore] public int Capacity => Rows * Columns;

    public MaterialSlotDefinition Copy()
    {
        var copy = (MaterialSlotDefinition)MemberwiseClone();
        copy.SampleCameraIds = SampleCameraIds?.ToArray();
        copy.ExtensionData = ExtensionData is { } data ? new(data, data.Comparer) : null;
        return copy;
    }

    public string? Validate()
    {
        if (!Enum.IsDefined(Kind) || Rows is < 1 or > 100 || Columns is < 1 or > 100 || Rows * Columns > 100
            || InitialCount < 0 || InitialCount > Capacity || Kind == MaterialSlotKind.Buffer && Rows != 1
            || !double.IsFinite(PitchX) || !double.IsFinite(PitchY) || PitchX <= 0 || PitchY <= 0
            || !double.IsFinite(FirstHeight) || !double.IsFinite(SlotPitch) || SlotPitch == 0)
            return "자리 수, 초기 수량과 피치를 확인하세요";
        if (Kind == MaterialSlotKind.Magazine && (string.IsNullOrWhiteSpace(AxisId)
            || string.IsNullOrWhiteSpace(PresentInputId) || string.IsNullOrWhiteSpace(TransferInputId)
            || string.IsNullOrWhiteSpace(RetractedInputId)))
            return "매거진 축, 제품 감지, 이송 완료와 후진 확인 입력을 선택하세요";
        if (Kind == MaterialSlotKind.Buffer && string.IsNullOrWhiteSpace(ReceivingUnitId))
            return "버퍼에서 제품을 받을 유닛을 선택하세요";
        if (Kind == MaterialSlotKind.Buffer && Columns > 1 && PitchX < MinimumBufferPitch)
            return "버퍼의 칸 간격을 40 mm 이상으로 설정하세요";
        if (Kind == MaterialSlotKind.Shuttle && (string.IsNullOrWhiteSpace(AxisId) || string.IsNullOrWhiteSpace(RetractedInputId)))
            return "셔틀 축과 푸셔 후진 확인 입력을 선택하세요";
        if (SampleCameraIds is not null && (SampleCameraIds.Length != InitialCount || SampleCameraIds.Any(id => id is null)))
            return "공급 수만큼 제품별 검사 시편을 선택하세요";
        return null;
    }
}

public enum MaterialSlotKind { Buffer, Magazine, Tray, OperatorPickup, Shuttle }
