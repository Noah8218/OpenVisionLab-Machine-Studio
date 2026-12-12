using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Common;

/// <summary>
/// OnRender에서 FormattedText를 직접 그리는 요소가 테마 글꼴(Ovl.Font.Base)과 굵기 의미 키(예: Ovl.FontWeight.Title)로 Typeface를 만든다.
/// 요소마다 호출하는 시점은 그리기 한 번당 한 번이며, 같은 (글꼴, 굵기) 쌍은 Typeface를 재사용한다.
/// 테마가 바뀌어도 다음 그리기에서 자원을 다시 읽으므로 별도 구독이 필요 없다(그리기 요소는 AppearanceRedraw로 다시 그려진다).
/// 자원이 없으면 기존에 쓰던 시스템 글꼴 이름으로 대체한다. 굵기는 Pretendard의 실제 굵기 면(Regular/Medium/SemiBold/Bold)을 고르며 흉내 굵기를 쓰지 않는다.
/// </summary>
internal static class ThemeTypeface
{
    private const string FallbackFamily = "Segoe UI, Malgun Gothic";
    private static readonly Dictionary<(FontFamily, int), Typeface> Cache = new();

    public static Typeface Get(FrameworkElement owner, string? weightKey = null)
    {
        var family = owner.TryFindResource("Ovl.Font.Base") as FontFamily ?? new FontFamily(FallbackFamily);
        var weight = weightKey is not null && owner.TryFindResource(weightKey) is FontWeight w ? w : FontWeights.Normal;
        var key = (family, weight.ToOpenTypeWeight());
        if (!Cache.TryGetValue(key, out var typeface))
        {
            typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            Cache[key] = typeface;
        }
        return typeface;
    }
}
