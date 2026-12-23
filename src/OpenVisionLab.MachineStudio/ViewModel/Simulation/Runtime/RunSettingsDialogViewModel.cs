using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: "실행 설정" 창의 입력값(투입 수량 · NG 샘플 규칙)과 문구를 들고, 적용 가능 여부를 판정한다.
/// 흐름: MaterialFlowSettingsViewModel.OpenRunSettings가 만든다 → 창에서 값 편집 → TryApply가 초안에 값을 옮기고 기존 ApplyCommand를 실행.
/// 상태: 창이 열려 있는 동안만 입력 문자열 · 규칙 번호 · 오류 글을 가진다. 레시피 값은 MaterialFlowSettingsViewModel 적용이 성공할 때만 바뀐다.
/// 연관 클래스: MaterialFlowSettingsViewModel(초안 · 적용 경로 · 잠금 규칙), RunSettingsDialogView(표시), NgSampleRule(규칙 종류).
/// </summary>
public sealed class RunSettingsDialogViewModel : ViewModelBase
{
    private readonly MaterialFlowSettingsViewModel _flow;
    private readonly Func<bool>? _canContinue;
    private string _feedCountText;
    private int _ngRuleIndex;
    private int _ngCameraIndex;
    private readonly int _initialNgCameraIndex;
    private int _conditionIndex;
    private string _applyErrorText = string.Empty;

    public RunSettingsDialogViewModel(MaterialFlowSettingsViewModel flow, Func<bool>? canContinue = null)
    {
        _flow = flow;
        _canContinue = canContinue;
        _feedCountText = flow.TotalFeedCount.Length == 0 && !flow.Enabled ? "5" : flow.TotalFeedCount;
        _ngRuleIndex = (int)(flow.NgSampleRule ?? NgSampleRule.None);
        _ngCameraIndex = _initialNgCameraIndex = CameraIndexOf(flow.NgCameraId, flow.NgCameras);
        _conditionIndex = Math.Max(0, flow.ConditionChoices.ToList().FindIndex(choice => choice.Id == flow.CondId));
        ApplyCommand = new RelayCommand(_ =>
        {
            if (TryApply()) CloseRequested?.Invoke(true);
        });
        FaultTestCommand = new RelayCommand(_ =>
        {
            FaultTestRequested = true;
            CloseRequested?.Invoke(false);
        }, _ => IsFaultTestEnabled);
        EachFeedCommand = new RelayCommand(_ => { if (EachNote?.FeedTo is { } to) FeedCountText = Math.Min(100, to).ToString(CultureInfo.InvariantCulture); }, _ => EachNote?.FeedTo is not null);
    }

    // 콤보 순서: 0 = 모든 카메라, 1 = 카메라마다 차례로("@each"), 2~ = 촬영 스텝 대상 카메라. 지워진 카메라 id는 "모든 카메라"로 읽는다.
    private static int CameraIndexOf(string? id, IReadOnlyList<RunStartCameraOption> cameras)
    {
        if (string.IsNullOrEmpty(id) || cameras.Count == 0) return 0;
        if (id == MaterialFlowDefinition.EachCamera) return 1;
        for (var i = 0; i < cameras.Count; i++) if (cameras[i].Id == id) return i + 2;
        return 0;
    }

    /// <summary>[이상 조건 테스트 열기]를 눌러 닫았는지. 창이 닫힌 뒤 호출자가 패널을 연다.</summary>
    public bool FaultTestRequested { get; private set; }
    internal event Action<bool>? CloseRequested;
    public ICommand ApplyCommand { get; }
    public ICommand FaultTestCommand { get; }
    public bool HasFaultTest => _flow.OpenFaultTestAction is not null;
    public bool IsFaultTestEnabled => _canContinue is null && HasFaultTest;
    public bool HasAdvancedMaterialSettings => _flow.HasAdvancedMaterialSettings;
    public bool HasCaptureConditionSettings => _flow.HasCaptureConditionSettings;
    // 제품 이송이 꺼진 레시피는 기존 적용 경로가 수량 · NG 샘플을 거절하므로 입력 자체를 막는다.
    public bool IsFeedEditable => true;
    // 투입 장치가 없으면 같은 칸이 "반복 횟수"가 되고, NG 샘플 규칙은 계속 투입 장치가 있어야 바꿀 수 있다.
    public bool IsNgEditable => HasAdvancedMaterialSettings && _flow.Enabled;
    public string NotReadyTooltip => OpenVisionLanguageService.T("RecipeStart.NotReady");

