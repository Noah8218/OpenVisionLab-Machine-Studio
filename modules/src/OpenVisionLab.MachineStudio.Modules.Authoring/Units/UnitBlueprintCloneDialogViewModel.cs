using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: "유닛 청사진 · 원자적 복제" 창(시안 r43Blueprint)의 입력과 미리보기. 위치 편차 · 스테이션을 바꿀 때마다 복제 계획을 다시 만들어
/// 새 유닛 ID · 장치 수 · 스텝 수 · ID 재매핑 · 외부 참조를 보인다. 레시피는 [청사진 명시 복제]가 성공할 때만 바뀐다.
/// 원본: 현재 레시피(현재 유닛 복제) 또는 보관 청사진 문서(스탬프). 보관 청사진이면 그 청사진의 유닛 밖 ID 목록으로 빠진 외부 대상을 판정한다.
/// </summary>
public sealed class UnitBlueprintCloneDialogViewModel : ViewModelBase
{
    private readonly UnitBlueprintWorkflow _workflow;
    private readonly MachineProjectDocument _target;
    private readonly long _revision;
    private MachineProjectDocument _source;
    private readonly MachineProjectDocument _destination;
    private int _selectedTemplateIndex = -1;
    private string _suggestedName = string.Empty;
    private string? _templateError;
    private readonly string _unitId;
    private readonly IReadOnlyCollection<string>? _blueprintExternalIds;
    private readonly IReadOnlyList<BlueprintLinkTarget>? _blueprintExternalTargets;
    private string _xText = "1200";
    private string _yText = "0";
    private string _newUnitName;
    private KeyValuePair<string, string> _selectedStation;
    private bool _isRemapOpen;
    private string? _errorText;
    private UnitClonePlan? _plan;

    internal UnitBlueprintCloneDialogViewModel(UnitBlueprintWorkflow workflow)
        : this(workflow, workflow.Project, ProcessTemplates.UnitId, null, template: true) { }

