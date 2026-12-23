using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Localization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>유닛 설정 대화상자의 목록 항목. Id가 빈 문자열인 "얹을 곳" 항목은 고정 바닥이다.</summary>
public sealed record UnitSettingsOption(string Id, string Text);

/// <summary>
/// spec5:341 · 618 [유닛 설정] 대화상자: 유닛 이름 · 고정 지그 제품 · 얹을 곳. 값을 검사해 apply 델리게이트(편집 기록 한 건)로 넘길 뿐 프로젝트를 직접 고치지 않는다.
/// 얹을 곳을 고르면 안내 줄(JigPreviewText)을 보이고 고정 제품 X · Y와 "고정 지그에 제품 놓기"를 그 축의 캐리지 가운데 오프셋으로 채운다(R5ZS4 · R5X3).
/// R5Q5: 투입 경로도 같은 적용 기록에 담는다.
/// </summary>
public sealed class UnitSettingsDialogViewModel : ViewModelBase
{
    public const string FloorAxisKey = "";
    private const double MaxFixedProductMm = 5000;

    private readonly Func<MachineProjectDocument> _project;
    private readonly Func<string, string, bool, double?, double?, string?, string?, bool> _apply;
    private readonly Action _close;
    private readonly Action<string> _moveAll;
    private IReadOnlyList<UnitSettingsOption> _units = [];
    private IReadOnlyList<UnitSettingsOption> _jigAxes = [];
    private IReadOnlyList<UnitSettingsOption> _receiveFromOptions = [];
    private string? _selectedUnitId;
    private string _name = string.Empty;
    private bool _fixedEnabled;
    private string _xText = "0";
    private string _yText = "0";
    private string _selectedJigAxisId = FloorAxisKey;
    private string _openedReceiveFromUnitId = string.Empty;
    private string _selectedReceiveFromUnitId = string.Empty;
    private string _errorText = string.Empty;
    private string _jigPreviewText = string.Empty;

