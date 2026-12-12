using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Converter;

public sealed class NumericalFramePreviewConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not NumericalCameraInput input) return null;
        if (parameter as string == "height")
        {
            if (input.Frame.PixelFormat != "HeightMapFloat32LE") return null;
            var visible = input.Frame.RawRaster?.ValidityMask is { } mask
                ? input.Samples.Select((sample, index) => mask[index] != 0 ? sample : double.NaN).ToArray()
                : input.Samples;
            var finite = visible.Where(double.IsFinite).DefaultIfEmpty();
            var pixels = HeightSimulatorModel.RenderBgra(visible, input.Frame.Width, finite.Min(), finite.Max());
            var heightImage = BitmapSource.Create(input.Frame.Width, input.Frame.Height, 96, 96, PixelFormats.Bgra32, null, pixels, input.Frame.Width * 4);
            heightImage.Freeze();
            return heightImage;
        }
        var image = BitmapSource.Create(input.Frame.Width, input.Frame.Height, 96, 96, PixelFormats.Gray8, null, input.CopyPreview(), input.Frame.Width);
        image.Freeze();
        return image;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
