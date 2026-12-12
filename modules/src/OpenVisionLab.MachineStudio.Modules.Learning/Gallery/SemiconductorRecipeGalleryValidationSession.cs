using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

/// <summary>
/// 갤러리 예제 하나의 검증 결과. ExternalProgramRequired는 실패가 아니다: 외부 3D 검사 프로그램의 결과를 기다려야 찍히는 촬영이라
/// 격리 드라이런으로는 끝까지 볼 수 없는 예제다. 실패 수 · 첫 실패에 넣지 않고 따로 센다(사용자 결정 2026-12-05 D5 b).
/// </summary>
internal enum SemiconductorRecipeGalleryValidationStatus
{
    Passed,
    Failed,
    ExternalProgramRequired
}

// FailureStep은 요약 줄에 보이는 글("#26 스텝 이름", 불러오기 · 컴파일 단계 이름)이다.
// FailureStepKey는 호환성 보고서(내보내기)에 남기는 원래 값(스텝 ID 또는 단계 이름)이다.
internal sealed record SemiconductorRecipeGalleryItemValidationOutcome(
    SemiconductorRecipeGalleryItemViewModel Item,
    SemiconductorRecipeGalleryValidationStatus Status,
    string FailureStep,
    string Detail,
    string FailureStepKey)
{
    internal bool IsPassed => Status == SemiconductorRecipeGalleryValidationStatus.Passed;
}

/// <summary>
/// Runs the gallery's ordered per-item validation and owns the translation
/// from a dry-run result to a gallery item outcome.
/// </summary>
internal sealed class SemiconductorRecipeGalleryValidationSession
{
    private readonly IStudioExampleContext _examples;
    private readonly Func<string, Task<SemiconductorRecipeGalleryValidationResult>> _validate;

    internal SemiconductorRecipeGalleryValidationSession(IStudioExampleContext examples)
        : this(examples, CreateDefaultValidator(examples))
    {
    }

    internal SemiconductorRecipeGalleryValidationSession(
        IStudioExampleContext examples,
        Func<string, Task<SemiconductorRecipeGalleryValidationResult>> validate)
    {
        _examples = examples ?? throw new ArgumentNullException(nameof(examples));
        _validate = validate ?? throw new ArgumentNullException(nameof(validate));
    }

    private static Func<string, Task<SemiconductorRecipeGalleryValidationResult>> CreateDefaultValidator(IStudioExampleContext examples)
    {
        var workflow = new SemiconductorRecipeGalleryValidationWorkflow(examples.ValidationTimeBudget, examples.HeightAssetReader);
        return sourcePath => workflow.ValidateAsync(sourcePath);
    }

    internal async Task ValidateAsync(
        IReadOnlyList<SemiconductorRecipeGalleryItemViewModel> items,
        Action<SemiconductorRecipeGalleryItemValidationOutcome> onItemValidated,
        Action<int, int> onProgress)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(onItemValidated);
        ArgumentNullException.ThrowIfNull(onProgress);

