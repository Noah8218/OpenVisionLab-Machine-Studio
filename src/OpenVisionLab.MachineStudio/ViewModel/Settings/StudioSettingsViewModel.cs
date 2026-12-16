using OpenVisionLab.Machine.Extensibility;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Shell;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 통합 설정 창(시안 v20)의 분류·행·검색을 만들고, 이 PC 설정 값을 ui-preferences.json에 저장해 IStudioSettings로 내보낸다.
/// 흐름: 행을 바꾸면 저장소 Update로 해당 필드만 쓰고 PropertyChanged를 올린다. 테마·언어·배치 초기화는 기존 명령을 그대로 실행한다.
/// 색상 팔레트 줄은 고르는 즉시 OvlTheme.ApplyPalette로 적용하고 Id를 저장한다(기본이면 null). 시작할 때 적용은 App이 ApplySavedPalette로 한다.
/// 상태: 값은 생성할 때 한 번 읽고 이후 이 객체가 가진다. 레시피 값 분류는 각 화면으로 가는 길만 두며 레시피 파일에 쓰지 않는다.
/// 연관 클래스: MainViewModel(Settings로 소유, 테마·언어·연동 상태 원본), StudioUiPreferenceStore(저장), SettingsWindow(표시).
/// </summary>
public sealed class StudioSettingsViewModel : ViewModelBase, IStudioSettings
{
    public const string ScopePc = "이 PC";
    public const string ScopeRecipe = "레시피";

    private readonly MainViewModel _main;
    private readonly StudioUiPreferenceStore _store;
    private readonly ObservableCollection<StudioSettingCategoryViewModel> _categories = new();
    private IReadOnlyList<StudioSettingGroupViewModel> _pageGroups = [];
    private string _currentCategoryId = "general";
    private string _searchText = string.Empty;

    private bool _showAttention = true, _autoOpenCauseCard = true, _timingFollowsFailure = true;
    private bool _confirmDeleteDeviceStep = true, _confirmClearResults = true, _confirmEditWhileRun = true, _layoutPerMode = true;
    private int _recentRecipeCount = 8, _runHistoryKeep = 20;
    private string _startScreen = "start";

    public StudioSettingsViewModel(MainViewModel main, StudioUiPreferenceStore store)
    {
        _main = main;
        _store = store;
        var saved = store.Read();
        _showAttention = saved.ShowAttention ?? true;
        _autoOpenCauseCard = saved.AutoOpenCauseCard ?? true;
        _timingFollowsFailure = saved.TimingFollowsFailure ?? true;
        _confirmDeleteDeviceStep = saved.ConfirmDeleteDeviceStep ?? true;
        _confirmClearResults = saved.ConfirmClearResults ?? true;
        _confirmEditWhileRun = saved.ConfirmEditWhileRun ?? true;
        _layoutPerMode = saved.LayoutPerMode ?? true;
        _recentRecipeCount = saved.RecentRecipeCount is 5 or 8 or 15 ? saved.RecentRecipeCount.Value : 8;
        _runHistoryKeep = saved.RunHistoryKeep is 10 or 20 or 50 ? saved.RunHistoryKeep.Value : 0;
        _startScreen = saved.StartScreen is "last" ? "last" : "start";

        OpenCommand = new RelayCommand(category =>
        {
            if (category is string id) Open(id);
        });
        CloseCommand = new RelayCommand(_ => CloseRequested?.Invoke(this, EventArgs.Empty));
        SelectCategoryCommand = new RelayCommand(p => { if (p is StudioSettingCategoryViewModel c) SelectCategory(c.Id); });
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);
        Rebuild();

