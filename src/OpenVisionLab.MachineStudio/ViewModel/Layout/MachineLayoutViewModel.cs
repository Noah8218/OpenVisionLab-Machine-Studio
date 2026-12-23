using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum LayoutSelectionAlignment
{
    Left,
    HorizontalCenter,
    Right,
    Top,
    VerticalCenter,
    Bottom,
    HorizontalSpacing,
    VerticalSpacing,
    SensorFlow,
    RelativePosition
}

public enum LayoutLayerOrder
{
    SendToBack,
    SendBackward,
    BringForward,
    BringToFront
}

public enum LayoutSelectionMode
{
    Replace,
    Add,
    Toggle
}

public enum LayoutTransformHandle
{
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft,
    Rotation
}

public sealed record EquipmentUnitOverviewItem(
    string UnitId,
    string UnitName,
    string StationId,
    string StationName,
    int ComponentCount,
    int ActionCount,
    string CountText);

public sealed record EquipmentOutlinePartItem(LayoutItem Item, string KindText) : INotifyPropertyChanged
{
    private string _kindSummary = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsPlacementLocked { get; init; }
    internal string? ExampleId { get; init; }
    private string Label => ExampleId is null ? Item.CurrentName :
        OpenVisionLanguageService.DefaultLabel($"Example.Part.{ExampleId}.{Item.Id}", Item.CurrentName);
    public string DisplayName => IsPlacementLocked ? Label + " · " + OpenVisionLanguageService.T("Layout.Lock.Mark")
        : Item.Component?.Kind == LayoutComponentKind.Workpiece
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutlineProductModelName"), Label)
        : Label;
    public string Symbol { get; init; } = "□";
    public bool IsHeightMapCamera { get; init; }
    public string ChannelCode { get; init; } = string.Empty;
    // 시안 목록 줄의 장치 꼬리표(CV-01 · CAM-01 · AX-01 · EX-01, DeviceDisplayTag.ForLayout). 꼬리표가 없는 종류는 빈 글이다(부품 ID는 보이지 않는다).
    public string DisplayTag { get; init; } = string.Empty;
    public string Icon { get; init; } = "studio.table";
    // 시안 목록 줄 오른쪽 요약. 종류별 문구는 목록을 다시 만들 때 KindSummary에 채운다(컨베이어 · 센서 · 축 · 카메라 · 실린더 · 투입/배출 위치). 나머지는 위치 X(+ 채널 코드가 있으면 함께).
    public string KindSummary { get => _kindSummary; init => _kindSummary = value; }
    public string SummaryText => KindSummary.Length > 0 ? KindSummary
        : string.Format(CultureInfo.InvariantCulture, "X {0:0.##}", Item.CurrentX) + (ChannelCode.Length > 0 ? " · " + ChannelCode : string.Empty);
    // 목록 줄 보조 줄(TC-4b, 시안 목록 줄 "CY-01 · 전진 0.25 s"): 화면 태그 · 요약. 태그가 없는 종류는 요약만.
    public string RowSubtitle => DisplayTag.Length > 0 ? DisplayTag + " · " + SummaryText : SummaryText;
    // 시안 인라인 폼 "하드웨어 종류" 칸: "{종류 이름} · {분야}"(예: 투입 위치 · 이송). 분야는 종류 칩과 같은 분류이고, 분류가 없는 제품은 종류 이름만.
    // 시안은 같은 동작 클래스에 종류가 여럿인 장치(컨베이어)를 이름만 담은 셀렉트로 보이고, 하나뿐인 종류만 "이름 · 분야" 읽기 전용 칸으로 보인다.
    public string KindWithFieldText => Item.Component is { Kind: not LayoutComponentKind.Conveyor } part && EquipmentOutlineKindChip.FieldLabelOf(part.Kind) is { } field ? KindText + " · " + field : KindText;
    // 접근 이름 둘째 마디: 화면 태그 / 종류. 부품 ID는 행 단추의 AutomationId에만 둔다(사용자 지시 2026-12-03).
    public string DetailText => DisplayTag.Length > 0 ? $"{DisplayTag} / {KindText}" : KindText;
    public string AutomationName => $"{Label} / {DetailText}";
    // 시안 툴팁: {이름} · {요약}. 배출 위치 줄만 장치 번호 풀이(spec5 R5ZM3)를 덧붙인다. AutomationProperties.Name은 AutomationName 그대로.
    public string ToolTipText => (Item.Component?.Kind == LayoutComponentKind.ExitPosition
        ? Label + " · " + SummaryText + "\n" + OpenVisionLanguageService.T("R5ZM3.ExitIdTip")
        : Label + " · " + SummaryText)
        + (IsGrouped ? " · " + OpenVisionLanguageService.T("Layout.GroupRowTooltipTail", "Alt+클릭: 한 장치", "Alt+click: one device") : string.Empty);
    // 배치 그룹 멤버면 툴팁 끝에 Alt+클릭 안내를 붙인다. 목록을 다시 만들 때 정한다.
    public bool IsGrouped { get; init; }
    public string SelectionAutomationName => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineSelectPart"), DisplayTag.Length > 0 ? $"{DisplayName} · {DisplayTag}" : DisplayName);

    internal void UpdateKindSummary(string summary)
    {
        if (_kindSummary == summary && summary.Length > 0) return;
        _kindSummary = summary;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SummaryText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowSubtitle)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTipText)));
    }

    // 시안 v24 E07: 목록 3수준(유닛 머리 → 장치 / 장착 부모 → 장착 장치). 축 등에 장착된 장치는 한 단계 들여 쓴다.
    // 부모가 필터 · 검색으로 목록에서 빠지면 행 위에 "〈부모〉에 장착" 경로 줄(흐림)을 붙인다. 목록을 다시 만들 때 정한다.
    private int _depth;
    private string _mountPathText = string.Empty;
    public int Depth => _depth;
    public string MountPathText => _mountPathText;
    public bool HasMountPath => _mountPathText.Length > 0;

    internal void SetTreePosition(int depth, string mountPathText)
    {
        if (_depth != depth) { _depth = depth; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Depth))); }
        if (_mountPathText != mountPathText)
        {
            _mountPathText = mountPathText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MountPathText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMountPath)));
        }
    }
}

/// <summary>
/// 역할: 왼쪽 목록 종류 칩 한 개(전체 · 센서 · 축 · 실린더 · 비전 · 이송)의 이름 · 개수 · 선택 상태를 가진다.
/// 흐름: 칩을 누르면 IsSelected 쓰기가 소유 뷰모델의 EquipmentOutlineKindFilter를 바꾸고, 목록을 다시 만들 때 개수가 갱신된다.
/// 상태: 칩 6개는 뷰모델 생성 때 한 번 만들고 개수만 바뀐다. 분류는 장치 추가 창 분류(DeviceCardCatalog)와 같다: 축=LinearStage·RotaryStage, 센서=DigitalSensor·DigitalIo, 실린더=PneumaticCylinder, 비전=Camera, 이송=Conveyor·FeedPosition·ExitPosition.
/// 연관 클래스: MachineLayoutViewModel(소유자 · 필터 · 개수 계산).
/// </summary>
public sealed class EquipmentOutlineKindChip : ViewModelBase
{
    public const string AllKey = "all";
    private int _count;

    private EquipmentOutlineKindChip(string key, string korean)
    {
        Key = key;
        _korean = korean;
    }

    private readonly string _korean;
    internal MachineLayoutViewModel? Owner { get; set; }
    public string Key { get; }
    public int Count => _count;
    public string LabelText => OpenVisionLanguageService.Tr(_korean);
    public string Text => $"{OpenVisionLanguageService.Tr(_korean)} {_count}";
    public bool IsSelected
    {
        get => Owner?.EquipmentOutlineKindFilter == Key;
        set { if (value && Owner is not null) Owner.EquipmentOutlineKindFilter = Key; }
    }

    internal static EquipmentOutlineKindChip[] CreateAll() => new[]
    {
        new EquipmentOutlineKindChip(AllKey, "전체"), new EquipmentOutlineKindChip("sensor", "센서"), new EquipmentOutlineKindChip("axis", "축"),
        new EquipmentOutlineKindChip("cylinder", "실린더"), new EquipmentOutlineKindChip("vision", "비전"), new EquipmentOutlineKindChip("transfer", "이송")
    };

    // 시안 칩 규칙: 디지털 I/O(경광등 등 표시·출력)는 칩이 없어 이송, 로봇은 축.
    internal static string? KeyOf(LayoutComponentKind kind) => kind switch
    {
        LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage or LayoutComponentKind.Robot => "axis",
        LayoutComponentKind.DigitalSensor => "sensor",
        LayoutComponentKind.PneumaticCylinder => "cylinder",
        LayoutComponentKind.Camera => "vision",
        LayoutComponentKind.Conveyor or LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition or LayoutComponentKind.DigitalIo => "transfer",
        _ => null
    };

    internal static string? FieldLabelOf(LayoutComponentKind kind) => CreateAll().FirstOrDefault(chip => chip.Key == KeyOf(kind))?.LabelText;

    internal void SetCount(int count)
    {
        if (_count == count) return;
        _count = count;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(Text));
    }

    internal void RaiseSelected() => OnPropertyChanged(nameof(IsSelected));
}

public sealed record EquipmentOutlineUnitItem(
    string? UnitId,
    string Name,
    string? StationName,
    int StationComponentCount,
    bool ShowStationHeader,
    int ComponentCount,
    bool IsActive,
    bool ShowUnitId,
    IReadOnlyList<EquipmentOutlinePartItem> Parts)
{
    public string? StationId { get; init; }
    public int ActionCount { get; init; }
    public string DetailText => UnitId is null ? string.Empty : string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineUnitDetail"), UnitId, ComponentCount, ActionCount);
    public bool CanOpenUnit => UnitId is not null;
    public string DisplayName => UnitId is not null && ShowUnitId ? $"{Name} / {UnitId}" : Name;
    public string AutomationItemStatus => IsActive
        ? OpenVisionLanguageService.T("Equipment.OutlineUnitActiveStatus", "현재 유닛", "Current unit")
        : string.Empty;
    public string AutomationName => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineUnitAutomationName", "{0} / 장치 수: {1}", "{0} / component count: {1}"),
        DisplayName, ComponentCount);
    public string RemoveAutomationName => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineRemoveUnitAutomationName", "{0} 유닛 삭제", "Delete unit {0}"),
        DisplayName);
}

public sealed record EquipmentOutlineStationItem(string Id, string Name, bool IsActive, IReadOnlyList<EquipmentOutlineUnitItem> Units)
{
    public string AutomationName => $"{Name} / {Id}";
}

public sealed class EquipmentOutlineDeviceGroup(string? unitId, string title, bool showHeader, IReadOnlyList<EquipmentOutlinePartItem> parts) : ViewModelBase
{
    private bool _isExpanded = true;
    private IReadOnlyList<EquipmentOutlinePartItem> _parts = [];
    public string? UnitId { get; } = unitId;
    // 시안 v24 E08: 유닛 머리는 코드 없이 이름 · 개수만 보인다. 유닛 꼬리표(U-01)가 붙은 원래 글은 도움말(HeaderToolTip)로.
    public string Title { get; } = title;
    public string HeaderToolTip { get; init; } = title;
    public bool ShowHeader { get; } = showHeader;
    internal IReadOnlyList<EquipmentOutlinePartItem> MatchedParts { get; } = parts;
    public IReadOnlyList<EquipmentOutlinePartItem> Parts { get => _parts; internal set => SetProperty(ref _parts, value); }
    public string CountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutlineGroupCount"), MatchedParts.Count);
    // 시안 v24 E08: 머리에는 옅은 숫자만(“12”). 단위가 붙은 글(CountText)은 자동화 · 도움말용.
    public int Count => MatchedParts.Count;
    public bool IsExpanded { get => _isExpanded; internal set => SetProperty(ref _isExpanded, value); }
}

public sealed class MachineLayoutViewModel : ViewModelBase, IDisposable
{
    internal LayoutEditHistory EditHistory { get; } = new();

    private const int EquipmentOutlinePageSize = 40;
    // A recipe load replaces every item. Publish only the complete scene to the viewport and device list.
    private sealed class LayoutItems : ObservableCollection<LayoutItem>
    {
        public void ReplaceAll(List<LayoutItem> items)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var item in items) Items.Add(item);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    private readonly LayoutItems _items = new();
    private readonly HashSet<LayoutItem> _itemMembership = new();
    private readonly List<LayoutItem> _selectionOrder = new();
    private readonly RelayCommand _clearLibrarySearchCommand;
    private readonly RelayCommand _clearEquipmentOutlineSearchCommand;
    private readonly RelayCommand _showMoreEquipmentOutlineCommand;
    private readonly RelayCommand _showAllEquipmentOutlineCommand;
    private readonly Func<bool>? _resolvePendingPlacementDraft;
    private LayoutItem? _selectedItem;
    private LayoutItem? _inspectorItem;
    private LayoutComponentEditorViewModel? _selectedComponentEditor;
    private Machine.Core.Projects.MachineProjectDocument? _project;
    private MachineLayoutDefinition? _definition;
    private string? _activeUnitId;
    private string _librarySearchText = string.Empty;
    private string _equipmentOutlineSearchText = string.Empty;
    private int _equipmentOutlineVisibleLimit = EquipmentOutlinePageSize;
    private int _equipmentOutlineVisibleDeviceCount;
    private int _equipmentOutlineMatchedDeviceCount;
    private int _equipmentOutlineMatchCount;
    private bool _isEditable = true;
    private readonly HashSet<string> _placementLocks = new(StringComparer.Ordinal);
    private int _connectionFilter;
    private bool _isObliqueView = true;
    private bool _is3DFallback;
    private bool _isScene3DLabelsVisible = true;
    private bool _isScene3DIoTagsVisible;
    private bool _isSceneLegendVisible;
    private bool _isEquipmentHintHidden;
    private bool _isPlacementMoveTool = true;
    private bool _isUpdatingSelection;
    private bool _isUpdatingDefinition;
    private bool _disposed;
    private IReadOnlyList<EquipmentUnitOverviewItem> _unitOverviewItems = Array.Empty<EquipmentUnitOverviewItem>();
    private IReadOnlyList<EquipmentOutlineUnitItem> _equipmentOutlineUnits = Array.Empty<EquipmentOutlineUnitItem>();
    private string? _activeStationId;
    private IReadOnlyList<EquipmentOutlineStationItem> _equipmentOutlineStations = Array.Empty<EquipmentOutlineStationItem>();
    private IReadOnlyList<EquipmentOutlinePartItem> _equipmentOutlineProducts = Array.Empty<EquipmentOutlinePartItem>();
    private IReadOnlyList<EquipmentOutlinePartItem> _equipmentOutlineDevices = Array.Empty<EquipmentOutlinePartItem>();
    private readonly HashSet<string> _collapsedOutlineUnits = new(StringComparer.Ordinal);
    private IReadOnlyList<EquipmentOutlineDeviceGroup> _equipmentOutlineDeviceGroups = [];
    private IReadOnlyList<KeyValuePair<string, string>> _equipmentOutlineUnitChoices = Array.Empty<KeyValuePair<string, string>>();
    private string _equipmentOutlineUnitFilterId = string.Empty;
    private string _equipmentOutlineKindFilter = EquipmentOutlineKindChip.AllKey;
    private readonly EquipmentOutlineKindChip[] _equipmentOutlineKindChips = EquipmentOutlineKindChip.CreateAll();
    private readonly LayoutSelectionEditingWorkflow _selectionEditingWorkflow = new();

    private static readonly int[] SnapSteps = StudioUiPreferences.AllowedSnapSteps;
    private readonly StudioUiPreferenceStore _uiPreferences;
    private int _snapStepIndex;
    private bool _isConveyorSnapEnabled;
    private bool? _lineAlignmentFrom3D;
    private bool _isLineMapOpen;
    private LineAlignmentPreview? _linePreview;

    // preferences: 테스트가 사용자 PC 설정 폴더를 건드리지 않게 경로를 바꾸는 자리. 없으면 설정 폴더 규칙대로 쓴다.
    public MachineLayoutViewModel(Func<bool>? resolvePendingPlacementDraft = null, StudioUiPreferenceStore? preferences = null)
    {
        _resolvePendingPlacementDraft = resolvePendingPlacementDraft;
        _uiPreferences = preferences ?? StudioUiPreferenceStore.CreateDefault();
        var saved = _uiPreferences.Read();
        _snapStepIndex = Math.Max(0, Array.IndexOf(SnapSteps, saved.SnapStep));
        _isEquipmentHintHidden = saved.EquipmentHintHidden;
        ViewOptions = new SceneViewOptionsViewModel(this, _uiPreferences);
        _selectionEditingWorkflow.SensorResolver = ResolveSensorDefinition;
        _selectionEditingWorkflow.CameraResolver = ResolveCameraDefinition;
        DefinitionChanged += (_, _) =>
        {
            EditRevision++;
            OnPropertyChanged(nameof(SceneGuides));
            if (_connectionFilter != 0) RefreshEquipmentOutline();
            if (IsNudgeInProgress) PreviewSelectedConveyor();
            else LinePreview = null;
        };
        foreach (var chip in _equipmentOutlineKindChips) chip.Owner = this;
        _clearLibrarySearchCommand = new RelayCommand(
            _ => LibrarySearchText = string.Empty,
            _ => _librarySearchText.Length > 0);
        _clearEquipmentOutlineSearchCommand = new RelayCommand(
            _ => EquipmentOutlineSearchText = string.Empty,
            _ => _equipmentOutlineSearchText.Length > 0);
        SelectAllCommand = new RelayCommand(_ => SelectAllDevices());
        SelectMatchesCommand = new RelayCommand(_ => SelectMatches(), _ => !_disposed && _equipmentOutlineMatchedDeviceCount > 0);
        TogglePlacementLockCommand = new RelayCommand(_ => TogglePlacementLock(), _ => CanToggleLock);
        ToggleSceneViewCommand = new RelayCommand(_ => IsObliqueView = !IsObliqueView);
        ToggleLineMapCommand = new RelayCommand(_ => IsLineMapOpen = !IsLineMapOpen, _ => !_disposed && (IsLineMapOpen || Items.Count > 0));
        ToggleLineAlignmentCommand = new RelayCommand(_ => ToggleLineAlignment(), _ => !_disposed && IsEditable && Definition is not null);
        ClearSelectionCommand = new RelayCommand(_ => SelectedItem = null, _ => HasSelection);
        ShowObliqueViewCommand = new RelayCommand(_ => IsObliqueView = true);
        ShowTopViewCommand = new RelayCommand(_ => IsObliqueView = false);
        ShowScene3DPreviewCommand = new RelayCommand(_ => { SetFallback(false); IsObliqueView = true; });
        ShowScene3DFallbackCommand = new RelayCommand(_ => SetFallback(true));
        // 3D 클릭: 그룹 장치는 그룹 전체, Alt = 그 장치 하나, Ctrl = 선택에 넣기 · 빼기, 빈 곳 = 해제(Ctrl이면 그대로).
        SelectScenePickCommand = new RelayCommand(parameter =>
        {
            if (parameter is not View.Scene.MachineScene3DViewport.Scene3DPick pick) return;
            var previous = SelectedItem;
            if (pick.Item is null) { if (!pick.Toggle) SelectedItem = null; }
            else ApplySceneItemSelection(() =>
            {
                if (pick.Toggle) ExtendSelection(pick.Item, true, pick.SingleDevice);
                else Select(pick.Item.Id, pick.SingleDevice);
            });
            if (!pick.Toggle && !pick.SingleDevice && (ReferenceEquals(pick.Item, SelectedItem) || !ReferenceEquals(previous, SelectedItem)))
                ScenePickCompleted?.Invoke(pick.Item?.Component);
        });
        SelectSceneItemCommand = new RelayCommand(parameter =>
        {
            if (parameter is LayoutItem item && _items.Contains(item))
                ApplySceneItemSelection(() => SelectedItem = item);
        }, parameter => parameter is LayoutItem item && _items.Contains(item));
        SelectEquipmentOutlinePartCommand = new RelayCommand(parameter =>
        {
            if (parameter is not LayoutItem item) return;
            // 시안 v24 E16(V07 잠금 해제 2026-12-04): 목록 행을 누르면 그룹에 든 장치도 그 장치 하나만 고른다(바로 옆 [속성] 열이 그 장치를 보인다).
            // 그룹 전체 선택은 장면 누르기 · 행 메뉴 [유닛 전체 선택]이 그대로 맡는다.
            SelectFromOutline(item, singleDevice: true);
            if (SelectedItems.Count == 1 && ReferenceEquals(SelectedItem, item)) ShowOutlinePartUnit(item);
        });
        ToggleEquipmentOutlinePartCommand = new RelayCommand(parameter =>
        {
            if (parameter is not LayoutItem item) return;
            var wasSelected = item.IsSelected;
            ExtendSelection(item, toggle: true);
            if (item.IsSelected != wasSelected) ShowOutlinePartUnit(item);
        });
        _showMoreEquipmentOutlineCommand = new RelayCommand(_ =>
        {
            if (!CanShowMoreEquipmentOutline) return;
            _equipmentOutlineVisibleLimit += Math.Min(EquipmentOutlinePageSize, _equipmentOutlineMatchedDeviceCount - _equipmentOutlineVisibleLimit);
            RefreshOutlineGroupExpansion();
        }, _ => EquipmentOutlineHasMore);
        _showAllEquipmentOutlineCommand = new RelayCommand(_ =>
        {
            if (!CanShowMoreEquipmentOutline) return;
            _equipmentOutlineVisibleLimit = int.MaxValue;
            RefreshOutlineGroupExpansion();
        }, _ => EquipmentOutlineHasMore);
        ToggleOutlineUnitGroupCommand = new RelayCommand(parameter =>
        {
            if (parameter is not string id || !_unitOverviewItems.Any(unit => unit.UnitId == id)) return;
            if (!_collapsedOutlineUnits.Add(id)) _collapsedOutlineUnits.Remove(id);
            RefreshOutlineGroupExpansion();
        });
        ToggleAllOutlineUnitGroupsCommand = new RelayCommand(_ =>
        {
            if (!HasMultipleOutlineUnits) return;
            if (AreAllOutlineGroupsCollapsed) _collapsedOutlineUnits.Clear();
            else _collapsedOutlineUnits.UnionWith(_unitOverviewItems.Select(unit => unit.UnitId));
            RefreshOutlineGroupExpansion();
        });
    }

