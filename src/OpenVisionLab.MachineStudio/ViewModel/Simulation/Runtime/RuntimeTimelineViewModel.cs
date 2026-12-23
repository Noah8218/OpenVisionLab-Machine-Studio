using System.Collections.ObjectModel;
using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Simulation.Events;
using OpenVisionLab.MachineStudio.Models.Simulation;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RuntimeTimelineItem(
    long EventIndex,
    long TickIndex,
    string TimeText,
    string Category,
    string Code,
    string Message)
{
    public string? CommandId { get; init; }
    public double? TimeSeconds { get; init; }
    public string SourceText { get; init; } = string.Empty;
    /// <summary>도움말: 엔진 원문(내부 ID가 들어 있음). 화면 글(Message)과 같으면 null.</summary>
    public string? MessageTip { get; init; }
    public SimulationLogSeverity Severity { get; init; }
    public string SecondsText => TimeSeconds is { } seconds ? seconds.ToString("F2", CultureInfo.InvariantCulture) + " s" : TimeText;

    public string CommandIdText => string.IsNullOrEmpty(CommandId)
        ? OpenVisionLanguageService.T(
            "Debugger.TimelineNoCommand",
            "명령 없음",
            "No command")
        // 명령 ID는 32자리 GUID라 화면 글에 쓰지 않고 도움말(CommandIdTooltip)에만 둔다(사용자 지시 2026-12-03).
        : OpenVisionLanguageService.T("Debugger.TimelineFromCommand");

    public string CommandIdTooltip => CommandId ?? OpenVisionLanguageService.T(
        "Debugger.TimelineNoCommand",
        "명령 없음",
        "No command");

    public string HeaderText => $"{TimeText} · tick {TickIndex}";
}

public sealed class RuntimeTimelineFilterItem : ViewModelBase
{
    private string _displayText;

    public RuntimeTimelineFilterItem(string key, string displayText)
    {
        Key = key;
        _displayText = displayText;
    }

    public string Key { get; }

    public string DisplayText
    {
        get => _displayText;
        private set => SetProperty(ref _displayText, value);
    }

    internal void UpdateDisplayText(string displayText) => DisplayText = displayText;
}

/// <summary>
/// Owns the bounded runtime-event history and its localized timeline rows.
/// </summary>
internal sealed class RuntimeTimelineViewModel : ViewModelBase
{
    private const int RetentionLimit = 200;
    private readonly List<SimulationEvent> _events = [];
    private readonly Dictionary<string, int> _categoryCounts = new(StringComparer.Ordinal);
    private readonly List<string> _recentCategories = [];
    private readonly Func<SimulationEvent, string> _sourceText;
    private readonly Func<SimulationEvent, string, string> _messageText;
    private string _selectedCategory = string.Empty;
    private SimulationLogSeverity? _selectedSeverity;
    private IReadOnlyList<RuntimeTimelineFilterItem> _filterOptions = [];
    private IReadOnlyList<RuntimeTimelineFilterItem> _severityFilterOptions = [];

    /// <param name="messageText">현지화한 메시지에서 내부 ID를 화면 이름으로 바꾼다(RuntimeDebuggerViewModel이 레시피로 연결). 없으면 그대로.</param>
    internal RuntimeTimelineViewModel(Func<SimulationEvent, string>? sourceText = null, Func<SimulationEvent, string, string>? messageText = null)
    {
        _sourceText = sourceText ?? (_ => string.Empty);
        _messageText = messageText ?? ((_, message) => message);
        RebuildFilterOptions();
        RebuildSeverityFilterOptions();
    }

    internal ObservableCollection<RuntimeTimelineItem> Items { get; } = new();

    internal IReadOnlyList<RuntimeTimelineFilterItem> FilterOptions => _filterOptions;

    internal IReadOnlyList<RuntimeTimelineFilterItem> SeverityFilterOptions => _severityFilterOptions;

    internal RuntimeTimelineFilterItem? SelectedFilter => _filterOptions.FirstOrDefault(
        item => string.Equals(item.Key, _selectedCategory, StringComparison.Ordinal));

    internal RuntimeTimelineFilterItem? SelectedSeverityFilter => _severityFilterOptions.FirstOrDefault(
        item => string.Equals(item.Key, GetSeverityKey(_selectedSeverity), StringComparison.Ordinal));

    internal bool HasItems => Items.Count > 0;

    internal bool HasEvents => _events.Count > 0;

