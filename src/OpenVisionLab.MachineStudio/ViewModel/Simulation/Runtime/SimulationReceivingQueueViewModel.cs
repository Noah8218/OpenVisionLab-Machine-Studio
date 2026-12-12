using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SimulationReceivingQueueUnit(string UnitId, string Name, ImmutableArray<string> InstanceIds)
{
    public string Caption => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("SimView.ReceiveQueueUnit"), Name, UnitId, InstanceIds.Length);

    public IEnumerable<string> Lines => InstanceIds.Select((id, index) =>
    {
        var line = string.Format(CultureInfo.CurrentCulture, "{0}. {1}", index + 1, id);
        return index == 0 ? $"{Caption} · {line}" : line;
    });
}

/// <summary>Read-only progress card details from the live scene snapshot; never changes the scene or runtime.</summary>
public sealed class SimulationReceivingQueueViewModel : ViewModelBase
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private MainViewModel? _main;
    private MachineProjectDocument? _document;
    private long? _generation;
    private long? _replacedGeneration;
    private int _refreshQueued;
    private bool _hasSnapshot;
    private bool _isOpen;
    private int _count;
    private IReadOnlyList<SimulationReceivingQueueUnit> _units = [];

    public bool HasSnapshot => _hasSnapshot;
    public bool HasWaiting => _count > 0;
    public string ToggleText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("SimView.ReceiveQueueCount"), HasSnapshot ? _count.ToString(CultureInfo.CurrentCulture) : "—");
    public string ToggleHint => OpenVisionLanguageService.T(!HasSnapshot ? "SimView.ReceiveQueueNoSnapshot"
        : IsOpen ? "SimView.ReceiveQueueProgress" : "SimView.ReceiveQueueDetails");
    public IReadOnlyList<SimulationReceivingQueueUnit> Units => _units;

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value && HasSnapshot)) OnPropertyChanged(nameof(ToggleHint));
        }
    }

    internal void Attach(MainViewModel? main)
    {
        if (ReferenceEquals(_main, main)) return;
        if (_main is not null)
        {
            _main.SceneSnapshots.SnapshotPublished -= OnSnapshot;
            _main.Layout.PropertyChanged -= OnScopeChanged;
            OpenVisionLanguageService.LanguageChanged -= OnLanguage;
        }
        _main = main;
        _document = null;
        _generation = _replacedGeneration = null;
        IsOpen = false;
        if (_main is not null)
        {
            _main.SceneSnapshots.SnapshotPublished += OnSnapshot;
            _main.Layout.PropertyChanged += OnScopeChanged;
            OpenVisionLanguageService.LanguageChanged += OnLanguage;
        }
        Refresh();
    }

    private void OnSnapshot(object? sender, EventArgs e) => QueueRefresh();

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh();
        }));
    }

    private void OnScopeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineLayoutViewModel.ActiveUnitId) or nameof(MachineLayoutViewModel.UnitOverviewItems))
            QueueRefresh();
    }

    private void OnLanguage(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(ToggleHint));
        _units = _units.Select(unit => unit with { }).ToArray();
        OnPropertyChanged(nameof(Units));
    }

    private void Refresh()
    {
        if (_main is not { } main)
        {
            SetContent(false, []);
            return;
        }
        var document = main.CurrentProject;
        var snapshot = main.SceneSnapshots.Latest;
        if (!ReferenceEquals(_document, document))
        {
            _replacedGeneration = _document?.Id == document.Id ? _generation : null;
            _document = document;
            _generation = null;
            IsOpen = false;
        }
        if (snapshot is null || snapshot.ProjectId != document.Id || snapshot.RuntimeGeneration <= _replacedGeneration)
        {
            SetContent(false, []);
            return;
        }
        if (_generation is { } generation && snapshot.RuntimeGeneration != generation) IsOpen = false;
        _generation = snapshot.RuntimeGeneration;

        var scope = main.Layout.ActiveUnitId;
        var slots = snapshot.UnitMaterialSlots;
        List<SimulationReceivingQueueUnit>? groups = null;
        bool hasSnapshot = false;
        foreach (var unit in main.Layout.UnitOverviewItems)
        {
            if (scope is not null && scope != unit.UnitId) continue;
            var slot = slots.FirstOrDefault(item => item.UnitId == unit.UnitId);
            if (slot is null) continue;
            hasSnapshot = true;
            if (!slot.QueuedInstanceIds.IsDefaultOrEmpty)
                (groups ??= []).Add(new(unit.UnitId, unit.UnitName, slot.QueuedInstanceIds));
        }
        SetContent(hasSnapshot, groups is null ? [] : groups);
    }

    private void SetContent(bool hasSnapshot, IReadOnlyList<SimulationReceivingQueueUnit> groups)
    {
        bool changed = SetProperty(ref _hasSnapshot, hasSnapshot, nameof(HasSnapshot));
        if (!hasSnapshot) IsOpen = false;
        if (SetProperty(ref _count, groups.Sum(unit => unit.InstanceIds.Length), nameof(HasWaiting)) || changed)
        {
            OnPropertyChanged(nameof(ToggleText));
            OnPropertyChanged(nameof(ToggleHint));
        }
        if (_units.Count == groups.Count && _units.Zip(groups).All(pair =>
                pair.First.UnitId == pair.Second.UnitId && pair.First.Name == pair.Second.Name &&
                pair.First.InstanceIds.AsSpan().SequenceEqual(pair.Second.InstanceIds.AsSpan()))) return;
        _units = groups;
        OnPropertyChanged(nameof(Units));
    }
}
