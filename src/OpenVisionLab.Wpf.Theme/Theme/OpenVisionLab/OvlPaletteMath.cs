using System.Collections.ObjectModel;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 팔레트 색 계산. sRGB ↔ OKLCH 변환, WCAG 2 대비, 씨앗 색 하나에서 강조색 칸 10개 만들기.
/// Application · Dispatcher를 쓰지 않는 순수 계산이라 어느 스레드에서나 부를 수 있다.
/// 기준 구현: 설정 창 시안 초안(pixel_dock_palette_draft.html)의 PALDRAFT.deriveLight. 상수와 계산 순서를 그대로 옮겼다.
/// 기준 구현과 다른 점(Light):
///   - AccentStrong은 흰색뿐 아니라 Ovl.chrome(#F8F8F8) · Ovl.sel(#E8E8E8) 위에서도 4.5:1이 될 때까지 밝기를 낮춘다.
///     설계 3.5가 기본 외 팔레트에 요구하는 조건이고, 기준 구현은 흰색만 확인해서 노랑 같은 씨앗 색에서 이 조건을 놓친다.
///     미리 만든 팔레트 6개(청록 제외)의 씨앗 색은 이미 이 조건을 만족해 결과가 기준 구현과 같다.
///   - AccentHover · AccentPressed(흰 글자 4.5:1)와 AccentBright(흰 바탕 3:1)는 계산 값이 조건에 못 미칠 때만 더 낮춘다.
///     조건을 이미 만족하면 값을 바꾸지 않으므로 미리 만든 팔레트에서는 기준 구현과 같다.
/// Dark 규칙은 구조만 둔 것이다(어두운 테마 검토 전, 값은 검토 · 조정하지 않음).
/// </summary>
public static class OvlPaletteMath
{
    // 팔레트가 바꾸지 않는 Light 고정 토큰 값: Ovl.panel(흰색), Ovl.chrome, Ovl.sel.
    private static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color LightChrome = Color.FromRgb(0xF8, 0xF8, 0xF8);
    private static readonly Color LightSelection = Color.FromRgb(0xE8, 0xE8, 0xE8);

    // Dark 고정 토큰 값: Ovl.bg와 Dark의 Ovl.cta-fg가 같은 #0B1220이다.
    private static readonly Color DarkInk = Color.FromRgb(0x0B, 0x12, 0x20);

    private const double TextContrast = 4.5;
    private const double GraphicContrast = 3.0;
    private const double LightnessStep = 0.005;
    private const int MaxLightnessSteps = 200;
    private const double ChromaStep = 0.004;
    private const double GamutTolerance = 0.0005;
    private const byte FocusRingAlpha = 0x2E;

    // Light: 섞는 비율은 AccentStrong의 몫이다(나머지는 흰색). 기본 팔레트 값(#E4F4EF 등)이 #0F766E와 흰색 사이에서 차지하는 비율에서 잡았다.
    private const double LightTintShare = 0.14;
    private const double LightSoftShare = 0.105;
    private const double LightWashShare = 0.085;
    private const double LightHoverShift = -0.035;
    private const double LightPressedShift = -0.09;
    private const double LightBrightShift = 0.06;

    // Dark(구조만): AccentStrong의 최소 밝기, 위아래 밝기 이동, 어두운 바탕(#0B1220)에 섞는 몫.
    private const double DarkMinLightness = 0.72;
    private const double DarkLighterShift = 0.08;
    private const double DarkPressedShift = -0.10;
    private const double DarkTintShare = 0.30;
    private const double DarkSoftShare = 0.20;

