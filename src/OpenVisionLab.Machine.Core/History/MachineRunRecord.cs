using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

/// <summary>Persisted run evidence. Null means the producer did not record that information.</summary>
public sealed record MachineRunRecord
{
    /// <summary>Validation shared by persistent history and verified recipe backups.</summary>
    public void ValidateForRecipe(string recipeId)
    {
        if (SchemaVersion != 1 || RecipeId != recipeId || !Guid.TryParseExact(Id, "N", out _)
            || EndedAtUtc < StartedAtUtc || Outcome is not ("Completed" or "Stopped" or "Faulted")
            || Products is null || Captures is null || Inspections is null || Faults is null)
            throw new InvalidDataException("Invalid or unsupported run record.");
        var project = new ProjectDocumentStore().Load(AppliedRecipeJson);
        if (project.Id != recipeId) throw new InvalidDataException("Applied recipe ID does not match the record.");
        foreach (var capture in Captures)
        {
            if (capture is null || capture.Pixels is not null && capture.ContentSha256 is not null
                && !Convert.ToHexString(SHA256.HashData(capture.Pixels)).Equals(capture.ContentSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Captured image hash does not match.");
            if (capture.RawRaster is { } raster &&
                (capture is not { Pixels: not null, ContentSha256: { } sha256, Width: int width and > 0 and <= 4096,
                        Height: int height and > 0 and <= 4096 } || !raster.MatchesSamples(sha256) || !raster.MatchesValidityMask(width * height)))
                throw new InvalidDataException("Captured raw samples or validity mask do not match.");
        }
    }

    /// <summary>
    /// 이 판이 모르는 JSON 키를 읽은 그대로 보존해 다시 저장한다. 확장 모듈이 없는 판에서 열고 저장해도 모듈 값이 사라지지 않게 한다.
    /// 코어는 내용을 해석하지 않는다. 이 판이 아는 키는 여기에 들어오지 않는다.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; init; }

    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = string.Empty;
    public string RecipeId { get; init; } = string.Empty;
    public string RecipeName { get; init; } = string.Empty;
    public string AppliedRecipeJson { get; init; } = string.Empty;
    public string? ProjectPath { get; init; }
    public string? BuildIdentity { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset EndedAtUtc { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public string? Scope { get; init; }
    public double StartedSimulationSeconds { get; init; }
    public double EndedSimulationSeconds { get; init; }
    public int? TargetFeedCount { get; init; }
    public int? ActualFeedCount { get; init; }
    public string? RuntimeSettingsJson { get; init; }
    public IReadOnlyList<RunProductRecord> Products { get; init; } = [];
    /// <summary>End-of-run locations and exits, restricted to products of this run. Null denotes an earlier recorder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunFinalProductLedger? FinalProductLedger { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunCylinderStopRecord? CylinderStop { get; init; }

    public IReadOnlyList<RunCaptureRecord> Captures { get; init; } = [];
    public IReadOnlyList<RunInspectionRecord> Inspections { get; init; } = [];
    public IReadOnlyList<string> Faults { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FaultSequenceId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FaultStepId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeightAcquisitionFault? HeightAcquisitionFault { get; init; }

    /// <summary>Scene states sampled synchronously at the listed alarm and camera events. Null denotes an earlier recorder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunSceneEvent>? SceneEvents { get; init; }

    /// <summary>Observed device step occurrences. Null denotes unavailable history, including older records.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunConditionStepRecord>? ConditionSteps { get; init; }

    /// <summary>Completed step time on the execution clock, including its final tick. No inferred intervals.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunStepDuration>? StepDurations { get; init; }

    /// <summary>Observed motion per axis or layout component. Intervals can overlap. Null if sampling is incomplete.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunDeviceMotion>? DeviceMotion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, int>? AxisSequenceCycles { get; init; }

    /// <summary>Last observed mutual waits. Null denotes unavailable evidence, including older records.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunSignalWaitRecord>? SignalWaits { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunTimingEvidence? TimingEvidence { get; init; }

    /// <summary>First/last observed step-state events per unit, with synchronous poses. Null denotes an earlier recorder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunUnitEventRange>? UnitEventRanges { get; init; }

    /// <summary>"첫 2D 연동 체험" 안내 카드로 시작한 실행의 표식. null이면 생략하고 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FirstUseAttemptRecord? FirstUseAttempt { get; init; }

    /// <summary>실행 중 연동 요청 요약(첫 사용 과제 판정용). null이면 생략하고 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunRequestRecord>? Requests { get; init; }

    /// <summary>응답을 기다리다 끝난 외부 검사 요청(사용자 정지 · 응답 제한 초과 · 연결 끊김). Requests와 뜻이 다르다. null이면 생략하고 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunInspectionWaitRecord>? InspectionWaits { get; init; }

    /// <summary>이 실행을 실행 확인 창의 "NG 샘플로 투입"으로 시작했으면 true. null이면 쓰지 않았거나 모름. 옛 기록은 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? NgSampleInjected { get; init; }

    /// <summary>실행에 쓴 촬영 조건 ID. 기준 조건 단독이면 null이며, 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CondId { get; init; }

    /// <summary>실행 당시 촬영 조건 이름(조건 이름이 나중에 바뀌어도 당시 값을 남긴다). 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CondName { get; init; }

    /// <summary>"조건별 일괄 실행"으로 시작한 실행의 일괄 ID. 같은 값끼리 결과표로 묶는다. 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchId { get; init; }

    /// <summary>실행 시작 때 레시피의 축 위치 목표(검증 목표가 "축 위치"일 때만). 목표가 없으면 null이며 빈 목록은 쓰지 않는다. 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunAxisGoal>? AxisGoals { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunAnalogComparison>? AnalogComparisons { get; init; }

    /// <summary>스텝이 끝난 시각 목록(기록 순서 그대로). 스텝 시작은 같은 시퀀스의 앞 스텝 끝 시각으로 표시 쪽이 계산한다. 기록이 없으면 null이며 빈 목록은 쓰지 않는다. 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunStepRecord>? Steps { get; init; }

    /// <summary>로봇이 제품을 집고 놓은 기록(기록 순서 그대로). 기록이 없으면 null이며 빈 목록은 쓰지 않는다. 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunRobotMoveRecord>? RobotMoves { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunMaterialHandoffRecord>? MaterialHandoffs { get; init; }

    /// <summary>흐름이 꺼진 고정 지그의 사이클 판정 OK 수(배출된 제품은 Products에서 센다). 0이면 생략하며 옛 기록은 null로 읽는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FixedCycleOk { get; init; }

    /// <summary>흐름이 꺼진 고정 지그의 사이클 판정 NG 수. FixedCycleOk와 같은 규칙이다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FixedCycleNg { get; init; }

    /// <summary>
    /// 확장 모듈 전용 값. 키는 모듈 ID, 값은 그 모듈이 정한 JSON이다. 코어는 해석하지 않고 그대로 저장한다(모듈이 없어도 보존).
    /// null이면 생략하고 옛 기록은 null로 읽는다.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, JsonElement>? ModuleExtensions { get; init; }
}

public sealed record RunSceneEvent(int Ordinal, long Tick, double SimulationSeconds, string Kind, string Code,
    string Message, string? CameraId, string? AcquisitionId, JsonElement Scene);

public sealed record RunUnitEventRange(string UnitId, RunSceneEvent First, RunSceneEvent Last);

/// <summary>스텝 하나가 끝난 시각. EndSeconds는 스냅숏 SimulationTime(초)이다.</summary>
public sealed record RunStepRecord(string SequenceId, string StepId, double EndSeconds);

public sealed record RunDeviceMotion(string Id, bool IsAxis, TimeSpan ActiveTime);

public sealed record RunStepDuration(string SequenceId, string StepId, int Completions, TimeSpan Total);

public enum RunConditionStepEnd { Unobserved, Completed, TimedOut, Faulted }

/// <summary>One observed occurrence on the simulation clock. StopTime is recorded when the observed timeout or fault ends execution.</summary>
public sealed record RunConditionStepRecord(string SequenceId, string StepId, IReadOnlyList<string> TargetIds,
    string? ProductId, TimeSpan StartTime, TimeSpan? EndTime = null,
    RunConditionStepEnd End = RunConditionStepEnd.Unobserved, string? AlarmTargetId = null, TimeSpan? StopTime = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureCode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunAxisStepPosition? AxisPosition { get; init; }
}

/// <summary>Accepted target and observed work position at the end of an axis wait, in the same coordinate frame.</summary>
public sealed record RunAxisStepPosition(string AxisId, double? Target, double Observed, string RootSequenceId, long MotionOrdinal);

/// <summary>로봇의 집음 · 놓음 한 건. Seconds는 스냅숏 SimulationTime(초), Placed=false는 집음 · true는 놓음, TargetId는 놓은 자리의 컨베이어 · 회전 테이블 스테이지 컴포넌트 ID(집음이거나 그 밖이면 null).</summary>
public sealed record RunRobotMoveRecord(double Seconds, string RobotId, string ProductId, bool Placed, string? TargetId);

public sealed record RunMaterialHandoffRecord(int Ordinal, double Seconds, string ProductId, string PositionId,
    string SourceUnitId, string DestinationUnitId, string Action, string? RobotId);

/// <summary>레시피 "축 위치 순서"의 목표 한 건. Order는 그 순서 번호, TargetMm은 그 번호의 목표 위치(mm)이다.</summary>
public sealed record RunAxisGoal(string AxisId, int Order, double TargetMm);

public sealed record RunAnalogComparison(long Tick, double Seconds, string? SequenceId, string? StepId, string StepName,
    string ChannelId, string ChannelName, string? Unit, double? Value, double Minimum, double Maximum, bool? InRange);

/// <summary>RunInspectionWaitRecord.End 값. 문자열로 저장하므로 이름을 바꾸지 않는다.</summary>
public static class RunInspectionWaitEnd
{
    public const string UserStop = "userStop";
    public const string Limit = "limit";
    public const string DisconnectDuring = "disconnectDuring";
    public const string SendFailed = "sendFailed";
}

/// <summary>결과 없이 끝난 외부 검사 요청 하나. RequestId는 브리지 요청 id("Q-0003") 또는 거래 id("TX-…"), End는 RunInspectionWaitEnd 값, WaitedSeconds는 요청부터 실행 종료까지 원값(초), LimitSeconds는 그 카메라의 응답 제한(초), LastState는 요청의 마지막 상태 식별자, Condition은 실행 시작 때 켜 둔 응답 이상 조건의 enum 이름. sendFailed는 요청이 만들어지기 전에 막힌 것이라 RequestId가 빈 문자열이고 LastState는 blocked.</summary>
public sealed record RunInspectionWaitRecord(string RequestId, string CameraId, string End, double WaitedSeconds, double? LimitSeconds = null, string? LastState = null, string? Condition = null);

/// <summary>Kind는 normal · delay · policy · restore. BaselineNo는 기준 정상 왕복 실행 번호. ConditionsChanged는 실행 중 조건 변경 여부, StartCondition은 시작 조건 식별 문자열 1개.</summary>
// shortcut: 시안의 전체 changes 목록은 저장하지 않는다. 과제 판정에 필요해지면 목록 칸을 추가한다.
public sealed record FirstUseAttemptRecord(int Version, string Kind, int? BaselineNo = null, bool? ConditionsChanged = null, string? StartCondition = null);

/// <summary>연동 요청 하나의 요약. State 예: completed · timeout, Applied 예: applied, Late는 늦게 받은 결과 여부, InputCaptureId는 입력 이미지 촬영 id.</summary>
public sealed record RunRequestRecord(string Provider, string State, string? Applied = null, bool? Late = null, string? InputCaptureId = null);

/// <summary>
/// 기록의 제품 한 개. LastObservedTick은 마지막으로 관측한 틱이라 배출 뒤에도 실행 끝까지 바뀐다.
/// ExitedSimulationSeconds는 처음 배출을 관측한 시뮬레이션 시각(초)이며 한 번만 쓴다(결과 화면 평균 택트의 원천). 배출하지 않았거나 이 칸이 생기기 전의 옛 기록은 null이고 JSON에 쓰지 않는다.
/// </summary>
public sealed record RunProductRecord(string Id, string Name, string? UnitId, string State, string? Verdict, string? ExitRoute, long FirstObservedTick, long LastObservedTick, string IdentityKind = "Instance", string? ExitPositionId = null, bool? NgSample = null, string? PusherId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ExitedSimulationSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourcePositionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SourceRow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SourceColumn = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SourceSlot = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DestinationRow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DestinationColumn = null);

public sealed record RunCaptureRecord
{
    public string AcquisitionId { get; init; } = string.Empty;
    public string CameraId { get; init; } = string.Empty;
    public string? ProductId { get; init; }
    public string? FrameId { get; init; }
    public string? SourceRelativePath { get; init; }
    public string? ContentSha256 { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MillimetersPerPixelX { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MillimetersPerPixelY { get; init; }
    public string? PixelFormat { get; init; }
    public byte[]? Pixels { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraRasterEvidence? RawRaster { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductSampleObservation? ProductSample { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IndustrialSampleKey { get; init; }
    public byte[]? PreviewGray8 { get; init; }
    public string? ImageError { get; init; }
    public string? Verdict { get; init; }
    public string? ResultJson { get; init; }
    public long Tick { get; init; }
    public long? RuntimeGeneration { get; init; }
    public long? AcquisitionOrdinal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunCaptureSequenceLocation? SequenceLocation { get; init; }
    public long? ContentLength { get; init; }
    public string? CameraRecipeId { get; init; }
    public string? CaptureOrigin { get; init; }
    public string? CaptureContextJson { get; init; }
    public string? Unit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeightMapMeasurement? HeightMapMeasurement { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPoseMeasurement? PoseMeasurement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraTextReading? TextReading { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraPixelInspectionCompletion? PixelInspectionCompletion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedMarkText { get; init; }

    public string? ImageSetId { get; init; }
    public int? ImageSetItemIndex { get; init; }
    /// <summary>"OK", "NG" or null when the capture had no ground truth.</summary>
    public string? Truth { get; init; }
    /// <summary>"external", "builtIn", "forced", "placeholder" or null while the result is pending.</summary>
    public string? VerdictSource { get; init; }

    /// <summary>촬영 당시 이미지 세트 이름(세트 이름이 나중에 바뀌어도 당시 값을 남긴다). 세트에서 온 촬영이 아니거나 옛 기록은 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageSetName { get; init; }

    /// <summary>그 세트 항목을 만든 AI 생성 작업 번호("G-006"). 가져온 세트 · 옛 세트는 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageSetGenId { get; init; }

    /// <summary>촬영 순간 그 제품을 들고 있던 로봇 장치 ID. 들고 있던 로봇이 없거나 옛 기록은 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeldByRobotId { get; init; }
}

public sealed record RunCaptureSequenceLocation(string? UnitId, string SequenceId, string StepId, long Cycle, int Occurrence, long AcceptedOrder);

public sealed record RunInspectionRecord(string Id, string? FrameId, string? RequestJson, string? ResultJson);

public sealed record RunRecordingContext(string RecipeId, string RecipeName, string AppliedRecipeJson, string? BuildIdentity = null,
    string? ProjectPath = null, FirstUseAttemptRecord? FirstUseAttempt = null)
{
    public IReadOnlyList<Projects.SortDeadlineDefinition>? SortDeadlines { get; init; }
}