    public ObservableCollection<LayoutItem> Items => _items;
    // 시안 장치 목록은 프로젝트 구성요소 순서(z 순서가 아님)로 보인다.
    public int DefinitionOrder(LayoutItem item) => item.Component is { } component && _definition is not null && _definition.Components.IndexOf(component) is var at and >= 0 ? at : int.MaxValue;
    public IEnumerable<LayoutItem> SceneItems => FilterSceneLayers(!IsSceneIsolated ? _items : _activeUnitId is not null
        ? _items.Where(item => string.Equals(item.UnitId, _activeUnitId, StringComparison.Ordinal))
        : _activeStationId is not null
            ? _items.Where(item => _project?.Stations.FirstOrDefault(station => station.Id == _activeStationId)?.Units.Any(unit => unit.Id == item.UnitId) == true)
            : _items);

    // 시안 r43Layers [레이어 · 시뮬레이션 장면 표시]: 장면에 그리지 않을 장치 종류(레이어 키)와 [현재 범위만 격리].
    // 표시만 바꾸며(목록 · 레시피 · 실행은 그대로) 레시피 Id별로 앱을 닫을 때까지 기억한다. 격리 기본값은 켜짐이다(유닛을 고르면 그 유닛만 보이던 기존 동작).
    private readonly Dictionary<string, (HashSet<string> Hidden, bool Isolate)> _sceneLayers = new(StringComparer.Ordinal);
    private (HashSet<string> Hidden, bool Isolate) CurrentSceneLayers() =>
        _sceneLayers.TryGetValue(_project?.Id ?? string.Empty, out var state) ? state : ([], true);
    public IReadOnlyCollection<string> HiddenSceneLayers => CurrentSceneLayers().Hidden;
    public bool IsSceneIsolated => CurrentSceneLayers().Isolate;

    public void ApplySceneLayers(IEnumerable<string> hiddenLayers, bool isolate)
    {
        if (IsLineAlignmentActive) CancelSelectionDrag();
        _sceneLayers[_project?.Id ?? string.Empty] = (new HashSet<string>(hiddenLayers, StringComparer.Ordinal), isolate);
        ViewOptions.UpdateSimulationViewScope(_project);
        OnPropertyChanged(nameof(HiddenSceneLayers));
        OnPropertyChanged(nameof(IsSceneIsolated));
        OnPropertyChanged(nameof(SceneItems));
    }

    /// <summary>장치의 레이어 키(시안 PART_ORDER 이름). 제품 · 장비 프레임처럼 끌 수 없는 항목은 null.</summary>
    public string? SceneLayerKey(LayoutItem item) => item.Component switch
    {
        { Kind: LayoutComponentKind.Conveyor } => "conveyor",
        { Kind: LayoutComponentKind.FeedPosition } => "feeder",
        { Kind: LayoutComponentKind.ExitPosition } => "exit",
        { Kind: LayoutComponentKind.DigitalSensor } => "sensor",
        { Kind: LayoutComponentKind.RotaryStage, Preset: "table" } => "indexTable",
        { Kind: LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage } => "axis",
        { Kind: LayoutComponentKind.PneumaticCylinder } => "cylinder",
        { Kind: LayoutComponentKind.Camera } => ResolveCameraDefinition(item)?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "camera3d" : "camera2d",
        { Kind: LayoutComponentKind.DigitalIo, Preset: "iox" } => "ioBlock",
        { Kind: LayoutComponentKind.DigitalIo } => "io",
        { Kind: LayoutComponentKind.Robot } => "robot",
        _ => null
    };

