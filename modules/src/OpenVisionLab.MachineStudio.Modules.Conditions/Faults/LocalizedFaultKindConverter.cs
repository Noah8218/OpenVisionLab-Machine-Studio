using System.Globalization;
using System.Windows.Data;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.Localization;

public sealed class LocalizedFaultKindConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not OpenVisionLab.MachineStudio.ViewModel.SimulationFaultKindOption option
            ? value?.ToString() ?? string.Empty
            : OpenVisionLanguageService.T(
                $"Fault.Kind.{option.Kind}",
                option.Name,
                option.Name);

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Convert(values.Length == 0 ? null : values[0], targetType, parameter, culture);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class LocalizedForcedValueConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not OpenVisionLab.MachineStudio.ViewModel.FaultForcedValueOption option
            ? value?.ToString() ?? string.Empty
            : OpenVisionLanguageService.T(
                option.Value ? "Fault.ForceOn" : "Fault.ForceOff",
                option.Name,
                option.Name);

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Convert(values.Length == 0 ? null : values[0], targetType, parameter, culture);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
