using OpenVisionLab.Machine.Core.Axes;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class AxisDisplay
{
    public static string Unit(VirtualAxisDefinition axis) => axis.ResolveUnit();

    public static string Range(VirtualAxisDefinition axis) =>
        $"{axis.SoftLimitMin ?? 0} … {axis.SoftLimitMax ?? 300} {Unit(axis)}";
}
