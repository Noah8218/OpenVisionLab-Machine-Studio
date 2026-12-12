using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

/// <summary>
/// 역할: 시안 137 · 59 카드 그림(298 × 92). 카드의 부품 목록으로 컨베이어 · 제품 · 투입/배출/목표 위치 · 센서 점 · 카메라 · 실린더 · 축을 그린다.
/// 시안 dom.json에는 그림 속 도형이 없어 화면 그림 첫 6장에서 읽은 규칙이다(부품이 없는 카드는 컨베이어만 그린다).
/// </summary>
public sealed class RecipeCardPictureConverter : IValueConverter
{
    private static readonly Brush Bar = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xCB, 0xD3)));
    private static readonly Brush Box = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xA4, 0x3A)));
    private static readonly Brush Teal = Freeze(new SolidColorBrush(Color.FromRgb(0x70, 0xD9, 0xC5)));
    private static readonly Brush AxisRail = Freeze(new SolidColorBrush(Color.FromRgb(0x83, 0xCE, 0xDC)));
    private static readonly Brush Product2D = Freeze(new SolidColorBrush(Color.FromRgb(0x8C, 0x9B, 0xEE)));
    private static readonly Brush Product3D = Freeze(new SolidColorBrush(Color.FromRgb(0xB1, 0x82, 0xEE)));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var canvas = new Canvas { Width = 298, Height = 92 };
        if (value is not RecipeExampleCard card) return canvas;

        int Count(string name) => card.Parts.Where(part => part.Name == name).Sum(part => part.Count);
        var sensors = Count("센서");
        var cameras = Count("2D 카메라") + Count("3D 프로파일 센서");
        var has3D = Count("3D 프로파일 센서") > 0;
        var product = has3D ? Product3D : Product2D;
        var axis = Count("리니어 축") > 0;
        var cylinders = Count("실린더");
        var fixedStation = sensors == 0 && !axis;

        if (Count("회전 인덱스 테이블") > 0 && Count("컨베이어") == 0)
        {
            Add(canvas, new Ellipse { Width = 82, Height = 82, Fill = Bar }, 108, 5);
            Add(canvas, DashedBox(19, 15), 169, 38);
            Add(canvas, DashedBox(19, 15), 110, 38);
            Add(canvas, new Rectangle { Width = 17, Height = 13, Fill = product }, 141, 67);
            if (cameras > 0) Add(canvas, new Rectangle { Width = 4, Height = 22, Fill = Teal }, 147, 45);
            return canvas;
        }

        // 컨베이어: 센서가 있는 카드는 가운데 짧은 막대(카메라 2대면 길게), 정지 검사 · 제어만 카드는 길고 두꺼운 막대.
        double barW = fixedStation ? 236 : axis ? 148 : cameras >= 2 ? 236 : 118;
        double barH = fixedStation ? 46 : axis ? 29 : barW > 200 ? 28 : 24;
        double barX = (298 - barW) / 2;
        double barY = fixedStation ? 23 : axis ? 19 : barW > 200 ? 27 : 30;
        Add(canvas, new Rectangle { Width = barW, Height = barH, Fill = Bar }, barX, barY);

        if (fixedStation)
        {
            Add(canvas, DashedBox(41, 39), 128, 25);
            Add(canvas, new Rectangle { Width = 26, Height = 26, Fill = product }, 136, 33);
        }
        else
        {
            if (axis)
            {
                // 시안: 축 카드는 투입 · 배출 상자 없이 목표 위치만 그리고, 아래 축 레일(옅은 하늘색)이 컨베이어보다 짧다.
                Add(canvas, new Rectangle { Width = 16, Height = 16, Fill = product }, 136, 6);
                Add(canvas, DashedBox(26, 21), 136, 23);                        // 목표 위치
                Add(canvas, new Rectangle { Width = 50, Height = 6, Fill = AxisRail, RadiusX = 2, RadiusY = 2 }, 124, 75);
            }
            else
            {
                Add(canvas, DashedBox(17, 17), barX, barY + 3);                 // 투입 위치
                Add(canvas, DashedBox(21, 17), barX + barW - 21, barY + 3);     // 배출 위치
                var productCount = cameras >= 2 ? 2 : 1;
                for (var i = 0; i < productCount; i++)
                    Add(canvas, new Rectangle { Width = 13, Height = 13, Fill = product }, barX + barW * (productCount == 2 ? 0.42 + 0.22 * i : 0.58), barY + 5);
                if (has3D)
                {
                    for (var i = 0; i < 5; i++)
                    {
                        var height = i is 1 or 2 ? 19 : 9;
                        Add(canvas, new Rectangle { Width = 4, Height = height, Fill = Product3D }, barX + barW * 0.5 + 6 * i, barY - height - 3);
                    }
                }
                else if (cameras > 0)
                {
                    foreach (var offset in cameras == 1 ? new[] { 0.58 } : new[] { 0.42, 0.64 })
                    {
                        double center = barX + barW * offset + 6.5;
                        Add(canvas, new Rectangle { Width = 17, Height = 13, Fill = AxisRail }, center - 8.5, barY - 21);
                        Add(canvas, new Rectangle { Width = 8, Height = 7, Fill = Teal }, center - 4, barY - 8);
                    }
                }
            }
            for (var i = 0; i < sensors; i++)
                Add(canvas, new Ellipse { Width = 2.5, Height = 2.5, Fill = Box }, barX + barW * (0.5 + 0.5 * i / Math.Max(1, sensors - 1)) - 1, barY + barH + 3);
            if (cylinders > 0) Add(canvas, DashedBox(21, 17), barX + barW * 0.69, 71);    // NG 푸셔 쪽 배출 상자
        }
        return canvas;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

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