    internal string SummaryText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Debugger.TimelineCount",
            "최근 이벤트 {0}/200건",
            "Latest {0}/200 events"),
        Items.Count);

    internal bool SetCategory(string? category)
    {
        var normalized = string.IsNullOrWhiteSpace(category) ? string.Empty : category;
        if (!string.IsNullOrEmpty(normalized)
            && !_filterOptions.Any(item => string.Equals(item.Key, normalized, StringComparison.Ordinal)))
        {
            return false;
        }

        if (string.Equals(_selectedCategory, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        _selectedCategory = normalized;
        Rebuild();
        return true;
    }

    internal bool SetSeverity(string? severity)
    {
        var normalized = string.IsNullOrWhiteSpace(severity) ? null : severity;
        if (normalized is not null
            && !_severityFilterOptions.Any(item =>
                string.Equals(item.Key, normalized, StringComparison.Ordinal)))
        {
            return false;
        }

        SimulationLogSeverity? selectedSeverity = normalized is null
            ? null
            : Enum.Parse<SimulationLogSeverity>(normalized, ignoreCase: false);
        if (_selectedSeverity == selectedSeverity)
        {
            return false;
        }

        _selectedSeverity = selectedSeverity;
        Rebuild();
        return true;
    }

    internal void Add(SimulationEvent runtimeEvent)
    {
        ArgumentNullException.ThrowIfNull(runtimeEvent);
        string category = runtimeEvent.Category;
        bool categoriesChanged = false;
        if (!string.IsNullOrEmpty(category))
        {
            _categoryCounts[category] = _categoryCounts.GetValueOrDefault(category) + 1;
            if (_recentCategories.Count == 0 || _recentCategories[0] != category)
            {
                _recentCategories.Remove(category);
                _recentCategories.Insert(0, category);
                categoriesChanged = true;
            }
        }

        _events.Insert(0, runtimeEvent);
        if (_events.Count > RetentionLimit)
        {
            var removed = _events[^1];
            _events.RemoveRange(RetentionLimit, _events.Count - RetentionLimit);
            if (!string.IsNullOrEmpty(removed.Category) && --_categoryCounts[removed.Category] == 0)
            {
                _categoryCounts.Remove(removed.Category);
                _recentCategories.Remove(removed.Category);
                categoriesChanged = true;
            }
            if (MatchesFilter(removed)) Items.RemoveAt(Items.Count - 1);
        }

        if (categoriesChanged) RebuildFilterOptions();
        if (MatchesFilter(runtimeEvent)) Items.Insert(0, CreateItem(runtimeEvent));
        NotifyPresentationChanged();
    }

    internal void Clear()
    {
        _events.Clear();
        _categoryCounts.Clear();
        _recentCategories.Clear();
        _selectedCategory = string.Empty;
        _selectedSeverity = null;
        Items.Clear();
        RebuildFilterOptions();
        RebuildSeverityFilterOptions();
        NotifyPresentationChanged();
    }

    internal void RefreshLocalization() => Rebuild();

    private void Rebuild()
    {
        RebuildFilterOptions();
        RebuildSeverityFilterOptions();
        Items.Clear();
        foreach (SimulationEvent item in _events.Where(MatchesFilter))
        {
            Items.Add(CreateItem(item));
        }
        NotifyPresentationChanged();
    }

    private bool MatchesFilter(SimulationEvent item) =>
        (string.IsNullOrEmpty(_selectedCategory) || string.Equals(item.Category, _selectedCategory, StringComparison.Ordinal))
        && (_selectedSeverity is null || GetSeverity(item) == _selectedSeverity);

    private RuntimeTimelineItem CreateItem(SimulationEvent item)
    {
        // 메시지 본문의 시퀀스 · 스텝 · 장치 ID는 화면 이름으로 바꾸고(사용자 지시 2026-12-03), 엔진 원문은 도움말에 둔다.
        var message = _messageText(item, SimulationLogEntry.LocalizeMessage(item.Message));
        return new RuntimeTimelineItem(
            item.EventIndex,
            item.TickIndex,
            item.SimulationTime.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture),
            OpenVisionLanguageService.T($"Runtime.Category.{item.Category}", item.Category, item.Category),
            item.Code,
            message)
        {
            MessageTip = message == item.Message ? null : item.Message,
            CommandId = item.CommandId,
            TimeSeconds = item.SimulationTime.TotalSeconds,
            SourceText = _sourceText(item),
            Severity = GetSeverity(item)
        };
    }

    private static SimulationLogSeverity GetSeverity(SimulationEvent item) => item.Code == "SequenceFaulted" || item.Category == "Alarm"
        ? SimulationLogSeverity.Alarm : RuntimeObservabilityJournal.SeverityForEvent(item.Code, item.Category);

    private void RebuildFilterOptions()
    {
        var categoryKeys = new List<string> { string.Empty };
        categoryKeys.AddRange(_recentCategories);

        if (!string.IsNullOrEmpty(_selectedCategory) && !_categoryCounts.ContainsKey(_selectedCategory))
        {
            categoryKeys.Add(_selectedCategory);
        }

        _filterOptions = categoryKeys
            .Select(key => GetFilterItem(_filterOptions, key,
                string.IsNullOrEmpty(key)
                    ? OpenVisionLanguageService.T(
                        "Debugger.TimelineFilterAll",
                        "전체 이벤트",
                        "All events")
                    : OpenVisionLanguageService.T($"Runtime.Category.{key}", key, key)))
            .ToArray();
    }

    private void RebuildSeverityFilterOptions()
    {
        _severityFilterOptions = new[]
            {
                GetFilterItem(_severityFilterOptions,
                    string.Empty,
                    OpenVisionLanguageService.T(
                        "Debugger.TimelineSeverityFilterAll",
                        "전체 심각도",
                        "All severities"))
            }
            .Concat(Enum.GetValues<SimulationLogSeverity>().Select(severity =>
                GetFilterItem(_severityFilterOptions,
                    GetSeverityKey(severity),
                    OpenVisionLanguageService.T(
                        $"Runtime.{GetSeverityKey(severity)}",
                        GetSeverityKey(severity),
                        GetSeverityKey(severity)))))
            .ToArray();
    }

    private static string GetSeverityKey(SimulationLogSeverity? severity) => severity?.ToString() ?? string.Empty;

    private static RuntimeTimelineFilterItem GetFilterItem(IReadOnlyList<RuntimeTimelineFilterItem> options, string key, string displayText)
    {
        var item = options.FirstOrDefault(option => string.Equals(option.Key, key, StringComparison.Ordinal));
        if (item is null) return new RuntimeTimelineFilterItem(key, displayText);
        item.UpdateDisplayText(displayText);
        return item;
    }

    private void NotifyPresentationChanged()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(SummaryText));
    }
}
