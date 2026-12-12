using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>"바닥 구역 · 변경 미리보기"의 [적용 방식] 항목. IsEnabled가 false인 항목은 목록에 보이되 고를 수 없고 Reason이 이유를 적는다.</summary>
public sealed record FloorZoneModeOption(string Key, string Text, bool IsEnabled, string? Reason)
{
    public override string ToString() => Text;
}

/// <summary>
/// 역할: [장비·공정 → 바닥 구역 좌표 입력…] 창(시안 r43ZoneCoordinates → r43ZoneDraft). 1단계는 X/Y 시작 · 끝(mm) 입력,
/// [포함 대상 미리보기]를 누르면 같은 창이 2단계(변경 미리보기)로 바뀌어 포함 장치 수 · 완전/부분 포함 유닛 · 적용 방식을 보인다.
/// 적용 방식 중 "배치 구역만 기록"은 레시피에 구역 항목을 새로 저장해야 해(저장 형식 변경) 고를 수 없게 두고,
/// "완전 포함 유닛만 새 스테이션으로"만 반영한다. 반영은 UnitBlueprintWorkflow가 편집 이력 한 건으로 한다.
/// </summary>
public sealed class FloorZoneDialogViewModel : ViewModelBase
{
    private const string AnnotationMode = "annotation";
    private const string StationMode = "station";

    private readonly UnitBlueprintWorkflow _workflow;
    private string _x0Text = "0";
    private string _x1Text = "1200";
    private string _y0Text = "-400";
    private string _y1Text = "400";
    private string _zoneName = OpenVisionLanguageService.Tr("새 유닛 구역");
    private bool _isPreview;
    private string? _errorText;
    private FloorZonePreview? _preview;
    private IReadOnlyList<FloorZoneModeOption> _modes = [];
    private FloorZoneModeOption? _selectedMode;

    internal FloorZoneDialogViewModel(UnitBlueprintWorkflow workflow)
    {
        _workflow = workflow;
        PreviewCommand = new RelayCommand(_ => TryPreview());
        ApplyCommand = new RelayCommand(_ =>
        {
            if (TryApply()) CloseRequested?.Invoke();
        });
    }

    public ICommand PreviewCommand { get; }
    public ICommand ApplyCommand { get; }
    internal event Action? CloseRequested;

    public string X0Text { get => _x0Text; set => SetProperty(ref _x0Text, value ?? string.Empty); }
    public string X1Text { get => _x1Text; set => SetProperty(ref _x1Text, value ?? string.Empty); }
    public string Y0Text { get => _y0Text; set => SetProperty(ref _y0Text, value ?? string.Empty); }
    public string Y1Text { get => _y1Text; set => SetProperty(ref _y1Text, value ?? string.Empty); }

    public string ZoneName
    {
        get => _zoneName;
        set { if (SetProperty(ref _zoneName, value ?? string.Empty)) ErrorText = null; }
    }

    public bool IsPreview
    {
        get => _isPreview;
        private set
        {
            if (!SetProperty(ref _isPreview, value)) return;
            OnPropertyChanged(nameof(IsCoordinateStep));
            OnPropertyChanged(nameof(Title));
        }
    }

    public bool IsCoordinateStep => !_isPreview;

    public string Title => _isPreview ? OpenVisionLanguageService.Tr("바닥 구역 · 변경 미리보기") : OpenVisionLanguageService.Tr("바닥 구역 · 좌표 입력");

    public string IncludedText => _preview is null ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("포함 장치 {0}개 · 장착된 장치는 함께 포함합니다."), _preview.ComponentIds.Count);

    public string FullUnitsText => _preview is null ? string.Empty
        : OpenVisionLanguageService.Tr("완전 포함 유닛") + ": " + UnitNames(_preview.FullUnits);

    public string PartialUnitsText => _preview is null ? string.Empty
        : OpenVisionLanguageService.Tr("부분 포함 유닛") + ": " + UnitNames(_preview.PartialUnits);

    public IReadOnlyList<FloorZoneModeOption> Modes
    {
        get => _modes;
        private set => SetProperty(ref _modes, value);
    }

    public FloorZoneModeOption? SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (value is { IsEnabled: false }) return;
            if (SetProperty(ref _selectedMode, value)) ErrorText = null;
        }
    }

    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    /// <summary>[포함 대상 미리보기]: 좌표가 맞고 구역 안에 장치가 있으면 2단계로 넘어간다. 아니면 1단계에 원인을 보인다.</summary>
    public bool TryPreview()
    {
        if (!TryParse(_x0Text, out var x0) | !TryParse(_x1Text, out var x1) | !TryParse(_y0Text, out var y0) | !TryParse(_y1Text, out var y1))
        {
            ErrorText = OpenVisionLanguageService.Tr("구역 좌표의 시작/끝과 범위를 확인하세요.");
            return false;
        }

        var preview = _workflow.PreviewZone(x0, x1, y0, y1, out var error);
        if (preview is null)
        {
            ErrorText = error;
            return false;
        }

        _preview = preview;
        var annotationReason = OpenVisionLanguageService.Tr("배치 구역만 기록하려면 레시피 저장 형식에 구역 항목을 더해야 해 아직 쓸 수 없습니다.");
        var modes = new List<FloorZoneModeOption> { new(AnnotationMode, OpenVisionLanguageService.Tr("배치 구역만 기록 · 기존 소속 유지"), false, annotationReason) };
        if (preview.FullUnits.Count > 0) modes.Add(new(StationMode, OpenVisionLanguageService.Tr("완전 포함 유닛만 새 스테이션으로"), true, null));
        Modes = modes;
        _selectedMode = modes.FirstOrDefault(mode => mode.IsEnabled);
        OnPropertyChanged(nameof(SelectedMode));
        ErrorText = _selectedMode is null
            ? OpenVisionLanguageService.Tr("구역에 모두 들어간 유닛이 없어 적용할 수 있는 방식이 없습니다. 구역을 넓혀 유닛의 모든 장치가 들어가게 하세요.")
            : null;
        foreach (var name in new[] { nameof(IncludedText), nameof(FullUnitsText), nameof(PartialUnitsText) }) OnPropertyChanged(name);
        IsPreview = true;
        return true;
    }

    /// <summary>[구역 적용]. 성공하면 true(창을 닫는다).</summary>
    public bool TryApply()
    {
        if (_preview is null || _selectedMode is not { Key: StationMode })
        {
            ErrorText ??= OpenVisionLanguageService.Tr("구역에 모두 들어간 유닛이 없어 적용할 수 있는 방식이 없습니다. 구역을 넓혀 유닛의 모든 장치가 들어가게 하세요.");
            return false;
        }
        if (_workflow.TryApplyZoneAsStation(_preview, _zoneName, out var error)) return true;
        ErrorText = error;
        return false;
    }

    private static bool TryParse(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    private static string UnitNames(IReadOnlyList<MachineUnitDefinition> units) =>
        units.Count == 0 ? OpenVisionLanguageService.Tr("없음") : string.Join(", ", units.Select(unit => unit.Name));
}
