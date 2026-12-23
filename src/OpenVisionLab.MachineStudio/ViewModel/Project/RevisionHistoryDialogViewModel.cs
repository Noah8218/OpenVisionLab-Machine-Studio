using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>리비전 콤보의 한 항목. Text는 "Rev.1 · 현재"처럼 이미 완성된 표시 문구, IsCurrent는 현재 편집 중인 리비전 여부.</summary>
public sealed record RevisionHistoryItem(string Text, bool IsCurrent)
{
    public MachineProjectDocument? Snapshot { get; init; }
    public bool IsSessionEdit { get; init; }

    internal IReadOnlyList<RevisionChange> Changes { get; init; } = [];
    public string Summary { get; init; } = string.Empty;
    public string Comparison
    {
        get => Changes.Count == 0 ? Summary
            : string.Join("\n", Changes.Select(row => $"{row.Item}   {row.Before} → {row.Current}   {row.Impact}").Append(Summary));
        init => Summary = value;
    }
}

internal sealed record TeachingReviewSelection(string SessionId, bool ReviewOnly, string? AxisId, string? PositionName, string? SequenceId, string? StepId);

internal sealed class RevisionHistoryDialogViewModel : ViewModelBase
{
    private readonly RelayCommand _restoreCommand;
    private readonly RelayCommand _restorePositionCommand;
    private readonly RelayCommand _openTargetCommand;
    private readonly RelayCommand _openTeachingMoveCommand;
    private readonly RelayCommand _previousReview;
    private readonly RelayCommand _nextReview;
    private TeachingMove? _selectedMove;
    private RevisionHistoryItem? _selectedRevision;
    private RevisionChange? _selectedChange;
    private bool _teachingPositionsOnly;
    private IReadOnlyList<RevisionChange>? _reviewRows;

