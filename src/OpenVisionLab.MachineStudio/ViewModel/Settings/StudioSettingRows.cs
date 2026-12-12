using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Palette: 색 견본(네모) 여러 개에서 하나를 고르는 줄. 고른 선택지 이름을 견본 왼쪽에 적는다.</summary>
public enum StudioSettingKind { Toggle, Segmented, Select, Action, Info, Palette }

public sealed class StudioSettingOption : ViewModelBase
{
    private bool _isSelected;
    public StudioSettingOption(string value, string label, Brush? swatch = null, string? toolTip = null)
    { Value = value; Label = label; Swatch = swatch; ToolTip = toolTip ?? label; }
    public string Value { get; }
    public string Label { get; }
    /// <summary>Palette 줄의 견본 색(얼린 브러시). 다른 줄은 null.</summary>
    public Brush? Swatch { get; }
    public string ToolTip { get; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

/// <summary>설정 창의 한 줄. 값은 read 대리자로 읽고, 바꾸면 apply 대리자를 부른다(저장·명령 실행은 StudioSettingsViewModel이 정한다).</summary>
public sealed class StudioSettingRowViewModel : ViewModelBase
{
    private readonly Func<string> _read;
    private readonly Action<string>? _apply;
    private readonly Func<string>? _describe;
    private string _value = string.Empty;
    private bool _isRefreshing;

    internal StudioSettingRowViewModel(string id, StudioSettingKind kind, string title, Func<string>? describe, string scopeText,
        Func<string>? read = null, Action<string>? apply = null, IEnumerable<StudioSettingOption>? options = null,
        string actionLabel = "", ICommand? actionCommand = null, string? defaultValue = null, string resetLabel = "")
    {
        Id = id; Kind = kind; Title = title; ScopeText = scopeText; ActionLabel = actionLabel; ActionCommand = actionCommand;
        _describe = describe; _read = read ?? (() => string.Empty); _apply = apply;
        DefaultValue = defaultValue; ResetLabel = resetLabel;
        Options = new ReadOnlyCollection<StudioSettingOption>((options ?? []).ToList());
        Refresh();
    }

    public string Id { get; }
    public StudioSettingKind Kind { get; }
    public string Title { get; }
    public string ScopeText { get; }
    public string ActionLabel { get; }
    public ICommand? ActionCommand { get; }
    public IReadOnlyList<StudioSettingOption> Options { get; }
    public string Description => _describe?.Invoke() ?? string.Empty;
    public bool HasDescription => Description.Length > 0;
    public bool IsToggle => Kind == StudioSettingKind.Toggle;
    public bool IsSegmented => Kind == StudioSettingKind.Segmented;
    public bool IsSelect => Kind == StudioSettingKind.Select;
    public bool IsAction => Kind == StudioSettingKind.Action;
    public bool IsPalette => Kind == StudioSettingKind.Palette;

    /// <summary>[기본값으로]가 되돌릴 값. null이면 되돌리기 단추가 없다.</summary>
    public string? DefaultValue { get; }
    public string ResetLabel { get; }
    /// <summary>기본값이 있고 지금 값이 기본값이 아닐 때만 [기본값으로]를 보인다.</summary>
    public bool CanReset => DefaultValue is not null && _value != DefaultValue;
    public ICommand ResetCommand => _resetCommand ??= new RelayCommand(_ => { if (DefaultValue is not null) Value = DefaultValue; });
    private ICommand? _resetCommand;

    /// <summary>고른 선택지의 이름(Palette 줄의 견본 왼쪽 글).</summary>
    public string SelectedLabel => Options.FirstOrDefault(o => o.Value == _value)?.Label ?? string.Empty;

    /// <summary>토글은 "true"/"false", 나머지는 선택한 옵션의 Value.</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            SyncSelection();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOn));
            OnPropertyChanged(nameof(SelectedLabel));
            OnPropertyChanged(nameof(CanReset));
            if (!_isRefreshing) _apply?.Invoke(value);
        }
    }

    public bool IsOn { get => _value == "true"; set => Value = value ? "true" : "false"; }

    public ICommand SelectCommand => _selectCommand ??= new RelayCommand(p => { if (p is string v) Value = v; });
    private ICommand? _selectCommand;

    /// <summary>외부에서 값이 바뀐 뒤(테마 메뉴 등) 저장을 다시 하지 않고 표시만 맞춘다.</summary>
    public void Refresh()
    {
        _isRefreshing = true;
        try { Value = _read(); }
        finally { _isRefreshing = false; }
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasDescription));
    }

    private void SyncSelection()
    {
        foreach (var option in Options) option.IsSelected = option.Value == _value;
    }
}

public sealed class StudioSettingGroupViewModel
{
    public StudioSettingGroupViewModel(string title, IReadOnlyList<StudioSettingRowViewModel> rows) { Title = title; Rows = rows; }
    public string Title { get; }
    public IReadOnlyList<StudioSettingRowViewModel> Rows { get; }
}

public sealed class StudioSettingCategoryViewModel : ViewModelBase
{
    private bool _isCurrent;
    public StudioSettingCategoryViewModel(string id, string name, bool isRecipeScope, IReadOnlyList<StudioSettingGroupViewModel> groups, string note = "")
    { Id = id; Name = name; IsRecipeScope = isRecipeScope; Groups = groups; Note = note; }
    public string Id { get; }
    public string Name { get; }
    public bool IsRecipeScope { get; }
    public IReadOnlyList<StudioSettingGroupViewModel> Groups { get; }
    public string Note { get; }
    /// <summary>시안 설정 창 왼쪽 목록의 분류 아이콘 키(OpenVisionLab Theme 아이콘 세트의 studio.*).</summary>
    public string IconKind => Id switch
    {
        "general" => "studio.settings", "layout" => "studio.plan", "run" => "studio.play", "verify" => "studio.scope",
        "link" => "studio.io", "confirm" => "studio.undo", "recipe" => "studio.structure", _ => "studio.folder"
    };
    public bool IsCurrent { get => _isCurrent; set => SetProperty(ref _isCurrent, value); }
}
