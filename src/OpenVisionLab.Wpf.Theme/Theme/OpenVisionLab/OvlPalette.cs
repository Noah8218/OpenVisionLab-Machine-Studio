using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 이름 붙은 강조색 묶음 하나. Light · Dark 기준마다 칸(<see cref="OvlPaletteColor"/>) 10개의 색을 갖는다. 만든 뒤에는 바뀌지 않는다.
/// 바탕 · 글자 · 선 · 상태색은 갖지 않는다(색 사전의 고정 값).
/// 연관: OvlPalettes(미리 만든 팔레트와 등록), OvlPaletteMath(씨앗 색 계산), OvlTheme(적용 · 전환은 WP-B).
/// </summary>
public sealed class OvlPalette
{
    private static readonly int SlotCount = Enum.GetValues<OvlPaletteColor>().Length;

    // 칸 → 색 사전 토큰 이름(접두사 없음). 적용하는 쪽이 "Ovl.Color." + 이름(Color)과 "Ovl." + 이름(브러시) 두 키를 만든다.
    // Light 17개. 같은 칸의 토큰은 지금 Light 사전에서 값이 서로 같다(OvlPaletteTests가 확인).
    private static readonly (string Token, OvlPaletteColor Color)[] LightTokens =
    {
        ("accent", OvlPaletteColor.Accent), ("workspace-accent", OvlPaletteColor.Accent), ("teal-800", OvlPaletteColor.Accent),
        ("cta-bg", OvlPaletteColor.AccentStrong), ("teal-700", OvlPaletteColor.AccentStrong), ("r51-accent", OvlPaletteColor.AccentStrong),
        ("studio-active-text", OvlPaletteColor.AccentStrong),
        ("x-cta-hover", OvlPaletteColor.AccentHover),
        ("teal-600", OvlPaletteColor.AccentBright), ("r51-teal", OvlPaletteColor.AccentBright),
        ("accent2", OvlPaletteColor.AccentSoft), ("studio-selected", OvlPaletteColor.AccentSoft),
        ("accent-tint", OvlPaletteColor.AccentTint),
        ("workspace-soft", OvlPaletteColor.AccentWash),
        ("cta-fg", OvlPaletteColor.OnAccent), ("accent-fg", OvlPaletteColor.OnAccent),
        ("x-input-focus-ring", OvlPaletteColor.FocusRing),
    };

    // Dark 16개: Light에서 teal-800을 뺐다. Dark 사전의 teal-800(#0D9488)은 Ovl.accent(#2DD4BF)와 값이 달라
    // 어느 칸에 묶어도 기본 팔레트가 Dark 값을 바꾸게 된다. 그래서 Dark에서는 팔레트가 teal-800을 덮지 않는다.
    // 설계가 Dark에 더하자고 한 pressed-bg · pressed-line은 Dark 사전 값이 #334155 · #64748B(회청색)이라 강조색 계열이 아니어서 넣지 않았다.
    private static readonly (string Token, OvlPaletteColor Color)[] DarkTokens =
        LightTokens.Where(t => t.Token != "teal-800").ToArray();

    // 옛 팔레트(OpenVisionMachineTheme.xaml) 이름 → 칸. "Color." + 이름(Color)과 이름(브러시) 두 키. Light 기준 값이 기본 팔레트와 같다.
    private static readonly (string LegacyName, OvlPaletteColor Color)[] LegacyTokens =
    {
        ("Accent.Primary", OvlPaletteColor.AccentStrong), ("Accent.Hover", OvlPaletteColor.AccentHover),
        ("Accent.Pressed", OvlPaletteColor.AccentPressed), ("Accent.Soft", OvlPaletteColor.AccentTint),
        ("State.Selected", OvlPaletteColor.Accent), ("Surface.Selected", OvlPaletteColor.AccentSoft),
        ("Text.OnAccent", OvlPaletteColor.OnAccent),
    };

    private readonly Color[] _light;
    private readonly Color[] _dark;

    internal OvlPalette(string id, string name, Color seed, bool isDefault,
        IReadOnlyDictionary<OvlPaletteColor, Color> light, IReadOnlyDictionary<OvlPaletteColor, Color> dark)
        : this(id, name, seed, isDefault, ToSlots(light, nameof(light)), ToSlots(dark, nameof(dark)))
    {
    }

