using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 장면 단축키 안내 줄(시안 #s8Hint): 항목마다 줄바꿈하지 않는 조각(.s8h white-space:nowrap)이고, 둘째 조각부터 앞에 옅은 "·"(좌우 6 px, --line2)가 붙으며,
/// 줄은 조각 단위로만 바뀐다(flex-wrap). 앱은 " · "로 이은 한 줄 문자열을 받아 WrapPanel 안에 조각마다 줄바꿈 없는 TextBlock을 만든다.
/// 점은 뒤 조각에 붙어 다니므로(시안 .s8h+.s8h::before) 줄이 바뀌면 새 줄 맨 앞에 온다.
/// 끄는 중 문구 "X 120 · Y 40 mm"처럼 좌표 한 쌍은 시안과 같이 한 조각으로 둔다.
/// </summary>
public static class SceneHintSegments
{
    private const string Separator = " · ";
    private static readonly Regex CoordinateX = new(@"^X -?\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex CoordinateY = new(@"^Y -?\d+ mm$", RegexOptions.CultureInvariant);

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(SceneHintSegments), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    /// <summary>" · "로 나눈 조각. 앞 조각이 "X n"이고 다음 조각이 "Y n mm"이면 한 조각으로 합친다.</summary>
    internal static IReadOnlyList<string> Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var parts = text.Split(Separator);
        var segments = new List<string>(parts.Length);
        for (var index = 0; index < parts.Length; index++)
        {
            if (index + 1 < parts.Length && CoordinateX.IsMatch(parts[index]) && CoordinateY.IsMatch(parts[index + 1]))
            {
                segments.Add(parts[index] + Separator + parts[++index]);
                continue;
            }

            if (parts[index].Length > 0) segments.Add(parts[index]);
        }

        return segments;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel) return;
        panel.Children.Clear();
        var segments = Split(e.NewValue as string);
        for (var index = 0; index < segments.Count; index++)
        {
            // 안내 묶음의 암시 스타일(Margin 0,0,10,0 · Wrap)은 조각에 맞지 않아 지역 값으로 덮는다. 글꼴 · 색은 스타일 값을 그대로 받는다.
            var text = new TextBlock { Text = segments[index], TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0) };
            if (index == 0)
            {
                panel.Children.Add(text);
                continue;
            }

            // 점과 뒤 조각을 한 묶음으로 둬 줄이 바뀌어도 떨어지지 않게 한다. 시안 margin 0 6px · color var(--line2).
            var dot = new TextBlock { Text = "·", TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(6, 0, 6, 0) };
            dot.SetResourceReference(TextBlock.ForegroundProperty, "Ovl.line2");
            var segment = new StackPanel { Orientation = Orientation.Horizontal };
            segment.Children.Add(dot);
            segment.Children.Add(text);
            panel.Children.Add(segment);
        }
    }

    /// <summary>패널에 지금 보이는 조각 글자(점 제외)를 차례대로 돌려준다(시험 · 자동화용).</summary>
    internal static IEnumerable<TextBlock> SegmentTexts(Panel panel) =>
        panel.Children.OfType<FrameworkElement>().Select(child => child as TextBlock ?? (TextBlock)((StackPanel)child).Children[1]);
}
