using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

public sealed class OvlResponsiveCardPanel : Panel
{
    public static readonly DependencyProperty MinimumCardWidthProperty = DependencyProperty.Register(
        nameof(MinimumCardWidth), typeof(double), typeof(OvlResponsiveCardPanel),
        new FrameworkPropertyMetadata(240d, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is double number && double.IsFinite(number) && number > 0);

    public static readonly DependencyProperty MaximumColumnsProperty = DependencyProperty.Register(
        nameof(MaximumColumns), typeof(int), typeof(OvlResponsiveCardPanel),
        new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is int count && count > 0);

    public double MinimumCardWidth
    {
        get => (double)GetValue(MinimumCardWidthProperty);
        set => SetValue(MinimumCardWidthProperty, value);
    }

    public int MaximumColumns
    {
        get => (int)GetValue(MaximumColumnsProperty);
        set => SetValue(MaximumColumnsProperty, value);
    }

    private double[] _rowHeights = [];

    public int Columns { get; private set; } = 1;

    protected override Size MeasureOverride(Size constraint)
    {
        Columns = (int)Math.Clamp(Math.Floor(constraint.Width / MinimumCardWidth), 1, MaximumColumns);
        double cellWidth = constraint.Width / Columns;
        var rowHeights = new List<double>();
        double widest = 0;
        int index = 0;
        foreach (UIElement card in InternalChildren)
        {
            if (card.Visibility == Visibility.Collapsed) continue;
            card.Measure(new Size(cellWidth, double.PositiveInfinity));
            int row = index / Columns;
            if (row == rowHeights.Count) rowHeights.Add(0);
            rowHeights[row] = Math.Max(rowHeights[row], card.DesiredSize.Height);
            widest = Math.Max(widest, card.DesiredSize.Width);
            index++;
        }
        _rowHeights = rowHeights.ToArray();
        return new Size(widest * Columns, _rowHeights.Sum());
    }

    protected override Size ArrangeOverride(Size available)
    {
        double cellWidth = available.Width / Columns;
        double top = 0;
        int index = 0;
        foreach (UIElement card in InternalChildren)
        {
            if (card.Visibility == Visibility.Collapsed) continue;
            int row = index / Columns;
            int column = index % Columns;
            card.Arrange(new Rect(column * cellWidth, top, cellWidth, _rowHeights[row]));
            if (column == Columns - 1) top += _rowHeights[row];
            index++;
        }
        return available;
    }
}