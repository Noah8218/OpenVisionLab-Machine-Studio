using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>DisplayRevision은 이 상태일 때 화면 Rev(수정 번호)다. 되돌리기 · 다시 하기가 이 값으로 Rev를 돌린다(시안 undoRedo). 모르면 null.</summary>
internal sealed record LayoutAuthoringState(
    string DefinitionJson,
    IReadOnlyList<string> SelectedComponentIds,
    string? PrimaryComponentId,
    string? SequenceJson = null,
    string? StationsJson = null,
    KeyValuePair<string, string?>? UnitReceiveFrom = null, string? AutomaticRunJson = null,
    long? DisplayRevision = null);

internal sealed class LayoutEditHistory
{
    private const int Capacity = 100;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly List<LayoutEdit> _undo = new();
    private readonly List<LayoutEdit> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>지금까지 기록한 편집 수(용량 때문에 앞이 잘려도 줄지 않는다). 묶음 편집이 자기 기록 수를 세는 데 쓴다.</summary>
    public int RecordedCount { get; private set; }

    public LayoutAuthoringState Capture(
        MachineProjectDocument project,
        IEnumerable<string> selectedComponentIds,
        string? primaryComponentId,
        bool includeStations = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(selectedComponentIds);
        var document = new LayoutAuthoringDocument
        {
            ActiveLayoutId = project.Simulation.ActiveLayoutId,
            AutoTrigger = project.Simulation.AutoTrigger,
            Layouts = project.Layouts,
            Axes = project.Axes,
            Devices = project.Devices,
            Channels = project.Channels,
            MaterialFlow = project.MaterialFlow,
            Conditions = project.Conditions,
            UnitSettings = project.Stations.SelectMany(station => station.Units).ToDictionary(unit => unit.Id, unit => new MaterialUnitSettings(unit.SlotName, unit.RepeatCount, unit.Goal, unit.FixedProductX, unit.FixedProductY, unit.FixedJigEnabled, unit.FixedJigAxisId, unit.Name, unit.TableNgSlot))
        };
        return new LayoutAuthoringState(
            JsonSerializer.Serialize(document, JsonOptions),
            selectedComponentIds.ToArray(),
            primaryComponentId,
            CaptureSequences(project),
            // 유닛 추가처럼 스테이션 · 유닛 목록을 바꾸는 편집만 목록을 담는다. 담지 않으면(null) 복원은 목록을 건드리지 않는다.
            includeStations ? JsonSerializer.Serialize(project.Stations, JsonOptions) : null);
    }

    // 스냅샷의 스테이션 · 유닛 순서에 목록을 맞춘다. 같은 Id의 기존 객체는 재사용하고(참조를 쥔 화면 · 서비스가 그대로 유효), 스냅샷에 없는 것은 뺀다.
    private static void MatchStations(MachineProjectDocument project, string stationsJson)
    {
        var snapshot = JsonSerializer.Deserialize<List<MachineStationDefinition>>(stationsJson, JsonOptions)
            ?? throw new InvalidOperationException("Failed to restore station list.");
        var existingStations = new Dictionary<string, MachineStationDefinition>(StringComparer.Ordinal);
        var existingUnits = new Dictionary<string, MachineUnitDefinition>(StringComparer.Ordinal);
        foreach (var station in project.Stations)
        {
            existingStations.TryAdd(station.Id, station);
            foreach (var unit in station.Units) existingUnits.TryAdd(unit.Id, unit);
        }

        var stations = new List<MachineStationDefinition>(snapshot.Count);
        foreach (var saved in snapshot)
        {
            var station = existingStations.GetValueOrDefault(saved.Id) ?? saved;
            station.Name = saved.Name;
            station.LineBufferLinks = saved.LineBufferLinks;
            var units = saved.Units.Select(savedUnit => existingUnits.GetValueOrDefault(savedUnit.Id) ?? savedUnit).ToList();
            station.Units.Clear();
            station.Units.AddRange(units);
            stations.Add(station);
        }

        project.Stations.Clear();
        project.Stations.AddRange(stations);
    }

