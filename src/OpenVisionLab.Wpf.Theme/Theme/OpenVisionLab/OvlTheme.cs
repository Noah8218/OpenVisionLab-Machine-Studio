using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace OpenVisionLab.MachineStudio.Theme;

public enum OvlThemeMode { Light, Dark, System }

/// <summary>
/// 역할: 테마의 네 축(모드 Light/Dark · 룩 · 팔레트, 그리고 지금은 하나뿐인 밀도)을 응용 프로그램 자원에 적용한다.
/// 흐름: Apply / ApplyLook / ApplyPalette → System이면 Windows 앱 테마 설정을 읽음 → OvlTokenComposer로 토큰 한 벌(OvlTokenDictionary)을 새로 만듦
///       → Application.Resources 병합 목록 맨 끝 한 칸을 바꿔 끼움(변경 알림 1회) → 옛 팔레트(OpenVisionMachineTheme)를 Ovl 색에 맞춤
///       → (모드가 바뀌었으면) WPF-UI Fluent 사전 교체 → ModeChanged · LookChanged · PaletteChanged → AppearanceChanged.
/// 상태: 정적. 모드 · 적용된 모드 · 룩 · 팔레트를 기억하고, System 모드일 때만 UserPreferenceChanged를 한 번 구독한다(모드 변경 · Shutdown · 앱 종료 때 해제).
/// UI 스레드에서만 부른다.
/// 연관: OvlTokenComposer · OvlTokenDictionary(토큰 합치기), OvlLooks · OvlPalettes(고를 수 있는 값), OpenVisionLab.xaml(기본값 사전이 든 묶음), App.xaml.
/// </summary>
public static class OvlTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static bool _subscribed;

    // 기본은 Light다(어두운 모드는 Apply로 명시할 때만). 옛 팔레트와 WPF-UI Fluent 사전은 적용 때 따라 바뀐다.
    // 시안 기본은 시스템이나, 어두운 테마 점검 뒤에 바꾼다(view-w0-foundation.md).
    public static OvlThemeMode Mode { get; private set; } = OvlThemeMode.Light;

    /// <summary>실제로 적용된 사전. Mode가 System이어도 Light 또는 Dark 중 하나다.</summary>
    public static OvlThemeMode Applied { get; private set; } = OvlThemeMode.Light;

    /// <summary>적용된 색상 팔레트. 처음에는 <see cref="OvlPalettes.Default"/>이고, 모드 · 룩을 바꿔도 유지된다.</summary>
    public static OvlPalette Palette { get; private set; } = OvlPalettes.Default;

    /// <summary>적용된 룩. 처음에는 <see cref="OvlLooks.Default"/>이고, 모드 · 팔레트를 바꿔도 유지된다.</summary>
    public static OvlLook Look { get; private set; } = OvlLooks.Default;

    /// <summary>모드를 적용할 때마다(Apply) 한 번. ApplyPalette · ApplyLook에서는 오지 않는다.</summary>
    public static event EventHandler? ModeChanged;

    /// <summary>팔레트가 다른 객체로 바뀌었을 때만 한 번.</summary>
    public static event EventHandler? PaletteChanged;

    /// <summary>룩이 다른 객체로 바뀌었을 때만 한 번.</summary>
    public static event EventHandler? LookChanged;

    /// <summary>Apply 호출마다, 그리고 ApplyPalette · ApplyLook이 값을 바꿨을 때 마지막에 한 번. 색을 코드에서 읽어 그리는 쪽이 구독한다.</summary>
    public static event EventHandler? AppearanceChanged;

    /// <summary>모드만 바꾼다. 룩 · 팔레트는 지금 것을 새 모드의 값으로 다시 적용한다.</summary>
    public static void Apply(OvlThemeMode mode) => Apply(mode, Palette, Look);

    /// <summary>모드와 팔레트를 바꾼다. 룩은 유지한다.</summary>
    public static void Apply(OvlThemeMode mode, OvlPalette palette) => Apply(mode, palette, Look);

    public static void Apply(OvlThemeMode mode, OvlPalette palette, OvlLook look)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(look);
        var paletteChanged = !ReferenceEquals(palette, Palette);
        var lookChanged = !ReferenceEquals(look, Look);
        Mode = mode;
        Palette = palette;
        Look = look;
        if (mode == OvlThemeMode.System) Subscribe(); else Unsubscribe();
        ApplyTokens(mode == OvlThemeMode.System ? (AppsUseLightTheme() ? OvlThemeMode.Light : OvlThemeMode.Dark) : mode, syncFluent: true);
        ModeChanged?.Invoke(null, EventArgs.Empty);
        if (lookChanged) LookChanged?.Invoke(null, EventArgs.Empty);
        if (paletteChanged) PaletteChanged?.Invoke(null, EventArgs.Empty);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>모드는 그대로 두고 팔레트만 바꾼다. 같은 객체를 다시 넘기면 아무 것도 하지 않는다(With는 Id를 유지하므로 Id로 비교하지 않는다).</summary>
    public static void ApplyPalette(OvlPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        if (ReferenceEquals(palette, Palette)) return;
        Palette = palette;
        ApplyTokens(Applied, syncFluent: false);
        PaletteChanged?.Invoke(null, EventArgs.Empty);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>모드 · 팔레트는 그대로 두고 룩만 바꾼다. 같은 객체를 다시 넘기면 아무 것도 하지 않는다.</summary>
    public static void ApplyLook(OvlLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (ReferenceEquals(look, Look)) return;
        Look = look;
        ApplyTokens(Applied, syncFluent: false);
        LookChanged?.Invoke(null, EventArgs.Empty);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Shutdown() => Unsubscribe();

    // 토큰 한 벌을 새로 만들어 Application.Resources 병합 목록 맨 끝 한 칸을 바꿔 끼운다(층 구조 설계 3.4).
    // 앱 묶음(OpenVisionLab.xaml) 안의 병합 목록을 바꾸면 DynamicResource 소비자가 다시 풀리지 않았다(2026-12-05 시험 호스트에서 확인).
    // 응용 프로그램 최상위 목록의 추가 · 교체 · 제거는 바로 다시 풀리므로 적용 사전은 항상 최상위 목록 맨 끝에 한 개만 둔다.
    // 키를 하나씩 고치지 않는다. 키를 하나 쓸 때마다 WPF가 열린 창의 트리를 훑기 때문이다
    // (컨베이어 시편 셸, 요소 약 5,300개: 사전 바꿔 끼우기 중앙값 약 50 ms, 키 35개 하나씩 약 530 ms. 2026-12-05 측정, OvlPaletteApplyTests.MeasurePaletteSwitchTimeOnConveyorShell).
    private static void ApplyTokens(OvlThemeMode resolved, bool syncFluent)
    {
        Applied = resolved;
        KeepWindowsAccentOut();
        var tokens = new OvlTokenDictionary(resolved, Look, Palette, isApplied: true);
        var merged = Application.Current.Resources.MergedDictionaries;
        var existing = merged.OfType<OvlTokenDictionary>().Where(d => d.IsApplied).ToList();
        if (existing.Count == 1 && ReferenceEquals(merged[merged.Count - 1], existing[0])) merged[merged.Count - 1] = tokens;
        else
        {
            foreach (var old in existing) merged.Remove(old);
            merged.Add(tokens);
        }

        // 옛 팔레트는 적용 사전의 Ovl 색을 읽어 맞추므로 교체 뒤에 맞춘다.
        SyncLegacyPalette(resolved);
        if (syncFluent) SyncFluentTheme(resolved);
    }

    // WPF-UI 4.3은 UiApplication.Current.Resources를 처음 읽을 때(TitleBar · FontIcon 생성, 앱 테마 조회) Windows 강조색으로
    // Application.Resources 최상위에 AccentFillColor* · SystemAccentColor* 등을 쓴다(UiApplication.Resources → ApplicationAccentColorManager.ApplySystemAccent).
    // 최상위 키는 병합 사전보다 먼저 찾히므로 OpenVisionMachineTheme의 강조색 맞춤과 팔레트 색이 가려진다
    // (2026-12-05 통합 실행: 셸 제목 줄을 만든 뒤 AccentFillColorTertiaryBrush가 #0067C0). 강조색은 팔레트가 정하므로 그 쓰기를 끄고,
    // 이미 써 넣은 키는 지워 병합 사전 값이 다시 보이게 한다. 최상위 Keys만 본다(Contains는 병합 사전까지 찾는다). 지울 키가 없으면 쓰지 않는다.
    private static void KeepWindowsAccentOut()
    {
        global::Wpf.Ui.UiApplication.Current.ApplySystemAccentColor = false;
        var top = Application.Current.Resources;
        foreach (var key in top.Keys.OfType<string>().Where(WpfUiSystemAccentKeys.Contains).ToList()) top.Remove(key);
    }

    // WPF-UI 4.3 ApplicationAccentColorManager.UpdateColorResources가 Application.Resources 최상위에 쓰는 키.
    private static readonly HashSet<string> WpfUiSystemAccentKeys = new(StringComparer.Ordinal)
    {
        "SystemAccentColor", "SystemAccentColorPrimary", "SystemAccentColorSecondary", "SystemAccentColorTertiary",
        "SystemAccentBrush", "SystemFillColorAttentionBrush", "AccentFillColorSelectedTextBackgroundBrush",
        "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush", "AccentTextFillColorDisabled",
        "AccentFillColorDefault", "AccentFillColorDefaultBrush", "AccentFillColorSecondary", "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiary", "AccentFillColorTertiaryBrush",
        "TextOnAccentFillColorPrimary", "TextOnAccentFillColorSecondary", "TextOnAccentFillColorDisabled", "TextOnAccentFillColorSelectedText",
    };

    // 옛 이름(Color.<이름> / 브러시 <이름>) → Ovl 색 이름. Overlay · *Surface/*Border · Scene.* · Accent.Pressed · State.Ready/Forced · ModalScrim은 어두운 값이 없어 뺀다.
    private static readonly (string Legacy, string Ovl)[] LegacyMap =
    {
        ("Shell.WorkbarSurface", "chrome"), ("Surface.Root", "bg"), ("Surface.Panel", "panel"), ("Surface.Raised", "raised"),
        ("Surface.Hover", "hover"), ("Surface.Selected", "accent2"), ("Surface.Input", "panel"), ("Surface.Disabled", "dis-bg"),
        ("Surface.Pressed", "pressed-bg"), ("Surface.Tinted", "n1"), ("Border.Default", "line2"), ("Border.Subtle", "line"),
        ("Border.Disabled", "dis-line"), ("Text.Primary", "text"), ("Text.Secondary", "muted"), ("Text.Disabled", "dis-fg"),
        ("Text.OnAccent", "cta-fg"), ("Accent.Primary", "cta-bg"), ("Accent.Hover", "x-cta-hover"), ("Accent.Soft", "accent-tint"),
        ("State.Running", "ok"), ("State.Paused", "warn"), ("State.Warning", "warn"), ("State.Fault", "bad"),
        ("State.Vision", "info"), ("State.Selected", "accent"),
    };

    private static ResourceDictionary? FindDictionary(ResourceDictionary root, Func<ResourceDictionary, bool> matches)
    {
        // Contains가 병합 사전까지 보는지 불확실하므로 자식을 먼저 찾아 항목을 실제로 가진 사전을 우선한다.
        foreach (var child in root.MergedDictionaries)
            if (FindDictionary(child, matches) is { } found) return found;
        return matches(root) ? root : null;
    }

    // 옛 팔레트를 Ovl 색에 맞춘다. 룩이 생긴 뒤로는 Light에서도 LegacyMap대로 적용 사전의 Ovl 색을 따른다(층 구조 설계 3.4).
    // 그래서 아직 Ovl 토큰으로 옮기지 않은 화면(Surface.* · Text.* · State.* 사용)도 룩의 면 · 글 · 상태 색을 받는다.
    // 팔레트 강조색 키 중 Ovl 대응이 없는 것(Accent.Pressed)은 팔레트 칸 값을 쓴다. 기본 팔레트의 칸 값은 XAML 원본과 같다(OvlPaletteTests).
    private static void SyncLegacyPalette(OvlThemeMode resolved)
    {
        var legacy = FindDictionary(Application.Current.Resources, d => d.Contains("Color.Surface.Panel"));
        if (legacy is null) return;
        var paletteSlots = OvlPalette.LegacyMap.ToDictionary(m => m.LegacyName, m => m.Color);
        foreach (var name in LegacyMap.Select(m => m.Legacy).Union(paletteSlots.Keys))
        {
            if (!legacy.Contains("Color." + name)) continue;
            var color = OvlNameOf(name) is { } ovlName ? (Color)Application.Current.FindResource("Ovl.Color." + ovlName) : Palette.GetColor(resolved, paletteSlots[name]);
            // 값이 같으면 쓰지 않는다. 자원 키를 하나 쓸 때마다 WPF가 열린 창의 트리를 훑으므로 바뀐 키만 쓴다.
            if (legacy["Color." + name] is not Color current || current != color) legacy["Color." + name] = color;
            if (legacy[name] is not SolidColorBrush brush || brush.Color == color) continue;
            if (brush.IsFrozen) legacy[name] = new SolidColorBrush(color);
            else brush.Color = color;
        }

        // WPF-UI 강조색 브러시: 사전 안 브러시의 DynamicResource는 처음 한 번만 풀리므로(OpenVisionMachineTheme.xaml 주석) 색을 직접 맞춘다.
        // 브러시 객체를 고치므로 이 브러시를 이미 든 컨트롤도 바로 바뀐다. 값이 같으면 건드리지 않아 Light + 기본 팔레트는 XAML 그대로다.
        foreach (var (key, ovlName) in FluentAccentMap)
        {
            if (legacy[key] is not SolidColorBrush brush) continue;
            var color = ovlName is null ? (Color)legacy["Color.Accent.Pressed"] : (Color)Application.Current.FindResource("Ovl.Color." + ovlName);
            if (brush.Color == color) continue;
            if (brush.IsFrozen) legacy[key] = new SolidColorBrush(color);
            else brush.Color = color;
        }
    }

    // OpenVisionMachineTheme.xaml의 WPF-UI 강조색 키 → Ovl 색 이름. null은 눌림 색(옛 Color.Accent.Pressed. Ovl 대응 없음).
    // 팔레트가 바꾸는 색(cta-bg · x-cta-hover · cta-fg · accent2 · 눌림 색)을 쓰는 키만 둔다. dis-* · text 키는 팔레트와 무관해 XAML 그대로 둔다.
    private static readonly (string Key, string? Ovl)[] FluentAccentMap =
    {
        ("AccentFillColorDefaultBrush", "cta-bg"), ("AccentFillColorSecondaryBrush", "x-cta-hover"), ("AccentFillColorTertiaryBrush", null),
        ("SystemAccentColorPrimaryBrush", "cta-bg"), ("SystemAccentColorSecondaryBrush", "x-cta-hover"), ("SystemAccentColorTertiaryBrush", null),
        ("TextOnAccentFillColorPrimaryBrush", "cta-fg"), ("TextOnAccentFillColorSecondaryBrush", "cta-fg"),
        ("AccentFillColorSelectedTextBackgroundBrush", "accent2"),
        ("CheckBoxCheckBackgroundFillChecked", "cta-bg"), ("CheckBoxCheckBackgroundFillCheckedPointerOver", "x-cta-hover"),
        ("CheckBoxCheckBackgroundFillCheckedPressed", null), ("CheckBoxCheckGlyphForeground", "cta-fg"), ("ComboBoxItemPillFillBrush", "cta-bg"),
    };

    private static string? OvlNameOf(string legacyName)
    {
        foreach (var (legacy, ovl) in LegacyMap)
            if (legacy == legacyName) return ovl;
        return null;
    }

    // WPF-UI Fluent 컨트롤(ScrollBar · ListBox · DataGrid · Menu · ToolTip 등)은 ThemesDictionary의 Light/Dark 브러시를 쓴다. 이 사전도 같이 바꿔야 어두운 모드에 밝은 색이 안 섞인다.
    private static void SyncFluentTheme(OvlThemeMode resolved)
    {
        var fluent = FindDictionary(Application.Current.Resources,
            d => d is global::Wpf.Ui.Markup.ThemesDictionary) as global::Wpf.Ui.Markup.ThemesDictionary;
        if (fluent is not null) fluent.Theme = resolved == OvlThemeMode.Dark ? global::Wpf.Ui.Appearance.ApplicationTheme.Dark : global::Wpf.Ui.Appearance.ApplicationTheme.Light;
    }

    private static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
    }

    private static void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Application.Current.Exit += OnExit;
    }

    private static void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (Application.Current is { } app) app.Exit -= OnExit;
    }

    private static void OnExit(object sender, ExitEventArgs e) => Unsubscribe();

    // 이 이벤트는 시스템 이벤트 스레드에서 오므로 UI 스레드로 넘겨 적용한다.
    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        Application.Current?.Dispatcher.BeginInvoke(() => { if (Mode == OvlThemeMode.System) Apply(OvlThemeMode.System); });
    }
}