    /// <summary>WCAG 2 상대 휘도 대비(1–21). 알파는 보지 않고 불투명 RGB로 계산한다.</summary>
    public static double Contrast(Color a, Color b)
    {
        double x = RelativeLuminance(a), y = RelativeLuminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>
    /// 씨앗 색에서 칸 10개를 만든다. 씨앗 색의 알파는 무시한다.
    /// baseTheme은 Light 또는 Dark다. System을 넘기면 ArgumentException.
    /// </summary>
    public static IReadOnlyDictionary<OvlPaletteColor, Color> Derive(Color seed, OvlThemeMode baseTheme) => baseTheme switch
    {
        OvlThemeMode.Light => DeriveLight(Opaque(seed)),
        OvlThemeMode.Dark => DeriveDark(Opaque(seed)),
        OvlThemeMode.System => throw new ArgumentException("A palette is derived for Light or Dark, not System.", nameof(baseTheme)),
        _ => throw new ArgumentOutOfRangeException(nameof(baseTheme), baseTheme, null),
    };

    private static IReadOnlyDictionary<OvlPaletteColor, Color> DeriveLight(Color seed)
    {
        var strong = DarkenUntil(seed, c => Contrast(c, White) >= TextContrast
            && Contrast(c, LightChrome) >= TextContrast
            && Contrast(c, LightSelection) >= TextContrast);
        var (l, chroma, hue) = ToOklch(strong);
        var tint = Mix(strong, White, LightTintShare);
        var soft = Mix(strong, White, LightSoftShare);
        var wash = Mix(strong, White, LightWashShare);
        var accent = DarkenUntil(strong, c => Contrast(c, tint) >= TextContrast);
        var hover = DarkenUntil(FromOklch(l + LightHoverShift, chroma, hue), c => Contrast(c, White) >= TextContrast);
        var pressed = DarkenUntil(FromOklch(l + LightPressedShift, chroma, hue), c => Contrast(c, White) >= TextContrast);
        var bright = DarkenUntil(FromOklch(l + LightBrightShift, chroma, hue), c => Contrast(c, White) >= GraphicContrast);
        return Slots(accent, strong, hover, pressed, bright, soft, tint, wash, White, WithAlpha(strong, FocusRingAlpha));
    }

    // 구조만 둔 규칙이다. 어두운 테마를 검토할 때 함께 조정한다(저장소 규칙: 어두운 테마는 마지막에 본다).
    private static IReadOnlyDictionary<OvlPaletteColor, Color> DeriveDark(Color seed)
    {
        var (l, chroma, hue) = ToOklch(seed);
        var lifted = l < DarkMinLightness ? FromOklch(DarkMinLightness, chroma, hue) : seed;
        var strong = LightenUntil(lifted, c => Contrast(c, DarkInk) >= TextContrast);
        (l, chroma, hue) = ToOklch(strong);
        var lighter = FromOklch(l + DarkLighterShift, chroma, hue);
        var pressed = LightenUntil(FromOklch(l + DarkPressedShift, chroma, hue), c => Contrast(c, DarkInk) >= TextContrast);
        var tint = Mix(strong, DarkInk, DarkTintShare);
        var soft = Mix(strong, DarkInk, DarkSoftShare);
        return Slots(lighter, strong, lighter, pressed, lighter, soft, tint, soft, DarkInk, WithAlpha(strong, FocusRingAlpha));
    }

    private static IReadOnlyDictionary<OvlPaletteColor, Color> Slots(Color accent, Color strong, Color hover, Color pressed, Color bright,
        Color soft, Color tint, Color wash, Color onAccent, Color focusRing) =>
        new ReadOnlyDictionary<OvlPaletteColor, Color>(new Dictionary<OvlPaletteColor, Color>
        {
            [OvlPaletteColor.Accent] = accent,
            [OvlPaletteColor.AccentStrong] = strong,
            [OvlPaletteColor.AccentHover] = hover,
            [OvlPaletteColor.AccentPressed] = pressed,
            [OvlPaletteColor.AccentBright] = bright,
            [OvlPaletteColor.AccentSoft] = soft,
            [OvlPaletteColor.AccentTint] = tint,
            [OvlPaletteColor.AccentWash] = wash,
            [OvlPaletteColor.OnAccent] = onAccent,
            [OvlPaletteColor.FocusRing] = focusRing,
        });

    private static Color DarkenUntil(Color start, Func<Color, bool> satisfied) => ShiftUntil(start, satisfied, -LightnessStep);

    private static Color LightenUntil(Color start, Func<Color, bool> satisfied) => ShiftUntil(start, satisfied, LightnessStep);

    // 기준 구현 darkenUntil과 같은 순서: 시작 색이 조건을 만족하면 그대로 돌려주고, 아니면 시작 색의 C · h를 유지한 채 L만 한 단계씩 옮긴다.
    private static Color ShiftUntil(Color start, Func<Color, bool> satisfied, double step)
    {
        var (l, chroma, hue) = ToOklch(start);
        var result = start;
        for (var i = 0; i < MaxLightnessSteps && !satisfied(result); i++)
        {
            l += step;
            result = FromOklch(l, chroma, hue);
        }

        return result;
    }

    // 섞기는 sRGB 8비트 값의 선형 보간이다. share는 a의 몫.
    private static Color Mix(Color a, Color b, double share) =>
        Color.FromRgb(ToByte(b.R + (a.R - b.R) * share), ToByte(b.G + (a.G - b.G) * share), ToByte(b.B + (a.B - b.B) * share));

    private static (double L, double C, double H) ToOklch(Color color)
    {
        double r = ToLinear(color.R), g = ToLinear(color.G), b = ToLinear(color.B);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var lightness = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        var labA = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        var labB = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        return (lightness, Math.Sqrt(labA * labA + labB * labB), Math.Atan2(labB, labA));
    }

    // sRGB 범위를 벗어나면 채도(C)를 0.004씩 줄여 범위 안으로 넣는다. 끝까지 못 넣으면 C = 0(회색)으로 만든다.
    private static Color FromOklch(double lightness, double chroma, double hue)
    {
        lightness = Math.Clamp(lightness, 0, 1);
        for (var c = chroma; c >= 0; c -= ChromaStep)
        {
            var (r, g, b) = OklchToLinearRgb(lightness, c, hue);
            if (InGamut(r) && InGamut(g) && InGamut(b))
            {
                return FromLinear(r, g, b);
            }
        }

        var (gr, gg, gb) = OklchToLinearRgb(lightness, 0, hue);
        return FromLinear(gr, gg, gb);
    }

    private static (double R, double G, double B) OklchToLinearRgb(double lightness, double chroma, double hue)
    {
        double labA = chroma * Math.Cos(hue), labB = chroma * Math.Sin(hue);
        var l = Math.Pow(lightness + 0.3963377774 * labA + 0.2158037573 * labB, 3);
        var m = Math.Pow(lightness - 0.1055613458 * labA - 0.0638541728 * labB, 3);
        var s = Math.Pow(lightness - 0.0894841775 * labA - 1.2914855480 * labB, 3);
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    private static bool InGamut(double value) => value >= -GamutTolerance && value <= 1 + GamutTolerance;

    private static Color FromLinear(double r, double g, double b) => Color.FromRgb(ToByte(ToGamma(r)), ToByte(ToGamma(g)), ToByte(ToGamma(b)));

    private static double ToLinear(byte channel)
    {
        var v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static double ToGamma(double v) => 255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055);

    // 자바스크립트 Math.round와 같게 .5는 위로 올린다(C# Math.Round 기본값은 짝수 쪽으로 반올림).
    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Floor(value + 0.5), 0, 255);

    private static double RelativeLuminance(Color color) =>
        0.2126 * ToLinear(color.R) + 0.7152 * ToLinear(color.G) + 0.0722 * ToLinear(color.B);

    private static Color Opaque(Color color) => Color.FromRgb(color.R, color.G, color.B);

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}
