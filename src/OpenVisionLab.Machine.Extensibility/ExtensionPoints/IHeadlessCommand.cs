namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 창 없이 끝나는 명령줄 실행 하나. 앱은 시작 인수 중 하나가 <see cref="Switches"/>에 있으면 화면을 띄우지 않고
/// <see cref="RunAsync"/>의 종료 코드로 끝낸다. 등록한 모듈이 없으면 그 인수는 일반 시작 인수로 취급된다.
/// </summary>
public interface IHeadlessCommand
{
    /// <summary>이 명령을 고르는 인수 이름(예: --name). 대소문자는 구분하지 않는다.</summary>
    IReadOnlyList<string> Switches { get; }

    /// <summary>출력은 표준 출력 · 표준 오류에 쓴다. 0은 성공, 1은 실행 실패, 2는 인수 오류다.</summary>
    Task<int> RunAsync(IReadOnlyList<string> args);
}
