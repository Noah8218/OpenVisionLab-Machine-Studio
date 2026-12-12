using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Verification;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 레시피에서 검증 케이스를 자동으로 만드는 자리. 케이스 형식(VerificationCase)과 케이스를 실행 · 판정하는 일은 코어가 한다.
/// 등록되지 않았으면 검증 목록이 비고, 목록 자리에 "검증 케이스 자동 생성은 전체판에서 제공" 안내가 보인다.
/// </summary>
public interface IVerificationCaseSource
{
    /// <summary>기본 검증 케이스(정상 사이클 · 센서 · 실린더 · 축 · 조명 · 위치 변동 등). 프로젝트를 바꾸지 않는다.</summary>
    IReadOnlyList<VerificationCase> Generate(MachineProjectDocument project);

    /// <summary>부하 검증용 세션. 원본 프로젝트는 바꾸지 않고 복사본으로 만든다.</summary>
    IVerificationLoadSession CreateLoad(MachineProjectDocument project);
}

public interface IVerificationLoadSession
{
    IReadOnlyList<VerificationCase> Cases { get; }

    bool AutomaticRunIncludesAddedSequences { get; }

    /// <summary>실행마다 같은 스냅숏에서 새 문서를 만든다.</summary>
    MachineProjectDocument CreateRunProject();
}