    internal RevisionHistoryDialogViewModel(IEnumerable<RevisionHistoryItem>? revisions = null)
    {
        Revisions = revisions?.ToArray() ??
            [new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.CurrentEntry"), 1), true)];
        _selectedRevision = Revisions.LastOrDefault(item => item.IsCurrent) ?? Revisions.LastOrDefault();
        ComparisonRows = Changes;
        _restoreCommand = new RelayCommand(_ => Restore(), _ => !IsChangeover && !IsReadOnly && SelectedRevision?.Snapshot is not null, useCommandManagerRequery: false);
        _restorePositionCommand = new RelayCommand(_ => RestorePosition(), parameter => AcceptedPosition is null && PositionIssue(out _) is null);
        _openTargetCommand = new RelayCommand(_ => OpenTarget(), _ => CanOpenTarget(), useCommandManagerRequery: false);
        _openTeachingMoveCommand = new RelayCommand(_ => OpenTeachingMove(), _ => TeachingDestination() is not null, useCommandManagerRequery: false);
        _previousReview = new RelayCommand(_ => SelectReview(-1), _ => AdjacentReview(-1) is not null, useCommandManagerRequery: false);
        _nextReview = new RelayCommand(_ => SelectReview(1), _ => AdjacentReview(1) is not null, useCommandManagerRequery: false);
    }

    internal RevisionHistoryDialogViewModel(MachineProjectDocument current, long currentRevision, IReadOnlyList<ProjectEditRevision> edits)
        : this(BuildRevisionItems(current, currentRevision, edits))
    {
    }

    internal event Action? CloseRequested;

    public IReadOnlyList<RevisionHistoryItem> Revisions { get; }
    public bool IsChangeover { get; init; }
    public bool IsHistory => !IsChangeover;
    public bool IsReadOnly { get; init; }
    internal Predicate<RevisionChange>? CanNavigate { get; init; }
    internal IReadOnlyList<RevisionChange> TeachingRows { get; init; } = [];
    internal MachineProjectDocument? TeachingProject { get; init; }
    internal Func<bool>? CanEditTeaching { get; init; }
    internal TeachingMoveReview? AcceptedMove { get; private set; }
    public TeachingMoveReview? MoveReview { get; private set; }
    public bool HasMoveReview => MoveReview is not null;
    public bool HasTeachingPositions => IsChangeover && TeachingRows.Count > 0;
    public bool TeachingPositionsOnly
    {
        get => _teachingPositionsOnly;
        set
        {
            if (!HasTeachingPositions || _teachingPositionsOnly == value) return;
            bool wasReviewOnly = ReviewOnly;
            _teachingPositionsOnly = value;
            _reviewRows = null;
            RefreshFilteredComparison();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanFilterReview));
            if (wasReviewOnly) OnPropertyChanged(nameof(ReviewOnly));
        }
    }
    public bool CanFilterReview => TeachingPositionsOnly && TeachingRows.Any(row => row.NeedsReview);
    public string ReviewFilterText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Changeover.ReviewOnly"),
        TeachingRows.Count(row => row.NeedsReview), TeachingRows.Count);
    public bool ReviewOnly
    {
        get => _reviewRows is not null;
        set
        {
            if (value == ReviewOnly || (value && !CanFilterReview)) return;
            _reviewRows = value ? TeachingRows.Where(row => row.NeedsReview).Select(row =>
            {
                var moves = row.LinkedMoves.Where(move => move.NeedsReview).ToArray();
                return row with { LinkedMoves = moves, Impact = string.Join("\n", moves.Select(move => move.Text)) };
            }).ToArray() : null;
            RefreshFilteredComparison();
            OnPropertyChanged();
        }
    }
    public IReadOnlyList<RevisionChange> Changes => TeachingPositionsOnly ? _reviewRows ?? TeachingRows : SelectedRevision?.Changes ?? [];
    public bool HasChanges => Changes.Count > 0;
    // 현재본에서 표를 숨길 때는 행을 버리지 않는다. 선택과 이동은 항상 현재 비교 대상(Changes)으로 검증한다.
    public IReadOnlyList<RevisionChange> ComparisonRows { get; private set; }
    // 표 한 화면에 들어가는 기본 행 수까지는 가상 스크롤 영역을 다시 계산할 필요가 없다.
    public bool VirtualizeChanges => ComparisonRows.Count > 5;
    public RevisionChange? SelectedChange
    {
        get => _selectedChange;
        set
        {
            if (value is not null && !Changes.Any(row => ReferenceEquals(row, value))) return;
            if (!SetProperty(ref _selectedChange, value)) return;
            _selectedMove = null;
            OnPropertyChanged(nameof(MoveOptions));
            OnPropertyChanged(nameof(HasMultipleMoves));
            OnPropertyChanged(nameof(SelectedMove));
            OnPropertyChanged(nameof(HasPositionChange));
            OnPropertyChanged(nameof(PositionPreview));
            _restorePositionCommand.RaiseCanExecuteChanged();
            _openTargetCommand.RaiseCanExecuteChanged();
            RefreshMoveReview();
        }
    }

    public IReadOnlyList<TeachingMove> MoveOptions => TeachingPositionsOnly && SelectedChange is { } row ? row.LinkedMoves : [];
    public bool HasMultipleMoves => MoveOptions.Count > 1;
    public TeachingMove? SelectedMove
    {
        get => _selectedMove;
        set
        {
            if (value is not null && !MoveOptions.Any(move => ReferenceEquals(move, value))) return;
            if (SetProperty(ref _selectedMove, value)) RefreshMoveReview();
        }
    }

    public RevisionHistoryItem? SelectedRevision
    {
        get => _selectedRevision;
        set
        {
            if (value is not null && !Revisions.Any(item => ReferenceEquals(item, value))) return;
            if (!SetProperty(ref _selectedRevision, value)) return;
            SelectedChange = null;
            if (HasChanges && !ReferenceEquals(ComparisonRows, Changes))
            {
                ComparisonRows = Changes;
                OnPropertyChanged(nameof(ComparisonRows));
                OnPropertyChanged(nameof(VirtualizeChanges));
            }
            OnPropertyChanged(nameof(Changes));
            OnPropertyChanged(nameof(HasChanges));
            _restoreCommand.RaiseCanExecuteChanged();
        }
    }

    internal RevisionHistoryItem? AcceptedRevision { get; private set; }
    internal RevisionChange? AcceptedPosition { get; private set; }
    internal RevisionChange? Destination { get; private set; }

    public bool HasPositionChange => IsHistory && SelectedChange?.Position is not null;
    public string PositionPreview => !HasPositionChange ? string.Empty : PositionIssue(out _) is { } issue
        ? OpenVisionLanguageService.T(issue)
        : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.PositionPreview"),
            SelectedChange!.Current, SelectedChange.Before);

    public ICommand RestoreCommand => _restoreCommand;
    public ICommand RestorePositionCommand => _restorePositionCommand;
    public ICommand OpenTargetCommand => _openTargetCommand;
    public ICommand OpenTeachingMoveCommand => _openTeachingMoveCommand;
    public ICommand PreviousReviewCommand => _previousReview;
    public ICommand NextReviewCommand => _nextReview;

    private TeachingMove? CurrentMove => MoveOptions.Count == 1 ? MoveOptions[0] : SelectedMove;

    internal TeachingReviewSelection? CaptureSelection(string sessionId) => TeachingPositionsOnly
        ? new(sessionId, ReviewOnly, SelectedChange?.DeviceId, SelectedChange?.PositionName, CurrentMove?.SequenceId, CurrentMove?.StepId)
        : null;

    internal void RestoreSelection(TeachingReviewSelection selection)
    {
        TeachingPositionsOnly = true;
        if (!TeachingPositionsOnly) return;
        ReviewOnly = selection.ReviewOnly;
        bool Matches(TeachingMove move) => move.SequenceId == selection.SequenceId && move.StepId == selection.StepId;
        SelectedChange = Changes.FirstOrDefault(row => row.DeviceId == selection.AxisId && row.LinkedMoves.Any(Matches))
            ?? Changes.FirstOrDefault(row => row.DeviceId == selection.AxisId && row.PositionName == selection.PositionName);
        if (HasMultipleMoves) SelectedMove = MoveOptions.FirstOrDefault(Matches);
    }

    private (RevisionChange Row, TeachingMove Move)? AdjacentReview(int direction)
    {
        if (!TeachingPositionsOnly) return null;
        int rowIndex = SelectedChange is null ? direction > 0 ? 0 : Changes.Count - 1
            : Changes.TakeWhile(row => !ReferenceEquals(row, SelectedChange)).Count();
        for (; rowIndex >= 0 && rowIndex < Changes.Count; rowIndex += direction)
        {
            var row = Changes[rowIndex];
            var moves = row.LinkedMoves;
            int index = direction > 0 ? 0 : moves.Count - 1;
            if (ReferenceEquals(row, SelectedChange) && CurrentMove is { } current)
                index = moves.TakeWhile(move => !ReferenceEquals(move, current)).Count() + direction;
            for (; index >= 0 && index < moves.Count; index += direction)
                if (moves[index].NeedsReview) return (row, moves[index]);
        }
        return null;
    }

    private void SelectReview(int direction)
    {
        if (AdjacentReview(direction) is not { } item) return;
        SelectedChange = item.Row;
        if (HasMultipleMoves) SelectedMove = item.Move;
    }

    private void RefreshMoveReview()
    {
        MoveReview?.CancelTrial();
        MoveReview = !IsReadOnly && TeachingProject is { } project && SelectedChange is { } row
            && CurrentMove is { NeedsReview: true } move && CanEditTeaching is { } editable
            ? TeachingMoveReview.Create(project, row, move, editable, AcceptMove) : null;
        OnPropertyChanged(nameof(MoveReview));
        OnPropertyChanged(nameof(HasMoveReview));
        _openTeachingMoveCommand.RaiseCanExecuteChanged();
        _previousReview.RaiseCanExecuteChanged();
        _nextReview.RaiseCanExecuteChanged();
    }

    private void AcceptMove(TeachingMoveReview review)
    {
        if (!ReferenceEquals(MoveReview, review) || Destination is not null || AcceptedMove is not null) return;
        AcceptedMove = review;
        CloseRequested?.Invoke();
    }

    private void RefreshFilteredComparison()
    {
        ComparisonRows = Changes;
        SelectedChange = null;
        _previousReview.RaiseCanExecuteChanged();
        _nextReview.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(VirtualizeChanges));
        OnPropertyChanged(nameof(Changes));
        OnPropertyChanged(nameof(HasChanges));
    }

    private bool CanOpenTarget() => !IsReadOnly && SelectedChange is { HasDestination: true } row && CanNavigate?.Invoke(row) == true;

    private void OpenTarget()
    {
        if (!CanOpenTarget()) return;
        Destination = SelectedChange;
        CloseRequested?.Invoke();
    }

    private RevisionChange? TeachingDestination()
    {
        if (IsReadOnly || Destination is not null || !TeachingPositionsOnly || SelectedChange is not { } row) return null;
        var move = CurrentMove;
        if (move is null) return null;
        var target = row with { SequenceId = move.SequenceId, StepId = move.StepId, DeviceId = null };
        return CanNavigate?.Invoke(target) == true ? target : null;
    }

    private void OpenTeachingMove()
    {
        if (TeachingDestination() is not { } target) return;
        Destination = target;
        CloseRequested?.Invoke();
    }

    private void Restore()
    {
        if (IsChangeover || IsReadOnly || AcceptedPosition is not null || SelectedRevision is not { Snapshot: not null } revision) return;

        AcceptedRevision = revision;
        CloseRequested?.Invoke();
    }

    private string? PositionIssue(out Dictionary<string, double>? positions)
    {
        positions = null;
        if (IsChangeover || IsReadOnly || AcceptedRevision is not null || Destination is not null || CanEditTeaching?.Invoke() != true)
            return "Revision.PositionLocked";
        if (TeachingProject is not { } project || SelectedRevision is not { IsCurrent: false, Snapshot: { } saved }
            || string.IsNullOrWhiteSpace(project.Id) || saved.Id != project.Id || SelectedChange?.Position is not { } change
            || !Changes.Any(row => ReferenceEquals(row, SelectedChange))
            || project.Axes.Where(axis => axis.Id == change.AxisId).ToArray() is not [var axis]
            || saved.Axes.Where(axis => axis.Id == change.AxisId).ToArray() is not [var prior])
            return "Revision.PositionStale";
        if (string.IsNullOrWhiteSpace(change.Name) || change.Before is not double before || change.Current is not double current
            || axis.TeachingPositions is not { } values || !values.TryGetValue(change.Name, out var live)
            || prior.TeachingPositions is not { } previous || !previous.TryGetValue(change.Name, out var old))
            return "Revision.PositionMissing";
        if (string.IsNullOrWhiteSpace(change.Unit) || axis.Kind != change.Kind || prior.Kind != change.Kind
            || axis.Unit != change.Unit || prior.Unit != change.Unit) return "Revision.PositionUnit";
        if (live != current || old != before || current == before) return "Revision.PositionStale";
        double min = axis.SoftLimitMin ?? 0, max = axis.SoftLimitMax ?? 300;
        if (!double.IsFinite(current) || !double.IsFinite(min) || !double.IsFinite(max) || min >= max || !TeachingPath.InRange(axis, before))
            return "Revision.PositionRange";
        positions = values;
        return null;
    }

    private void RestorePosition()
    {
        if (AcceptedPosition is not null || PositionIssue(out _) is not null)
        {
            OnPropertyChanged(nameof(PositionPreview));
            _restorePositionCommand.RaiseCanExecuteChanged();
            return;
        }
        AcceptedPosition = SelectedChange;
        CloseRequested?.Invoke();
    }

    internal bool TryApplyPosition(Func<Action, bool> commit)
    {
        if (AcceptedPosition?.Position is not { Before: double value } change || !ReferenceEquals(AcceptedPosition, SelectedChange)
            || PositionIssue(out var positions) is not null) return false;
        return commit(() => positions![change.Name] = value);
    }

    internal static IReadOnlyList<RevisionHistoryItem> ChangeoverItems(MachineProjectDocument current, MachineProjectDocument? saved)
    {
        var rows = RevisionChange.ForChangeover(current, saved);
        return [new(OpenVisionLanguageService.T("Changeover.Title"), false)
        {
            Changes = rows,
            Summary = rows.Count == 0 ? OpenVisionLanguageService.T("Changeover.Empty") : string.Empty
        }];
    }

    internal static IReadOnlyList<RevisionHistoryItem> BuildRevisionItems(
        MachineProjectDocument current, long currentRevision, IReadOnlyList<ProjectEditRevision> edits)
    {
        var store = new ProjectDocumentStore();
        var currentJson = JsonNode.Parse(store.Serialize(current))!.AsObject();
        var items = new List<RevisionHistoryItem>();
        foreach (var saved in (current.History ?? []).OrderBy(entry => entry.Revision))
        {
            var title = saved.SavedAt == default
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.SavedWithoutTime"), saved.Revision)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.SavedEntry"),
                    saved.Revision, saved.SavedAt.ToLocalTime());
            items.Add(CreateSnapshotItem(title, saved.Json));
        }
        foreach (var edit in edits)
        {
            var title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.EditEntry"), edit.Revision);
            items.Add(CreateSnapshotItem(title, edit.Json) with { IsSessionEdit = true });
        }

        items.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.CurrentEntry"), currentRevision), true));
        return items;

        RevisionHistoryItem CreateSnapshotItem(string title, string json)
        {
            try
            {
                var snapshot = store.Load(json);
                bool belongsToRecipe = snapshot.Id == current.Id;
                return new(title, false)
                {
                    Snapshot = belongsToRecipe ? snapshot : null,
                    Changes = belongsToRecipe ? RevisionChange.Compare(snapshot, current) : [],
                    Summary = belongsToRecipe
                        ? Compare(currentJson, JsonNode.Parse(store.Serialize(snapshot))!.AsObject())
                        : OpenVisionLanguageService.T("Revision.InvalidSnapshot")
                };
            }
            catch (Exception exception) when (exception is JsonException or ProjectDocumentLoadException)
            {
                return new(title, false) { Summary = OpenVisionLanguageService.T("Revision.InvalidSnapshot") };
            }
        }
    }

    private static string Compare(JsonObject current, JsonObject saved)
    {
        bool Changed(params string[] keys) => keys.Any(key => !JsonNode.DeepEquals(current[key], saved[key]));
        var sections = new List<string>();
        if (Changed("layouts", "devices", "axes", "channels", "customEquipmentTypes"))
            AddSection("Revision.Layout", EquipmentItems(saved), EquipmentItems(current));
        if (Changed("stations"))
            AddSection("Revision.Units", NestedItems(saved, "stations", "units"), NestedItems(current, "stations", "units"));
        if (Changed("sequences"))
            AddSection("Revision.Steps", NestedItems(saved, "sequences", "steps"), NestedItems(current, "sequences", "steps"));
        if (Changed("conditions", "imageSets"))
            AddSection("Revision.Acquisition", Items(saved, "conditions", "imageSets"), Items(current, "conditions", "imageSets"));
        if (Changed("name", "simulation", "materialFlow", "semiconductorStationSetup", "multiAxisCommissioningRecipe"))
            sections.Add(OpenVisionLanguageService.T("Revision.Settings"));
        return sections.Count == 0 ? OpenVisionLanguageService.T("Revision.NoChanges") : string.Join("\n", sections);

        void AddSection(string section, IEnumerable<RevisionItem> before, IEnumerable<RevisionItem> after)
        {
            var previous = before.ToLookup(item => item.Id);
            var updated = after.ToLookup(item => item.Id);
            var added = updated.Where(item => !previous.Contains(item.Key)).Select(item => item.First().Name).ToArray();
            var removed = previous.Where(item => !updated.Contains(item.Key)).Select(item => item.First().Name).ToArray();
            var changed = updated.Where(item => previous.Contains(item.Key) &&
                !JsonNode.DeepEquals(previous[item.Key].First().Value, item.First().Value)).Select(item => item.First().Name).ToArray();
            string title = OpenVisionLanguageService.T(section);
            if (added.Length + removed.Length + changed.Length == 0) sections.Add(title);
            AddNames("Revision.SummaryAdded", added);
            AddNames("Revision.SummaryRemoved", removed);
            AddNames("Revision.SummaryModified", changed);

            void AddNames(string key, string[] names)
            {
                if (names.Length == 0) return;
                string preview = string.Join(", ", names.Take(8));
                if (names.Length > 8) preview += " …";
                sections.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), title, names.Length, preview));
            }
        }
    }

    private sealed record RevisionItem(string Id, string Name, JsonObject Value);

    private static IEnumerable<RevisionItem> EquipmentItems(JsonObject document) =>
        NestedItems(document, "layouts", "components")
            .Concat(Items(document, "devices", "axes", "channels", "customEquipmentTypes"));

    private static IEnumerable<RevisionItem> NestedItems(JsonObject document, string parent, string child) =>
        Items(document, parent).SelectMany(item => Items(item.Value, child)
            .Select(nested => nested with { Id = item.Id + "/" + nested.Id }));

    private static IEnumerable<RevisionItem> Items(JsonObject document, params string[] groups) =>
        groups.SelectMany(group => (document[group] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => (Item: item, Id: item["id"]?.GetValue<string>(), Name: item["name"]?.GetValue<string>()))
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => new RevisionItem(group + "/" + item.Id, string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id ? OpenVisionLanguageService.T("Revision.Unnamed") : item.Name, item.Item)));
}
