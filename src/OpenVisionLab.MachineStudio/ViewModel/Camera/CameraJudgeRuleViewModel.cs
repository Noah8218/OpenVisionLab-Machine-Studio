using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 선택 카메라의 내장 판정 기준(NG 결함 면적) 미리보기 값 · 입력 검증 · 레시피 적용 · 복원을 맡는다(spec5 R234).
/// 상태: 미리보기 값은 레시피에 저장하지 않는다. 레시피에 쓰는 것은 [레시피에 적용]뿐이고, 미적용 편집이 있으면 레시피가 바뀌어도 덮어쓰지 않는다.
/// 연관 클래스: CameraCommissioningViewModel(JudgeRule 속성으로 만들고 상태가 바뀔 때 Refresh 호출), CameraJudgeRuleDialogView(입력 창).
/// 알려진 한계: 실행 취소 이름("내장 판정 기준 명시 반영")은 정의 변경 경로가 이름을 받지 않아 붙이지 못한다.
/// </summary>
public sealed class CameraJudgeRuleViewModel : ViewModelBase
{
    // MachineProjectLayoutValidator의 CameraImageJudgmentInvalid 검사(0.1~500)와 같은 값이다. 그쪽에는 접근 가능한 상수가 없다.
    internal const double MinAreaMm2 = 0.1;
    internal const double MaxAreaMm2 = 500;
    internal const double DefaultAreaMm2 = 2.0;

    /// <summary>한 픽셀의 가로 · 세로 크기(mm). 형상이 없으면 시야(기본 120 mm) ÷ 해상도(기본 128 px).</summary>
    internal static (double X, double Y) PixelSizeMm(VirtualCameraDefinition camera)
    {
        var geometry = camera.Geometry;
        var fov = camera.NumericalInput?.FieldOfView ?? 120;
        return ((geometry?.FieldOfViewWidth ?? fov) / Math.Max(1, geometry?.ResolutionWidth ?? camera.SingleImageSource?.Width ?? 128),
            (geometry?.FieldOfViewHeight ?? fov) / Math.Max(1, geometry?.ResolutionHeight ?? camera.SingleImageSource?.Height ?? 128));
    }

    /// <summary>9픽셀 최소 검출 면적(mm²) = 9 × 가로 픽셀 × 세로 픽셀. 이보다 작은 불량 기준은 이 분해능에서 잡기 어렵다.</summary>
    internal static double MinimumDetectableAreaMm2(VirtualCameraDefinition camera)
    {
        var (x, y) = PixelSizeMm(camera);
        return 9 * x * y;
    }

    /// <summary>
    /// 사용자 결정 2026-12-03(시안 v22 "권장대로"): 새로 넣은 2D 카메라에 저장된 불량 기준이 없으면 그 카메라의 최소 검출 면적 이상(0.1 mm² 올림)으로 넣는다.
    /// 기본 2 mm²는 기본 카메라(120 mm ÷ 128 px)의 최소 검출 약 7.9 mm²보다 작아 새 카메라마다 "기준이 분해능 추정 최소보다 작음"이 떴다.
    /// 저장값이 없는 기존 카메라의 기본값(DefaultAreaMm2)은 바꾸지 않으므로 기존 레시피의 판정은 그대로다.
    /// </summary>
    internal static void ApplyDetectableDefaultLimit(DeviceDefinition? device)
    {
        if (device?.Camera is not { } camera || camera.NumericalInput?.InputKind != NumericalCameraInputKind.Image2D
            || camera.ImageJudgment?.MaxDefectAreaSquareMillimeters is not null) return;
        var minimum = MinimumDetectableAreaMm2(camera);
        if (!double.IsFinite(minimum) || minimum <= DefaultAreaMm2) return;
        camera.ImageJudgment ??= new CameraImageJudgmentDefinition();
        camera.ImageJudgment.MaxDefectAreaSquareMillimeters = Math.Min(MaxAreaMm2, Math.Ceiling(minimum * 10) / 10);
    }

    private readonly Func<DeviceDefinition?> _selectedCamera;
    private readonly Func<Action, bool>? _applyDefinitionChange;
    private readonly Func<bool> _canEdit;
    private readonly Action<string> _notify;
    private readonly Action _markProjectChanged;
    private string? _syncedCameraId;
    private double _syncedRecipe = DefaultAreaMm2;
    private double _preview = DefaultAreaMm2;
    private string _previewText = Format(DefaultAreaMm2);
    private string _errorText = string.Empty;
    private string _footerErrorText = string.Empty;
    private double _clampTarget = MaxAreaMm2;

