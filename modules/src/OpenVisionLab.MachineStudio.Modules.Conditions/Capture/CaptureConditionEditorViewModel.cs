using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 4단계 "촬영 조건" 탭. 레시피의 MachineProjectDocument.Conditions를 초안 목록으로 복사해 편집하고, [촬영 조건 적용]에서 검증한 뒤 레시피에 쓴다.
/// 흐름: Reload(보일 때)가 초안을 만들고, 추가 · 복제 · 삭제 · 입력은 초안만 바꾼다. 적용은 applyChange 안에서 project.Conditions를 쓰고 definitionChanged를 부른다.
/// 상태: 초안 목록과 선택 조건. 적용하지 않은 초안은 Reload 때 버려진다. 연관: CaptureConditionDefinition, MaterialFlowSettingsViewModel(생성 · 실행 설정 콤보).
/// </summary>
public sealed class CaptureConditionEditorViewModel : ViewModelBase, ICaptureConditions
{
    internal sealed record ImageSetEntry(MachineProjectDocument Project, Func<bool> IsCurrent, Action Added);

    private readonly Func<MachineProjectDocument> _projectProvider;
    private readonly Func<bool> _canEdit;
    private readonly Func<Action, bool> _applyChange;
    private readonly Action _definitionChanged;
    private CaptureConditionDraft? _selected;
    private bool _onlyChanged;
    private string _errorText = string.Empty;
    private string _statusText = string.Empty;
    private MachineProjectDocument? _loadedProject;
    private string? _loadedConditionsJson;

    public CaptureConditionEditorViewModel(Func<MachineProjectDocument> projectProvider, Func<bool> canEdit,
        Func<Action, bool> applyChange, Action definitionChanged)
    {
        _projectProvider = projectProvider;
        _canEdit = canEdit;
        _applyChange = applyChange;
        _definitionChanged = definitionChanged;
        ShownCommand = new RelayCommand(preserveDraft =>
        {
            if (preserveDraft is not true || !ReferenceEquals(_projectProvider(), _loadedProject)) Reload();
        });
        AddFromImageSetCommand = new RelayCommand(AddFromImageSet);
        AddCommand = new RelayCommand(_ => Add(), _ => _canEdit());
        DuplicateCommand = new RelayCommand(_ => Duplicate(), _ => _canEdit() && _selected is not null);
        DeleteCommand = new RelayCommand(_ => Delete(), _ => CanDelete);
        ApplyCommand = new RelayCommand(_ => Apply(), _ => _canEdit());
    }

    public ObservableCollection<CaptureConditionDraft> Conditions { get; } = [];
    internal ICommand ShownCommand { get; }
    internal ICommand AddFromImageSetCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ApplyCommand { get; }
    public bool IsEditable => _canEdit();
    public bool CanDelete => _canEdit() && Conditions.Count > 1 && _selected is not null;

    public CaptureConditionDraft? SelectedCondition
    {
        get => _selected;
        set
        {
            if (value is null || !SetProperty(ref _selected, value)) return;
            RaiseSelectionChanged();
        }
    }

    public IReadOnlyList<CaptureConditionRowViewModel> Rows => _selected?.Rows ?? [];
    public IReadOnlyList<string> ModeOptions =>
        [OpenVisionLanguageService.T("CaptureCond.ModeFixed"), OpenVisionLanguageService.T("CaptureCond.ModeEach")];

    /// <summary>필터 "기준과 다른 항목만": 고정값이 기본값이 아니거나 범위가 입력된 행만 보인다.</summary>
    public bool OnlyChanged
    {
        get => _onlyChanged;
        set
        {
            if (!SetProperty(ref _onlyChanged, value)) return;
            foreach (var row in Conditions.SelectMany(draft => draft.Rows)) row.RaiseShownChanged();
        }
    }

    /// <summary>이 조건이 다음 실행에 쓰이면 true: MaterialFlow.CondId가 이 ID이거나, CondId가 비었거나 목록에 없고 첫 조건일 때.</summary>
    public bool IsNextRun
    {
        get
        {
            if (_selected is null) return false;
            var condId = _projectProvider().MaterialFlow.CondId;
            return condId is not null && Conditions.Any(draft => draft.Id == condId)
                ? _selected.Id == condId
                : ReferenceEquals(_selected, Conditions.FirstOrDefault());
        }
    }

