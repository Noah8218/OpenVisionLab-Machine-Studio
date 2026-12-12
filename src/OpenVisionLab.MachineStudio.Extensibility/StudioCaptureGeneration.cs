using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>촬영마다 이미지를 만드는 실행 경로와 이미지 세트의 실행 전 점검을 등록한다. 없으면 셸은 촬영마다 생성하는 카메라의 실행을 막는다.</summary>
public interface IStudioCaptureGenerationContribution
{
    IStudioCaptureGeneration Create(IStudioCaptureGenerationContext context);
}

public interface IStudioCaptureGeneration : IDisposable
{
    /// <summary>엔진이 생성 이미지를 기다리기 시작했다. 요청을 보내고 응답을 엔진 명령으로 넘길 때까지가 작업이다.</summary>
    Task HandleRequestReadyAsync();

    /// <summary>진행 중인 요청을 그만둔다. 그 뒤에도 새 요청을 받는다.</summary>
    void Cancel();

    /// <summary>카메라가 쓰는 이미지 세트 · 생성 프로그램 연결의 실행 전 점검 항목. 레시피와 파일을 바꾸지 않는다.</summary>
    Task<IReadOnlyList<RunCheckItem>> CheckAsync(MachineProjectDocument project, string? projectPath, bool builtInJudgment);
}

public interface IStudioCaptureGenerationContext
{
    MachineProjectDocument CurrentProject { get; }
    string? CurrentProjectPath { get; }
    SimulationSnapshot Snapshot { get; }
    Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command);
    void Log(string message);

    /// <summary>셸의 내장 판정으로 레시피 폴더 안 이미지 한 장을 판정한다.</summary>
    StudioImageJudge Judge { get; }
}

/// <summary>이미지 한 장의 내장 판정. 예외를 던지지 않고 실패는 NotMeasurable로 돌려준다.</summary>
public delegate VirtualCameraImageJudgment StudioImageJudge(string projectRoot, string relativePath, string sha256, long length,
    CameraGeometryDefinition? geometry, double maxDefectArea, CameraImageRoi? roi, string? pixelFormat);

public static class StudioImageJudgment
{
    /// <summary>레시피에 결함 면적 한도가 없을 때의 값.</summary>
    public const double DefaultMaxDefectAreaSquareMillimeters = 2;
}
