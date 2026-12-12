using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Simulation.Sequences;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

internal enum SemiconductorRecipeGalleryValidationFailureStage
{
    None,
    SequenceMissing,
    Compile,
    Load
}

// Project는 실행이 멈췄을 때 갤러리가 알람 문구(스텝 · 장치 이름)를 만들 때 쓴다. 불러오기 전 실패면 null이다.
internal sealed record SemiconductorRecipeGalleryValidationResult(
    RecipeDryRunResult? DryRunResult,
    SemiconductorRecipeGalleryValidationFailureStage FailureStage,
    string? FailureStepId,
    string Detail,
    MachineProjectDocument? Project = null)
{
    internal bool IsPassed => DryRunResult?.Outcome == RecipeDryRunOutcome.Completed;
}

internal sealed class SemiconductorRecipeGalleryValidationWorkflow
{
    private readonly ProjectDocumentFileStore _projectStore = new();
    // 시험 실행은 분석 모듈(엔진 확장 지점 IRecipeDryRun)이 맡는다. 모듈마다 로드 문맥이 달라 형식을 직접 쓰지 않는다.
    private static IRecipeDryRun DryRun => OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<IRecipeDryRun>()
        ?? throw new InvalidOperationException("Recipe dry run module is not loaded.");
    private readonly TimeSpan _budget;
    private readonly Func<string, Func<string, int, byte[]>> _heightAssetReader;

    internal SemiconductorRecipeGalleryValidationWorkflow(TimeSpan budget, Func<string, Func<string, int, byte[]>> heightAssetReader)
    {
        if (budget <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(budget));
        }

        _budget = budget;
        _heightAssetReader = heightAssetReader ?? throw new ArgumentNullException(nameof(heightAssetReader));
    }

    internal async Task<SemiconductorRecipeGalleryValidationResult> ValidateAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var project = await _projectStore.LoadAsync(sourcePath, cancellationToken);
            string? sequenceId = project.Simulation.AutomaticRun?.SequenceId;
            if (string.IsNullOrWhiteSpace(sequenceId))
            {
                return new(
                    null,
                    SemiconductorRecipeGalleryValidationFailureStage.SequenceMissing,
                    null,
                    string.Empty);
            }

            int maximumTicks = RecipeDryRunLimits.MaximumTicksFor(_budget, project.Simulation.FixedStepMilliseconds);
            // 앱에서 예제를 실행할 때와 같은 입력으로 검증한다: 높이 기준 자산은 예제 파일 옆 assets에서 읽고
            // (ImageSetJudgmentPreparer.CompileProject와 같은 RegisteredHeightAssetReader), 장착 · 소유 제품 · 라인스캔 카메라는
            // 컴파일러의 장면 기준 촬영 문맥으로 찍는다. 이 둘이 없으면 실행에서는 되는 예제가 갤러리에서만 거절 · 촬영 실패가 된다.
            var result = await DryRun.RunAsync(
                project,
                sequenceId,
                maximumTicks,
                cancellationToken,
                readHeightReference: _heightAssetReader(sourcePath),
                useSequenceCapture: true);
            var failureStepId = result.FirstIssue?.StepId
                ?? result.FirstCheckpointMismatch?.StepId
                ?? (result.Outcome == RecipeDryRunOutcome.Rejected
                    ? null
                    : result.Timeline.LastOrDefault()?.StepId ?? sequenceId);
            var failureStage = result.Outcome == RecipeDryRunOutcome.Rejected
                ? SemiconductorRecipeGalleryValidationFailureStage.Compile
                : SemiconductorRecipeGalleryValidationFailureStage.None;

            return new(result, failureStage, failureStepId, result.Detail, project);
        }
        catch (Exception exception)
        {
            return new(
                null,
                SemiconductorRecipeGalleryValidationFailureStage.Load,
                null,
                exception.Message);
        }
    }
}
