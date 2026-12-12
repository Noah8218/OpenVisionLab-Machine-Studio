using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>라인 형태 단추(컨베이어 · 회전 테이블 · 로봇 · 축)의 작은 그림.</summary>
public sealed class LineFormPictureConverter : IValueConverter
{
    private static readonly Brush Bar = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xCB, 0xD3)));
    private static readonly Brush Box = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xA4, 0x3A)));
    private static readonly Brush AxisRail = Freeze(new SolidColorBrush(Color.FromRgb(0x83, 0xCE, 0xDC)));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is LineFormButtonItem form ? DrawLineForm(form.Key) : new Canvas { Width = 200, Height = 72 };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    private static Canvas DrawLineForm(string key)
    {
        var canvas = new Canvas { Width = 200, Height = 72, IsHitTestVisible = false };
        switch (key)
        {
            case "conveyor":
                Add(canvas, new Rectangle { Width = 190, Height = 36, Fill = Bar }, 5, 18);
                Add(canvas, DashedBox(24, 24), 10, 24);
                Add(canvas, DashedBox(24, 24), 86, 24);
                break;
            case "rotary":
                Add(canvas, new Ellipse { Width = 62, Height = 62, Fill = Bar }, 69, 5);
                Add(canvas, DashedBox(16, 18), 72, 27);
                Add(canvas, DashedBox(16, 18), 111, 27);
                break;
            case "robot":
                Add(canvas, new Rectangle { Width = 80, Height = 14, Fill = Bar }, 24, 12);
                Add(canvas, new Rectangle { Width = 80, Height = 14, Fill = Bar }, 96, 48);
                Add(canvas, DashedBox(13, 11), 31, 13);
                Add(canvas, DashedBox(13, 11), 148, 49);
                Add(canvas, new Rectangle { Width = 5, Height = 5, Fill = AxisRail }, 97, 33);
                Add(canvas, new Ellipse { Width = 5, Height = 5, Stroke = Box, StrokeThickness = 1 }, 71, 16);
                Add(canvas, new Ellipse { Width = 5, Height = 5, Stroke = Box, StrokeThickness = 1 }, 121, 51);
                break;
            case "axis":
                Add(canvas, new Rectangle { Width = 190, Height = 15, Fill = AxisRail }, 5, 28.5);
                break;
        }
        return canvas;
    }

    private static Rectangle DashedBox(double width, double height) =>
        new() { Width = width, Height = height, Stroke = Box, StrokeThickness = 1, StrokeDashArray = [2, 2] };

    private static void Add(Canvas canvas, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