    public string CaptureSequences(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var document = new SequenceAuthoringDocument
        {
            Sequences = project.Sequences,
            UnitGeneration = project.Stations.SelectMany(station => station.Units).ToDictionary(unit => unit.Id, unit => unit.SequenceGeneration),
            UnitCycleDrafts = project.Stations.SelectMany(station => station.Units).Where(unit => unit.CycleDraft is not null)
                .ToDictionary(unit => unit.Id, unit => unit.CycleDraft!)
        };
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    internal static string CaptureAutomaticRun(MachineProjectDocument project) =>
        JsonSerializer.Serialize(project.Simulation.AutomaticRun, JsonOptions);

    public void Restore(MachineProjectDocument project, LayoutAuthoringState state)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(state);
        var document = JsonSerializer.Deserialize<LayoutAuthoringDocument>(
                state.DefinitionJson,
                JsonOptions)
            ?? throw new InvalidOperationException("Failed to restore layout authoring state.");
        project.Simulation.ActiveLayoutId = document.ActiveLayoutId;
        project.Simulation.AutoTrigger = document.AutoTrigger;
        project.Layouts = document.Layouts ?? new List<MachineLayoutDefinition>();
        project.Axes = document.Axes ?? new List<VirtualAxisDefinition>();
        project.Devices = document.Devices ?? new List<DeviceDefinition>();
        project.Channels = document.Channels ?? new List<ChannelDefinition>();
        if (document.MaterialFlow is not null) project.MaterialFlow = document.MaterialFlow;
        project.Conditions = document.Conditions;
        if (state.StationsJson is { } stationsJson) MatchStations(project, stationsJson);
        if (state.UnitReceiveFrom is { } receive &&
            project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == receive.Key) is { } receiver)
            receiver.ReceiveFromUnitId = receive.Value;
        foreach (var unit in project.Stations.SelectMany(station => station.Units))
        {
            if (document.UnitSettings?.GetValueOrDefault(unit.Id) is not { } settings) continue;
            unit.SlotName = settings.SlotName;
            unit.RepeatCount = settings.RepeatCount;
            unit.Goal = settings.Goal;
            unit.FixedProductX = settings.FixedProductX;
            unit.FixedProductY = settings.FixedProductY;
            unit.FixedJigEnabled = settings.FixedJigEnabled;
            unit.FixedJigAxisId = settings.FixedJigAxisId;
            if (settings.Name is not null) unit.Name = settings.Name;
            unit.TableNgSlot = settings.TableNgSlot;
        }