    public string ChipText => OpenVisionLanguageService.T(IsNextRun ? "CaptureCond.ChipNext" : "CaptureCond.ChipEditing");

    /// <summary>반영 안 된 행 중 기본값이 아닌 것이 있으면 true. 엔진 반영 항목이 늘면 행의 IsReflected로 빠진다.</summary>
    public bool ShowNotAppliedWarning => Rows.Any(row => !row.IsReflected && row.IsChanged);

    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    public bool CanAdd => AddCommand.CanExecute(null);

    /// <summary>목록의 항목(기본 조건 이름 "기준" · 요약 줄)은 항목 객체가 읽을 때 현재 언어로 만들므로 항목마다 다시 읽게 알린다.</summary>
    public void RefreshLocalization()
    {
        foreach (var condition in Conditions)
        {
            condition.RaiseAllPropertiesChanged();
            foreach (var row in condition.Rows) row.RaiseAllPropertiesChanged();
        }
        RaiseAllPropertiesChanged();
    }

    public void InvalidateCommands()
    {
        ((RelayCommand)AddCommand).RaiseCanExecuteChanged();
        ((RelayCommand)DuplicateCommand).RaiseCanExecuteChanged();
        ((RelayCommand)DeleteCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ApplyCommand).RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(CanDelete));
    }

    /// <summary>프로젝트의 조건 목록(없으면 기준 조건 1개)에서 초안을 다시 만든다. 적용하지 않은 초안은 여기서 버려진다.</summary>
    public void Reload()
    {
        var project = _projectProvider();
        _loadedProject = project;
        _loadedConditionsJson = JsonSerializer.Serialize(project.Conditions);
        var previousId = _selected?.Id;
        Conditions.Clear();
        var source = project.Conditions is { Count: > 0 } list ? list : [CaptureConditionDefinition.CreateBaseline()];
        foreach (var definition in source) Conditions.Add(CreateDraft(definition));
        _selected = Conditions.FirstOrDefault(draft => draft.Id == previousId) ?? Conditions[0];
        ErrorText = string.Empty;
        StatusText = string.Empty;
        OnPropertyChanged(nameof(SelectedCondition));
        RaiseSelectionChanged();
    }

    public void ReloadIfSourceChanged()
    {
        var project = _projectProvider();
        if (!ReferenceEquals(project, _loadedProject) || JsonSerializer.Serialize(project.Conditions) != _loadedConditionsJson)
            Reload();
        else
            RefreshNextRunFlags();
    }

    private void AddFromImageSet(object? parameter)
    {
        if (parameter is not ImageSetEntry entry || !entry.IsCurrent() || !ReferenceEquals(_projectProvider(), entry.Project)) return;
        if (!ReferenceEquals(_loadedProject, entry.Project) || Conditions.Count == 0) Reload();
        if (!entry.IsCurrent() || !AddCommand.CanExecute(null)) return;
        AddCommand.Execute(null);
        entry.Added();
    }

    // 실험·데이터 왼쪽 목록 카드의 "다음 실행 조건 · 보관 조건" 표시. IsNextRun과 같은 규칙(CondId가 목록에 있으면 그 조건, 없으면 첫 조건)이다.
    private void RefreshNextRunFlags()
    {
        var condId = _projectProvider().MaterialFlow.CondId;
        var next = condId is not null && Conditions.Any(draft => draft.Id == condId)
            ? Conditions.First(draft => draft.Id == condId)
            : Conditions.FirstOrDefault();
        foreach (var draft in Conditions) draft.IsNextRunCondition = ReferenceEquals(draft, next);
    }

    private CaptureConditionDraft CreateDraft(CaptureConditionDefinition definition) =>
        new(definition, OnRowChanged, () => _onlyChanged);

    private void OnRowChanged() => OnPropertyChanged(nameof(ShowNotAppliedWarning));

    private void RaiseSelectionChanged()
    {
        RefreshNextRunFlags();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsNextRun));
        OnPropertyChanged(nameof(ChipText));
        OnPropertyChanged(nameof(ShowNotAppliedWarning));
        InvalidateCommands();
    }

    private void Add()
    {
        var id = CaptureConditionDefinition.NextId(Conditions.Select(draft => draft.Id));
        var number = int.Parse(id[2..], CultureInfo.InvariantCulture);
        var name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.NewName"), number);
        AddAndSelect(CreateDraft(new CaptureConditionDefinition { Id = id, Name = name }));
    }

    private void Duplicate()
    {
        if (_selected is not { } source) return;
        var id = CaptureConditionDefinition.NextId(Conditions.Select(draft => draft.Id));
        var name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.CopyName"), source.Name);
        AddAndSelect(source.CloneAs(id, name));
    }

    private void AddAndSelect(CaptureConditionDraft draft)
    {
        Conditions.Add(draft);
        SelectedCondition = draft;
    }

    private void Delete()
    {
        if (!CanDelete || _selected is not { } removed) return;
        var index = Conditions.IndexOf(removed);
        Conditions.Remove(removed);
        SelectedCondition = Conditions[Math.Max(0, index - 1)];
    }

    /// <summary>
    /// 이미 만들어진 조건 1건을 레시피 조건 목록 끝에 추가만 한다(기존 조건 · CondId는 그대로). 목록이 없으면 [기준 조건 + 새 조건]으로 시작한다.
    /// definition.Id는 호출한 쪽이 NextId로 정한다. 성공하면 Reload로 초안을 다시 읽으므로 적용하지 않은 편집은 버려진다.
    /// </summary>
    public bool AddConditionFromDefinition(CaptureConditionDefinition definition)
    {
        if (!_canEdit()) return false;
        var project = _projectProvider();
        if (!_applyChange(() =>
        {
            var list = new List<CaptureConditionDefinition>();
            if (project.Conditions is { Count: > 0 } existing) list.AddRange(existing);
            else list.Add(CaptureConditionDefinition.CreateBaseline());
            list.Add(definition);
            project.Conditions = list;
        }))
        {
            ErrorText = OpenVisionLanguageService.T("MaterialFlow.RecipeChanged");
            return false;
        }
        _definitionChanged();
        Reload();
        return true;
    }

    private void Apply()
    {
        if (!_canEdit()) return;
        StatusText = string.Empty;
        var list = new List<CaptureConditionDefinition>();
        foreach (var draft in Conditions)
        {
            var error = draft.TryBuild(out var definition);
            if (error is not null)
            {
                SelectedCondition = draft;
                ErrorText = $"{draft.Id}: {error}";
                return;
            }
            list.Add(definition!);
        }
        var project = _projectProvider();
        var ids = list.Select(definition => definition.Id).ToHashSet(StringComparer.Ordinal);
        if (!_applyChange(() =>
        {
            project.Conditions = CaptureConditionDefinition.IsBaselineOnly(list) ? null : list;
            var condId = project.MaterialFlow.CondId;
            if (condId is not null && !ids.Contains(condId)) project.MaterialFlow.CondId = null;
        }))
        {
            ErrorText = OpenVisionLanguageService.T("MaterialFlow.RecipeChanged");
            return;
        }
        _definitionChanged();
        Reload();
        StatusText = OpenVisionLanguageService.T("CaptureCond.Applied");
    }
}

