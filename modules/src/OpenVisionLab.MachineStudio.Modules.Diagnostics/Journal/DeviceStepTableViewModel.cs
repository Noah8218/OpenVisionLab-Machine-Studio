using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.History;
using System.Text.Json;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>범위 선택 상자의 항목.</summary>
public sealed record DeviceStepMatrixScopeOption(DeviceStepMatrixScope Scope, string DisplayText);

/// <summary>번호 버튼 또는 "·" 한 칸. IsTarget이면 Command(스텝 선택)가 켜진 번호 버튼이다.</summary>
public sealed class DeviceStepMatrixCellItem
{
    internal DeviceStepMatrixCellItem(DeviceStepMatrixCell cell, ICommand selectCommand, string toolTipText)
    {
        IsTarget = cell.IsTarget;
        Text = cell.IsTarget ? cell.StepNumber.ToString(CultureInfo.CurrentCulture) : "·";
        SelectCommand = selectCommand;
        ToolTipText = toolTipText;
        ColumnWidth = DeviceStepTableViewModel.ColumnWidthOf(cell.StepNumber);
        ButtonWidth = DeviceStepTableViewModel.ButtonWidthOf(cell.StepNumber);
    }

    public bool IsTarget { get; }
    public string Text { get; }
    public ICommand SelectCommand { get; }
    /// <summary>"장치(유닛) 이름 · 스텝 이름". 번호 버튼의 ToolTip.</summary>
    public string ToolTipText { get; }
    public double ColumnWidth { get; }
    public double ButtonWidth { get; }
}

/// <summary>머리 행의 번호 칸. 폭은 아래 행의 칸과 같은 규칙(ColumnWidthOf)이다.</summary>
public sealed record DeviceStepMatrixHeaderItem(string Text, double ColumnWidth);

/// <summary>장치 한 줄(이름 + 칸들).</summary>
public sealed record DeviceStepMatrixDeviceRowItem(string DeviceId, string Name, IReadOnlyList<DeviceStepMatrixCellItem> Cells)
{
    public bool IsHighlighted { get; init; }
    /// <summary>이름 아래 작은 글: 장비 목록과 같은 화면 태그(CV-01 · AX-01 등). 태그가 없는 부품은 빈 글이며 부품 ID는 보이지 않는다(미리보기 키로만 쓴다).</summary>
    public string Tag { get; init; } = string.Empty;
    public string PreviewKey => IdUsageService.DeviceKey(DeviceId);
}

/// <summary>유닛 한 블록(제목 + 유닛 행의 스텝 번호 버튼들 + 장치 줄들).</summary>
public sealed record DeviceStepMatrixUnitItem(string UnitId, string Name, IReadOnlyList<DeviceStepMatrixCellItem> StepCells, IReadOnlyList<DeviceStepMatrixDeviceRowItem> Devices);

public sealed record UnitStoredTimeRow(string UnitId, string Name, string TimeText, ICommand OpenCommand);

/// <summary>신호 표의 참조 스텝 단추 하나("유닛 이름 스텝 번호"). 누르면 그 스텝을 고른다.</summary>
public sealed record DeviceSignalStepRef(string Text, ICommand SelectCommand);