    internal UnitBlueprintCloneDialogViewModel(UnitBlueprintWorkflow workflow, MachineProjectDocument source, string unitId,
        IReadOnlyCollection<string>? blueprintExternalIds, IReadOnlyList<BlueprintLinkTarget>? blueprintExternalTargets = null, bool template = false)
    {
        _workflow = workflow;
        _target = workflow.Project;
        _destination = _target;
        _revision = workflow.Revision;
        _source = source;
        _unitId = unitId;
        _blueprintExternalIds = blueprintExternalIds;
        _blueprintExternalTargets = blueprintExternalTargets;
        ApplyCommand = new RelayCommand(_ =>
        {
            if (TryApply()) CloseRequested?.Invoke();
        });
        if (template)
        {
            IsTemplate = true;
            if (ProcessTemplates.IsEmpty(_target))
            {
                var store = new ProjectDocumentStore();
                _destination = store.Load(store.Serialize(_target));
                ProcessTemplates.PrepareEmpty(_destination);
                _xText = "0";
            }
            Stations = _destination.Stations.Select(station => new KeyValuePair<string, string>(station.Id, station.Name)).ToList();
            _selectedStation = Stations.FirstOrDefault();
            TemplateNames = Enum.GetValues<ProcessTemplate>().Select(kind => OpenVisionLanguageService.T("ProcessTemplate." + kind)).ToArray();
            _newUnitName = string.Empty;
            SelectedTemplateIndex = 0;
            return;
        }
        var unitName = source.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId)?.Name ?? OpenVisionLanguageService.Tr("새 유닛");
        IntroText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.SourceUnit"), unitName);
        _newUnitName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.CopyName"), unitName);
        Stations = workflow.Project.Stations.Select(station => new KeyValuePair<string, string>(station.Id, station.Name)).ToList();
        var sourceStationId = source.Stations.FirstOrDefault(station => station.Units.Any(unit => unit.Id == unitId))?.Id;
        _selectedStation = Stations.FirstOrDefault(pair => pair.Key == sourceStationId) is { Key: not null } match ? match : Stations.FirstOrDefault();
        Refresh();
    }

    public bool IsTemplate { get; }
    private bool FromLibrary => _blueprintExternalIds is not null;
    public string DialogTitle => FromLibrary ? OpenVisionLanguageService.T("ProcessLibrary.Place") : IsTemplate ? OpenVisionLanguageService.T("ProcessTemplate.Title") : OpenVisionLanguageService.Tr("현재 유닛 복제");
    public string ApplyText => IsTemplate || FromLibrary ? OpenVisionLanguageService.T("ProcessTemplate.Place") : OpenVisionLanguageService.Tr("복제");
    public string IntroText { get; private set; } = string.Empty;
    public string TemplateHelp => IsTemplate && SelectedTemplateIndex >= 0
        ? OpenVisionLanguageService.T($"ProcessTemplate.{(ProcessTemplate)SelectedTemplateIndex}.Help")
        : string.Empty;

    private static string DescribeProcess(MachineProjectDocument recipe)
    {
        var cameras = recipe.Sequences.SelectMany(sequence => sequence.Steps)
            .Where(step => step.Action == SequenceStepAction.TriggerCamera)
            .Select(step => step.TargetId).Distinct().Count();
        if (cameras == 0)
            return OpenVisionLanguageService.T("ProcessTemplate.NoCapture");

        var sorted = recipe.Stations.Single().Units.Single().Goal?.Kind == "sort";
        return string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(sorted ? "ProcessTemplate.SplitExit" : "ProcessTemplate.SharedExit"), cameras);
    }

    public string TemplateNote => OpenVisionLanguageService.T(_target == _destination ? "ProcessTemplate.Edit"
        : _target.Stations.Count == 0 ? "ProcessTemplate.Empty" : "ProcessTemplate.First");
    public IReadOnlyList<string> TemplateNames { get; } = [];
    public int SelectedTemplateIndex
    {
        get => _selectedTemplateIndex;
        set
        {
            if (value < 0 || value >= TemplateNames.Count || !SetProperty(ref _selectedTemplateIndex, value)) return;
            var kind = (ProcessTemplate)value;
            OnPropertyChanged(nameof(TemplateHelp));
            var name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("ProcessTemplate.Name"), TemplateNames[value]);
            bool useSuggestion = _suggestedName == NewUnitName;
            _suggestedName = name;
            for (int number = 2; _target.Stations.SelectMany(station => station.Units).Any(unit => unit.Name.Trim() == _suggestedName); number++)
                _suggestedName = $"{name} {number}";
            if (useSuggestion) NewUnitName = _suggestedName;
            try
            {
                _source = ProcessTemplates.Build(kind, _suggestedName, _target.Simulation.FixedStepMilliseconds);
                IntroText = DescribeProcess(_source);
                _templateError = _destination.MaterialFlow.Enabled ? null : OpenVisionLanguageService.T("ProcessTemplate.Flow");
            }
            catch (InvalidOperationException)
            {
                IntroText = string.Empty;
                _templateError = OpenVisionLanguageService.T("ProcessTemplate.Invalid");
            }
            OnPropertyChanged(nameof(IntroText));
            Refresh();
        }
    }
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

    public string NewUnitName
    {
        get => _newUnitName;
        set
        {
            if (!SetProperty(ref _newUnitName, value ?? string.Empty)) return;
            if (HasPlan) ErrorText = NameError();
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    public IReadOnlyList<BlueprintExternalLinkRow> ExternalLinks { get; private set; } = [];

    public bool IsRemapOpen
    {
        get => _isRemapOpen;
        set => SetProperty(ref _isRemapOpen, value);
    }

    public bool HasPlan => _plan is not null;

    public string SummaryText => _plan is null ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.Summary"),
            string.IsNullOrWhiteSpace(NewUnitName) ? OpenVisionLanguageService.T("Blueprint.NewUnitName") : NewUnitName.Trim(),
            _plan.Components.Count, _plan.Axes.Count, _plan.Channels.Count, _plan.Sequences.Count, _plan.StepCount);

    // 팝업 QA P2-13: 내부 ID 대응표와 바깥 연결의 원래 키는 지원 · 진단용이라 [자세히]를 펼칠 때만 보인다. 머리 글은 사용자 말로 쓴다.
    public string RemapHeaderText => _plan is null ? string.Empty : OpenVisionLanguageService.Tr("자세히");

    public string RemapText => _plan is null ? string.Empty : string.Join(Environment.NewLine,
        _plan.IdMap.Select(pair => pair.Key + " → " + pair.Value)
            .Concat(_plan.ExternalReferences.Select(reference => OpenVisionLanguageService.Tr("바깥 연결") + ": " + reference)));

    public bool HasExternal => _plan is { ExternalReferences.Count: > 0 };

    public bool HasNoExternal => !IsTemplate && _plan is { ExternalReferences.Count: 0 };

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
        if (!IsCurrent)
        {
            ErrorText = ChangedMessage;
            return false;
        }
        if (NameError() is { } nameError)
        {
            ErrorText = nameError;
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
            var plan = Plan(ParseOffset(_xText), ParseOffset(_yText), mappings);
            var name = NewUnitName.Trim();
            if (IsTemplate)
            {
                ProcessTemplates.NamePlacement(plan, _source, name);
                if (_workflow.TryApplyClone(plan, externalConfirmed: false, out var templateError, _destination)) return true;
                ErrorText = templateError;
                return false;
            }
            var slotFormat = OpenVisionLanguageService.T("MaterialFlow.SlotDefaultFormat");
            if (plan.Unit.SlotName == string.Format(CultureInfo.CurrentCulture, slotFormat, plan.Unit.Name))
                plan.Unit.SlotName = string.Format(CultureInfo.CurrentCulture, slotFormat, name);
            foreach (var sequence in plan.Sequences)
                sequence.Name = sequence.Name.Replace(plan.Unit.Name, name, StringComparison.Ordinal);
            plan.Unit.Name = name;
            if (_workflow.TryApplyClone(plan, externalConfirmed: true, out var error, fromLibrary: FromLibrary)) return true;
            ErrorText = error;
        }
        catch (UnitCloneException exception)
        {
            ErrorText = exception.UserMessageKey is { } key ? OpenVisionLanguageService.T(key) : OpenVisionLanguageService.Tr(exception.Message);
        }
        return false;
    }

    private bool IsCurrent => ReferenceEquals(_target, _workflow.Project) && _revision == _workflow.Revision;
    private string ChangedMessage => OpenVisionLanguageService.T(IsTemplate ? "ProcessTemplate.Changed" : "Blueprint.Changed");

    private UnitClonePlan Plan(double x, double y, IReadOnlyDictionary<string, string>? mappings = null) =>
        UnitBlueprintCloner.Plan(_destination, _source, IsTemplate ? _source.Stations.Single().Units.Single().Id : _unitId,
            x, y, _selectedStation.Key, _blueprintExternalIds, _blueprintExternalTargets, mappings,
            name => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.CopyName"), name));

    private string? NameError()
    {
        string name = NewUnitName.Trim();
        if (name.Length is < 1 or > 60) return OpenVisionLanguageService.Tr("유닛 이름을 1~60자로 입력하세요.");
        return _target.Stations.SelectMany(station => station.Units).Any(unit => unit.Name.Trim() == name)
            ? OpenVisionLanguageService.T("Blueprint.DuplicateName") : null;
    }

    private void Refresh()
    {
        _plan = null;
        if (!IsCurrent)
        {
            ErrorText = ChangedMessage;
        }
        else if (_templateError is not null)
        {
            ErrorText = _templateError;
        }
        else if (!double.TryParse(_xText, NumberStyles.Float, CultureInfo.CurrentCulture, out var dx)
            || !double.TryParse(_yText, NumberStyles.Float, CultureInfo.CurrentCulture, out var dy))
        {
            ErrorText = OpenVisionLanguageService.Tr("위치 편차는 ±5000 mm, 최종 배치도 ±5000 mm 범위여야 합니다.");
        }
        else
        {
            try
            {
                _plan = Plan(dx, dy);
                var previous = ExternalLinks.ToDictionary(row => row.Id, row => row.SelectedTarget?.Id, StringComparer.Ordinal);
                ExternalLinks = _plan.ExternalLinks.Select((link, index) => new BlueprintExternalLinkRow(link, index + 1,
                    _plan.MissingExternalReferences.Contains(link.Id), previous.GetValueOrDefault(link.Id), _workflow.Project, () => ErrorText = NameError())).ToArray();
                ErrorText = NameError();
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
        DistinguishDestinations(project, choices);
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

    private static void DistinguishDestinations(MachineProjectDocument project, BlueprintLinkTarget[] choices)
    {
        var duplicates = choices.GroupBy(item => item.Name).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        if (duplicates.Count == 0) return;

        var signals = DigitalIoCommissioningViewModel.BuildLiveIoTags(project);
        var layout = UnitBlueprintCloner.ActiveLayout(project);
        var tags = DeviceDisplayTag.ForLayout(project, layout);
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var labels = new HashSet<string>(choices.Where(item => !duplicates.Contains(item.Name)).Select(item => item.Name));
        for (int index = 0; index < choices.Length; index++)
        {
            var choice = choices[index];
            if (!duplicates.Contains(choice.Name)) continue;
            var part = layout?.Components.FirstOrDefault(item => item.Id == choice.Id || item.BehaviorBindingId == choice.Id);
            string? unitId = part?.UnitId ?? project.Sequences.FirstOrDefault(sequence => sequence.Id == choice.Id)?.UnitId;
            string? tag = part is null ? null : tags.GetValueOrDefault(part.Id);
            if (signals.TryGetValue(choice.Id, out var signal)) (unitId, tag) = (signal.UnitId, signal.ChannelCode);
            int unitIndex = units.FindIndex(unit => unit.Id == unitId);
            var label = choice.Name;
            if (!string.IsNullOrWhiteSpace(tag)) label += " · " + tag;
            if (unitIndex >= 0) label += " · " + ScreenNames.UnitLabel(units[unitIndex], unitIndex);
            if (choice.Contract == "unit" && project.Stations.FirstOrDefault(station => station.Units.Any(unit => unit.Id == choice.Id)) is { } owner
                && !string.IsNullOrWhiteSpace(owner.Name) && owner.Name != owner.Id) label += " · " + owner.Name;
            if (label == choice.Name) label += $" · #{index + 1}";
            while (!labels.Add(label)) label += $" · #{index + 1}";
            choices[index] = choice with { Name = label };
        }
    }
}