/// <summary>촬영 조건 1건의 편집 초안. 입력값은 문자열로 들고 있다가 적용 때 검증한다.</summary>
public sealed class CaptureConditionDraft : ViewModelBase
{
    private string _name;
    private int _modeIndex;
    private string _seedText;
    private readonly Action _rowChanged;
    private readonly Func<bool> _onlyChanged;
    // 편집 대상이 아닌 Ghost 출처. 적용으로 초안을 다시 만들 때 지워지지 않게 그대로 들고 있다.
    private readonly CaptureConditionGhostSource? _ghostSource;

    internal CaptureConditionDraft(CaptureConditionDefinition source, Action rowChanged, Func<bool> onlyChanged)
    {
        _rowChanged = rowChanged;
        _onlyChanged = onlyChanged;
        _ghostSource = source.GhostSource;
        Id = source.Id;
        _name = source.Name;
        _modeIndex = source.SampleMode == "each" ? 1 : 0;
        _seedText = (source.Seed ?? CaptureConditionDefinition.DefaultSeed).ToString(CultureInfo.InvariantCulture);
        Rows = RowOrder.Select(key => CaptureConditionItems.All.Single(item => item.Key == key))
            .Select(item => new CaptureConditionRowViewModel(item, ReadValue(source.V, item.Key),
                source.Ranges is not null && source.Ranges.TryGetValue(item.Key, out var range) && range.Length == 2 ? range : null,
                () => { rowChanged(); OnPropertyChanged(nameof(ListSummaryText)); }, onlyChanged)).ToArray();
    }