    internal CameraJudgeRuleViewModel(
        Func<DeviceDefinition?> selectedCamera,
        Func<Action, bool>? applyDefinitionChange,
        Func<bool> canEdit,
        Action<string> notify,
        Action markProjectChanged)
    {
        _selectedCamera = selectedCamera ?? throw new ArgumentNullException(nameof(selectedCamera));
        _applyDefinitionChange = applyDefinitionChange;
        _canEdit = canEdit ?? throw new ArgumentNullException(nameof(canEdit));
        _notify = notify ?? throw new ArgumentNullException(nameof(notify));
        _markProjectChanged = markProjectChanged ?? throw new ArgumentNullException(nameof(markProjectChanged));
        OpenDialogCommand = new RelayCommand(_ => OpenDialog(), _ => CanApplyToRecipe && ShowDialog is not null);
        ApplyPreviewCommand = new RelayCommand(_ =>
        {
            if (ApplyPreview(PreviewAreaText)) PreviewAccepted?.Invoke();
        });
        ApplyToRecipeCommand = new RelayCommand(_ => ApplyToRecipe(), _ => CanApplyToRecipe);
        RestoreCommand = new RelayCommand(_ => Restore(), _ => CanApplyToRecipe);
        ClampToMaxCommand = new RelayCommand(_ => PreviewAreaMm2 = _clampTarget, _ => CanClampToMax);
        Sync();
    }

    /// <summary>창을 띄운다. 시험에서는 이 속성을 바꿔 끼운다.</summary>
    internal Func<CameraJudgeRuleViewModel, bool?>? ShowDialog { get; set; }
    internal event Action? PreviewAccepted;

    public ICommand OpenDialogCommand { get; }
    public ICommand ApplyPreviewCommand { get; }
    public ICommand ApplyToRecipeCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand ClampToMaxCommand { get; }

    public bool IsAvailable => _selectedCamera()?.Camera is not null;

    public bool CanApplyToRecipe => IsAvailable && _canEdit();

    /// <summary>레시피에 저장된 NG 면적 기준(mm²). 저장값이 없으면 판정기 기본값 2.</summary>
    public double RecipeAreaMm2 => _selectedCamera()?.Camera?.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? DefaultAreaMm2;

    public double PreviewAreaMm2
    {
        get => _preview;
        internal set
        {
            _preview = value;
            _previewText = Format(value);
            if (InRange(value)) _footerErrorText = string.Empty;
            RaiseAll();
        }
    }

    /// <summary>창 입력 칸의 편집 중 문자열. [취소]로 닫으면 미리보기 값은 그대로이고 다음에 열 때 미리보기 값으로 다시 채운다.</summary>
    public string PreviewAreaText
    {
        get => _previewText;
        set
        {
            if (!SetProperty(ref _previewText, value ?? string.Empty)) return;
            if (_errorText.Length == 0) return;
            _errorText = string.Empty; // 입력을 고치면 이전 검증 오류 문구는 낡은 것이라 지운다.
            OnPropertyChanged(nameof(ErrorText));
        }
    }

    public string ErrorText => _errorText;

    public string FooterErrorText => _footerErrorText;

    public bool CanClampToMax => _footerErrorText.Length > 0;

    public string ClampButtonText => OpenVisionLanguageService.T(_clampTarget == MinAreaMm2 ? "R234.ClampMin" : "R234.ClampMax");

    // R234.StatusSynced · StatusPending은 영어 열도 한국어라, 같은 한국어에 영어가 있는 키를 쓴다.
    public string StatusText => OpenVisionLanguageService.T(_preview == RecipeAreaMm2 && ReadRoiDraft?.Invoke().Changed != true && IsVariationDraftPending?.Invoke() != true
        ? "Vision.SyncedWithRecipe" : "S1Z.HeightSim.SyncPending");

    internal Func<(bool Changed, CameraImageRoi? Value)>? ReadRoiDraft { get; set; }
    internal Func<Action, bool>? ApplyRoiDefinitionChange { get; set; }
    internal void NotifyRoiDraftChanged() => OnPropertyChanged(nameof(StatusText));

    /// <summary>
    /// 같은 바닥 단추가 함께 저장 · 복원하는 영상 변동 초안(3단계 슬라이더). 시안 r50RuleFooter는 바닥을 한 벌만 두므로
    /// CameraCommissioningViewModel이 변동 초안을 여기에 이어 붙인다. 없으면 판정 기준만 다룬다.
    /// </summary>
    internal Func<bool>? IsVariationDraftPending { get; set; }
    /// <summary>변동 초안을 레시피에 쓴다. false면 검증에서 막혀 쓰지 않았다(이유는 변동 초안의 상태 글).</summary>
    internal Func<bool>? ApplyVariationDraft { get; set; }
    internal Action? RestoreVariationDraft { get; set; }
    internal void NotifyVariationDraftChanged() => OnPropertyChanged(nameof(StatusText));

    /// <summary>창의 [미리보기에 적용]. 숫자가 아니거나 0.1~500 밖이면 ErrorText를 채우고 false를 돌려준다(창을 닫지 않는다).</summary>
    public bool ApplyPreview(string? text)
    {
        if (!NumericExpression.TryEvaluate(text, out var value) || !double.IsFinite(value))
            return Fail(OpenVisionLanguageService.T("R234.NotNumber"));
        if (!InRange(value))
            return Fail(OutOfRangeMessage(value));
        _errorText = string.Empty;
        PreviewAreaMm2 = value;
        return true;
    }

