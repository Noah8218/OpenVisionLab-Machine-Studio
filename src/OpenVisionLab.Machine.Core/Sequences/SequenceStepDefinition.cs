using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Sequences;

[JsonConverter(typeof(OpenVisionLab.Machine.Core.Kinds.OpenEnumJsonConverter<SequenceStepAction>))]
public enum SequenceStepAction
{
    None,
    MoveAxis,
    SetChannel,
    Wait,
    TriggerCamera,
    CallSubsequence,
    WaitSignal,
    SetSignal,
    WaitAxisDone,
    Complete,
    WaitVisionResult,
    FeedWorkpiece,
    EjectWorkpiece,
    Delay,
    FeedUnitWorkpiece,
    ReceiveUnitWorkpiece,
    TransferUnitWorkpiece,
    EjectUnitWorkpiece,
    BranchInspection,
    IfSignal,
    Loop,
    MarkWorkpiece,
    CorrectPose,
    WaitAnalogRange,
    BranchAnalogRange
}

public sealed record ProcessSignal(string SignalId, bool ExpectedValue);
public sealed record ArrayMove(string LoopId, int Columns, bool IsRow, double Pitch)
{
    public double Offset(int index) => Pitch * (IsRow ? index / Columns : index % Columns);
}

public sealed class SequenceStepDefinition
{
    [JsonPropertyName("processName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProcessName { get; set; }

    [JsonPropertyName("arrayMove")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ArrayMove? ArrayMove { get; set; }

    // WaitSignal / IfSignal include the primary target. A loop has only these optional exit conditions.
    [JsonPropertyName("additionalSignals")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProcessSignal>? AdditionalSignals { get; set; }

    [JsonPropertyName("anySignal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AnySignal { get; set; }

    /// <summary>
    /// 이 판이 모르는 JSON 키를 읽은 그대로 보존해 다시 저장한다. 확장 모듈이 없는 판에서 열고 저장해도 모듈 값이 사라지지 않게 한다.
    /// 코어는 내용을 해석하지 않는다. 이 판이 아는 키는 여기에 들어오지 않는다.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("action")]
    public SequenceStepAction Action { get; set; } = SequenceStepAction.None;

    [JsonPropertyName("targetId")]
    public string TargetId { get; set; } = string.Empty;

    [JsonPropertyName("parameter")]
    public string Parameter { get; set; } = string.Empty;

    [JsonPropertyName("waitForAxisCompletion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WaitForAxisCompletion { get; set; }

    [JsonPropertyName("ejectionDelayMilliseconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EjectionDelayMilliseconds { get; set; }

    [JsonPropertyName("destinationUnitId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationUnitId { get; set; }

    [JsonPropertyName("waitForHandoffAcknowledgement")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WaitForHandoffAcknowledgement { get; set; }

    [JsonPropertyName("materialPositionId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaterialPositionId { get; set; }

    [JsonPropertyName("markText")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MarkText { get; set; }

    [JsonPropertyName("correctionCaptureStepId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrectionCaptureStepId { get; set; }

    [JsonPropertyName("maxCorrections")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxCorrections { get; set; }

    [JsonPropertyName("workpieceComponentId")]
    public string? WorkpieceComponentId { get; set; }

    [JsonPropertyName("timeoutMs")]
    public int TimeoutMs { get; set; }

    [JsonPropertyName("nextStepId")]
    public string? NextStepId { get; set; }

    [JsonPropertyName("errorStepId")]
    public string? ErrorStepId { get; set; }

    [JsonPropertyName("failureStepId")]
    public string? FailureStepId { get; set; }

    [JsonPropertyName("expectedTargetId")]
    public string? ExpectedTargetId { get; set; }

    [JsonPropertyName("expectedState")]
    public string? ExpectedState { get; set; }

    /// <summary>축 이송 라인스캔의 축 이동 방향(+1 / -1, 시야 기준이 아님). 0 = 지정 없음(저장하지 않음).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonPropertyName("scanSign")]
    public int ScanSign { get; set; }

    /// <summary>spec5 7.10: 이름 규칙. "auto" = 편집할 때마다 대상 · 동작으로 이름을 다시 만든다, "custom" = 사용자가 직접 지은 이름, null = 앱이 만든 이름(고정). 저장하지 않으면 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("nameMode")]
    public string? NameMode { get; set; }

    /// <summary>목표 좌표는 Parameter를 사용한다. 티칭 위치 이름은 등록한 이동 프로필을 찾는 데도 쓴다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("teachingPositionName")]
    public string? TeachingPositionName { get; set; }

    [JsonPropertyName("generatedVisionAggregation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public GeneratedVisionAggregation GeneratedVisionAggregation { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GeneratedVisionAggregation
{
    None,
    Start,
    Continue,
    Finish
}

public static class SequenceStepNameMode
{
    public const string Auto = "auto";
    public const string Custom = "custom";
}