    public string FeedCountText
    {
        get => _feedCountText;
        set
        {
            if (!SetProperty(ref _feedCountText, value ?? "")) return;
            ApplyErrorText = string.Empty;
            OnPropertyChanged(nameof(FeedErrorText));
            OnPropertyChanged(nameof(HasFeedError));
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(IntroFeedText));
            RaiseEachNoteChanged();
        }
    }

    public int NgRuleIndex
    {
        get => _ngRuleIndex;
        set
        {
            if (!SetProperty(ref _ngRuleIndex, value)) return;
            ApplyErrorText = string.Empty;
            OnPropertyChanged(nameof(NgNoteText));
            OnPropertyChanged(nameof(ShowNgSeed));
            RaiseEachNoteChanged();
        }
    }

    /// <summary>NG를 낼 카메라 콤보의 선택 번호(CameraOptions 순서).</summary>
    public int NgCameraIndex
    {
        get => _ngCameraIndex;
        set
        {
            if (!SetProperty(ref _ngCameraIndex, value)) return;
            ApplyErrorText = string.Empty;
            RaiseEachNoteChanged();
        }
    }

    // spec5 R281: 창에서 고르는 초안 값(카메라 · 규칙 · 투입 수)으로 안내 줄을 만든다. 수량 칸이 비었거나 범위 밖이면 투입 수 미정으로 본다.
    public RunStartEachNote? EachNote => IsCameraEditable
        ? RunStartEachNoteBuilder.Build(new MaterialFlowDefinition
        {
            Enabled = _flow.Enabled,
            NgCameraId = SelectedNgCameraId,
            NgSampleRule = (NgSampleRule)NgRuleIndex,
            TotalFeedCount = TryParseFeed(out var feed) ? feed : null
        }, _flow.NgCameras.Count, null)
        : null;
    public bool HasEachNote => EachNote is not null;
    public string EachNoteText => EachNote?.Text ?? string.Empty;
    public bool HasEachFeedButton => EachNote?.FeedTo is not null;
    public string EachFeedButtonText => EachNote?.FeedTo is { } to ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R281.EachFeedButton"), to) : string.Empty;
    /// <summary>[투입 n개로]: 수량 칸의 글만 바꾼다(최대 100). 레시피는 사용자가 [적용]을 누를 때 바뀐다.</summary>
    public ICommand EachFeedCommand { get; }

    private void RaiseEachNoteChanged()
    {
        OnPropertyChanged(nameof(EachNote));
        OnPropertyChanged(nameof(HasEachNote));
        OnPropertyChanged(nameof(EachNoteText));
        OnPropertyChanged(nameof(HasEachFeedButton));
        OnPropertyChanged(nameof(EachFeedButtonText));
    }

    private string? SelectedNgCameraId => NgCameraIndex switch
    {
        0 => null,
        1 => MaterialFlowDefinition.EachCamera,
        var index when index >= 2 && index - 2 < _flow.NgCameras.Count => _flow.NgCameras[index - 2].Id,
        _ => null
    };

    public string ApplyErrorText { get => _applyErrorText; private set => SetProperty(ref _applyErrorText, value); }
    // 빈 칸은 "수량을 지정하지 않음"(기존 반복 횟수 유지)이라 오류가 아니다.
    public bool HasFeedError => IsFeedEditable && FeedCountText.Trim().Length > 0 && !TryParseFeed(out _);
    public string FeedErrorText => HasFeedError ? T("FeedInvalid") : string.Empty;
    public bool CanApply => IsFeedEditable && !HasFeedError;

    public string TitleText => T("Title");
    public string TargetLabelText => T("TargetLabel");
    public string TargetValueText => string.Format(CultureInfo.CurrentCulture, T("TargetValue"), _flow.Units.Count);
    public IReadOnlyList<string> TargetOptions => [TargetValueText];
    public string TargetNoteText => T("TargetNote");
    public string FeedLabelText => T(_flow.Enabled ? "FeedLabel" : "RepeatLabel");
    // 시안은 "(개)" 단위를 11px 흐린 글로 따로 그린다. 카탈로그 값 "이름 (단위)"를 마지막 " ("에서 나눠 쓴다(한 키가 단일 출처).
    public string FeedLabelNameText { get { var label = FeedLabelText; var cut = label.LastIndexOf(" (", StringComparison.Ordinal); return cut < 0 ? label : label[..cut]; } }
    public string FeedUnitText { get { var label = FeedLabelText; var cut = label.LastIndexOf(" (", StringComparison.Ordinal); return cut < 0 ? string.Empty : label[(cut + 1)..]; } }
    public string NgRuleLabelText => T("NgRuleLabel");
    public IReadOnlyList<string> NgRuleOptions => [T("NgNone"), OpenVisionLanguageService.T("Shell.Run.Dialog.NgEvery3"), T("NgRandom20")];
    public string NgNoteText => (NgSampleRule)NgRuleIndex switch
    {
        NgSampleRule.Every3 => T("NgNoteEvery3"),
        NgSampleRule.Random20 => T("NgNoteRandom20"),
        _ => T("NgNoteNone")
    };
    // 시안은 규칙과 관계없이 "재현 번호 7" 줄을 NG 보조글 아래에 늘 보여 준다.
    public bool ShowNgSeed => (NgSampleRule)NgRuleIndex == NgSampleRule.Random20;
    public string NgSeedNoteText => T("NgSeedNote");
    public string NeedsMaterialFlowText => IsNgEditable ? string.Empty : T("NgNeedsMaterialFlowOnly");
    public string CameraLabelText => T("CameraLabel");
    // 촬영 스텝 대상 카메라가 없으면 고를 수 없어 비활성(모든 카메라만 보인다). 있으면 [모든 카메라, 카메라마다 차례로, 카메라…].
    public bool IsCameraEditable => IsNgEditable && _flow.NgCameras.Count > 0;
    // 카메라 이름은 "이름 · 화면 태그"(MaterialFlowSettingsViewModel.NgCameras가 만든다). 같은 이름의 구분은 태그로 하고 장치 ID는 보이지 않는다.
    public IReadOnlyList<string> CameraOptions => _flow.NgCameras.Count == 0 ? [T("CameraAll")] : [T("CameraAll"), T("CameraEach"), .. _flow.NgCameras.Select(camera => camera.Name)];
    public string CameraNoteText => T("CameraNote");
    public string CameraEachNoteText => T("CameraEachNote");
    public string FileSourceLabelText => T("FileSourceLabel");
    public string FileSourceCheckText => T("FileSourceCheck");
    public string FileSourceNoteText => T("FileSourceNote");
    public string FileSourceNote2DText => T("FileSourceNote2D");
    public string ConditionLabelText => T("ConditionLabel");
    // 시안 형식: "이름 — 값 고정(…) · 바뀌는 항목". ID는 보이지 않으므로 이름과 설명이 같은 조건은 목록에서 구분되지 않는다.
    public IReadOnlyList<string> ConditionOptions => _flow.ConditionChoices.Select(choice => $"{choice.Name} — {choice.Description}").ToArray();
    public int ConditionIndex
    {
        get => _conditionIndex;
        set { if (SetProperty(ref _conditionIndex, value)) ApplyErrorText = string.Empty; }
    }
    public string IntroFeedText => string.Format(CultureInfo.CurrentCulture, T(_flow.Enabled ? "IntroFeed" : "IntroRepeat"), TryParseFeed(out int count) ? count.ToString(CultureInfo.CurrentCulture) : "—");
    public string IntroSavedText => T("IntroSaved");
    public string FaultButtonText => T("FaultButton");
    public string CancelText => T("Cancel");
    public string ApplyText => T("Apply");

    /// <summary>입력을 초안에 옮기고 기존 적용 경로를 실행한다. 거절되면 이유를 ApplyErrorText에 남기고 false.</summary>
    public bool TryApply()
    {
        if (!CanApply) return false;
        if (_canContinue is not null && (!_flow.IsOpen || !_canContinue()))
        {
            ApplyErrorText = OpenVisionLanguageService.T("MaterialFlow.RecipeChanged");
            return false;
        }
        int? total = TryParseFeed(out var feed) ? feed : null;
        // CondId null = 목록의 첫 조건이라 0번은 null로 저장한다.
        string? condition = ConditionIndex > 0 && ConditionIndex < _flow.ConditionChoices.Count
            ? _flow.ConditionChoices[ConditionIndex].Id : null;
        var rule = (NgSampleRule)NgRuleIndex;
        NgSampleRule? selectedRule = IsNgEditable && (rule != NgSampleRule.None || _flow.NgSampleRule is not null)
            ? rule : _flow.NgSampleRule;
        // 고르지 않았으면 레시피 값(지워진 카메라 id 포함)을 그대로 둔다.
        var camera = IsCameraEditable && NgCameraIndex != _initialNgCameraIndex ? SelectedNgCameraId : _flow.NgCameraId;
        if (_flow.ApplyRunSettings(total, selectedRule, camera, condition)) return true;
        ApplyErrorText = _flow.ValidationText;
        return false;
    }

    private bool TryParseFeed(out int count) =>
        int.TryParse(FeedCountText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count is >= 1 and <= 100;

    private static string T(string key) => OpenVisionLanguageService.T("Shell.RunSettings." + key);
}
