using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>[보기 설정]의 [시점 이동] 항목. Kind는 ""(시점 선택) · "all" · "unit" · "saved"이다.</summary>
public sealed record SceneViewPresetOption(string Kind, string? UnitId, string Text)
{
    // 화면 읽기 프로그램은 목록 항목 이름을 ToString으로 읽는다.
    public override string ToString() => Text;
}

internal readonly record struct SimulationSceneView(double Zoom, Vector Pan,
    (double Yaw, double Pitch, double Distance, double X, double Y, double Z, bool Moved)? Camera = null);

/// <summary>
/// 역할: 장비 배치 장면의 [보기 설정] 상태(시안 sceneViewOptions). 공정 시점 기억·지우기, 촬영·감지 범위 표시, 보기 초기화의 값과 안내 문구를 가진다.
/// 시점 값을 읽고 적용하는 일은 뷰포트를 가진 SceneDocumentView가 하고, 여기서는 저장·검증만 한다.
/// 저장: 기억 시점은 PC 화면 설정(ui-preferences.json)에 "레시피 Id/유닛 Id" 키로 남기며 레시피 파일 형식은 바꾸지 않는다. 범위 표시는 저장하지 않는 화면 상태다(이름 표시와 같음).
/// </summary>
public sealed class SceneViewOptionsViewModel : ViewModelBase
{
    private readonly MachineLayoutViewModel _layout;
    private readonly StudioUiPreferenceStore _store;
    private bool _areRegionsVisible = true;
    private string? _notice;
    private IReadOnlyList<SceneViewPresetOption> _presets = [];
    private (MachineProjectDocument? Project, MachineLayoutDefinition? Layout, string? Station, string? Unit, bool Isolated) _simulationViewScope;
    private SimulationSceneView? _simulationObliqueView;
    private SimulationSceneView? _simulationPlanView;
    private SimulationSceneView? _locateOrigin;
    internal int SimulationViewScopeVersion { get; private set; }

