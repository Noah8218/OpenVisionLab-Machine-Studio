using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Help;

/// <summary>도움말 마크다운 블록 한 개. Kind: Heading(Level 1~3) · Paragraph · Table(Rows, 머리줄 포함).</summary>
internal sealed record HelpBlock(HelpBlockKind Kind, int Level, string Text, IReadOnlyList<string[]> Rows);

internal enum HelpBlockKind { Heading, Paragraph, Table }

/// <summary>
/// 역할: 도움말 .md(제목 # · 문단 · 표 | … |)를 블록으로 쪼개고 StackPanel(굵은 제목 · 줄바꿈 글 · 열 맞춘 표)로 그린다.
/// 상태: 없음(정적). ** · ` 표시는 벗기고, 이 밖의 마크다운 문법은 지원하지 않는다(shortcut: 목록 · 링크는 글자 그대로, 필요해지면 확장).
/// </summary>
internal static class HelpDocumentRenderer
{
    public static string StripInline(string text) => text.Replace("**", string.Empty).Replace("`", string.Empty);

    public static IReadOnlyList<HelpBlock> Parse(string markdown) => Parse(markdown, true);

    /// <summary>strip=false면 ** · ` 표시를 남겨 둔다(그릴 때 굵은 글 · 배지로 바꾸기 위해).</summary>
    internal static IReadOnlyList<HelpBlock> Parse(string markdown, bool strip)
    {
        string Clean(string text) => strip ? StripInline(text) : text;
        var blocks = new List<HelpBlock>();
        var table = new List<string[]>();
        void FlushTable()
        {
            if (table.Count > 0) blocks.Add(new HelpBlock(HelpBlockKind.Table, 0, string.Empty, table.ToList()));
            table.Clear();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('|'))
            {
                var cells = SplitRow(line, strip);
                if (!cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':' or ' '))) table.Add(cells);
                continue;
            }

            FlushTable();
            if (line.Length == 0) continue;
            var level = line.TakeWhile(ch => ch == '#').Count();
            if (level is >= 1 and <= 6 && line.Length > level && line[level] == ' ')
                blocks.Add(new HelpBlock(HelpBlockKind.Heading, level, Clean(line[(level + 1)..].Trim()), []));
            else
                blocks.Add(new HelpBlock(HelpBlockKind.Paragraph, 0, Clean(line), []));
        }

        FlushTable();
        return blocks;
    }

    private static string[] SplitRow(string line, bool strip) =>
        line.Trim().Trim('|').Split('|').Select(c => strip ? StripInline(c.Trim()) : c.Trim()).ToArray();

    /// <summary>표의 열 수는 머리줄 기준으로 맞춘다(모자란 칸은 빈 글, 넘친 칸은 버린다).</summary>
    public static IReadOnlyList<string[]> NormalizeRows(IReadOnlyList<string[]> rows)
    {
        var width = rows.Count == 0 ? 0 : rows[0].Length;
        return rows.Select(r => Enumerable.Range(0, width).Select(i => i < r.Length ? r[i] : string.Empty).ToArray()).ToList();
    }

    private static void Res(DependencyObject target, DependencyProperty property, string key) =>
        ((FrameworkElement)target).SetResourceReference(property, key);

    /// <summary>**굵게** 는 Bold Run, 백틱 구절은 badge가 true면 배지(11px/600, n2 바탕, n4 테두리, r3), 아니면 글자 그대로.</summary>
    private static void AddInlines(TextBlock block, string text, bool badge, bool wrapCode)
    {
        var parts = text.Split('`');
        for (var p = 0; p < parts.Length; p++)
        {
            if (p % 2 == 1 && badge && parts[p].Length > 0)
            {
                if (wrapCode)
                {
                    // Glossary terms must be able to wrap within their table column.
                    var code = new Run(parts[p]) { FontSize = 11 };
                    code.SetResourceReference(TextElement.FontFamilyProperty, "Ovl.Font.Mono");
                    code.SetResourceReference(TextElement.BackgroundProperty, "Ovl.n2");
                    block.Inlines.Add(code);
                    continue;
                }

                var chip = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 2, 0) };
                Res(chip, Border.BackgroundProperty, "Ovl.n2");
                Res(chip, Border.BorderBrushProperty, "Ovl.n4");
                var label = new TextBlock { Text = parts[p], FontSize = 11 };
                Res(label, TextBlock.ForegroundProperty, "Ovl.ink");
                Res(label, TextBlock.FontFamilyProperty, "Ovl.Font.Mono");
                chip.Child = label;
                block.Inlines.Add(new InlineUIContainer(chip) { BaselineAlignment = BaselineAlignment.Center });
                continue;
            }

            var bold = parts[p].Split(["**"], StringSplitOptions.None);
            for (var b = 0; b < bold.Length; b++)
            {
                // 표 칸 안의 <br>은 글자가 아니라 줄바꿈이다(시안은 칸 안에서 줄을 나눈다).
                var lines = bold[b].Split(["<br>"], StringSplitOptions.None);
                for (var l = 0; l < lines.Length; l++)
                {
                    if (l > 0) block.Inlines.Add(new LineBreak());
                    if (lines[l].Length == 0) continue;
                    var run = new Run(lines[l]);
                    // **강조** 구절은 테마 굵기 키(Strong)를 따른다. 룩을 바꾸면 굵기도 함께 바뀐다.
                    if (b % 2 == 1) run.SetResourceReference(TextElement.FontWeightProperty, "Ovl.FontWeight.Strong");
                    block.Inlines.Add(run);
                }
            }
        }
    }

    private static TextBlock Text(string text, double size, string brushKey, string? weightKey, bool badge = false,
        double lineHeight = 0, bool wrapCode = false)
    {
        var block = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        // 굵기는 테마 의미 키(Ovl.FontWeight.Title · Strong · TableHeader)로 건다. null이면 보통 굵기를 그대로 둔다.
        if (weightKey is not null) block.SetResourceReference(TextBlock.FontWeightProperty, weightKey);
        if (lineHeight > 0)
        {
            block.LineHeight = lineHeight;
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }

        Res(block, TextBlock.ForegroundProperty, brushKey);
        AddInlines(block, text, badge, wrapCode);
        return block;
    }

    private static readonly Regex EnglishBadge = new(@"^(.*?)\s*\(`([^`]+)`\)\s*$", RegexOptions.Compiled);

    /// <summary>수준 2 이하 제목마다 카드(panel · line2 · r4 · 안쪽 14 · 간격 14)를 열고, 제목 뒤 (`English`)는 오른쪽 배지로 옮긴다.</summary>
    private static StackPanel NewCard(StackPanel panel, string heading)
    {
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(14, 12, 14, 11), Margin = new Thickness(0, 0, 0, 14) };
        Res(card, Border.BackgroundProperty, "Ovl.panel");
        Res(card, Border.BorderBrushProperty, "Ovl.line2");
        var body = new StackPanel();
        var match = EnglishBadge.Match(heading);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (match.Success)
        {
            var chip = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0, 6, 0), Height = 21, VerticalAlignment = VerticalAlignment.Center };
            Res(chip, Border.BackgroundProperty, "Ovl.n2");
            Res(chip, Border.BorderBrushProperty, "Ovl.n4");
            var label = Text(match.Groups[2].Value, 11, "Ovl.ink", null);
            label.VerticalAlignment = VerticalAlignment.Center;
            Res(label, TextBlock.FontFamilyProperty, "Ovl.Font.Mono");
            chip.Child = label;
            DockPanel.SetDock(chip, Dock.Right);
            head.Children.Add(chip);
        }

        head.Children.Add(Text(match.Success ? match.Groups[1].Value : heading, 13.5, "Ovl.ink", "Ovl.FontWeight.Title"));
        body.Children.Add(head);
        card.Child = body;
        panel.Children.Add(card);
        return body;
    }

    /// <summary>skipLeadingTitle이 true면 문서 첫 블록이 수준 1 제목일 때 그리지 않는다(시안 본문에는 탭 이름 제목이 없다).</summary>
    public static UIElement Render(string markdown, bool skipLeadingTitle = false, bool wrapTableHeaders = false,
        bool wrapGlossaryTerms = false)
    {
        var panel = new StackPanel();
        var first = true;
        // 제목이 "개발 참고"로 시작하면 다음 같은 수준 이하 제목 직전까지(없으면 문서 끝)를 접힌 Expander에 담는다.
        var target = panel;
        var foldLevel = 0;
        // 시안 번호 목록(ul)은 제목과 14, 카드 아래쪽과 15 떨어져 있다. 목록 마지막 줄 아래 여백은 목록이 끝날 때 준다.
        TextBlock? lastItem = null;
        foreach (var block in Parse(markdown, false))
        {
            var isFirst = first;
            first = false;
            if (lastItem is not null && !(block.Kind == HelpBlockKind.Paragraph && NumberedItem.IsMatch(block.Text)))
            {
                lastItem.Margin = new Thickness(0, 0, 0, 15);
                lastItem = null;
            }

            if (skipLeadingTitle && isFirst && block is { Kind: HelpBlockKind.Heading, Level: 1 }) continue;
            if (foldLevel > 0 && block.Kind == HelpBlockKind.Heading && block.Level <= foldLevel)
            {
                target = panel;
                foldLevel = 0;
            }

            switch (block.Kind)
            {
                case HelpBlockKind.Heading:
                    var plain = StripInline(block.Text);
                    if (plain.StartsWith("개발 참고", StringComparison.Ordinal))
                    {
                        var body = new StackPanel();
                        panel.Children.Add(new Expander
                        {
                            // 글꼴을 Expander에 주면 본문까지 상속되므로 머리 글자에만 준다.
                            Header = Text(plain, 13.5, "Ovl.ink", "Ovl.FontWeight.Title"),
                            IsExpanded = false,
                            Margin = new Thickness(0, 0, 0, 14),
                            Content = body,
                        });
                        target = body;
                        foldLevel = block.Level;
                    }
                    else if (block.Level == 1)
                    {
                        var chapter = Text(plain, 15, "Ovl.ink", "Ovl.FontWeight.Title");
                        chapter.Margin = new Thickness(0, 0, 0, 10);
                        panel.Children.Add(chapter);
                        target = panel;
                    }
                    else
                    {
                        target = NewCard(panel, block.Text.Replace("**", string.Empty));
                    }

                    break;
                case HelpBlockKind.Paragraph:
                    var paragraph = Text(block.Text, 12.5, "Ovl.ink", null, lineHeight: 19.4);
                    paragraph.Margin = new Thickness(0);
                    if (NumberedItem.IsMatch(block.Text))
                    {
                        if (lastItem is null) paragraph.Margin = new Thickness(0, 5, 0, 0);
                        lastItem = paragraph;
                    }

                    target.Children.Add(paragraph);
                    break;
                default:
                    var table = RenderTable(NormalizeRows(block.Rows), wrapTableHeaders, wrapGlossaryTerms);
                    // 카드 제목 바로 아래 표는 제목 아래 간격(8)만 두고 표 위 간격은 더하지 않는다(시안 제목-표 사이 9).
                    if (target.Children.Count == 1 && target.Children[0] is DockPanel) table.Margin = new Thickness(0);
                    target.Children.Add(table);
                    break;
            }
        }

        if (lastItem is not null) lastItem.Margin = new Thickness(0, 0, 0, 15);
        return panel;
    }

    private static readonly Regex NumberedItem = new(@"^\d+\.\s", RegexOptions.Compiled);

    /// <summary>표: 바깥 line2 테두리, 머리 행 · 첫 열은 11px/600 muted + chrome 바탕, 나머지 칸 12px ink, 칸 아래 선(머리 line2 · 본문 line), 행 높이 28(머리 24).</summary>
    private static Border RenderTable(IReadOnlyList<string[]> rows, bool wrapHeaders, bool wrapGlossaryTerms)
    {
        var grid = new Grid();
        var columns = rows.Count == 0 ? 0 : rows[0].Length;
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = r == 0 ? 24 : 28 });
            for (var c = 0; c < columns; c++)
            {
                var th = r == 0 || c == 0;
                var cell = new Border { BorderThickness = new Thickness(0, 0, 0, r == rows.Count - 1 ? 0 : 1), Padding = new Thickness(8, 3, 8, 3) };
                Res(cell, Border.BorderBrushProperty, th ? "Ovl.line2" : "Ovl.line");
                if (th) Res(cell, Border.BackgroundProperty, "Ovl.chrome");
                var text = Text(rows[r][c], th ? 11 : 12, th ? "Ovl.muted" : "Ovl.ink", th ? "Ovl.FontWeight.TableHeader" : null,
                    badge: !th, lineHeight: 18, wrapCode: wrapGlossaryTerms && c == 1);
                text.VerticalAlignment = VerticalAlignment.Top;
                if (th && !wrapHeaders) text.TextWrapping = TextWrapping.NoWrap; // 연동 규격의 긴 열 제목과 행 제목 외에는 기존 표 스타일을 사용한다.
                cell.Child = text;
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        grid.Loaded += (_, _) => FitColumns(grid, columns);
        grid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitColumns(grid, columns);
        };
        var frame = new Border { BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0), Child = grid };
        Res(frame, Border.BorderBrushProperty, "Ovl.line2");
        return frame;
    }

    /// <summary>
    /// 열 폭을 내용에 비례해 정한다(CSS auto 열 배치 근사): 열마다 max-content(폭 무한 측정) · min-content(폭 0 측정 = 가장 긴 낱말)를 재고,
    /// 사용 가능 폭 avail에 대해 Σmax ≤ avail이면 max 비례, Σmin ≥ avail이면 min 비례, 그 사이는 min + (avail − Σmin)(max − min)/(Σmax − Σmin).
    /// 계산 값은 Star 비중으로 넣는다. 값이 그대로면 열 정의를 건드리지 않아 SizeChanged가 되풀이되지 않는다.
    /// </summary>
    private static void FitColumns(Grid grid, int columns)
    {
        var avail = grid.ActualWidth;
        if (columns == 0 || avail <= 0) return;
        var min = new double[columns];
        var max = new double[columns];
        foreach (var cell in grid.Children.OfType<UIElement>())
        {
            var c = Grid.GetColumn(cell);
            cell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            max[c] = Math.Max(max[c], cell.DesiredSize.Width);
            cell.Measure(new Size(0, double.PositiveInfinity));
            min[c] = Math.Max(min[c], cell.DesiredSize.Width);
        }

        var sumMin = min.Sum();
        var sumMax = max.Sum();
        var weights = new double[columns];
        for (var c = 0; c < columns; c++)
        {
            var w = sumMax <= avail ? max[c] : sumMin >= avail ? min[c] : min[c] + (avail - sumMin) * (max[c] - min[c]) / (sumMax - sumMin);
            weights[c] = Math.Max(w, 1);
        }

        var changed = false;
        for (var c = 0; c < columns; c++)
        {
            if (Math.Abs(grid.ColumnDefinitions[c].Width.Value - weights[c]) < 0.5 && grid.ColumnDefinitions[c].Width.IsStar) continue;
            grid.ColumnDefinitions[c].Width = new GridLength(weights[c], GridUnitType.Star);
            changed = true;
        }

        // 위 측정은 셀의 마지막 측정 상태를 바꾸므로, 열 폭이 그대로여도 표를 다시 측정시킨다.
        if (!changed) grid.InvalidateMeasure();
    }
}
