using OpenVisionLab.Machine.Core.Layouts;

namespace OpenVisionLab.Machine.Core.Verification;

/// <summary>검증 조건(TC)의 분류. 화면의 "분류" 선택 상자 값과 1:1.</summary>
public enum VerificationCaseCategory
{
    NormalCycle,
    DefectBranch,
    SensorInterlock,
    AxisCylinder,
    VisionComm,
    ProductionScatter
}

/// <summary>검증 조건의 종류. 제목 · 기대 동작 문구는 이 값과 대상(장치 이름)으로 화면 쪽에서 만든다.</summary>
public enum VerificationCaseKind
{
    /// <summary>양품(OK) 1사이클 완주 · 택트. 기대: OK 배출. 걸린 시간은 기록만 하고 기준과 비교하지 않음.</summary>
    NormalCycleOk,
    /// <summary>스크래치 불량(NG) 푸셔 분리. 기대: NG 배출. 푸셔가 없는 유닛이면 UsesPusher=false("NG 배출 경로").</summary>
    DefectRejectNg,
    /// <summary>비전 응답 지연. 레시피에 분류 결정 시점이 있으면 실제 실행의 결과 적용 순서를 판정한다.</summary>
    VisionLatency,
    /// <summary>센서 미감지 타임아웃. 기대: FAULT 정지.</summary>
    SensorMissTimeout,
    /// <summary>센서 상시 ON 고착 감지. 기대: 인터록 확인.</summary>
    SensorStuckOn,
    /// <summary>실린더 전·후진 스트로크 동작. 기대: 목표 스트로크 도달.</summary>
    CylinderStroke,
    /// <summary>축 위치결정 오차(±1.5 mm). 기대: 정위치 도달.</summary>
    AxisPositioning,
    /// <summary>카메라 외부 비전 응답 타임아웃.</summary>
    VisionTimeout,
    /// <summary>카메라 조명 저하(Gain 0.65) · 노이즈.</summary>
    LightingDegradation,
    /// <summary>카메라 제품 위치 · 각도 편차(±10 mm / 4°).</summary>
    PositionAngleVariation,
    /// <summary>기준 세트 100프레임 전후 산포 변경 전후 비교. 기대: 과검/미검 0. 판정 안 함 대상.</summary>
    BaselineComparison
}

/// <summary>검증 조건의 실행 상태.</summary>
public enum VerificationCaseStatus
{
    NotRun,
    Running,
    Passed,
    Failed
}

/// <summary>검증 조건 실행 결과의 종류. 화면 문구는 이 값으로 VM이 만든다.</summary>
public enum VerificationCaseResultCode
{
    /// <summary>아직 결과 없음.</summary>
    None,
    /// <summary>기대 동작대로 끝남.</summary>
    Passed,
    /// <summary>기대 동작과 다르게 끝남. ResultDetail에 엔진이 낸 판정 문구가 있다.</summary>
    Failed,
    /// <summary>시안에 기대 동작이 없거나 기존 엔진으로 표현할 수 없어 판정하지 않음(상태는 NotRun).</summary>
    NoCriterion,
    /// <summary>실행 준비가 안 됨(자동 실행 정의 없음, 컴파일 오류 등). 상태는 NotRun. ResultDetail에 사유.</summary>
    NotReady
}

/// <summary>
/// 역할: 레시피에서 자동 생성한 검증 조건(TC) 한 건. 저장하지 않는 세션 값이다.
/// 흐름: 검증 케이스 자동 생성 구현(확장 지점 IVerificationCaseSource)이 만들고, 화면 VM이 Kind · 대상으로 문구를 만든다.
/// 상태: Status는 실행 쪽이 <c>with</c>로 바꾼다(기본 NotRun). 나머지는 불변.
/// 연관: IVerificationCaseSource(확장 지점), MachineProjectDocument(원천, 변경하지 않음).
/// </summary>
/// <param name="Id">"TC-001" 형식. 응답 지연 항목만 "TC-LAT"이며 번호를 소모하지 않는다.</param>
/// <param name="UnitId">대상이 속한 유닛 id. 유닛 소속이 없으면 null.</param>
/// <param name="TargetId">대상 장치(레이아웃 구성요소) id. 유닛 단위 항목은 null.</param>
/// <param name="TargetName">대상 장치 이름. 유닛 단위 항목은 null.</param>
/// <param name="UsesPusher">DefectRejectNg 전용: 유닛에 푸셔(실린더)가 있는가.</param>
/// <param name="Result">마지막 실행 결과 종류. 실행 전 None.</param>
/// <param name="ResultDetail">엔진이 낸 판정 · 사유 원문(Failed · NotReady일 때). 없으면 null.</param>
/// <param name="AlarmSequenceId">마지막 실행이 알람으로 끝났을 때 알람이 난 시퀀스 id. 알람이 아니면 null(지금 엔진 결과는 이 값을 주지 않는다).</param>
/// <param name="AlarmStepId">알람이 난 스텝 id. [원인 수정 →]이 원인 스텝(없으면 이 스텝)으로 이동하는 데 쓴다.</param>
/// <param name="AlarmCode">알람의 엔진 코드(SequenceExecutionErrorCode 이름). 외부 검사 오류 판정에 쓰며, 옛 결과는 null이다.</param>
public sealed record VerificationCase(
    string Id,
    VerificationCaseKind Kind,
    VerificationCaseCategory Category,
    string? UnitId,
    string? TargetId,
    string? TargetName,
    bool UsesPusher = true,
    VerificationCaseStatus Status = VerificationCaseStatus.NotRun,
    VerificationCaseResultCode Result = VerificationCaseResultCode.None,
    string? ResultDetail = null,
    string? AlarmSequenceId = null,
    string? AlarmStepId = null,
    string? AlarmCode = null,
    VerificationLoadCase? Load = null)
{
    public string? AuthoredTargetBindingId { get; init; }
    public bool SortDeadlineConfigured { get; init; }

    /// <summary>대상 장치의 배치 종류와 용도 프리셋(제목 문구용: 회전 축 · 진공 척). 유닛 단위 항목은 null.</summary>
    public LayoutComponentKind? TargetKind { get; init; }
    public string? TargetPreset { get; init; }
    public string? RuntimeTargetId => Load?.RuntimeTargetId ?? AuthoredTargetBindingId;
}

/// <summary>R54 template provenance and the runtime target resolved in the temporary configuration.</summary>
public sealed record VerificationLoadCase(string Template, int? RepeatIndex, string? RuntimeTargetId, bool MissingTarget);