    private IEnumerable<LayoutItem> FilterSceneLayers(IEnumerable<LayoutItem> items)
    {
        var hidden = HiddenSceneLayers;
        return hidden.Count == 0 ? items : items.Where(item => SceneLayerKey(item) is not { } key || !hidden.Contains(key));
    }
    public IReadOnlyList<ComponentLibraryItem> LibraryItems { get; private set; } = CreateLibraryItems();
    public IReadOnlyList<ComponentLibraryItem> FilteredLibraryItems => FilterLibraryItems();
    public bool HasNoLibrarySearchResults => FilteredLibraryItems.Count == 0;
    public bool IsLibrarySearchEmpty => _librarySearchText.Length == 0;
    public IReadOnlyList<EquipmentUnitOverviewItem> UnitOverviewItems => _unitOverviewItems;
    public IEnumerable<LayoutItem> ReferenceUnitFrames
    {
        get
        {
            var units = (_project?.Stations.SelectMany(station => station.Units)
                ?? Enumerable.Empty<OpenVisionLab.Machine.Core.Projects.MachineUnitDefinition>())
                .Where(unit => _activeUnitId is null || unit.Id == _activeUnitId)
                .Where(unit => _activeStationId is null || _project!.Stations.Any(station => station.Id == _activeStationId && station.Units.Contains(unit)));
            var geometry = _items.Where(item => item.Component is not null).Select(item => (Definition: item.Component,
                Pose: new LayoutComponentSnapshot(item.Id, item.Name, item.Component!.Kind, item.CurrentX, item.CurrentY,
                    item.RotationDegrees, item.Width, item.Height, null, null), BaseElevation: 0d, VerticalHeight: 0d)).ToArray();
            return UnitWorkpieceScenePoseResolver.CreateReferenceFrames(units, geometry).Select(component => new LayoutItem(component, 1, false));
        }
    }
    public IReadOnlyList<EquipmentOutlineUnitItem> EquipmentOutlineUnits => _equipmentOutlineUnits;
    public IReadOnlyList<EquipmentOutlineStationItem> EquipmentOutlineStations => _equipmentOutlineStations;
    public IReadOnlyList<EquipmentOutlinePartItem> EquipmentOutlineProducts => _equipmentOutlineProducts;
    public IEnumerable<EquipmentOutlinePartItem> EquipmentOutlineUnassignedParts => _equipmentOutlineUnits.Where(unit => unit.UnitId is null).SelectMany(unit => unit.Parts);
    public bool EquipmentOutlineIsEmpty => _items.All(item => item.Component is null);
    public bool IsEquipmentOverviewActive => _activeUnitId is null && _activeStationId is null && !HasSelection;
    public bool HasEquipmentUnitScopeSelection => !HasSelection && _activeUnitId is not null
        && _project?.Stations.SelectMany(station => station.Units).Any(unit => unit.Id == _activeUnitId) == true;
    public bool HasEquipmentStationScopeSelection => !HasSelection && _activeUnitId is null && _activeStationId is not null
        && _project?.Stations.Any(station => station.Id == _activeStationId) == true;
    public bool HasEquipmentScopeSelection => HasEquipmentUnitScopeSelection || HasEquipmentStationScopeSelection;
    public string EquipmentScopeName => HasEquipmentScopeSelection ? SceneTitleText : string.Empty;
    public string EquipmentScopeId => HasEquipmentUnitScopeSelection ? _activeUnitId! : HasEquipmentStationScopeSelection ? _activeStationId! : string.Empty;
    public string? EquipmentScopeIdTip => ScreenNames.IdTip(EquipmentScopeId);
    public string EquipmentScopeNumber
    {
        get
        {
            if (_project is null || !HasEquipmentScopeSelection) return string.Empty;
            var ids = HasEquipmentUnitScopeSelection
                ? _project.Stations.SelectMany(station => station.Units).Select(unit => unit.Id)
                : _project.Stations.Select(station => station.Id);
            string selected = EquipmentScopeId;
            return $"#{ids.TakeWhile(id => id != selected).Count() + 1}";
        }
    }
    public string EquipmentScopeSymbol => HasEquipmentUnitScopeSelection ? "▣" : "▤";
    public string EquipmentScopeNameCaption => HasEquipmentUnitScopeSelection
        ? OpenVisionLanguageService.T("R24.Scope.UnitName", "유닛 이름", "Unit name")
        : OpenVisionLanguageService.T("R24.Scope.StationName", "스테이션 이름", "Station name");
    public string EquipmentScopeStationCaption => OpenVisionLanguageService.T("R24.Scope.Station", "스테이션", "Station");
    public string EquipmentScopeStationName => _project?.Stations.FirstOrDefault(station => station.Units.Any(unit => unit.Id == _activeUnitId))?.Name ?? string.Empty;
    public string EquipmentScopeHint => OpenVisionLanguageService.T("R24.Scope.UnitHint", "유닛 안의 스텝은 순서대로, 유닛끼리는 동시에 진행합니다.", "Steps within a unit run in order; units run in parallel.");
    public string EquipmentUnitSequenceActionText => OpenVisionLanguageService.T("R24.Scope.EditSequence", "시퀀스 편집 →", "Edit sequence →");
    public string EquipmentUnitDeleteActionText => OpenVisionLanguageService.T("R24.Scope.DeleteUnit", "유닛 삭제…", "Delete unit…");
    public string EquipmentScopeStepCaption => OpenVisionLanguageService.T("R24.Scope.Steps", "스텝", "Steps");
    public string EquipmentScopeDeviceCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Count"),
        _items.Count(item => item.Component is not null && item.Component.Kind != LayoutComponentKind.Workpiece && item.UnitId == _activeUnitId));
    public string EquipmentScopeStepCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Count"),
        _project is null ? 0 : Machine.Core.Projects.UnitBlueprintCloner.CountSteps(_project.Sequences.Where(sequence => sequence.UnitId == _activeUnitId)));
    public bool HasEquipmentPartSelection => HasSelection && SelectedItem?.Kind != LayoutItemKind.Workpiece;
    public string EquipmentOverviewUnitCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Count"), EquipmentOverviewUnitCount);
    public string EquipmentOverviewDeviceCountText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R24.Count"), EquipmentOverviewDeviceCount);
    /// <summary>
    /// 전체 장비 요약의 "제품" 값. 배치에 제품 부품이 있으면 그 이름들, 없으면 투입 설정(MaterialFlow)의 제품 이름과 투입 개수, 둘 다 없으면 "없음".
    /// 예전에는 목록 필터를 거친 제품 부품만 보여 제품 부품이 없는 레시피(투입 설정으로 제품을 정함)에서 값 칸이 비어 있었다(시각 QA E-09, 2026-12-05).
    /// </summary>
    public string EquipmentOverviewProductText
    {
        get
        {
            var names = _items.Where(item => item.Component?.Kind == LayoutComponentKind.Workpiece)
                .Select(item => item.CurrentName.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > 0) return string.Join(", ", names);
            var flow = _project?.MaterialFlow;
            var name = ScreenNames.WorkpieceName(flow?.WorkpieceName?.Trim());
            if (name.Length == 0) return OpenVisionLanguageService.T("R24.None");
            if (flow!.TotalFeedCount is not int count || count <= 0) return name;
            var lanes = OpenVisionLab.Machine.Simulation.Workpieces.MaterialFlowRuntimeProviders.FeedLaneCount(_project!);
            var quantity = lanes > 1 ? RunStartFeedLines.LaneSummary(lanes, count)
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunResult.FeedCount"), count);
            return name + " · " + quantity;
        }
    }
    public int EquipmentOverviewUnitCount => _unitOverviewItems.Count;
    public int EquipmentOverviewDeviceCount => _items.Count(item => item.Component is not null && item.Component.Kind != LayoutComponentKind.Workpiece);
    public string EquipmentOutlineOverviewDetail => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineEquipmentDetail"), _unitOverviewItems.Count,
        _items.Count(item => item.Component is not null && item.Component.Kind != LayoutComponentKind.Workpiece));
    // 장치는 있는데 유닛·분야·검색 조건에 맞는 항목이 없을 때(spec5:263).
    public bool EquipmentOutlineHasNoFilterMatches => !EquipmentOutlineIsEmpty && _equipmentOutlineDevices.Count == 0;
    public bool EquipmentOutlineHasNoMatches => !string.IsNullOrWhiteSpace(_equipmentOutlineSearchText) && _equipmentOutlineMatchCount == 0;
    public bool EquipmentOutlineHasMore => _equipmentOutlineVisibleDeviceCount < _equipmentOutlineMatchedDeviceCount;
    private bool CanShowMoreEquipmentOutline => _equipmentOutlineVisibleLimit < _equipmentOutlineMatchedDeviceCount;
    public bool IsEquipmentOutlineSearchEmpty => _equipmentOutlineSearchText.Length == 0;
    public string EquipmentOutlinePagingText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlinePagingCount"), _equipmentOutlineVisibleDeviceCount, _equipmentOutlineMatchedDeviceCount);
    public string EquipmentOutlineCountText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineCount", "{0}개", "{0} parts"),
        _items.Count(item => item.Component is not null));
    public string EquipmentOutlineSelectionText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Equipment.OutlineSelection", "{0}개 선택", "{0} selected"), SelectionCount);

    public MachineLayoutDefinition? Definition => _definition;

    /// <summary>선택이 배치 그룹 하나의 멤버 전체와 정확히 같을 때 그 그룹 id(활성 그룹). 선택에서 매번 계산하며 저장하지 않는다. Alt+클릭으로 한 장치만 고르면 null이다.</summary>
    public string? ActiveLayoutGroupId
    {
        get
        {
            if (_definition?.Groups is not { Count: > 0 } groups || SelectionCount < LayoutGroupNormalizer.MinMemberCount) return null;
            var selected = SelectedItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            return groups.FirstOrDefault(group => selected.SetEquals(group.Members))?.Id;
        }
    }

    /// <summary>[그룹 만들기] 활성 조건: 장치 2개 이상이 선택돼 있고 모두 배치 장치다. 편집 가능 여부는 호출하는 명령이 따로 본다.</summary>
    public bool CanCreateGroup => _definition is not null
        && SelectionCount >= LayoutGroupNormalizer.MinMemberCount
        && SelectedItems.All(item => item.Component is not null);

    /// <summary>[그룹 해제] 활성 조건: 선택 장치 중 하나라도 배치 그룹에 속해 있다.</summary>
    public bool CanUngroup => _definition?.Groups is { Count: > 0 } && SelectedItems.Any(item => LayoutGroupNormalizer.GroupOf(_definition, item.Id) is not null);

    // 우클릭 메뉴 항목의 선택 기준 사용 가능 상태(spec5:602). 편집 잠금은 각 명령의 CanExecute가 따로 본다. 메뉴를 열 때 읽으므로 변경 알림은 없다.
    public bool CanRenameDeviceMenu => SelectionCount >= 1;
    public bool CanGroupMenu => CanCreateGroup && ActiveLayoutGroupId is null;
    public bool CanUngroupMenu => ActiveLayoutGroupId is not null;
    public bool CanRenameGroupMenu => ActiveLayoutGroupId is not null;

    /// <summary>활성 그룹의 이름. 그룹이 선택돼 있지 않으면 빈 문자열.</summary>
    public string ActiveLayoutGroupName => _definition?.Groups?.FirstOrDefault(group => group.Id == ActiveLayoutGroupId)?.Name ?? string.Empty;

    /// <summary>목록에서 그룹 장치를 눌러 그룹 전체가 새로 선택됐을 때 알릴 문구. 표시는 호출부(화면)가 맡는다.</summary>
    public event EventHandler<string>? GroupSelectionNotice;

    /// <summary>장면 점선 외곽용 그룹 목록. 같은 목록이 제자리에서 바뀌어도 바인딩이 갱신되도록 읽을 때마다 새 배열 스냅샷을 준다.</summary>
    public IReadOnlyList<LayoutGroupDefinition>? LayoutGroups => _definition?.Groups?.ToArray();

    // 그룹을 만들거나 풀거나 이름을 바꾼 뒤 그룹에서 파생되는 속성을 다시 알린다.
    internal void NotifyGroupsChanged()
    {
        OnPropertyChanged(nameof(LayoutGroups));
        OnPropertyChanged(nameof(ActiveLayoutGroupId));
        OnPropertyChanged(nameof(CanCreateGroup));
        OnPropertyChanged(nameof(CanUngroup));
        NotifyGroupHintChanged();
        // 목록 줄 툴팁 꼬리(그룹 장치 여부)는 줄을 만들 때 정해지므로 그룹 소속이 바뀐 때만 목록을 다시 만든다.
        var signature = _definition?.Groups is { Count: > 0 } groups
            ? groups.SelectMany(group => group.Members).Aggregate(0, (hash, id) => unchecked(hash + id.GetHashCode()))
            : 0;
        if (signature != _outlineGroupSignature)
        {
            _outlineGroupSignature = signature;
            RefreshEquipmentOutline();
        }
    }

    private int _outlineGroupSignature;

    // 안내 줄: 선택이 2개 이상이면 그룹 만들기, 그룹 하나와 같으면 그룹 풀기 · Alt+클릭 안내(spec5:599).
    public bool IsHintMultiSelected => SelectionCount >= LayoutGroupNormalizer.MinMemberCount && ActiveLayoutGroupId is null && !_isDragHintActive;
    public bool IsHintGroupSelected => ActiveLayoutGroupId is not null && !_isDragHintActive;

    public string HintMultiSelectedText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Hint.MultiSelected",
            "{0}개 선택 · Ctrl+G: 그룹 · 우클릭: 메뉴",
            "{0} selected · Ctrl+G: group · Right-click: menu"),
        SelectionCount);

    public string HintGroupSelectedText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Hint.GroupSelected",
            "{0} {1}개 · Ctrl+Shift+G: 그룹 풀기 · Alt+클릭: 한 장치 · 우클릭: 메뉴",
            "{0} {1} items · Ctrl+Shift+G: ungroup · Alt+click: one device · Right-click: menu"),
        _definition?.Groups?.FirstOrDefault(group => group.Id == ActiveLayoutGroupId)?.Name ?? string.Empty,
        SelectionCount);

    private void NotifyGroupHintChanged()
    {
        OnPropertyChanged(nameof(IsHintMultiSelected));
        OnPropertyChanged(nameof(IsHintGroupSelected));
        OnPropertyChanged(nameof(HintMultiSelectedText));
        OnPropertyChanged(nameof(HintGroupSelectedText));
    }

    public string? ActiveUnitId => _activeUnitId;
    public string? ActiveStationId => _activeStationId;
    public bool IsUnitView => _activeUnitId is not null;
    // 장치를 선택해 속성 패널의 유닛 정보가 접혀도 장면의 관찰 범위는 그대로다.
    public bool HasSceneScope => _activeUnitId is not null || _activeStationId is not null;
    public bool IsLargeOverview => _activeUnitId is null && _activeStationId is null && _items.Count > 100;
    public string LargeOverviewTitleText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Equipment.LargeOverviewTitle",
            "전체 장비 / {0}개 유닛",
            "Whole machine / {0} units"),
        _unitOverviewItems.Count);
    // 배치를 처음 만들 때 붙는 기본 이름 "Main Cell"(LayoutComponentAuthoringService)은 저장 값이라 바꾸지 않고, 화면에는 언어에 맞는
    // "전체 장비"(Equipment.OverviewButton, 1. 장비 배치 장면 머리와 같은 말)로 보인다. 사용자가 붙인 배치 이름은 그대로다(시각 QA X-04, 2026-12-05).
    private const string DefaultLayoutName = "Main Cell";
    private string LayoutDisplayName => _definition?.Name is { Length: > 0 } name && !string.Equals(name, DefaultLayoutName, StringComparison.Ordinal)
        ? name
        : OpenVisionLanguageService.T("Equipment.OverviewButton");
    public string SceneTitleText => _activeUnitId is null
        ? _project?.Stations.FirstOrDefault(station => station.Id == _activeStationId)?.Name ?? LayoutDisplayName
        : _project?.Stations
            .SelectMany(station => station.Units)
            .FirstOrDefault(unit => string.Equals(unit.Id, _activeUnitId, StringComparison.Ordinal))?.Name
            ?? _activeUnitId;
    public string EquipmentSceneTitleText => $"{(_activeUnitId is null && _activeStationId is null ? OpenVisionLanguageService.T("Equipment.OverviewButton") : SceneTitleText)} · {OpenVisionLanguageService.T(IsObliqueView ? "Scene.ViewOblique" : "Scene.ViewPlan")}";
    public string EquipmentScopeContextText
    {
        get
        {
            if (_project is null)
            {
                return string.Empty;
            }

            if (_activeUnitId is null)
            {
                return _project.Stations.FirstOrDefault(station => station.Id == _activeStationId)?.Name
                    ?? OpenVisionLanguageService.T("Equipment.OverviewButton", "전체 장비", "Whole machine");
            }

            foreach (var station in _project.Stations)
            {
                var unit = station.Units.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, _activeUnitId, StringComparison.Ordinal));
                if (unit is not null)
                {
                    return $"{station.Name} / {unit.Name}";
                }
            }

            return _activeUnitId;
        }
    }
    public LayoutItem? SelectedItem
    {
        get => _selectedItem;
        set => SetSelection(value is null ? Array.Empty<LayoutItem>() : new[] { value }, value);
    }

    public IReadOnlyList<LayoutItem> SelectedItems => _selectionOrder.ToArray();
    public int SelectionCount => _selectionOrder.Count;
    public bool HasSelection => SelectionCount > 0;
    public bool HasMultipleSelection => SelectionCount > 1;
    public LayoutBatchEditViewModel? BatchEdit { get; private set; }
    public bool HasBatchEdit => BatchEdit is not null;
    public RelayCommand TogglePlacementLockCommand { get; }
    public RelayCommand SelectMatchesCommand { get; }
    public int ConnectionFilter
    {
        get => _connectionFilter;
        set
        {
            if (value is >= 0 and <= 2 && SetProperty(ref _connectionFilter, value)) RefreshEquipmentOutline();
        }
    }

    public bool HasLockedSelection => _selectionOrder.Any(item => _placementLocks.Contains(item.Id));
    public string LockSummary => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Layout.Lock.Count"),
        _selectionOrder.Count, _selectionOrder.Count(item => _placementLocks.Contains(item.Id)));
    public string LockAction => OpenVisionLanguageService.T(_selectionOrder.All(item => _placementLocks.Contains(item.Id))
        ? "Layout.Lock.Off" : "Layout.Lock.On");
    private bool CanToggleLock => !_disposed && IsEditable && HasSelection && !_selectionEditingWorkflow.HasActiveGesture &&
        SelectedComponentEditor?.HasPendingInspectorDraft != true && !IsHintPicking;

    public LayoutSceneGuides? SceneGuides
    {
        get
        {
            if (_disposed || !IsEditable || _project is null || !HasSelection || IsHintPicking) return null;
            if (IsHintDragging) return new(true, [], string.Empty);
            if (SelectionCount != 1 || SelectedItem is not { } selected) return null;
            var links = LayoutPlacementImpact.Connections(_project, _items, selection: this);
            var paths = LayoutPlacementImpact.SignalPaths(_project, this, selected).ToArray();
            var signal = paths.FirstOrDefault(path => path.Contains('→')) ?? paths.FirstOrDefault() ?? string.Empty;
            return links.Count == 0 && signal.Length == 0 ? null : new(false, links, signal);
        }
    }
    internal string PartLabel(LayoutItem item) => _project is null ? item.Name :
        ScreenNames.ExampleLabel(_project, "Part", item.Id, item.Name);

    public string EquipmentSelectionNameText => SelectionCount == 1 && SelectedItem is { } selected
        ? PartLabel(selected) : SelectionNamesText;
    // 시안 꼴: "3개 — 이름 · 이름 · …", 4개를 넘으면 앞 4개 뒤에 "외 n개". 오른쪽 패널의 SelectionSummaryText는 그대로 둔다.
    public string SelectionNamesText
    {
        get
        {
            var names = SelectedItems.Select(item => item.CurrentName).ToArray();
            var list = string.Join(" · ", names.Take(4)) + (names.Length > 4
                ? " " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.SelectionNamesMore", "외 {0}개", "and {0} more"), names.Length - 4)
                : string.Empty);
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.SelectionNames", "{0}개 — {1}", "{0} selected — {1}"), names.Length, list);
        }
    }
    public string SelectedDeviceUnitSuffix =>
        SelectedItem?.UnitId is { } unitId
        && UnitOverviewItems.FirstOrDefault(item => item.UnitId == unitId)?.UnitName is { Length: > 0 } unitName
            ? $" · {unitName}"
            : string.Empty;

    internal string? DescribeSceneSelection(IReadOnlyList<AxisSnapshot>? axes)
    {
        if (SelectionCount != 1 || SelectedItem is not { } item || string.IsNullOrEmpty(item.BehaviorBindingId)) return null;

        if (item.Kind is LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage &&
            _project?.Axes.FirstOrDefault(value => value.Id == item.BehaviorBindingId) is { } axis)
        {
            var current = axes?.FirstOrDefault(value => value.Id == axis.Id);
            string position = current is not null && double.IsFinite(current.Position) ? $"{current.Position:0.###} {axis.Unit}" : "—";
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.AxisPosition"), position)
                + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.AxisTravel"),
                    axis.SoftLimitMin ?? 0, axis.SoftLimitMax ?? 300, axis.Unit);
        }

        if (ResolveSensorDefinition(item) is not { } sensor) return null;
        // EvaluateSensors uses an axis-aligned zone at an explicit center, otherwise the rotated sensor's bounding box.
        double centerY = sensor.DetectionCenterY ?? item.CurrentY;
        var (halfX, halfY) = LayoutSelectionEditingWorkflow.GetRotatedHalfExtents(
            item.Width, item.Height, sensor.DetectionCenterY.HasValue ? 0 : item.RotationDegrees);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.SensorMount"), item.CurrentX, item.CurrentY)
            + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.SensorRange"),
                item.CurrentX - halfX, item.CurrentX + halfX, centerY - halfY, centerY + halfY);
    }

    public string EquipmentSelectionIdText => SelectionCount == 1 ? SelectedItem?.Id ?? string.Empty : string.Empty;
    public string EquipmentSelectionDetailText
    {
        get
        {
            if (SelectionCount != 1 || SelectedItem?.Component is not { } component) return string.Empty;
            var heightMap = component.Kind == LayoutComponentKind.Camera && _project?.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId)?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D;
            var kind = component.Kind == LayoutComponentKind.Camera
                ? OpenVisionLanguageService.T(heightMap ? "Equipment.OutlineCamera3D" : "Equipment.OutlineCamera2D")
                : OpenVisionLanguageService.T(component.Kind == LayoutComponentKind.DigitalSensor ? "Scene.EquipmentLegendSensor" : $"Properties.Value.{component.Kind}", component.Kind.ToString(), component.Kind.ToString());
            // 부품 ID(camera-1 등)는 내부 키라 쓰지 않고 목록과 같은 화면 태그(CAM-01 등)를 쓴다(2026-12-03 사용자 지시). 태그가 없으면 종류만.
            var tag = SceneChannelCodeResolver(SelectedItem);
            return tag.Length > 0 ? $"{tag} · {kind}" : kind;
        }
    }
    internal IReadOnlyList<ConveyorLink> ConveyorLinks { get; private set; } = [];
    private string? _alarmDeviceId;
    internal string? AlarmDeviceId
    {
        get => _alarmDeviceId;
        private set => SetProperty(ref _alarmDeviceId, value);
    }

    internal void RefreshConveyorLinks()
    {
        var links = SceneFlowReview.Links(_project, Definition);
        if (ConveyorLinks.SequenceEqual(links)) return;
        ConveyorLinks = links;
        OnPropertyChanged(nameof(ConveyorLinks));
    }

    internal void SetSceneAlarm(string? sequenceId, string? stepId)
    {
        AlarmDeviceId = SceneFlowReview.FaultDevice(_project, Definition, sequenceId, stepId);
    }

    private BeltPlacementViewModel.Outline? _beltPreview;
    internal BeltPlacementViewModel.Outline? BeltPreview
    {
        get => _beltPreview;
        set => SetProperty(ref _beltPreview, value);
    }

    public IReadOnlyList<(string SequenceId, string StepId)> EquipmentSelectionStepReferences => StepReferencesFor(SelectedItems);

    internal IReadOnlyList<(string SequenceId, string StepId)> StepReferencesFor(IReadOnlyList<LayoutItem> items)
    {
        var ids = items.SelectMany(item => new[] { item.Id, item.BehaviorBindingId })
            .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).ToHashSet(StringComparer.Ordinal);
        foreach (var item in items.Where(item => item.Component is not null && !string.IsNullOrWhiteSpace(item.BehaviorBindingId)))
        {
            var devices = _project?.Devices.Where(device => string.Equals(device.Id, item.BehaviorBindingId, StringComparison.Ordinal)).Take(2).ToArray() ?? [];
            if (devices.Length != 1) continue;
            foreach (var channelId in devices[0].ChannelIds.Where(id => !string.IsNullOrWhiteSpace(id)))
            {
                if (_project!.Devices.Count(device => device.ChannelIds.Contains(channelId, StringComparer.Ordinal)) == 1) ids.Add(channelId);
            }
        }
        return _project?.Sequences.SelectMany(sequence => sequence.Steps.Where(step =>
                ReferencesOwnedItem(step.TargetId, ids) || ReferencesOwnedItem(step.WorkpieceComponentId, ids) || ReferencesOwnedItem(step.ExpectedTargetId, ids))
            .Select(step => (sequence.Id, step.Id))).ToArray() ?? [];
    }

    public string EquipmentSelectionStepsText => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Scene.EquipmentSteps"), EquipmentSelectionStepReferences.Count);

    public string SelectionSummaryText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Inspector.SelectedComponents",
            "{0}개 장비 선택",
            "{0} components selected"),
        SelectionCount);
    public LayoutComponentEditorViewModel? SelectedComponentEditor => _selectedComponentEditor;

    public string LibrarySearchText
    {
        get => _librarySearchText;
        set
        {
            if (SetProperty(ref _librarySearchText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(FilteredLibraryItems));
                OnPropertyChanged(nameof(HasNoLibrarySearchResults));
                OnPropertyChanged(nameof(IsLibrarySearchEmpty));
                _clearLibrarySearchCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string EquipmentOutlineSearchText
    {
        get => _equipmentOutlineSearchText;
        set
        {
            if (!SetProperty(ref _equipmentOutlineSearchText, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(IsEquipmentOutlineSearchEmpty));
            RefreshEquipmentOutline();
            _clearEquipmentOutlineSearchCommand.RaiseCanExecuteChanged();
        }
    }

    public IReadOnlyList<EquipmentOutlinePartItem> EquipmentOutlineDevices => _equipmentOutlineDevices;
    public IReadOnlyList<EquipmentOutlineDeviceGroup> EquipmentOutlineDeviceGroups => _equipmentOutlineDeviceGroups;

    /// <summary>
    /// 시안 v24 E06(V07 잠금 해제 2026-12-04): 고른 장치가 검색 · 종류 칩 · 유닛 필터에 걸려 목록에 없으면
    /// 목록 위에 "선택한 장치(이름)가 필터 밖에 있습니다 · [필터 해제]"를 보인다.
    /// </summary>
    public bool IsSelectedDeviceOutsideFilter => SelectionCount == 1 && SelectedItem is { Component: not null } selected
        && (_connectionFilter != 0 || _equipmentOutlineSearchText.Length > 0 || _equipmentOutlineKindFilter != EquipmentOutlineKindChip.AllKey || _equipmentOutlineUnitFilterId.Length > 0)
        && !_equipmentOutlineDevices.Any(part => ReferenceEquals(part.Item, selected));

    public string SelectedDeviceOutsideFilterText => SelectedItem is { } selected
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutsideFilter"), selected.CurrentName) : string.Empty;

    public ICommand ClearEquipmentOutlineFiltersCommand => _clearEquipmentOutlineFiltersCommand ??= new RelayCommand(_ =>
    {
        EquipmentOutlineSearchText = string.Empty;
        EquipmentOutlineKindFilter = EquipmentOutlineKindChip.AllKey;
        EquipmentOutlineUnitFilterId = string.Empty;
        ConnectionFilter = 0;
    });
    private ICommand? _clearEquipmentOutlineFiltersCommand;

    private void NotifyOutsideFilter()
    {
        OnPropertyChanged(nameof(IsSelectedDeviceOutsideFilter));
        OnPropertyChanged(nameof(SelectedDeviceOutsideFilterText));
    }
    public bool HasMultipleOutlineUnits => _unitOverviewItems.Count > 1;
    private bool AreAllOutlineGroupsCollapsed => HasMultipleOutlineUnits && _unitOverviewItems.All(unit => _collapsedOutlineUnits.Contains(unit.UnitId));
    public string OutlineGroupToggleText => OpenVisionLanguageService.T(AreAllOutlineGroupsCollapsed ? "Equipment.OutlineExpandAll" : "Equipment.OutlineCollapseAll");
    public ICommand ToggleOutlineUnitGroupCommand { get; }
    public ICommand ToggleAllOutlineUnitGroupsCommand { get; }
    public IReadOnlyList<KeyValuePair<string, string>> EquipmentOutlineUnitChoices => _equipmentOutlineUnitChoices;
    public IReadOnlyList<EquipmentOutlineKindChip> EquipmentOutlineKindChips => _equipmentOutlineKindChips;
    public int EquipmentOutlineDeviceTotal => _items.Count;
    public int EquipmentOutlineStepTotal => _project?.Sequences.Sum(sequence =>
        sequence.Steps.Count(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None))) ?? 0;

    // 왼쪽 유닛 선택. 빈 문자열이 "전체 유닛"이다. 장치 추가 창의 대상 유닛이 이 값을 따른다.
    public string EquipmentOutlineUnitFilterId
    {
        get => _equipmentOutlineUnitFilterId;
        set
        {
            if (!SetProperty(ref _equipmentOutlineUnitFilterId, value ?? string.Empty)) return;
            _equipmentOutlineVisibleLimit = EquipmentOutlinePageSize;
            RefreshEquipmentOutline();
        }
    }

    // 콤보를 SelectedValue("" = 전체)로 묶으면 목록이 나중에 채워질 때 선택이 풀려 빈 칸으로 보인다. 항목 자체를 선택값으로 쓴다.
    public KeyValuePair<string, string>? EquipmentOutlineUnitChoice
    {
        get
        {
            foreach (var choice in _equipmentOutlineUnitChoices)
                if (string.Equals(choice.Key, _equipmentOutlineUnitFilterId, StringComparison.Ordinal)) return choice;
            return null;
        }
        // 목록 교체로 선택이 비워질 때 null이 들어온다. 필터를 풀지 않도록 무시한다.
        set { if (value is { } choice) EquipmentOutlineUnitFilterId = choice.Key; }
    }

    public string EquipmentOutlineKindFilter
    {
        get => _equipmentOutlineKindFilter;
        set
        {
            if (!SetProperty(ref _equipmentOutlineKindFilter, string.IsNullOrEmpty(value) ? EquipmentOutlineKindChip.AllKey : value)) return;
            _equipmentOutlineVisibleLimit = EquipmentOutlinePageSize;
            foreach (var chip in _equipmentOutlineKindChips) chip.RaiseSelected();
            RefreshEquipmentOutline();
        }
    }

    public ICommand SelectScenePickCommand { get; }
    public ICommand SelectSceneItemCommand { get; }
    public ICommand SelectEquipmentOutlinePartCommand { get; }
    public ICommand ToggleEquipmentOutlinePartCommand { get; }
    public ICommand ClearLibrarySearchCommand => _clearLibrarySearchCommand;
    public ICommand ClearEquipmentOutlineSearchCommand => _clearEquipmentOutlineSearchCommand;
    public ICommand ShowMoreEquipmentOutlineCommand => _showMoreEquipmentOutlineCommand;
    public ICommand ShowAllEquipmentOutlineCommand => _showAllEquipmentOutlineCommand;

    public ICommand SelectAllCommand { get; }
    public ICommand ToggleSceneViewCommand { get; }
    public ICommand ToggleLineAlignmentCommand { get; }
    public ICommand ToggleLineMapCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand ShowObliqueViewCommand { get; }
    public ICommand ShowTopViewCommand { get; }
    public ICommand ShowScene3DPreviewCommand { get; }
    public ICommand ShowScene3DFallbackCommand { get; }

    public bool IsPlacementMoveTool
    {
        get => _isPlacementMoveTool;
        set
        {
            if (!SetProperty(ref _isPlacementMoveTool, value)) return;
            OnPropertyChanged(nameof(IsPlacementSelectionTool));
        }
    }

    public bool IsPlacementSelectionTool
    {
        get => !IsPlacementMoveTool;
        set { if (value) IsPlacementMoveTool = false; }
    }

    public bool IsObliqueView
    {
        get => _isObliqueView;
        set
        {
            if (SetProperty(ref _isObliqueView, value))
            {
                if (value) EndLineAlignment();
                OnPropertyChanged(nameof(IsTopView));
                OnPropertyChanged(nameof(SceneViewToggleText));
                OnPropertyChanged(nameof(EquipmentSceneTitleText));
                OnPropertyChanged(nameof(IsObliqueChecked));
                OnPropertyChanged(nameof(IsTopChecked));
                OnPropertyChanged(nameof(IsScene3DPreview));
            }
        }
    }

    public bool IsTopView => !IsObliqueView;
    public bool IsLineMapOpen
    {
        get => _isLineMapOpen;
        private set => SetProperty(ref _isLineMapOpen, value);
    }

    /// <summary>시뮬레이션 개요의 3D 뷰(GL)를 쓰는지. 3D 뷰가 켜져 있고 GL이 실패하지 않았을 때 참. 저장하지 않는 화면 상태.</summary>
    public bool IsScene3DPreview => IsObliqueView && !_is3DFallback;

    private void SetFallback(bool value)
    {
        if (_is3DFallback == value) return;
        _is3DFallback = value;
        OnPropertyChanged(nameof(IsScene3DPreview));
    }

    /// <summary>3D 미리보기의 부품 이름·상태 글자 표시 여부. 저장하지 않는 화면 상태이며 기본은 켜짐이다(고른 부품 이름은 늘 보인다).</summary>
    public bool IsScene3DLabelsVisible
    {
        get => _isScene3DLabelsVisible;
        set => SetProperty(ref _isScene3DLabelsVisible, value);
    }

    /// <summary>3D 미리보기의 [I/O 태그] 상태(장치 위 채널 코드). 저장하지 않는 화면 상태이며 기본은 꺼짐이다.</summary>
    public bool IsScene3DIoTagsVisible
    {
        get => _isScene3DIoTagsVisible;
        set => SetProperty(ref _isScene3DIoTagsVisible, value);
    }

    /// <summary>장비 배치 장면의 [보기 설정](공정 시점 기억, 촬영·감지 범위 표시, 보기 초기화).</summary>
    public SceneViewOptionsViewModel ViewOptions { get; }

    /// <summary>열린 레시피의 Id. 기억 시점 키에 쓴다.</summary>
    internal string? ProjectId => _project?.Id;

    /// <summary>시뮬레이션 장면 범례의 세션 내 표시 상태.</summary>
    public bool IsSceneLegendVisible
    {
        get => _isSceneLegendVisible;
        set => SetProperty(ref _isSceneLegendVisible, value);
    }

    /// <summary>
    /// 장면 이름표 · 선택 줄의 화면 태그 조회. 장비 목록 행과 같은 값(DeviceDisplayTag.ForLayout: 장치 꼬리표 → 축 AX → 투입 · 배출 FD · EX)이다.
    /// 시뮬레이션 장치 탭의 0부터 세는 채널 코드(SimulationDeviceRow.ResolveChannelCode)는 빌려 쓰지 않는다. 태그가 없는 종류 · 제품은 빈 글.
    /// </summary>
    public Func<LayoutItem, string> SceneChannelCodeResolver => item => _project is null || item.Component is null || item.Kind == LayoutItemKind.Workpiece
        ? string.Empty
        : LayoutDisplayTags().GetValueOrDefault(item.Id, string.Empty);

    // 목록 · 장면 · 선택 줄이 함께 쓰는 부품 ID → 화면 태그. RefreshEquipmentOutline이 다시 계산하고, 그 전에 프로젝트 · 배치가 바뀌었거나
    // 부품 · 장치 · 축 수가 달라졌으면 그 자리에서 계산한다(목록 갱신 전에 장면 이름표가 먼저 그려져도 새 부품의 태그가 빠지지 않게).
    private IReadOnlyDictionary<string, string>? _layoutDisplayTags;
    private (Machine.Core.Projects.MachineProjectDocument? Project, MachineLayoutDefinition? Layout, int Parts, int Devices, int Axes) _layoutDisplayTagsSource;

    private IReadOnlyDictionary<string, string> LayoutDisplayTags()
    {
        if (_layoutDisplayTags is null || _layoutDisplayTagsSource != LayoutDisplayTagsSource()) RecomputeLayoutDisplayTags();
        return _layoutDisplayTags!;
    }

    private (Machine.Core.Projects.MachineProjectDocument?, MachineLayoutDefinition?, int, int, int) LayoutDisplayTagsSource() =>
        (_project, _definition, _definition?.Components.Count ?? 0, _project?.Devices.Count ?? 0, _project?.Axes.Count ?? 0);

    private void RecomputeLayoutDisplayTags()
    {
        _layoutDisplayTags = _project is null ? new Dictionary<string, string>() : DeviceDisplayTag.ForLayout(_project, _definition);
        _layoutDisplayTagsSource = LayoutDisplayTagsSource();
    }

    /// <summary>장비 배치 단축키 힌트 띠의 [안내 숨기기] 상태. 사용자 설정에 저장한다(spec5:662).</summary>
    public bool IsEquipmentHintHidden
    {
        get => _isEquipmentHintHidden;
        set
        {
            if (!SetProperty(ref _isEquipmentHintHidden, value)) return;
            _uiPreferences.Update(preferences => preferences with { EquipmentHintHidden = value });
        }
    }

    // 3D 뷰 단추는 GL이든 폴백 2D 사선이든 체크된다.
    public bool IsObliqueChecked => IsObliqueView;

    public bool IsTopChecked => IsTopView;

    public string SceneViewToggleText => OpenVisionLanguageService.T(
        IsObliqueView ? "Scene.ViewPlan" : "Scene.ViewOblique",
        IsObliqueView ? "평면 보기" : "사선 3D 보기",
        IsObliqueView ? "Top view" : "Oblique 3D view");

    public bool IsEditable
    {
        get => _isEditable;
        set
        {
            if (!value)
            {
                EndLineAlignment();
                CancelSelectionDrag();
                CancelSelectionTransform();
            }
            if (SetProperty(ref _isEditable, value))
            {
                OnPropertyChanged(nameof(SceneGuides));
                TogglePlacementLockCommand.RaiseCanExecuteChanged();
                BatchEdit?.Refresh();
            }
        }
    }

    public bool IsConveyorSnapEnabled
    {
        get => _isConveyorSnapEnabled;
        set => SetProperty(ref _isConveyorSnapEnabled, value);
    }

    public bool IsSingleConveyorSelected => SelectedItem?.Component?.Kind == LayoutComponentKind.Conveyor && SelectionCount == 1;
    internal bool CanCheckClearance => !_selectionEditingWorkflow.HasActiveGesture && SelectionCount == 1 &&
        SelectedItem?.Component is { } part && LayoutClearance.IsDevice(part) && Definition?.Components.Contains(part) == true;
    public bool IsLineAlignmentActive => _lineAlignmentFrom3D.HasValue;
    internal bool IsLineAnchorSelected => IsLineAlignmentActive && IsSingleConveyorSelected &&
        _project is not null && Definition is not null && SelectedItem?.Component is { } part &&
        LayoutSelectionEditingWorkflow.IsLineAnchor(_project, Definition, part);

    public bool ReturnsTo3D => _lineAlignmentFrom3D == true;
    public LineAlignmentPreview? LinePreview
    {
        get => _linePreview;
        private set => SetProperty(ref _linePreview, value);
    }

    private void ToggleLineAlignment()
    {
        if (IsLineAlignmentActive)
        {
            EndLineAlignment();
            return;
        }
        if (_disposed || !IsEditable || Definition is null) return;

        // 화면 상태만 바꾼다. 보기 전환은 위치 초안 확정이나 스냅 설정 변경이 아니다.
        _lineAlignmentFrom3D = IsObliqueView;
        OnPropertyChanged(nameof(ReturnsTo3D));
        OnPropertyChanged(nameof(IsLineAlignmentActive));
        IsObliqueView = false;
        PreviewSelectedConveyor();
    }

    internal void EndLineAlignment()
    {
        if (_lineAlignmentFrom3D is not { } from3D) return;
        CancelSelectionDrag();
        _lineAlignmentFrom3D = null;
        if (from3D) IsObliqueView = true;
        OnPropertyChanged(nameof(ReturnsTo3D));
        OnPropertyChanged(nameof(IsLineAlignmentActive));
    }

    public double GridSize => _definition?.GridSize ?? 10.0;

    /// <summary>도구 막대 [격자 스냅] 항목 번호(끔·1·5·10·50 mm). 바꾸면 사용자 설정에 저장한다(spec5:634, 641).</summary>
    public int SnapStepIndex
    {
        get => _snapStepIndex;
        set
        {
            if (value < 0 || value >= SnapSteps.Length || !SetProperty(ref _snapStepIndex, value)) return;
            OnPropertyChanged(nameof(SnapStep));
            OnPropertyChanged(nameof(ArrowStep));
            OnPropertyChanged(nameof(HintDeviceSelectedText));
            OnPropertyChanged(nameof(HintDeviceLineText));
            _uiPreferences.Update(preferences => preferences with { SnapStep = SnapSteps[value] });
        }
    }

    /// <summary>끌기 · 변형 · 화살표 이동의 격자 mm. 0이면 스냅 끔. 속성 패널 숫자칸(LayoutItem)의 스냅과는 별개다.</summary>
    public double SnapStep => SnapSteps[_snapStepIndex];

    /// <summary>화살표 한 번의 이동량(mm). 스냅이 꺼져 있으면 1 mm.</summary>
    public double ArrowStep => SnapStep > 0 ? SnapStep : 1d;

    private DigitalSensorDefinition? ResolveSensorDefinition(LayoutItem item) =>
        item.Component is { Kind: LayoutComponentKind.DigitalSensor } component
            ? _project?.Devices.FirstOrDefault(device => string.Equals(device.Id, component.BehaviorBindingId, StringComparison.Ordinal))?.Sensor
            : null;

    private VirtualCameraDefinition? ResolveCameraDefinition(LayoutItem item) =>
        item.Component is { Kind: LayoutComponentKind.Camera } component
            ? _project?.Devices.FirstOrDefault(device => string.Equals(device.Id, component.BehaviorBindingId, StringComparison.Ordinal))?.Camera
            : null;

    public string LayoutTitleText => _definition is null
        ? "Layout"
        : $"Layout · {_definition.Name}";

    public event EventHandler? DefinitionChanged;
    internal event Action<LayoutComponentDefinition?>? ScenePickCompleted;

    /// <summary>상태줄 문구를 내는 호스트 연결(LayoutAuthoringWorkspace가 채운다). 없으면 알림을 내지 않는다.</summary>
    internal Action<string>? StatusNotice { get; set; }

    public void Load(Machine.Core.Projects.MachineProjectDocument project)
    {
        ThrowIfDisposed();
        CancelSelectionDrag();
        CancelSelectionTransform();
        DetachItemHandlers();

        ArgumentNullException.ThrowIfNull(project);
        if (!ReferenceEquals(_project, project))
        {
            EndLineAlignment();
            _placementLocks.Clear();
            IsLineMapOpen = false;
        }
        var keepActiveUnit = ReferenceEquals(_project, project)
            && _activeUnitId is not null
            && project.Stations.SelectMany(station => station.Units)
                .Any(unit => string.Equals(unit.Id, _activeUnitId, StringComparison.Ordinal));
        var keepActiveStation = ReferenceEquals(_project, project)
            && project.Stations.Any(station => station.Id == _activeStationId);
        if (!ReferenceEquals(_project, project) && _project?.Id != project.Id)
        {
            _collapsedOutlineUnits.Clear();
            _equipmentOutlineVisibleLimit = EquipmentOutlinePageSize;
        }
        _project = project;
        if (!keepActiveStation) _activeStationId = null;
        if (!keepActiveUnit)
        {
            _activeUnitId = null;
        }
        SelectedItem = null;
        _itemMembership.Clear();
        var items = new List<LayoutItem>();
        _definition = ResolveDefinition(project);
        AlarmDeviceId = null;
        RefreshConveyorLinks();

        if (_definition is not null)
        {
            // 프로젝트를 읽는 지점(ProjectDocumentStore.Load)은 이 작업 범위 밖이라 그룹 정리를 여기서 한다. 다시 불러올 때마다 돌아도 결과가 같다.
            LayoutGroupNormalizer.Normalize(_definition);
            foreach (var component in _definition.Components.OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal))
            {
                var item = new LayoutItem(component, _definition.GridSize, _definition.SnapToGrid);
                item.DefinitionChanged += OnItemDefinitionChanged;
                item.PropertyChanged += OnItemPropertyChanged;
                _itemMembership.Add(item);
                items.Add(item);
            }
        }
        else if (project.Layouts.Count == 0)
        {
            foreach (var axis in project.Axes)
            {
                var item = new LayoutItem(axis.Id, axis.Name, LayoutItemKind.Axis, axis.Position, axis);
                item.PropertyChanged += OnItemPropertyChanged;
                _itemMembership.Add(item);
                items.Add(item);
            }

            foreach (var device in project.Devices)
            {
                var item = new LayoutItem(device.Id, device.Name, LayoutItemKind.Device, device.MountPosition, device);
                item.PropertyChanged += OnItemPropertyChanged;
                _itemMembership.Add(item);
                items.Add(item);
            }
        }

        _items.ReplaceAll(items);
        OnPropertyChanged(nameof(Definition));
        OnPropertyChanged(nameof(GridSize));
        OnPropertyChanged(nameof(LayoutTitleText));
        RebuildUnitOverviewItems();
        NotifySceneScopeChanged();
    }

    public void ShowUnit(string unitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitId);
        if (string.Equals(_activeUnitId, unitId, StringComparison.Ordinal))
        {
            return;
        }

        if (!TryResolvePendingPlacementDraft()) return;

        _activeStationId = null;
        _activeUnitId = unitId;
        NotifySceneScopeChanged();
    }

    // 시안 13~23 · 133: 유닛이 하나뿐인 라인에서 장치를 골라도 범위는 "전체 라인"에 그대로 둔다. 칩을 직접 누르는 ShowUnit은 그대로 좁힌다.
    public void ShowUnitForSelection(string unitId)
    {
        if (_activeUnitId is null && _activeStationId is null && (_project?.Stations.Sum(station => station.Units.Count) ?? 0) <= 1) return;
        ShowUnit(unitId);
    }

    public void ShowStation(string stationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        if (_project?.Stations.Any(station => station.Id == stationId) != true || _activeStationId == stationId) return;
        if (!TryResolvePendingPlacementDraft()) return;
        _activeUnitId = null;
        _activeStationId = stationId;
        NotifySceneScopeChanged();
    }

    public void ShowOverview()
    {
        if (_activeUnitId is null && _activeStationId is null)
        {
            return;
        }

        if (!TryResolvePendingPlacementDraft()) return;

        _activeUnitId = null;
        _activeStationId = null;
        NotifySceneScopeChanged();
    }

    internal bool IsSelectingSceneItem { get; private set; }

    internal void ApplySceneItemSelection(Action select)
    {
        var previous = IsSelectingSceneItem;
        IsSelectingSceneItem = true;
        try { select(); }
        finally { IsSelectingSceneItem = previous; }
    }

    // singleDevice(Alt+클릭)이면 그룹 장치도 그 장치만 고른다.
    public void Select(string componentId, bool singleDevice = false)
    {
        var item = _items.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, componentId, StringComparison.Ordinal));
        var requested = item is null ? Array.Empty<LayoutItem>() : ExpandToGroups(new[] { item }, singleDevice);
        if (item is not null && ReferenceEquals(item, SelectedItem) && requested.Length == 1 && SelectionCount == 1) return;
        SetSelection(requested, item);
    }

    /// <summary>목록 줄을 눌러 고른다. 그룹 장치를 그냥 눌러 그룹 전체가 새로 선택되면(이미 그 그룹만 선택돼 있던 경우 제외) GroupSelectionNotice를 낸다.</summary>
    public void SelectFromOutline(LayoutItem item, bool singleDevice = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        var group = singleDevice || _definition is null ? null : LayoutGroupNormalizer.GroupOf(_definition, item.Id);
        var wasActive = group is not null && ActiveLayoutGroupId == group.Id;
        Select(item.Id, singleDevice);
        if (group is not null && !wasActive && ActiveLayoutGroupId == group.Id)
        {
            GroupSelectionNotice?.Invoke(this, OpenVisionLanguageService.T("Layout.GroupListNotice"));
        }
    }

    // 각 항목 뒤에 같은 그룹의 나머지 멤버를 붙인다(항목 순서 유지). 그룹이 없거나 singleDevice면 그대로 돌려준다.
    // SelectMany(되돌리기 복원·갱신 경로)는 일부러 확장하지 않는다: Alt로 고른 한 장치 선택을 그대로 되살려야 한다.
    private LayoutItem[] ExpandToGroups(IEnumerable<LayoutItem> items, bool singleDevice)
    {
        var source = items.ToArray();
        var definition = _definition;
        if (singleDevice || definition?.Groups is not { Count: > 0 }) return source;

        var expanded = new List<LayoutItem>();
        foreach (var item in source)
        {
            expanded.Add(item);
            if (LayoutGroupNormalizer.GroupOf(definition, item.Id) is { } group)
            {
                expanded.AddRange(_items.Where(other => !ReferenceEquals(other, item)
                    && group.Members.Contains(other.Id, StringComparer.Ordinal)));
            }
        }

        return expanded.ToArray();
    }

    public void SelectMany(IEnumerable<string> componentIds, string? primaryComponentId = null)
    {
        ArgumentNullException.ThrowIfNull(componentIds);
        var itemsById = _items.ToLookup(item => item.Id, StringComparer.Ordinal);
        var selected = componentIds.Distinct(StringComparer.Ordinal)
            .SelectMany(id => itemsById[id])
            .ToArray();
        var primary = selected.FirstOrDefault(item => string.Equals(
                item.Id,
                primaryComponentId,
                StringComparison.Ordinal))
            ?? selected.LastOrDefault();
        SetSelection(selected, primary, resetOrder: true);
    }

    public void ExtendSelection(LayoutItem? item, bool toggle, bool singleDevice = false)
    {
        if (item is null)
        {
            return;
        }

        var members = ExpandToGroups(new[] { item }, singleDevice);
        var selected = SelectedItems.ToList();
        if (toggle && item.IsSelected)
        {
            selected.RemoveAll(members.Contains);
            var primary = _selectedItem is not null && selected.Contains(_selectedItem)
                ? _selectedItem
                : selected.LastOrDefault();
            SetSelection(selected, primary);
            return;
        }

        foreach (var member in members)
        {
            if (!selected.Contains(member))
            {
                selected.Add(member);
            }
        }
        SetSelection(selected, item);
    }

    /// <summary>시안 R6.selectAll: 현재 유닛 필터의 장치를 모두 고른 뒤 작업 영역 전환 · 토스트는 AllDevicesSelected 구독자가 한다.</summary>
    public event EventHandler<int>? AllDevicesSelected;

    private void SelectMatches()
    {
        var matches = _equipmentOutlineDevices.Where(row => row.Item.Component?.Kind != LayoutComponentKind.Workpiece)
            .Select(row => row.Item).ToArray();
        if (matches.Length != 0) SetSelection(matches, matches[0], resetOrder: true);
    }

    private void TogglePlacementLock()
    {
        if (!CanToggleLock) return;
        if (_selectionOrder.All(item => _placementLocks.Contains(item.Id)))
            _placementLocks.ExceptWith(_selectionOrder.Select(item => item.Id));
        else _placementLocks.UnionWith(_selectionOrder.Select(item => item.Id));
        LinePreview = null;
        NotifyPlacementLock();
        RefreshEquipmentOutline();
    }

    private void NotifyPlacementLock()
    {
        OnPropertyChanged(nameof(HasLockedSelection));
        OnPropertyChanged(nameof(LockAction));
        OnPropertyChanged(nameof(LockSummary));
        TogglePlacementLockCommand.RaiseCanExecuteChanged();
    }

    internal bool CanApplyBatchSettings => !_disposed && IsEditable && !_selectionEditingWorkflow.HasActiveGesture;

    internal void ApplyBatchSettings(Action update)
    {
        ApplyDefinitionUpdate(update);
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        _inspectorItem = null;
        RefreshSelectedComponentEditor();
        RefreshBatchEdit();
        RefreshEquipmentOutline();
    }

    private void RefreshBatchEdit()
    {
        BatchEdit = LayoutBatchEditViewModel.Create(this, _project, _selectionOrder);
        OnPropertyChanged(nameof(BatchEdit));
        OnPropertyChanged(nameof(HasBatchEdit));
    }

    private void SelectAllDevices()
    {
        var targets = SceneItems.Where(item => _itemMembership.Contains(item)
            && (_equipmentOutlineUnitFilterId.Length == 0 || item.UnitId == _equipmentOutlineUnitFilterId)).Distinct().ToArray();
        SetSelection(ExpandToGroups(targets, singleDevice: false), targets.MinBy(DefinitionOrder), resetOrder: true);
        AllDevicesSelected?.Invoke(this, SelectionCount);
    }

    public void SelectRegion(IEnumerable<LayoutItem> items, LayoutSelectionMode mode, bool singleDevice = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        var targets = items.Where(_itemMembership.Contains).Distinct().ToArray();
        var expanded = ExpandToGroups(targets, singleDevice).Distinct().ToArray();
        if (mode == LayoutSelectionMode.Replace)
        {
            SetSelection(expanded, targets.LastOrDefault(), resetOrder: true);
            return;
        }

        var selected = SelectedItems.ToList();
        foreach (var item in expanded)
        {
            if (mode == LayoutSelectionMode.Toggle && selected.Remove(item))
            {
                continue;
            }
            if (!selected.Contains(item))
            {
                selected.Add(item);
            }
        }

        var primary = targets.LastOrDefault(selected.Contains)
            ?? (_selectedItem is not null && selected.Contains(_selectedItem) ? _selectedItem : selected.LastOrDefault());
        SetSelection(selected, primary);
    }

    // 선택에 축 없이 들어 있는 축 장착 카메라가 있으면 X 이동은 막는다(spec5:674).
    public bool HasXLockedMountedCameraSelected
    {
        get
        {
            var selected = SelectedItems;
            return selected.Any(item => LayoutSelectionEditingWorkflow.IsXLockedMountedCamera(item, selected, Definition?.Components));
        }
    }

    // 안내 띠 "장착된 카메라: …"는 주 선택이 축 장착 카메라일 때만 보인다(spec5:658).
    public bool IsMountedCameraPrimarySelected =>
        SelectedItem is { } primary && LayoutSelectionEditingWorkflow.IsXLockedMountedCamera(primary, SelectedItems, Definition?.Components);

    public bool BeginSelectionDrag() =>
        _selectionEditingWorkflow.BeginSelectionDrag(SelectedItems, IsEditable && !HasLockedSelection, Definition?.Components);

    public bool UpdateSelectionDrag(double deltaX, double deltaY)
    {
        var previousRevision = PlacementRevision;
        var updated = ApplyDefinitionUpdate(() => _selectionEditingWorkflow.UpdateSelectionDrag(
            deltaX,
            deltaY,
            SelectedItem,
            SnapStep > 0,
            SnapStep,
            NotifyPlacementPositionChanged));
        if (_isDragHintActive != updated)
            SetDragHintActive(updated);
        else if (PlacementRevision != previousRevision)
            OnPropertyChanged(nameof(HintDraggingText));
        return updated;
    }

    // 안내 줄 네 상태(spec5:657-660): 선택 없음 · 장치 선택 · 끄는 중 · 고르는 중. 끄는 중은 실제로 끌어 움직이는 동안만이다.
    private bool _isDragHintActive;
    public bool IsHintDragging => _isDragHintActive && !IsHintPicking;
    // 고르는 중(선택한 부품의 [장면에서 고르기])에는 다른 상태 문구를 모두 숨긴다. 문구는 ScenePickSession.Hint(spec5:660).
    public bool IsHintPicking => _selectedComponentEditor?.PickSession is not null;
    public string HintPickingText => _selectedComponentEditor?.PickSession?.Hint ?? string.Empty;
    // 끄는 중 안내 줄에는 장착 카메라 항목이 없다(spec5:659).
    public bool IsHintMountedCameraVisible => IsMountedCameraPrimarySelected && !_isDragHintActive && !IsHintPicking;
    public bool IsHintNoSelection => !HasSelection && !_isDragHintActive && !IsHintPicking;
    public bool IsHintDeviceSelected => HasSelection && !_isDragHintActive && !IsHintPicking;

    public string HintNoSelectionText => OpenVisionLanguageService.T(
        "Hint.NoSelection4",
        "장치 클릭: 선택 · 장치 끌기: 이동 · 빈 곳 끌기: 회전 · Shift+빈 곳 끌기: 화면 이동 · 휠: 확대 · Ctrl+A: 모두 선택 · Home: 기본 보기",
        "Click device: select · Drag device: move · Drag empty: rotate · Shift+drag empty: pan · Wheel: zoom · Ctrl+A: select all · Home: default view");

    // 〈격자 스냅 값〉: 스냅이 꺼져 있으면 1 mm.
    public string HintDeviceSelectedText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T(
            "Hint.DeviceSelected4",
            "화살표: {0} mm 이동 (Shift ×10) · Ctrl+D: 복제 · 끌기: 이동 · Shift+끌기: 한 축으로만 · Delete: 삭제 · Ctrl+Z: 실행 취소 · Ctrl+Y: 다시 하기 · F: 맞춤 · Ctrl+A: 모두 선택 · Esc: 선택 해제",
            "Arrows: move {0} mm (Shift ×10) · Ctrl+D: duplicate · Drag: move · Shift+drag: one axis only · Delete: remove · Ctrl+Z: undo · Ctrl+Y: redo · F: fit · Ctrl+A: select all · Esc: deselect"),
        ArrowStep);

    // 장치 선택 줄 화면 문구: 축 장착 카메라면 맨 앞에 "장착된 카메라: …"를 " · "로 이어 한 줄로 만든다(spec5:656, 658).
    public string HintDeviceLineText => IsHintMountedCameraVisible
        ? OpenVisionLanguageService.Tr("장착된 카메라: 끌면 Y만 이동 (X는 축을 따름)") + " · " + HintDeviceSelectedText
        : HintDeviceSelectedText;

    public string HintDraggingText
    {
        get
        {
            var primary = SelectedItem;
            return string.Format(
                CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T(
                    "Hint.Dragging",
                    "X {0} · Y {1} mm · Shift: 한 축으로만 · Esc: 취소",
                    "X {0} · Y {1} mm · Shift: one axis only · Esc: cancel"),
                (int)Math.Round(primary?.CurrentX ?? 0, MidpointRounding.AwayFromZero),
                (int)Math.Round(primary?.CurrentY ?? 0, MidpointRounding.AwayFromZero));
        }
    }

    private void SetDragHintActive(bool active)
    {
        if (_isDragHintActive != active)
        {
            _isDragHintActive = active;
            OnPropertyChanged(nameof(SceneGuides));
        }
        OnPropertyChanged(nameof(HintDraggingText));
        NotifyHintStateChanged();
    }

    private void NotifyHintStateChanged()
    {
        OnPropertyChanged(nameof(IsHintDragging));
        OnPropertyChanged(nameof(IsHintPicking));
        OnPropertyChanged(nameof(HintPickingText));
        OnPropertyChanged(nameof(IsHintMountedCameraVisible));
        OnPropertyChanged(nameof(IsHintNoSelection));
        OnPropertyChanged(nameof(IsHintDeviceSelected));
        OnPropertyChanged(nameof(HintDeviceSelectedText));
        OnPropertyChanged(nameof(HintDeviceLineText));
        NotifyGroupHintChanged();
    }

    internal (string Name, int Count, double DeltaX, double DeltaY)? GetSelectionDragMove() =>
        _selectionEditingWorkflow.GetSelectionDragMove(SelectedItem) is var (item, count, dx, dy)
            ? (item.Name, count, dx, dy)
            : null;

    private void PreviewSelectedConveyor()
    {
        if (!IsLineAlignmentActive) return;
        if (IsSingleConveyorSelected && SelectedItem is { } item)
            PreviewLineEnds(item, item.CurrentX, item.CurrentY, item.CurrentX, item.CurrentY);
        else LinePreview = null;
    }

    internal void PreviewLineEnds(LayoutItem item, double startX, double startY, double dropX, double dropY)
    {
        var choices = PlanConveyorSnaps(item, startX, startY, dropX, dropY);
        if (choices.Length == 0)
        {
            LinePreview = null;
            return;
        }

        // 순위가 달라져도 직접 고른 기준과 끝이 범위 안에 있는 동안은 유지한다.
        var pinned = LinePreview is { Pinned: true } previous && previous.Candidate.Item == item
            ? Array.FindIndex(choices, plan => plan.Anchor == previous.Candidate.Anchor && plan.RailOffset == previous.Candidate.RailOffset)
            : -1;
        LinePreview = new LineAlignmentPreview(choices, Math.Max(0, pinned), pinned >= 0);
    }

    internal void CycleLineAnchor(int step)
    {
        if (LinePreview is not { Choices.Length: > 1 } current) return;
        var count = current.Choices.Length;
        LinePreview = new LineAlignmentPreview(current.Choices, (current.Index + step + count) % count, true);
    }

    internal ConveyorSnapCandidate[] PlanConveyorSnaps(LayoutItem item, double startX, double startY, double dropX, double dropY)
    {
        if (_project is null || Definition is null || !IsEditable || _disposed || _placementLocks.Contains(item.Id)) return [];
        var drag = _selectionEditingWorkflow.GetSelectionDragMove(item);
        // ‘끝 맞춤’과 적용 직전 재확인은 마우스 끌기가 없어도 선택한 한 대만 검사한다.
        if (drag is { Count: not 1 }) return [];
        if (drag is null && (!IsLineAlignmentActive || !IsSingleConveyorSelected || !ReferenceEquals(item, SelectedItem) ||
            !SceneItems.Contains(item))) return [];
        return LayoutSelectionEditingWorkflow.PlanConveyorSnaps(_project, Definition, item, startX, startY,
            dropX, dropY, item.CurrentX, item.CurrentY, IsLineAlignmentActive);
    }

    internal ConveyorSnapCandidate[] SuggestPlacements()
    {
        if (_disposed || !IsEditable || HasLockedSelection || _project is null || Definition is null || IsHintPicking || IsHintDragging ||
            SelectedComponentEditor?.HasPendingInspectorDraft == true || SelectionCount != 1 || SelectedItem is not { } item) return [];
        return _selectionEditingWorkflow.SuggestPlacements(_project, Definition, SceneItems, item);
    }

    internal bool ApplyConveyorSnap(ConveyorSnapCandidate plan)
    {
        var item = plan.Item;
        if (_disposed || !IsEditable || HasLockedSelection || _project is null || !ReferenceEquals(SelectedItem, item) ||
            item.Component is not { } component || item.CurrentX != plan.StartX || item.CurrentY != plan.StartY) return false;
        var device = _project.Devices.FirstOrDefault(device => device.Id == component.BehaviorBindingId);
        var rail = plan.AxisId is null ? plan.Anchor : null;
        bool adjustsSensor = rail is not null && device?.Sensor is { } sensor &&
            (sensor.DetectionCenterY != rail.Transform.Y || item.CurrentHeight != rail.Size.Height);
        bool linksFeeder = rail is not null && component.Kind == LayoutComponentKind.FeedPosition && component.MaterialConveyorId != rail.Id;
        if (item.CurrentX == plan.X && item.CurrentY == plan.Y && !adjustsSensor && !linksFeeder && plan.AxisId is null) return false;

        ApplyDefinitionUpdate(() =>
        {
            item.SetCurrentX(plan.X, snapToGrid: false);
            item.SetCurrentY(plan.Y, snapToGrid: false);
            if (device?.Sensor is { } targetSensor)
            {
                if (rail is not null)
                {
                    targetSensor.DetectionCenterY = rail.Transform.Y;
                    item.CurrentHeight = rail.Size.Height;
                }
                else _selectionEditingWorkflow.ShiftSensorCenterBy(item, plan.Y - plan.StartY);
            }
            if (linksFeeder) component.MaterialConveyorId = rail!.Id;
            if (device?.Camera is { } camera)
            {
                _selectionEditingWorkflow.ShiftCameraLookBy(item, plan.Y - plan.StartY);
                if (plan is { AxisId: { } axisId, Anchor: { } stage })
                {
                    component.MountedOnComponentId = stage.Id;
                    var geometry = camera.Geometry ?? new CameraGeometryDefinition(
                        camera.NumericalInput?.FieldOfView ?? 120, camera.NumericalInput?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfView ?? 120,
                        camera.SingleImageSource?.Width ?? 128, camera.SingleImageSource?.Height ?? 128, null, 0, 0);
                    camera.Geometry = geometry with { AxisId = axisId, OffsetX = plan.AxisOffsetX };
                }
            }
        });
        NotifyPlacementApplied();
        return true;
    }

    internal bool IsPositionChange { get; private set; }

    internal void RestoreSelectedPositions(IReadOnlyList<(LayoutItem Item, double X, double Y)> positions, Action refresh)
    {
        IsPositionChange = true;
        try
        {
            ApplyDefinitionUpdate(() =>
            {
                foreach (var (item, x, y) in positions)
                {
                    item.SetCurrentX(x, snapToGrid: false);
                    item.SetCurrentY(y, snapToGrid: false);
                }
            });
            _selectedComponentEditor?.Validate();
            NotifyPlacementPositionChanged();
            OnPropertyChanged(nameof(SceneGuides));
            refresh();
        }
        finally { IsPositionChange = false; }
    }

    public bool CompleteSelectionDrag()
    {
        var changed = _selectionEditingWorkflow.CompleteSelectionDrag();
        SetDragHintActive(false);
        if (changed)
        {
            _selectedComponentEditor?.Validate();
            IsPositionChange = true;
            try { DefinitionChanged?.Invoke(this, EventArgs.Empty); }
            finally { IsPositionChange = false; }
        }
        return changed;
    }

    /// <summary>DefinitionChanged가 올 때마다 늘어난다. 끌기 뒤 다른 수정이 있었는지 비교하는 데 쓴다(spec5:611).</summary>
    internal int EditRevision { get; private set; }

    /// <summary>
    /// 끌어 옮긴 장치들의 한 축(X 또는 Y)만 끌기 전 값으로 되돌린다. DefinitionChanged를 한 번만 올려 실행 취소 기록이 한 건이 된다.
    /// </summary>
    internal bool RestoreDragAxis(IEnumerable<(LayoutItem Item, double X, double Y)> starts, bool restoreX)
    {
        if (!IsEditable || starts.Any(start => _placementLocks.Contains(start.Item.Id))) return false;
        var changed = false;
        ApplyDefinitionUpdate(() =>
        {
            foreach (var (item, x, y) in starts)
            {
                if (!SceneItems.Contains(item)) continue;
                if (restoreX && item.CurrentX != x) { item.SetCurrentX(x, snapToGrid: false); changed = true; }
                if (!restoreX && item.CurrentY != y)
                {
                    var movedBack = y - item.CurrentY;
                    item.SetCurrentY(y, snapToGrid: false);
                    _selectionEditingWorkflow.ShiftSensorCenterBy(item, movedBack); // 센서는 감지 중심도 같은 만큼 되돌린다
                    _selectionEditingWorkflow.ShiftCameraLookBy(item, movedBack); // 카메라는 보는 점도 같은 만큼 되돌린다
                    changed = true;
                }
            }
        });
        if (changed) DefinitionChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public void CancelSelectionDrag()
    {
        LinePreview = null;
        ApplyDefinitionUpdate(_selectionEditingWorkflow.CancelSelectionDrag);
        if (_isDragHintActive)
        {
            SetDragHintActive(false);
            NotifyPlacementPositionChanged();
        }
    }

    public bool BeginSelectionTransform(LayoutTransformHandle handle) =>
        _selectionEditingWorkflow.BeginSelectionTransform(SelectedItems, handle, IsEditable && !HasLockedSelection);

    public bool UpdateSelectionTransform(
        double pointerX,
        double pointerY,
        bool preserveAspectRatio = false) =>
        ApplyDefinitionUpdate(() => _selectionEditingWorkflow.UpdateSelectionTransform(
            pointerX,
            pointerY,
            SnapStep > 0,
            SnapStep,
            preserveAspectRatio));

    public bool CompleteSelectionTransform()
    {
        var changed = _selectionEditingWorkflow.CompleteSelectionTransform();
        if (changed)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    public void CancelSelectionTransform() =>
        ApplyDefinitionUpdate(_selectionEditingWorkflow.CancelSelectionTransform);

    /// <summary>화살표 이동의 DefinitionChanged를 알리는 동안만 true. 기록 쪽이 연달아 누르기를 묶을지 판단한다.</summary>
    internal bool IsNudgeInProgress { get; private set; }

    /// <summary>화살표 키 이동. 속성 패널 Nudge와 같이 연달아 누르기를 실행 취소 한 건으로 묶는다.</summary>
    public bool NudgeBy(double deltaX, double deltaY)
    {
        IsNudgeInProgress = true;
        try { return MoveSelectionBy(deltaX, deltaY); }
        finally { IsNudgeInProgress = false; }
    }

    public bool NudgeSelection(string direction)
    {
        if (!IsEditable || HasLockedSelection) return false;
        var changed = ApplyDefinitionUpdate(() => _selectionEditingWorkflow.NudgeSelection(
            SelectedItems,
            direction,
            SnapStep > 0,
            SnapStep));
        if (changed)
        {
            IsNudgeInProgress = true;
            try { DefinitionChanged?.Invoke(this, EventArgs.Empty); }
            finally { IsNudgeInProgress = false; }
        }
        return changed;
    }

    public bool MoveSelectionBy(double deltaX, double deltaY)
    {
        if (!IsEditable || HasLockedSelection) return false;
        var changed = ApplyDefinitionUpdate(() => _selectionEditingWorkflow.MoveSelectionBy(
            SelectedItems,
            deltaX,
            deltaY,
            IsEditable));
        if (changed)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    internal bool ApplySelectedPlacementDraft(LayoutItem item, LayoutPlacementDraft draft)
    {
        if (!IsEditable || HasLockedSelection || !ReferenceEquals(_inspectorItem, item) || item.Component is null)
        {
            return false;
        }

        var changed = item.CurrentName != draft.Name || item.CurrentX != draft.PositionX || item.CurrentY != draft.PositionDepth ||
            item.CurrentVerticalBaseElevation != draft.BaseElevation || item.CurrentRotationDegrees != draft.RotationDegrees ||
            item.CurrentWidth != draft.FootprintWidth || item.CurrentHeight != draft.FootprintDepth ||
            draft.ApplyVerticalHeight && item.VerticalHeight != draft.VerticalHeight || draft.ApplyUnitAssignment && item.CurrentUnitId != draft.UnitId;
        if (!changed)
        {
            return true;
        }

        // spec5:616: 이름이 바뀌면 이 장치를 대상으로 하는 스텝 이름 안의 옛 이름도 같은 실행 취소 한 단계로 바꾼다. 기록은 변경 뒤에 만들어지므로 변경 전 시퀀스 조각을 미리 넘긴다.
        var oldName = item.CurrentName;
        var renamedSteps = 0;
        using (oldName != draft.Name && EditHistory.PendingSequenceBefore is null
            ? EditHistory.BeginEdit(EditHistory.PendingEditName, _project) : null)
        {
        ApplyDefinitionUpdate(() =>
        {
            item.CurrentName = draft.Name;
            if (_project is not null && oldName != item.CurrentName && !string.IsNullOrEmpty(oldName))
            {
                // 스텝 대상은 보통 장치가 가진 채널(do.conveyor-1.run 등)이므로 장치 ID · 부품 ID와 함께 장치 채널도 이 장치를 대상으로 본다.
                var deviceChannels = _project.Devices.FirstOrDefault(device => !string.IsNullOrEmpty(item.CurrentBehaviorBindingId) && device.Id == item.CurrentBehaviorBindingId)?.ChannelIds ?? [];
                foreach (var step in _project.Sequences.SelectMany(sequence => sequence.Steps))
                {
                    if ((step.TargetId == item.Id || !string.IsNullOrEmpty(item.CurrentBehaviorBindingId) && step.TargetId == item.CurrentBehaviorBindingId || deviceChannels.Contains(step.TargetId)) && step.Name.Contains(oldName, StringComparison.Ordinal))
                    {
                        step.Name = step.Name.Replace(oldName, item.CurrentName, StringComparison.Ordinal);
                        renamedSteps++;
                    }
                }
            }
            if (draft.ApplyUnitAssignment) item.CurrentUnitId = draft.UnitId;
            _selectionEditingWorkflow.ShiftCameraLookBy(item, draft.PositionDepth - item.CurrentY);
            item.SetCurrentX(draft.PositionX, snapToGrid: false);
            item.SetCurrentY(draft.PositionDepth, snapToGrid: false);
            item.CurrentRotationDegrees = draft.RotationDegrees;
            item.CurrentWidth = draft.FootprintWidth;
            item.CurrentHeight = draft.FootprintDepth;
            item.CurrentVerticalBaseElevation = draft.BaseElevation;
            if (draft.ApplyVerticalHeight) item.CurrentVerticalHeight = draft.VerticalHeight;
        });
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
        // spec5:867 R5A1: 이름만 바뀌고 ID는 그대로이므로, 이름에 ID가 남은 스텝이 있으면 알림을 R5D4 알림 뒤에 이어 붙인다.
        string? idKept = oldName != item.CurrentName && !string.IsNullOrEmpty(item.Id) && _project is not null && _project.Sequences.SelectMany(sequence => sequence.Steps).Any(step => step.Name.Contains(item.Id, StringComparison.Ordinal))
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5A1.IdKept"), item.Id) : null;
        string? renamedNotice = renamedSteps > 0 ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5D4.RenameWithSteps"), oldName, item.CurrentName, renamedSteps) : null;
        if (renamedNotice is not null || idKept is not null) StatusNotice?.Invoke(string.Join(" · ", new[] { renamedNotice, idKept }.Where(text => text is not null)));
        return true;
    }

    internal bool ApplySelectedAxisDriveDraft(LayoutItem item, VirtualAxisDefinition axis, double min, double max, double home, double speed)
    {
        if (!IsEditable || !ReferenceEquals(_inspectorItem, item) || item.Component is null ||
            _project?.Axes.Contains(axis) != true || item.CurrentBehaviorBindingId != axis.Id)
        {
            return false;
        }

        if (axis.SoftLimitMin == min && axis.SoftLimitMax == max && axis.HomePosition == home && axis.MaxVelocity == speed)
        {
            return true;
        }

        ApplyDefinitionUpdate(() =>
        {
            axis.SoftLimitMin = min;
            axis.SoftLimitMax = max;
            axis.HomePosition = home;
            axis.MaxVelocity = speed;
        });
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool ApplySelectedSettingsDraft(LayoutItem item, Action update)
    {
        if (!IsEditable || HasLockedSelection || _disposed || !ReferenceEquals(_inspectorItem, item)) return false;
        ApplyDefinitionUpdate(update);
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool AlignSelection(LayoutSelectionAlignment alignment)
    {
        if (!IsEditable || HasLockedSelection) return false;
        var changed = ApplyDefinitionUpdate(() => _selectionEditingWorkflow.AlignSelection(
            SelectedItems,
            SelectedItem,
            alignment));
        if (changed)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    internal LayoutAlignmentReview? PlanAlignment(LayoutSelectionAlignment alignment, LayoutAlignmentInput? input = null)
    {
        if (_disposed || !IsEditable || HasLockedSelection || _project is null || Definition is null || IsHintPicking ||
            SelectedComponentEditor?.HasPendingInspectorDraft == true) return null;
        var review = _selectionEditingWorkflow.PlanAlignment(_project, Definition, SceneItems, SelectedItems, SelectedItem, alignment, input);
        if (review is not { CanApply: true }) return review;
        var moved = review.Rows.Where(row => row.StartX != row.X || row.StartY != row.Y).Select(row => row.Item).ToArray();
        return review with { Message = review.Message + "\n\n" + LayoutPlacementImpact.Relationships(_project, this, moved) };
    }

    internal void ApplyAlignment(LayoutAlignmentReview review)
    {
        if (review.Rows.Any(row => _placementLocks.Contains(row.Item.Id))) return;
        ApplyDefinitionUpdate(() => _selectionEditingWorkflow.ApplyAlignment(review));
        NotifyPlacementApplied();
    }

    // 이동 미리보기와 확정된 위치를 시점 변경 없이 3D 장면에 반영한다.
    public int PlacementRevision { get; private set; }

    private void NotifyPlacementApplied()
    {
        DefinitionChanged?.Invoke(this, EventArgs.Empty);
        NotifyPlacementPositionChanged();
    }

    private void NotifyPlacementPositionChanged()
    {
        PlacementRevision++;
        OnPropertyChanged(nameof(PlacementRevision));
    }

    public bool CanChangeSelectionLayerOrder(LayoutLayerOrder order) =>
        _selectionEditingWorkflow.CanChangeSelectionLayerOrder(Items, SelectedItems, order);

    public bool ChangeSelectionLayerOrder(LayoutLayerOrder order)
    {
        var changed = ApplyDefinitionUpdate(() => _selectionEditingWorkflow.ChangeSelectionLayerOrder(
            Items,
            SelectedItems,
            order));
        if (changed)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    public void RefreshSequenceReferences()
    {
        OnPropertyChanged(nameof(SceneGuides));
        OnPropertyChanged(nameof(EquipmentOutlineStepTotal));
        OnPropertyChanged(nameof(EquipmentSelectionStepReferences));
        OnPropertyChanged(nameof(EquipmentSelectionStepsText));
    }

    public void RefreshLocalization()
    {
        if (_disposed)
        {
            return;
        }

        LibraryItems = CreateLibraryItems();
        OnPropertyChanged(nameof(LibraryItems));
        OnPropertyChanged(nameof(FilteredLibraryItems));
        OnPropertyChanged(nameof(HasNoLibrarySearchResults));
        OnPropertyChanged(nameof(SelectionSummaryText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        OnPropertyChanged(nameof(EquipmentSelectionIdText));
        OnPropertyChanged(nameof(EquipmentSelectionDetailText));
        OnPropertyChanged(nameof(SelectedOutlineIcon));
        OnPropertyChanged(nameof(HasSelectedOutlineIcon));
        NotifySelectedRowDraft();
        RefreshSequenceReferences();
        OnPropertyChanged(nameof(EquipmentOutlineCountText));
        OnPropertyChanged(nameof(EquipmentOutlineSelectionText));
        OnPropertyChanged(nameof(EquipmentScopeContextText));
        OnPropertyChanged(nameof(SceneViewToggleText));
        OnPropertyChanged(nameof(EquipmentSceneTitleText));
        NotifyEquipmentScopeChanged();
        RebuildUnitOverviewItems();
        SelectedComponentEditor?.RefreshLocalization();
        NotifyPlacementLock();
        BatchEdit?.RaiseAllPropertiesChanged();
        // 종류 칩 글(전체 · 센서 · 축 …)은 칩이 읽을 때 현재 언어로 만들므로 칩마다 다시 읽게 알린다.
        foreach (var chip in _equipmentOutlineKindChips) chip.RaiseAllPropertiesChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelSelectionDrag();
        CancelSelectionTransform();
        DetachItemHandlers();
        _selectedComponentEditor?.Dispose();
        _selectedComponentEditor = null;
        _inspectorItem = null;
        _selectionOrder.Clear();
    }

    private static IReadOnlyList<ComponentLibraryItem> CreateLibraryItems() =>
        new[]
        {
            new ComponentLibraryItem(
                LayoutComponentKind.MachineFrame,
                OpenVisionLanguageService.T("Layout.Library.MachineFrame.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Mechanics"),
                OpenVisionLanguageService.T("Layout.Library.MachineFrame.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.LinearStage,
                OpenVisionLanguageService.T("Layout.Library.LinearStage.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Motion"),
                OpenVisionLanguageService.T("Layout.Library.LinearStage.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.RotaryStage,
                OpenVisionLanguageService.T("Layout.Library.RotaryStage.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Motion"),
                OpenVisionLanguageService.T("Layout.Library.RotaryStage.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.DigitalSensor,
                OpenVisionLanguageService.T("Layout.Library.DigitalSensor.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Sensors"),
                OpenVisionLanguageService.T("Layout.Library.DigitalSensor.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.PneumaticCylinder,
                OpenVisionLanguageService.T("Layout.Library.PneumaticCylinder.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Actuators"),
                OpenVisionLanguageService.T("Layout.Library.PneumaticCylinder.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.Conveyor,
                OpenVisionLanguageService.T("Layout.Library.Conveyor.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Transport"),
                OpenVisionLanguageService.T("Layout.Library.Conveyor.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.Workpiece,
                OpenVisionLanguageService.T("Layout.Library.Workpiece.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Material"),
                OpenVisionLanguageService.T("Layout.Library.Workpiece.Description")),
            new ComponentLibraryItem(LayoutComponentKind.FeedPosition, OpenVisionLanguageService.T("MaterialFlow.FeedPosition"),
                OpenVisionLanguageService.T("Layout.Library.Category.Material"), OpenVisionLanguageService.T("MaterialFlow.FeedPositionHint")),
            new ComponentLibraryItem(LayoutComponentKind.ExitPosition, OpenVisionLanguageService.T("MaterialFlow.ExitPosition"),
                OpenVisionLanguageService.T("Layout.Library.Category.Material"), OpenVisionLanguageService.T("MaterialFlow.ExitPositionHint")),
            new ComponentLibraryItem(
                LayoutComponentKind.DigitalIo,
                OpenVisionLanguageService.T("Properties.Value.DigitalIo"),
                OpenVisionLanguageService.T("Layout.Library.Category.Sensors"),
                OpenVisionLanguageService.T("Layout.Library.DigitalIo.Description")),
            new ComponentLibraryItem(
                LayoutComponentKind.Camera,
                OpenVisionLanguageService.T("Layout.Library.Camera.Name"),
                OpenVisionLanguageService.T("Layout.Library.Category.Vision"),
                OpenVisionLanguageService.T("Layout.Library.Camera.Description"))
        };

    /// <summary>
    /// 시안 "장치 추가" 대화상자의 카드 목록(분류 순서 그대로). 대화상자가 쓰고, 오른쪽 팔레트가 나중에 같은 목록을 쓴다.
    /// Kind가 null이거나 앱 라이브러리(EquipmentComponentLibraryItems)에 같은 Kind · PresetId가 없으면 카드는 꺼진다.
    /// </summary>
    internal static IReadOnlyList<DeviceCardSpec> DeviceCardCatalog { get; } =
        new DeviceCardSpec[]
        {
            new("축", "서보 축", "서보 모터·드라이버로 목표 위치까지 이동(소프트 리밋·속도·티칭 위치)", "studio.axis", LayoutComponentKind.LinearStage),
            new("축", "스텝 축", "스텝 모터·드라이버 축(저속·개루프)", "studio.axis", LayoutComponentKind.LinearStage, PresetId: "axis-step"),
            new("축", "리니어 모터 축", "리니어 모터 축(고속·긴 행정)", "studio.axis", LayoutComponentKind.LinearStage, PresetId: "axis-linear"),
            new("축", "회전 축(θ)", "각도 위치결정 축(값은 도 단위로 읽음)", "studio.axis", LayoutComponentKind.RotaryStage, PresetId: "axis-rot"),
            new("축", "픽 앤 플레이스 로봇", "티칭 점 사이를 이동하고 그리퍼로 제품을 옮김(점마다 이동 명령 출력 · 위치 도달 · 그리퍼 닫기 · 그리퍼 감지)", "studio.robot", LayoutComponentKind.Robot, PresetId: "robot"),
            new("액추에이터", "공압 실린더", "솔레노이드 밸브 출력으로 전진·후진, 리드 스위치로 완료 확인", "studio.cylinder", LayoutComponentKind.PneumaticCylinder),
            new("액추에이터", "전동 실린더", "모터식 실린더(속도 설정)", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "cyl-electric"),
            new("액추에이터", "그리퍼", "닫기 명령 출력, 닫힘·열림 확인 입력", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "gripper"),
            new("액추에이터", "진공 흡착", "진공 ON 출력, 진공 압력 확인 입력", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "vacuum"),
            new("액추에이터", "스토퍼", "상승 명령 출력, 상승·하강 확인 입력", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "stopper"),
            new("액추에이터", "푸셔", "제품을 옆으로 밀어내는 실린더", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "pusher"),
            new("액추에이터", "클램프", "클램프 명령 출력, 클램프·해제 확인 입력", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "clamp"),
            new("센서", "광전 센서", "감지 영역에 제품이 들어오면 ON 지연 뒤 감지 ON", "studio.sensor", LayoutComponentKind.DigitalSensor),
            new("센서", "근접 센서", "짧은 감지 영역, 짧은 지연", "studio.sensor", LayoutComponentKind.DigitalSensor, PresetId: "sens-prox"),
            new("센서", "광파이버 센서", "아주 짧은 감지 영역", "studio.sensor", LayoutComponentKind.DigitalSensor, PresetId: "sens-fiber"),
            new("센서", "리미트 스위치", "접점 입력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "sens-limit"),
            new("센서", "원점 센서", "원점 입력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "sens-home"),
            new("센서", "압력·진공 스위치", "압력 도달 입력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "sens-press"),
            new("센서", "압력 센서(아날로그)", "압력 값(bar) 입력과 도달 신호(값 ≥ 도달 기준)", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "sens-press-an"),
            new("이송", "벨트 컨베이어", "이송 출력 ON이면 위의 제품을 이송(속도·길이)", "studio.conveyor", LayoutComponentKind.Conveyor),
            new("이송", "롤러 컨베이어", "롤러로 이송", "studio.conveyor", LayoutComponentKind.Conveyor, PresetId: "conv-roller"),
            new("이송", "타이밍벨트 컨베이어", "타이밍벨트 이송(고속)", "studio.conveyor", LayoutComponentKind.Conveyor, PresetId: "conv-timing"),
            new("이송", "장거리 컨베이어", "4.5 m 장거리 이송(대형 설비, 장면 축척 막대로 크기 확인)", "studio.conveyor", LayoutComponentKind.Conveyor, PresetId: "conv-long"),
            new("이송", "투입 위치", "투입 스텝이 제품을 놓는 위치(컨베이어에 연결)", "studio.feeder", LayoutComponentKind.FeedPosition),
            new("이송", "배출 위치", "배출 스텝이 영역 안 제품을 내보내는 위치(OK/NG 경로)", "studio.exit", LayoutComponentKind.ExitPosition),
            new("이송", "회전 인덱스 테이블", "회전 명령 출력으로 한 칸 돌고 위치 도달 입력(분할 수·한 칸 회전 시간(인덱스)·반지름)", "studio.table", LayoutComponentKind.RotaryStage, PresetId: "table"),
            new("비전", "2D 에어리어 카메라", "촬영 스텝에서 2D 이미지(흑백 8비트 (Mono8))", "studio.camera2d", LayoutComponentKind.Camera, CameraInputKind: NumericalCameraInputKind.Image2D),
            new("비전", "라인스캔 카메라", "이송 중에 스캔 길이만큼 촬영(트리거 입력·스트로브 조명은 카메라 속성에서 연결) — 스트로브: 촬영 스텝 동안만 조명 출력을 켜고 스텝이 끝나면 끕니다. 상시: 실행 내내 켜져 있어야 합니다(꺼져 있으면 어두운 이미지).", "studio.camera2d", LayoutComponentKind.Camera, PresetId: "cam-line"),
            new("비전", "3D 프로파일 센서", "촬영 스텝에서 높이맵(Float32)", "studio.camera3d", LayoutComponentKind.Camera, CameraInputKind: NumericalCameraInputKind.HeightMap3D),
            new("비전", "조명", "점등 출력 1점(카메라 속성에서 조명으로 연결: 스트로브·상시) — 스트로브: 촬영 스텝 동안만 조명 출력을 켜고 스텝이 끝나면 끕니다. 상시: 실행 내내 켜져 있어야 합니다(꺼져 있으면 어두운 이미지).", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "light"),
            new("비전", "외부 트리거 입력", "트리거 입력 1점(카메라 속성에서 HW 트리거 입력으로 연결)", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "trigger"),
            new("표시·출력", "디지털 I/O", "출력 1점·입력 1점", "studio.io", LayoutComponentKind.DigitalIo),
            new("표시·출력", "타워램프", "점등 출력 3점(적·황·녹)", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "tower"),
            new("표시·출력", "부저", "울림 출력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "buzzer"),
            new("표시·출력", "솔레노이드 밸브", "밸브 출력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "valve"),
            new("표시·출력", "릴레이 출력", "접점 출력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "relay"),
            new("범용", "범용 액추에이터", "동작 명령 출력 → 소요 시간 → 동작 완료 입력(어떤 장비든 이 모델로)", "studio.cylinder", LayoutComponentKind.PneumaticCylinder, PresetId: "gen-act"),
            new("범용", "범용 센서", "감지 영역·지연만 정하는 센서", "studio.sensor", LayoutComponentKind.DigitalSensor, PresetId: "gen-sens"),
            new("범용", "범용 디지털 출력", "출력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "gen-out"),
            new("범용", "범용 디지털 입력", "입력 1점", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "gen-in"),
            new("범용", "I/O 점 블록", "점 목록(출력·입력·아날로그 입력)을 가진 범용 장치(기본: 출력 2·입력 2)", "studio.iox", LayoutComponentKind.DigitalIo, PresetId: "iox"),
        }.Where(card => card.PresetId != "cam-line" || OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable).ToArray();

    private IReadOnlyList<ComponentLibraryItem> FilterLibraryItems()
    {
        var searchText = _librarySearchText.Trim();
        if (searchText.Length == 0)
        {
            return LibraryItems;
        }

        return LibraryItems.Where(item =>
                (item.Kind == LayoutComponentKind.LinearStage
                    && "axis".Contains(searchText, StringComparison.OrdinalIgnoreCase)) ||
                item.Kind.ToString().Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                item.Name.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                item.Category.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                item.Description.Contains(searchText, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
    }

    private void SetSelection(IEnumerable<LayoutItem> items, LayoutItem? primary, bool resetOrder = false)
    {
        ThrowIfDisposed();
        var requested = items.Where(_itemMembership.Contains).Distinct().ToArray();
        var selected = requested.ToHashSet();
        if (primary is not null && !selected.Contains(primary))
        {
            primary = null;
        }

        if ((!selected.SetEquals(_selectionOrder) || !ReferenceEquals(primary, _selectedItem)) &&
            !TryResolvePendingPlacementDraft()) return;

        if (resetOrder)
        {
            _selectionOrder.Clear();
        }
        _selectionOrder.RemoveAll(item => !selected.Contains(item));
        foreach (var item in requested)
        {
            if (!_selectionOrder.Contains(item))
            {
                _selectionOrder.Add(item);
            }
        }

        _isUpdatingSelection = true;
        try
        {
            foreach (var item in _items)
            {
                item.IsSelected = selected.Contains(item);
            }
        }
        finally
        {
            _isUpdatingSelection = false;
        }

        SetPrimarySelection(primary ?? _items.LastOrDefault(selected.Contains));
        NotifySelectionChanged();
    }

    /// <remarks>장면에서 장치 끌기를 시작할 때(시안 v24 V9-b)도 부른다. 고른 장치가 바뀌지 않아도 끌면 위치가 바뀌기 때문이다.</remarks>
    internal bool TryResolvePendingPlacementDraft()
    {
        var editor = _selectedComponentEditor;
        return editor is null || !editor.HasPendingInspectorDraft ||
            (_resolvePendingPlacementDraft?.Invoke() == true && !editor.HasPendingInspectorDraft);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (args.PropertyName is nameof(LayoutItem.CurrentUnitId) or nameof(LayoutItem.UnitId))
        {
            OnPropertyChanged(nameof(SceneItems));
            RebuildUnitOverviewItems();
        }
        else if (args.PropertyName is nameof(LayoutItem.CurrentName) or nameof(LayoutItem.Name))
        {
            RefreshEquipmentOutline();
            OnPropertyChanged(nameof(EquipmentSelectionNameText));
        }
        else if (args.PropertyName is nameof(LayoutItem.CurrentX) or nameof(LayoutItem.CurrentWidth)
            && sender is LayoutItem { Component.Kind: LayoutComponentKind.Conveyor or LayoutComponentKind.DigitalSensor or LayoutComponentKind.DigitalIo } item)
        {
            var row = _equipmentOutlineDevices.FirstOrDefault(part => ReferenceEquals(part.Item, item));
            row?.UpdateKindSummary(BuildOutlineKindSummary(item, item.Component.Kind));
        }

        if (_isUpdatingSelection || args.PropertyName != nameof(LayoutItem.IsSelected))
        {
            return;
        }

        var changedItem = sender as LayoutItem;
        if (changedItem?.IsSelected == true && !_selectionOrder.Contains(changedItem))
        {
            _selectionOrder.Add(changedItem);
        }
        else if (changedItem?.IsSelected == false)
        {
            _selectionOrder.Remove(changedItem);
        }
        var primary = changedItem?.IsSelected == true
            ? changedItem
            : _selectedItem?.IsSelected == true
                ? _selectedItem
                : _items.LastOrDefault(item => item.IsSelected);
        SetPrimarySelection(primary);
        NotifySelectionChanged();
    }

    private void SetPrimarySelection(LayoutItem? value)
    {
        if (_disposed)
        {
            return;
        }

        SetProperty(ref _selectedItem, value, nameof(SelectedItem));
    }

    /// <summary>R5Z40 [NG 배출에 쓰기]를 실제로 처리하는 쪽(MainViewModel)이 채운다. 푸셔 부품 ID를 받는다.</summary>
    internal Func<string, bool>? UseForNgHandler { get; set; }
    /// <summary>축 스테이지 편집기의 위치 티칭 표를 만든다(시운전 모듈 기여). 없거나 null을 돌려주면 표와 "teach" 칸이 없다.</summary>
    internal Func<OpenVisionLab.MachineStudio.Extensibility.StudioAxisTeachingTarget, OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor?>? AxisTeachingFactory { get; set; }

    private void RefreshSelectedComponentEditor()
    {
        var first = _selectionOrder.FirstOrDefault(item => item.Component is not null);
        if (ReferenceEquals(_inspectorItem, first))
        {
            return;
        }

        if (_selectedComponentEditor is not null) _selectedComponentEditor.PropertyChanged -= OnSelectedEditorPropertyChanged;
        _selectedComponentEditor?.Dispose();
        _inspectorItem = first;
        _selectedComponentEditor = first?.Component is not null && _project is not null && _definition is not null
            ? new LayoutComponentEditorViewModel(
                _project,
                _definition,
                first,
                OnSelectedComponentDefinitionChanged,
                () => IsEditable && !_disposed && !HasLockedSelection && ReferenceEquals(_inspectorItem, first),
                ApplySelectedPlacementDraft,
                ApplySelectedAxisDriveDraft,
                update => ApplySelectedSettingsDraft(first, update),
                id => UseForNgHandler?.Invoke(id) ?? false,
                target => AxisTeachingFactory?.Invoke(target))
            {
                EditHistory = EditHistory,
                IsDragPreview = () => IsPositionChange || _selectionEditingWorkflow.IsDragging(first)
            }
            : null;
        if (_selectedComponentEditor is not null) _selectedComponentEditor.PropertyChanged += OnSelectedEditorPropertyChanged;
        OnPropertyChanged(nameof(SelectedComponentEditor));
        NotifySelectedRowDraft();
    }

    // 고르기 시작 · 끝은 편집기의 PickSession 변경으로만 알 수 있다(안내 줄 고르는 중 문구, spec5:660).
    private void OnSelectedEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LayoutComponentEditorViewModel.PickSession))
        {
            NotifyHintStateChanged();
            OnPropertyChanged(nameof(SceneGuides));
        }
        if (e.PropertyName == nameof(LayoutComponentEditorViewModel.HasPendingInspectorDraft))
        {
            BatchEdit?.Refresh();
            TogglePlacementLockCommand.RaiseCanExecuteChanged();
        }
        // 시안 v26 L03: 속성 칸 초안이 바뀌면 목록의 고른 행 아래 줄(청록 초안 값)도 바로 바뀐다.
        if (e.PropertyName is nameof(LayoutComponentEditorViewModel.DraftSummaryText) or nameof(LayoutComponentEditorViewModel.SettingsFields) or null)
            NotifySelectedRowDraft();
    }

    /// <summary>시안 v26 L03: 고른 장치 한 대의 적용 전 초안 요약. 목록 행 아래 줄에 청록으로 보인다. 여러 대를 골랐거나 초안이 없으면 빈 문자열.</summary>
    public string SelectedRowDraftText => SelectionCount == 1 ? _selectedComponentEditor?.DraftSummaryText ?? string.Empty : string.Empty;
    public bool HasSelectedRowDraft => SelectedRowDraftText.Length > 0;

    /// <summary>시안 v26 L03: 속성 열에서 포커스가 간 설정 칸. 목록의 고른 행 아래 줄이 그 칸 이름 · 값을 강조해 보인다. 속성 열 화면이 넣고 지운다.</summary>
    public EquipmentInspectorField? FocusedInspectorField
    {
        get => _focusedInspectorField;
        set { if (!ReferenceEquals(_focusedInspectorField, value)) { _focusedInspectorField = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasFocusedInspectorField)); } }
    }
    public bool HasFocusedInspectorField => _focusedInspectorField is not null;
    private EquipmentInspectorField? _focusedInspectorField;
    public bool AutoConnectDefaultSteps
    {
        get => LibraryDefaultSteps.AutoConnect;
        set
        {
            if (LibraryDefaultSteps.AutoConnect == value) return;
            LibraryDefaultSteps.AutoConnect = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DefaultStepsNote));
        }
    }

    public string DefaultStepsNote => OpenVisionLanguageService.T(AutoConnectDefaultSteps ? "QuickAdd.AutoOn" : "QuickAdd.AutoOff");

    internal sealed record InspectorFocus(bool IsEquipmentWorkspace, EquipmentInspectorField? Field);
    private ICommand? _focusInspectorFieldCommand;
    internal ICommand FocusInspectorFieldCommand => _focusInspectorFieldCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is InspectorFocus focus)
            FocusedInspectorField = focus.IsEquipmentWorkspace ? focus.Field : null;
    });

    /// <summary>시안 v26 L02: 고른 장치의 목록 행 아이콘(속성 머리도 같은 아이콘을 쓴다).</summary>
    public string SelectedOutlineIcon => SelectionCount == 1 && SelectedItem is { } selected
        ? EquipmentOutlineDevices.FirstOrDefault(part => ReferenceEquals(part.Item, selected))?.Icon ?? string.Empty : string.Empty;
    public bool HasSelectedOutlineIcon => SelectedOutlineIcon.Length > 0;

    private void NotifySelectedRowDraft()
    {
        OnPropertyChanged(nameof(SelectedRowDraftText));
        OnPropertyChanged(nameof(HasSelectedRowDraft));
    }

    private void NotifyEquipmentScopeChanged()
    {
        OnPropertyChanged(nameof(HasEquipmentUnitScopeSelection));
        OnPropertyChanged(nameof(HasEquipmentStationScopeSelection));
        OnPropertyChanged(nameof(HasEquipmentScopeSelection));
        OnPropertyChanged(nameof(EquipmentScopeName));
        OnPropertyChanged(nameof(EquipmentScopeId));
        OnPropertyChanged(nameof(EquipmentScopeNumber));
        OnPropertyChanged(nameof(EquipmentScopeIdTip));
        OnPropertyChanged(nameof(EquipmentScopeSymbol));
        OnPropertyChanged(nameof(EquipmentScopeNameCaption));
        OnPropertyChanged(nameof(EquipmentScopeStationCaption));
        OnPropertyChanged(nameof(EquipmentScopeStationName));
        OnPropertyChanged(nameof(EquipmentScopeHint));
        OnPropertyChanged(nameof(EquipmentUnitSequenceActionText));
        OnPropertyChanged(nameof(EquipmentUnitDeleteActionText));
        OnPropertyChanged(nameof(EquipmentScopeStepCaption));
        OnPropertyChanged(nameof(EquipmentScopeDeviceCountText));
        OnPropertyChanged(nameof(EquipmentScopeStepCountText));
    }

    private void NotifySelectionChanged()
    {
        if (IsLineAlignmentActive && _selectionEditingWorkflow.GetSelectionDragMove(SelectedItem) is { } drag &&
            (drag.Item != SelectedItem || drag.Count != SelectionCount)) CancelSelectionDrag();
        PreviewSelectedConveyor();
        RefreshSelectedComponentEditor();
        RefreshBatchEdit();
        NotifyPlacementLock();
        NotifyOutsideFilter();
        OnPropertyChanged(nameof(SelectedDeviceUnitSuffix));
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(IsSingleConveyorSelected));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasEquipmentPartSelection));
        OnPropertyChanged(nameof(HasMultipleSelection));
        OnPropertyChanged(nameof(IsMountedCameraPrimarySelected));
        OnPropertyChanged(nameof(SelectionSummaryText));
        OnPropertyChanged(nameof(EquipmentSelectionNameText));
        OnPropertyChanged(nameof(EquipmentSelectionIdText));
        OnPropertyChanged(nameof(EquipmentSelectionDetailText));
        OnPropertyChanged(nameof(SelectedOutlineIcon));
        OnPropertyChanged(nameof(HasSelectedOutlineIcon));
        NotifySelectedRowDraft();
        NotifyGroupsChanged();
        RefreshSequenceReferences();
        OnPropertyChanged(nameof(EquipmentOutlineSelectionText));
        OnPropertyChanged(nameof(IsEquipmentOverviewActive));
        NotifyHintStateChanged();
        NotifyEquipmentScopeChanged();
    }

    private void NotifySceneScopeChanged()
    {
        if (IsLineAlignmentActive) CancelSelectionDrag();
        ViewOptions.UpdateSimulationViewScope(_project);
        OnPropertyChanged(nameof(ActiveUnitId));
        OnPropertyChanged(nameof(ActiveStationId));
        OnPropertyChanged(nameof(IsEquipmentOverviewActive));
        NotifyEquipmentScopeChanged();
        OnPropertyChanged(nameof(IsUnitView));
        OnPropertyChanged(nameof(HasSceneScope));
        OnPropertyChanged(nameof(IsLargeOverview));
        OnPropertyChanged(nameof(SceneItems));
        OnPropertyChanged(nameof(SceneTitleText));
        OnPropertyChanged(nameof(EquipmentSceneTitleText));
        OnPropertyChanged(nameof(EquipmentScopeContextText));
        OnPropertyChanged(nameof(LargeOverviewTitleText));
        // Scope changes only affect the active markers. Replacing device groups here
        // detaches the row and its open keyboard context menu.
        _equipmentOutlineUnits = _equipmentOutlineUnits
            .Select(unit => unit with { IsActive = unit.UnitId is not null && unit.UnitId == _activeUnitId })
            .ToArray();
        _equipmentOutlineStations = _equipmentOutlineStations.Select(station => station with
        {
            IsActive = station.Id == _activeStationId,
            Units = _equipmentOutlineUnits.Where(unit => unit.StationId == station.Id).ToArray()
        }).ToArray();
        OnPropertyChanged(nameof(EquipmentOutlineUnits));
        OnPropertyChanged(nameof(EquipmentOutlineStations));
    }

    private void RebuildUnitOverviewItems()
    {
        if (_project is null)
        {
            _unitOverviewItems = Array.Empty<EquipmentUnitOverviewItem>();
        }
        else
        {
            var steps = _project.Sequences.SelectMany(sequence => sequence.Steps).ToArray();
            _unitOverviewItems = _project.Stations
                .SelectMany(station => station.Units.Select(unit =>
                {
                    var components = _items
                        .Where(item => string.Equals(item.UnitId, unit.Id, StringComparison.Ordinal))
                        .ToArray();
                    var ownedIds = new HashSet<string>(components.Select(component => component.Id), StringComparer.Ordinal);
                    foreach (var bindingId in components.Select(component => component.Component?.BehaviorBindingId)
                                 .Where(bindingId => !string.IsNullOrWhiteSpace(bindingId)))
                    {
                        ownedIds.Add(bindingId!);
                    }

                    var unitSequence = _project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id);
                    var actionCount = unitSequence is not null ? unitSequence.Steps.Count(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)) : steps.Count(step =>
                        ReferencesOwnedItem(step.TargetId, ownedIds)
                        || ReferencesOwnedItem(step.WorkpieceComponentId, ownedIds)
                        || ReferencesOwnedItem(step.ExpectedTargetId, ownedIds));
                    var countText = string.Format(
                        CultureInfo.CurrentCulture,
                        OpenVisionLanguageService.T(
                            "Equipment.LargeOverviewCount",
                            "{0}개 부품 / {1}개 동작",
                            "{0} components / {1} actions"),
                        components.Length,
                        actionCount);
                    return new EquipmentUnitOverviewItem(
                        unit.Id,
                        ScreenNames.ExampleLabel(_project, "Unit", unit.Id, unit.Name),
                        station.Id,
                        station.Name,
                        components.Length,
                        actionCount,
                        countText);
                }))
                .ToArray();
        }

        OnPropertyChanged(nameof(UnitOverviewItems));
        OnPropertyChanged(nameof(SelectedDeviceUnitSuffix));
        OnPropertyChanged(nameof(ReferenceUnitFrames));
        OnPropertyChanged(nameof(LargeOverviewTitleText));
        RefreshEquipmentOutline();
    }

    private void ShowOutlinePartUnit(LayoutItem item)
    {
        // 시안 133: 유닛이 하나뿐인 라인은 목록 선택으로 범위를 좁히지 않고 "전체 라인"을 유지한다.
        if (_activeUnitId is null && _activeStationId is null && (_project?.Stations.Sum(station => station.Units.Count) ?? 0) <= 1) return;
        var unitId = item.UnitId;
        if (unitId is not null && _project?.Stations.SelectMany(station => station.Units)
                .Any(unit => string.Equals(unit.Id, unitId, StringComparison.Ordinal)) == true)
        {
            ShowUnit(unitId);
        }
        else
        {
            ShowOverview();
        }
    }

    // 목록 줄 오른쪽 요약(시안 view-13). 값이 없는 종류는 빈 문자열을 돌려 기본 "X {x}" 요약을 쓴다. 숫자는 문화권과 무관하게 점 표기.
    // 숫자와 단위 사이는 한 칸 띄운다(속성 열 "200 mm/s"와 같은 표기, 시각 QA E-13 2026-12-05).
    private string BuildOutlineKindSummary(LayoutItem item, LayoutComponentKind kind)
    {
        static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        if (_project is null || item.Component is null) return string.Empty;
        var bindingId = item.Component.BehaviorBindingId;
        var device = _project.Devices.FirstOrDefault(candidate => string.Equals(candidate.Id, bindingId, StringComparison.Ordinal));
        switch (kind)
        {
            case LayoutComponentKind.Conveyor when device?.Conveyor is { } conveyor:
                return $"X {N(item.CurrentX - item.CurrentWidth / 2)} · {N(conveyor.SpeedUnitsPerSecond)} mm/s";
            case LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition:
                var location = $"X {N(item.CurrentX)}, Y {N(item.CurrentY)}";
                var carrier = Definition?.Components.FirstOrDefault(part => part.Id == item.Component.MaterialConveyorId);
                return string.IsNullOrWhiteSpace(carrier?.Name) ? location :
                    location + " · " + ScreenNames.ExampleLabel(_project, "Part", carrier.Id, carrier.Name);
            case LayoutComponentKind.DigitalSensor:
                return $"X {N(item.CurrentX)} · {OpenVisionLanguageService.Tr("폭")} {N(item.CurrentWidth)}";
            case LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage
                when _project.Axes.FirstOrDefault(axis => string.Equals(axis.Id, bindingId, StringComparison.Ordinal)) is { } axis:
                // 역할 실습 R1(웨이퍼, 2026-12-06): 회전 축도 "0~360 mm"로 보였다. 속성 칸 "목표 위치(deg)"와 같은 축 단위를 쓴다.
                return $"{N(axis.SoftLimitMin ?? 0)}~{N(axis.SoftLimitMax ?? 300)} {(string.IsNullOrWhiteSpace(axis.Unit) ? "mm" : axis.Unit.Trim())}";
            case LayoutComponentKind.Camera when device?.Camera is { } camera:
                var fov = camera.NumericalInput?.FieldOfView ?? 120;
                return $"{N(camera.Geometry?.FieldOfViewWidth ?? fov)}×{N(camera.Geometry?.FieldOfViewHeight ?? fov)} mm";
            case LayoutComponentKind.PneumaticCylinder when device?.Cylinder is { } cylinder:
                return $"{N(cylinder.Stroke)} mm · {(cylinder.ExtendDurationMilliseconds / 1000d).ToString("0.00", CultureInfo.InvariantCulture)} s";
            default:
                return string.Empty;
        }
    }

    private void RefreshEquipmentOutline()
    {
        var query = _equipmentOutlineSearchText.Trim();
        var unitLookup = _unitOverviewItems.ToDictionary(unit => unit.UnitId, StringComparer.Ordinal);
        var componentOrder = new Dictionary<LayoutComponentDefinition, int>();
        if (_definition is not null)
            for (var index = 0; index < _definition.Components.Count; index++) componentOrder.TryAdd(_definition.Components[index], index);
        // 시안 목록 꼬리표: 장치 꼬리표(CV · CAM …), 축에 묶인 스테이지는 project.Axes 순번(AX), 투입 · 배출 위치는 배치 문서 순번(FD · EX).
        // 장면 이름표(SceneChannelCodeResolver)와 같은 사전을 쓰고, 번호는 목록 필터와 관계없이 배치 문서 전체 순서로 센다.
        RecomputeLayoutDisplayTags();
        var displayTags = _layoutDisplayTags!;
        var parts = _items.Where(item => item.Component is not null).OrderBy(item => componentOrder.GetValueOrDefault(item.Component!, int.MaxValue)).Select(item =>
        {
            var kind = item.Component!.Kind;
            var heightMap = kind == LayoutComponentKind.Camera && _project?.Devices.FirstOrDefault(device => device.Id == item.Component.BehaviorBindingId)?.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D;
            var kindText = kind switch
            {
                LayoutComponentKind.Camera => OpenVisionLanguageService.T(heightMap ? "Equipment.OutlineCamera3D" : "Equipment.OutlineCamera2D"),
                LayoutComponentKind.DigitalSensor => OpenVisionLanguageService.T("Properties.Sensor"),
                LayoutComponentKind.PneumaticCylinder => OpenVisionLanguageService.T("Properties.Cylinder"),
                // 시안 "하드웨어 종류" 칸은 컨베이어를 라이브러리 카드 이름(벨트 컨베이어 · 롤러 컨베이어 등)으로 보인다. 프리셋이 없는 컨베이어는 벨트 컨베이어 카드다.
                LayoutComponentKind.Conveyor when DeviceCardCatalog.FirstOrDefault(spec => spec.Kind == kind && string.Equals(spec.PresetId, item.Component.Preset, StringComparison.Ordinal)) is { } conveyorCard => conveyorCard.DisplayName,
                _ => OpenVisionLanguageService.T($"Properties.Value.{kind}", kind.ToString(), kind.ToString())
            };
            var libraryItem = LibraryItems.FirstOrDefault(candidate => candidate.Kind == kind);
            if (kind == LayoutComponentKind.Camera && libraryItem is not null)
                libraryItem = libraryItem with { CameraInputKind = heightMap ? NumericalCameraInputKind.HeightMap3D : NumericalCameraInputKind.Image2D };
            return new EquipmentOutlinePartItem(item, kindText)
            {
                ExampleId = _project is null ? null : OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(_project),
                IsPlacementLocked = _placementLocks.Contains(item.Id),
                Symbol = kind == LayoutComponentKind.Workpiece ? "◆" : libraryItem?.Symbol ?? "□",
                IsHeightMapCamera = heightMap,
                IsGrouped = _definition is not null && LayoutGroupNormalizer.GroupOf(_definition, item.Id) is not null,
                DisplayTag = displayTags.GetValueOrDefault(item.Id, string.Empty),
                ChannelCode = _project is null || kind == LayoutComponentKind.Workpiece ? string.Empty : SimulationDeviceRow.ResolveChannelCode(item, _project),
                KindSummary = BuildOutlineKindSummary(item, kind),
                Icon =DeviceCardCatalog.FirstOrDefault(spec => spec.Kind == kind && spec.PresetId is null && (kind != LayoutComponentKind.Camera || spec.CameraInputKind == (heightMap ? NumericalCameraInputKind.HeightMap3D : NumericalCameraInputKind.Image2D)))?.Icon ?? "studio.table"
            };
        }).ToArray();
        if (_equipmentOutlineUnitFilterId.Length > 0 && !unitLookup.ContainsKey(_equipmentOutlineUnitFilterId))
        {
            _equipmentOutlineUnitFilterId = string.Empty;
            _equipmentOutlineVisibleLimit = EquipmentOutlinePageSize;
        }
        var unitTags = _unitOverviewItems.Select((unit, index) => (unit.UnitId, Tag: $"U-{index + 1:00}"))
            .ToDictionary(unit => unit.UnitId, unit => unit.Tag, StringComparer.Ordinal);
        var unitChoices = new[] { new KeyValuePair<string, string>(string.Empty,
                string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Equipment.OutlineAllUnits"), _unitOverviewItems.Count)) }
            .Concat(_unitOverviewItems.Select(unit => new KeyValuePair<string, string>(unit.UnitId, $"{unitTags[unit.UnitId]} {unit.UnitName}"))).ToArray();
        // 같은 목록이면 콤보 원본을 바꾸지 않는다(원본 교체가 선택값을 비워 필터가 풀리는 것을 막는다).
        var unitChoicesChanged = !unitChoices.SequenceEqual(_equipmentOutlineUnitChoices);
        if (unitChoicesChanged) _equipmentOutlineUnitChoices = unitChoices;
        var scopedDevices = parts.Where(part => part.Item.Component!.Kind != LayoutComponentKind.Workpiece
            && (_equipmentOutlineUnitFilterId.Length == 0 || part.Item.UnitId == _equipmentOutlineUnitFilterId)).ToArray();
        // 시안은 단계 막대 · 탭 · 칩 "전체"가 같은 수다: 제품(Workpiece)도 유닛 필터가 없을 때 "전체"에 센다.
        var scopedProductCount = _equipmentOutlineUnitFilterId.Length == 0 ? parts.Count(part => part.Item.Component!.Kind == LayoutComponentKind.Workpiece) : 0;
        foreach (var chip in _equipmentOutlineKindChips)
            chip.SetCount(chip.Key == EquipmentOutlineKindChip.AllKey ? scopedDevices.Length + scopedProductCount : scopedDevices.Count(part => EquipmentOutlineKindChip.KeyOf(part.Item.Component!.Kind) == chip.Key));
        bool PassesOutlineFilters(EquipmentOutlinePartItem part) => part.Item.Component!.Kind == LayoutComponentKind.Workpiece
            ? _equipmentOutlineKindFilter == EquipmentOutlineKindChip.AllKey && _equipmentOutlineUnitFilterId.Length == 0
            : scopedDevices.Contains(part) && (_equipmentOutlineKindFilter == EquipmentOutlineKindChip.AllKey || EquipmentOutlineKindChip.KeyOf(part.Item.Component!.Kind) == _equipmentOutlineKindFilter);
        var connected = new HashSet<string>(StringComparer.Ordinal);
        if (_connectionFilter != 0 && _project is not null) LayoutPlacementImpact.Connections(_project, _items, connected);
        var matches = parts.Where(PassesOutlineFilters)
            .Where(part => _connectionFilter == 0 || part.Item.Component?.Kind != LayoutComponentKind.Workpiece &&
                connected.Contains(part.Item.Id) == (_connectionFilter == 1))
            .Where(part => query.Length == 0
            || part.ChannelCode.Contains(query, StringComparison.OrdinalIgnoreCase)
            || part.DisplayTag.Contains(query, StringComparison.OrdinalIgnoreCase)
            || MatchesEquipmentQuery(query, part.DisplayName, part.Item.CurrentName, part.Item.Id, part.KindText, part.Item.Component!.Kind.ToString(),
                OpenVisionLanguageService.T($"Properties.Value.{part.Item.Component.Kind}", part.Item.Component.Kind.ToString(), part.Item.Component.Kind.ToString()))
            || (part.Item.Component.Kind == LayoutComponentKind.LinearStage && "axis".Contains(query, StringComparison.OrdinalIgnoreCase))
            || (part.Item.UnitId is { } id && unitLookup.TryGetValue(id, out var unit)
                && MatchesEquipmentQuery(query, unit.UnitName, unit.UnitId, unitTags[id], unit.StationName, unit.StationId))).ToArray();
        var matchedGroups = query.Length == 0 ? 0 : _unitOverviewItems.Count(unit => MatchesEquipmentQuery(query, unit.UnitName, unit.UnitId))
            + (_project?.Stations.Count(station => MatchesEquipmentQuery(query, station.Name, station.Id)) ?? 0);
        _equipmentOutlineMatchCount = matches.Length + matchedGroups;
        _equipmentOutlineProducts = matches.Where(part => part.Item.Component!.Kind == LayoutComponentKind.Workpiece).ToArray();
        _equipmentOutlineDevices = matches;
        var devices = parts.Where(part => part.Item.Component!.Kind != LayoutComponentKind.Workpiece).ToArray();
        var matchedDevices = matches.Where(part => part.Item.Component!.Kind != LayoutComponentKind.Workpiece)
            .ToLookup(part => part.Item.UnitId is { } id && unitLookup.ContainsKey(id) ? id : null);
        _equipmentOutlineMatchedDeviceCount = matches.Length - _equipmentOutlineProducts.Count;
        SelectMatchesCommand.RaiseCanExecuteChanged();
        var stationCounts = _unitOverviewItems.GroupBy(unit => unit.StationId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => devices.Count(part => group.Any(unit => unit.UnitId == part.Item.UnitId)), StringComparer.Ordinal);
        var duplicateUnitNames = _unitOverviewItems.GroupBy(unit => unit.UnitName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var units = new List<EquipmentOutlineUnitItem>();
        string? previousStationId = null;
        var partsById = parts.GroupBy(part => part.Item.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var unit in _unitOverviewItems)
        {
            var unitParts = OrderOutlineTree(matchedDevices[unit.UnitId].ToArray(), partsById);
            if (query.Length > 0 && unitParts.Length == 0 && !matches.Any(part => part.Item.UnitId == unit.UnitId)
                && !MatchesEquipmentQuery(query, unit.UnitName, unit.UnitId, unit.StationName, unit.StationId)) continue;
            units.Add(new EquipmentOutlineUnitItem(unit.UnitId, unit.UnitName, unit.StationName,
                stationCounts[unit.StationId], previousStationId != unit.StationId,
                devices.Count(part => part.Item.UnitId == unit.UnitId), unit.UnitId == _activeUnitId,
                duplicateUnitNames.Contains(unit.UnitName), unitParts) { StationId = unit.StationId, ActionCount = unit.ActionCount });
            previousStationId = unit.StationId;
        }
        var unassigned = devices.Where(part => part.Item.UnitId is null || !unitLookup.ContainsKey(part.Item.UnitId)).ToArray();
        var matchedUnassigned = OrderOutlineTree(matchedDevices[null].ToArray(), partsById);
        if (unassigned.Length > 0 && (query.Length == 0 || matchedUnassigned.Length > 0))
            units.Add(new EquipmentOutlineUnitItem(null, OpenVisionLanguageService.T("Equipment.OutlineUnassigned"),
                null, 0, false, unassigned.Length, false, false, matchedUnassigned));
        _equipmentOutlineUnits = units;
        // 시안 v24 E08: 유닛 머리는 유닛이 하나여도 보이고(접기 화살표 + 이름 · 개수), 유닛 꼬리표(U-01)는 도움말에만 둔다.
        _equipmentOutlineDeviceGroups = units.Where(unit => unit.Parts.Count > 0)
            .Select(unit => new EquipmentOutlineDeviceGroup(unit.UnitId, unit.Name,
                HasMultipleOutlineUnits || unit.UnitId is not null, unit.Parts)
            {
                HeaderToolTip = unit.UnitId is { } id ? $"{unitTags[id]} · {unit.Name}" : unit.Name
            }).ToArray();
        RefreshOutlineGroupExpansion();
        _equipmentOutlineStations = (_project?.Stations ?? []).Where(station => query.Length == 0
            || units.Any(unit => unit.StationId == station.Id) || MatchesEquipmentQuery(query, station.Name, station.Id))
            .Select(station => new EquipmentOutlineStationItem(station.Id, station.Name, station.Id == _activeStationId,
                units.Where(unit => unit.StationId == station.Id).ToArray())).ToArray();
        OnPropertyChanged(nameof(EquipmentOutlineUnits));
        OnPropertyChanged(nameof(EquipmentOutlineStations));
        OnPropertyChanged(nameof(EquipmentOutlineProducts));
        OnPropertyChanged(nameof(EquipmentOutlineDevices));
        OnPropertyChanged(nameof(SelectedOutlineIcon));
        OnPropertyChanged(nameof(HasSelectedOutlineIcon));
        OnPropertyChanged(nameof(EquipmentOutlineDeviceGroups));
        OnPropertyChanged(nameof(HasMultipleOutlineUnits));
        NotifyOutsideFilter();
        if (unitChoicesChanged) OnPropertyChanged(nameof(EquipmentOutlineUnitChoices));
        OnPropertyChanged(nameof(EquipmentOutlineUnitFilterId));
        OnPropertyChanged(nameof(EquipmentOutlineUnitChoice));
        OnPropertyChanged(nameof(EquipmentOutlineDeviceTotal));
        OnPropertyChanged(nameof(EquipmentOutlineStepTotal));
        OnPropertyChanged(nameof(EquipmentOutlineUnassignedParts));
        OnPropertyChanged(nameof(EquipmentOutlineIsEmpty));
        OnPropertyChanged(nameof(EquipmentOutlineOverviewDetail));
        OnPropertyChanged(nameof(EquipmentOverviewUnitCount));
        OnPropertyChanged(nameof(EquipmentOverviewUnitCountText));
        OnPropertyChanged(nameof(EquipmentOverviewDeviceCount));
        OnPropertyChanged(nameof(EquipmentOverviewDeviceCountText));
        OnPropertyChanged(nameof(EquipmentOverviewProductText));
        OnPropertyChanged(nameof(IsEquipmentOverviewActive));
        NotifyEquipmentScopeChanged();
        OnPropertyChanged(nameof(EquipmentOutlineHasNoMatches));
        OnPropertyChanged(nameof(EquipmentOutlineHasNoFilterMatches));
        OnPropertyChanged(nameof(EquipmentOutlineCountText));
    }

    private void RefreshOutlineGroupExpansion()
    {
        bool isFiltered = !string.IsNullOrWhiteSpace(_equipmentOutlineSearchText) || _equipmentOutlineKindFilter != EquipmentOutlineKindChip.AllKey;
        var remaining = _equipmentOutlineVisibleLimit;
        foreach (var group in _equipmentOutlineDeviceGroups)
        {
            group.IsExpanded = group.UnitId is not { } id || !group.ShowHeader || isFiltered || !_collapsedOutlineUnits.Contains(id);
            var count = group.IsExpanded ? Math.Min(remaining, group.MatchedParts.Count) : 0;
            if (group.Parts.Count != count) group.Parts = group.MatchedParts.Take(count).ToArray();
            remaining -= count;
        }
        _equipmentOutlineVisibleDeviceCount = _equipmentOutlineVisibleLimit - remaining;
        OnPropertyChanged(nameof(OutlineGroupToggleText));
        OnPropertyChanged(nameof(EquipmentOutlineHasMore));
        OnPropertyChanged(nameof(EquipmentOutlinePagingText));
        _showMoreEquipmentOutlineCommand.RaiseCanExecuteChanged();
        _showAllEquipmentOutlineCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// 시안 v24 E07: 한 유닛의 목록 행을 3수준으로 놓는다. 장착 부모(축 등) 바로 뒤에 그 부모에 장착된 장치를 한 단계 들여 놓고,
    /// 부모가 필터 · 검색으로 빠진 장착 장치는 제자리에 두되 "〈부모〉에 장착" 경로 줄을 붙인다. 순서는 원래 구성 순서를 따른다.
    /// </summary>
    private static EquipmentOutlinePartItem[] OrderOutlineTree(EquipmentOutlinePartItem[] list, IReadOnlyDictionary<string, EquipmentOutlinePartItem> partsById)
    {
        string? ParentId(EquipmentOutlinePartItem part) =>
            part.Item.Component?.MountedOnComponentId is { Length: > 0 } parentId && parentId != part.Item.Id && partsById.ContainsKey(parentId) ? parentId : null;
        var inList = list.Select(part => part.Item.Id).ToHashSet(StringComparer.Ordinal);
        var ordered = new List<EquipmentOutlinePartItem>(list.Length);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        void AddChildren(EquipmentOutlinePartItem parent, int depth)
        {
            foreach (var child in list.Where(candidate => ParentId(candidate) == parent.Item.Id))
            {
                if (!placed.Add(child.Item.Id)) continue; // 장착이 고리로 이어진 잘못된 자료에서도 한 번만
                child.SetTreePosition(depth, string.Empty);
                ordered.Add(child);
                AddChildren(child, Math.Min(depth + 1, 3));
            }
        }
        foreach (var part in list)
        {
            var parentId = ParentId(part);
            if (parentId is not null && inList.Contains(parentId)) continue; // 부모 뒤에서 넣는다
            if (!placed.Add(part.Item.Id)) continue;
            part.SetTreePosition(parentId is null ? 0 : 1, parentId is null ? string.Empty
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26C.MountedOn"), partsById[parentId].Item.CurrentName));
            ordered.Add(part);
            AddChildren(part, parentId is null ? 1 : 2);
        }
        // 부모 사슬이 목록 안에서 고리로 막혀 한 번도 놓이지 않은 행은 끝에 그대로 둔다(행이 사라지지 않게).
        foreach (var part in list.Where(part => !placed.Contains(part.Item.Id))) { part.SetTreePosition(0, string.Empty); ordered.Add(part); }
        return ordered.ToArray();
    }

    private static bool MatchesEquipmentQuery(string query, params string?[] values) =>
        values.Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    private static bool ReferencesOwnedItem(string? candidateId, HashSet<string> ownedIds) =>
        !string.IsNullOrWhiteSpace(candidateId) && ownedIds.Contains(candidateId);

    private T ApplyDefinitionUpdate<T>(Func<T> update)
    {
        _isUpdatingDefinition = true;
        try
        {
            return update();
        }
        finally
        {
            _isUpdatingDefinition = false;
        }
    }

    private void ApplyDefinitionUpdate(Action update)
    {
        _isUpdatingDefinition = true;
        try
        {
            update();
        }
        finally
        {
            _isUpdatingDefinition = false;
        }
    }

    private void OnItemDefinitionChanged(object? sender, EventArgs args)
    {
        if (!_disposed && !_isUpdatingDefinition)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSelectedComponentDefinitionChanged()
    {
        if (!_disposed)
        {
            DefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void DetachItemHandlers()
    {
        foreach (var item in _items)
        {
            item.DefinitionChanged -= OnItemDefinitionChanged;
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MachineLayoutViewModel));
        }
    }

    internal static MachineLayoutDefinition? ResolveDefinition(
        Machine.Core.Projects.MachineProjectDocument project)
    {
        var activeLayoutId = project.Simulation.ActiveLayoutId;
        if (!string.IsNullOrWhiteSpace(activeLayoutId))
        {
            return project.Layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, activeLayoutId, StringComparison.Ordinal));
        }

        return project.Layouts.Count == 1 ? project.Layouts[0] : null;
    }

}

/// <summary>
/// 역할: 시안 장치 카드 한 종류의 고정 데이터(분류 · 이름 · 툴팁 · 아이콘 · 앱 종류 대응 · 기본 입력값)다.
/// 흐름: 대화상자가 열릴 때 DeviceCardItem으로 감싸 앱 라이브러리와 맞춰 본다.
/// 상태: 상태 없는 불변 값이다. 문구는 한국어 원문이고 화면에 보일 때 Tr로 옮긴다.
/// 연관 클래스: DeviceCardItem(화면용 카드), MachineLayoutViewModel.DeviceCardCatalog(목록), ComponentLibraryItem(앱 종류).
/// </summary>
internal sealed record DeviceCardSpec(
    string Category,
    string Name,
    string Tooltip,
    string Icon,
    LayoutComponentKind? Kind,
    string? PresetId = null,
    NumericalCameraInputKind? CameraInputKind = null,
    string? DefaultName = null,
    string? LocKey = null)
{
    // LocKey가 있으면 이름 · 툴팁을 {LocKey}.Name / {LocKey}.Description 문구에서 가져온다(시안 원문이 없는 앱 전용 종류).
    public bool IsUserDefined { get; init; }
    public string DisplayName => IsUserDefined ? Name : LocKey is null ? OpenVisionLanguageService.Tr(Name) : OpenVisionLanguageService.T(LocKey + ".Name");

    public string DisplayTooltip => IsUserDefined ? Tooltip : LocKey is null ? OpenVisionLanguageService.Tr(Tooltip) : OpenVisionLanguageService.T(LocKey + ".Description");

    public const double DefaultX = 320;

    // 시안 상태 68 · 141: 센서 분류만 Y 72, 나머지는 0.
    public double DefaultY => Category == "센서" ? 72 : 0;

    // spec5:713 · 725: 이름은 "추가 " 접두 없이 라이브러리 버튼의 종류 이름 그대로다.
    public string NewName => IsUserDefined ? Name : LocKey is null ? OpenVisionLanguageService.Tr(DefaultName ?? Name) : DisplayName;

    // spec5:713 · 725: 같은 유닛에 같은 이름이 이미 있으면 둘째부터 " 2" · " 3"을 붙인다. 이름이 같은 장치만 같은 종류로 센다(사용자가 고친 이름은 다른 이름이다).
    public string NewNameFor(MachineLayoutDefinition? layout, string? unitId)
    {
        var baseName = NewName;
        var taken = layout?.Components.Where(item => string.Equals(item.UnitId, unitId, StringComparison.Ordinal)).Select(item => item.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        if (!taken.Contains(baseName)) return baseName;
        for (var number = 2; ; number++)
        {
            var candidate = $"{baseName} {number}";
            if (!taken.Contains(candidate)) return candidate;
        }
    }
}

/// <summary>
/// 역할: 대화상자 카드 한 장의 표시 상태(선택 · 켜짐 · 툴팁)를 가진다.
/// 흐름: MainViewModel이 열 때 만들고, 카드를 누르면 선택 상태가 바뀐다.
/// 상태: IsSelected만 바뀐다. Item이 null이면 앱에 없는 종류라 카드는 꺼진다.
/// 연관 클래스: DeviceCardSpec(고정 데이터), ComponentLibraryItem(추가에 쓰는 앱 종류), MainViewModel(선택 · 추가 명령).
/// </summary>
public sealed class DeviceCardItem : ViewModelBase
{
    private bool _isSelected;

    internal DeviceCardItem(DeviceCardSpec spec, ComponentLibraryItem? item)
    {
        Spec = spec;
        Item = item;
    }

    internal DeviceCardSpec Spec { get; }
    public ComponentLibraryItem? Item { get; }
    public string Name => Spec.DisplayName;
    public string Icon => Spec.Icon;
    public bool IsAvailable => Item is not null;
    public string Tooltip => IsAvailable ? Spec.DisplayTooltip : OpenVisionLanguageService.Tr("준비 중입니다");

    // spec5:734 장치 미리보기 카드 문구. 장치를 만들지 않고 종류 기본값(spec5:809)과 프리셋 값으로 계산하며, 언어가 바뀌면 getter가 다시 계산한다.
    // 값이 spec5:809에 없는 종류(회전 축 · 라인스캔 카메라 · I/O 종류 · 리니어 모터 축 등)는 크기 줄이 null이다.
    // 신호 줄은 프리셋에 I/O 점 목록이 있는 종류만 낸다(그 밖의 종류는 신호 이름의 근거를 이 카탈로그에서 찾지 못해 null).
    // spec5:747 카드 전용 사전: 분류 칩의 짧은 낱말(센서 · 축 등)은 앱 전체 사전 값과 다를 수 있어 "Layout.Card.Category.*" 키로 따로 둔다.
    public string PreviewCategory => Spec.Category switch
    {
        "범용" => L("Layout.Card.Category.General", "범용", "General"),
        "비전" => L("Layout.Card.Category.Vision", "비전", "Vision"),
        "센서" => L("Layout.Card.Category.Sensor", "센서", "Sensor"),
        "액추에이터" => L("Layout.Card.Category.Actuator", "액추에이터", "Actuator"),
        "이송" => L("Layout.Card.Category.Transport", "이송", "Transport"),
        "축" => L("Layout.Card.Category.Axis", "축", "Axis"),
        "표시·출력" => L("Layout.Card.Category.Display", "표시·출력", "Display · Output"),
        _ => OpenVisionLanguageService.Tr(Spec.Category)
    };

    public string PreviewDescription => L("Layout.Card.Role", "하는 일", "Role") + "\n" + Spec.DisplayTooltip;
    public bool IsBeltConveyorPreview => Spec.Kind == LayoutComponentKind.Conveyor && Spec.PresetId is null;
    public string PreviewRoleBody => Spec.DisplayTooltip;
    public string PreviewSignalBody => L("Layout.Card.Signal.ConveyorBody", "출력 신호: 실행", "Output signal: run");

    private LayoutComponentPreset? PreviewPreset => Spec.PresetId is null ? null : LayoutComponentPresetCatalog.Find(Spec.PresetId);

    private static string L(string key, string ko, string en) => OpenVisionLanguageService.T(key, ko, en);

    public string? PreviewSizeLine
    {
        get
        {
            var p = PreviewPreset;
            return Spec.Kind switch
            {
                LayoutComponentKind.Conveyor => L("Layout.Card.Size.Conveyor.Length", "길이", "Length") + $" {p?.ConveyorLength ?? 600} mm · " + L("Layout.Card.Size.Conveyor.Width", "폭", "Width") + " 120 mm",
                LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition => L("Layout.Card.Size.Zone", "영역", "Area") + " 80",
                LayoutComponentKind.DigitalSensor => L("Layout.Card.Size.Sensor", "감지 영역 W × D", "Detection area W × D") + $" {p?.ZoneWidth ?? 20} × 120",
                LayoutComponentKind.LinearStage when Spec.PresetId != "axis-linear" => L("Layout.Card.Size.Axis", "이동 거리", "Travel") + " 200",
                LayoutComponentKind.DigitalIo when Spec.PresetId == "iox" && p?.IoPoints is { } ioPoints => L("Layout.Card.Size.Io", "I/O 점", "I/O points") + $" {ioPoints.Count}",
                LayoutComponentKind.PneumaticCylinder => L("Layout.Card.Size.Cylinder", "스트로크", "Stroke") + $" {p?.Stroke ?? 150}",
                LayoutComponentKind.Camera when Spec.PresetId is null => L("Layout.Card.Size.Camera", "FOV W × H · WD 작동 거리", "FOV W × H · WD working distance")
                    + (Spec.CameraInputKind == NumericalCameraInputKind.HeightMap3D ? " 100 × 75 · 300" : " 120 × 90 · 380"),
                LayoutComponentKind.RotaryStage when Spec.PresetId == "table" => L("Layout.Card.Size.Table", "반지름 · 스테이션", "Radius · Stations") + $" {p?.IndexRadius} · {p?.IndexStationCount}",
                LayoutComponentKind.Robot => L("Layout.Card.Size.Robot", "티칭 점", "Teach points") + " P1 (0, 0) · P2 (0, 300)",
                _ => null
            };
        }
    }

    public string? PreviewLimitLine => Spec.Kind switch
    {
        LayoutComponentKind.Camera => L("Layout.Card.Limit.Camera", "수직 하향 고정. 경사 촬영·렌즈 왜곡은 지원하지 않습니다", "Fixed vertical downward view. Tilted shooting and lens distortion are not supported"),
        LayoutComponentKind.Robot => L("Layout.Card.Limit.Robot", "티칭 점은 픽 위치 · 플레이스 위치 2개입니다", "There are two teach points: the pick position and the place position"),
        _ => null
    };

    public string? PreviewSignalLine
    {
        get
        {
            if (PreviewPreset?.IoPoints is not { } points)
            {
                if (Spec.Kind == LayoutComponentKind.Conveyor)
                    return L("Layout.Card.Signal.Title", "신호", "Signal") + "\n" + L("Layout.Card.Signal.Conveyor", "출력 신호: 실행 (채널은 배치 후 지정)", "Output signal: run (assign channel after placement)");
                return null;
            }

            var parts = new List<string>();
            var outputs = points.Where(point => point.IsOutput).Select(point => point.Name).ToList();
            var inputs = points.Where(point => !point.IsOutput).Select(point => point.Name).ToList();
            if (outputs.Count > 0)
            {
                parts.Add(L("Layout.Card.Signal.Output", "출력 신호", "Output signals") + ": " + string.Join(", ", outputs));
            }

            if (inputs.Count > 0)
            {
                parts.Add(L("Layout.Card.Signal.Input", "입력 신호", "Input signals") + ": " + string.Join(", ", inputs));
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : L("Layout.Card.Signal.None", "I/O 신호 없음", "No I/O signals");
        }
    }

    // spec5:743 · 748: 자동 연결 문장은 팔레트의 [기본 스텝 자동 연결]이 켜져 있을 때만 붙고, 카메라 문장은 그 뒤 줄 끝에 붙는다.
    // 값은 카드(ToolTip)가 만들어질 때 읽으므로 체크를 바꾼 뒤에는 카드가 다시 만들어져야 반영된다.
    public string PreviewPressBody => L("Layout.Card.Press", "장면에 1개가 생깁니다.", "One is added to the scene.")
        + (LibraryDefaultSteps.AutoConnect
            ? " " + L("Layout.Card.Press.Auto", "기본 스텝 자동 연결이 켜져 있으면 이 장치를 쓰는 기본 스텝도 함께 들어갑니다.",
                "If default-step auto-connect is on, the default steps that use this device are added too.")
            : string.Empty)
        + (Spec.Kind == LayoutComponentKind.Camera && Spec.PresetId is null
            ? " " + L("Layout.Card.Press.Camera", "같은 유닛에 카메라가 이미 있으면 카메라 시야(FOV)가 겹치지 않는 옆 자리에 놓이고 이름 끝에 번호가 붙습니다.",
                "If the unit already has a camera, it is placed beside it so the camera fields of view (FOV) do not overlap, and a number is appended to the name.")
            : string.Empty);
    public string PreviewPressLine => L("Layout.Card.PressTitle", "누르면", "On click") + "\n" + PreviewPressBody;

    // spec5:743 · 745 작은 그림 값: 그 종류 기본값 임시 장치 1개의 상자(mm, 중심 기준 W × D, 바닥 고도, 높이). 카메라는 FovWidth · FovDepth가 0보다 크고 Elevation이 바닥에서 머리까지의 작동 거리다.
    // 값은 장면 2D 도형 표(MachineSceneViewport.GetEquipmentSceneGeometry)와 크기 문구(PreviewSizeLine)의 기본값이다. 표에 없는 종류(로봇 · 회전 축 등)는 시안 값이 없어 근사 상자다.
    public readonly record struct PictureShape(double Width, double Depth, double Elevation, double Height, double FovWidth = 0, double FovDepth = 0);

    public PictureShape? PreviewPicture
    {
        get
        {
            if (!IsAvailable)
            {
                return null;
            }

            var p = PreviewPreset;
            return Spec.Kind switch
            {
                LayoutComponentKind.Conveyor => new PictureShape(p?.ConveyorLength ?? 600, 120, 0, 80),
                LayoutComponentKind.LinearStage => new PictureShape(280, 36, 0, 50),
                LayoutComponentKind.DigitalSensor => new PictureShape(18, 18, 0, 104),
                LayoutComponentKind.PneumaticCylinder => new PictureShape(48, 60, 78, 34),
                LayoutComponentKind.DigitalIo => new PictureShape(24, 24, 0, 150),
                LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition => new PictureShape(80, 120, 80, 4),
                LayoutComponentKind.RotaryStage when Spec.PresetId == "table" => new PictureShape((p?.IndexRadius ?? 160) * 2, (p?.IndexRadius ?? 160) * 2, 0, 30),
                LayoutComponentKind.Camera when Spec.CameraInputKind == NumericalCameraInputKind.HeightMap3D => new PictureShape(40, 40, 300, 36, 100, 75),
                LayoutComponentKind.Camera => new PictureShape(40, 40, 380, 36, 120, 90),
                LayoutComponentKind.Robot => new PictureShape(100, 100, 0, 200),
                _ => new PictureShape(60, 60, 0, 60)
            };
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed record DeviceCardGroup(string Title, IReadOnlyList<DeviceCardItem> Cards);
