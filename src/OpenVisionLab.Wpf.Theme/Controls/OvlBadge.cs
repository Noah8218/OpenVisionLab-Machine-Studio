using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>배지 색 종류. 상태색(Ok · Warn · Bad · Info)과 중립은 팔레트가 바꾸지 않고, Accent만 팔레트를 따른다.</summary>
public enum OvlBadgeTone
{
    Neutral,
    Ok,
    Warn,
    Bad,
    Info,
    Accent,
}

/// <summary>배지 모양. Tag = 네모 표식(바탕 · 반경 · 작은 글), Status = 상태 점 + 글(상자 없음).</summary>
public enum OvlBadgeKind
{
    Tag,
    Status,
}

/// <summary>
/// 역할: 짧은 표식 · 상태 글을 보인다. 두 모양을 Kind로 고른다.
///   Kind=Tag(기본): 네모 표식(AX-01, 초안, 바뀜). 바탕 Ovl.tag-bg · 테두리 Ovl.tag-line · 반경 Ovl.Radius.Tag · 글 Ovl.tag-fg · 굵기 Ovl.FontWeight.Tag, 높이 Ovl.Size.Badge. 알약 모양 아님.
///     Tone이 있으면 같은 계열 옅은 바탕(ok-tint …) + 상태색 글이다.
///   Kind=Status: 상태 표시(정상, 경고 2, 실패, 대기). 점(Ovl.Size.StatusDot) + 글, 점과 글은 Tone 색(중립은 muted). 상자 없음.
///     색만으로 상태를 알리지 않도록 화면은 늘 글을 채운다(점만 두지 않는다).
///   화면이 Border + TextBlock을 짝으로 적던 Ovl.Chip.* · StatusPillStyle을 대신한다. 모양 값은 모두 룩 토큰이라 룩을 바꾸면 따라 바뀐다(Generic.xaml).
/// 포커스를 받지 않는다(읽기 전용 표시). 글은 내용(TextBlock)으로 화면 읽기 프로그램에 그대로 읽힌다. 꺼짐은 dis-bg/dis-fg(상태 모양은 바탕 없음).
/// </summary>
public class OvlBadge : ContentControl
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(OvlBadgeTone), typeof(OvlBadge), new FrameworkPropertyMetadata(OvlBadgeTone.Neutral));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(OvlBadgeKind), typeof(OvlBadge), new FrameworkPropertyMetadata(OvlBadgeKind.Tag, FrameworkPropertyMetadataOptions.AffectsMeasure));

    static OvlBadge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlBadge), new FrameworkPropertyMetadata(typeof(OvlBadge)));
        FocusableProperty.OverrideMetadata(typeof(OvlBadge), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(OvlBadge), new FrameworkPropertyMetadata(false));
    }

    public OvlBadgeTone Tone { get => (OvlBadgeTone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    /// <summary>모양. 기본은 Tag(네모 표식). 상태는 Status(점 + 글).</summary>
    public OvlBadgeKind Kind { get => (OvlBadgeKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
}
