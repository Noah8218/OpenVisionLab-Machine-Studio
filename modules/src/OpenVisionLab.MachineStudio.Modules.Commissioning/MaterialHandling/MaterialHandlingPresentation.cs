using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class MaterialHandlingPresentation
{
    internal static IReadOnlyList<EquipmentUnitSlotItem> DescribePositions(SimulationSnapshot snapshot, int? productRunNumber) =>
        !MaterialFlowRuntimeProviders.IsAvailable ? [] : snapshot.MaterialPositions.Select(position => position.Kind == MaterialSlotKind.Buffer && position.Capacity > 1
            ? BufferPosition(position, productRunNumber) : new EquipmentUnitSlotItem(position.Id, position.Name,
            Format("MaterialSlots.CapacityFormat", position.Capacity),
            string.Join(", ", position.Occupants.Where(id => id is not null && id != "initial")),
            Format("MaterialSlots.StateFormat", OpenVisionLanguageService.T("MaterialSlots.State." + position.State), position.Row, position.Column, position.Remaining),
            Format("MaterialSlots.PositionFormat", position.X, position.Y, position.AxisPosition))).ToArray();

    internal static IReadOnlyList<(double X, double Y, double Width)> DescribeBufferMarkers(
        LayoutComponentDefinition? component, double rotation, double width)
    {
        if (component?.MaterialSlots is not { Kind: MaterialSlotKind.Buffer, Columns: > 1 } buffer || buffer.Validate() is not null) return [];
        double cellWidth = Math.Min(width, buffer.PitchX - 2);
        var cells = new List<(double X, double Y, double Width)>(buffer.Capacity);
        for (int index = 0; index < buffer.Capacity; index++)
            if (MaterialFlowRuntimeProviders.GetBufferCellOffset(buffer, index, rotation) is { } offset)
                cells.Add((offset.X, offset.Y, cellWidth));
        return cells;
    }

    private static EquipmentUnitSlotItem BufferPosition(MaterialPositionSnapshot position, int? runNumber)
    {
        string state = OpenVisionLanguageService.T("Scene.Material.State." + position.State);
        var cells = position.Cells.Select((cell, index) =>
        {
            string product = cell.InstanceId is { } id ? EquipmentUnitSlotItem.ProductNumber(id, runNumber)
                : OpenVisionLanguageService.T("MaterialSlots.State.Empty");
            string key = position.NextPickCell == index ? "MaterialSlots.BufferNextCell" : "MaterialSlots.BufferCell";
            return Format(key, cell.Column, product);
        });
        return new(position.UnitId, position.Name, Format("Scene.Material.OccupiedCount", position.Capacity - position.Remaining, position.Capacity),
            string.Empty, state, string.Join(Environment.NewLine, cells));
    }

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), args);
}
