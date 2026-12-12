using System.Collections.ObjectModel;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 미리 만든 팔레트 7개와 앱이 등록한 팔레트의 목록.
/// 기본 팔레트(청록)는 계산하지 않고 지금 색 사전 값을 그대로 적었다. 기본을 적용하면 화면이 한 색도 바뀌지 않아야 하기 때문이다.
/// 나머지 6개는 씨앗 색에서 OvlPaletteMath 규칙으로 만든다.
/// 상태: 정적. Register는 잠금 안에서 목록을 새 배열로 바꾸므로 All은 읽는 시점의 사본이다.
/// </summary>
public static class OvlPalettes
{
    private static readonly object Gate = new();
    private static ReadOnlyCollection<OvlPalette> _all;

    static OvlPalettes()
    {
        Teal = CreateTeal();
        Ocean = OvlPalette.FromSeed("ocean", "Ocean", Rgb(0x0B6E99));
        Cobalt = OvlPalette.FromSeed("cobalt", "Cobalt", Rgb(0x1F5FA6));
        Indigo = OvlPalette.FromSeed("indigo", "Indigo", Rgb(0x4047A8));
        Violet = OvlPalette.FromSeed("violet", "Violet", Rgb(0x6A3FA0));
        Olive = OvlPalette.FromSeed("olive", "Olive", Rgb(0x56691B));
        Graphite = OvlPalette.FromSeed("graphite", "Graphite", Rgb(0x3A4756));
        _all = Array.AsReadOnly(new[] { Teal, Ocean, Cobalt, Indigo, Violet, Olive, Graphite });
    }

    /// <summary>기본 팔레트. <see cref="Teal"/>과 같은 객체다.</summary>
    public static OvlPalette Default => Teal;

    public static OvlPalette Teal { get; }

    public static OvlPalette Ocean { get; }

    public static OvlPalette Cobalt { get; }

    public static OvlPalette Indigo { get; }

    public static OvlPalette Violet { get; }

    public static OvlPalette Olive { get; }

    public static OvlPalette Graphite { get; }

    /// <summary>미리 만든 7개 다음에 등록한 팔레트가 등록 순서로 온다.</summary>
    public static IReadOnlyList<OvlPalette> All => Volatile.Read(ref _all);

    /// <summary>
    /// 팔레트를 목록 끝에 더한다. Id는 대소문자를 구분하지 않고 비교한다.
    /// 같은 Id가 이미 있으면(미리 만든 Id 포함) ArgumentException이다. 미리 만든 팔레트는 덮을 수 없다.
    /// </summary>
    public static void Register(OvlPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        lock (Gate)
        {
            if (Find(_all, palette.Id) is not null)
            {
                throw new ArgumentException($"A palette with id '{palette.Id}' is already registered.", nameof(palette));
            }

            Volatile.Write(ref _all, Array.AsReadOnly(_all.Append(palette).ToArray()));
        }
    }

    /// <summary>
    /// Id로 팔레트를 찾는다(대소문자 무시). 없거나 id가 null · 빈 값이면 false를 돌려주고 palette에는 <see cref="Default"/>를 넣는다.
    /// 저장 값을 읽는 쪽이 모르는 Id를 기본 팔레트로 쓰게 하려는 것이다.
    /// </summary>
    public static bool TryGet(string? id, out OvlPalette palette)
    {
        var found = string.IsNullOrWhiteSpace(id) ? null : Find(All, id);
        palette = found ?? Default;
        return found is not null;
    }

    private static OvlPalette? Find(IReadOnlyList<OvlPalette> palettes, string id)
    {
        foreach (var palette in palettes)
        {
            if (string.Equals(palette.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return palette;
            }
        }

        return null;
    }

    // 기본 팔레트의 칸 값. Light는 OpenVisionLab.Light.xaml, Dark는 OpenVisionLab.Dark.xaml의 지금 값이다(OvlPaletteTests가 확인).
    // AccentPressed는 Ovl 색 사전에 대응 토큰이 없어 옛 팔레트 Color.Accent.Pressed(#06584F) 값을 적었다.
    // 지금 Dark 전환은 이 옛 키를 맞추지 않아 Dark에서도 #06584F로 남으므로 Dark 칸도 같은 값으로 둔다(기본 팔레트는 아무 것도 바꾸지 않는다).
    private static OvlPalette CreateTeal()
    {
        var light = new Dictionary<OvlPaletteColor, Color>
        {
            [OvlPaletteColor.Accent] = Rgb(0x087F73),
            [OvlPaletteColor.AccentStrong] = Rgb(0x0F766E),
            [OvlPaletteColor.AccentHover] = Rgb(0x0D6B64),
            [OvlPaletteColor.AccentPressed] = Rgb(0x06584F),
            [OvlPaletteColor.AccentBright] = Rgb(0x0D9488),
            [OvlPaletteColor.AccentSoft] = Rgb(0xE4F4EF),
            [OvlPaletteColor.AccentTint] = Rgb(0xDCF1EC),
            [OvlPaletteColor.AccentWash] = Rgb(0xE9F5F1),
            [OvlPaletteColor.OnAccent] = Rgb(0xFFFFFF),
            [OvlPaletteColor.FocusRing] = Color.FromArgb(0x2E, 0x0F, 0x76, 0x6E),
        };
        var dark = new Dictionary<OvlPaletteColor, Color>
        {
            [OvlPaletteColor.Accent] = Rgb(0x2DD4BF),
            [OvlPaletteColor.AccentStrong] = Rgb(0x14B8A6),
            [OvlPaletteColor.AccentHover] = Rgb(0x2DD4BF),
            [OvlPaletteColor.AccentPressed] = Rgb(0x06584F),
            [OvlPaletteColor.AccentBright] = Rgb(0x2DD4BF),
            [OvlPaletteColor.AccentSoft] = Rgb(0x113B3A),
            [OvlPaletteColor.AccentTint] = Rgb(0x134E4A),
            [OvlPaletteColor.AccentWash] = Rgb(0x113B3A),
            [OvlPaletteColor.OnAccent] = Rgb(0x0B1220),
            [OvlPaletteColor.FocusRing] = Color.FromArgb(0x2E, 0x0F, 0x76, 0x6E),
        };
        return new OvlPalette("teal", "Teal", Rgb(0x0F766E), isDefault: true, light, dark);
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