        if (state.AutomaticRunJson is { } automaticRun)
            project.Simulation.AutomaticRun = JsonSerializer.Deserialize<AutomaticRunDefinition>(automaticRun, JsonOptions);
        if (state.SequenceJson is not { } sequenceJson) return;
        var sequenceDocument = JsonSerializer.Deserialize<SequenceAuthoringDocument>(sequenceJson, JsonOptions)
            ?? throw new InvalidOperationException("Failed to restore sequence authoring state.");
        project.Sequences = sequenceDocument.Sequences ?? new List<SequenceDefinition>();
        foreach (var unit in project.Stations.SelectMany(station => station.Units))
        {
            if (sequenceDocument.UnitGeneration is { } generation && generation.TryGetValue(unit.Id, out var saved)) unit.SequenceGeneration = saved;
            unit.CycleDraft = sequenceDocument.UnitCycleDrafts?.GetValueOrDefault(unit.Id);
        }
    }

    public bool Record(LayoutAuthoringState before, LayoutAuthoringState after, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        bool sameSequences = string.Equals(before.SequenceJson, after.SequenceJson, StringComparison.Ordinal);
        if (sameSequences && string.Equals(before.DefinitionJson, after.DefinitionJson, StringComparison.Ordinal)
            && string.Equals(before.StationsJson, after.StationsJson, StringComparison.Ordinal)
            && Nullable.Equals(before.UnitReceiveFrom, after.UnitReceiveFrom)
            && string.Equals(before.AutomaticRunJson, after.AutomaticRunJson, StringComparison.Ordinal))
        {
            return false;
        }

        // 시퀀스가 그대로인 편집은 시퀀스 조각을 비워, 실행 취소 · 다시 실행이 그 사이 고친 스텝을 건드리지 않게 한다.
        if (sameSequences) (before, after) = (before with { SequenceJson = null }, after with { SequenceJson = null });
        _undo.Add(new LayoutEdit(before, after, name));
        RecordedCount++;
        if (_undo.Count > Capacity)
        {
            // ponytail: bounded full snapshots stay simple; use deltas only if real project sizes require them.
            _undo.RemoveAt(0);
        }
        _redo.Clear();
        return true;
    }

    /// <summary>마지막 count건을 되돌리기 한 건으로 합친다. 시퀀스 조각은 묶음 앞 · 뒤 값으로 바꾼다.</summary>
    public void CollapseLast(int count, string sequenceBefore, string sequenceAfter)
    {
        if (count < 2 || count > _undo.Count) return;
        var first = _undo[^count];
        var last = _undo[^1];
        // 묶음 중간 기록이 자동 실행 정의를 바꿨으면(새 레시피의 첫 유닛 시퀀스) 실행 취소가 묶음 앞 정의로, 다시 실행이 마지막 정의로 돌아가게 그 값을 잇는다.
        var edits = _undo.Skip(_undo.Count - count).ToList();
        var automaticRunBefore = edits.Select(edit => edit.Before.AutomaticRunJson).FirstOrDefault(json => json is not null);
        var automaticRunAfter = edits.Select(edit => edit.After.AutomaticRunJson).LastOrDefault(json => json is not null);
        _undo.RemoveRange(_undo.Count - count, count);
        // 첫 기록이 스테이션 · 유닛 목록을 담았으면(유닛 생성 + 장치 추가 묶음) 다시 실행이 목록까지 되살리도록 그 변경 후 목록을 이어 둔다.
        _undo.Add(new LayoutEdit(first.Before with { SequenceJson = sequenceBefore, AutomaticRunJson = automaticRunBefore },
            last.After with { SequenceJson = sequenceAfter, StationsJson = last.After.StationsJson ?? first.After.StationsJson, AutomaticRunJson = automaticRunAfter }));
    }

    /// <summary>실행 취소 스택 맨 위 기록(없으면 null). 연달아 누르기 묶기가 앞 기록이 그대로인지 확인하는 데 쓴다.</summary>
    internal object? LastEdit => _undo.Count > 0 ? _undo[^1] : null;

    /// <summary>마지막 두 건을 한 건으로 합친다(앞 기록의 변경 전 + 뒤 기록의 변경 후).</summary>
    internal void MergeLastTwo()
    {
        if (_undo.Count < 2) return;
        var first = _undo[^2];
        var last = _undo[^1];
        _undo.RemoveRange(_undo.Count - 2, 2);
        _undo.Add(new LayoutEdit(first.Before, last.After));
        RecordedCount--;
    }

    /// <summary>currentDisplayRevision은 되돌리기 직전 화면 Rev다. 다시 실행이 그 Rev로 돌아가도록 after에 담는다.</summary>
    public bool TryUndo(out LayoutAuthoringState? state, string? currentSequenceJson = null, long? currentDisplayRevision = null)
    {
        if (_undo.Count == 0)
        {
            state = null;
            return false;
        }

        var edit = Pop(_undo);
        // 편집 뒤 스텝을 고쳤다면 다시 실행이 그 값까지 되살리도록, 되돌리기 직전 시퀀스 조각을 after에 담는다.
        if (edit.After.SequenceJson is not null && currentSequenceJson is not null && edit.After.SequenceJson != currentSequenceJson)
        {
            edit = edit with { After = edit.After with { SequenceJson = currentSequenceJson } };
        }

        if (currentDisplayRevision is not null) edit = edit with { After = edit.After with { DisplayRevision = currentDisplayRevision } };
        _redo.Add(edit);
        LastNavigatedName = edit.Name;
        state = edit.Before;
        return true;
    }

    /// <summary>currentDisplayRevision은 다시 실행 직전 화면 Rev다. 다음 되돌리기가 그 Rev로 돌아가도록 before에 담는다.</summary>
    public bool TryRedo(out LayoutAuthoringState? state, long? currentDisplayRevision = null)
    {
        if (_redo.Count == 0)
        {
            state = null;
            return false;
        }

        var edit = Pop(_redo);
        if (currentDisplayRevision is not null) edit = edit with { Before = edit.Before with { DisplayRevision = currentDisplayRevision } };
        _undo.Add(edit);
        LastNavigatedName = edit.Name;
        state = edit.After;
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>되돌리기 · 다시 실행 기록 전체와 기록 수를 그대로 잡아 둔다(기록 항목은 바뀌지 않는 값이라 목록만 복사한다). 만들기가 실패하면 RestoreCheckpoint로 호출 전 그대로 되돌린다.</summary>
    internal object CaptureCheckpoint() => new Checkpoint(_undo.ToArray(), _redo.ToArray(), RecordedCount);

    internal void RestoreCheckpoint(object checkpoint)
    {
        var saved = (Checkpoint)checkpoint;
        _undo.Clear();
        _undo.AddRange(saved.Undo);
        _redo.Clear();
        _redo.AddRange(saved.Redo);
        RecordedCount = saved.RecordedCount;
    }

    private sealed record Checkpoint(LayoutEdit[] Undo, LayoutEdit[] Redo, int RecordedCount);

    private static LayoutEdit Pop(List<LayoutEdit> edits)
    {
        var index = edits.Count - 1;
        var edit = edits[index];
        edits.RemoveAt(index);
        return edit;
    }

    /// <summary>방금 실행 취소 · 다시 실행한 기록의 이름(이름 없는 기록이면 null).</summary>
    internal string? LastNavigatedName { get; private set; }

    private sealed record LayoutEdit(LayoutAuthoringState Before, LayoutAuthoringState After, string? Name = null);

    private sealed class LayoutAuthoringDocument
    {
        public string? ActiveLayoutId { get; init; }
        public bool? AutoTrigger { get; init; }
        public List<MachineLayoutDefinition>? Layouts { get; init; }
        public List<VirtualAxisDefinition>? Axes { get; init; }
        public List<DeviceDefinition>? Devices { get; init; }
        public List<ChannelDefinition>? Channels { get; init; }
        public MaterialFlowDefinition? MaterialFlow { get; init; }
        public List<CaptureConditionDefinition>? Conditions { get; init; }
        public Dictionary<string, MaterialUnitSettings>? UnitSettings { get; init; }
    }

    private sealed record MaterialUnitSettings(string SlotName, int RepeatCount, UnitProcessGoalDefinition? Goal = null, double? FixedProductX = null, double? FixedProductY = null, bool? FixedJigEnabled = null, string? FixedJigAxisId = null, string? Name = null, int? TableNgSlot = null);

    private sealed class SequenceAuthoringDocument
    {
        public List<SequenceDefinition>? Sequences { get; init; }
        public Dictionary<string, UnitSequenceGenerationDefinition?>? UnitGeneration { get; init; }
        public Dictionary<string, UnitCycleDraftDefinition>? UnitCycleDrafts { get; init; }
    }
}
