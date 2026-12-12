using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Converter;

/// <summary>
/// Loads project-owned image files for the inspection preview. WPF does not decode
/// the Mono8 PGM fixtures used by the virtual-camera contract, so the small
/// PGM reader keeps that existing source format visible without adding an
/// imaging dependency to the domain or simulation projects.
/// </summary>
[ValueConversion(typeof(string), typeof(ImageSource))]
public sealed class ProjectImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var path = value switch
        {
            string text => text,
            Uri uri when uri.IsFile => uri.LocalPath,
            _ => null
        };
        return (object?)StudioImages.LoadProjectImage(path) ?? DependencyProperty.UnsetValue;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
