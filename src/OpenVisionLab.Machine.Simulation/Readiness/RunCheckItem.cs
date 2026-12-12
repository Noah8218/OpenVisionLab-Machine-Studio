using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Readiness;

public enum RunCheckTargetKind { Project, Unit, Component, Step, Setting }

/// <summary>점검 항목이 가리키는 곳. Step: Id=스텝 ID · SequenceId 필수, Unit: Id=유닛 ID(없으면 시퀀스 ID), Component: Id=레이아웃 부품 ID, Setting: Id=필드 경로, Project: 원래 TargetId 또는 null.</summary>
public sealed record RunCheckTarget(RunCheckTargetKind Kind, string? Id, string? SequenceId = null, string? Field = null);

public enum RunCheckFixKind { GoToTarget, SetValue, AddComponent, RegenerateSequence, OpenSettings, SendInput, RestoreLastGood, ReleaseCameraMount, RemoveComponent }

/// <summary>고칠 길 하나. Value는 SetValue에 넣을 값(불변 문화권 문자열), Component는 AddComponent로 더할 제안 부품.</summary>
public sealed record RunCheckFix(RunCheckFixKind Kind, string Code, IReadOnlyList<string> Arguments, RunCheckTarget Target,
    string? Value = null, string? AcceptedRange = null, LayoutComponentDefinition? Component = null);

/// <summary>
/// 역할: 실행 전 점검 결과 한 건(코드 · 심각도 · 대상 · 고칠 길 · 기술 원문)을 화면과 무관하게 나타낸다.
/// 흐름: RunCheckItemBuilder가 컴파일 결과와 프로젝트에서 만들고, Studio가 표시한다. 문구는 Studio가 `RunCheck.{Code}` · `RunCheck.Fix.{Fix.Code}` 키로 만든다.
/// 상태: 불변 레코드. Key가 같으면 같은 문제로 본다.
/// 인자 규칙(사용자 지시 2026-12-03, 화면 글에 내부 ID를 쓰지 않음): 이름이 있으면 이름, 이름이 빈 부품 · 장치 · 채널 · 축 · 유닛은 그 ID를 인자 하나로 넘긴다.
/// Studio가 문구를 만들 때 ID인 인자를 화면 이름으로 바꾼다(결론 · 고칠 단추 · 원인 줄). 스텝은 이름, 이름이 없으면 "#NN"(RunCheckItemBuilder.StepText). ID를 다른 글에 이어 붙이지 않는다.
/// 연관 클래스: RunCheckItemBuilder(생성), ProjectDocumentDiagnosticSeverity(심각도 재사용).
/// </summary>
public sealed record RunCheckItem(string Code, ProjectDocumentDiagnosticSeverity Severity, IReadOnlyList<string> Arguments,
    RunCheckTarget Target, IReadOnlyList<RunCheckFix> Fixes, string Detail)
{
    /// <summary>알람 띠 원인 줄에 줄마다 보일 카탈로그 키(없으면 빈 목록). 생성자 인자가 아니라 init로만 채운다.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>R5P1 · R5N1: 인자가 필요한 알람 띠 원인 줄(없으면 빈 목록). Notes 뒤에 한 줄씩 보인다.</summary>
    public IReadOnlyList<RunCheckCauseLine> CauseLines { get; init; } = [];

    /// <summary>R5ZH0: 알람 시점의 제품 지금 자리(촬영 빗나감 알람만, 없으면 null).</summary>
    public NearestProductPlace? NearestProduct { get; init; }

    /// <summary>화면 쪽(Studio)이 이미 만든 결론 문구. 있으면 `RunCheck.{Code}` 카탈로그 문구 대신 이 글을 그대로 보인다.
    /// 런타임 정의 컴파일 오류처럼 코드만으로는 "실행할 수 없는 설정"밖에 말할 수 없는 항목에, 실행 거부 알림과 같은 이유를 싣는 데 쓴다.</summary>
    public string? Conclusion { get; init; }

    public string Key => $"{Code}|{Target.Kind}|{Target.SequenceId}|{Target.Id}|{Target.Field}";
}

/// <summary>원인 줄 한 줄. Key · Arguments는 카탈로그 문구와 인자(문화권에 맞춘 문자열), SuffixKey가 있으면 같은 줄 끝에 덧붙인다(문구가 " · "로 시작).</summary>
public sealed record RunCheckCauseLine(string Key, IReadOnlyList<string> Arguments, string? SuffixKey = null, IReadOnlyList<string>? SuffixArguments = null);

/// <summary>알람 시점의 제품 이름 · 중심 자리와 시야 밖 어긋남(mm). XGapMm: 시야 앞이면 음수 · 뒤면 양수 · 안이면 0, YGapMm: 시야 밖이면 양수 · 아니면 0.</summary>
public sealed record NearestProductPlace(string Name, double X, double Y, double XGapMm, double YGapMm);
