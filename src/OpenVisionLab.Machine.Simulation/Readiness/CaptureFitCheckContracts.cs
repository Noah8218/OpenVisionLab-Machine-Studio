using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 실행 전 촬영 자리 점검과 스텝 값 힌트. 격리 시험 실행으로 촬영 시점의 제품 · 카메라 자리를 읽는다. 모듈이 등록한다.
/// 등록이 없으면(공개판) 실행 전 점검에 촬영 자리 경고가 없고 스텝 값 힌트도 없다.
/// </summary>
public interface ICaptureFitCheck
{
    /// <summary>CheckAsync가 만든 항목인지.</summary>
    bool IsCaptureFitWarning(RunCheckItem item);

    Task<IReadOnlyList<RunCheckItem>> CheckAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null);

    Task<IReadOnlyList<RunStepValueHint>> HintsAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null);
}

/// <summary>스텝 값이 받는 범위 힌트(시안 R5B0). Suggested는 범위 가운데를 0.1로 반올림한 값이고, 알람 고칠 값(지금 값에 가장 가까운 값)과 다르다.</summary>
public sealed record RunStepValueHint(string SequenceId, string StepId, string Field, string Unit, double Min, double Max, double Suggested, bool CurrentInRange, string CaptureStepId);
