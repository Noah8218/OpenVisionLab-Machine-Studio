using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// Immutable coordinate transform shared by scene rendering and pointer paths.
/// It has no knowledge of the WPF control, resources, or gesture state.
/// </summary>
internal readonly record struct SceneViewportGeometry(
    double X,
    double Y,
    double Width,
    double Height,
    double RotationDegrees = 0,
    double BaseElevation = 0,
    double VerticalHeight = 0)
{
    internal bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height)
        && double.IsFinite(RotationDegrees) && double.IsFinite(BaseElevation) && double.IsFinite(VerticalHeight);

    // 회전한 사각형 풋프린트 안(경계 포함)인지 — 점을 장치 로컬 좌표로 되돌려 반폭 · 반높이와 비교한다.
    internal bool ContainsFootprintPoint(Point point)
    {
        var radians = RotationDegrees * Math.PI / 180d;
        var dx = point.X - X;
        var dy = point.Y - Y;
        var localX = (dx * Math.Cos(radians)) + (dy * Math.Sin(radians));
        var localY = (-dx * Math.Sin(radians)) + (dy * Math.Cos(radians));
        return Math.Abs(localX) <= Width / 2d && Math.Abs(localY) <= Height / 2d;
    }

    internal Point[] GetFootprintCorners()
    {
        var halfWidth = Width / 2d;
        var halfHeight = Height / 2d;
        var radians = RotationDegrees * Math.PI / 180d;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var centerX = X;
        var centerY = Y;
        return
        [
            Rotate(-halfWidth, -halfHeight),
            Rotate(halfWidth, -halfHeight),
            Rotate(halfWidth, halfHeight),
            Rotate(-halfWidth, halfHeight)
        ];

        Point Rotate(double localX, double localY) => new(
            centerX + (localX * cosine) - (localY * sine),
            centerY + (localX * sine) + (localY * cosine));
    }
}