    // 시안 COND 표 행 순서.
    private static readonly string[] RowOrder = ["wpDx", "blur", "wpDz", "yaw", "tilt", "axisErr", "shake", "gain", "noise"];

    private bool _isNextRunCondition;

    public string Id { get; }
    /// <summary>목록의 보조 줄(조건 ID).</summary>
    public string SubtitleText => Id;
    public IReadOnlyList<CaptureConditionRowViewModel> Rows { get; }
    public string Name { get => _name; set { if (SetProperty(ref _name, value ?? string.Empty)) OnPropertyChanged(nameof(DisplayName)); } }
    /// <summary>목록 · 제목 글. 앱이 처음 만든 기본 조건 이름("기준")만 현재 언어로 보이고, 사용자가 붙인 이름은 그대로다. 저장하는 이름(Name)은 바꾸지 않는다.</summary>
    public string DisplayName => _name == CaptureConditionDefinition.BaselineName ? OpenVisionLanguageService.T("CondBatch.BaselineName") : _name;
    /// <summary>0 = 고정값, 1 = 범위에서 매 촬영 추출.</summary>
    public int SampleModeIndex { get => _modeIndex; set { if (SetProperty(ref _modeIndex, value < 0 ? 0 : value)) OnPropertyChanged(nameof(ListSummaryText)); } }
    public string SeedText { get => _seedText; set { if (SetProperty(ref _seedText, value ?? string.Empty)) OnPropertyChanged(nameof(ListSummaryText)); } }

    /// <summary>다음 실행에 쓰이는 조건이면 true. 편집기(CaptureConditionEditorViewModel)가 다시 읽거나 선택이 바뀔 때 정한다.</summary>
    public bool IsNextRunCondition
    {
        get => _isNextRunCondition;
        internal set { if (SetProperty(ref _isNextRunCondition, value)) OnPropertyChanged(nameof(ListSummaryText)); }
    }

