using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: "유닛 청사진 · 원자적 복제" 창(시안 r43Blueprint)의 입력과 미리보기. 위치 편차 · 스테이션을 바꿀 때마다 복제 계획을 다시 만들어
/// 새 유닛 ID · 장치 수 · 스텝 수 · ID 재매핑 · 외부 참조를 보인다. 레시피는 [청사진 명시 복제]가 성공할 때만 바뀐다.
/// 원본: 현재 레시피(현재 유닛 복제) 또는 보관 청사진 문서(스탬프). 보관 청사진이면 그 청사진의 유닛 밖 ID 목록으로 빠진 외부 대상을 판정한다.
/// </summary>
public sealed class UnitBlueprintCloneDialogViewModel : ViewModelBase
{
    private readonly UnitBlueprintWorkflow _workflow;
    private readonly MachineProjectDocument _source;
    private readonly string _unitId;
    private readonly IReadOnlyCollection<string>? _blueprintExternalIds;
    private readonly IReadOnlyList<BlueprintLinkTarget>? _blueprintExternalTargets;
    private string _xText = "1200";
    private string _yText = "0";
    private KeyValuePair<string, string> _selectedStation;
    private bool _isRemapOpen;
    private string? _errorText;
    private UnitClonePlan? _plan;

    internal UnitBlueprintCloneDialogViewModel(UnitBlueprintWorkflow workflow, MachineProjectDocument source, string unitId,
        IReadOnlyCollection<string>? blueprintExternalIds, IReadOnlyList<BlueprintLinkTarget>? blueprintExternalTargets = null)
    {
        _workflow = workflow;
        _source = source;
        _unitId = unitId;
        _blueprintExternalIds = blueprintExternalIds;
        _blueprintExternalTargets = blueprintExternalTargets;
        ApplyCommand = new RelayCommand(_ =>
        {
            if (TryApply()) CloseRequested?.Invoke();
        });
        var unitName = source.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.Name ?? OpenVisionLanguageService.Tr("새 유닛");
        IntroText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0}의 장치 · 카메라 설정 · 스텝을 복제해 새 유닛을 만듭니다. 기존 이미지 · 레시피 · 기록은 덮어쓰지 않습니다."), unitName);
        Stations = workflow.Project.Stations.Select(station => new KeyValuePair<string, string>(station.Id, station.Name)).ToList();
        var sourceStationId = source.Stations.FirstOrDefault(station => station.Units.Any(unit => unit.Id == unitId))?.Id;
        _selectedStation = Stations.FirstOrDefault(pair => pair.Key == sourceStationId) is { Key: not null } match ? match : Stations.FirstOrDefault();
        Refresh();
    }

    public string IntroText { get; }
    public ICommand ApplyCommand { get; }
    internal event Action? CloseRequested;

    public IReadOnlyList<KeyValuePair<string, string>> Stations { get; }

    public string XText
    {
        get => _xText;
        set { if (SetProperty(ref _xText, value ?? string.Empty)) Refresh(); }
    }

    public string YText
    {
        get => _yText;
        set { if (SetProperty(ref _yText, value ?? string.Empty)) Refresh(); }
    }

    public KeyValuePair<string, string> SelectedStation
    {
        get => _selectedStation;
        set { if (SetProperty(ref _selectedStation, value)) Refresh(); }
    }

    public IReadOnlyList<BlueprintExternalLinkRow> ExternalLinks { get; private set; } = [];

    public bool IsRemapOpen
    {
        get => _isRemapOpen;
        set => SetProperty(ref _isRemapOpen, value);
    }

    public bool HasPlan => _plan is not null;

    public string SummaryText => _plan is null ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0} · 장치 {1} · 스텝 {2}"),
            string.IsNullOrWhiteSpace(_plan.Unit.Name) ? OpenVisionLanguageService.Tr("새 유닛") : _plan.Unit.Name, _plan.Components.Count, _plan.StepCount);

    // 팝업 QA P2-13: 내부 ID 대응표와 바깥 연결의 원래 키는 지원 · 진단용이라 [자세히]를 펼칠 때만 보인다. 머리 글은 사용자 말로 쓴다.
    public string RemapHeaderText => _plan is null ? string.Empty : OpenVisionLanguageService.Tr("자세히");

    public string RemapText => _plan is null ? string.Empty : string.Join(Environment.NewLine,
        _plan.IdMap.Select(pair => pair.Key + " → " + pair.Value)
            .Concat(_plan.ExternalReferences.Select(reference => OpenVisionLanguageService.Tr("바깥 연결") + ": " + reference)));

    public bool HasExternal => _plan is { ExternalReferences.Count: > 0 };

    public bool HasNoExternal => _plan is { ExternalReferences.Count: 0 };

    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    /// <summary>[청사진 명시 복제]. 성공하면 true(창을 닫는다). 실패하면 원인을 ErrorText에 두고 레시피는 그대로다.</summary>
    public bool TryApply()
    {
        if (_plan is null)
        {
            if (!HasError) ErrorText = OpenVisionLanguageService.Tr("미리보기를 만들지 못했습니다. 입력값을 확인하세요.");
            return false;
        }
        if (ExternalLinks.Any(row => row.SelectedTarget is null))
        {
            ErrorText = OpenVisionLanguageService.T("Blueprint.MappingRequired");
            return false;
        }

        try
        {
            var mappings = ExternalLinks.Where(row => row.SelectedTarget!.Contract.Length != 0)
                .ToDictionary(row => row.Id, row => row.SelectedTarget!.Id, StringComparer.Ordinal);
            var plan = _workflow.PlanClone(_source, _unitId, ParseOffset(_xText), ParseOffset(_yText), _selectedStation.Key,
                _blueprintExternalIds, _blueprintExternalTargets, mappings);
            if (_workflow.TryApplyClone(plan, externalConfirmed: true, out var error)) return true;
            ErrorText = error;
        }
        catch (UnitCloneException exception)
        {
            ErrorText = exception.UserMessageKey is { } key ? OpenVisionLanguageService.T(key) : OpenVisionLanguageService.Tr(exception.Message);
        }
        return false;
    }

    private void Refresh()
    {
        _plan = null;
        if (!double.TryParse(_xText, NumberStyles.Float, CultureInfo.CurrentCulture, out var dx)
            || !double.TryParse(_yText, NumberStyles.Float, CultureInfo.CurrentCulture, out var dy))
        {
            ErrorText = OpenVisionLanguageService.Tr("위치 편차는 ±5000 mm, 최종 배치도 ±5000 mm 범위여야 합니다.");
        }
        else
        {
            try
            {
                _plan = _workflow.PlanClone(_source, _unitId, dx, dy, _selectedStation.Key, _blueprintExternalIds, _blueprintExternalTargets);
                var previous = ExternalLinks.ToDictionary(row => row.Id, row => row.SelectedTarget?.Id, StringComparer.Ordinal);
                ExternalLinks = _plan.ExternalLinks.Select((link, index) => new BlueprintExternalLinkRow(link, index + 1,
                    _plan.MissingExternalReferences.Contains(link.Id), previous.GetValueOrDefault(link.Id), _workflow.Project, () => ErrorText = null)).ToArray();
                ErrorText = null;
            }
            catch (UnitCloneException exception)
            {
                ErrorText = exception.UserMessageKey is { } key ? OpenVisionLanguageService.T(key) : OpenVisionLanguageService.Tr(exception.Message);
            }
        }

        foreach (var name in new[] { nameof(HasPlan), nameof(SummaryText), nameof(RemapHeaderText), nameof(RemapText), nameof(HasExternal), nameof(HasNoExternal), nameof(ExternalLinks) })
            OnPropertyChanged(name);
    }

    private static double ParseOffset(string offset) => double.Parse(offset, NumberStyles.Float, CultureInfo.CurrentCulture);
}

