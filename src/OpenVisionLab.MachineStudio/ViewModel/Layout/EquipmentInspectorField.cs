using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class EquipmentInspectorField : ViewModelBase, OpenVisionLab.MachineStudio.Extensibility.IStudioTextDraft
{
    private readonly Action _changed;
    private string _value;
    private string _errorText = string.Empty;
    private string _connectionHint = string.Empty;
    public EquipmentInspectorField(string id, string caption, string value, Action changed, double minimum = -1000000, double maximum = 1000000, bool integer = false, bool text = false, bool fullWidth = false, IReadOnlyList<LayoutPropertyOption>? options = null, string help = "")
    {
        Id = id; Caption = caption; _value = Baseline = value; _changed = changed;
        Help = help; Minimum = minimum; Maximum = maximum; IsInteger = integer; IsNumeric = !text && options is null; FullWidth = fullWidth; Options = options;
    }
    public string Id { get; }
    public string Caption { get; private set; }
    internal void SetCaption(string caption)
    {
        if (Caption == caption) return;
        Caption = caption;
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(CaptionText));
        OnPropertyChanged(nameof(OutlineCaptionText));
        OnPropertyChanged(nameof(LabelUnitText));
    }
    public string CaptionText => Caption.LastIndexOf(" (", StringComparison.Ordinal) is var index && index >= 0 ? Caption[..index] : Caption;
    public string UnitText => Caption.LastIndexOf(" (", StringComparison.Ordinal) is var index && index >= 0 ? Caption[index..] : string.Empty;
    /// <summary>왼쪽 인라인 폼 전용 라벨. 비면 오른쪽 탭과 같은 Caption을 쓴다.</summary>
    public string? OutlineCaption { get; set; }
    public string OutlineCaptionText => OutlineCaption is null ? CaptionText : OutlineCaption.LastIndexOf(" (", StringComparison.Ordinal) is var index && index >= 0 ? OutlineCaption[..index] : OutlineCaption;
    public string OutlineUnitText => OutlineCaption is null ? UnitText : OutlineCaption.LastIndexOf(" (", StringComparison.Ordinal) is var index && index >= 0 ? OutlineCaption[index..] : string.Empty;
    public string Help { get; }
    public string ConnectionHint
    {
        get => _connectionHint;
        internal set { if (SetProperty(ref _connectionHint, value)) OnPropertyChanged(nameof(HasConnectionHint)); }
    }
    public bool HasConnectionHint => _connectionHint.Length > 0;
    /// <summary>입력 칸 툴팁. null이면 표시하지 않는다.</summary>
    public string? ToolTip { get; set; }
    public string Baseline { get; }
    /// <summary>칸 툴팁. null이면 현재 값을 보인다.</summary>
    public string? Tip { get; set; }
    public string? ToolTipText => Tip ?? _value;
    /// <summary>값이 비었을 때만 칸 위에 흐리게 보이는 안내 글. 비면 표시하지 않는다.</summary>
    public string Placeholder { get; init; } = string.Empty;
    public bool ShowPlaceholder => Placeholder.Length > 0 && _value.Length == 0;
    public string Value { get => _value; set { if (SetProperty(ref _value, value ?? string.Empty)) { OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(ShowPlaceholder)); OnPropertyChanged(nameof(ToolTipText)); OnPropertyChanged(nameof(DisplayValue)); SetError(string.Empty); OnPropertyChanged(nameof(IsChecked)); _changed(); } } }
    /// <summary>화면에 보이는 값 글. 선택 칸은 저장 값(축 · 장치 ID) 대신 고른 항목의 화면 이름이다(역할 검증 2회차: 목록 보조 줄에 "장착 axis-2"가 보였다).</summary>
    public string DisplayValue => Options?.FirstOrDefault(option => option.Id == _value)?.DisplayName ?? _value;
    public string ErrorText => _errorText;
    public bool HasError => _errorText.Length > 0;
    internal void SetError(string message)
    {
        if (!SetProperty(ref _errorText, message, nameof(ErrorText))) return;
        OnPropertyChanged(nameof(HasError));
    }
    public double Minimum { get; }
    public double Maximum { get; }
    public bool IsInteger { get; }
    public bool IsNumeric { get; }
    public bool FullWidth { get; set; }
    public IReadOnlyList<LayoutPropertyOption>? Options { get; }
    public bool IsChoice => Options is not null;
    private bool _isPicking;
    public bool IsPicking { get => _isPicking; internal set => SetProperty(ref _isPicking, value); }
    public bool CanPickInScene => LayoutComponentEditorViewModel.IsSceneRelation(Id) && Options?.Any(item => item.IsEnabled && item.Id.Length > 0) == true;
    /// <summary>체크 칸(R5ZX2). Value는 "True"/"False"이고 저장 값이 아니라 다른 칸의 화면 상태다.</summary>
    public bool IsToggle { get; init; }
    public bool IsChecked { get => _value == "True"; set => Value = value ? "True" : "False"; }
    private bool _isHidden;
    public bool IsHidden { get => _isHidden; set => SetProperty(ref _isHidden, value); }

    /// <summary>시안 v24 E14: 적용 전 초안 칸(기준값과 다름). 칸 왼쪽 청록 막대로 보인다. 켜고 끄는 칸은 바로 적용되므로 아니다.</summary>
    public bool IsDraft => !IsToggle && _value != Baseline;

    /// <summary>시안 v24 E13: 숫자 칸은 "이름 | 값(오른쪽 정렬) | 단위" 한 줄로 보인다.</summary>
    public bool IsNumberRow => IsNumeric && !IsToggle;

    /// <summary>단위 칸 글자: " (mm)" → "mm". 괄호 안이 "설명, 단위"이면(예: "(보는 점, mm)") 단위만, 설명뿐이면(예: "(오프셋)") 빈 글이다.</summary>
    public string UnitShort => SplitUnit().Unit;

    /// <summary>
    /// 이름 글 뒤 단위: 숫자 한 줄이면 단위 칸이 따로 있으므로 단위는 빼고, 괄호 안 설명(예: "보는 점" · "오프셋")만 " (보는 점)"처럼 이름 뒤에 남긴다.
    /// 단위 칸에 "보는 점, mm"를 통째로 넣으면 그 줄만 입력 칸이 짧아져 칸 오른쪽 끝이 어긋났다(시각 QA E-04, 2026-12-05).
    /// </summary>
    public string LabelUnitText => IsNumberRow ? SplitUnit().Qualifier is { Length: > 0 } qualifier ? " (" + KeepTogether(qualifier) + ")" : string.Empty : UnitText;

    // 좁은 이름 칸에서 괄호 설명이 "(look- / at point)"처럼 갈라지지 않게 괄호 안 공백 · 하이픈을 줄 바꿈 없는 글자로 바꾼다. 줄은 괄호 앞 공백에서 바뀐다.
    // 칸 검색(RightToolRegionView.FieldNavigation.LabelText)은 이 글자를 원래 공백 · 하이픈으로 되돌려 비교한다.
    private static string KeepTogether(string text) => text.Replace(' ', ' ').Replace('-', '‑');

    private (string Qualifier, string Unit) SplitUnit()
    {
        var inner = UnitText.Trim().TrimStart('(').TrimEnd(')');
        if (inner.Length == 0) return (string.Empty, string.Empty);
        int comma = inner.LastIndexOf(", ", StringComparison.Ordinal);
        var (qualifier, unit) = comma < 0 ? (string.Empty, inner) : (inner[..comma].Trim(), inner[(comma + 2)..].Trim());
        // 단위 칸에는 짧은 단위 기호(mm · mm/s · px · mm² · s …)만 둔다. 한글 · 공백이 들어 있거나 길면(예: "(오프셋)") 설명으로 보고 괄호 안 전체를 이름 뒤에 남긴다.
        bool unitLike = unit.Length is > 0 and <= 6 && !unit.Any(character => char.IsWhiteSpace(character) || character is >= '가' and <= '힣');
        return unitLike ? (qualifier, unit) : (inner, string.Empty);
    }

    private CameraSetupProblem? _problem;

    /// <summary>시안 v24 E13 문제 줄: 이 칸이 원인인 카메라 설정 문제(초안 값 기준). 칸 바로 아래에 원인 · 고치기 단추로 보인다.</summary>
    public CameraSetupProblem? Problem { get => _problem; set { if (SetProperty(ref _problem, value)) OnPropertyChanged(nameof(HasProblem)); } }

    public bool HasProblem => _problem is not null;
}

public sealed record EquipmentInspectorFieldRow(EquipmentInspectorField First, EquipmentInspectorField? Second)
{
    public int FirstColumnSpan => First.FullWidth ? 3 : 1;
    public bool IsLast { get; init; }
}

public sealed record EquipmentInspectorDetail(string Caption, string Value, string WarningText = "", string? Tip = null);
