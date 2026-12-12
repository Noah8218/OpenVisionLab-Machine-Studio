using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Modules.Analysis.DryRun;

/// <summary>엔진 확장 지점 ICaptureFitCheck에 RunCaptureFitCheck(정적)를 잇는다.</summary>
internal sealed class CaptureFitCheck : ICaptureFitCheck
{
    public bool IsCaptureFitWarning(RunCheckItem item) => RunCaptureFitCheck.IsCaptureFitWarning(item);

    public Task<IReadOnlyList<RunCheckItem>> CheckAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null) =>
        RunCaptureFitCheck.CheckAsync(project, cancellationToken, readHeightReference, readGeneratedRaster);

    public Task<IReadOnlyList<RunStepValueHint>> HintsAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null) =>
        RunCaptureFitCheck.HintsAsync(project, cancellationToken, readHeightReference);
}
