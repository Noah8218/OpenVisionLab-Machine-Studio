using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 역할: 장치 미리보기 카드(spec5:743)의 작은 그림. 종류 기본값 임시 장치 1개를 장면 기본 시점(yaw · 고도 0.48 rad)으로 투영해 상자 윤곽을 그린다.
/// 카메라는 바닥 FOV 사각형 점선과 카메라 머리에서 FOV 중심으로 가는 시선 점선을 더한다.
/// 흐름: 카드 템플릿이 Shape(DeviceCardItem.PreviewPicture)와 높이(DeviceCardLayoutRule이 정한 값)를 준다. 상태는 없다.
/// shortcut: 3D 장면은 시야각 35° 원근이지만 이 그림은 같은 yaw · 고도의 평행 투영이다(작은 그림이라 차이가 작음). 가려지는 모서리도 선으로 그린다.
/// </summary>
public sealed class DeviceCardPicture : FrameworkElement
{
    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(
        nameof(Shape), typeof(DeviceCardItem.PictureShape?), typeof(DeviceCardPicture),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BeltPreviewProperty = DependencyProperty.Register(
        nameof(BeltPreview), typeof(bool), typeof(DeviceCardPicture),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Padding = 6;

    // 윤곽 강조색(Ovl.accent)을 OnRender에서 읽으므로 테마 모드 · 색상 팔레트가 바뀌면 다시 그린다.
    public DeviceCardPicture() => Common.AppearanceRedraw.Attach(this);

    public DeviceCardItem.PictureShape? Shape
    {
        get => (DeviceCardItem.PictureShape?)GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }
    public bool BeltPreview
    {
        get => (bool)GetValue(BeltPreviewProperty);
        set => SetValue(BeltPreviewProperty, value);
    }

    // 레이아웃 (X, Y 깊이, 고도)를 3D 뷰포트와 같은 시점 벡터로 화면 (오른쪽, 위)에 투영한다. MachineScene3DViewport의 right · up 식과 같다.
    internal static (double U, double V) Project(double x, double y, double z)
    {
        var yaw = MachineScene3DViewport.DefaultYawDegrees * Math.PI / 180;
        var pitch = MachineScene3DViewport.DefaultPitchDegrees * Math.PI / 180;
        return (x * Math.Cos(yaw) - y * Math.Sin(yaw), -x * Math.Sin(yaw) * Math.Sin(pitch) + z * Math.Cos(pitch) - y * Math.Cos(yaw) * Math.Sin(pitch));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Shape is not { } shape || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var (w, d, z0, z1) = (shape.Width / 2, shape.Depth / 2, shape.Elevation, shape.Elevation + shape.Height);
        var box = new[] { (-w, -d), (w, -d), (w, d), (-w, d) };
        var isCamera = shape.FovWidth > 0;
        var (fw, fd) = (shape.FovWidth / 2, shape.FovDepth / 2);
        var fov = new[] { (-fw, -fd), (fw, -fd), (fw, fd), (-fw, fd) };

        var points = box.SelectMany(p => new[] { Project(p.Item1, p.Item2, z0), Project(p.Item1, p.Item2, z1) }).ToList();
        if (isCamera)
        {
            points.AddRange(fov.Select(p => Project(p.Item1, p.Item2, 0)));
        }

        double minU = points.Min(p => p.U), maxU = points.Max(p => p.U), minV = points.Min(p => p.V), maxV = points.Max(p => p.V);
        var padding = BeltPreview ? 9 : Padding;
        var scale = Math.Min((ActualWidth - 2 * padding) / Math.Max(maxU - minU, 1), (ActualHeight - 2 * padding) / Math.Max(maxV - minV, 1));
        var (offsetX, offsetY) = ((ActualWidth - (maxU - minU) * scale) / 2 - minU * scale, (ActualHeight + (maxV - minV) * scale) / 2 + minV * scale);
        Point Map(double x, double y, double z)
        {
            var (u, v) = Project(x, y, z);
            return new Point(offsetX + u * scale, offsetY - v * scale);
        }

        var accent = TryFindResource("Ovl.accent") as Brush ?? Brushes.Teal;
        var line = TryFindResource("Ovl.muted") as Brush ?? Brushes.Gray;
        var solid = new Pen(accent, 1.25);
        var dashed = new Pen(line, 1) { DashStyle = DashStyles.Dash };
        if (BeltPreview)
        {
            var belt = Color.FromRgb(127, 159, 174);
            Brush Fill(double opacity) { var brush = new SolidColorBrush(belt) { Opacity = opacity }; brush.Freeze(); return brush; }
            var edge = new Pen(TryFindResource("Ovl.n6") as Brush ?? Brushes.SlateGray, 1);
            void Face(Brush fill, params Point[] corners)
            {
                var path = new StreamGeometry();
                using (var geometry = path.Open()) { geometry.BeginFigure(corners[0], true, true); geometry.PolyLineTo(corners.Skip(1).ToArray(), true, false); }
                path.Freeze();
                drawing.DrawGeometry(fill, edge, path);
            }
            Face(Fill(.55), Map(w, -d, z0), Map(w, d, z0), Map(w, d, z1), Map(w, -d, z1));
            Face(Fill(.75), Map(-w, d, z0), Map(w, d, z0), Map(w, d, z1), Map(-w, d, z1));
            Face(Fill(.95), box.Select(p => Map(p.Item1, p.Item2, z1)).ToArray());
            return;
        }
        if (!isCamera && shape.Width > shape.Depth * 3)
        {
            // Belt cards need visible surfaces; the remaining wireframe edges stay as guides.
            void Face(Brush fill, params Point[] corners)
            {
                var path = new StreamGeometry();
                using (var geometry = path.Open())
                {
                    geometry.BeginFigure(corners[0], true, true);
                    geometry.PolyLineTo(corners.Skip(1).ToArray(), true, false);
                }
                path.Freeze();
                drawing.DrawGeometry(fill, solid, path);
            }

            var deck = TryFindResource("Ovl.n4") as Brush ?? Brushes.LightSlateGray;
            var side = TryFindResource("Ovl.n5") as Brush ?? Brushes.SlateGray;
            Face(side, Map(-w, d, z0), Map(w, d, z0), Map(w, d, z1), Map(-w, d, z1));
            Face(side, Map(w, -d, z0), Map(w, d, z0), Map(w, d, z1), Map(w, -d, z1));
            Face(deck, box.Select(p => Map(p.Item1, p.Item2, z1)).ToArray());
        }
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (box[i], box[(i + 1) % 4]);
            drawing.DrawLine(solid, Map(a.Item1, a.Item2, z0), Map(b.Item1, b.Item2, z0));
            drawing.DrawLine(solid, Map(a.Item1, a.Item2, z1), Map(b.Item1, b.Item2, z1));
            drawing.DrawLine(solid, Map(a.Item1, a.Item2, z0), Map(a.Item1, a.Item2, z1));
            if (!isCamera)
            {
                continue;
            }

            var (c, e) = (fov[i], fov[(i + 1) % 4]);
            drawing.DrawLine(dashed, Map(c.Item1, c.Item2, 0), Map(e.Item1, e.Item2, 0));
        }

        if (isCamera)
        {
            drawing.DrawLine(dashed, Map(0, 0, z0), Map(0, 0, 0)); // 시선: 카메라 머리 아래면 중심 → 바닥 FOV 중심
        }
    }
}

/// <summary>
/// 역할: 카드 높이 · 폭 결정(spec5:742). 카드가 장면 높이보다 길면 그림 높이(110)를 넘친 만큼 줄이고(최소 48), 그래도 길면 폭을 280에서 360으로 넓힌다.
/// 입력 cardHeight는 그림 110 · 폭 280일 때의 카드 전체 높이, sceneHeight는 장면 높이다. 폭을 넓히면 그림은 최소 높이에 그대로 둔다(명세 문장 순서: 줄이고, 그래도 길면 넓힌다).
/// </summary>
internal static class DeviceCardLayoutRule
{
    public const double PictureHeight = 110, PictureMinHeight = 48, NarrowWidth = 280, WideWidth = 360;

    public readonly record struct CardLayout(double PictureHeight, double Width)
    {
        public string? PlacementText { get; init; }
    }

    public static CardLayout Resolve(double cardHeight, double sceneHeight, double pictureHeight = PictureHeight, double narrowWidth = NarrowWidth)
    {
        var over = cardHeight - sceneHeight;
        if (over <= 0)
        {
            return new CardLayout(pictureHeight, narrowWidth);
        }

        var reduced = pictureHeight - over;
        return reduced >= PictureMinHeight ? new CardLayout(reduced, narrowWidth) : new CardLayout(PictureMinHeight, WideWidth);
    }
}
