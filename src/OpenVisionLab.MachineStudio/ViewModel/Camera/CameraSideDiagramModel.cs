using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum SideDiagramShapeKind { Line, Polygon, Rect, Dot }

/// <summary>도식 색 역할. 실제 브러시는 그리는 쪽(CameraSideDiagramControl)이 테마 리소스에서 고른다.</summary>
public enum SideDiagramColor { None, Surface, Border, Primary, Soft, TextPrimary, TextSecondary, Danger }

/// <summary>FixedPositionX: 컨베이어 유닛의 예측 정지 자리로 카메라 X만 옮긴다(Y는 안 바꿈).</summary>
public enum SideDiagramFixKind { None, FixedPosition, AxisOffset, FixedPositionX }

public readonly record struct SideDiagramPoint(double X, double Y);

/// <summary>Line = 점 2개, Polygon = 점 3개 이상, Rect = 맞은편 모서리 2개(Radius = 모서리 둥글기), Dot = 중심 1개(Radius = 반지름).</summary>
public sealed record SideDiagramShape(SideDiagramShapeKind Kind, IReadOnlyList<SideDiagramPoint> Points, SideDiagramColor Fill, SideDiagramColor Stroke, double Thickness = 1, double FillOpacity = 1, double Radius = 0);

/// <summary>
/// spec5 R5ZX6: 왼쪽 카메라 카드의 "옆에서 본 모습" 도식. 카메라 · 같은 유닛 고정 지그 제품 · 프로젝트 값만 입력으로 받아
/// 248 × 123 좌표계의 그릴 요소와 "시야가 제품 밖" 판정 · 고침 값을 돌려준다(UI 의존 없음, 왼쪽 → 오른쪽 = 장면 X).
/// </summary>
public sealed class CameraSideDiagramModel
{
    public const double Width = 248, Height = 123;
    private const double Left = 14, Right = 234;

    public IReadOnlyList<SideDiagramShape> Shapes { get; private init; } = [];
    /// <summary>true면 설명 글자를 위쪽에 둔다(아래에서 보는 카메라가 아래쪽을 쓰므로).</summary>
    public bool CaptionAtTop { get; private init; }
    public bool IsOutsideProduct { get; private init; }
    public SideDiagramFixKind FixKind { get; private init; }
    /// <summary>FixedPosition: 맞출 카메라 위치 X · Y(= 제품 중심 X · Y, mm).</summary>
    public double FixX { get; private init; }
    public double FixY { get; private init; }
    /// <summary>AxisOffset: 새 카메라 오프셋 mm(= 기존 오프셋 + (제품 X − 카메라 X)).</summary>
    public double FixOffset { get; private init; }

    /// <summary>
    /// 같은 유닛의 고정 지그 = 카메라 부품과 UnitId가 같고 축에 안 얹힌 첫 Workpiece(CameraCommissioningViewModel.ApplyCameraView와 같은 규칙). 없으면 null.
    /// </summary>
    internal static LayoutComponentDefinition? FindJig(MachineLayoutDefinition? layout, LayoutComponentDefinition? camera) =>
        camera is null || layout is null ? null
            : layout.Components.FirstOrDefault(item => string.Equals(item.UnitId, camera.UnitId, StringComparison.Ordinal) && item.Kind == LayoutComponentKind.Workpiece && item.MountedOnComponentId is null);

    // 두 구간(중심 · 길이)이 양의 길이로 겹쳐야 "안"이다. 닿기만 하면 밖으로 본다.
    private static bool Overlap(double centerA, double lengthA, double centerB, double lengthB) => Math.Abs(centerA - centerB) < (lengthA + lengthB) / 2 - 1e-9;

