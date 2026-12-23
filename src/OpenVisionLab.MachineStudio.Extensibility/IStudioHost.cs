using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>
/// 모듈 화면이 셸에 접근하는 창구. 모듈은 MainViewModel을 직접 보지 않는다.
/// 모든 멤버는 UI 스레드에서 쓴다. 지금은 문서 · 알림만 둔다. 선택 · 실행 상태 · 명령 · 되돌리기 기록은
/// 그것을 쓰는 첫 모듈을 옮길 때(3단계) 더한다.
/// </summary>
public interface IStudioHost
{
    /// <summary>지금 열린 레시피. 모듈은 읽기만 한다(편집은 셸 명령으로만 한다).</summary>
    MachineProjectDocument CurrentProject { get; }

    /// <summary>지금 레시피의 파일 경로. 아직 저장하지 않았으면 null.</summary>
    string? CurrentProjectPath { get; }

    /// <summary>다른 레시피를 열었거나 지금 레시피가 바뀌었을 때(편집 · 되돌리기 포함).</summary>
    event EventHandler? ProjectChanged;

    /// <summary>화면 아래 알림 한 줄. 이미 번역한 사용자 문구를 넘긴다.</summary>
    void Notify(string message);

    /// <summary>모듈이 여는 창의 소유 창(셸 창). 셸이 아직 뜨지 않았으면 null.</summary>
    System.Windows.Window? OwnerWindow { get; }

    /// <summary>
    /// 셸 화면 배율(1 · 1.06 · 1.15 · 1.5). 셸은 대화상자를 열 때 Width · Height에 이 값을 곱한다.
    /// 소유 창 크기를 기준으로 창 크기를 정하는 모듈은 이 값으로 나눠 둔다.
    /// </summary>
    double ShellScale { get; }

    /// <summary>모달이 아닌 문서 창(도움말 등)이 열린 동안 셸 전체에 덮개를 깐다. 창을 닫을 때 false로 끈다.</summary>
    void SetDocumentBackdrop(bool open);

    /// <summary>가장 최근 실행의 기록 ID(내보내기 파일에만 쓴다. 화면 글에는 쓰지 않는다). 없으면 null.</summary>
    string? LatestRunId { get; }

    /// <summary>실행 기록 태그(채널 ID · 축 ID.pos)를 사용자가 아는 장치 이름으로 바꾼다. 모르면 null.</summary>
    string? SignalDisplayName(string traceTag);

    /// <summary>지금 고른 것(1-c).</summary>
    IStudioSelection Selection { get; }

    /// <summary>실행 상태(1-c).</summary>
    IStudioRunState RunState { get; }

    /// <summary>엔진 명령(1-c).</summary>
    IStudioCommands Commands { get; }

    /// <summary>레시피 편집과 되돌리기(1-c).</summary>
    IStudioEditing Editing { get; }
}

/// <summary>언어가 바뀌면 표시 중인 알림의 제품 문구를 같은 리소스 키로 갱신하는 선택 기능.</summary>
public interface IStudioLocalizedNotifications
{
    void NotifyLocalized(string resourceKey);
}