        for (var index = 0; index < items.Count; index++)
        {
            SemiconductorRecipeGalleryItemViewModel item = items[index];
            item.MarkValidationRunning();
            SemiconductorRecipeGalleryValidationResult validation =
                await _validate(item.SourcePath);
            onItemValidated(CreateOutcome(item, validation));
            onProgress(index + 1, items.Count);
        }
    }

    private SemiconductorRecipeGalleryItemValidationOutcome CreateOutcome(
        SemiconductorRecipeGalleryItemViewModel item,
        SemiconductorRecipeGalleryValidationResult validation)
    {
        string? stage = validation.FailureStage switch
        {
            SemiconductorRecipeGalleryValidationFailureStage.Load =>
                OpenVisionLanguageService.T("Gallery.ValidationLoadStage"),
            SemiconductorRecipeGalleryValidationFailureStage.SequenceMissing =>
                OpenVisionLanguageService.T("Gallery.ValidationCompileStage"),
            SemiconductorRecipeGalleryValidationFailureStage.Compile
                when string.IsNullOrWhiteSpace(validation.FailureStepId) =>
                OpenVisionLanguageService.T("Gallery.ValidationCompileStage"),
            _ => null
        };
        string failureStepKey = stage ?? validation.FailureStepId ?? string.Empty;
        string failureStep = stage ?? StepText(validation);
        if (RequiresExternalInspectionProgram(validation))
        {
            return new(item, SemiconductorRecipeGalleryValidationStatus.ExternalProgramRequired, failureStep,
                OpenVisionLanguageService.T("Gallery.ValidationExternalRequiredNote"), failureStepKey);
        }

        string detail = validation.FailureStage
            == SemiconductorRecipeGalleryValidationFailureStage.SequenceMissing
            ? OpenVisionLanguageService.T("Gallery.ValidationSequenceMissing")
            : validation.DryRunResult?.Outcome == RecipeDryRunOutcome.LimitReached
                // 러너 원문("hard limit of N ticks")은 틱 수만 알려 준다. 갤러리에는 허용한
                // 시뮬레이션 시간과 확인할 곳을 보이고, 원문은 워크플로 결과의 Detail에 남긴다.
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Gallery.ValidationTimeLimitFormat"),
                    _examples.ValidationTimeBudget.TotalSeconds)
                : FaultMessage(validation) ?? validation.Detail;
        return new(
            item,
            validation.IsPassed ? SemiconductorRecipeGalleryValidationStatus.Passed : SemiconductorRecipeGalleryValidationStatus.Failed,
            failureStep,
            detail,
            failureStepKey);
    }

    // 요약 줄의 스텝: 스텝 ID 대신 시퀀스 편집기와 같은 "#26 스텝 이름"(ScreenNames.Step, 시퀀스 안 1부터 센 번호).
    // 드라이런 시퀀스에서 먼저 찾고, 없으면 그 스텝 ID를 가진 다른 시퀀스에서 찾는다. 워크플로가 스텝 대신 시퀀스 ID를 넘기면 유닛 이름이다.
    // 원래 ID는 호환성 보고서(FailureStepKey)에만 남는다.
    private string StepText(SemiconductorRecipeGalleryValidationResult validation)
    {
        string? stepId = validation.FailureStepId;
        if (string.IsNullOrEmpty(stepId))
        {
            return string.Empty;
        }

        if (validation.Project is not { } project)
        {
            return OpenVisionLanguageService.T("ScreenName.UnknownStep");
        }

        string? sequenceId = validation.DryRunResult?.SequenceId;
        var sequence = project.Sequences.FirstOrDefault(candidate => candidate.Id == sequenceId && candidate.Steps.Any(step => step.Id == stepId))
            ?? project.Sequences.FirstOrDefault(candidate => candidate.Steps.Any(step => step.Id == stepId));
        if (sequence is not null)
        {
            return _examples.StepName(project, sequence.Id, stepId);
        }

        return project.Sequences.Any(candidate => candidate.Id == stepId)
            ? _examples.SequenceName(project, stepId)
            : OpenVisionLanguageService.T("ScreenName.UnknownStep");
    }

    // 실행이 멈춘(Faulted) 드라이런에서 멈춘 원인 오류. 드라이런 시퀀스의 마지막 오류를 먼저 보고, 없으면 오류가 있는 첫 시퀀스의 것을 쓴다.
    private static SequenceExecutionError? FaultError(SemiconductorRecipeGalleryValidationResult validation)
    {
        if (validation.DryRunResult is not { Outcome: RecipeDryRunOutcome.Faulted } result
            || result.FinalSnapshot?.Sequences is not { } sequences)
        {
            return null;
        }

        return sequences.FirstOrDefault(sequence =>
                string.Equals(sequence.SequenceId, result.SequenceId, StringComparison.Ordinal))?.LastError
            ?? sequences.Select(sequence => sequence.LastError).FirstOrDefault(lastError => lastError is not null);
    }

    // 외부 3D 검사 카메라의 등록 높이 기준은 외부 프로그램의 결과를 기다리는 실행에서만 찍는다. 격리 드라이런은 외부 결과를 기다리지 않으므로
    // 카메라가 촬영을 거절한다(CaptureInputInvalid · HeightReferenceRequiresLocalProductCapture). 이 거절은 레시피 결함이 아니라 검증 환경의 한계다.
    // 원인은 문맥 오류의 거절 코드 · 원인 값으로 고르고, 엔진 원문은 읽지 않는다.
    // 한계: 같은 원인 코드는 제품 없이 찍은 촬영에서도 나온다. 그 경우도 외부 3D 카메라라면 여기서는 구분하지 못한다.
    private static bool RequiresExternalInspectionProgram(SemiconductorRecipeGalleryValidationResult validation)
    {
        if (validation.Project is not { } project
            || FaultError(validation) is not { Code: SequenceExecutionErrorCode.CameraTriggerFailed } error
            || error.ContextError is not
            {
                CaptureRejectionCode: nameof(VirtualCameraTriggerErrorCode.CaptureInputInvalid),
                CaptureRejectionReason: "HeightReferenceRequiresLocalProductCapture"
            })
        {
            return false;
        }

        var step = project.Sequences.FirstOrDefault(sequence => sequence.Id == error.SequenceId)?.Steps
            .FirstOrDefault(candidate => candidate.Id == error.StepId);
        var camera = project.Devices.FirstOrDefault(device => device.Id == step?.TargetId)?.Camera;
        return camera?.Inspection?.Provider == CameraInspectionProvider.External3D;
    }

    // 실행이 멈춘(Faulted) 레시피는 엔진 원문("Camera trigger failed.") 대신 실행 알람 띠와 같은 문구를 보인다.
    // 촬영 거절 원인을 이미 설명하는 문구가 있으면 덧붙인다. 원문은 워크플로 결과의 Detail에 남는다.
    private string? FaultMessage(SemiconductorRecipeGalleryValidationResult validation)
    {
        if (validation.Project is not { } project || FaultError(validation) is not { } error)
        {
            return null;
        }

        string message = _examples.AlarmMessage(project, error);
        return TriggerRejectionCause(error) is { Length: > 0 } cause ? message + " · " + cause : message;
    }

    private static string? TriggerRejectionCause(SequenceExecutionError error)
    {
        if (error.Code != SequenceExecutionErrorCode.CameraTriggerFailed
            || error.ContextError is not { CaptureRejectionCode: nameof(VirtualCameraTriggerErrorCode.ImageNotJudgeable), CaptureRejectionReason: { Length: > 0 } reason })
        {
            return null;
        }

        // 실행 기록의 다시 판정과 같은 판정 불가 원인 문구. 문구가 없는 원인은 덧붙이지 않는다.
        string reasonText = OpenVisionLanguageService.T("RunHistory.Reinspect.Reason." + reason, string.Empty, string.Empty);
        return reasonText.Length == 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Reinspect.NotMeasurable"), reasonText);
    }
}