    private OvlPalette(string id, string name, Color seed, bool isDefault, Color[] light, Color[] dark)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        Name = name;
        Seed = seed;
        IsDefault = isDefault;
        _light = light;
        _dark = dark;
    }

    /// <summary>저장 값("teal" 등). 화면에는 보이지 않는다.</summary>
    public string Id { get; }

    /// <summary>영어 이름. 앱은 Id로 번역 이름을 찾는다.</summary>
    public string Name { get; }

    /// <summary>칸을 만든 씨앗 색(불투명). 기본 팔레트는 지금 AccentStrong 값이다.</summary>
    public Color Seed { get; }

    /// <summary>
    /// 기본 팔레트(청록)만 true다. 적용하는 쪽은 이 값이 true면 색 사전을 덮지 않는다.
    /// <see cref="With"/>로 값을 바꾼 팔레트는 false다.
    /// </summary>
    public bool IsDefault { get; }

    /// <summary>baseTheme은 Light 또는 Dark다. System을 넘기면 ArgumentException.</summary>
    public Color GetColor(OvlThemeMode baseTheme, OvlPaletteColor color) => Slots(baseTheme)[Index(color)];

    /// <summary>
    /// 칸 하나를 바꾼 새 팔레트를 돌려준다(DevExpress SetColor에 해당). Id · Name · Seed는 그대로이고 IsDefault는 false다.
    /// 값이 지금과 같으면 이 객체를 그대로 돌려준다. 대비를 다시 맞추지 않는다.
    /// </summary>
    public OvlPalette With(OvlThemeMode baseTheme, OvlPaletteColor color, Color value)
    {
        var index = Index(color);
        if (Slots(baseTheme)[index] == value)
        {
            return this;
        }

        var light = (Color[])_light.Clone();
        var dark = (Color[])_dark.Clone();
        (baseTheme == OvlThemeMode.Dark ? dark : light)[index] = value;
        return new OvlPalette(Id, Name, Seed, isDefault: false, light, dark);
    }

    /// <summary>
    /// 씨앗 색 하나로 Light · Dark 칸을 채운다(<see cref="OvlPaletteMath.Derive"/>). 씨앗 색의 알파는 무시한다.
    /// 읽기 어려운 씨앗 색(노랑, 밝은 하늘색, 흰색 등)은 Light에서 대비 조건을 만족할 때까지 어둡게 보정된다.
    /// </summary>
    public static OvlPalette FromSeed(string id, string name, Color seed)
    {
        var opaque = Color.FromRgb(seed.R, seed.G, seed.B);
        return new OvlPalette(id, name, opaque, isDefault: false,
            OvlPaletteMath.Derive(opaque, OvlThemeMode.Light), OvlPaletteMath.Derive(opaque, OvlThemeMode.Dark));
    }

    /// <summary>칸 → 색 사전 토큰 대응(접두사 없는 이름). Light 17개, Dark 16개. 적용 코드(WP-B)와 시험이 쓴다.</summary>
    internal static IReadOnlyList<(string Token, OvlPaletteColor Color)> TokenMap(OvlThemeMode baseTheme) => baseTheme switch
    {
        OvlThemeMode.Light => LightTokens,
        OvlThemeMode.Dark => DarkTokens,
        _ => throw new ArgumentException("Token maps exist for Light and Dark only.", nameof(baseTheme)),
    };

    /// <summary>칸 → 옛 팔레트 이름(Color.&lt;이름&gt; · 브러시 &lt;이름&gt;). Light 기준 맞춤에 쓴다(WP-B).</summary>
    internal static IReadOnlyList<(string LegacyName, OvlPaletteColor Color)> LegacyMap => LegacyTokens;

    private Color[] Slots(OvlThemeMode baseTheme) => baseTheme switch
    {
        OvlThemeMode.Light => _light,
        OvlThemeMode.Dark => _dark,
        OvlThemeMode.System => throw new ArgumentException("A palette holds Light and Dark colors; resolve System first.", nameof(baseTheme)),
        _ => throw new ArgumentOutOfRangeException(nameof(baseTheme), baseTheme, null),
    };

    private static int Index(OvlPaletteColor color) =>
        (int)color >= 0 && (int)color < SlotCount ? (int)color : throw new ArgumentOutOfRangeException(nameof(color), color, null);

    private static Color[] ToSlots(IReadOnlyDictionary<OvlPaletteColor, Color> colors, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(colors, parameterName);
        var slots = new Color[SlotCount];
        for (var i = 0; i < SlotCount; i++)
        {
            if (!colors.TryGetValue((OvlPaletteColor)i, out slots[i]))
            {
                throw new ArgumentException($"Palette color {(OvlPaletteColor)i} is missing.", parameterName);
            }
        }

        return slots;
    }
}