/// <summary>
/// 신호 표 한 줄(시안 r43SignalHtml: 태그 · 방향 · 시뮬레이션 현재 · 참조 스텝). Live는 라이브 I/O 표와 같은 신호 객체이며,
/// 시뮬레이션 값이 바뀌면 그 객체의 ValueText가 바뀐다. 같은 Id의 신호가 아직 없으면 null이고 화면은 "미기록"을 보인다.
/// </summary>
public sealed record DeviceSignalRowItem(string ChannelId, string Name, string Tag, string DirectionText,
    DigitalIoSignalItemViewModel? Live, IReadOnlyList<DeviceSignalStepRef> Steps)
{
    public bool HasLive => Live is not null;
    /// <summary>화면 글: 채널 키(예 "SEN-01.det")에서 장치 태그만(사용자 지시 2026-12-03, 내부 키 노출 금지). 전체 키는 도움말.</summary>
    public string DeviceTag => Tag.IndexOf('.') is var dot and > 0 ? Tag[..dot] : Tag;
    /// <summary>태그 칸 도움말: 전체 채널 태그(예 "SEN-01.det"). 장치에 묶이지 않아 태그가 없는 채널은 "원래 ID: …".</summary>
    public string? TagTip => Tag.Length > 0 ? Tag : ScreenNames.IdTip(ChannelId);
    internal bool Matches(string query) => query.Length == 0
        || $"{Tag} {ChannelId} {Name}".Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// 4단계 하단 패널 "장치 × 스텝" 탭(spec5:1629, 1차)의 표시용 상태. DeviceStepMatrixBuilder 결과를 화면용 줄·칸으로 바꾸고,
/// 안내문(GuideText, {0}=표에 나온 유닛 수)을 만든다. 번호 버튼은 SelectStep으로 StepSelected(유닛 Id, 스텝 번호)를 알리기만 하며
/// 실제 스텝 선택 연결은 구독하는 쪽(2차)이 한다.
/// 흐름: Apply(project) 또는 범위 변경 → 표를 다시 만든다. 범위가 Unit·Station인데 ScopeId가 비었거나 맞는 항목이 없으면 첫 유닛·스테이션을 쓴다.
/// 상태: 프로젝트 참조(읽기 전용), 범위, ScopeId. UI 스레드에서만 쓴다.
/// 연관: DeviceStepMatrixBuilder(계산), DeviceStepMatrixView(화면).
/// </summary>
public sealed class DeviceStepTableViewModel : DeviceStepMatrixViewModel
{
    private MachineProjectDocument? _project;
    private object _publishedRows = new();
    private DeviceStepMatrixScope _selectedScope = DeviceStepMatrixScope.AllLines;
    private string? _scopeId;
    private IReadOnlyList<DeviceStepMatrixUnitItem> _units = [];
    private int _columnCount;
    private IReadOnlyList<DeviceStepMatrixHeaderItem> _headerSteps = [];
    private DeviceStepMatrixTarget? _highlightedDevice;
    private MachineRunRecord? _archive;
    private bool _isStoredTimeSelected;
    private bool _isSignalsSelected;
    private IReadOnlyList<DeviceSignalRowItem> _signals = [];
    private string _signalQuery = string.Empty;
    private IReadOnlyList<UnitStoredTimeRow> _storedTimes = [];

    // 시안 표의 번호 칸 폭(두 자리 번호는 더 넓다. 시안 49.6·57.7 px = 43·50 DIP)과 단추 폭. 머리 행·유닛 행·장치 행이 모두 이 값을 써야 열이 어긋나지 않는다.
    internal static double ColumnWidthOf(int stepNumber) => stepNumber >= 10 ? 50 : 43;
    internal static double ButtonWidthOf(int stepNumber) => stepNumber >= 10 ? 26 : 20;

    public DeviceStepTableViewModel()
    {
        ShowStoredTimeCommand = new RelayCommand(_ => SetView(storedTime: true, signals: false));
        ShowMatrixCommand = new RelayCommand(_ => SetView(storedTime: false, signals: false));
        ShowSignalsCommand = new RelayCommand(_ => SetView(storedTime: false, signals: true));
        ScopeOptions =
        [
            new(DeviceStepMatrixScope.Unit, OpenVisionLanguageService.T("Diagnostics.DeviceStepMatrixScopeUnit")),
            new(DeviceStepMatrixScope.AllLines, OpenVisionLanguageService.T("Diagnostics.DeviceStepMatrixScopeAllLines")),
            new(DeviceStepMatrixScope.Station, OpenVisionLanguageService.T("Diagnostics.DeviceStepMatrixScopeStation"))
        ];
    }

    public RelayCommand ShowStoredTimeCommand { get; }
    public override ICommand ShowMatrixCommand { get; }
    /// <summary>시안 r43DockMode 'signals': 장치별 스텝 표 탭의 [신호] 보기.</summary>
    public RelayCommand ShowSignalsCommand { get; }
    public bool IsStoredTimeSelected => _isStoredTimeSelected;
    public bool IsSignalsSelected => _isSignalsSelected;
    public bool IsMatrixSelected => !IsStoredTimeSelected && !IsSignalsSelected;

    private void SetView(bool storedTime, bool signals)
    {
        if (_isStoredTimeSelected == storedTime && _isSignalsSelected == signals) return;
        _isStoredTimeSelected = storedTime;
        _isSignalsSelected = signals;
        if (signals) RebuildSignals();
        OnPropertyChanged(nameof(IsStoredTimeSelected));
        OnPropertyChanged(nameof(IsSignalsSelected));
        OnPropertyChanged(nameof(IsMatrixSelected));
    }

    public IReadOnlyList<DeviceSignalRowItem> Signals => _signals;
    public IReadOnlyList<DeviceSignalRowItem> VisibleSignals => _signals.Where(row => row.Matches(_signalQuery.Trim())).ToArray();
    public bool HasNoSignals => _signals.Count == 0;
    public string SignalQuery
    {
        get => _signalQuery;
        set
        {
            if (!SetProperty(ref _signalQuery, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(VisibleSignals));
            OnPropertyChanged(nameof(IsSignalQueryEmpty));
        }
    }
    public bool IsSignalQueryEmpty => _signalQuery.Length == 0;

    /// <summary>라이브 I/O 신호 구성이 바뀌었을 때 호출한다. 신호 보기가 보일 때만 다시 만든다(숨은 동안은 보기를 열 때 만든다).</summary>
    public override void RefreshSignals()
    {
        if (_isSignalsSelected) RebuildSignals();
    }

    private void RebuildSignals()
    {
        var project = _project;
        var publication = _publishedRows;
        if (project is null)
        {
            _signals = [];
        }
        else
        {
            var tags = DeviceDisplayTag.ForChannels(project);
            var signalNames = SequenceAuthoringTargetCatalog.SignalNames(project);
            // 규칙 이름이 겹치는 채널(예: 경광등 출력 3개가 모두 "경광등 · 출력")은 서로 구분되도록 저장된 채널 이름을 쓴다.
            var ambiguousNames = signalNames.GroupBy(pair => pair.Value, StringComparer.Ordinal).Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(pair => pair.Key)).ToHashSet(StringComparer.Ordinal);
            var channels = project.Channels.Where(channel => channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput)
                .ToDictionary(channel => channel.Id, StringComparer.Ordinal);
            // 시안 signalsOf는 장치 순서대로 신호를 나열한다. 장치에 묶이지 않은 채널은 뒤에 둔다.
            var ordered = project.Devices.SelectMany(device => device.ChannelIds).Where(channels.ContainsKey).Distinct(StringComparer.Ordinal)
                .Concat(channels.Keys.OrderBy(id => id, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal);
            var sequences = project.Sequences.Where(sequence => sequence.UnitId is not null).GroupBy(sequence => sequence.UnitId!, StringComparer.Ordinal)
                .Select(group => group.First()).ToArray();
            _signals = ordered.Select(id =>
            {
                var channel = channels[id];
                var refs = new List<DeviceSignalStepRef>();
                foreach (var sequence in sequences)
                {
                    var steps = sequence.Steps ?? [];
                    for (var index = 0; index < steps.Count; index++)
                    {
                        if (steps[index] is not { } step || step.TargetId != id && step.ExpectedTargetId != id) continue;
                        var unitId = sequence.UnitId!;
                        var number = index + 1;
                        var stepId = step.Id;
                        bool CanSelect() => ReferenceEquals(_publishedRows, publication) && ReferenceEquals(_project, project)
                            && sequence.Steps is { } current && number <= current.Count && current[number - 1]?.Id == stepId;
                        // 유닛 이름(없으면 시퀀스 이름 · "이름 없는 시퀀스", ScreenNames.UnitOrSequence). 유닛 ID는 보이지 않는다.
                        refs.Add(new DeviceSignalStepRef($"{ScreenNames.UnitOrSequence(project, unitId, sequence.Id)} {number}",
                            new RelayCommand(_ => { if (CanSelect()) SelectStep(unitId, number); }, _ => CanSelect())));
                    }
                }
                // 시안 signalsOf: 이름은 "장치 이름 · 채널 의미"(예 "도착 센서 · 감지"). 규칙이 없는 채널(역회전 · 로봇 이동 등)은 채널 화면 이름(ScreenNames.ChannelName:
                // 장치를 넣을 때 붙은 영어 뒤쪽 말은 현재 언어)을 쓴다.
                // 이름 없는 채널은 채널 ID 대신 묶인 장치 이름(ScreenNames.TryTarget), 그것도 없으면 "이름 없는 장치". 태그가 없는 채널은 태그 칸을 비운다.
                var name = (ambiguousNames.Contains(id) ? null : signalNames.GetValueOrDefault(id)) ?? RobotSignalDisplayName.TryGet(project, id)
                    ?? (string.IsNullOrWhiteSpace(channel.Name)
                        ? ScreenNames.TryTarget(project, id) ?? OpenVisionLanguageService.T("ScreenName.UnnamedDevice")
                        : ScreenNames.ChannelName(project, id));
                return new DeviceSignalRowItem(id, name, tags.GetValueOrDefault(id, string.Empty),
                    channel.Kind == ChannelKind.DigitalInput ? "in" : "out", LiveSignal?.Invoke(id), refs);
            }).ToArray();
        }
        OnPropertyChanged(nameof(Signals));
        OnPropertyChanged(nameof(VisibleSignals));
        OnPropertyChanged(nameof(HasNoSignals));
    }
    public IReadOnlyList<UnitStoredTimeRow> StoredTimes => _storedTimes;
    /// <summary>
    /// 저장 시각 보기의 기록 줄 "실행 #N · 시작 시각"(ScreenNames.RunAt). 실행 기록 ID(32자리 16진수)는 보이지 않는다.
    /// 번호는 <see cref="RunNumber"/>가 실행 기록 목록에서 찾고, 연결되지 않았거나 목록에 없으면 "실행 · 시작 시각"이다.
    /// </summary>
    public string StoredRunText => _archive is null ? OpenVisionLanguageService.T("Seq.StoredTime.NoRecord")
        : ScreenNames.RunAt(RunNumber?.Invoke(_archive.Id), _archive.StartedAtUtc);


    /// <summary>저장 시각 보기 기록 줄의 도움말: 원래 실행 기록 ID.</summary>
    public string? StoredRunTip => ScreenNames.IdTip(_archive?.Id);

    public override void ApplyArchive(MachineRunRecord? record)
    {
        _archive = record?.RecipeId == _project?.Id ? record : null;
        RebuildStoredTimes();
    }

    private void RebuildStoredTimes()
    {
        var record = _archive;
        var publication = _publishedRows;
        _storedTimes = _units.Select(unit =>
        {
            var ranges = record?.UnitEventRanges?.Where(range => range is not null && range.UnitId == unit.UnitId).Take(2).ToArray();
            var range = ranges is { Length: 1 } ? ranges[0] : null;
            var valid = range is { First: { } first, Last: { } last }
                && double.IsFinite(first.SimulationSeconds) && double.IsFinite(last.SimulationSeconds)
                && first.SimulationSeconds <= last.SimulationSeconds && first.Tick <= last.Tick
                && first.Scene.ValueKind == JsonValueKind.Object && last.Scene.ValueKind == JsonValueKind.Object;
            bool CanOpen() => valid && ReferenceEquals(_archive, record) && _project?.Id == record?.RecipeId && ReferenceEquals(_publishedRows, publication)
                && _units.Any(item => item.UnitId == unit.UnitId);
            var command = new RelayCommand(_ => { if (CanOpen()) UnitEventSelected?.Invoke(record!, range!); }, _ => CanOpen());
            var text = valid ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.StoredTime.Range"), range!.First.SimulationSeconds, range.Last.SimulationSeconds)
                : OpenVisionLanguageService.T("Seq.StoredTime.NoRecord");
            return new UnitStoredTimeRow(unit.UnitId, unit.Name, text, command);
        }).ToArray();
        OnPropertyChanged(nameof(StoredTimes));
        OnPropertyChanged(nameof(StoredRunText));
        OnPropertyChanged(nameof(StoredRunTip));
    }

    public IReadOnlyList<DeviceStepMatrixScopeOption> ScopeOptions { get; }

    public DeviceStepMatrixScope SelectedScope
    {
        get => _selectedScope;
        set { if (SetProperty(ref _selectedScope, value)) Rebuild(); }
    }

    /// <summary>범위가 Unit이면 유닛 Id, Station이면 스테이션 Id. AllLines에서는 쓰지 않는다.</summary>
    public string? ScopeId
    {
        get => _scopeId;
        set { if (SetProperty(ref _scopeId, value)) Rebuild(); }
    }

    public IReadOnlyList<DeviceStepMatrixUnitItem> Units => _units;
    public int ColumnCount => _columnCount;
    public IReadOnlyList<DeviceStepMatrixHeaderItem> HeaderSteps => _headerSteps;
    public bool HasUnits => _units.Count > 0;
    public bool IsEmpty => _units.Count == 0;
    public string GuideText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Diagnostics.DeviceStepMatrixGuide"), _units.Count);

    public override void Apply(MachineProjectDocument? project)
    {
        if (!ReferenceEquals(_project, project)) _highlightedDevice = null;
        _project = project;
        Rebuild();
    }

    internal override void RevealDevice(DeviceStepMatrixTarget target)
    {
        _highlightedDevice = target;
        if (SelectedScope == DeviceStepMatrixScope.Unit && ScopeId == target.UnitId) Rebuild();
        else SetScope(DeviceStepMatrixScope.Unit, target.UnitId);
    }

    /// <summary>범위와 ScopeId를 한 번에 바꾸고 표를 한 번만 다시 만든다(상단 범위 막대 선택을 따라갈 때 쓴다).</summary>
    public override void SetScope(DeviceStepMatrixScope scope, string? scopeId)
    {
        var changed = _selectedScope != scope || _scopeId != scopeId;
        _selectedScope = scope;
        _scopeId = scopeId;
        if (!changed) return;
        OnPropertyChanged(nameof(SelectedScope));
        OnPropertyChanged(nameof(ScopeId));
        Rebuild();
    }

    /// <summary>번호 버튼 동작. 스텝 선택 연결은 StepSelected 구독자가 한다.</summary>
    public void SelectStep(string unitId, int stepNumber) => StepSelected?.Invoke(unitId, stepNumber);

    private void Rebuild()
    {
        var publication = new object();
        _publishedRows = publication;
        var project = _project;
        var matrix = project is null ? DeviceStepMatrix.Empty
            : DeviceStepMatrixBuilder.Build(project, _selectedScope, EffectiveScopeId(project));
        _columnCount = matrix.ColumnCount;
        _headerSteps = Enumerable.Range(1, _columnCount)
            .Select(n => new DeviceStepMatrixHeaderItem(n.ToString(CultureInfo.CurrentCulture), ColumnWidthOf(n))).ToArray();
        // 장치 줄 아래 작은 글은 부품 ID 대신 장비 목록과 같은 화면 태그(CV-01 · AX-01 · FD-01, 없으면 빈 글)다.
        var layoutTags = project is null ? new Dictionary<string, string>()
            : DeviceDisplayTag.ForLayout(project, ScreenNames.ActiveLayout(project));
        _units = matrix.Units.Select(unit =>
        {
            // 스텝 이름은 표 계산 결과에 없어 시퀀스(유닛 Id가 같은 첫 시퀀스, DeviceStepMatrixBuilder와 같은 규칙)에서 찾는다.
            var sequence = project?.Sequences.FirstOrDefault(item => item.UnitId == unit.UnitId);
            var steps = sequence?.Steps;
            // 번호 단추 도움말의 스텝 글은 ScreenNames.Step과 같은 "#03 이름"(번호는 시퀀스 안 위치)이고, 이름이 없으면 "#03"만 보인다. 스텝 ID는 쓰지 않는다.
            string StepName(int number) => steps is not null && number >= 1 && number <= steps.Count
                ? "#" + number.ToString("00", CultureInfo.InvariantCulture)
                    + (steps[number - 1] is { Name: { } name } && !string.IsNullOrWhiteSpace(name) ? " " + name : string.Empty)
                : string.Empty;
            RelayCommand SelectPublishedStep(int number, bool isTarget)
            {
                var stepId = steps is not null && number >= 1 && number <= steps.Count ? steps[number - 1].Id : null;
                bool CanSelect() => isTarget && sequence is not null && stepId is not null && ReferenceEquals(_publishedRows, publication)
                    && ReferenceEquals(_project, project)
                    && ReferenceEquals(project?.Sequences.FirstOrDefault(item => item.UnitId == unit.UnitId), sequence)
                    && number <= sequence.Steps.Count && sequence.Steps[number - 1].Id == stepId;
                return new RelayCommand(_ => { if (CanSelect()) SelectStep(unit.UnitId, number); }, _ => CanSelect());
            }

            return new DeviceStepMatrixUnitItem(
                unit.UnitId, unit.Name,
                unit.StepNumbers.Select(n => new DeviceStepMatrixCellItem(new DeviceStepMatrixCell(n, true),
                    SelectPublishedStep(n, true), $"{unit.Name} · {StepName(n)}")).ToArray(),
                unit.Devices.Select(device =>
                {
                    var rowName = DeviceRowName(project!, device);
                    return new DeviceStepMatrixDeviceRowItem(device.DeviceId, rowName,
                        device.Cells.Select(cell => new DeviceStepMatrixCellItem(cell, SelectPublishedStep(cell.StepNumber, cell.IsTarget),
                            $"{rowName} · {StepName(cell.StepNumber)}")).ToArray())
                    {
                        IsHighlighted = _highlightedDevice is { } target
                            && target.UnitId == unit.UnitId && target.DeviceId == device.DeviceId,
                        Tag = layoutTags.GetValueOrDefault(device.DeviceId, string.Empty)
                    };
                }).ToArray());
        }).ToArray();
        OnPropertyChanged(nameof(Units));
        OnPropertyChanged(nameof(HeaderSteps));
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(HasUnits));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(GuideText));
        if (_archive?.RecipeId != _project?.Id) _archive = null;
        RebuildStoredTimes();
        RefreshSignals();
    }

    // 장치 줄은 배치 부품 한 개다. 이름은 장비 목록 · 장면과 같은 부품 이름이고(장비 배치에서 바꾼 이름), 부품 이름이 비면
    // 묶인 장치 · 축의 화면 이름(ScreenNames 규칙), 그것도 없으면 "이름 없는 장치". 부품 ID는 화면 글에 쓰지 않는다.
    private static string DeviceRowName(MachineProjectDocument project, DeviceStepMatrixDeviceRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.Name)) return row.Name;
        string? bindingId = ScreenNames.ActiveLayout(project)?.Components
            .FirstOrDefault(component => string.Equals(component.Id, row.DeviceId, StringComparison.Ordinal))?.BehaviorBindingId;
        if (!string.IsNullOrEmpty(bindingId))
        {
            if (project.Devices.Any(device => device.Id == bindingId)) return ScreenNames.DeviceName(project, bindingId);
            if (ScreenNames.AxisName(project, bindingId) is { Length: > 0 } axisName) return axisName;
        }
        return OpenVisionLanguageService.T("ScreenName.UnnamedDevice");
    }

    private string? EffectiveScopeId(MachineProjectDocument project)
    {
        if (_selectedScope == DeviceStepMatrixScope.AllLines) return null;
        var valid = _selectedScope == DeviceStepMatrixScope.Unit
            ? project.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == _scopeId)
            : project.Stations.Any(station => station.Id == _scopeId);
        if (valid) return _scopeId;
        return _selectedScope == DeviceStepMatrixScope.Unit
            ? project.Stations.SelectMany(station => station.Units).FirstOrDefault()?.Id
            : project.Stations.FirstOrDefault()?.Id;
    }
}