        // 테마 메뉴·언어 메뉴·연동 마법사에서 바뀐 값을 창 안 표시에 맞춘다.
        _main.PropertyChanged += OnMainPropertyChanged;
        _main.Navigation.PropertyChanged += OnNavigationPropertyChanged;
        if (_main.InspectionLink is { } link) link.ModeChanged += (_, _) => RefreshRows();
    }

    /// <summary>창을 닫아 달라는 요청(창이 구독한다).</summary>
    public event EventHandler? CloseRequested;

    internal event Action<IStudioInspectionLink>? IntegrationWizardRequested;

    /// <summary>별도 연동 마법사 표시 동작이 있으면 설정 창의 기본 표시보다 먼저 사용한다.</summary>
    public Action? OpenIntegrationWizard { get; set; }

    /// <summary>폴더 열기. 기본은 탐색기 실행이며 테스트에서 바꿀 수 있다.</summary>
    public Action<string> OpenFolder { get; set; } = MainWpfInteractionHost.OpenFolder;

    public ICommand OpenCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand SelectCategoryCommand { get; }
    public ICommand ClearSearchCommand { get; }

    private ReadOnlyObservableCollection<StudioSettingCategoryViewModel>? _categoriesView;
    public ReadOnlyObservableCollection<StudioSettingCategoryViewModel> Categories => _categoriesView ??= new(_categories);
    public IEnumerable<StudioSettingCategoryViewModel> PcCategories => _categories.Where(c => !c.IsRecipeScope);
    public IEnumerable<StudioSettingCategoryViewModel> RecipeCategories => _categories.Where(c => c.IsRecipeScope);

    public IReadOnlyList<StudioSettingGroupViewModel> PageGroups { get => _pageGroups; private set => SetProperty(ref _pageGroups, value); }
    public string PageNote => IsSearching ? string.Empty : CurrentCategory?.Note ?? string.Empty;
    public bool HasPageNote => PageNote.Length > 0;
    public bool IsSearching => _searchText.Trim().Length > 0;
    public bool ShowNoResult => IsSearching && _pageGroups.Count == 0;
    public string NoResultText => string.Format(OpenVisionLanguageService.Tr("\"{0}\"에 맞는 설정이 없습니다."), _searchText.Trim());
    public string CrumbText => IsSearching
        ? OpenVisionLanguageService.Tr("설정 / 검색 결과")
        : OpenVisionLanguageService.Tr("설정") + " / " + (CurrentCategory?.Name ?? string.Empty);
    public string PcGroupLabel => OpenVisionLanguageService.Tr(ScopePc);
    public string RecipeGroupLabel => OpenVisionLanguageService.Tr(ScopeRecipe);

    private StudioSettingCategoryViewModel? CurrentCategory => _categories.FirstOrDefault(c => c.Id == _currentCategoryId);

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value ?? string.Empty)) RefreshPage(); }
    }

    /// <summary>창을 열 때 처음 보일 분류(상태 표시줄 아이콘 등에서 지정). 검색어는 지운다.</summary>
    public void Open(string categoryId = "general")
    {
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        SelectCategory(categoryId);
    }

    public void SelectCategory(string id)
    {
        if (_categories.All(c => c.Id != id)) return;
        _currentCategoryId = id;
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        RefreshPage();
    }

    public bool ShowAttention { get => _showAttention; private set => Persist(ref _showAttention, value, p => p with { ShowAttention = value }); }
    public bool AutoOpenCauseCard { get => _autoOpenCauseCard; private set => Persist(ref _autoOpenCauseCard, value, p => p with { AutoOpenCauseCard = value }); }
    public bool TimingFollowsFailure { get => _timingFollowsFailure; private set => Persist(ref _timingFollowsFailure, value, p => p with { TimingFollowsFailure = value }); }
    public bool ConfirmDeleteDeviceStep { get => _confirmDeleteDeviceStep; private set => Persist(ref _confirmDeleteDeviceStep, value, p => p with { ConfirmDeleteDeviceStep = value }); }
    public bool ConfirmClearResults { get => _confirmClearResults; private set => Persist(ref _confirmClearResults, value, p => p with { ConfirmClearResults = value }); }
    public bool ConfirmEditWhileRun { get => _confirmEditWhileRun; private set => Persist(ref _confirmEditWhileRun, value, p => p with { ConfirmEditWhileRun = value }); }
    public bool LayoutPerMode { get => _layoutPerMode; private set => Persist(ref _layoutPerMode, value, p => p with { LayoutPerMode = value }); }
    public int RecentRecipeCount { get => _recentRecipeCount; private set => Persist(ref _recentRecipeCount, value, p => p with { RecentRecipeCount = value }); }
    public int RunHistoryKeep { get => _runHistoryKeep; private set => Persist(ref _runHistoryKeep, value, p => p with { RunHistoryKeep = value }); }
    internal void SetRunHistoryKeep(int count)
    {
        if (count is 0 or 10 or 20 or 50) RunHistoryKeep = count;
    }
    public string StartScreen { get => _startScreen; private set => Persist(ref _startScreen, value, p => p with { StartScreen = value }); }

    private void Persist<T>(ref T field, T value, Func<StudioUiPreferences, StudioUiPreferences> change, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (!SetProperty(ref field, value, name)) return;
        _store.Update(change);
    }

    private static string B(bool value) => value ? "true" : "false";

    private void Rebuild()
    {
        var language = OpenVisionLanguageService.Tr;
        var navigation = _main.Navigation;

        StudioSettingRowViewModel Toggle(string id, string title, string desc, Func<bool> get, Action<bool> set, string scope = ScopePc) =>
            new(id, StudioSettingKind.Toggle, language(title), () => language(desc), language(scope), () => B(get()), v => set(v == "true"));
        StudioSettingRowViewModel Choice(string id, StudioSettingKind kind, string title, string desc, Func<string> get, Action<string> set, params (string Value, string Label)[] options) =>
            new(id, kind, language(title), () => language(desc), language(ScopePc), get, set, options.Select(o => new StudioSettingOption(o.Value, language(o.Label))));
        StudioSettingRowViewModel Link(string id, string title, string desc, string scope, string label, Action run) =>
            new(id, StudioSettingKind.Action, language(title), () => language(desc), language(scope), actionLabel: language(label) + " ›", actionCommand: new RelayCommand(_ => run()));

        var theme = Choice("theme", StudioSettingKind.Segmented, "테마", "시스템을 고르면 Windows 설정을 따릅니다.",
            () => _main.ThemeModeName, v => _main.SetThemeModeCommand.Execute(v),
            ("Light", "라이트"), ("Dark", "다크"), ("System", "시스템"));
        // 색상 팔레트(사용자 결정 2026-12-05 A안): 한 줄에 고른 팔레트 이름과 네모 견본 7개. 견본 색은 그 팔레트의 채운 단추 색(밝은 테마 AccentStrong)이다.
        // 화면에는 Id 대신 카탈로그 이름만 보인다. 기본이 아닐 때만 [기본값으로]가 보인다.
        var palette = new StudioSettingRowViewModel("palette", StudioSettingKind.Palette,
            OpenVisionLanguageService.T("Settings.Palette.Title", "색상 팔레트", "Color palette"),
            () => OpenVisionLanguageService.T("Settings.Palette.Description",
                "단추, 선택 표시, 링크에 쓰는 강조색입니다. 정상 · 경고 · 오류 색은 바뀌지 않습니다.",
                "Accent color for buttons, selection, and links. Status colors for OK, warning, and error stay the same."),
            language(ScopePc), () => OvlTheme.Palette.Id, SelectPalette, OvlPalettes.All.Select(PaletteOption),
            defaultValue: OvlPalettes.Default.Id, resetLabel: OpenVisionLanguageService.T("Settings.Palette.Reset", "기본값으로", "Reset to default"));
        var langRow = new StudioSettingRowViewModel("language", StudioSettingKind.Segmented, language("언어"), () => language("화면 문구와 내보내는 보고서의 언어입니다."), language(ScopePc),
            () => OpenVisionLanguageService.CurrentLanguage.ToString(),
            v => { var option = navigation.LanguageOptions.FirstOrDefault(o => o.Language.ToString() == v); if (option is not null) navigation.SelectLanguageCommand.Execute(option); },
            navigation.LanguageOptions.Select(o => new StudioSettingOption(o.Language.ToString(), o.DisplayName)));

        var startScreen = Choice("startScreen", StudioSettingKind.Select, "시작 화면", "앱을 열면 처음 보이는 화면입니다.",
            () => StartScreen, v => StartScreen = v, ("start", "장비 작업 시작"), ("last", "마지막 레시피 열기"));
        var recentCount = Choice("recentCount", StudioSettingKind.Select, "최근 레시피 수", "시작 화면의 최근 목록에 보이는 개수입니다.",
            () => RecentRecipeCount.ToString(), v => RecentRecipeCount = int.Parse(v), ("5", "5"), ("8", "8"), ("15", "15"));
        var layoutPerMode = Toggle("layoutPerMode", "작업 모드별 배치 저장", "편집 · 시뮬레이션 · 검증에서 마지막 도크 배치를 각각 기억합니다.", () => LayoutPerMode, v => LayoutPerMode = v);
        var layoutReset = Link("layoutReset", "배치 초기화", "모든 도크를 기본 위치와 크기로 되돌립니다.", ScopePc, "초기화", () =>
        {
            navigation.ResetWorkspaceDockCommand.Execute(null);
            _main.ShowToast(language("도크 배치를 기본값으로 되돌렸습니다."));
        });
        // 기본은 제한 없음(0)이다. 이전 버전은 실행 기록을 지우지 않았으므로, 사용자가 개수를 고르기 전에 기록을 지우면 업데이트만으로 데이터가 사라진다.
        // WPF에는 기록 고정 기능이 없어 시안의 "고정한 기록은 지우지 않습니다" 문구는 쓰지 않는다.
        var historyKeep = Choice("historyKeep", StudioSettingKind.Select, "보관할 실행 기록 수", "개수를 고르면 넘는 만큼 오래된 기록부터 지웁니다. 제한 없음이면 지우지 않습니다.",
            () => RunHistoryKeep.ToString(), v => RunHistoryKeep = int.Parse(v), ("0", "제한 없음"), ("10", "10"), ("20", "20"), ("50", "50"));
        var autoCard = Toggle("autoCard", "실패하면 원인 카드 띄우기", "검증이 끝나면 첫 실패 항목의 원인 카드를 장면 오른쪽에 띄웁니다.", () => AutoOpenCauseCard, v => AutoOpenCauseCard = v);
        var timing = Toggle("timingFollow", "실패 항목을 고르면 타이밍 차트 열기", "하단 도크를 타이밍 차트로 바꿉니다.", () => TimingFollowsFailure, v => TimingFollowsFailure = v);
        var attention = Toggle("attention", "상태 표시줄에 확인 필요 수 표시", "실패하거나 준비가 안 된 검증 항목 수를 보여 줍니다.", () => ShowAttention, v => ShowAttention = v);
        var judge = new StudioSettingRowViewModel("judgeMode", StudioSettingKind.Info, language("판정 방식"), () => JudgeModeDescription(), language(ScopeRecipe));
        var wizard = Link("wizard", "연동 설정", "교환 폴더, 통신 주소, 검사 프로그램 버전은 연동 마법사에서 바꿉니다.", ScopePc, "연동 마법사 열기", () =>
        {
            if (OpenIntegrationWizard is { } show) show();
            else if (_main.InspectionLink is { } link) IntegrationWizardRequested?.Invoke(link);
        });
        var confirmDelete = Toggle("confirmDelete", "장치 · 스텝 삭제", "실행 취소할 수 있어도 확인 창을 띄웁니다.", () => ConfirmDeleteDeviceStep, v => ConfirmDeleteDeviceStep = v);
        var confirmClear = Toggle("confirmClear", "검증 결과 지우기", "지운 결과는 다시 실행해야 돌아옵니다.", () => ConfirmClearResults, v => ConfirmClearResults = v);
        var confirmEdit = Toggle("confirmEdit", "실행 중 편집 안내", "실행 중에 편집하려 하면 정지 방법을 알려 줍니다.", () => ConfirmEditWhileRun, v => ConfirmEditWhileRun = v);
        var conditions = Link("captureConditions", "촬영 조건 세트", "레시피 파일에 저장되고 실행 취소할 수 있습니다.", ScopeRecipe, "시뮬레이션에서 열기", () =>
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            navigation.OpenSimulationConditions(ShellNavigationViewModel.SimulationAdvancedConditionsTab);
            if (!navigation.IsSimulationOverviewWorkspace) return;
            navigation.SelectedExperimentTabIndex = 0;
            navigation.SelectedExperimentCaptureSectionIndex = 3;
        });
        var ngRule = Link("ngRule", "NG 투입 규칙", "정상 대조 제품이 NG 순번에 걸리는지 여기서 확인합니다.", ScopeRecipe, "시뮬레이션에서 열기", () =>
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            navigation.OpenSimulationOverviewWorkspaceCommand.Execute(null);
        });
        var configFolder = Link("configFolder", "설정 폴더", "이 PC 설정이 저장되는 곳입니다.", ScopePc, "폴더 열기", () => OpenFolder(StudioUiPreferenceStore.ConfigDirectory()));
        var logFolder = Link("logFolder", "로그 폴더", "오류를 알릴 때 이 폴더의 최근 파일을 함께 보내 주세요.", ScopePc, "폴더 열기", () => OpenFolder(LogDirectory()));

        StudioSettingGroupViewModel G(string title, params StudioSettingRowViewModel[] rows) => new(language(title), rows);
        var current = _currentCategoryId;
        _categories.Clear();
        _categories.Add(new("general", language("일반"), false, [G("표시", theme, palette, langRow), G("시작", startScreen, recentCount)]));
        _categories.Add(new("layout", language("화면 배치"), false, [G("도크 배치", layoutPerMode, layoutReset)]));
        if (MachineModules.Current.Get<IRunRecordStoreFactory>() is not null) _categories.Add(new("run", language("실행"), false, [G("실행 기록", historyKeep)]));
        _categories.Add(new("verify", language("검증"), false, [MainViewModel.TimingChartAvailable ? G("실패 표시", autoCard, timing, attention) : G("실패 표시", autoCard, attention)]));
        if (_main.HasInspectionLink) _categories.Add(new("link", language("검사 연동"), false, [G("현재 레시피", judge, wizard)]));
        _categories.Add(new("confirm", language("확인 창"), false, [G("지우기 전에 확인", confirmDelete, confirmClear), G("실행 중", confirmEdit)]));
        _categories.Add(new("data", language("데이터 · 진단"), false, [G("폴더", configFolder, logFolder)]));
        _categories.Add(new("recipe", language("레시피 값"), true, [ModuleGate.IsLoaded("conditions") ? G("이 레시피에 저장되는 값", conditions, ngRule) : G("이 레시피에 저장되는 값", ngRule)],
            language("이 분류는 레시피 파일의 값으로 가는 길만 보여 줍니다. 값은 각 화면에서 바꿉니다.")));
        _currentCategoryId = current;
        OnPropertyChanged(nameof(Categories));
        OnPropertyChanged(nameof(PcCategories));
        OnPropertyChanged(nameof(RecipeCategories));
        OnPropertyChanged(nameof(PcGroupLabel));
        OnPropertyChanged(nameof(RecipeGroupLabel));
        RefreshPage();
    }

    private string JudgeModeDescription() => OpenVisionLanguageService.Tr(_main.WaitsForExternalInspection
        ? "외부 검사 프로그램과 연동합니다."
        : "내장 판정을 씁니다. 외부 프로그램은 쓰지 않습니다.");

    // 미리 만든 팔레트의 화면 이름. 카탈로그(Settings.Palette.Name.<Id>)가 우선이고, 여기 값은 카탈로그에 줄이 없을 때 쓰는 기본 문구다.
    // Register로 더한 팔레트는 카탈로그 줄이 없으면 라이브러리의 영어 이름(Name)을 쓴다.
    private static readonly Dictionary<string, (string Korean, string English)> PaletteNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["teal"] = ("청록", "Teal"), ["ocean"] = ("바다 파랑", "Ocean"), ["cobalt"] = ("코발트", "Cobalt"), ["indigo"] = ("남색", "Indigo"),
        ["violet"] = ("보라", "Violet"), ["olive"] = ("올리브", "Olive"), ["graphite"] = ("흑연", "Graphite"),
    };

    public static string PaletteName(OvlPalette palette)
    {
        var (korean, english) = PaletteNames.TryGetValue(palette.Id, out var names) ? names : (palette.Name, palette.Name);
        return OpenVisionLanguageService.T("Settings.Palette.Name." + palette.Id, korean, english);
    }

    private static StudioSettingOption PaletteOption(OvlPalette palette)
    {
        var swatch = new System.Windows.Media.SolidColorBrush(palette.GetColor(OvlThemeMode.Light, OvlPaletteColor.AccentStrong));
        swatch.Freeze();
        var name = PaletteName(palette);
        var toolTip = palette.IsDefault
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Settings.Palette.DefaultName", "{0} (기본)", "{0} (default)"), name)
            : name;
        return new StudioSettingOption(palette.Id, name, swatch, toolTip);
    }

    /// <summary>저장 값(Id)을 팔레트로 바꾼다. null · 빈 값 · 모르는 Id는 기본 팔레트다(저장 파일은 고치지 않는다).</summary>
    public static OvlPalette ResolvePalette(string? id)
    {
        OvlPalettes.TryGet(id, out var palette);
        return palette;
    }

    /// <summary>
    /// 앱 시작 때 창을 만들기 전에 한 번 부른다. 저장한 팔레트가 기본이 아니면 적용하고, 기본이면 OvlTheme을 건드리지 않는다.
    /// 테마 모드는 저장하지 않으므로 지금처럼 Light로 시작한다.
    /// </summary>
    public static OvlPalette ApplySavedPalette(StudioUiPreferenceStore store)
    {
        var palette = ResolvePalette(store.Read().ThemePalette);
        if (!palette.IsDefault) OvlTheme.ApplyPalette(palette);
        return palette;
    }

    // 견본을 고르면 바로 적용 · 저장하고 테마 줄과 같은 방식으로 알린다. 확인 · 취소 단추는 없다.
    private void SelectPalette(string id)
    {
        var palette = ResolvePalette(id);
        OvlTheme.ApplyPalette(palette);
        _store.Update(p => p with { ThemePalette = palette.IsDefault ? null : palette.Id });
        _main.ShowToast(string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Settings.Palette.Toast", "색상 팔레트: {0}", "Color palette: {0}"), PaletteName(palette)));
    }

    private void RefreshPage()
    {
        foreach (var category in _categories) category.IsCurrent = !IsSearching && category.Id == _currentCategoryId;
        var query = _searchText.Trim();
        if (query.Length == 0)
        {
            PageGroups = CurrentCategory?.Groups ?? [];
        }
        else
        {
            var groups = new List<StudioSettingGroupViewModel>();
            foreach (var category in _categories)
                foreach (var group in category.Groups)
                {
                    var rows = group.Rows.Where(r => $"{r.Title} {r.Description} {category.Name}".Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
                    if (rows.Count > 0) groups.Add(new StudioSettingGroupViewModel($"{category.Name} · {group.Title}", rows));
                }
            PageGroups = groups;
        }
        OnPropertyChanged(nameof(PageNote));
        OnPropertyChanged(nameof(HasPageNote));
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(ShowNoResult));
        OnPropertyChanged(nameof(NoResultText));
        OnPropertyChanged(nameof(CrumbText));
    }

    private void RefreshRows()
    {
        foreach (var row in _categories.SelectMany(c => c.Groups).SelectMany(g => g.Rows)) row.Refresh();
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ThemeModeName)) RefreshRows();
    }

    private void OnNavigationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellNavigationViewModel.SelectedLanguageOption)) Rebuild();
    }

    public static string LogDirectory() => Path.Combine(StudioUiPreferenceStore.ConfigDirectory(), "LOG");
}
