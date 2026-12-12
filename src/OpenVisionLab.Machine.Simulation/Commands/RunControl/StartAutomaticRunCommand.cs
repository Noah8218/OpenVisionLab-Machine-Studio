using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Commands;

/// <summary>
/// Atomically applies the configured start input, starts its sequence, and
/// optionally switches the simulation to real-time automatic operation.
/// </summary>
public sealed class StartAutomaticRunCommand : SimulationCommand
{
    public StartAutomaticRunCommand(
        bool beginRealTime = true,
        bool waitForExternalResult = false,
        int? feedCountOverride = null,
        bool? repeatOverride = null,
        bool ngSampleOverride = false,
        string? ngSampleCameraId = null,
        CaptureConditionValues? captureCondition = null)
    {
        BeginRealTime = beginRealTime;
        WaitForExternalResult = waitForExternalResult;
        FeedCountOverride = feedCountOverride;
        RepeatOverride = repeatOverride;
        NgSampleOverride = ngSampleOverride;
        NgSampleCameraId = ngSampleCameraId;
        CaptureCondition = captureCondition;
    }

    /// <summary>이번 실행에만 쓰는 투입 수(1~100). null이면 프로젝트 값.</summary>
    public int? FeedCountOverride { get; }

    /// <summary>이번 실행에만 쓰는 반복 여부. null이면 프로젝트 값.</summary>
    public bool? RepeatOverride { get; }

    /// <summary>true면 이번 실행에서 투입되는 제품을 모두 NG 샘플로 만든다(레시피 NG 규칙 대신).</summary>
    public bool NgSampleOverride { get; }

    /// <summary>NG 샘플로 만든 제품이 NG를 내는 카메라 Id. null이면 모든 카메라. NgSampleOverride가 true일 때만 쓴다.</summary>
    public string? NgSampleCameraId { get; }

    /// <summary>이번 실행에만 쓰는 촬영 조건 값. null이면 조건 없음.</summary>
    public CaptureConditionValues? CaptureCondition { get; }

    public bool BeginRealTime { get; }

    public bool WaitForExternalResult { get; }

    public object? ExecutionOptions { get; init; }

    /// <summary>Explicitly start a new cycle in place of the named post-reset retry, for ExpectedRuntime only.</summary>
    public string? ReplaceResetRetrySequenceId { get; init; }
}