/// <summary>
/// Projects spatial equipment geometry through an orthographic orbit camera.
/// All persisted dimensions remain layout units; camera gestures change only the view.
/// </summary>
internal readonly record struct SceneViewportProjection(
    double MinimumX,
    double MinimumY,
    double Scale,
    double OffsetX,
    double OffsetY,
    bool IsObliqueView = false,
    double YawDegrees = SceneViewportProjection.DefaultYawDegrees,
    double PitchDegrees = SceneViewportProjection.DefaultPitchDegrees,
    bool IsEquipmentPresentation = false,
    bool IsInspectionPresentation = false)
{
    internal const double DefaultYawDegrees = 45;
    internal const double DefaultPitchDegrees = 28.65222299882812;
    private const double Padding = 48;
    private const double ObliqueAxisX = 0.78;
    private const double ObliqueAxisY = 0.34;
    private const double ObliqueElevationScale = 0.88;
    private double Yaw => YawDegrees * Math.PI / 180;
    private double Pitch => PitchDegrees * Math.PI / 180;
    private double GroundScale => Math.Sqrt(2) * ObliqueAxisY * Math.Sin(Pitch) / Math.Sin(DefaultPitchDegrees * Math.PI / 180);
    private double ElevationScale => ObliqueElevationScale * Math.Cos(Pitch) / Math.Cos(DefaultPitchDegrees * Math.PI / 180);
    internal bool CanMapToWorld => !IsObliqueView || Math.Abs(GroundScale) > 0.000001;

    internal static SceneViewportProjection Create(
        IReadOnlyList<SceneViewportGeometry> items,
        double viewportWidth,
        double viewportHeight,
        bool isObliqueView = false,
        double yawDegrees = DefaultYawDegrees,
        double pitchDegrees = DefaultPitchDegrees,
        double padding = Padding)
    {
        if (!double.IsFinite(yawDegrees) || !double.IsFinite(pitchDegrees) || pitchDegrees is < -80 or > 85)
            throw new ArgumentOutOfRangeException(nameof(pitchDegrees), "Orbit angles must be finite and pitch must be between -80 and 85 degrees.");
        if (items.Count == 0) return CreateEmpty(viewportWidth, viewportHeight, isObliqueView, yawDegrees, pitchDegrees);
        // spec5:811 유한하지 않은 값(NaN · ∞)이 든 장치는 범위 계산에서 건너뛴다. 하나도 남지 않으면 Fit이 기본 범위를 쓴다.
        if (items.Any(item => !item.IsFinite)) items = items.Where(item => item.IsFinite).ToArray();
        if (items.Count == 0) return Fit(double.NaN, double.NaN, double.NaN, double.NaN, viewportWidth, viewportHeight, isObliqueView, padding)
            with { YawDegrees = yawDegrees, PitchDegrees = pitchDegrees };
        if (!isObliqueView)
        {
            var minimumX = items.Min(item => item.X - (item.Width / 2));
            var maximumX = items.Max(item => item.X + (item.Width / 2));
            var minimumY = items.Min(item => item.Y - (item.Height / 2));
            var maximumY = items.Max(item => item.Y + (item.Height / 2));
            return Fit(minimumX, minimumY, maximumX, maximumY, viewportWidth, viewportHeight, padding: padding);
        }

        var orientation = CreateEmpty(viewportWidth, viewportHeight, true, yawDegrees, pitchDegrees);
        var projected = items.SelectMany(item => item.GetFootprintCorners().SelectMany(point => new[]
        {
            orientation.ProjectOblique(point.X, point.Y, item.BaseElevation),
            orientation.ProjectOblique(point.X, point.Y, item.BaseElevation + item.VerticalHeight)
        })).ToArray();
        return Fit(
            projected.Min(point => point.X),
            projected.Min(point => point.Y),
            projected.Max(point => point.X),
            projected.Max(point => point.Y),
            viewportWidth,
            viewportHeight,
            isObliqueView: true, padding: padding) with { YawDegrees = yawDegrees, PitchDegrees = pitchDegrees };
    }

    internal static SceneViewportProjection CreateSimulation(IReadOnlyList<SceneViewportGeometry> items, double viewportWidth, double viewportHeight,
        bool isObliqueView, double yawDegrees, double pitchDegrees)
    {
        var reference = Create(items, 1000, 600, isObliqueView, yawDegrees, pitchDegrees, padding: 50);
        double viewBoxScale = Math.Min(viewportWidth / 1000, viewportHeight / 600);
        return reference with
        {
            Scale = reference.Scale * viewBoxScale,
            OffsetX = (viewportWidth - 1000 * viewBoxScale) / 2 + reference.OffsetX * viewBoxScale,
            OffsetY = (viewportHeight - 600 * viewBoxScale) / 2 + reference.OffsetY * viewBoxScale
        };
    }

    internal static SceneViewportProjection CreateEquipment(IReadOnlyList<SceneViewportGeometry> items, double viewportWidth, double viewportHeight, bool isObliqueView)
    {
        var orientation = CreateEmpty(viewportWidth, viewportHeight, isObliqueView) with { IsEquipmentPresentation = true };
        var bounds = items.SelectMany(item => new SceneViewportGeometry(item.X, item.Y, item.Width + 100, item.Height + 100,
            item.RotationDegrees, item.BaseElevation, item.VerticalHeight).GetFootprintCorners().SelectMany(point => new[]
            {
                isObliqueView ? orientation.ProjectOblique(point.X, point.Y, item.BaseElevation) : point,
                isObliqueView ? orientation.ProjectOblique(point.X, point.Y, item.BaseElevation + item.VerticalHeight) : point
            })).Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y)).ToArray(); // spec5:811 유한하지 않은 점은 건너뛴다(없으면 아래 기본 범위).
        var minX = bounds.Length == 0 ? 0 : bounds.Min(point => point.X);
        var maxX = bounds.Length == 0 ? 800 : bounds.Max(point => point.X);
        var minY = bounds.Length == 0 ? -200 : bounds.Min(point => point.Y);
        var maxY = bounds.Length == 0 ? 200 : bounds.Max(point => point.Y);
        var viewBoxScale = Math.Min(viewportWidth / 1000, viewportHeight / 600);
        var scale = Math.Min(900 / Math.Max(1, maxX - minX), 500 / Math.Max(1, maxY - minY)) * viewBoxScale;
        return orientation with { MinimumX = minX, MinimumY = minY, Scale = scale,
            OffsetX = viewportWidth / 2 - (maxX - minX) * scale / 2,
            OffsetY = viewportHeight / 2 - (maxY - minY) * scale / 2 };
    }

    // CreateEquipment는 1000x600 상자에 맞춰 가로로 넓은 뷰포트에서는 장비가 작아진다. 읽기 전용 관찰 화면은 같은 범위를 뷰포트 실제 크기에 꽉 채운다.
    // 위쪽 48 px는 장면 도구 줄, 아래쪽 28 px는 축척 막대 자리다.
    internal static SceneViewportProjection CreateEquipmentFill(IReadOnlyList<SceneViewportGeometry> items, double viewportWidth, double viewportHeight, bool isObliqueView)
    {
        var fitted = CreateEquipment(items, viewportWidth, viewportHeight, isObliqueView);
        // CreateEquipment가 가운데 맞춤으로 남긴 여백에서 투영 범위를 되돌린다(범위 = 뷰포트 - 2 * 오프셋 을 Scale로 나눈 값).
        var spanX = (viewportWidth - 2 * fitted.OffsetX) / fitted.Scale;
        var spanY = (viewportHeight - 2 * fitted.OffsetY) / fitted.Scale;
        if (!double.IsFinite(spanX) || !double.IsFinite(spanY) || spanX <= 0 || spanY <= 0) return fitted;
        const double sideMargin = 24, topMargin = 48, bottomMargin = 28;
        var availableWidth = Math.Max(1, viewportWidth - 2 * sideMargin);
        var availableHeight = Math.Max(1, viewportHeight - topMargin - bottomMargin);
        var scale = Math.Min(availableWidth / spanX, availableHeight / spanY);
        return fitted with { Scale = scale,
            OffsetX = (viewportWidth - spanX * scale) / 2,
            OffsetY = topMargin + (availableHeight - spanY * scale) / 2 };
    }

    internal static SceneViewportProjection CreateEquipmentFocus(IReadOnlyList<SceneViewportGeometry> items, double width, double height, bool oblique)
    {
        var view = CreateEmpty(width, height, oblique, .48 * 180 / Math.PI, .48 * 180 / Math.PI)
            with { IsEquipmentPresentation = true, IsInspectionPresentation = true };
        var points = items.SelectMany(item => item.GetFootprintCorners().SelectMany(p => new[]
        {
            oblique ? view.ProjectOblique(p.X, p.Y, item.BaseElevation) : p,
            oblique ? view.ProjectOblique(p.X, p.Y, item.BaseElevation + item.VerticalHeight) : p
        })).ToArray();
        if (points.Length == 0) return view;
        double minX = points.Min(p => p.X), minY = points.Min(p => p.Y);
        double spanX = points.Max(p => p.X) - minX, spanY = points.Max(p => p.Y) - minY;
        double scale = Math.Min(Math.Max(1, width - 56) / Math.Max(1, spanX), Math.Max(1, height - 70) / Math.Max(1, spanY));
        return view with { MinimumX = minX, MinimumY = minY, Scale = scale,
            OffsetX = (width - spanX * scale) / 2, OffsetY = 32 + (height - 70 - spanY * scale) / 2 };
    }

    internal static SceneViewportProjection CreateEmpty(
        double viewportWidth,
        double viewportHeight,
        bool isObliqueView = false,
        double yawDegrees = DefaultYawDegrees,
        double pitchDegrees = DefaultPitchDegrees) => new(
        0,
        0,
        1,
        viewportWidth / 2,
        viewportHeight / 2,
        isObliqueView, yawDegrees, pitchDegrees);

    internal Point ToScreen(double x, double y, double elevation = 0)
    {
        var point = IsObliqueView ? ProjectOblique(x, y, elevation) : new Point(x, y);
        return new Point(
            OffsetX + ((point.X - MinimumX) * Scale),
            OffsetY + ((point.Y - MinimumY) * Scale));
    }

    internal Point ToWorld(Point point, double referenceElevation = 0)
    {
        var projectedX = MinimumX + ((point.X - OffsetX) / Scale);
        var projectedY = MinimumY + ((point.Y - OffsetY) / Scale);
        if (!IsObliqueView)
        {
            return new Point(projectedX, projectedY);
        }

        if (IsInspectionPresentation)
        {
            var inspectionForward = (projectedY + Math.Cos(Pitch) * referenceElevation) / Math.Sin(Pitch);
            return new Point(Math.Cos(Yaw) * projectedX + Math.Sin(Yaw) * inspectionForward, -Math.Sin(Yaw) * projectedX + Math.Cos(Yaw) * inspectionForward);
        }
        if (IsEquipmentPresentation)
        {
            var depth = (projectedY + .85 * referenceElevation) / .38;
            return new Point(projectedX + .45 * depth, depth);
        }
        if (!CanMapToWorld) throw new InvalidOperationException("The camera is parallel to the editing plane.");
        var right = projectedX / (Math.Sqrt(2) * ObliqueAxisX);
        var forward = (projectedY + ElevationScale * referenceElevation) / GroundScale;
        return new Point(Math.Cos(Yaw) * right + Math.Sin(Yaw) * forward, -Math.Sin(Yaw) * right + Math.Cos(Yaw) * forward);
    }

    // 라이브러리 카드 놓을 자리(spec5:759): 커서 시선이 윗면(그 장치의 X · Y 범위) 안에서 그 높이 평면과 만나면 그 점, 여러 면이면 가장 높은 면, 없으면 바닥(높이 0).
    internal Point ToWorldOnTopFaces(Point screenPoint, IEnumerable<SceneViewportGeometry> topFaces)
    {
        var best = ToWorld(screenPoint);
        if (!IsObliqueView) return best;
        var bestHeight = double.NegativeInfinity;
        foreach (var face in topFaces)
        {
            var height = face.BaseElevation + face.VerticalHeight;
            if (height <= bestHeight || height <= 0) continue;
            var candidate = ToWorld(screenPoint, height);
            if (!face.ContainsFootprintPoint(candidate)) continue;
            best = candidate;
            bestHeight = height;
        }
        return best;
    }

    internal Vector ToWorldDelta(Vector screenDelta)
    {
        var projectedX = screenDelta.X / Scale;
        var projectedY = screenDelta.Y / Scale;
        if (!IsObliqueView)
        {
            return new Vector(projectedX, projectedY);
        }

        if (IsInspectionPresentation)
        {
            var inspectionForward = projectedY / Math.Sin(Pitch);
            return new Vector(Math.Cos(Yaw) * projectedX + Math.Sin(Yaw) * inspectionForward, -Math.Sin(Yaw) * projectedX + Math.Cos(Yaw) * inspectionForward);
        }
        if (IsEquipmentPresentation)
        {
            var depth = projectedY / .38;
            return new Vector(projectedX + .45 * depth, depth);
        }
        if (!CanMapToWorld) throw new InvalidOperationException("The camera is parallel to the editing plane.");
        var right = projectedX / (Math.Sqrt(2) * ObliqueAxisX);
        var forward = projectedY / GroundScale;
        return new Vector(Math.Cos(Yaw) * right + Math.Sin(Yaw) * forward, -Math.Sin(Yaw) * right + Math.Cos(Yaw) * forward);
    }

    // 장치 끌기 이동량은 등각 보기 1 mm, 평면 보기 5 mm 단위로 반올림한다(spec5:632). 격자 스냅은 이 뒤에 적용된다.
    internal static double RoundDragDelta(double delta, bool isTopView)
    {
        var step = isTopView ? 5d : 1d;
        return Math.Round(delta / step, MidpointRounding.AwayFromZero) * step;
    }

    internal SceneViewportProjection ZoomAt(Point anchor, double factor) => this with
    {
        Scale = Scale * factor,
        OffsetX = anchor.X - ((anchor.X - OffsetX) * factor),
        OffsetY = anchor.Y - ((anchor.Y - OffsetY) * factor)
    };

    internal SceneViewportProjection Translate(Vector delta) => this with { OffsetX = OffsetX + delta.X, OffsetY = OffsetY + delta.Y };

    internal SceneViewportProjection OrbitAt(Point pivot, double elevation, Vector delta)
    {
        if (IsEquipmentPresentation || !IsObliqueView || !double.IsFinite(delta.X) || !double.IsFinite(delta.Y)) return this;
        var screenPivot = ToScreen(pivot.X, pivot.Y, elevation);
        var rotated = this with
        {
            YawDegrees = ((YawDegrees + delta.X * 0.35) % 360 + 360) % 360,
            PitchDegrees = Math.Clamp(PitchDegrees - delta.Y * 0.35, -80, 85)
        };
        return rotated.Translate(screenPivot - rotated.ToScreen(pivot.X, pivot.Y, elevation));
    }

    internal double Depth(double x, double y, double elevation) =>
        (Math.Sin(Yaw) * x + Math.Cos(Yaw) * y) * Math.Cos(Pitch) + elevation * Math.Sin(Pitch);

    private static SceneViewportProjection Fit(
        double minimumX,
        double minimumY,
        double maximumX,
        double maximumY,
        double viewportWidth,
        double viewportHeight,
        bool isObliqueView = false,
        double padding = Padding)
    {
        // spec5:811 범위가 비었거나 NaN · ∞이면 기본 범위(3D 장면과 같은 ±100)로 다시 계산한다(장면 먹통 방지).
        if (!double.IsFinite(maximumX - minimumX) || !double.IsFinite(maximumY - minimumY) || minimumX > maximumX || minimumY > maximumY)
            (minimumX, minimumY, maximumX, maximumY) = (-100, -100, 100, 100);
        var worldWidth = Math.Max(1, maximumX - minimumX);
        var worldHeight = Math.Max(1, maximumY - minimumY);
        var availableWidth = Math.Max(1, viewportWidth - (padding * 2));
        var availableHeight = Math.Max(1, viewportHeight - (padding * 2));
        var scale = Math.Min(availableWidth / worldWidth, availableHeight / worldHeight);
        var offsetX = padding + ((availableWidth - (worldWidth * scale)) / 2);
        var offsetY = padding + ((availableHeight - (worldHeight * scale)) / 2);
        return new SceneViewportProjection(minimumX, minimumY, scale, offsetX, offsetY, isObliqueView);
    }

    private Point ProjectOblique(double x, double y, double elevation) => IsInspectionPresentation
        ? new Point(Math.Cos(Yaw) * x - Math.Sin(Yaw) * y,
            Math.Sin(Pitch) * (Math.Sin(Yaw) * x + Math.Cos(Yaw) * y) - Math.Cos(Pitch) * elevation) : IsEquipmentPresentation
        ? new Point(x - .45 * y, .38 * y - .85 * elevation) : new(
        Math.Sqrt(2) * ObliqueAxisX * (Math.Cos(Yaw) * x - Math.Sin(Yaw) * y),
        GroundScale * (Math.Sin(Yaw) * x + Math.Cos(Yaw) * y) - ElevationScale * elevation);
}
