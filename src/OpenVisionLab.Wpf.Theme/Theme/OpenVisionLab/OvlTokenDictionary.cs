using System.Windows;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 토큰 한 벌(모드 · 룩 · 밀도 · 팔레트를 합친 값)을 담은 사전. 만든 뒤에는 바뀌지 않는다.
///   XAML에서 &lt;ovl:OvlTokenDictionary /&gt;로 쓰면 기본값 한 벌(Light · 기본 룩 · Normal 밀도 · 기본 팔레트)이다. 앱 묶음(OpenVisionLab.xaml) 맨 앞에 있어
///   OvlTheme.Apply를 부르지 않는 호스트 · 시험도 토큰을 찾는다. OvlTheme는 바꿀 때마다 새 사전을 만들어 Application.Resources 병합 목록 맨 끝 한 칸을 바꿔 끼운다.
/// 연관: OvlTokenComposer(합치기), OvlTheme(교체).
/// </summary>
public sealed class OvlTokenDictionary : ResourceDictionary
{
    public OvlTokenDictionary()
        : this(OvlThemeMode.Light, OvlLooks.Default, OvlPalettes.Default, isApplied: false)
    {
    }

    internal OvlTokenDictionary(OvlThemeMode mode, OvlLook look, OvlPalette palette, bool isApplied)
    {
        Mode = mode;
        Look = look;
        Palette = palette;
        IsApplied = isApplied;
        OvlTokenComposer.Compose(this, mode, look, palette);
    }

    /// <summary>합친 모드(Light 또는 Dark).</summary>
    public OvlThemeMode Mode { get; }

    public OvlLook Look { get; }

    public OvlPalette Palette { get; }

    /// <summary>OvlTheme가 Application.Resources 맨 끝에 둔 적용 사전이면 true. 묶음 안의 기본값 사전은 false.</summary>
    public bool IsApplied { get; }
}
