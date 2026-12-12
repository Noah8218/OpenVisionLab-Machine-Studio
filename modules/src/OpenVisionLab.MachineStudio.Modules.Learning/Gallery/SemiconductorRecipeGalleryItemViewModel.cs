using System.Globalization;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

public sealed class SemiconductorRecipeGalleryItemViewModel : ViewModelBase
{
    private string _validationStatusText = string.Empty;
    private bool _isValidationRunning;
    private bool _isValidationPassed;
    private bool _isValidationFailed;
    private bool _isValidationExternalRequired;
    private string _validationBuildIdentity = string.Empty;
    private string _validationBuildCompactIdentity = string.Empty;
    private string _validationSourceCommit = string.Empty;
    private string _validationSourceState = string.Empty;
    private bool _validationIsExactCommit;
    private string _validationStepId = string.Empty;
    private string _validationDetail = string.Empty;

    public required string SourcePath { get; init; }
    public required string FileName { get; init; }
    public required string DisplayName { get; init; }
    public RecipeExampleCard? PreviewCard { get; init; }
    public string PreviewTitle => PreviewCard?.DisplayTitle ?? DisplayName;
    public string PreviewSubtitle => PreviewCard is not { } card ? EquipmentFocus :
        string.Join(" · ", card.Parts.Select(part => $"{OpenVisionLanguageService.Tr(part.Name)} {part.Count}"));
    public required string ProjectSchema { get; init; }
    public required string SequenceName { get; init; }
    public required string EquipmentFocus { get; init; }
    public required string TopologySummary { get; init; }
    public required int AxisCount { get; init; }
    public required int SensorCount { get; init; }
    public required int CylinderCount { get; init; }
    public required int ConveyorCount { get; init; }
    public required int WorkpieceCount { get; init; }
    public required int DeviceCount { get; init; }
    public required int ChannelCount { get; init; }
    public required int ComponentCount { get; init; }
    public required int StepCount { get; init; }

    public string ValidationStatusText
    {
        get => _validationStatusText;
        private set => SetProperty(ref _validationStatusText, value);
    }

    public bool IsValidationRunning
    {
        get => _isValidationRunning;
        private set => SetProperty(ref _isValidationRunning, value);
    }

    public bool IsValidationPassed
    {
        get => _isValidationPassed;
        private set => SetProperty(ref _isValidationPassed, value);
    }

    public bool IsValidationFailed
    {
        get => _isValidationFailed;
        private set => SetProperty(ref _isValidationFailed, value);
    }

    /// <summary>외부 3D 검사 프로그램이 있어야 끝까지 검증할 수 있는 예제(실패 아님). 칩은 회색 "외부 프로그램 필요"이고 아래에 ValidationNoteText 한 줄이 붙는다.</summary>
    public bool IsValidationExternalRequired
    {
        get => _isValidationExternalRequired;
        private set
        {
            if (SetProperty(ref _isValidationExternalRequired, value))
            {
                OnPropertyChanged(nameof(ValidationNoteText));
            }
        }
    }

    public string ValidationNoteText => IsValidationExternalRequired
        ? OpenVisionLanguageService.T("Gallery.ValidationExternalRequiredNote")
        : string.Empty;

    public bool HasValidationResult => IsValidationPassed || IsValidationFailed || IsValidationExternalRequired;

    /// <summary>호환성 보고서의 결과 값: "passed" · "failed" · "externalRequired".</summary>
    internal string ValidationOutcomeKey => IsValidationPassed ? "passed" : IsValidationExternalRequired ? "externalRequired" : "failed";
    public string ValidationBuildIdentity => _validationBuildIdentity;
    public string ValidationSourceCommit => _validationSourceCommit;
    public string ValidationSourceState => _validationSourceState;
    public bool ValidationIsExactCommit => _validationIsExactCommit;
    public string ValidationStepId => _validationStepId;
    public string ValidationDetail => _validationDetail;
    public string ValidationContextCompactText => HasValidationResult
        ? $"{ProjectSchema} · {_validationBuildCompactIdentity}"
        : ProjectSchema;
    public string ValidationContextDetailText => HasValidationResult
        ? string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.ValidationContextFormat"),
            ProjectSchema,
            ValidationBuildIdentity)
        : string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.ProjectSchemaFormat"),
            ProjectSchema);

    internal void ResetValidation()
    {
        ValidationStatusText = OpenVisionLanguageService.T("Gallery.ValidationPending");
        IsValidationRunning = false;
        IsValidationPassed = false;
        IsValidationFailed = false;
        IsValidationExternalRequired = false;
        _validationBuildIdentity = string.Empty;
        _validationBuildCompactIdentity = string.Empty;
        _validationSourceCommit = string.Empty;
        _validationSourceState = string.Empty;
        _validationIsExactCommit = false;
        _validationStepId = string.Empty;
        _validationDetail = string.Empty;
        RaiseValidationContextChanged();
    }

    internal void MarkValidationRunning()
    {
        ValidationStatusText = OpenVisionLanguageService.T("Gallery.ValidationRunning");
        IsValidationRunning = true;
        IsValidationPassed = false;
        IsValidationFailed = false;
        IsValidationExternalRequired = false;
    }

    internal void MarkValidationCompleted(
        SemiconductorRecipeGalleryValidationStatus status,
        string buildIdentity,
        string compactBuildIdentity,
        string sourceCommit,
        string sourceState,
        bool isExactCommit,
        string stepId,
        string detail)
    {
        ValidationStatusText = OpenVisionLanguageService.T(status switch
        {
            SemiconductorRecipeGalleryValidationStatus.Passed => "Gallery.ValidationPassed",
            SemiconductorRecipeGalleryValidationStatus.ExternalProgramRequired => "Gallery.ValidationExternalRequired",
            _ => "Gallery.ValidationFailed"
        });
        IsValidationRunning = false;
        IsValidationPassed = status == SemiconductorRecipeGalleryValidationStatus.Passed;
        IsValidationFailed = status == SemiconductorRecipeGalleryValidationStatus.Failed;
        IsValidationExternalRequired = status == SemiconductorRecipeGalleryValidationStatus.ExternalProgramRequired;
        _validationBuildIdentity = buildIdentity;
        _validationBuildCompactIdentity = compactBuildIdentity;
        _validationSourceCommit = sourceCommit;
        _validationSourceState = sourceState;
        _validationIsExactCommit = isExactCommit;
        _validationStepId = stepId;
        _validationDetail = detail;
        RaiseValidationContextChanged();
    }

    private void RaiseValidationContextChanged()
    {
        OnPropertyChanged(nameof(HasValidationResult));
        OnPropertyChanged(nameof(ValidationBuildIdentity));
        OnPropertyChanged(nameof(ValidationSourceCommit));
        OnPropertyChanged(nameof(ValidationSourceState));
        OnPropertyChanged(nameof(ValidationIsExactCommit));
        OnPropertyChanged(nameof(ValidationStepId));
        OnPropertyChanged(nameof(ValidationDetail));
        OnPropertyChanged(nameof(ValidationContextCompactText));
        OnPropertyChanged(nameof(ValidationContextDetailText));
    }
}