public sealed class BlueprintExternalLinkRow : ViewModelBase
{
    private readonly Action _onSelected;
    private BlueprintLinkTarget? _selectedTarget;

    internal BlueprintExternalLinkRow(BlueprintExternalLink link, int number, bool needsMapping, string? priorSelection,
        MachineProjectDocument project, Action onSelected)
    {
        Id = link.Id;
        _onSelected = onSelected;
        SourceName = string.IsNullOrWhiteSpace(link.SourceName) || link.SourceName == link.Id
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.ExternalLinkNumber"), number)
            : link.SourceName;
        var choices = link.Options.Select(option => option with
        {
            Name = option.Contract.StartsWith("channel:", StringComparison.Ordinal) ? ScreenNames.ChannelName(project, option.Id) : option.Name
        }).Where(option => !string.IsNullOrWhiteSpace(option.Name) && option.Name != option.Id).ToArray();
        Options = choices.Length == 0 && !needsMapping ? [new BlueprintLinkTarget(Id, OpenVisionLanguageService.T("Blueprint.KeepLink"), "")] : choices;
        HelpText = Options.Count == 0 ? OpenVisionLanguageService.T("Blueprint.NoCompatibleTarget")
            : OpenVisionLanguageService.T(link.IsWrite ? "Blueprint.WriteLink" : "Blueprint.ReadLink");
        _selectedTarget = Options.FirstOrDefault(option => option.Id == priorSelection);
    }

    internal string Id { get; }
    public string SourceName { get; }
    public string HelpText { get; }
    public IReadOnlyList<BlueprintLinkTarget> Options { get; }

    public BlueprintLinkTarget? SelectedTarget
    {
        get => _selectedTarget;
        set { if (SetProperty(ref _selectedTarget, value)) _onSelected(); }
    }
}
