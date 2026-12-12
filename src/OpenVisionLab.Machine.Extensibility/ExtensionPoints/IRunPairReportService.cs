using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 두 실행의 촬영 한 쌍을 비교 보고서 파일(.ovrunpair)로 저장 · 다시 여는 자리. 보고서 형식(RunPairReport)은 코어 기록 형식이고,
/// 파일 형식과 원본 검증은 모듈이 맡는다. 등록되지 않았으면 실행 기록의 [비교 보고서 저장 · 열기]가 "전체판에서 제공"을 알린다.
/// 오류: 형식 · 원본 검증 실패는 InvalidDataException이며 Data["reason"](예: hashMismatch · unsupportedVersion)과 Data["role"](compared · selected)에 이유를 담는다.
/// </summary>
public interface IRunPairReportService
{
    RunPairReport Create(MachineRunRecord comparedRun, RunCaptureRecord comparedCapture, MachineRunRecord selectedRun, RunCaptureRecord selectedCapture);

    void Write(string path, RunPairReport report, CancellationToken cancellationToken = default);

    RunPairReport Read(string path, CancellationToken cancellationToken = default);
}
