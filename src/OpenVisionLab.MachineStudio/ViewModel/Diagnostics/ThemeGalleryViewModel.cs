using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>컨트롤 모음의 상태 칸. 설계 3절 표의 열 순서다(바꾼 값은 입력 칸에서 고름 자리를 쓴다).</summary>
public enum ThemeGalleryState { Normal, Hover, Pressed, Focused, Disabled, Selected, Changed, Error, ReadOnly }

/// <summary>
/// 역할: 테마 컨트롤 모음 창(개발판 전용)의 상태. 팔레트 견본 줄과 개발판 판별을 맡는다. 컨트롤 칸은 창이 만든다(ThemeGalleryWindow).
/// 개발판 판별: 빌드 버전(AssemblyInformationalVersion, Directory.Build.props의 Version)이 "X.Y.Z-dev.N"이면 개발판이다.
///   공개 저장소에는 "-dev"가 들어간 버전을 올리지 않는다는 버전 규칙(AGENTS.md "버전 관리 규칙")을 그대로 쓴다. 디버그 · 릴리스 구성과는 무관하다.
/// 팔레트: 견본을 누르면 OvlTheme.ApplyPalette로 앱 전체에 바로 적용하지만 설정 파일에는 저장하지 않는다.
///   창을 닫으면 RestorePalette가 연 때의 팔레트로 되돌린다(설정 창의 저장 값과 실제 색이 어긋나지 않게).
/// 룩(2026-12-05): 룩 줄(기본 · 실험 룩)도 같은 방식이다. OvlTheme.ApplyLook으로 바로 적용하고 저장하지 않으며, 창을 닫으면 연 때의 룩으로 되돌린다.
///   실험 룩(OvlLook.IsExperimental)은 설정 창에는 내지 않고 이 창에서만 바꿔 본다(사용자 결정).
/// </summary>
public sealed class ThemeGalleryViewModel : ViewModelBase, IDisposable
{
    private readonly OvlPalette _openedWith;
    private readonly OvlLook _openedWithLook;
    private bool _disposed;
    private string _lookName = string.Empty;
    private string _paletteName = string.Empty;

    public ThemeGalleryViewModel()
    {
        _openedWith = OvlTheme.Palette;
        _openedWithLook = OvlTheme.Look;
        LookOptions = new ReadOnlyCollection<StudioSettingOption>(OvlLooks.All.Select(look => new StudioSettingOption(look.Id, LookName(look))).ToList());
        SelectLookCommand = new RelayCommand(p => SelectLook(p as string), useCommandManagerRequery: false);
        PaletteOptions = new ReadOnlyCollection<StudioSettingOption>(OvlPalettes.All.Select(CreateOption).ToList());
        SelectPaletteCommand = new RelayCommand(p => SelectPalette(p as string), useCommandManagerRequery: false);
        OvlTheme.PaletteChanged += OnPaletteChanged;
        OvlTheme.LookChanged += OnPaletteChanged;
        Refresh();
    }

    /// <summary>이 실행 파일이 개발판이면 true. 도움말 메뉴의 [테마 컨트롤 모음…] 항목은 이 값이 true일 때만 보인다.</summary>
    public static bool IsAvailable { get; } = IsDevelopmentBuild(BuildIdentity.Current);

    /// <summary>
    /// 빌드 식별 문자열(예: "0.3.0-dev.21+abc123")이 개발판이면 true. "+" 뒤 빌드 메타데이터는 보지 않는다.
    /// "-dev" 다음이 끝이거나 "."이면 개발판으로 본다("0.3.0-devices" 같은 다른 꼬리표는 아님).
    /// </summary>
    public static bool IsDevelopmentBuild(string? identity)
    {
        if (string.IsNullOrWhiteSpace(identity)) return false;
        var version = identity.Split('+')[0].Trim();
        var dash = version.IndexOf('-');
        if (dash < 0) return false;
        foreach (var label in version[(dash + 1)..].Split('.', '-'))
            if (string.Equals(label, "dev", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public IReadOnlyList<StudioSettingOption> PaletteOptions { get; }

    /// <summary>룩 줄(OvlLooks.All 순서: 기본 룩 다음 실험 룩).</summary>
    public IReadOnlyList<StudioSettingOption> LookOptions { get; }

    public ICommand SelectLookCommand { get; }

    /// <summary>지금 룩의 화면 이름.</summary>
    public string CurrentLookName { get => _lookName; private set => SetProperty(ref _lookName, value); }

    public void SelectLook(string? id)
    {
        OvlLooks.TryGet(id, out var look);
        OvlTheme.ApplyLook(look);
        Refresh();
    }

    /// <summary>룩의 화면 이름. 실험 룩은 이름 뒤에 (실험)이 붙은 번역 값이다.</summary>
    public static string LookName(OvlLook look) => look.Id switch
    {
        "fluent" => OpenVisionLanguageService.T(look.NameKey, "Windows 11 정렬", "Windows 11 aligned"),
        "quiet" => OpenVisionLanguageService.T(look.NameKey, "조용한 정밀(실험)", "Quiet precision (experimental)"),
        _ => look.Id,
    };

    public ICommand SelectPaletteCommand { get; }

    /// <summary>지금 팔레트의 화면 이름(설정 창과 같은 이름).</summary>
    public string PaletteName { get => _paletteName; private set => SetProperty(ref _paletteName, value); }

    public void SelectPalette(string? id)
    {
        OvlPalettes.TryGet(id, out var palette);
        OvlTheme.ApplyPalette(palette);
        Refresh();
    }

    /// <summary>창을 닫을 때 부른다. 연 때의 팔레트 · 룩과 다르면 되돌린다.</summary>
    public void RestorePalette()
    {
        if (!ReferenceEquals(OvlTheme.Palette, _openedWith)) OvlTheme.ApplyPalette(_openedWith);
        if (!ReferenceEquals(OvlTheme.Look, _openedWithLook)) OvlTheme.ApplyLook(_openedWithLook);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        OvlTheme.LookChanged -= OnPaletteChanged;
        RestorePalette();
    }

    private void OnPaletteChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        foreach (var option in PaletteOptions) option.IsSelected = string.Equals(option.Value, OvlTheme.Palette.Id, StringComparison.OrdinalIgnoreCase);
        PaletteName = StudioSettingsViewModel.PaletteName(OvlTheme.Palette);
        foreach (var option in LookOptions) option.IsSelected = string.Equals(option.Value, OvlTheme.Look.Id, StringComparison.OrdinalIgnoreCase);
        CurrentLookName = LookName(OvlTheme.Look);
    }

    // 설정 창 색상 팔레트 줄과 같은 견본(밝은 테마의 AccentStrong)과 이름.
    private static StudioSettingOption CreateOption(OvlPalette palette)
    {
        var swatch = new SolidColorBrush(palette.GetColor(OvlThemeMode.Light, OvlPaletteColor.AccentStrong));
        swatch.Freeze();
        var name = StudioSettingsViewModel.PaletteName(palette);
        return new StudioSettingOption(palette.Id, name, swatch, name);
    }
}