    /// <summary>
    /// 실험·데이터 왼쪽 목록 카드의 보조 줄(시안 condSummary): "다음 실행 조건|보관 조건 · 값 고정(촬영마다 같은 값) · 바뀐 값".
    /// 적용하지 않은 초안 값을 그대로 보인다. 범위 모드는 범위가 기본값과 다른 항목과 재현 번호를 보인다.
    /// </summary>
    public string ListSummaryText
    {
        get
        {
            var role = OpenVisionLanguageService.T(IsNextRunCondition ? "CaptureCond.ChipNext" : "CaptureCond.RoleKept");
            if (SampleModeIndex == 1)
            {
                var ranged = Rows.Select(row => row.RangeSummary()).Where(static text => text.Length > 0).ToArray();
                return string.Join(" · ", role, OpenVisionLanguageService.T("CaptureCond.SummaryEach"),
                    ranged.Length > 0 ? string.Join(" · ", ranged) : OpenVisionLanguageService.T("CaptureCond.SummaryBaseRange"),
                    string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.SummarySeed"), SeedText.Trim()));
            }

            var changed = Rows.Select(row => row.FixedSummary()).Where(static text => text.Length > 0).ToArray();
            return string.Join(" · ", role, OpenVisionLanguageService.T("CaptureCond.SummaryFixed"),
                changed.Length > 0 ? string.Join(" · ", changed) : OpenVisionLanguageService.T("CondBatch.NoDeviation"));
        }
    }

    internal CaptureConditionDraft CloneAs(string id, string name)
    {
        var copy = new CaptureConditionDefinition { Id = id, Name = name };
        var clone = new CaptureConditionDraft(copy, _rowChanged, _onlyChanged)
        {
            SampleModeIndex = SampleModeIndex,
            SeedText = SeedText,
        };
        for (var i = 0; i < Rows.Count; i++) clone.Rows[i].CopyFrom(Rows[i]);
        return clone;
    }

    /// <summary>검증하고 저장 형식으로 만든다. 실패하면 이유 한 줄을 돌려준다.</summary>
    internal string? TryBuild(out CaptureConditionDefinition? definition)
    {
        definition = null;
        var name = Name.Trim();
        if (name.Length == 0) return OpenVisionLanguageService.T("CaptureCond.Err.Name");
        if (!int.TryParse(SeedText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seed))
            return OpenVisionLanguageService.T("CaptureCond.Err.Seed");
        var values = new CaptureConditionValues();
        Dictionary<string, double[]>? ranges = null;
        foreach (var row in Rows)
        {
            var error = row.TryParse(out var value, out var range);
            if (error is not null) return error;
            WriteValue(values, row.Key, value);
            if (range is not null) (ranges ??= new(StringComparer.Ordinal))[row.Key] = range;
        }
        definition = new CaptureConditionDefinition
        {
            Id = Id,
            Name = name,
            V = values,
            Ranges = ranges,
            SampleMode = SampleModeIndex == 1 ? "each" : null,
            Seed = seed == CaptureConditionDefinition.DefaultSeed ? null : seed,
            GhostSource = _ghostSource,
        };
        return null;
    }

    private static double ReadValue(CaptureConditionValues v, string key) => key switch
    {
        "wpDx" => v.WpDx, "wpDz" => v.WpDz, "yaw" => v.Yaw, "tilt" => v.Tilt, "axisErr" => v.AxisErr,
        "shake" => v.Shake, "gain" => v.Gain, "noise" => v.Noise, "blur" => v.Blur,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    private static void WriteValue(CaptureConditionValues v, string key, double value)
    {
        switch (key)
        {
            case "wpDx": v.WpDx = value; break;
            case "wpDz": v.WpDz = value; break;
            case "yaw": v.Yaw = value; break;
            case "tilt": v.Tilt = value; break;
            case "axisErr": v.AxisErr = value; break;
            case "shake": v.Shake = value; break;
            case "gain": v.Gain = value; break;
            case "noise": v.Noise = value; break;
            case "blur": v.Blur = value; break;
        }
    }
}

/// <summary>항목 표의 한 행(고정값 · 최솟값 · 최댓값 문자열 입력). 숫자는 InvariantCulture로 읽는다.</summary>
public sealed class CaptureConditionRowViewModel : ViewModelBase
{
    private static readonly CaptureConditionValues Defaults = new();
    private readonly CaptureConditionItem _item;
    private readonly Action _changed;
    private readonly Func<bool> _onlyChanged;
    private string _valueText;
    private string _minText;
    private string _maxText;

    internal CaptureConditionRowViewModel(CaptureConditionItem item, double value, double[]? range, Action changed, Func<bool> onlyChanged)
    {
        _item = item;
        _changed = changed;
        _onlyChanged = onlyChanged;
        _valueText = Format(value);
        _minText = range is null ? string.Empty : Format(range[0]);
        _maxText = range is null ? string.Empty : Format(range[1]);
    }

    public string Key => _item.Key;
    public string NameText => OpenVisionLanguageService.T($"CaptureCond.Item.{_item.Key}");
    public string UnitText => string.Format(CultureInfo.InvariantCulture, "{0} · {1}~{2}", _item.Unit, Format(_item.Min), Format(_item.Max));
    public string ScopeText => OpenVisionLanguageService.T(_item.Key switch
    {
        "wpDx" or "wpDz" or "yaw" or "axisErr" => "CaptureCond.Scope.Geometry",
        "noise" => "CaptureCond.Scope.Statistical",
        _ => "CaptureCond.Scope.Approx",
    });
    public string ValueAutomationName => $"{NameText} {OpenVisionLanguageService.T("CaptureCond.ColFixed")}";
    public string MinAutomationName => $"{NameText} {OpenVisionLanguageService.T("CaptureCond.ColMin")}";
    public string MaxAutomationName => $"{NameText} {OpenVisionLanguageService.T("CaptureCond.ColMax")}";
    /// <summary>엔진이 이 항목을 영상에 반영하면 true. yaw · tilt · axisErr는 아직 반영하지 않는다.</summary>
    public bool IsReflected => _item.Key is "wpDx" or "wpDz" or "gain" or "noise" or "blur" or "shake";
    public string ValueText { get => _valueText; set => Set(ref _valueText, value); }
    public string MinText { get => _minText; set => Set(ref _minText, value); }
    public string MaxText { get => _maxText; set => Set(ref _maxText, value); }

    /// <summary>고정값이 기본값이 아니거나(숫자가 아니어도 포함) 범위가 입력됐으면 true.</summary>
    public bool IsChanged => !(double.TryParse(_valueText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v == DefaultValue)
        || _minText.Trim().Length > 0 || _maxText.Trim().Length > 0;
    public bool IsShown => !_onlyChanged() || IsChanged;

    internal void RaiseShownChanged() => OnPropertyChanged(nameof(IsShown));

    // 목록 카드 요약에서는 시안처럼 이름 앞의 "제품 "을 뺀다.
    private string ShortName => NameText.StartsWith("제품 ", StringComparison.Ordinal) ? NameText[3..] : NameText;

    /// <summary>고정값 모드 요약 조각(시안 condSummary): 기본값과 다르면 "이름 값단위", 같거나 숫자가 아니면 빈 글. 배율 · σ 단위는 붙이지 않는다.</summary>
    internal string FixedSummary()
    {
        if (!TryNumber(_valueText, out var value) || value == DefaultValue) return string.Empty;
        var unit = _item.Unit is "배" or "σ" ? string.Empty : _item.Unit;
        return $"{ShortName} {Format(value)}{unit}";
    }

    /// <summary>범위 모드 요약 조각: 범위가 없으면 고정값을 범위로 본다. 범위가 기본값 한 점이면 빈 글, 한 점이면 "(고정)"을 붙인다.</summary>
    internal string RangeSummary()
    {
        var hasRange = TryNumber(_minText, out var min) & TryNumber(_maxText, out var max);
        if (!hasRange)
        {
            if (!TryNumber(_valueText, out min)) return string.Empty;
            max = min;
        }
        if (min == max && min == DefaultValue) return string.Empty;
        var span = min == max
            ? $"{Format(min)} {OpenVisionLanguageService.T("CaptureCond.SummaryPoint")}"
            : $"{Format(min)} ~ {Format(max)}";
        return $"{ShortName} {span} {_item.Unit}";
    }

    internal void CopyFrom(CaptureConditionRowViewModel other)
    {
        _valueText = other._valueText;
        _minText = other._minText;
        _maxText = other._maxText;
    }

    private double DefaultValue => _item.Key switch
    {
        "gain" => Defaults.Gain,
        "noise" => Defaults.Noise,
        _ => 0,
    };

    /// <summary>값 · 범위를 검증한다. 범위는 최솟값 · 최댓값을 모두 입력했을 때만 돌려준다.</summary>
    internal string? TryParse(out double value, out double[]? range)
    {
        range = null;
        value = 0;
        var min = 0d;
        var max = 0d;
        var hasMin = _minText.Trim().Length > 0;
        var hasMax = _maxText.Trim().Length > 0;
        if (!TryNumber(_valueText, out value) || (hasMin || hasMax) && (!TryNumber(_minText, out min) || !TryNumber(_maxText, out max)))
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.Err.NotNumber"), NameText);
        foreach (var number in hasMin ? new[] { value, min, max } : new[] { value })
        {
            if (number < _item.Min || number > _item.Max)
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.Err.OutOfRange"),
                    NameText, Format(_item.Min), Format(_item.Max), _item.Unit);
            if (_item.IsInteger && number != Math.Floor(number))
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.Err.Integer"), NameText);
        }
        if (hasMin)
        {
            if (min > max) return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CaptureCond.Err.MinMax"), NameText);
            range = [min, max];
        }
        return null;
    }

    private void Set(ref string field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (!SetProperty(ref field, value ?? string.Empty, name)) return;
        OnPropertyChanged(nameof(IsChanged));
        OnPropertyChanged(nameof(IsShown));
        _changed();
    }

    private static bool TryNumber(string text, out double number) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
