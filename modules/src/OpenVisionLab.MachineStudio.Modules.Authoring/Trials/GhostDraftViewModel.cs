using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 실험 작업 공간 "임시 조건" 탭. 보관소의 Ghost 편차 초안을 고르고, 제안 표를 보여 주고, [새 촬영 조건으로 추가]로 레시피 조건 목록에 새 조건을 추가만 한다.
/// 흐름: Reload(보일 때)가 보관소 목록을 다시 읽는다. 추가는 CaptureConditionEditorViewModel.AddConditionFromDefinition의 쓰기 경로를 쓴다(기존 조건 · CondId 불변).
/// 상태: 초안 목록 · 선택 초안 · 이름 입력. 연관: GhostDraftStore, GhostProposal, CaptureConditionEditorViewModel.
/// </summary>
public sealed class GhostDraftViewModel : ViewModelBase
{
    private readonly GhostDraftStore _store;
    private readonly ICaptureConditions? _editor;
    private readonly Func<MachineProjectDocument> _projectProvider;
    private readonly Func<bool> _canEdit;
    private GhostDraft? _selected;
    private IReadOnlyList<GhostProposalRow> _proposals = [];
    private string _nameText = string.Empty;
    private string _nameError = string.Empty;
    private string _errorText = string.Empty;
    private string _statusText = string.Empty;

    internal GhostDraftViewModel(GhostDraftStore store, ICaptureConditions? editor,
        Func<MachineProjectDocument> projectProvider, Func<bool> canEdit)
    {
        _store = store;
        _editor = editor;
        _projectProvider = projectProvider;
        _canEdit = canEdit;
        AddCommand = new RelayCommand(_ => Add(), _ => CanAdd);
        RefreshCommand = new RelayCommand(_ => Reload());
    }

    public ObservableCollection<GhostDraft> Drafts { get; } = [];
    public ICommand AddCommand { get; }
    public ICommand RefreshCommand { get; }
    public bool HasDrafts => Drafts.Count > 0;
    public string PickerLabel => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.PickerLabel"), Drafts.Count);
    public IReadOnlyList<GhostProposalRow> Proposals => _proposals;
    public string SourceText => _selected?.Source.Summary ?? string.Empty;
    public int ExcludedCount => _proposals.Count(row => !row.Applied);
    public string ExcludedSummaryText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.ExcludedSummary"), ExcludedCount);
    private string? ExistingConditionId => _selected?.AddedConditionId is { } id
        && _projectProvider().Conditions?.Any(condition => condition.Id == id) == true ? id : null;

    public string AddButtonText => ExistingConditionId is { } id
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.AddedState"), id)
        : OpenVisionLanguageService.T("Ghost.AddButton");

    public GhostDraft? SelectedDraft
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            RefreshSelection();
        }
    }

    /// <summary>선택한 초안의 이름. 1~60자가 아니면 NameError를 보이고 보관소 이름은 바꾸지 않는다.</summary>
    public string NameText
    {
        get => _nameText;
        set
        {
            if (!SetProperty(ref _nameText, value ?? string.Empty) || _selected is null) return;
            NameError = _store.Rename(_selected, _nameText) ? string.Empty : OpenVisionLanguageService.T("Ghost.NameError");
        }
    }

    public string NameError { get => _nameError; private set => SetProperty(ref _nameError, value); }
    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    private bool CanAdd => _canEdit() && _selected is not null && ExistingConditionId is null;

    public void InvalidateCommands()
    {
        OnPropertyChanged(nameof(AddButtonText));
        ((RelayCommand)AddCommand).RaiseCanExecuteChanged();
    }

    /// <summary>보관소에서 현재 레시피의 초안 목록을 다시 읽는다. 선택은 같은 초안 ID가 남아 있으면 유지한다.</summary>
    public void Reload()
    {
        var previousId = _selected?.Id;
        Drafts.Clear();
        foreach (var draft in _store.List()) Drafts.Add(draft);
        _selected = Drafts.FirstOrDefault(draft => draft.Id == previousId) ?? Drafts.FirstOrDefault();
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        _nameText = _selected?.Name ?? string.Empty;
        _proposals = _selected is null ? [] : GhostProposal.Compute(_selected.Values, _selected.Source);
        NameError = string.Empty;
        ErrorText = string.Empty;
        StatusText = string.Empty;
        OnPropertyChanged(nameof(SelectedDraft));
        OnPropertyChanged(nameof(NameText));
        OnPropertyChanged(nameof(Proposals));
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(ExcludedSummaryText));
        OnPropertyChanged(nameof(AddButtonText));
        OnPropertyChanged(nameof(HasDrafts));
        OnPropertyChanged(nameof(PickerLabel));
        InvalidateCommands();
    }

    private void Add()
    {
        if (!CanAdd || _selected is not { } draft) return;
        ErrorText = string.Empty;
        StatusText = string.Empty;
        var project = _projectProvider();
        IEnumerable<string> existing = project.Conditions is { Count: > 0 } list
            ? list.Select(condition => condition.Id)
            : new[] { CaptureConditionDefinition.BaselineId };
        var id = CaptureConditionDefinition.NextId(existing);
        if (_editor?.AddConditionFromDefinition(Build(id, draft)) != true)
        {
            ErrorText = OpenVisionLanguageService.T("MaterialFlow.RecipeChanged");
            return;
        }
        _store.MarkAdded(draft, id);
        StatusText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.Added"), id);
        OnPropertyChanged(nameof(AddButtonText));
        InvalidateCommands();
    }

    /// <summary>새 조건: 기본값 + 적용 가능한 제안값(wpDx · wpDz · yaw · gain). 고정값 · 기본 시드로 두고 출처는 GhostSource에 남긴다.</summary>
    private static CaptureConditionDefinition Build(string id, GhostDraft draft)
    {
        var rows = GhostProposal.Compute(draft.Values, draft.Source);
        var values = new CaptureConditionValues();
        foreach (var row in rows.Where(row => row is { Applied: true, Proposed: not null }))
        {
            var value = row.Proposed!.Value;
            switch (row.Key)
            {
                case "wpDx": values.WpDx = value; break;
                case "wpDz": values.WpDz = value; break;
                case "yaw": values.Yaw = value; break;
                case "gain": values.Gain = value; break;
            }
        }
        var v = draft.Values;
        return new CaptureConditionDefinition
        {
            Id = id,
            Name = draft.Name,
            V = values,
            GhostSource = new CaptureConditionGhostSource
            {
                Id = draft.Id,
                Source = draft.Source.Summary,
                // 비유한 값은 JSON으로 쓸 수 없어 null로 남긴다.
                Values = new Dictionary<string, double?>(StringComparer.Ordinal)
                {
                    ["x"] = Finite(v.X), ["y"] = Finite(v.Y), ["angle"] = Finite(v.Angle), ["tilt"] = Finite(v.Tilt), ["gain"] = Finite(v.Gain),
                },
                Excluded = rows.Where(row => !row.Applied).Select(row => row.Key).ToArray(),
            },
        };
    }

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
}