    public static CameraSideDiagramModel Build(DeviceDefinition device, MachineProjectDocument project)
    {
        var camera = device.Camera;
        var geometry = camera?.Geometry;
        var fw = geometry?.FieldOfViewWidth ?? camera?.NumericalInput?.FieldOfView ?? 120;
        var fh = geometry?.FieldOfViewHeight ?? fw;
        var view = geometry?.View ?? CameraViewDirection.Top;
        var mounted = !string.IsNullOrEmpty(geometry?.AxisId);
        var offset = geometry?.OffsetX ?? 0;
        var scan = camera?.ScanLength is not null;

        var layout = project.Layouts.FirstOrDefault(item => item.Components.Any(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id));
        var component = layout?.Components.FirstOrDefault(c => c.Kind == LayoutComponentKind.Camera && c.BehaviorBindingId == device.Id);
        var stage = mounted && component?.MountedOnComponentId is { } stageId ? layout!.Components.FirstOrDefault(c => c.Id == stageId) : null;
        // 카메라 X: 축 장착이면 얹힌 스테이지 X + 오프셋(LibraryAutoPlacement.CameraSpan과 같은 규칙), 아니면 카메라 부품 X.
        var baseX = component?.Transform.X ?? device.MountPosition.X;
        var camX = stage is null ? baseX : stage.Transform.X + offset;
        var lookY = geometry?.CenterY ?? component?.Transform.Y ?? device.MountPosition.Y;
        var jig = FindJig(layout, component);

        // 시야 밖 = 시야 X 구간이 제품 X 구간과 안 겹침. 고정 카메라는 시야 Y 구간(보는 점 Y ± 시야 세로/2)도 제품 Y 구간과 비교한다(축 장착의 Y는 고침 단추가 못 고쳐서 보지 않는다).
        // shortcut: 스캔(ScanLength)도 같은 식으로 판정한다. 이송으로 훑는 구간은 반영하지 않으며, 스캔 이송 고침은 드라이런이 필요해 뒤로 미뤘다.
        var outside = false;
        // 고정 지그가 없는 컨베이어 유닛은 시퀀스로 예측한 정지 자리(시작 전 점검 · 알람과 같은 LibraryAutoPlacement.CameraStopX)를 제품 자리로 본다. X만 판정한다.
        double? stopX = jig is null && !mounted && component is not null && layout is not null ? LibraryAutoPlacement.CameraStopX(project, layout, component) : null;
        if (jig is not null)
        {
            outside = !Overlap(camX, fw, jig.Transform.X, jig.Size.Width);
            if (!mounted) outside |= !Overlap(lookY, fh, jig.Transform.Y, jig.Size.Height);
        }
        // 판정은 제품 외곽이 시야 안인지만 보고(여유 없음), 고침 값(CaptureFitCalculator.CameraX)은 가장자리 여유까지 맞춘다. 그래서 시야가 좁아 여유를 못 맞추면 시야 밖 표시만 있고 고침 단추는 없다(의도).
        else if (stopX is { } predicted) outside = Math.Abs(camX - predicted) + LibraryAutoPlacement.DefaultProductLength / 2 > fw / 2; // 제품 가장자리(정지 자리 ± 제품 길이 / 2)가 시야 반폭 안인지(R6D3b 제품 외곽 확인)
        var fixKind = SideDiagramFixKind.None;
        double fixX = 0, fixY = 0, fixOffset = 0;
        if (outside && stopX is { } stop)
        {
            var resolution = camera?.Geometry?.ResolutionWidth ?? camera?.NumericalInput?.ResolutionWidth ?? 0; // 촬영 자리 점검(ICaptureFitCheck)과 같은 읽기
            if (CaptureFitCalculator.CameraX(stop, LibraryAutoPlacement.DefaultProductLength, fw, resolution) is { } fit) { fixKind = SideDiagramFixKind.FixedPositionX; fixX = fit.Value; }
        }
        if (outside && jig is not null)
        {
            if (!mounted) { fixKind = SideDiagramFixKind.FixedPosition; fixX = jig.Transform.X; fixY = jig.Transform.Y; }
            else
            {
                fixOffset = offset + (jig.Transform.X - camX);
                if (Math.Abs(fixOffset) <= 1000) fixKind = SideDiagramFixKind.AxisOffset; // 카메라 오프셋 편집 범위(-1000~1000) 밖이면 단추를 안 낸다
            }
        }

        // 가로 눈금: 카메라 시야 · 제품이 모두 들어오게 양쪽에 8% 여백.
        double lo = camX - fw / 2, hi = camX + fw / 2;
        // 제품 구간(중심 · 길이): 고정 지그 또는 예측 정지 자리.
        (double X, double Length)? product = jig is not null ? (jig.Transform.X, jig.Size.Width) : stopX is { } sx ? (sx, LibraryAutoPlacement.DefaultProductLength) : null;
        if (product is { } p0) { lo = Math.Min(lo, p0.X - p0.Length / 2); hi = Math.Max(hi, p0.X + p0.Length / 2); }
        var span = Math.Max(hi - lo, 1);
        var pad = span * 0.08;
        var scale = (Right - Left) / (span + 2 * pad);
        double Px(double x) => Left + (x - (lo - pad)) * scale;
        var camPx = Px(camX);
        double? prodL = null, prodR = null;
        if (product is { } p1)
        {
            var l = Px(p1.X - p1.Length / 2);
            var r = Px(p1.X + p1.Length / 2);
            if (r - l < 6) { var c = (l + r) / 2; l = c - 3; r = c + 3; }
            prodL = l; prodR = r;
        }

        var bottom = view == CameraViewDirection.Bottom;
        double Fy(double y) => bottom ? Height - y : y; // 아래에서 보는 카메라는 위아래를 뒤집는다
        var shapes = new List<SideDiagramShape>();
        void Line(double x1, double y1, double x2, double y2, SideDiagramColor color, double thickness) =>
            shapes.Add(new(SideDiagramShapeKind.Line, [new(x1, y1), new(x2, y2)], SideDiagramColor.None, color, thickness));
        void Box(double x1, double y1, double x2, double y2, SideDiagramColor fill, SideDiagramColor stroke, double thickness, double opacity = 1, double radius = 0) =>
            shapes.Add(new(SideDiagramShapeKind.Rect, [new(x1, y1), new(x2, y2)], fill, stroke, thickness, opacity, radius));
        void Arrow(double x1, double x2, double y, bool bothHeads)
        {
            Line(x1, y, x2, y, SideDiagramColor.TextSecondary, 1);
            Line(x2, y, x2 - 4, y - 3, SideDiagramColor.TextSecondary, 1); Line(x2, y, x2 - 4, y + 3, SideDiagramColor.TextSecondary, 1);
            if (!bothHeads) return;
            Line(x1, y, x1 + 4, y - 3, SideDiagramColor.TextSecondary, 1); Line(x1, y, x1 + 4, y + 3, SideDiagramColor.TextSecondary, 1);
        }
        var fovFill = outside ? SideDiagramColor.Danger : SideDiagramColor.Soft;
        var fovStroke = outside ? SideDiagramColor.Danger : SideDiagramColor.TextSecondary;
        var fovOpacity = outside ? 0.35 : 1;
        var bodyCenterX = camPx;

        Line(Left, Fy(88), Right, Fy(88), SideDiagramColor.Border, 3);
        double dotX, dotY;
        if (view is CameraViewDirection.Top or CameraViewDirection.Bottom)
        {
            // 위(또는 아래)에서 제품 면을 내려다보는 시야: 렌즈에서 제품 면으로 벌어지는 삼각형, 스캔이면 얇은 띠.
            if (scan) shapes.Add(new(SideDiagramShapeKind.Rect, [new(camPx - 2, Fy(26)), new(camPx + 2, Fy(80))], fovFill, fovStroke, 1, fovOpacity));
            else shapes.Add(new(SideDiagramShapeKind.Polygon, [new(camPx, Fy(26)), new(Px(camX - fw / 2), Fy(80)), new(Px(camX + fw / 2), Fy(80))], fovFill, fovStroke, 1, fovOpacity));
            if (prodL is { } pl) Box(pl, Fy(80), prodR!.Value, Fy(88), SideDiagramColor.Primary, SideDiagramColor.None, 0);
            dotX = camPx; dotY = Fy(80);
        }
        else if (view is CameraViewDirection.Front or CameraViewDirection.Back)
        {
            // 측면 보기는 대략 그림: 제품을 옆에서 본 모양(높이 32)에 시야 가로 폭만큼 띠를 겹친다.
            if (prodL is { } pl) Box(pl, 56, prodR!.Value, 88, SideDiagramColor.Primary, SideDiagramColor.None, 0);
            if (scan) Box(camPx - 2, 56, camPx + 2, 88, fovFill, fovStroke, 1, fovOpacity);
            else Box(Px(camX - fw / 2), 56, Px(camX + fw / 2), 88, fovFill, fovStroke, 1, fovOpacity);
            Line(camPx, 26, camPx, 56, SideDiagramColor.TextSecondary, 1);
            dotX = camPx; dotY = 72;
        }
        else
        {
            // 좌 · 우: 카메라가 제품 옆에서 가로로 본다(대략 그림). 시야 삼각형은 제품의 가까운 면에서 끝난다.
            var leftSide = view == CameraViewDirection.Left;
            bodyCenterX = leftSide ? Left + 10 : Right - 10;
            var near = leftSide ? Math.Max(prodL ?? 120, bodyCenterX + 30) : Math.Min(prodR ?? 128, bodyCenterX - 30);
            if (prodL is { } pl) Box(pl, 56, prodR!.Value, 88, SideDiagramColor.Primary, SideDiagramColor.None, 0);
            if (scan) Box(Math.Min(bodyCenterX, near), 66, Math.Max(bodyCenterX, near), 70, fovFill, fovStroke, 1, fovOpacity);
            else shapes.Add(new(SideDiagramShapeKind.Polygon, [new(bodyCenterX, 68), new(near, 56), new(near, 88)], fovFill, fovStroke, 1, fovOpacity));
            dotX = near; dotY = 72;
        }
        shapes.Add(new(SideDiagramShapeKind.Dot, [new(dotX, dotY)], SideDiagramColor.TextPrimary, SideDiagramColor.Surface, 1, 1, 3));

        // 움직이는 쪽 화살표: 축 장착이면 카메라가, 고정 카메라로 스캔하면 제품이 X 방향으로 움직인다.
        var sideCam = view is CameraViewDirection.Left or CameraViewDirection.Right;
        if (mounted)
        {
            var ax = sideCam ? 124 : Math.Min(camPx + 14, Right - 26);
            Arrow(ax, ax + 24, sideCam ? 40 : Fy(18), bothHeads: true);
        }
        else if (scan && prodL is { } pL2)
        {
            var mid = (pL2 + prodR!.Value) / 2;
            Arrow(Math.Max(Left, mid - 20), Math.Min(Right, mid + 20), Fy(97), bothHeads: false);
        }

        // 장착: 고정 = 기둥, 축 = 레일 + 캐리지. 위 · 아래 · 앞 · 뒤는 위쪽(또는 뒤집힌 아래쪽), 좌 · 우는 카메라 몸체 아래에 그린다.
        if (!sideCam)
        {
            if (mounted)
            {
                Line(10, Fy(4), 238, Fy(4), SideDiagramColor.Border, 3);
                Box(camPx - 12, Fy(1), camPx + 12, Fy(10), SideDiagramColor.Primary, SideDiagramColor.None, 0);
            }
            else Line(camPx, Fy(0), camPx, Fy(10), SideDiagramColor.TextSecondary, 3);
            Box(camPx - 10, Fy(10), camPx + 10, Fy(26), SideDiagramColor.Surface, SideDiagramColor.TextPrimary, 1.5, 1, 3);
        }
        else
        {
            if (mounted) Box(bodyCenterX - 12, 78, bodyCenterX + 12, 84, SideDiagramColor.Primary, SideDiagramColor.None, 0);
            else Line(bodyCenterX, 76, bodyCenterX, 88, SideDiagramColor.TextSecondary, 3);
            Box(bodyCenterX - 10, 60, bodyCenterX + 10, 76, SideDiagramColor.Surface, SideDiagramColor.TextPrimary, 1.5, 1, 3);
        }

        return new CameraSideDiagramModel
        {
            Shapes = shapes, CaptionAtTop = bottom, IsOutsideProduct = outside,
            FixKind = fixKind, FixX = fixX, FixY = fixY, FixOffset = fixOffset,
        };
    }
}