    public UnitSettingsDialogViewModel(
        Func<MachineProjectDocument> project,
        Func<string, string, bool, double?, double?, string?, string?, bool> apply,
        Action close,
        Action<string> moveAll)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _close = close ?? throw new ArgumentNullException(nameof(close));
        _moveAll = moveAll ?? throw new ArgumentNullException(nameof(moveAll));
        ApplyCommand = new RelayCommand(_ => Apply());
        CancelCommand = new RelayCommand(_ => _close());
        MoveAllCommand = new RelayCommand(_ => MoveAll(), _ => _selectedUnitId is not null);
    }

    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand MoveAllCommand { get; }

    public IReadOnlyList<UnitSettingsOption> Units => _units;
    public bool ShowUnitPicker => _units.Count > 1;
    public bool ShowReceiveFromChoice => ShowUnitPicker || _openedReceiveFromUnitId.Length > 0;
    public IReadOnlyList<UnitSettingsOption> ReceiveFromOptions => _receiveFromOptions;

    public string SelectedReceiveFromUnitId
    {
        get => _selectedReceiveFromUnitId;
        set
        {
            if (value is null || value == _selectedReceiveFromUnitId) return;
            Edit(ref _selectedReceiveFromUnitId, value);
            ReviewHandoff();
        }
    }
    /// <summary>고정 바닥(Id "") + 선택한 유닛의 LinearStage 부품(Id = BehaviorBindingId, 표시 = 부품 Name).</summary>
    public IReadOnlyList<UnitSettingsOption> JigAxes => _jigAxes;

    public string? SelectedUnitId
    {
        get => _selectedUnitId;
        // ComboBox가 목록을 바꾸며 null을 되돌려 쓰는 경우는 무시한다.
        set { if (value is not null && SetProperty(ref _selectedUnitId, value)) Load(); }
    }

    internal Func<ConveyorHandoffPlan, bool>? CommitHandoff { get; init; }
    private ConveyorHandoffPlan? _handoff;
    private bool _linkHandoff;
    public bool CanLinkHandoff => _handoff is not null;
    public string HandoffRoute => _handoff?.Route ?? string.Empty;
    public string HandoffImpact => _handoff?.Impact ?? string.Empty;
    public bool LinkHandoff
    {
        get => _linkHandoff;
        set => SetProperty(ref _linkHandoff, value && CanLinkHandoff);
    }

    private void ReviewHandoff()
    {
        LinkHandoff = false;
        _handoff = CommitHandoff is not null && _selectedUnitId is { } id && _selectedReceiveFromUnitId.Length > 0 &&
            _openedReceiveFromUnitId.Length == 0 ? ConveyorHandoffPlan.Create(_project(), _selectedReceiveFromUnitId, id) : null;
        OnPropertyChanged(nameof(CanLinkHandoff));
        OnPropertyChanged(nameof(HandoffRoute));
        OnPropertyChanged(nameof(HandoffImpact));
    }

    public string Name { get => _name; set => Edit(ref _name, value ?? string.Empty); }
    public bool FixedEnabled { get => _fixedEnabled; set => Edit(ref _fixedEnabled, value); }
    public string XText { get => _xText; set => Edit(ref _xText, value ?? string.Empty); }
    public string YText { get => _yText; set => Edit(ref _yText, value ?? string.Empty); }

    public string SelectedJigAxisId
    {
        get => _selectedJigAxisId;
        set
        {
            // 바인딩이 같은 값을 되써도 채우지 않는다.
            if (value is null || value == _selectedJigAxisId) return;
            Edit(ref _selectedJigAxisId, value);
            FillFromJigAxis(value);
        }
    }

    /// <summary>얹을 곳 미리 보기 안내 한 줄. 비면 숨긴다.</summary>
    public string JigPreviewText { get => _jigPreviewText; private set => SetProperty(ref _jigPreviewText, value); }

    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value); }

    /// <summary>대화상자를 열 때 호출한다. unitId가 목록에 없으면 첫 유닛을 고른다.</summary>
    public void Open(string? unitId)
    {
        _units = _project().Stations.SelectMany(station => station.Units)
            .Select((unit, index) => new UnitSettingsOption(unit.Id, ScreenNames.UnitLabel(unit, index))).ToList();
        _selectedUnitId = _units.Any(item => item.Id == unitId) ? unitId : _units.FirstOrDefault()?.Id;
        Load();
    }

    private void Load()
    {
        var unit = FindUnit(_selectedUnitId);
        _name = unit?.Name ?? string.Empty;
        _fixedEnabled = unit?.FixedJigEnabled ?? false;
        _xText = Format(unit?.FixedProductX ?? 0);
        _yText = Format(unit?.FixedProductY ?? 0);
        _errorText = string.Empty;
        _jigPreviewText = string.Empty;
        var axes = new List<UnitSettingsOption> { new(FloorAxisKey, OpenVisionLanguageService.Tr("고정 바닥")) };
        var project = _project();
        _openedReceiveFromUnitId = unit?.ReceiveFromUnitId ?? string.Empty;
        var sources = new List<UnitSettingsOption> { new(string.Empty, OpenVisionLanguageService.T("Sequence.ReceiveNewProduct")) };
        if (unit is not null)
            foreach (var source in UnitSequenceGenerationWorkflow.ReceiveFromCandidates(project, unit.Id))
                sources.Add(new(source.Id, string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Sequence.ReceiveFromUnit"), source.Name)));
        if (_openedReceiveFromUnitId.Length > 0 && sources.All(source => source.Id != _openedReceiveFromUnitId))
            sources.Add(new(_openedReceiveFromUnitId, _openedReceiveFromUnitId));
        if (!_receiveFromOptions.SequenceEqual(sources))
        {
            _receiveFromOptions = sources;
            OnPropertyChanged(nameof(ReceiveFromOptions));
        }
        _selectedReceiveFromUnitId = _openedReceiveFromUnitId;
        ReviewHandoff();
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        foreach (var part in layout?.Components ?? [])
        {
            if (part.UnitId == _selectedUnitId && part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId is { Length: > 0 } axisId && axes.All(item => item.Id != axisId))
                axes.Add(new UnitSettingsOption(axisId, part.Name));
        }
        // 저장된 축이 부품 목록에 없어도 값을 잃지 않도록 id 그대로 보인다.
        if (unit?.FixedJigAxisId is { Length: > 0 } stored && axes.All(item => item.Id != stored)) axes.Add(new UnitSettingsOption(stored, stored));
        _jigAxes = axes;
        _selectedJigAxisId = unit?.FixedJigAxisId is { Length: > 0 } current ? current : FloorAxisKey;
        OnPropertyChanged(string.Empty);
        // Selector resets its value when the options change. Publish the restored draft after the list.
        OnPropertyChanged(nameof(SelectedReceiveFromUnitId));
    }

    /// <summary>축을 새로 고르면 안내 줄을 만들고 고정 제품 X · Y를 캐리지 가운데 오프셋으로, 놓기 체크를 켠 상태로 채운다. 고정 바닥이면 안내만 지운다.</summary>
    private void FillFromJigAxis(string axisId)
    {
        JigPreviewText = string.Empty;
        if (axisId.Length == 0) return;
        var project = _project();
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        if (JigOffset(layout, _selectedUnitId, axisId) is not { } offset) return;
        JigPreviewText = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5ZS4.JigPreview"),
            _xText, Format(offset.X), _yText, Format(offset.Y), axisId);
        (_xText, _yText, _fixedEnabled) = (Format(offset.X), Format(offset.Y), true);
        OnPropertyChanged(nameof(XText));
        OnPropertyChanged(nameof(YText));
        OnPropertyChanged(nameof(FixedEnabled));
    }

    /// <summary>시안 r5q1DefOff 이식. 지그를 얹은 캐리지 한 변의 절반을 축 방향(X 또는 Y)에 둔다. 축 부품이 없으면 null.</summary>
    private static (double X, double Y)? JigOffset(MachineLayoutDefinition? layout, string? unitId, string axisId)
    {
        var components = layout?.Components ?? [];
        var stage = components.FirstOrDefault(part => part.UnitId == unitId && part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId);
        if (stage is null) return null;
        var size = Math.Max(60, 2 * (Math.Max(UnitCarrierAnchorRuntimeConfiguration.PieceLength, UnitCarrierAnchorRuntimeConfiguration.PieceWidth) / 2 + 8));
        var offset = Math.Round(size / 2);
        var parent = components.FirstOrDefault(part => part.Id == stage.MountedOnComponentId);
        var rotation = stage.Transform.RotationDegrees % 360;
        var alongY = parent?.Kind != LayoutComponentKind.LinearStage && (rotation is 90 or 270 or -90 or -270);
        return alongY ? (0, offset) : (offset, 0);
    }

    private void Apply()
    {
        if (_selectedUnitId is not { } unitId) return;
        var name = _name.Trim();
        if (name.Length is < 1 or > 60) { ErrorText = OpenVisionLanguageService.Tr("유닛 이름을 1~60자로 입력하세요."); return; }
        var receiveFromEdit = _openedReceiveFromUnitId == _selectedReceiveFromUnitId ? null : _selectedReceiveFromUnitId;
        if (receiveFromEdit is not null && !UnitSequenceGenerationWorkflow.CanSetReceiveFrom(_project(), unitId, receiveFromEdit))
        {
            ErrorText = OpenVisionLanguageService.T("Equipment.UnitReceiveSourceInvalid", "받을 유닛을 다시 선택하세요.", "Select a valid source unit.");
            return;
        }
        double? x = null, y = null;
        if (_fixedEnabled)
        {
            if (!TryParseMm(_xText, out var parsedX) || !TryParseMm(_yText, out var parsedY))
            {
                ErrorText = OpenVisionLanguageService.Tr("고정 제품 X · Y는 -5000~5000 mm 사이 숫자로 입력하세요.");
                return;
            }
            (x, y) = (parsedX, parsedY);
        }
        // 성공이든 변경 없음이든 닫는다. 실패(잠김 · 없는 유닛)는 apply가 알림을 띄운다.
        if (LinkHandoff)
        {
            if (FindUnit(unitId) is not { } unit || name != unit.Name || _fixedEnabled)
            {
                ErrorText = OpenVisionLanguageService.T("Layout.Handoff.Separate");
                return;
            }
            if (_handoff is null || CommitHandoff?.Invoke(_handoff) != true)
            {
                ErrorText = OpenVisionLanguageService.T("Layout.Handoff.Stale");
                return;
            }
            _close();
            return;
        }
        _apply(unitId, name, _fixedEnabled, x, y, _selectedJigAxisId.Length == 0 ? null : _selectedJigAxisId, receiveFromEdit);
        _close();
    }

    private void MoveAll()
    {
        if (_selectedUnitId is not { } unitId) return;
        _close();
        _moveAll(unitId);
    }

    private void Edit<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
    {
        if (SetProperty(ref field, value, propertyName)) ErrorText = string.Empty;
    }

    private MachineUnitDefinition? FindUnit(string? unitId) =>
        unitId is null ? null : _project().Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId);

    private static bool TryParseMm(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        && double.IsFinite(value) && Math.Abs(value) <= MaxFixedProductMm;

    private static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