    internal SceneViewOptionsViewModel(MachineLayoutViewModel layout, StudioUiPreferenceStore store)
    {
        _layout = layout;
        _store = store;
        layout.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(MachineLayoutViewModel.SelectedItem) or nameof(MachineLayoutViewModel.IsScene3DPreview)
                or nameof(MachineLayoutViewModel.IsObliqueView)) ClearLocateOrigin();
        };
        OpenCommand = new RelayCommand(_ =>
        {
            ClearNotice();
            Refresh();
        });
        RememberCommand = new RelayCommand(value =>
        {
            if (value is SceneViewBookmark bookmark) Remember(bookmark);
        });
        ForgetCommand = new RelayCommand(_ => Forget());
        ResetDisplayDefaultsCommand = new RelayCommand(_ => ResetDisplayDefaults());
    }

    /// <summary>카메라 시야 사각형과 센서 감지 영역을 장면에 그리는지. 기본은 켜짐이다.</summary>
    public bool AreRegionsVisible
    {
        get => _areRegionsVisible;
        set => SetProperty(ref _areRegionsVisible, value);
    }

    /// <summary>마지막 동작의 안내(기억·지움·초기화·기억 시점 사용 불가). 없으면 null.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public IReadOnlyList<SceneViewPresetOption> Presets
    {
        get => _presets;
        private set => SetProperty(ref _presets, value);
    }

    /// <summary>기억·지우기 대상 공정. 공정 라인에서 고른 유닛, 없으면 고른 장치의 유닛, 유닛이 하나뿐이면 그 유닛.</summary>
    public string? CurrentUnitId => _layout.ActiveUnitId
        ?? _layout.SelectedItem?.UnitId
        ?? (_layout.UnitOverviewItems.Count == 1 ? _layout.UnitOverviewItems[0].UnitId : null);

    public ICommand OpenCommand { get; }
    public ICommand RememberCommand { get; }
    public ICommand ForgetCommand { get; }
    public ICommand ResetDisplayDefaultsCommand { get; }

    public bool CanRemember => CurrentUnitId is not null;

    public bool CanForget => CurrentUnitId is { } unitId && Find(unitId) is not null;

    public bool CanReturnFromLocate => _locateOrigin.HasValue;

    internal void LocateOrReturn(Func<SimulationSceneView?> locate, Action<SimulationSceneView> restore)
    {
        if (_locateOrigin is { } previous)
        {
            restore(previous);
            ClearLocateOrigin();
        }
        else if (_layout.SelectedItem is not null && locate() is { } origin)
        {
            _locateOrigin = origin;
            OnPropertyChanged(nameof(CanReturnFromLocate));
        }
    }

    internal void ClearLocateOrigin()
    {
        if (!_locateOrigin.HasValue) return;
        _locateOrigin = null;
        OnPropertyChanged(nameof(CanReturnFromLocate));
    }

    internal void UpdateSimulationViewScope(MachineProjectDocument? project)
    {
        var scope = (project, _layout.Definition, _layout.ActiveStationId, _layout.ActiveUnitId, _layout.IsSceneIsolated);
        if (scope == _simulationViewScope) return;
        _simulationViewScope = scope;
        ClearLocateOrigin();
        _simulationObliqueView = _simulationPlanView = null;
        SimulationViewScopeVersion++;
    }

    internal SimulationSceneView SwitchSimulationView(bool fromOblique, SimulationSceneView current)
    {
        if (fromOblique) _simulationObliqueView = current;
        else _simulationPlanView = current;
        return (fromOblique ? _simulationPlanView : _simulationObliqueView) ?? (current with { Camera = null });
    }

    /// <summary>[이 공정 시점 기억]이 꺼진 이유와 고치는 방법. 켜져 있으면 null.</summary>
    public string? RememberDisabledReason => CanRemember ? null
        : OpenVisionLanguageService.Tr("공정을 고르지 않아 기억할 수 없습니다. 위쪽 공정 라인에서 유닛을 고르세요.");

    /// <summary>[보기 설정]을 열 때 부른다. 유닛 목록·기억 여부가 그 사이에 바뀌었을 수 있다.</summary>
    public void Refresh()
    {
        var saved = _store.Read().SceneViewBookmarks;
        var options = new List<SceneViewPresetOption>
        {
            new(string.Empty, null, OpenVisionLanguageService.Tr("시점 선택")),
            new("all", null, OpenVisionLanguageService.Tr("전체 장비 맞춤"))
        };
        foreach (var unit in _layout.UnitOverviewItems)
        {
            options.Add(new("unit", unit.UnitId, OpenVisionLanguageService.Tr("공정 맞춤") + " · " + unit.UnitName));
            if (saved?.ContainsKey(Key(unit.UnitId)) == true)
                options.Add(new("saved", unit.UnitId, OpenVisionLanguageService.Tr("기억한 시점") + " · " + unit.UnitName));
        }

        Presets = options;
        OnPropertyChanged(nameof(CurrentUnitId));
        OnPropertyChanged(nameof(CanRemember));
        OnPropertyChanged(nameof(CanForget));
        OnPropertyChanged(nameof(RememberDisabledReason));
    }

    /// <summary>지금 공정의 시점을 기억한다. 장치 구성 지문은 여기서 붙인다.</summary>
    public bool Remember(SceneViewBookmark view)
    {
        if (CurrentUnitId is not { } unitId) return false;
        var stamped = view with { Geometry = GeometryKey(unitId) };
        var key = Key(unitId);
        _store.Update(preferences => preferences with
        {
            SceneViewBookmarks = new Dictionary<string, SceneViewBookmark>(preferences.SceneViewBookmarks ?? new Dictionary<string, SceneViewBookmark>()) { [key] = stamped }
        });
        Notice = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0} 시점을 기억했습니다. 이 PC에 보관해 다음에도 사용할 수 있습니다."), UnitName(unitId));
        Refresh();
        return true;
    }

    public bool Forget()
    {
        if (CurrentUnitId is not { } unitId || Find(unitId) is null) return false;
        var key = Key(unitId);
        _store.Update(preferences =>
        {
            var next = new Dictionary<string, SceneViewBookmark>(preferences.SceneViewBookmarks ?? new Dictionary<string, SceneViewBookmark>());
            next.Remove(key);
            return preferences with { SceneViewBookmarks = next.Count == 0 ? null : next };
        });
        Notice = OpenVisionLanguageService.Tr("이 공정의 기억 시점을 지웠습니다.");
        Refresh();
        return true;
    }

    // 먼저 공정 범위를 선택하고, 저장한 시점이 유효하면 보기 방향도 복원한다.
    internal SceneViewBookmark? ApplyPreset(SceneViewPresetOption option, ICommand showOverview, ICommand showUnit)
    {
        if (option.Kind == "all")
        {
            if (_layout.ActiveUnitId is not null || _layout.ActiveStationId is not null) showOverview.Execute(null);
            return null;
        }

        if (option.UnitId is not { } unitId) return null;
        if (!_layout.SceneItems.Any(item => item.UnitId == unitId) || !_layout.IsScene3DPreview && _layout.ActiveUnitId != unitId)
            showUnit.Execute(unitId);
        if (option.Kind != "saved" || TakeBookmark(unitId) is not { } bookmark) return null;
        _layout.IsObliqueView = bookmark.Oblique;
        return bookmark;
    }

    /// <summary>기억한 시점을 돌려준다. 유닛의 장치 구성이 기억할 때와 다르면 쓰지 않고 null과 안내를 남긴다(호출자는 공정 맞춤으로 대신한다).</summary>
    public SceneViewBookmark? TakeBookmark(string unitId)
    {
        if (Find(unitId) is not { } bookmark) return null;
        if (string.Equals(bookmark.Geometry, GeometryKey(unitId), StringComparison.Ordinal)) return bookmark;
        Notice = OpenVisionLanguageService.Tr("장치 구성이 달라 공정 맞춤을 사용합니다. 시점을 다시 기억하세요.");
        return null;
    }

    /// <summary>[보기 초기화]의 표시 설정 부분: 이름 표시 켬, I/O 태그 끔, 범위 표시 켬. 시점은 호출자가 기본 보기로 되돌리고, 기억한 시점은 지우지 않는다.</summary>
    public void ResetDisplayDefaults()
    {
        AreRegionsVisible = true;
        _layout.IsScene3DLabelsVisible = true;
        _layout.IsScene3DIoTagsVisible = false;
        Notice = OpenVisionLanguageService.Tr("기본 보기로 돌아왔습니다. 기억한 공정 시점은 유지됩니다.");
    }

    internal void ClearNotice() => Notice = null;

    private SceneViewBookmark? Find(string unitId) => _store.Read().SceneViewBookmarks is { } saved && saved.TryGetValue(Key(unitId), out var bookmark) ? bookmark : null;

    private string Key(string unitId) => (_layout.ProjectId ?? string.Empty) + "/" + unitId;

    private string UnitName(string unitId) => _layout.UnitOverviewItems.FirstOrDefault(unit => unit.UnitId == unitId)?.UnitName ?? unitId;

    // 유닛에 속한 장치 Id 목록의 지문. 장치를 더하거나 빼면 달라지고, 위치만 옮기면 그대로다.
    private string GeometryKey(string unitId)
    {
        var ids = _layout.Items.Where(item => string.Equals(item.UnitId, unitId, StringComparison.Ordinal)).Select(item => item.Id).Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", ids))))[..16];
    }
}