    /// <summary>선택 카메라나 레시피 값이 바뀌었을 때 미리보기를 맞춘다(CameraCommissioningViewModel이 호출).</summary>
    internal void Refresh()
    {
        Sync();
        RaiseAll();
    }

    private bool Fail(string message)
    {
        _errorText = message;
        RaiseAll();
        return false;
    }

    private void Sync()
    {
        var camera = _selectedCamera();
        var recipe = RecipeAreaMm2;
        var before = _preview;
        if (camera?.Id != _syncedCameraId)
        {
            _syncedCameraId = camera?.Id;
            _preview = recipe;
            _footerErrorText = string.Empty;
            _errorText = string.Empty;
        }
        else if (recipe != _syncedRecipe && _preview == _syncedRecipe)
        {
            _preview = recipe; // 미적용 편집이 없을 때만 레시피를 따라간다.
        }
        _syncedRecipe = recipe;
        if (_preview != before) _previewText = Format(_preview);
    }

    private void OpenDialog()
    {
        if (!CanApplyToRecipe || ShowDialog is not { } show) return;
        _previewText = Format(_preview);
        _errorText = string.Empty;
        RaiseAll();
        show(this);
    }

    private void Restore()
    {
        if (!CanApplyToRecipe) return;
        if (IsVariationDraftPending?.Invoke() == true) RestoreVariationDraft?.Invoke();
        _errorText = string.Empty;
        _footerErrorText = string.Empty;
        PreviewAreaMm2 = RecipeAreaMm2;
    }

    internal event Action? RoiDraftApplied;

    private void ApplyToRecipe()
    {
        if (!CanApplyToRecipe || _selectedCamera() is not { Camera: { } camera }) return;
        var value = _preview;
        var roiDraft = ReadRoiDraft?.Invoke() ?? (Changed: false, Value: (CameraImageRoi?)null);
        bool variationPending = IsVariationDraftPending?.Invoke() == true;
        if (!InRange(value))
        {
            _clampTarget = value < MinAreaMm2 ? MinAreaMm2 : MaxAreaMm2;
            _footerErrorText = OutOfRangeMessage(value);
            RaiseAll();
            _notify(_footerErrorText);
            return;
        }
        if (roiDraft.Changed && ((camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) != CameraInspectionProvider.BuiltIn
            || camera.NumericalInput?.InputKind != NumericalCameraInputKind.Image2D))
        {
            _notify(OpenVisionLanguageService.T("Camera.Roi.ApplyUnsupported"));
            return;
        }
        bool ruleChanged = value != RecipeAreaMm2 || roiDraft.Changed;
        if (!ruleChanged && !variationPending)
        {
            _notify(OpenVisionLanguageService.T("R234.SameCriteria"));
            return;
        }
        // 판정 기준 검사를 통과한 뒤 변동 초안을 먼저 쓴다. 변동 초안이 검증에서 막히면 판정 기준도 쓰지 않아 한쪽만 저장되지 않게 한다.
        if (variationPending && ApplyVariationDraft?.Invoke() == false)
        {
            RaiseAll();
            return;
        }
        if (ruleChanged) ApplyRuleToRecipe(value, roiDraft);
        else RaiseAll();
    }

    private void ApplyRuleToRecipe(double value, (bool Changed, CameraImageRoi? Value) roiDraft)
    {
        // 변동 초안을 쓰는 정의 변경 뒤일 수 있어 카메라 정의를 다시 읽는다.
        if (_selectedCamera() is not { Camera: { } camera } device) return;
        bool areaChanged = value != RecipeAreaMm2;
        if (!areaChanged && !roiDraft.Changed) return;
        void Change()
        {
            var definition = camera.ImageJudgment ??= new CameraImageJudgmentDefinition();
            if (areaChanged) definition.MaxDefectAreaSquareMillimeters = value;
            if (roiDraft.Changed) definition.Roi2D = roiDraft.Value;
        }
        var apply = ApplyRoiDefinitionChange ?? _applyDefinitionChange;
        if (apply is not null)
        {
            if (!apply(Change)) return;
        }
        else
        {
            Change();
            _markProjectChanged();
        }
        Refresh();
        if (roiDraft.Changed) RoiDraftApplied?.Invoke();
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
        {
            nameof(IsAvailable), nameof(CanApplyToRecipe), nameof(RecipeAreaMm2), nameof(PreviewAreaMm2), nameof(PreviewAreaText),
            nameof(ErrorText), nameof(FooterErrorText), nameof(CanClampToMax), nameof(ClampButtonText), nameof(StatusText)
        })
            OnPropertyChanged(name);
        ((RelayCommand)OpenDialogCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ApplyToRecipeCommand).RaiseCanExecuteChanged();
        ((RelayCommand)RestoreCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ClampToMaxCommand).RaiseCanExecuteChanged();
    }

    private static bool InRange(double value) => value >= MinAreaMm2 && value <= MaxAreaMm2;

    private static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    private static string OutOfRangeMessage(double value) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R234.OutOfRange"), Format(value));
}
