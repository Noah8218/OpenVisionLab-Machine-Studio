using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 장비 배치 목록 머리의 종류 칩 줄(EquipmentOutlineView.OutlineKindChips)을 놓는 패널.
/// 칩은 순서대로 한 줄에 놓는다. 한 줄에 다 들어가지 않으면 칩 사이 간격을 <see cref="Spacing"/>에서 <see cref="MinSpacing"/>까지 줄여 본다.
/// 그래도 넘치면 줄 수를 하나씩 늘리면서 가장 긴 줄이 가장 짧아지도록 칩을 나눈다. WrapPanel은 칩 하나만 둘째 줄로 떨어뜨려
/// ("이송 5"만 아래 줄) 걸러 보기 칩이 넘친 것처럼 보였다(시각 QA E-02, 2026-12-05). 칩 순서는 바꾸지 않는다.
/// </summary>
public sealed class OutlineKindChipPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(OutlineKindChipPanel), new FrameworkPropertyMetadata(3d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinSpacingProperty = DependencyProperty.Register(
        nameof(MinSpacing), typeof(double), typeof(OutlineKindChipPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(OutlineKindChipPanel), new FrameworkPropertyMetadata(3.5, FrameworkPropertyMetadataOptions.AffectsMeasure));

    // 칩을 이 개수보다 많이 받으면 모든 나눔을 따져 보지 않고 앞에서부터 채운다(지금 종류 칩은 6 ~ 7개).
    private const int ExhaustiveLimit = 12;

    private int[] _lineStarts = [0];
    private double _gap;

    /// <summary>한 줄에 넉넉히 들어갈 때 칩 사이 간격.</summary>
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>한 줄에 넣으려고 줄일 수 있는 가장 작은 칩 사이 간격. 여러 줄이 되면 다시 <see cref="Spacing"/>을 쓴다.</summary>
    public double MinSpacing { get => (double)GetValue(MinSpacingProperty); set => SetValue(MinSpacingProperty, value); }

    /// <summary>줄 사이 간격.</summary>
    public double LineSpacing { get => (double)GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = VisibleChildren();
        foreach (var child in children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (children.Count == 0)
        {
            _lineStarts = [0];
            return new Size();
        }
        var widths = children.Select(child => child.DesiredSize.Width).ToArray();
        double available = double.IsInfinity(availableSize.Width) ? double.MaxValue : Math.Max(0, availableSize.Width);
        double content = widths.Sum();
        int gaps = widths.Length - 1;
        if (content + gaps * Spacing <= available || gaps == 0)
        {
            _gap = Spacing;
            _lineStarts = [0];
        }
        else if (content + gaps * MinSpacing <= available)
        {
            _gap = Math.Max(MinSpacing, Math.Floor((available - content) / gaps * 2) / 2);
            _lineStarts = [0];
        }
        else
        {
            _gap = Spacing;
            _lineStarts = SplitIntoLines(widths, available, Spacing);
        }

        double width = 0, height = 0;
        for (int line = 0; line < _lineStarts.Length; line++)
        {
            var (start, end) = LineRange(line, children.Count);
            width = Math.Max(width, LineWidth(widths, start, end, _gap));
            height += children.Skip(start).Take(end - start).Max(child => child.DesiredSize.Height) + (line > 0 ? LineSpacing : 0);
        }
        return new Size(Math.Min(width, available), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = VisibleChildren();
        double top = 0;
        for (int line = 0; line < _lineStarts.Length && children.Count > 0; line++)
        {
            var (start, end) = LineRange(line, children.Count);
            if (start >= end) continue;
            double lineHeight = children.Skip(start).Take(end - start).Max(child => child.DesiredSize.Height);
            double left = 0;
            for (int index = start; index < end; index++)
            {
                var child = children[index];
                child.Arrange(new Rect(left, top, child.DesiredSize.Width, lineHeight));
                left += child.DesiredSize.Width + _gap;
            }
            top += lineHeight + LineSpacing;
        }
        foreach (UIElement child in InternalChildren)
            if (child.Visibility == Visibility.Collapsed) child.Arrange(new Rect());
        return finalSize;
    }

    private List<UIElement> VisibleChildren() => InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();

    private (int Start, int End) LineRange(int line, int count) =>
        (Math.Min(_lineStarts[line], count), line + 1 < _lineStarts.Length ? Math.Min(_lineStarts[line + 1], count) : count);

    private static double LineWidth(double[] widths, int start, int end, double gap)
    {
        double sum = 0;
        for (int index = start; index < end; index++) sum += widths[index];
        return sum + Math.Max(0, end - start - 1) * gap;
    }

    /// <summary>
    /// 칩을 순서대로 여러 줄로 나눈다. 줄 수가 적은 나눔부터 보고, 같은 줄 수에서는 가장 긴 줄이 가장 짧은 나눔을 고른다
    /// (같으면 앞줄에 칩이 많은 쪽). 칩 하나가 칸보다 넓어도 그 칩은 자기 줄에 놓는다.
    /// </summary>
    internal static int[] SplitIntoLines(double[] widths, double available, double gap)
    {
        int count = widths.Length;
        if (count > ExhaustiveLimit) return GreedyLines(widths, available, gap);
        for (int lines = 2; lines <= count; lines++)
        {
            int[]? best = null;
            double bestWidest = double.MaxValue;
            foreach (var starts in LineStartCombinations(count, lines))
            {
                double widest = 0;
                for (int line = 0; line < lines; line++)
                    widest = Math.Max(widest, LineWidth(widths, starts[line], line + 1 < lines ? starts[line + 1] : count, gap));
                if (widest < bestWidest - 0.01)
                {
                    bestWidest = widest;
                    best = starts;
                }
            }
            if (best is not null && bestWidest <= available) return best;
        }
        return Enumerable.Range(0, count).ToArray();
    }

    private static int[] GreedyLines(double[] widths, double available, double gap)
    {
        var starts = new List<int> { 0 };
        double used = 0;
        for (int index = 0; index < widths.Length; index++)
        {
            double next = used == 0 ? widths[index] : used + gap + widths[index];
            if (used > 0 && next > available)
            {
                starts.Add(index);
                used = widths[index];
            }
            else used = next;
        }
        return starts.ToArray();
    }

    // 첫 줄은 0에서 시작하고, 나머지 줄의 시작 위치를 1 … count-1 가운데서 늘어나는 순서로 고른다. 앞줄이 긴 나눔이 먼저 나온다.
    private static IEnumerable<int[]> LineStartCombinations(int count, int lines)
    {
        var starts = new int[lines];
        IEnumerable<int[]> Fill(int line, int from)
        {
            if (line == lines)
            {
                yield return (int[])starts.Clone();
                yield break;
            }
            for (int start = count - (lines - line); start >= from; start--)
            {
                starts[line] = start;
                foreach (var result in Fill(line + 1, start + 1)) yield return result;
            }
        }
        starts[0] = 0;
        if (lines == 1) return new[] { new[] { 0 } };
        return Fill(1, 1);
    }
}
