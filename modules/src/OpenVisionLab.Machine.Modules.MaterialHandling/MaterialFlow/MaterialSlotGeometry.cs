using OpenVisionLab.Machine.Core.Layouts;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;

internal static class MaterialSlotGeometry
{
    internal static (int Row, int Column) Cell(this MaterialSlotDefinition definition, int ordinal)
    {
        int row = definition.ColumnFirst ? ordinal % definition.Rows : ordinal / definition.Columns;
        int column = definition.ColumnFirst ? ordinal / definition.Rows : ordinal % definition.Columns;
        return (definition.ReverseRows ? definition.Rows - 1 - row : row, definition.ReverseColumns ? definition.Columns - 1 - column : column);
    }

    internal static (double X, double Y) BufferCellOffset(this MaterialSlotDefinition definition, int ordinal, double rotationDegrees)
    {
        double offset = definition.Cell(ordinal).Column * definition.PitchX;
        double angle = rotationDegrees * Math.PI / 180;
        return (offset * Math.Cos(angle), offset * Math.Sin(angle));
    }
}
