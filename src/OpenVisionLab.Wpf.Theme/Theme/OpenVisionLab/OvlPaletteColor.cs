namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 팔레트가 정하는 강조색 칸 10개. 바탕 · 글자 · 선 · 상태색은 팔레트가 바꾸지 않는다.
/// 칸마다 그 값을 받는 색 사전 토큰은 <see cref="OvlPalette.TokenMap"/>에 있다.
/// </summary>
public enum OvlPaletteColor
{
    /// <summary>강조 글자 · 선 · 아이콘(Ovl.accent 등). 가장 진한 엷은 바탕(AccentTint) 위에서도 읽혀야 한다.</summary>
    Accent,

    /// <summary>채운 단추 바탕, 링크 · 고른 탭 글자(Ovl.cta-bg 등). 흰 글자(OnAccent)와 4.5:1 이상.</summary>
    AccentStrong,

    /// <summary>채운 단추에 마우스를 올렸을 때 바탕(Ovl.x-cta-hover).</summary>
    AccentHover,

    /// <summary>채운 단추를 눌렀을 때 바탕. Ovl 색 사전에는 대응 토큰이 없고 옛 팔레트 Color.Accent.Pressed가 받는다.</summary>
    AccentPressed,

    /// <summary>글자가 아닌 장식 · 그림 요소(Ovl.teal-600 등). 흰 바탕 위 3:1 이상.</summary>
    AccentBright,

    /// <summary>고른 줄 바탕(Ovl.accent2 등).</summary>
    AccentSoft,

    /// <summary>엷은 강조 바탕(Ovl.accent-tint). 세 엷은 바탕 중 가장 진하다.</summary>
    AccentTint,

    /// <summary>작업 영역의 가장 엷은 강조 바탕(Ovl.workspace-soft).</summary>
    AccentWash,

    /// <summary>채운 강조색 위 글자(Ovl.cta-fg 등).</summary>
    OnAccent,

    /// <summary>입력 칸 초점 테두리(Ovl.x-input-focus-ring). 반투명 색이다.</summary>
    FocusRing,
}
