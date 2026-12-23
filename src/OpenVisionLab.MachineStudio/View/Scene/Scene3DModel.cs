using OpenVisionLab.Machine.Extensibility;
using System.Globalization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Scene;

internal enum Scene3DShapeKind
{
    Box,
    Cylinder
}

internal readonly record struct Scene3DColor(float R, float G, float B)
{
    public static Scene3DColor FromRgb(int rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
}

/// <summary>
/// 레이아웃 좌표계의 도형 하나다. 중심은 (X, Y, Elevation), 크기는 (SizeX, SizeY, SizeZ)이고
/// SizeX는 레이아웃 X, SizeY는 레이아웃 Y(깊이), SizeZ는 고도 방향이다. 회전은 레이아웃 X에서 Y 쪽으로 양(+)이다.
/// IsPickOnly는 고르기 · 이름표 범위에만 들어가고 GL에는 그리지 않는 도형이다.
/// </summary>
internal sealed record Scene3DShape(
    string PartId,
    Scene3DShapeKind Kind,
    double X,
    double Y,
    double Elevation,
    double SizeX,
    double SizeY,
    double SizeZ,
    double RotationDegrees,
    Scene3DColor Color,
    bool IsSupport = false,
    bool IsPickOnly = false)
{
    public bool ExcludeFromFit { get; init; }

    /// <summary>
    /// 부품 모델(Scene3DModel.Meshes)이 이 도형 자리를 대신 그린다. GL은 이 도형을 그리지 않고, 고르기 · 범위 · 이름표 · 2D 그리기는 지금처럼 이 도형을 쓴다.
    /// 모델을 읽지 못하면 false로 남아 코드 모델이 그대로 보인다.
    /// </summary>
    public bool IsModelCovered { get; init; }
}

/// <summary>선 하나. Width는 화면 픽셀 굵기다.</summary>
internal sealed record Scene3DLine(double X0, double Y0, double Z0, double X1, double Y1, double Z1, Scene3DColor Color, float Width = 1);

/// <summary>고도 Z에 놓인 반투명 사각 평면(감지 영역 · 투입 · 배출 면). 깊이는 읽되 쓰지 않고 그린다. 회전은 사각형 가운데를 기준으로 한다.</summary>
internal readonly record struct Scene3DVertex(double X, double Y, double Z);

internal sealed record Scene3DQuad(string PartId, double X0, double Y0, double X1, double Y1, double Z, Scene3DColor Color, float Alpha, double RotationDegrees = 0, Scene3DVertex[]? Corners = null);

/// <summary>이름표 상태 글자의 색 구분(글자와 함께 전달한다). On = 켜짐·통과, Fault = 고장·실패, Accent = 동작 중, Muted = 꺼짐·정지.</summary>
internal enum Scene3DStatusTone
{
    Normal,
    Muted,
    On,
    Fault,
    Accent
}

/// <summary>부품 하나의 선택·고르기·이름표 정보. PickRank가 작을수록 먼저 잡힌다(0 센서·카메라·I/O·실린더·작업물·투입·배출, 1 축·회전·컨베이어, 2 프레임·바닥판). IsSelectable은 작성 부품만 true다. Status·Tone은 스냅샷이 있을 때만 채운다. Note는 모양에서 오는 고정 글자(예: 아래에서 위로 보는 카메라)로 이름 뒤 상태 글자 앞에 붙는다.</summary>
internal sealed record Scene3DPart(string Id, string Name, LayoutItemKind Kind, string? UnitId, int PickRank, bool IsSelectable, string? Status = null, Scene3DStatusTone Tone = Scene3DStatusTone.Normal, string? Note = null, bool IsNgExit = false);

internal sealed record Scene3DRejectFlight(string ExitId, double X, double Y, TimeSpan StartTime);
internal sealed record SequenceRejectBinDrawing(MachineSceneViewport.LayoutRenderItem Exit,
    MachineSceneViewport.LayoutRenderItem Bin, string? TableId, bool Behind, Scene3DVertex Label,
    IReadOnlyList<Scene3DShape> Shapes, IReadOnlyList<Scene3DQuad> Interior);

/// <summary>세계 좌표 (X, Y, Z)에 붙는 작은 글자 표지(인덱스 테이블 칸 번호). 부품이 아니라 이름표 맨 뒤 순위로만 놓이고 겹치면 숨는다. Key는 표지마다 유일하다.</summary>
internal sealed record Scene3DMarker(string Key, string PartId, string Text, double X, double Y, double Z);

/// <summary>축 위치 0에서의 캐리지 평면 중심, 윗면 높이와 양의 이동 방향. 위치와 한계는 mm다.</summary>
internal sealed record Scene3DTeachingTravel(string PartId, string AxisId, double Min, double Max, double X, double Y, double Z, double DirectionX, double DirectionY);

/// <summary>깊이 시험 없이 마지막에 겹쳐 그리는 반투명 상자(가려지는 부품 표시용). 중심은 (X, Y, Elevation)이고 회전은 없다.</summary>
internal sealed record Scene3DOverlayBox(string PartId, double X, double Y, double Elevation, double SizeX, double SizeY, double SizeZ, Scene3DColor Color, float Alpha);

/// <summary>
/// 프레임마다 시계로 움직이는 모션(벨트 흐름 · 센서 파동)의 원천 하나. 모델은 스냅샷마다만 다시 만들어 모션 위치는 여기에 정적으로 두고, 움직임은 뷰포트가 그릴 때 입힌다.
/// Conveyor: 켜진 컨베이어 윗면(가운데 (X, Y), 높이 Z, 크기 Width x Height, 회전 가운데 기준, Direction = 흐름 방향 +1/-1). Sensor: 감지 중 센서 감지 영역 가운데 (X, Y), 높이 Z, Width = 파동 기준 반지름.
/// </summary>
internal sealed record Scene3DMotionSource(bool IsConveyor, double X, double Y, double Z, double Width, double Height, double RotationDegrees, double Direction);

/// <summary>로봇 팔 경로가 고정 카메라 기둥과 겹치는 카메라 하나. 머리 중심 (HeadX, HeadY), 기둥 Y, 머리 윗면 높이 · 머리 높이 중심, 겹치지 않는 이동 제안(없으면 null).</summary>
internal sealed record Scene3DArmOverlap(string CameraId, string CameraName, double HeadX, double HeadY, double PostY, double HeadTop, double HeadCenterZ, ArmFix? Fix);

/// <summary>R5I3 치수 이름표 후보 장치 하나(같은 유닛 · 컨베이어 아님 · 장착 안 됨으로 걸러 낸 뒤의 id · 이름 · 세계 X).</summary>
internal readonly record struct SceneDimensionCandidate(string Id, string Name, double X);

/// <summary>고른 장치에서 이웃 장치까지의 ΔX 치수 하나. Millimeters는 반올림한 절댓값이다.</summary>
internal readonly record struct SceneDimensionNeighbor(string Id, string Name, double FromX, double ToX, int Millimeters);

/// <summary>세계 좌표 축 정렬 사각형(그리기 자리 계산 전용).</summary>
internal readonly record struct ScenePlanRect(double MinX, double MinY, double MaxX, double MaxY)
{
    public double CenterX => (MinX + MaxX) / 2;
    public double CenterY => (MinY + MaxY) / 2;
    public bool Contains(double x, double y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

internal readonly record struct Scene3DBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
{
    public double CenterX => (MinX + MaxX) / 2;
    public double CenterY => (MinY + MaxY) / 2;
    public double CenterZ => (MinZ + MaxZ) / 2;
    public double Radius => Math.Max(1d, Math.Sqrt(Square(MaxX - MinX) + Square(MaxY - MinY) + Square(MaxZ - MinZ)) / 2);

    private static double Square(double value) => value * value;
}

/// <summary>
/// 역할: 3D 미리보기가 그릴 도형·선·반투명 평면·겹침 상자·글자 표지·부품 정보의 불변 목록(WPF 컨트롤·GL 타입 없음).
/// 흐름: Scene3DModelBuilder가 만들고 MachineScene3DViewport가 읽어 그린다.
/// 상태: 생성 뒤 바뀌지 않는다. 전체 범위와 부품별 범위(받침이 아닌 도형) · 긴 축 양 끝 기준점(GetLongAxisEnds)은 처음 요청할 때 한 번 계산한다. 광선 고르기(Pick)는 순수 계산이다.
/// 연관 클래스:
/// - Scene3DModelBuilder: 부품과 스냅샷에서 이 모델을 만든다.
/// - MachineScene3DViewport: 이 모델을 OpenGL로 그리고, 광선 고르기와 이름표 자리에 부품 범위를 쓴다.
/// 부품 모델(Meshes)은 그리기에만 쓴다. 고르기 · 범위 · 이름표는 코드 도형(IsModelCovered 포함)으로 정하므로 모델이 있든 없든 같다.
/// </summary>
internal sealed class Scene3DModel(IReadOnlyList<Scene3DShape> shapes, IReadOnlyList<Scene3DLine> lines, IReadOnlyList<Scene3DQuad>? quads = null,
    IReadOnlyList<Scene3DPart>? parts = null, IReadOnlyList<Scene3DOverlayBox>? overlayBoxes = null, IReadOnlyList<Scene3DMarker>? markers = null,
    IReadOnlyList<(double X, double Y, double Z)>? fitPoints = null, IReadOnlyList<Scene3DArmOverlap>? armOverlaps = null,
    IReadOnlyList<Scene3DMotionSource>? motions = null, IReadOnlyList<Scene3DMeshInstance>? meshes = null, Scene3DTeachingTravel? teachingTravel = null)
{
    internal readonly record struct CameraMount(string StageId, double HeadX, double HeadY, double HeadZ,
        double CarriageX, double CarriageY, double CarriageZ);

    internal IReadOnlyDictionary<string, CameraMount>? CameraMounts { get; init; }

    private Scene3DBounds? _bounds;
    private Dictionary<string, Scene3DBounds>? _partBounds;
    private Dictionary<string, Scene3DPart>? _partsById;

    /// <summary>부품의 받침이 아닌 도형 모서리 범위(축 정렬). 도형이 없으면 null이다.</summary>
    public Scene3DBounds? GetPartBounds(string partId)
    {
        _partBounds ??= ComputePartBounds();
        return _partBounds.TryGetValue(partId, out var bounds) ? bounds : null;
    }

    /// <summary>
    /// 긴 부품 이름표의 보조 기준점: 부품에서 가장 긴 받침이 아닌 상자의 긴 축(회전 적용) 양 끝에서 길이/2 - 20 안쪽, 높이는 부품 윗면이다. 도형이 없거나 길이가 40 이하면 빈 목록이다.
    /// </summary>
    public IReadOnlyList<(double X, double Y, double Z)> GetLongAxisEnds(string partId)
    {
        _longAxisEnds ??= ComputeLongAxisEnds();
        return _longAxisEnds.TryGetValue(partId, out var ends) ? ends : [];
    }

    private Dictionary<string, (double X, double Y, double Z)[]>? _longAxisEnds;

    /// <summary>
    /// 받침 도형(카메라 기둥 · 팔, 레일 받침 등) 하나하나의 모서리 범위(축 정렬, 부품 구분 없음). 부품 범위(GetPartBounds)에는 받침이 빠지므로,
    /// 시뮬레이션 선택 이름표가 기둥 · 팔 위에 놓이지 않게 할 때 따로 쓴다(시각 QA S-02). 처음 요청할 때 한 번 계산하고 그 뒤에는 같은 목록을 돌려준다.
    /// </summary>
    public IReadOnlyList<Scene3DBounds> SupportBounds => _supportBounds ??= ComputeSupportBounds();

    private Scene3DBounds[]? _supportBounds;

    private Scene3DBounds[] ComputeSupportBounds()
    {
        var result = new List<Scene3DBounds>();
        foreach (var shape in Shapes)
        {
            if (!shape.IsSupport || shape.IsPickOnly) continue;
            Scene3DBounds? bounds = null;
            foreach (var (x, y, z) in ShapeCorners(shape))
                bounds = bounds is { } b
                    ? new Scene3DBounds(Math.Min(b.MinX, x), Math.Min(b.MinY, y), Math.Min(b.MinZ, z), Math.Max(b.MaxX, x), Math.Max(b.MaxY, y), Math.Max(b.MaxZ, z))
                    : new Scene3DBounds(x, y, z, x, y, z);
            if (bounds is { } found) result.Add(found);
        }

        return result.ToArray();
    }

    private Dictionary<string, (double X, double Y, double Z)[]> ComputeLongAxisEnds()
    {
        var result = new Dictionary<string, (double X, double Y, double Z)[]>(StringComparer.Ordinal);
        var longest = new Dictionary<string, Scene3DShape>(StringComparer.Ordinal);
        foreach (var shape in Shapes)
        {
            if (shape.IsSupport || shape.IsPickOnly) continue;
            if (!longest.TryGetValue(shape.PartId, out var best) || Math.Max(shape.SizeX, shape.SizeY) > Math.Max(best.SizeX, best.SizeY)) longest[shape.PartId] = shape;
        }

        foreach (var (partId, shape) in longest)
        {
            if (GetPartBounds(partId) is not { } bounds) continue;
            var reach = Math.Max(shape.SizeX, shape.SizeY) / 2 - 20;
            if (reach <= 0) continue;
            var radians = (shape.RotationDegrees + (shape.SizeY > shape.SizeX ? 90 : 0)) * Math.PI / 180d;
            double dx = Math.Cos(radians) * reach, dy = Math.Sin(radians) * reach;
            result[partId] = [(shape.X - dx, shape.Y - dy, bounds.MaxZ), (shape.X + dx, shape.Y + dy, bounds.MaxZ)];
        }

        return result;
    }

    private Dictionary<string, Scene3DBounds> ComputePartBounds()
    {
        var result = new Dictionary<string, Scene3DBounds>(StringComparer.Ordinal);
        foreach (var shape in Shapes)
        {
            if (shape.IsSupport) continue;
            foreach (var (x, y, z) in ShapeCorners(shape))
            {
                result[shape.PartId] = result.TryGetValue(shape.PartId, out var bounds)
                    ? new Scene3DBounds(Math.Min(bounds.MinX, x), Math.Min(bounds.MinY, y), Math.Min(bounds.MinZ, z), Math.Max(bounds.MaxX, x), Math.Max(bounds.MaxY, y), Math.Max(bounds.MaxZ, z))
                    : new Scene3DBounds(x, y, z, x, y, z);
            }
        }

        return result;
    }

    /// <summary>
    /// 레이아웃 좌표(X, Y, 고도)의 광선과 모든 도형(원기둥은 상자로 근사, 받침·팔 포함)의 교차를 구해 부품별 가장 가까운 거리 t만 남기고
    /// (PickRank 오름차순, t 오름차순)으로 돌려준다. 선·반투명 면은 대상이 아니다. 방향은 정규화돼 있어야 한다.
    /// </summary>
    public IReadOnlyList<(Scene3DPart Part, double T)> Pick(double originX, double originY, double originZ, double directionX, double directionY, double directionZ)
    {
        _partsById ??= Parts.GroupBy(part => part.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var nearest = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var shape in Shapes)
        {
            if (!_partsById.ContainsKey(shape.PartId)) continue;
            var radians = shape.RotationDegrees * Math.PI / 180d;
            double cosine = Math.Cos(radians), sine = Math.Sin(radians);
            // 월드 → 도형 로컬(회전 반대로).
            double ox = originX - shape.X, oy = originY - shape.Y, oz = originZ - shape.Elevation;
            double lox = ox * cosine + oy * sine, loy = -ox * sine + oy * cosine;
            double ldx = directionX * cosine + directionY * sine, ldy = -directionX * sine + directionY * cosine;
            if (!TrySlab(lox, ldx, shape.SizeX / 2, 0, double.MaxValue, out var near, out var far)
                || !TrySlab(loy, ldy, shape.SizeY / 2, near, far, out near, out far)
                || !TrySlab(oz, directionZ, shape.SizeZ / 2, near, far, out near, out _)) continue;
            if (near < 0) continue;
            if (!nearest.TryGetValue(shape.PartId, out var best) || near < best) nearest[shape.PartId] = near;
        }

        return nearest.Select(pair => (Part: _partsById[pair.Key], T: pair.Value)).OrderBy(hit => hit.Part.PickRank).ThenBy(hit => hit.T).ThenBy(hit => hit.Part.Id, StringComparer.Ordinal).ToArray();
    }

    // 한 축의 슬래브 구간 [-half, half]과 광선의 교차 구간을 현재 [near, far]에 좁힌다. 비면 false.
    private static bool TrySlab(double origin, double direction, double half, double near, double far, out double newNear, out double newFar)
    {
        newNear = near;
        newFar = far;
        if (Math.Abs(direction) < 1e-12) return origin >= -half && origin <= half;
        double t0 = (-half - origin) / direction, t1 = (half - origin) / direction;
        if (t0 > t1) (t0, t1) = (t1, t0);
        newNear = Math.Max(near, t0);
        newFar = Math.Min(far, t1);
        return newNear <= newFar;
    }

    private static IEnumerable<(double X, double Y, double Z)> ShapeCorners(Scene3DShape shape)
    {
        var radians = shape.RotationDegrees * Math.PI / 180d;
        double cosine = Math.Cos(radians), sine = Math.Sin(radians);
        foreach (var signX in new[] { -0.5, 0.5 })
        foreach (var signY in new[] { -0.5, 0.5 })
        foreach (var signZ in new[] { -0.5, 0.5 })
        {
            double localX = signX * shape.SizeX, localY = signY * shape.SizeY;
            var corner = (X: shape.X + localX * cosine - localY * sine, Y: shape.Y + localX * sine + localY * cosine, Z: shape.Elevation + signZ * shape.SizeZ);
            // spec5 811: NaN · ∞ 좌표는 범위 · 맞춤 계산에서 건너뛴다(장면 먹통 방지).
            if (IsFinite(corner)) yield return corner;
        }
    }

    public static Scene3DModel Empty { get; } = new([], []);

    public IReadOnlyList<Scene3DShape> Shapes { get; } = shapes;

    public IReadOnlyList<Scene3DLine> Lines { get; } = lines;

    public IReadOnlyList<Scene3DQuad> Quads { get; } = quads ?? [];

    public IReadOnlyList<Scene3DPart> Parts { get; } = parts ?? [];

    public IReadOnlyList<Scene3DOverlayBox> OverlayBoxes { get; } = overlayBoxes ?? [];

    public IReadOnlyList<Scene3DMarker> Markers { get; } = markers ?? [];

    public IReadOnlyList<Scene3DArmOverlap> ArmOverlaps { get; } = armOverlaps ?? [];

    public IReadOnlyList<Scene3DMotionSource> Motions { get; } = motions ?? [];

    /// <summary>Blender 부품 모델과 코드 세부(롤러 · 끝막이 · 레일 홈 · 모서리) 인스턴스. 그리기 순서대로다.</summary>
    public IReadOnlyList<Scene3DMeshInstance> Meshes { get; } = meshes ?? [];

    public Scene3DTeachingTravel? TeachingTravel { get; } = teachingTravel;

    public Scene3DBounds Bounds => _bounds ??= ComputeBounds();

    /// <summary>모든 도형의 회전된 상자 모서리(레이아웃 X, Y, 고도). 바닥 격자는 포함하지 않는다. 원기둥은 외접 사각형으로 근사한다.</summary>
    public IReadOnlyList<(double X, double Y, double Z)> Corners => _corners ??= ComputeCorners();

    private (double X, double Y, double Z)[]? _corners;

    /// <summary>맞춤에 쓰는 모서리: 유닛 바닥판(MachineFrame 부품)을 뺀 장치 도형만이다. 바닥판은 화면 밖으로 잘려도 되므로 맞춤 범위를 키우지 않는다. 장치 도형이 없으면 모든 모서리다.</summary>
    public IReadOnlyList<(double X, double Y, double Z)> FitCorners => _fitCorners ??= ComputeFitCorners();

    private (double X, double Y, double Z)[]? _fitCorners;

    public IReadOnlyList<(double X, double Y, double Z)> VisibleFitCorners => _visibleFitCorners ??= Shapes
        .Where(shape => !shape.IsPickOnly && !shape.ExcludeFromFit).SelectMany(ShapeCorners).ToArray();

    private (double X, double Y, double Z)[]? _visibleFitCorners;

    private (double X, double Y, double Z)[] ComputeFitCorners()
    {
        var plateIds = Parts.Where(part => part.Kind == LayoutItemKind.MachineFrame).Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
        var corners = new List<(double X, double Y, double Z)>(Shapes.Count * 8);
        foreach (var shape in Shapes) if (!shape.ExcludeFromFit && !plateIds.Contains(shape.PartId)) corners.AddRange(ShapeCorners(shape));
        // R5R6: 축에 단 카메라 기둥 꼭대기 점(축 시작 · 끝, 이름표 여유 포함)도 맞춤 범위에 넣는다.
        if (corners.Count > 0) corners.AddRange((fitPoints ?? []).Where(IsFinite));
        return corners.Count > 0 ? corners.ToArray() : Corners.ToArray();
    }

    private (double X, double Y, double Z)[] ComputeCorners()
    {
        var corners = new List<(double X, double Y, double Z)>(Shapes.Count * 8);
        foreach (var shape in Shapes) corners.AddRange(ShapeCorners(shape));
        return corners.ToArray();
    }

    private Scene3DBounds ComputeBounds()
    {
        if (Shapes.Count == 0) return new Scene3DBounds(-100, -100, 0, 100, 100, 100);
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var (x, y, z) in Corners)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }

        // 유한한 점이 하나도 없거나(min > max) 반지름이 유한하지 않을 만큼 큰 좌표면 기본 범위로 다시 계산한다(spec5 811).
        var bounds = new Scene3DBounds(minX, minY, minZ, maxX, maxY, maxZ);
        return minX > maxX || !double.IsFinite(bounds.Radius) ? new Scene3DBounds(-100, -100, 0, 100, 100, 100) : bounds;
    }

    private static bool IsFinite((double X, double Y, double Z) point) => double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
}

/// <summary>
/// 장면 상태 글자(축 위치 · 실린더 · 컨베이어 · 로봇 · 제품 판정 · 이송 소유). 3D 뷰 이름표(Scene3DModelBuilder)와 2D 기울인 · 평면 뷰 배지(MachineSceneViewport)가 같은 낱말을 쓴다.
/// 한국어 화면에는 영어 상태 약어(IDLE · RETRACTED · PEND 등)를 쓰지 않는다(시각 QA S-03 · S-05, 2026-12-05). 영어 화면 글자는 예전과 같다(직선 축만 " mm"가 붙는다).
/// 신호 값 ON/OFF는 스텝 카드 · 장치 목록과 같은 낱말이라 이 클래스가 바꾸지 않는다.
/// </summary>
internal static class SceneStatusText
{
    /// <summary>축 상태 낱말(Equipment.State.*: 대기 · 이동 중 · 정지 · 알람 · 제한). 카탈로그에 없으면 영어 대문자다.</summary>
    public static string AxisState(OpenVisionLab.Machine.Simulation.Axis.AxisState state) => Equipment(state.ToString());

    /// <summary>축 이름표 · 배지 "0 mm 대기" · "90° 대기". 위치는 정수로 반올림한다.</summary>
    public static string Axis(double position, OpenVisionLab.Machine.Simulation.Axis.AxisState state, bool rotary) =>
        rotary ? $"{position:F0}° {AxisState(state)}" : $"{position:F0} mm {AxisState(state)}";

    /// <summary>실린더 상태 낱말(후진 완료 · 전진 중 · 전진 완료 · 후진 중 · 고장).</summary>
    public static string Cylinder(PneumaticCylinderState state) => Equipment(state.ToString());

    /// <summary>컨베이어 구동 글자. compact가 아니면(평면 큰 배지) 영어 글자만 긴 꼴("RUN FORWARD" · "STOPPED")이다.</summary>
    public static string Conveyor(bool running, ConveyorDirection direction, bool compact = true) =>
        !running ? compact ? T("Scene.Status.ConveyorStopped", "정지", "STOP") : T("Equipment.State.Stopped", "정지", "STOPPED")
        : direction == ConveyorDirection.Forward
            ? compact ? T("Scene.Status.ConveyorForward", "정방향 구동", "RUN >") : T("Scene.Status.ConveyorForwardLong", "정방향 구동", "RUN FORWARD")
            : compact ? T("Scene.Status.ConveyorReverse", "역방향 구동", "RUN <") : T("Scene.Status.ConveyorReverseLong", "역방향 구동", "RUN REVERSE");

    public static string RobotMoving(string target) => string.Format(CultureInfo.CurrentCulture, T("Scene.Status.RobotMoving", "이동 중 → {0}", "MOVING → {0}"), target);

    public static string RobotHolding() => T("Scene.Status.RobotHolding", "파지 중", "HOLD");

    public static string RobotIdle() => Equipment("Idle");

    public static string MaterialPosition(MaterialPositionSnapshot position)
    {
        var state = OpenVisionLanguageService.T("Scene.Material.State." + position.State);
        var detail = position.Kind switch
        {
            MaterialSlotKind.Magazine when position.Remaining == 0 => string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Scene.Material.RemainingCount"), position.Remaining, position.Capacity),
            MaterialSlotKind.Magazine => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.Material.MagazineCount"),
                position.Remaining, position.Capacity, position.AxisPosition),
            MaterialSlotKind.Tray => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(position.IsExit ? "Scene.Material.TrayOccupied" : "Scene.Material.TrayRemaining"),
                position.IsExit ? position.Occupants.Count(id => id is not null) : position.Remaining, position.Capacity, position.Row, position.Column),
            _ => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.Material.OccupiedCount"), position.Occupants.Count(id => id is not null), position.Capacity)
        };
        return state + " · " + detail;
    }

    /// <summary>제품 판정 글자: 판정 전 · OK · NG · 건너뜀(영어 PEND · PASS · FAIL · SKIP).</summary>
    public static string Inspection(WorkpieceInspectionState state) => state switch
    {
        WorkpieceInspectionState.Passed => T("Scene.Status.ProductPassed", "OK", "PASS"),
        WorkpieceInspectionState.Failed => T("Scene.Status.ProductFailed", "NG", "FAIL"),
        WorkpieceInspectionState.Skipped => T("Scene.Status.ProductSkipped", "건너뜀", "SKIP"),
        _ => T("Scene.Status.ProductPending", "판정 전", "PEND")
    };

    /// <summary>웨이퍼 이송 소유 글자: 출발 자리 · 핸들러 · 도착 자리 · 인터록 고장(영어 SOURCE · HANDLER · DEST · FAULT).</summary>
    public static string Transfer(WaferHandlerOwnershipState state) => state switch
    {
        WaferHandlerOwnershipState.Source => T("Scene.Status.TransferSource", "출발 자리", "SOURCE"),
        WaferHandlerOwnershipState.Handler => T("Scene.Status.TransferHandler", "핸들러", "HANDLER"),
        WaferHandlerOwnershipState.Destination => T("Scene.Status.TransferDestination", "도착 자리", "DEST"),
        _ => T("Scene.Status.TransferFault", "인터록 고장", "FAULT")
    };

    private static string Equipment(string state) => T("Equipment.State." + state, state.ToUpperInvariant(), state.ToUpperInvariant());

    private static string T(string key, string korean, string english) => OpenVisionLanguageService.T(key, korean, english);
}

/// <summary>
/// 역할: 종류와 상태별 도형 색 묶음(WPF 타입 없음).
/// 흐름: MachineScene3DViewport가 테마 리소스(기존 사선 뷰와 같은 브러시 키)에서 읽어 만들고 Scene3DModelBuilder에 넘긴다.
/// 상태: 생성 뒤 바뀌지 않는다. 기본값은 브러시를 찾지 못했을 때 쓰는 색이다.
/// 연관 클래스:
/// - MachineScene3DViewport: 테마에서 팔레트를 만든다.
/// - Scene3DModelBuilder: 도형 색을 정할 때 읽는다.
/// </summary>
internal sealed record Scene3DPalette(
    Scene3DColor Frame,
    Scene3DColor FrameSupport,
    Scene3DColor Axis,
    Scene3DColor Cylinder,
    Scene3DColor Sensor,
    Scene3DColor DigitalIo,
    Scene3DColor Camera,
    Scene3DColor ConveyorBase,
    Scene3DColor ConveyorRoller,
    Scene3DColor Workpiece,
    Scene3DColor Neutral,
    Scene3DColor On,
    Scene3DColor Fault)
{
    public Scene3DColor? Background { get; init; }
    public Scene3DColor Floor { get; init; } = Scene3DColor.FromRgb(0xE3EAF1);
    public Scene3DColor FloorGrid { get; init; } = Scene3DColor.FromRgb(0xCEDAE5);

    public static Scene3DPalette Default { get; } = new(
        Scene3DColor.FromRgb(0xE3EAF1), Scene3DColor.FromRgb(0x7A8B97), Scene3DColor.FromRgb(0x6DC5D6), Scene3DColor.FromRgb(0x70D9C5),
        Scene3DColor.FromRgb(0xF0C76F), Scene3DColor.FromRgb(0xE4AA9D), Scene3DColor.FromRgb(0x92A4ED), Scene3DColor.FromRgb(0xA9BECD),
        Scene3DColor.FromRgb(0xD9E3EA), Scene3DColor.FromRgb(0x82808E), Scene3DColor.FromRgb(0x7F9FAE), Scene3DColor.FromRgb(0x5BD68A), Scene3DColor.FromRgb(0xE05A5A));
}

/// <summary>
/// 역할: 부품 목록, 유닛 받침대, 스냅샷, 축·장치 정의를 장비 모양(유닛 바닥판, 종류별 상자·선·반투명 면)의 3D 모델로 바꾼다.
/// 흐름: 기존 사선 뷰와 같은 정렬·받침대 필터 → MachineSceneViewport.CreateRenderItems(자리·크기·높이·상태 병합) → 장비 작업 공간 그리기 경로의 치수 규칙(GetEquipmentSceneGeometry·EquipmentCameraX)으로 유닛 바닥판과 부품 종류별 도형·선·면.
/// 상태: 없음(정적 변환). 입력→도형 규칙은 MachineSceneViewport의 internal 정적 메서드를 호출하고, DrawEquipmentLayout 안의 mm 상수와 사선 배지 상태 글자 규칙만 여기에 복사해 둔다. 부품별 상태 글자(Status·Tone)는 스냅샷이 있을 때만 채운다.
/// 발자국(p2g): 실린더 · 카메라 머리 · 투입 · 배출 · NG 배출 상자의 X·Y는 render item의 작성 크기(X, Y, Width, Height, 회전)이고 높이 z만 mm 규칙이다. 실린더는 평면 · 사선과 같은 로컬 틀(미는 쪽 = 로컬 +x)이다.
/// 카메라 머리 크기(p2l): 가로 · 세로 = min(36, 작성 W × 35/52) × min(36, 작성 H × 35/67), 각 최소 12(사선 머리 비율 + 장비 경로 ±18 상한). 3D 센서 · 라인스캔도 같은 규칙이고 높이 34는 그대로다.
/// 스키마 1.20 필드(카메라 보는 방향·렌즈 높이, 프리셋 모양, 장착 높이)는 필드가 있을 때만 모양을 바꾸고 없으면 이전 모습이다. 렌즈 높이는 장치 설치 높이(MountPosition.Z)이고 머리 윗면이 아니다.
/// I/O 점 블록(p2f): DigitalIo 부품의 장치가 IoBlock이면 ChannelIds 순서의 점 값(스냅샷 Signals)으로 프리셋별 모양과 켜짐 색을 그린다. 채널 1개 바인딩은 이전 모습이다.
/// 로봇(P2h): 받침 · 기둥(고르기 · 윤곽 기준)과 팔꿈치 링크 2개 · 손목 · 그리퍼(받침 도형)를 그린다. 손끝은 스냅샷 Robots의 TCP(없으면 첫 티칭 점)이고, 그리퍼는 멈춰 닫히면 면 + 10까지 내려가며 잡은 제품은 그 아랫면에 윗면이 닿게 올린다. 티칭 점마다 점선 원과 이름 표지를 둔다.
/// 장착 해석(P2i): 카메라 머리 · 시야 자리, 축 장착 브래킷 캐리지, 리니어 스테이지 레일 · 캐리지(스테이지 회전 방향, 쌓인 스테이지는 부모를 따라감), 장착 작업물 X/Y는 LayoutMountResolver(촬영 입력 해석과 같은 함수)로 구한다. 회전 0 · 장착 없음이면 이전 모습이다.
/// 인덱스 테이블(p2f): IndexTable 장치가 묶인 RotaryStage는 받침 · 원판 · 허브 · 칸 경계 · 자리(nest, 축 각도만큼 회전) · 칸 글자 표지를 그리고, 원판 위 제품은 윗면(80)에 얹는다. 장치가 없으면 이전 모습이다.
/// 문형 스테이지와 제품 이름(p2m): 리니어 스테이지 레일 발자국(L + 60, 폭 28)이 컨베이어 발자국과 겹치면 레일 z 140~166 · 캐리지 166~190에 양 끝 기둥 ±10(z 0~140)을 세우고, 쌓인 스테이지 · 장착 작업물 · 축 장착 카메라 브래킷이 그 높이를 따른다(그리기만). 유닛 제품 이름표 글자는 InstanceId의 마지막 '/' 뒤 조각만 쓴다.
/// 연관 클래스:
/// - MachineSceneViewport: 입력→도형 규칙(CreateRenderItems, CreateUnitWorkpieceVisuals, GetEquipmentSceneGeometry, EquipmentCameraX)의 소유자.
/// - Scene3DModel: 변환 결과.
/// </summary>
internal static class Scene3DModelBuilder
{
    private const string ManualSamplePrefix = "__manual-sample-";
    private const double GridSpacing = 100;
    // 스펙 R5ZU1: 곧은 팔의 판정 허용 오차(mm)와 반 굵기(두 토막 팔 굵기 8 mm).
    private const double ArmOffsetTolerance = 0.5;
    private const double ArmHalfThickness = 4;
    // 스펙 R5N3: 연결 안 된 투입 위치의 점선 길이 · 간격(mm).
    private const double UnconnectedDashLength = 14;
    private const double UnconnectedDashGap = 10;
    // 스펙 R6C5: 컨베이어 뒤 푸셔 받침의 벨트 위 반투명 불투명도(40 %).
    private const float PusherSupportOverlayAlpha = 0.4f;
    private const int ExitLabelMaxLength = 14;
    // 스펙 R5P2: 축 장착 카메라 오프셋 범위(mm). LayoutComponentEditorViewModel 검사와 같은 값, 한쪽만 바꾸지 말 것.
    private const double CameraOffsetMin = -1000;
    private const double CameraOffsetMax = 1000;
    private static readonly Scene3DColor CameraOffsetWarning = Scene3DColor.FromRgb(0xD9534F);
    // 스펙 R5R6: 기둥 꼭대기 위 이름표 여유(mm).
    private const double CameraFitLabelMargin = 60;
    // 스펙 R5ZU8: 푸셔 미는 길 화살표 머리 길이 · 반폭 · 높이, 박스와 X 차이 허용(mm).
    private const double PushArrowHead = 12;
    private const double PushArrowHeadHalf = 6;
    private const double PushArrowHeight = 100;
    private const double PushArrowXTolerance = 40;
    // 스펙 R6C5: 화살표 글자를 화살표 옆으로 비키는 거리(mm).
    private const double PushLabelSideOffset = 50;
    // 스펙 R495 ⑥ · 시안 CAD 보조 표시: 치수선은 컨베이어 가운데 Y − 78 줄, 5 mm 미만이면 생략, 이웃 이름은 10자까지(넘으면 id). 끝 눈금 반길이(mm)는 시안에 없는 값이다.
    private const double DimensionLineOffset = 78;
    private const double DimensionMinimum = 5;
    private const int DimensionNameMaxLength = 10;
    private const double DimensionTickHalf = 6;
    private static readonly Scene3DColor DimensionColor = Scene3DColor.FromRgb(0x3B5B7A);
    // 스펙 R495 ⑨ · R5I7: 푸셔 선택 글자는 몸체 옆(오른쪽 → 왼쪽 → 위) 빈 자리에 둔다. 몸체에서 떨어뜨리는 거리 · 높이(mm)는 시안에 없는 값이다.
    private const double PusherLabelGap = 24;
    private const double PusherLabelHeight = 112;
    public const string PusherSelectionMarkerSuffix = ":push-selected";
    public const string PusherDirectionMarkerSuffix = ":push-direction";
    // 스펙 R5R5 (2): 흡착 패드 로봇 팔 끝의 막대 높이 · 패드 반폭 · 두께(mm).
    private const double VacuumRodLength = 24;
    private const double VacuumPadHalf = 14;
    private const double VacuumPadThickness = 4;
    private const double GridMargin = 50;
    private static readonly Scene3DColor GridColor = Scene3DColor.FromRgb(0xC3CCD8);
    // 독립 미리보기의 기존 시야선 혼합색. 주 장면 테마는 Palette.Background로 명시한다.
    private static readonly Scene3DColor Background = new(0.961f, 0.973f, 0.984f);
    private static readonly Scene3DColor PlateGridColor = Scene3DColor.FromRgb(0x8E9AAA);
    private static readonly Scene3DColor Support = Scene3DColor.FromRgb(0x7A8B97);
    private static readonly Scene3DColor CylinderPole = Scene3DColor.FromRgb(0x94AABD);
    private static readonly Scene3DColor CameraBracket = Scene3DColor.FromRgb(0xA6BACB);

    // shortcut: VP:1968-2025 DrawEquipmentLayout 상수 복사본(mm, 1 LU = 1 mm). 공용 표로 나오면 그것을 읽는다.
    private static Scene3DColor Rgb(int rgb) => Scene3DColor.FromRgb(rgb);

    public static Scene3DModel Build(IEnumerable<LayoutItem>? items, IEnumerable<LayoutItem>? referenceUnitFrames, SimulationSnapshot? snapshot, Scene3DPalette? palette = null,
        IEnumerable<VirtualAxisDefinition>? axes = null, IEnumerable<DeviceDefinition>? devices = null, string? selectedId = null, IEnumerable<MachineUnitDefinition>? units = null,
        bool viewerDetails = false, bool showRegions = true, int? productRunNumber = null, bool isDesignMode = false) =>
        BuildWithTransferSources(items, referenceUnitFrames, snapshot, null, palette, axes, devices, selectedId, units, viewerDetails, showRegions, productRunNumber, isDesignMode);

    // productRunNumber: 제품 이름표 번호 R〈실행 번호〉-WP〈순번〉의 실행 번호(MainViewModel.SceneProductRunNumber). null이면 "WP001"만 쓴다.
    internal static Scene3DModel BuildWithTransferSources(IEnumerable<LayoutItem>? items, IEnumerable<LayoutItem>? referenceUnitFrames, SimulationSnapshot? snapshot,
        IEnumerable<LayoutItem>? transferSources, Scene3DPalette? palette = null, IEnumerable<VirtualAxisDefinition>? axes = null,
        IEnumerable<DeviceDefinition>? devices = null, string? selectedId = null, IEnumerable<MachineUnitDefinition>? units = null,
        bool viewerDetails = false, bool showRegions = true, int? productRunNumber = null, bool isDesignMode = false)
    {
        palette ??= Scene3DPalette.Default;
        var authored = (items ?? []).Where(item => item.Component is not null)
            .OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
        // 기존 개요 화면(IsFollowEnabled)처럼 부품이 없는 유닛의 받침대는 그리지 않는다.
        var frames = (referenceUnitFrames ?? []).Where(frame => authored.Any(item => item.UnitId == frame.UnitId));
        var geometry = MachineSceneViewport.CreateRenderItems(frames.Concat(authored).ToArray(), snapshot, isDesignMode: false);
        // 편집 중 실행 스냅샷이 남아 있어도 배치한 장치의 기준 위치는 현재 편집값이다. 축·실린더·감지 상태는 유지한다.
        if (isDesignMode && snapshot is not null)
        {
            for (int index = 0; index < geometry.Length; index++)
            {
                var part = geometry[index];
                var item = part.Item;
                if (item.Kind is LayoutItemKind.Conveyor or LayoutItemKind.DigitalSensor or LayoutItemKind.Camera
                    or LayoutItemKind.PneumaticCylinder or LayoutItemKind.DigitalIo
                    && (part.X != item.CurrentX || part.Y != item.CurrentY))
                    geometry[index] = part with { X = item.CurrentX, Y = item.CurrentY };
            }
        }
        var sceneUnits = units?.ToArray() ?? [];
        var all = geometry.Concat(MachineSceneViewport.CreateUnitWorkpieceVisuals(geometry, snapshot, isDesignMode, useRejectChuteHeight: viewerDetails, units: sceneUnits)).ToArray();
        if (snapshot is not null && geometry.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.Workpiece) is { } workpieceModel)
            all = AddManualSampleVisuals(all, workpieceModel, snapshot);

        var context = new BuildContext(authored, axes?.ToArray() ?? [], devices?.ToArray() ?? [], snapshot, palette, all, all.Where(item => item.Item.Kind == LayoutItemKind.Conveyor).ToArray(), selectedId, viewerDetails, showRegions, productRunNumber,
            Scene3DPartModelLibrary.OverrideFolder is null ? null : PreviewFixtures(sceneUnits, geometry));
        // GL 장면만 부품 모델을 놓는다. 2D 뷰가 쓰는 BuildViewerDetails · BuildSequenceRejectBins는 코드 도형 그대로다.
        var emit = new Emitter { AllowMeshes = Scene3DPartModelLibrary.Enabled };
        var parts = new List<Scene3DPart>();
        var authoredIds = authored.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        AddUnitPlates(emit, parts, all, context);
        foreach (var item in all)
        {
            var (status, tone) = GetStatus(item, context);
            var part = new Scene3DPart(item.Item.Id, GetPartLabel(item, context), item.Item.Kind, item.Item.UnitId, GetPickRank(item.Item.Kind), authoredIds.Contains(item.Item.Id), status, tone, GetNote(item, context), item.Item.Component?.MaterialRoute == "NG");
            parts.Add(part);
            if (item.Item.Kind == LayoutItemKind.MachineFrame) continue;
            // 장비 경로처럼 스냅샷이 작업물 없음으로 알리면 그리지 않는다.
            if (item.Item.Kind == LayoutItemKind.Workpiece && snapshot?.LayoutComponents.FirstOrDefault(component => component.Id == item.Item.Id)?.IsWorkpiecePresent == false) continue;
            AddPart(emit, item, context);
        }

        AddUnitTransfers(emit, sceneUnits, all, transferSources, snapshot);
        AddNeighborDimensions(emit, context);
        // [보기 설정] → 촬영·감지 범위 표시를 끄면 카메라 시야를 그리지 않는다. 센서 감지 영역은 AddPart가 같은 값(ShowRegions)으로 거른다.
        if (showRegions) AddCameraViews(emit, all, context);
        foreach (var item in all.Where(item => item.Item.Kind == LayoutItemKind.Camera)) AddCameraFitPoints(emit, item, context);
        return new Scene3DModel(emit.Shapes, context.ViewerDetails ? emit.Lines : CreateFloorGrid(emit.Shapes, emit.Lines), emit.Quads, parts,
            emit.Overlays, emit.Markers, emit.FitPoints, emit.ArmOverlaps, emit.Motions, emit.Meshes, emit.TeachingTravel)
        {
            CameraMounts = emit.CameraMounts
        };
    }

    private static MachineSceneViewport.LayoutRenderItem[] AddManualSampleVisuals(MachineSceneViewport.LayoutRenderItem[] all,
        MachineSceneViewport.LayoutRenderItem model, SimulationSnapshot snapshot)
    {
        List<MachineSceneViewport.LayoutRenderItem>? samples = null;
        HashSet<string>? instances = null;
        foreach (var sample in snapshot.LayoutComponents)
        {
            if (sample.Kind != LayoutComponentKind.Workpiece || !sample.Id.StartsWith(ManualSamplePrefix, StringComparison.Ordinal)
                || sample.IsWorkpiecePresent != true || string.IsNullOrWhiteSpace(sample.WorkpieceInstanceId)) continue;
            if (all.Any(item => item.Item.Id == sample.Id || item.Item.Kind == LayoutItemKind.Workpiece && ProductInstanceId(item, snapshot) == sample.WorkpieceInstanceId)
                || !(instances ??= new HashSet<string>(StringComparer.Ordinal)).Add(sample.WorkpieceInstanceId)) continue;

            var body = new LayoutComponentDefinition
            {
                Id = sample.Id, Name = sample.Name, UnitId = model.Item.UnitId, Kind = LayoutComponentKind.Workpiece,
                Transform = new Transform2D { X = sample.X, Y = sample.Y, RotationDegrees = sample.RotationDegrees },
                Size = new Size2D { Width = sample.Width, Height = sample.Height },
                VerticalEnvelope = new LayoutVerticalEnvelope { BaseElevation = 0, Height = model.VerticalHeight }
            };
            var visual = MachineSceneViewport.CreateRenderItems([new LayoutItem(body, 1, false)], null, false)[0];
            (samples ??= []).Add(visual with { InspectionState = sample.InspectionState, TransferOwnershipState = sample.TransferOwnershipState });
        }

        return samples is null ? all : [.. all, .. samples];
    }

    private static string GetPartLabel(MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        if (item.Item.Component is { Kind: LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition } position)
        {
            string name = string.IsNullOrWhiteSpace(position.Name) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : position.Name;
            if (AppliedMaterialCarrier(item, context)?.Item.Component is { } carrier)
                return string.Format(OpenVisionLanguageService.T("Scene.MaterialPositionCarrier"), name,
                    string.IsNullOrWhiteSpace(carrier.Name) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : carrier.Name);
            if (position.Kind == LayoutComponentKind.FeedPosition) return name;
            if ((MaterialFlowRuntimeProviders.IsAvailable && position.MaterialSlots is not null) || position.MaterialRoute == "NG") return item.Item.CurrentName;
            bool common = position.MaterialRoute is "COMMON" or "auto";
            var deviceName = (MachineSceneViewport.EquipmentDevice(item, context.Devices)?.Name ?? item.Item.Name)?.Trim();
            if (string.IsNullOrEmpty(deviceName) || deviceName.Length > ExitLabelMaxLength)
                return OpenVisionLanguageService.T(common ? "RunHistory.ExitCommon" : "Scene.View3DExitOk");
            return common ? string.Format(OpenVisionLanguageService.T("Scene.View3DExitCommonName"), deviceName) : deviceName;
        }
        return item.Item.Kind == LayoutItemKind.Workpiece ? ShortenProductName(item.Item.Id, item.Item.Name, context.ProductRunNumber) : item.Item.Name;
    }

    private static MachineSceneViewport.LayoutRenderItem? AppliedMaterialCarrier(MachineSceneViewport.LayoutRenderItem item, BuildContext context) =>
        item.Item.Component?.MaterialConveyorId is { } id
            ? context.All.FirstOrDefault(part => part.Item.Id == id && part.Item.Component is { } carrier
                && LayoutComponentAuthoringService.IsMaterialCarrier(carrier, item.Item.UnitId, context.Devices)) : null;

    // 유닛 재료 흐름 제품 이름 "{작업물 이름} · {InstanceId}"에서 InstanceId는 제품 번호로 줄인다(실행 GUID가 붙은 긴 id가 장면을 가로지르지 않게, p2m 1). 그리기만 바꾼다.
    // 경로 키 끝이 "/WP001"이면 유닛 자리 카드와 같은 제품 번호 규칙(R〈실행 번호〉-WP〈순번〉, 실행 번호를 모르면 "WP001", 시각 QA S-03), 그 밖에는 마지막 '/' 뒤 조각이다.
    internal static string ShortenProductName(string id, string name, int? runNumber = null)
    {
        var split = id.StartsWith("__unit-piece-", StringComparison.Ordinal) ? name.LastIndexOf(" · ", StringComparison.Ordinal) : -1;
        var slash = name.LastIndexOf('/');
        if (slash <= split || slash >= name.Length - 1) return name;
        var instanceId = split >= 0 ? name[(split + 3)..] : name;
        var number = OpenVisionLab.MachineStudio.ViewModel.EquipmentUnitSlotItem.ProductNumber(instanceId, runNumber);
        return split >= 0 ? OpenVisionLab.MachineStudio.ViewModel.ScreenNames.WorkpieceName(name[..split])
            + " · " + (number != instanceId ? number : name[(slash + 1)..]) : number;
    }

    // 컨베이어 아래에서 위로 보는 카메라는 머리가 가려지므로 이름표에 고정 글자를 붙인다.
    private static string? GetNote(MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        if (item.Item.Kind == LayoutItemKind.Workpiece && context.Snapshot is { } snapshot && ProductInstanceId(item, snapshot) is { } instanceId)
        {
            if (snapshot.Robots.FirstOrDefault(robot => robot.HeldInstanceId == instanceId) is { } holder)
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.Material.HeldBy"),
                    OpenVisionLab.MachineStudio.ViewModel.ScreenNames.Device(context.Devices, holder.DeviceId));
            foreach (var position in snapshot.MaterialPositions)
                if (position.Cells.FirstOrDefault(candidate => candidate.InstanceId == instanceId) is { } cell)
                    return position.Kind == MaterialSlotKind.Tray
                        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.Material.Cell"), position.Name, cell.Row, cell.Column)
                        : position.Name;
            var handoff = snapshot.MaterialHandoffs.LastOrDefault(candidate => candidate.InstanceId == instanceId && candidate.Action == "Picked");
            if (handoff is not null && snapshot.MaterialPositions.FirstOrDefault(position => position.Id == handoff.PositionId) is { } source)
                return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.Material.ReceivedFrom"), source.Name);
        }
        return item.Item.Kind == LayoutItemKind.Camera && MachineSceneViewport.EquipmentDevice(item, context.Devices)?.Camera?.Geometry?.View == CameraViewDirection.Bottom
            ? OpenVisionLanguageService.T("Scene.View3DBottomCameraNote", "▲ 아래에서 위", "▲ Looking up") : null;
    }

    private static string? ProductInstanceId(MachineSceneViewport.LayoutRenderItem item, SimulationSnapshot snapshot) =>
        snapshot.LayoutComponents.FirstOrDefault(body => body.Id == item.Item.Id)?.WorkpieceInstanceId
        ?? snapshot.UnitMaterialSlots.FirstOrDefault(slot => "__unit-piece-" + slot.UnitId == item.Item.Id)?.InstanceId;

    // R495 ⑥ · R5I3 · R5M1 · R5N3: 고른 장치의 앞뒤 이웃까지의 ΔX 치수선과 이름표. 고르지 않으면(R330~R339 ⑤), 고른 장치가 이웃 후보가 아니면(컨베이어 · 회전 테이블 · 장착된 장치),
    // 같은 유닛에 컨베이어가 없으면(자는 컨베이어를 따라 재는 자) 그리지 않는다.
    // shortcut: 치수선 Y는 컨베이어 가운데 Y − 78을 그대로 쓰고 컨베이어 회전은 보지 않는다. 회전한 컨베이어에서 어긋나면 그때 넓힌다.
    private static void AddNeighborDimensions(Emitter emit, BuildContext context)
    {
        if (context.SelectedId is not { } selectedId) return;
        var authoredIds = context.Authored.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var selected = context.All.FirstOrDefault(part => part.Item.Id == selectedId);
        if (selected is null || !authoredIds.Contains(selectedId)) return;
        var belt = context.Conveyors.FirstOrDefault(part => part.Item.UnitId == selected.Item.UnitId);
        if (belt is null) return;
        var candidates = context.All
            .Where(part => part.Item.UnitId == selected.Item.UnitId && authoredIds.Contains(part.Item.Id)
                && part.Item.Kind is not (LayoutItemKind.Conveyor or LayoutItemKind.RotaryStage or LayoutItemKind.MachineFrame or LayoutItemKind.Workpiece)
                && string.IsNullOrEmpty(part.Item.Component?.MountedOnComponentId))
            .Select(part => new SceneDimensionCandidate(part.Item.Id, part.Item.Name, part.X)).ToArray();
        var y = belt.Y - DimensionLineOffset;
        var z = DimensionLineOffset < belt.Height / 2 ? 81.5 : 1.5;
        emit.Begin(selectedId);
        foreach (var dimension in GetNeighborDimensions(candidates, selectedId))
        {
            emit.Segment(dimension.FromX, y, dimension.ToX, y, z, DimensionColor);
            foreach (var x in new[] { dimension.FromX, dimension.ToX }) emit.Segment(x, y - DimensionTickHalf, x, y + DimensionTickHalf, z, DimensionColor);
            emit.Markers.Add(new Scene3DMarker($"{selectedId}:dimension-{dimension.Id}", selectedId, FormatDimensionLabel(dimension), (dimension.FromX + dimension.ToX) / 2, y, z));
        }
    }

    /// <summary>X순으로 놓은 후보 중 고른 장치의 앞뒤 이웃까지 ΔX(5 mm 미만은 생략). 고른 장치가 후보에 없으면 빈 목록이다. 같은 X는 id 순이다.</summary>
    internal static IReadOnlyList<SceneDimensionNeighbor> GetNeighborDimensions(IReadOnlyList<SceneDimensionCandidate> candidates, string selectedId)
    {
        var ordered = candidates.OrderBy(candidate => candidate.X).ThenBy(candidate => candidate.Id, StringComparer.Ordinal).ToArray();
        var index = Array.FindIndex(ordered, candidate => candidate.Id == selectedId);
        if (index < 0) return [];
        var result = new List<SceneDimensionNeighbor>();
        foreach (var neighborIndex in new[] { index - 1, index + 1 })
        {
            if (neighborIndex < 0 || neighborIndex >= ordered.Length) continue;
            double distance = Math.Abs(ordered[neighborIndex].X - ordered[index].X);
            if (distance < DimensionMinimum) continue;
            result.Add(new SceneDimensionNeighbor(ordered[neighborIndex].Id, ordered[neighborIndex].Name, ordered[index].X, ordered[neighborIndex].X, (int)Math.Round(distance)));
        }

        return result;
    }

    /// <summary>치수 이름표 글자 "〈상대 장치 이름〉까지 ΔX N mm". 이름이 10자를 넘으면 앞 9자 + "…"로 줄이고, 이름이 비었을 때만 id를 쓴다.</summary>
    internal static string FormatDimensionLabel(SceneDimensionNeighbor neighbor)
    {
        // 역할 실습 R1(웨이퍼, 2026-12-06): 11자 이름("프리얼라이너 진공 척")이 부품 id("cylinder-1")로 바뀌어 보였다. 내부 키 대신 줄인 이름을 쓴다.
        var name = neighbor.Name?.Trim();
        if (string.IsNullOrEmpty(name)) name = neighbor.Id;
        else if (name.Length > DimensionNameMaxLength) name = name[..(DimensionNameMaxLength - 1)].TrimEnd() + "…";
        return string.Format(OpenVisionLanguageService.T("Scene.DimensionToNeighbor", "{0}까지 ΔX {1} mm", "ΔX {1} mm to {0}"), name, neighbor.Millimeters.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>R495 ⑨ 푸셔 선택 글자 "밀어내는 방향 {방향} · 전진 거리 {n} mm". 방향은 푸셔 회전에서 읽는다(0° = +X, 90° = +Y, LayoutMountResolver · AddPusherGuides와 같은 규칙).</summary>
    internal static string FormatPusherSelectionLabel(double rotationDegrees, double stroke) =>
        string.Format(OpenVisionLanguageService.T("Scene.PusherSelectionLabel", "밀어내는 방향 {0} · 전진 거리 {1} mm", "Push direction {0} · stroke {1} mm"),
            GetPushDirectionName(rotationDegrees), stroke.ToString("0.##", CultureInfo.InvariantCulture));

    /// <summary>회전(도)이 축 방향 1° 안이면 "+X" · "+Y" · "−X" · "−Y", 아니면 각도(예 "45°")다.</summary>
    internal static string GetPushDirectionName(double rotationDegrees)
    {
        var angle = (rotationDegrees % 360 + 360) % 360;
        string[] names = ["+X", "+Y", "−X", "−Y"];
        for (var quarter = 0; quarter < 4; quarter++)
            if (Math.Abs(angle - quarter * 90) < 1 || Math.Abs(angle - quarter * 90 - 360) < 1) return names[quarter];
        return angle.ToString("0.#", CultureInfo.InvariantCulture) + "°";
    }

    /// <summary>푸셔 선택 글자의 세계 기준점. 푸셔 몸체 오른쪽 → 왼쪽 → 위(−Y 쪽) 순으로 컨베이어 밖인 첫 자리이고, 모두 컨베이어 안이면 위다.</summary>
    internal static (double X, double Y, double Z) GetPusherLabelAnchor(ScenePlanRect body, IReadOnlyList<ScenePlanRect> belts)
    {
        (double X, double Y)[] candidates = [(body.MaxX + PusherLabelGap, body.CenterY), (body.MinX - PusherLabelGap, body.CenterY), (body.CenterX, body.MinY - PusherLabelGap)];
        foreach (var (x, y) in candidates)
            if (!belts.Any(belt => belt.Contains(x, y))) return (x, y, PusherLabelHeight);
        return (candidates[2].X, candidates[2].Y, PusherLabelHeight);
    }

    /// <summary>고른 장치에 따라 켜지는 표지(치수 이름표 · 푸셔 선택 글자)인지. 이름표 보기를 꺼도 고른 동안은 보인다.</summary>
    internal static bool IsSelectionMarkerKey(string key) =>
        key.Contains(":dimension-", StringComparison.Ordinal) || key.EndsWith(PusherSelectionMarkerSuffix, StringComparison.Ordinal);

    // 푸셔 선택 글자(R495 ⑨): 몸체 전체(몸통 뒤쪽 끝 ~ 전진 끝 판 앞면, 깊이)를 세계 좌표 사각형으로 만들어 컨베이어 사각형과 비교한다. 같은 유닛 컨베이어만 본다. 회전한 컨베이어도 세계 경계 사각형으로 본다.
    private static void AddPusherSelectionLabel(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, double left, double fullFront, double stroke)
    {
        if (context.SelectedId != item.Item.Id) return;
        var body = WorldBounds(item.X, item.Y, left - item.X, fullFront - item.X, item.Height / 2, item.RotationDegrees);
        var belts = context.Conveyors.Where(belt => belt.Item.UnitId == item.Item.UnitId)
            .Select(belt => WorldBounds(belt.X, belt.Y, -belt.Width / 2, belt.Width / 2, belt.Height / 2, belt.RotationDegrees)).ToArray();
        var (x, y, z) = GetPusherLabelAnchor(body, belts);
        emit.Markers.Add(new Scene3DMarker(item.Item.Id + PusherSelectionMarkerSuffix, item.Item.Id, FormatPusherSelectionLabel(item.RotationDegrees, stroke), x, y, z));
    }

    // 중심 (centerX, centerY) 기준 로컬 x 범위 [localMin, localMax] · y 반폭 halfDepth인 사각형을 rotation도 돌려 세계 축 정렬 경계로 만든다.
    private static ScenePlanRect WorldBounds(double centerX, double centerY, double localMin, double localMax, double halfDepth, double rotationDegrees)
    {
        var radians = rotationDegrees * Math.PI / 180d;
        double cosine = Math.Cos(radians), sine = Math.Sin(radians);
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (lx, ly) in new[] { (localMin, -halfDepth), (localMin, halfDepth), (localMax, -halfDepth), (localMax, halfDepth) })
        {
            double x = centerX + lx * cosine - ly * sine, y = centerY + lx * sine + ly * cosine;
            (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
        }

        return new ScenePlanRect(minX, minY, maxX, maxY);
    }

    private sealed record BuildContext(LayoutItem[] Authored, VirtualAxisDefinition[] Axes, DeviceDefinition[] Devices, SimulationSnapshot? Snapshot, Scene3DPalette Palette,
        MachineSceneViewport.LayoutRenderItem[] All, MachineSceneViewport.LayoutRenderItem[] Conveyors, string? SelectedId, bool ViewerDetails, bool ShowRegions = true, int? ProductRunNumber = null,
        Dictionary<string, FixturePreview>? Fixtures = null);

    private sealed record FixturePreview(string Key, MachineSceneViewport.LayoutRenderItem? Stage);

    private static Dictionary<string, FixturePreview> PreviewFixtures(MachineUnitDefinition[] units, MachineSceneViewport.LayoutRenderItem[] geometry)
    {
        var previews = new Dictionary<string, FixturePreview>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            if (Scene3DPartModelLibrary.FixedJigKey(unit) is not { } key || Scene3DPartModelLibrary.Get(key) is null) continue;
            var stage = string.IsNullOrEmpty(unit.FixedJigAxisId) ? null : geometry.FirstOrDefault(part =>
                part.Item.UnitId == unit.Id && part.Item.Kind == LayoutItemKind.LinearStage && part.Item.BehaviorBindingId == unit.FixedJigAxisId);
            previews[unit.Id] = new FixturePreview(key, stage);
        }
        return previews;
    }

    private static int GetPickRank(LayoutItemKind kind) => kind switch
    {
        LayoutItemKind.MachineFrame => 2,
        LayoutItemKind.LinearStage or LayoutItemKind.RotaryStage or LayoutItemKind.Conveyor or LayoutItemKind.Robot => 1,
        _ => 0
    };

    // shortcut: VP DrawObliqueRuntimeStatus와 같은 상태 규칙이고, 글자는 SceneStatusText가 두 뷰에 같은 낱말로 만든다. 스냅샷이 없으면 상태 글자도 없다.
    private static (string? Status, Scene3DStatusTone Tone) GetStatus(MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        var snapshot = context.Snapshot;
        if (snapshot is null) return (null, Scene3DStatusTone.Normal);
        switch (item.Item.Kind)
        {
            case LayoutItemKind.FeedPosition:
            case LayoutItemKind.ExitPosition:
                var position = snapshot.MaterialPositions.FirstOrDefault(candidate => candidate.Id == item.Item.Id);
                return position is null ? (null, Scene3DStatusTone.Normal)
                    : (SceneStatusText.MaterialPosition(position), position.State is "Empty" or "Exhausted" ? Scene3DStatusTone.Muted : Scene3DStatusTone.Normal);
            case LayoutItemKind.LinearStage:
            case LayoutItemKind.RotaryStage:
                var axis = snapshot.Axes.FirstOrDefault(candidate => string.Equals(candidate.Id, item.Item.BehaviorBindingId, StringComparison.Ordinal));
                if (axis is null) return (null, Scene3DStatusTone.Normal);
                return (SceneStatusText.Axis(axis.Position, axis.State, item.Item.Kind == LayoutItemKind.RotaryStage), Scene3DStatusTone.Normal);
            case LayoutItemKind.DigitalIo when GetIoPoints(item, MachineSceneViewport.EquipmentDevice(item, context.Devices), context) is { Count: > 0 } points:
                // I/O 점 블록: 켜진 점 이름을 " · "로 잇고 3개를 넘으면 "+n"을 붙인다.
                var on = points.Where(point => point.IsOn).ToArray();
                return on.Length == 0 ? ("OFF", Scene3DStatusTone.Muted) : ("ON " + string.Join(" · ", on.Take(3).Select(point => point.ShortName)) + (on.Length > 3 ? $" +{on.Length - 3}" : string.Empty), Scene3DStatusTone.On);
            case LayoutItemKind.DigitalIo:
            case LayoutItemKind.DigitalSensor:
                return item.IsDetected == true ? ("ON", Scene3DStatusTone.On) : ("OFF", Scene3DStatusTone.Muted);
            case LayoutItemKind.PneumaticCylinder:
                var cylinder = item.CylinderState ?? PneumaticCylinderState.Retracted;
                return (SceneStatusText.Cylinder(cylinder), cylinder == PneumaticCylinderState.Fault ? Scene3DStatusTone.Fault : cylinder == PneumaticCylinderState.Extended ? Scene3DStatusTone.On : Scene3DStatusTone.Normal);
            case LayoutItemKind.Robot:
                var robot = FindRobotSnapshot(item, context);
                if (robot is null) return (null, Scene3DStatusTone.Normal);
                // 목표는 티칭 점 이름으로 보인다(점 ID는 내부 키). 이름이 없으면 ID 그대로다.
                var targetName = MachineSceneViewport.EquipmentDevice(item, context.Devices)?.Robot?.Points?.FirstOrDefault(point => point.Id == robot.TargetPointId) is { } targetPoint ? OpenVisionLab.MachineStudio.ViewModel.ScreenNames.RobotPoint(targetPoint) : null;
                return robot.IsMoving ? (SceneStatusText.RobotMoving(string.IsNullOrWhiteSpace(targetName) ? robot.TargetPointId ?? string.Empty : targetName), Scene3DStatusTone.Accent)
                    : robot.HeldInstanceId is not null ? (SceneStatusText.RobotHolding(), Scene3DStatusTone.On) : (SceneStatusText.RobotIdle(), Scene3DStatusTone.Muted);
            case LayoutItemKind.Conveyor:
                if (item.ConveyorRunning != true) return (SceneStatusText.Conveyor(false, ConveyorDirection.Forward), Scene3DStatusTone.Muted);
                return (SceneStatusText.Conveyor(true, item.ConveyorDirection ?? ConveyorDirection.Forward), Scene3DStatusTone.Accent);
            case LayoutItemKind.Workpiece:
                var inspection = item.InspectionState ?? WorkpieceInspectionState.Pending;
                var inspectionText = SceneStatusText.Inspection(inspection);
                var transfer = item.TransferOwnershipState is { } ownership ? SceneStatusText.Transfer(ownership) : null;
                var faulted = inspection == WorkpieceInspectionState.Failed || item.TransferOwnershipState == WaferHandlerOwnershipState.InterlockFault;
                return (transfer is null ? inspectionText : $"{transfer} · {inspectionText}", faulted ? Scene3DStatusTone.Fault : inspection == WorkpieceInspectionState.Passed ? Scene3DStatusTone.On : Scene3DStatusTone.Normal);
            default:
                return (null, Scene3DStatusTone.Normal);
        }
    }

    private static MachineSceneViewport.LayoutRenderItem? FindConveyorAt(BuildContext context, double x, double y)
    {
        foreach (var conveyor in context.Conveyors)
        {
            var radians = -conveyor.RotationDegrees * Math.PI / 180d;
            double dx = x - conveyor.X, dy = y - conveyor.Y;
            var localX = dx * Math.Cos(radians) - dy * Math.Sin(radians);
            var localY = dx * Math.Sin(radians) + dy * Math.Cos(radians);
            if (Math.Abs(localX) <= conveyor.Width / 2 && Math.Abs(localY) <= conveyor.Height / 2) return conveyor;
        }

        return null;
    }

    private static bool IsInsideConveyor(BuildContext context, double x, double y) => FindConveyorAt(context, x, y) is not null;

    // 유닛별 바닥판(VP:1937-1950): 프레임·작업물이 아닌 부품의 장비 발자국 ±50, 부품이 없으면 프레임 발자국(여백 없음). 두께 3, 100 간격 격자선.
    private static void AddUnitPlates(Emitter emit, List<Scene3DPart> parts, MachineSceneViewport.LayoutRenderItem[] all, BuildContext context)
    {
        foreach (var unit in all.Where(item => item.Item.Kind != LayoutItemKind.Workpiece).GroupBy(item => item.Item.UnitId))
        {
            var body = unit.Where(item => item.Item.Kind != LayoutItemKind.MachineFrame).ToArray();
            var margin = body.Length > 0 ? 50d : 0d;
            var corners = (body.Length > 0 ? body : unit.ToArray()).SelectMany(item => GetGeometry(item, context).GetFootprintCorners()).ToArray();
            if (corners.Length == 0) continue;
            var left = corners.Min(point => point.X) - margin;
            var right = corners.Max(point => point.X) + margin;
            var back = corners.Min(point => point.Y) - margin;
            var front = corners.Max(point => point.Y) + margin;
            var authoredFrame = context.Authored.FirstOrDefault(frame => frame.Kind == LayoutItemKind.MachineFrame && frame.UnitId == unit.Key);
            var plateId = authoredFrame?.Id ?? "__unit-plate-" + unit.Key;
            // 바닥판 이름표 글자는 유닛 이름이다(VP:1955처럼 기본 받침대 이름의 " 받침대"는 뗀다).
            var unitFrame = unit.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.MachineFrame)?.Item;
            var unitName = unitFrame is null ? unit.Key ?? string.Empty
                : unitFrame.Id.StartsWith("__unit-base-", StringComparison.Ordinal) && unitFrame.Name.EndsWith(" 받침대", StringComparison.Ordinal) ? unitFrame.Name[..^4] : unitFrame.Name;
            if (authoredFrame is null) parts.Add(new Scene3DPart(plateId, unitName, LayoutItemKind.MachineFrame, unit.Key, 2, false));
            emit.Begin(plateId);
            emit.Box(left, back, right, front, -3, 0, context.ViewerDetails ? context.Palette.Floor : context.Palette.Neutral);
            AddPlateDetails(emit, left, back, right, front, context.ViewerDetails ? context.Palette.Floor : context.Palette.Neutral);
            var grid = context.ViewerDetails ? context.Palette.FloorGrid : PlateGridColor;
            for (var x = Math.Ceiling(left / 100) * 100; x <= right; x += 100) emit.Segment(x, back, x, front, 0.3, grid, context.ViewerDetails ? 0.6f : 1);
            for (var y = Math.Ceiling(back / 100) * 100; y <= front; y += 100) emit.Segment(left, y, right, y, 0.3, grid, context.ViewerDetails ? 0.6f : 1);
        }
    }

    // R6C12 / R5ZU4·ZU7 유닛 이송 띠(시안 feedFrom): 앞 유닛 배출 위치(NG 아닌 것 먼저, 없으면 NG, 그것도 없으면 컨베이어 끝) → 이 유닛 투입 위치(없으면 컨베이어 시작).
    // 양쪽 점이 다 있어야 그린다. 폭 9 mm · 높이 4~8 mm 띠 위에 폭 2 mm 선, 가운데 높이 18 mm에 글자. 부품 id는 장면 선택 대상이 아니다.
    // shortcut: 컨베이어 끝 · 시작은 유닛의 첫 컨베이어 회전 방향의 X ± Width/2이고 컨베이어 진행 방향(역방향)은 보지 않는다, 시안 점선은 실선으로 그린다.
    private static void AddUnitTransfers(Emitter emit, MachineUnitDefinition[] units, MachineSceneViewport.LayoutRenderItem[] all,
        IEnumerable<LayoutItem>? transferSources, SimulationSnapshot? snapshot)
    {
        static (double X, double Y)? ConveyorPoint(MachineSceneViewport.LayoutRenderItem[] all, string unitId, int side)
        {
            if (all.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.Conveyor && item.Item.UnitId == unitId) is not { } belt) return null;
            var radians = belt.RotationDegrees * Math.PI / 180d;
            return (belt.X + side * Math.Cos(radians) * belt.Width / 2, belt.Y + side * Math.Sin(radians) * belt.Width / 2);
        }

        static (double X, double Y)? Outlet(MachineSceneViewport.LayoutRenderItem[] geometry, string unitId)
        {
            var exits = geometry.Where(item => item.Item.Kind == LayoutItemKind.ExitPosition && item.Item.UnitId == unitId).ToArray();
            var exit = exits.FirstOrDefault(item => item.Item.Component?.MaterialRoute != "NG") ?? exits.FirstOrDefault();
            return exit is null ? ConveyorPoint(geometry, unitId, 1) : (exit.X, exit.Y);
        }

        foreach (var unit in units)
        {
            if (string.IsNullOrEmpty(unit.ReceiveFromUnitId) || units.FirstOrDefault(other => other.Id == unit.ReceiveFromUnitId) is not { } previous) continue;
            var feed = all.FirstOrDefault(item => item.Item.Kind == LayoutItemKind.FeedPosition && item.Item.UnitId == unit.Id);
            var to = feed is null ? ConveyorPoint(all, unit.Id, -1) : (feed.X, feed.Y);
            if (to is not { } b) continue;
            var from = Outlet(all, previous.Id);
            bool scopedTransfer = from is null && transferSources is not null;
            if (scopedTransfer)
            {
                var upstream = transferSources!.Where(item => item.UnitId == previous.Id && item.Component is not null
                    && item.Kind is LayoutItemKind.ExitPosition or LayoutItemKind.Conveyor)
                    .OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
                from = Outlet(MachineSceneViewport.CreateRenderItems(upstream, snapshot, isDesignMode: false), previous.Id);
            }

            if (from is not { } a) continue;
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy), centerX = (a.X + b.X) / 2, centerY = (a.Y + b.Y) / 2;
            if (length < 1e-9) continue;
            var id = "__unit-transfer-" + unit.Id;
            emit.Begin(id, centerX, centerY, Math.Atan2(dy, dx) * 180d / Math.PI);
            emit.Box(centerX - length / 2, centerY - 4.5, centerX + length / 2, centerY + 4.5, 4, 8, Rgb(0xBCD3E3), excludeFromFit: scopedTransfer);
            emit.Segment(centerX - length / 2, centerY, centerX + length / 2, centerY, 8.5, Rgb(0x3F7FA6), 2);
            var name = string.IsNullOrEmpty(unit.Name) ? unit.Id : unit.Name;
            emit.Markers.Add(new Scene3DMarker(id + ":unit-transfer", id, string.Format(OpenVisionLanguageService.T("Scene.View3DUnitTransfer", "▶ 유닛 이송 (앞 유닛 → {0})", "▶ Unit transfer (previous unit → {0})"), name), centerX, centerY, 18));
        }
    }

    private static SceneViewportGeometry GetGeometry(MachineSceneViewport.LayoutRenderItem item, BuildContext context) =>
        MachineSceneViewport.GetEquipmentSceneGeometry(item, context.Axes, context.Devices, () => context.Authored, context.Snapshot);

    // 렌즈 높이(바닥 기준 mm): 장치 설치 높이 > 명시 봉투 위 - 34 > 126. 설치 높이는 머리 윗면이 아니라 렌즈 높이다(p2e C1).
    private static double GetLensHeight(MachineSceneViewport.LayoutRenderItem item, DeviceDefinition? device) =>
        device is { } mounted && mounted.MountPosition.Z > 0 ? mounted.MountPosition.Z : !item.IsVerticalEnvelopeEstimated ? item.BaseElevation + item.VerticalHeight - 34 : 126;

    // 시안 r5s32Dir: 측면 카메라가 보는 방향(X, Y). 위·아래·없음은 (0, 0).
    private static (double X, double Y) GetViewDirection(CameraViewDirection view) => view switch
    {
        CameraViewDirection.Front => (0, 1),
        CameraViewDirection.Back => (0, -1),
        CameraViewDirection.Left => (-1, 0),
        CameraViewDirection.Right => (1, 0),
        _ => (0, 0)
    };

    // 머리에서 렌즈 쪽 끝 가운데(렌즈 경통 끝). 시선 선이 여기서 시야 모서리로 간다.
    private static (double X, double Y, double Z) GetLensPoint(CameraViewDirection view, double x, double y, double lens, double halfW, double halfD)
    {
        var (dx, dy) = GetViewDirection(view);
        return view switch
        {
            CameraViewDirection.Top => (x, y, lens - 6),
            CameraViewDirection.Bottom => (x, y, lens + 6),
            _ => (x + dx * (halfW + 10), y + dy * (halfD + 10), Math.Max(lens, 50))
        };
    }

    // 장착 부모(MountedOnComponentId, p2e C2): 같은 배치의 LinearStage이거나 RotaryStage일 때만 인정하고, 부모 윗면 높이를 함께 돌려준다. 아니면 null(지금 모습).
    // 부모 리니어 스테이지가 문형(컨베이어 위로 올림)이면 캐리지 윗면도 그만큼 올라간다. depth는 장착 순환 데이터의 무한 재귀를 막는다.
    private static (MachineSceneViewport.LayoutRenderItem Parent, double Top)? GetMountParent(MachineSceneViewport.LayoutRenderItem item, BuildContext context, int depth = 0)
    {
        var parentId = item.Item.Component?.MountedOnComponentId;
        if (string.IsNullOrEmpty(parentId) || parentId == item.Item.Id) return null;
        var parent = context.All.FirstOrDefault(part => part.Item.Id == parentId);
        return parent?.Item.Kind switch
        {
            LayoutItemKind.LinearStage => (parent, (depth < 8 ? GetStageLift(parent, context, depth + 1) : 0) + 50d),
            LayoutItemKind.RotaryStage => (parent, parent.BaseElevation + parent.VerticalHeight),
            _ => null
        };
    }

    private const double GantryLift = 140;

    // 리니어 스테이지 레일의 바닥 높이: 부모 스테이지가 있으면 부모 캐리지 윗면 + 3, 없으면 레일 발자국이 컨베이어 발자국과 겹칠 때 문형 높이 140, 아니면 0(p2m 3, 그리기만 — 엔진 · 촬영 자리는 X/Y만 쓴다).
    private const double CarriageTop = 52;

    private static double GetStageLift(MachineSceneViewport.LayoutRenderItem stage, BuildContext context, int depth = 0)
    {
        if (GetMountParent(stage, context, depth) is { } mounted) return mounted.Top + 3;
        var definition = stage.Item.Component!;
        var length = (MachineSceneViewport.EquipmentAxis(stage, context.Axes)?.SoftLimitMax ?? stage.Width) + 60;
        var direction = LayoutMountResolver.StageDirection(definition.Transform.RotationDegrees);
        double originX = definition.Transform.X, originY = definition.Transform.Y;
        (double X, double Y) Corner(double along, double across) => (originX + direction.X * along - direction.Y * across, originY + direction.Y * along + direction.X * across);
        var rail = new[] { Corner(0, -14), Corner(length, -14), Corner(length, 14), Corner(0, 14) };
        foreach (var conveyor in context.Conveyors)
        {
            var belt = GetGeometry(conveyor, context).GetFootprintCorners().Select(point => (point.X, point.Y)).ToArray();
            if (FootprintsOverlap(rail, belt)) return GantryLift;
        }

        return 0;
    }

    // 볼록 사각형 둘의 겹침(분리축 검사). 닿기만 하면 겹침이 아니다.
    private static bool FootprintsOverlap((double X, double Y)[] first, (double X, double Y)[] second)
    {
        foreach (var polygon in new[] { first, second })
        {
            for (var index = 0; index < polygon.Length; index++)
            {
                var next = polygon[(index + 1) % polygon.Length];
                double axisX = polygon[index].Y - next.Y, axisY = next.X - polygon[index].X;
                var (firstMin, firstMax) = Project(first, axisX, axisY);
                var (secondMin, secondMax) = Project(second, axisX, axisY);
                if (firstMax <= secondMin + 1e-9 || secondMax <= firstMin + 1e-9) return false;
            }
        }

        return true;

        static (double Min, double Max) Project((double X, double Y)[] points, double axisX, double axisY)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var (x, y) in points)
            {
                var value = x * axisX + y * axisY;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }

            return (min, max);
        }
    }

    // 장착 해석(라인 B U4b): 촬영 입력 해석과 같은 LayoutMountResolver를 쓴다. Authored는 Component가 있는 부품만 담는다.
    private static LayoutComponentDefinition[] GetComponents(BuildContext context) => context.Authored.Select(item => item.Component!).ToArray();

    private static Func<string, double?> GetAxisPositions(BuildContext context) => LayoutMountResolver.AxisPositions(context.Axes, context.Snapshot?.Axes ?? []);

    // 장착 부모가 있는 부품(작업물)의 이동량 = 월드 X/Y - 작성 X/Y. 작성 부품이 아니거나 장착 부모가 없으면 0.
    private static (double X, double Y) GetMountShift(MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        if (string.IsNullOrEmpty(item.Item.Component?.MountedOnComponentId) || !context.Authored.Any(part => part.Id == item.Item.Id)) return (0, 0);
        var world = LayoutMountResolver.ResolveWorldPosition(GetComponents(context), GetAxisPositions(context), item.Item.Id);
        return (world.X - item.Item.Component.Transform.X, world.Y - item.Item.Component.Transform.Y);
    }

    private readonly record struct CameraPlacement(double X, double FieldY, double HeadY, LayoutComponentDefinition? Stage, double StageX, double StageY);

    // 카메라 자리: 시야 가운데 (X, Y)는 ResolveCameraPosition 그대로이고, 걸린 스테이지가 있으면 머리 Y도 스테이지의 Y 이동만큼 따라간다(회전 0 · 쌓임 없음이면 부품 Y 그대로).
    private static CameraPlacement GetCameraPlacement(MachineSceneViewport.LayoutRenderItem item, VirtualCameraDefinition? camera, BuildContext context, Func<string, double?>? axisPositionOverride = null)
    {
        if (camera is null || item.Item.Component is not { } part) return new(item.X, 0, item.Y, null, 0, 0);
        var components = GetComponents(context);
        var axisPosition = axisPositionOverride ?? GetAxisPositions(context);
        var field = LayoutMountResolver.ResolveCameraPosition(components, axisPosition, part, camera, item.X);
        // 걸린 스테이지는 ResolveCameraPosition과 같은 규칙: 장착 부모(리니어)가 먼저, 없으면 카메라 축에 묶인 리니어 스테이지.
        var axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
        var stage = part.MountedOnComponentId is { } parentId
            ? components.FirstOrDefault(component => component.Id == parentId && component.Kind == LayoutComponentKind.LinearStage)
            : axisId is not null && axisPosition(axisId) is not null ? components.FirstOrDefault(component => component.Kind == LayoutComponentKind.LinearStage && component.BehaviorBindingId == axisId) : null;
        if (stage is null) return new(field.X, field.Y, item.Y, null, 0, 0);
        var world = LayoutMountResolver.ResolveWorldPosition(components, axisPosition, stage.Id);
        return new(field.X, field.Y, item.Y + (world.Y - stage.Transform.Y), stage, world.X, world.Y);
    }

    // 투입·배출 표식의 Y 범위와 고도(p2g). 발자국은 작성 크기이고, 중심이 컨베이어 발자국 안이면 컨베이어 윗면 위에서 컨베이어 폭 안으로 자른다.
    // 발자국 밖이어도 MaterialConveyorId가 가리키는 컨베이어가 장면에 있으면 윗면(80)에 얹고 자르지 않는다(T4-2). 연결이 없으면 바닥이다(R5N3).
    private static (double Back, double Front, double Base) GetMarkerSpan(MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        double back = item.Y - item.Height / 2, front = item.Y + item.Height / 2;
        var carrier = AppliedMaterialCarrier(item, context);
        if (carrier?.Item.Kind == LayoutItemKind.RotaryStage) return (back, front, 80);
        if (carrier?.Item.Kind == LayoutItemKind.LinearStage) return (back, front, GetStageLift(carrier, context) + 50);
        if (FindConveyorAt(context, item.X, item.Y) is not { } belt)
            return (back, front, carrier?.Item.Kind == LayoutItemKind.Conveyor ? 80 : 0);
        // 회전한 컨베이어나 표식은 Y 범위가 세계 Y와 달라 자르지 않는다.
        if (belt.RotationDegrees == 0 && item.RotationDegrees == 0) (back, front) = (Math.Max(back, belt.Y - belt.Height / 2), Math.Min(front, belt.Y + belt.Height / 2));
        return (back, front, 80);
    }

    // 장비 경로(DrawEquipmentLayout)의 부품별 모양. 높이 추정 부품과 작업물은 바닥 중심이 컨베이어 발자국 안이면 컨베이어 윗면(80)에 얹는다.
    private static void AddPart(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        var palette = context.Palette;
        var g = GetGeometry(item, context);
        double x0 = g.X - g.Width / 2, x1 = g.X + g.Width / 2, y0 = g.Y - g.Height / 2, y1 = g.Y + g.Height / 2;
        var device = MachineSceneViewport.EquipmentDevice(item, context.Devices);
        var detected = item.IsDetected == true;
        var preset = item.Item.Component?.Preset;
        switch (item.Item.Kind)
        {
            case LayoutItemKind.Conveyor:
                // 컨베이어만 회전을 몸체 중심 기준으로 적용한다.
                emit.Begin(item.Item.Id, item.X, item.Y, item.RotationDegrees);
                var legs = new[] { x0 + Math.Min(30, g.Width / 8), x1 - Math.Min(42, g.Width / 7) };
                foreach (var x in legs) emit.Box(x, y0 + 12, x + 12, y1 - 12, 0, 60, Rgb(0x7A8B97));
                // 길이가 바뀌는 몸체는 코드 세부로 그린다(양 끝 드럼 · 끝막이 · 옆 프레임 · 받침 · 롤러). 벨트 상자 · 롤러 상자는 고르기 · 범위에만 남는다.
                emit.Covering = AddConveyorDetails(emit, x0, x1, y0, y1, legs, preset);
                emit.Box(x0, y0, x1, y1, 60, 80, Rgb(0xA9BECD));
                // 프리셋 conv-roller는 벨트선 대신 롤러 막대 24 mm 간격, conv-timing은 벨트선 간격 12(p2e C3).
                if (preset == "conv-roller") for (var x = x0 + 12; x < x1; x += 24) emit.Box(x - 4, y0 + 3, x + 4, y1 - 3, 78, 82, Rgb(0xD9E3EA));
                else for (var x = x0; x < x1; x += preset == "conv-timing" ? 12 : 40) emit.Segment(x, y0 + 5, x, y1 - 5, 80.5, Rgb(0xD9E3EA));
                emit.Covering = false;
                // 켜진 컨베이어는 윗면 위로 흐름 화살표 오버레이를 그리도록 모션 원천만 남긴다(움직임은 뷰포트가 시계로 입힌다).
                if (item.ConveyorRunning == true) emit.Motion(true, g.X, g.Y, 81, g.Width, g.Height, (item.ConveyorDirection ?? ConveyorDirection.Forward) == ConveyorDirection.Forward ? 1 : -1);
                break;
            case LayoutItemKind.LinearStage:
                var axis = MachineSceneViewport.EquipmentAxis(item, context.Axes);
                var stageDefinition = item.Item.Component!;
                double originX = stageDefinition.Transform.X, originY = stageDefinition.Transform.Y;
                // 레일은 작성 자리에서 스테이지 방향(0° = +X)으로, 캐리지는 ResolveWorldPosition(부모 스테이지 이동 포함)에서 같은 방향으로 놓는다. 레일 로컬 틀(방향 = +x)로 옮겨 그려 임의 각도에서도 같은 모양이다.
                var direction = LayoutMountResolver.StageDirection(stageDefinition.Transform.RotationDegrees);
                var axisPositions = GetAxisPositions(context);
                var carriage = LayoutMountResolver.ResolveWorldPosition(GetComponents(context), axisPositions, stageDefinition.Id);
                double offsetX = carriage.X - originX, offsetY = carriage.Y - originY;
                double along = offsetX * direction.X + offsetY * direction.Y, across = offsetY * direction.X - offsetX * direction.Y;
                // 부모 스테이지(XY 스테이지, p2e C2)가 있으면 부모 윗면에서 3 mm 띄워 올리고 부모 캐리지와 연결판으로 잇는다.
                var parentStage = GetMountParent(item, context);
                var lift = GetStageLift(item, context);
                if (item.Item.Id == context.SelectedId && axis is { Kind: AxisKind.Linear, Unit: "mm" })
                {
                    double min = axis.SoftLimitMin ?? 0, max = axis.SoftLimitMax ?? 300;
                    if (double.IsFinite(min) && double.IsFinite(max) && min < max)
                    {
                        var zeroCenterOffset = 30 - (axisPositions(axis.Id) ?? 0);
                        emit.TeachingTravel = new Scene3DTeachingTravel(item.Item.Id, axis.Id, min, max,
                            carriage.X + zeroCenterOffset * direction.X, carriage.Y + zeroCenterOffset * direction.Y,
                            lift + CarriageTop, direction.X, direction.Y);
                    }
                }
                if (parentStage is { } parentInfo)
                {
                    if (parentInfo.Parent.Item.Kind == LayoutItemKind.LinearStage)
                    {
                        var parentDefinition = parentInfo.Parent.Item.Component!;
                        var parentCarriage = LayoutMountResolver.ResolveWorldPosition(GetComponents(context), GetAxisPositions(context), parentDefinition.Id);
                        emit.Begin(item.Item.Id, parentCarriage.X, parentCarriage.Y, parentDefinition.Transform.RotationDegrees);
                        emit.Box(parentCarriage.X, parentCarriage.Y - 18, parentCarriage.X + 60, parentCarriage.Y + 18, parentInfo.Top, lift, Support, support: true);
                    }
                    else
                    {
                        emit.Begin(item.Item.Id);
                        var parentCarriageX = parentInfo.Parent.X - 30;
                        emit.Box(parentCarriageX, parentInfo.Parent.Y - 18, parentCarriageX + 60, parentInfo.Parent.Y + 18, parentInfo.Top, lift, Support, support: true);
                    }
                }

                emit.Begin(item.Item.Id, originX, originY, stageDefinition.Transform.RotationDegrees);
                emit.Box(originX, originY - 14, originX + (axis?.SoftLimitMax ?? item.Width) + 60, originY + 14, lift, lift + 26, Rgb(context.ViewerDetails ? 0xAFC2D2 : 0x3F566A));
                if (context.ViewerDetails)
                    foreach (var railY in new[] { originY - 10, originY + 7 })
                        emit.Box(originX + 4, railY, originX + (axis?.SoftLimitMax ?? item.Width) + 56, railY + 3, lift + 26, lift + 28, Rgb(0x7D91A3), support: true);
                emit.Box(originX + along, originY + across - 18, originX + along + 60, originY + across + 18, lift + 26, lift + 50, palette.Axis);
                AddStageDetails(emit, originX, originY, (axis?.SoftLimitMax ?? item.Width) + 60, lift, context.ViewerDetails, originX + along, originY + across, palette);
                // 문형(컨베이어와 겹쳐 140 올라간 부모 없는 스테이지): 레일 양 끝 아래에 바닥까지 받침 기둥 ±10을 세운다. 기둥은 레일 끝 안쪽에 들어간다.
                if (parentStage is null && lift == GantryLift)
                {
                    var railLength = (axis?.SoftLimitMax ?? item.Width) + 60;
                    foreach (var postX in new[] { originX + 10, originX + railLength - 10 }) emit.Box(postX - 10, originY - 10, postX + 10, originY + 10, 0, GantryLift, Rgb(0x8393A0), support: true);
                }

                break;
            case LayoutItemKind.RotaryStage:
                if (FindIndexTable(item.Item.Id, context) is { } indexTable)
                {
                    AddIndexTable(emit, item, indexTable, context);
                    break;
                }

                // 인덱스 테이블 장치가 없는 회전 스테이지: 원기둥 위 지름 방향 표시 상자로 회전만 보이게 한다.
                var diameter = Math.Min(item.Width, item.Height);
                emit.Begin(item.Item.Id);
                emit.Shapes.Add(new Scene3DShape(item.Item.Id, Scene3DShapeKind.Cylinder, item.X, item.Y, item.BaseElevation + item.VerticalHeight / 2, diameter, diameter, item.VerticalHeight, 0, palette.Axis));
                var radians = item.RotationDegrees * Math.PI / 180d;
                var markTop = item.BaseElevation + item.VerticalHeight;
                emit.Shapes.Add(new Scene3DShape(item.Item.Id, Scene3DShapeKind.Box, item.X + diameter * 0.3 * Math.Cos(radians), item.Y + diameter * 0.3 * Math.Sin(radians), markTop + 2, diameter * 0.4, 6, 4, item.RotationDegrees, Rgb(0xE8EEF2), IsSupport: true));
                break;
            case LayoutItemKind.DigitalSensor:
                // 감지한 센서(몸체 · 감지선 · 감지 영역 면)는 기존 사선 뷰처럼 켜짐 색이다. 작업물 색과 구분된다.
                var sensorColor = detected ? palette.On : Rgb(0x8D7A45);
                var detectionCenterY = device?.Sensor?.DetectionCenterY;
                var center = detectionCenterY ?? item.Y;
                var zone = MachineSceneViewport.SensorDetectionBounds(item, detectionCenterY);
                emit.Begin(item.Item.Id);
                // 그리기만 바꾼다(저장 값 그대로): 센서가 컨베이어 발자국 안(중심선 위)이면 몸체가 제품 통로에 서서 작업물이 통과해 보인다.
                // 그래서 몸체를 컨베이어 먼 쪽(-Y) 옆에 세우고 받침 기둥을 더해, 감지선만 감지 영역 가운데까지 그린다. 감지 영역 면·윤곽은 그대로다.
                var support = FindConveyorAt(context, item.X, item.Y);
                // Keep the sensing zone on the horizontal jig path, with the sensor head beside the rail.
                if (support is null && item.Item.UnitId is { } sensorUnit && context.Fixtures?.GetValueOrDefault(sensorUnit)?.Stage is { } rail &&
                    rail.RotationDegrees == 0 && Math.Abs(item.Y - rail.Y) <= rail.Height / 2 &&
                    item.X >= rail.X && item.X <= rail.X + (context.Axes.FirstOrDefault(axis => axis.Id == rail.Item.BehaviorBindingId)?.SoftLimitMax ?? rail.Width) + 60)
                    support = rail;
                if (support is not null)
                {
                    var surface = GetGeometry(support, context);
                    double bodyBack = surface.Y - surface.Height / 2 - 18, bodyFront = surface.Y - surface.Height / 2 - 2, bodyCenterY = (bodyBack + bodyFront) / 2;
                    emit.Box(item.X - 4, bodyCenterY - 4, item.X + 4, bodyCenterY + 4, 0, 60, Rgb(0x768E9F), support: true);
                    AddSensorBody(emit, preset, item.X, bodyBack, bodyFront, sensorColor, palette, detected, center >= bodyCenterY ? 0 : 180);
                    emit.Segment(item.X, bodyCenterY, item.X, center, 92, sensorColor);
                }
                else
                {
                    AddSensorBody(emit, preset, item.X, item.Y, item.Y + 16, sensorColor, palette, detected, zone.Top >= item.Y ? 0 : 180);
                    emit.Segment(item.X, item.Y, item.X, zone.Top, 92, sensorColor);
                }

                if (!context.ShowRegions) break;
                emit.Outline(zone.Left, zone.Top, zone.Right, zone.Bottom, 81, Rgb(0xE8C45F));
                if (detected)
                {
                    emit.Quads.Add(new Scene3DQuad(item.Item.Id, zone.Left, zone.Top, zone.Right, zone.Bottom, 81, palette.On, 0.5f));
                    // 파동 기준 반지름은 감지 영역 짧은 변의 절반(12~40 mm)이다.
                    emit.Motion(false, item.X, center, 81.5, Math.Clamp(Math.Min(zone.Width, zone.Height) / 2, 12, 40), 0);
                }

                break;
            case LayoutItemKind.PneumaticCylinder:
                // C4-1: 집기 도구 실린더는 로봇 손끝(패드 · 손가락)에 이미 그려지므로 바닥 상자를 그리지 않는다. 부품 목록 · 이름표 대상은 그대로다(도형이 없으면 이름표 범위만 빠진다).
                if (!IsGripToolCylinder(item, preset, context)) AddCylinder(emit, item, context, device, preset, palette);
                break;
            case LayoutItemKind.Camera:
                AddCamera(emit, item, context, device);
                break;
            case LayoutItemKind.DigitalIo:
                emit.Begin(item.Item.Id);
                var points = GetIoPoints(item, device, context);
                if (points is { Count: > 0 })
                {
                    // 점 1개짜리 블록은 지금 모습에 그 점으로 램프를 켠다. 프리셋 모양은 gen-out(1점)을 뺀 나머지다.
                    if (points.Count == 1 && preset is null or "gen-out") detected = points[0].IsOn;
                    else
                    {
                        AddIoBlock(emit, item, preset, points, palette, context.ViewerDetails);
                        break;
                    }
                }

                // C6-3: IoBlock이 아니거나 점이 없는 장치도 프리셋 모양으로 그려 종류가 구분되게 한다. 타워램프는 3단(꺼짐), 나머지는 점 1개(지금 모습 = 감지).
                if (preset is not (null or "iox" or "gen-out"))
                {
                    AddIoBlock(emit, item, preset, preset == "tower" ? TowerLampPoints : new[] { new IoPoint(string.Empty, string.Empty, detected, true) }, palette, context.ViewerDetails);
                    break;
                }

                emit.Box(item.X - 5, item.Y - 5, item.X + 5, item.Y + 5, 0, 110, Rgb(0x768E9F), support: true);
                emit.Box(item.X - 10, item.Y - 10, item.X + 10, item.Y + 10, 110, 128, Rgb(0x3F8F5A));
                emit.Box(item.X - 10, item.Y - 10, item.X + 10, item.Y + 10, 128, 146, Rgb(detected ? 0xFF6B5E : 0x6A3A36));
                break;
            case LayoutItemKind.Robot:
                AddRobot(emit, item, context, device);
                break;
            case LayoutItemKind.FeedPosition:
                var markerColor = Rgb(context.ViewerDetails ? 0xD49B31 : 0xC9B46A);
                var markers = MachineModules.Current.Get<IMaterialHandlingShellModule>()?.DescribeBufferMarkers(item.Item.Component, item.RotationDegrees, item.Width);
                if (markers is { Count: > 0 })
                {
                    foreach (var marker in markers)
                        AddMarker(emit, item with { X = item.X + marker.X, Y = item.Y + marker.Y, Width = marker.Width }, context, markerColor);
                }
                else AddMarker(emit, item, context, markerColor);
                break;
            case LayoutItemKind.ExitPosition:
                if (item.Item.Component?.MaterialRoute == "NG")
                {
                    if (context.ViewerDetails) AddRejectBin(emit, item, context.All);
                    else
                    {
                        emit.Begin(item.Item.Id, item.X, item.Y, item.RotationDegrees);
                        emit.Box(item.X - item.Width / 2, item.Y - item.Height / 2, item.X + item.Width / 2, item.Y + item.Height / 2, 0, 46, Rgb(0xC79AA8));
                        emit.Begin(item.Item.Id + ExitSlideSuffix, item.X, item.Y, item.RotationDegrees);
                        AddExitSlide(emit, item, context, Rgb(0xD9B3BF));
                    }
                }
                else
                {
                    AddMarker(emit, item, context, Rgb(0x7BD88F));
                    if (context.ViewerDetails && TryGetOkEndBin(item, context, out var okBin))
                    {
                        AddRejectBin(emit, okBin, context.All, ok: true);
                        emit.Begin(item.Item.Id + ExitSlideSuffix, okBin.X, okBin.Y, okBin.RotationDegrees);
                        AddExitSlide(emit, okBin, context, Rgb(0xA9C9B4), endBin: true);
                    }
                    // 벨트 중간은 마커만, 벨트 밖의 기존 배출은 원래 형상을 유지한다.
                    else if (!IsInsideConveyor(context, item.X, item.Y))
                    {
                        emit.Begin(item.Item.Id + ExitSlideSuffix, item.X, item.Y, item.RotationDegrees);
                        emit.Box(item.X - item.Width / 2, item.Y - item.Height / 2, item.X + item.Width / 2, item.Y + item.Height / 2, 0, 46, Rgb(0x7DB482));
                        AddExitSlide(emit, item, context, Rgb(0xA9D3B1));
                    }
                }
                break;
            default:
                var isWorkpiece = item.Item.Kind == LayoutItemKind.Workpiece;
                var isManualSample = isWorkpiece && item.Item.Id.StartsWith(ManualSamplePrefix, StringComparison.Ordinal);
                var mountTop = isWorkpiece ? GetMountParent(item, context)?.Top : null;
                // 인덱스 테이블 원판(중심 거리 ≤ 반지름 + 30) 위 작업물도 컨베이어와 같이 윗면 80에 얹는다.
                var bottom = mountTop ?? ((isWorkpiece || item.IsVerticalEnvelopeEstimated) && IsInsideConveyor(context, g.X, g.Y)
                    || isWorkpiece && !isManualSample && IsOnIndexTable(context, g.X, g.Y) ? Math.Max(g.BaseElevation, 80) : g.BaseElevation);
                var color = !isWorkpiece ? Rgb(0x7F9FAE)
                    : item.InspectionState == WorkpieceInspectionState.Failed || item.TransferOwnershipState == WaferHandlerOwnershipState.InterlockFault ? palette.Fault
                    : item.InspectionState == WorkpieceInspectionState.Passed ? palette.On : palette.Workpiece;
                // 로봇이 잡은 유닛 제품은 윗면이 그리퍼 아랫면에 닿게 들어 올린다(자리 X/Y는 스냅샷 그대로).
                if (isWorkpiece && context.Snapshot is { } snapshot && ProductInstanceId(item, snapshot) is { } instanceId
                    && snapshot.Robots.FirstOrDefault(held => held.HeldInstanceId == instanceId) is { } holder)
                    bottom = GetRobotGripperBottom(holder, context) - item.VerticalHeight;
                // 장착 부모(스테이지)를 따라 움직인 만큼 자리를 옮긴다(작성 부품만, 부모가 없으면 0).
                var (mountShiftX, mountShiftY) = isWorkpiece ? GetMountShift(item, context) : (0d, 0d);
                emit.Begin(item.Item.Id, g.X, g.Y, isManualSample ? item.RotationDegrees : 0);
                if (isWorkpiece && item.IsJigReference && item.Item.UnitId is { } unitId && context.Fixtures?.GetValueOrDefault(unitId) is { } fixture)
                {
                    var stage = fixture.Stage;
                    // The preview plate extends 2 mm below the part origin. Seat it on the rendered carriage.
                    var scaleZ = item.VerticalHeight / 8;
                    var originZ = stage is null ? bottom : GetStageLift(stage, context) + CarriageTop + 2 * scaleZ;
                    emit.Covering = emit.Mesh(fixture.Key, g.X + mountShiftX, g.Y + mountShiftY, originZ, 0,
                        g.Width / 40, g.Height / 24, scaleZ, PartColors(color, palette, Rgb(0xD5A449)));
                }
                emit.Box(x0 + mountShiftX, y0 + mountShiftY, x1 + mountShiftX, y1 + mountShiftY, bottom, bottom + item.VerticalHeight, color);
                emit.Covering = false;
                break;
        }
    }

    // 컨베이어 코드 세부(혼합안, 길이가 바뀌는 몸체). 로컬 틀은 Begin의 회전 그대로이고 높이는 지금 코드 모델 범위(바닥 0 ~ 벨트 윗면 80, 롤러 82) 안이다.
    // 벨트: 양 끝 드럼(지름 10, 축 높이 75)에 감긴 윗면 80 판. 옆 프레임 5 mm와 홈 줄 · 끝막이(양 끝 옆판) · 축받이 마개 · 아래 받침 · 다리 발판.
    // 롤러 컨베이어(conv-roller)는 벨트 대신 지름 6 롤러(76~82)를 코드 롤러 막대와 같은 24 mm 간격으로 놓는다. 놓지 않으면(모델 끔 · 너무 작음) false이고 벨트 상자가 그대로 보인다.
    private static bool AddConveyorDetails(Emitter emit, double x0, double x1, double y0, double y1, double[] legs, string? preset)
    {
        if (!emit.AllowMeshes || x1 - x0 < 30 || y1 - y0 < 20) return false;
        var belt = Rgb(0xA9BECD);
        var frame = Rgb(0x8E9AAA);
        var end = Rgb(0x6F8291);
        var metal = Rgb(0xC7D3D8);
        var dark = Rgb(0x5E6B76);
        const double drum = 5;
        double centerY = (y0 + y1) / 2, inner = y1 - y0 - 10;
        var roller = preset == "conv-roller";
        var frameTop = roller ? 82d : 79d;
        var preview = Scene3DPartModelLibrary.OverrideFolder is not null;
        var guideColors = preview ? new Dictionary<string, Scene3DColor> { ["ovl.frame"] = frame, ["ovl.dark"] = dark } : null;
        var rollerColor = roller ? Rgb(0xD9E3EA) : belt;
        var rollerColors = preview ? new Dictionary<string, Scene3DColor>
            { ["ovl.body"] = rollerColor, ["ovl.metal"] = metal, ["ovl.dark"] = dark } : null;
        void PlaceRoller(double x, double z, double diameter, double length)
        {
            if (rollerColors is not null && emit.Mesh("conveyor-roller", x, centerY, z, 0,
                    diameter / 10, length / 100, diameter / 10, rollerColors)) return;
            emit.Detail(Scene3DPartModelLibrary.UnitRollerY, x, centerY, z, diameter, length, diameter, rollerColor);
        }
        // 옆 프레임(알루미늄 프로파일)과 바깥 면의 홈 줄
        foreach (var (back, front, groove) in new[] { (y0, y0 + 5, y0 - 0.2), (y1 - 5, y1, y1 - 0.4) })
        {
            if (guideColors is not null && emit.Mesh("conveyor-guide", (x0 + x1) / 2, (back + front) / 2, 58, 0,
                    (x1 - x0 - 24) / 100, 1, (frameTop - 58) / 21, guideColors)) continue;
            emit.DetailBox(x0 + 12, back, x1 - 12, front, 58, frameTop, frame);
            emit.DetailBox(x0 + 12, groove, x1 - 12, groove + 0.6, 66, 67.4, dark);
        }

        // 아래 받침(벨트 귀환 쪽)
        emit.DetailBox(x0 + 14, y0 + 5, x1 - 14, y1 - 5, 61, 66, frame);
        if (roller)
        {
            for (var x = x0 + 12; x < x1; x += 24)
                PlaceRoller(x, 79, 6, y1 - y0 - 6);
        }
        else
        {
            emit.DetailBox(x0 + drum, y0 + 5, x1 - drum, y1 - 5, 70, 80, belt);
            foreach (var x in new[] { x0 + drum, x1 - drum })
                PlaceRoller(x, 75, drum * 2, inner);
        }

        // 끝막이(양 끝 옆판)와 축받이 마개
        foreach (var (left, right, axleX) in new[] { (x0, x0 + 12, x0 + drum), (x1 - 12, x1, x1 - drum) })
        {
            foreach (var (back, front, outside) in new[] { (y0, y0 + 5, y0 - 0.8), (y1 - 5, y1, y1 + 0.8) })
            {
                emit.DetailBox(left, back, right, front, 62, frameTop, end);
                emit.Detail(Scene3DPartModelLibrary.UnitRollerY, axleX, outside, 75, 6, 1.6, 6, metal);
            }
        }

        // 다리 발판(바닥 수평 조절 발)
        foreach (var x in legs)
            foreach (var y in new[] { y0 + 14, y1 - 14 })
                emit.DetailBox(x - 3, y - 4, x + 15, y + 4, 0, 2.5, dark);
        return true;
    }

    // 리니어 스테이지 코드 세부(레일 로컬 틀, Begin = 레일 시작 · 스테이지 방향): 레일 윗면 홈 두 줄(장비 보기는 이미 받침 레일 두 줄이 있어 생략), 양 끝 마개,
    // 시작 쪽 바깥의 구동 모터 · 커플링, 캐리지 윗면 장착판과 볼트 네 개 · 아래 안내 블록 띠. 캐리지 가운데 (carriageX + 30, carriageY)는 코드 캐리지 상자와 같다.
    private static void AddStageDetails(Emitter emit, double originX, double originY, double railLength, double lift, bool viewerDetails, double carriageX, double carriageY, Scene3DPalette palette)
    {
        if (!emit.AllowMeshes || railLength < 20) return;
        var dark = Rgb(0x3B4651);
        var metal = Rgb(0xC7D3D8);
        if (!viewerDetails)
            foreach (var y in new[] { originY - 9, originY + 6 })
                emit.DetailBox(originX + 6, y, originX + railLength - 6, y + 3, lift + 26, lift + 26.6, dark);
        foreach (var x in new[] { originX - 3, originX + railLength })
            emit.DetailBox(x, originY - 15, x + 3, originY + 15, lift - 0.5, lift + 27.5, dark);
        // 미리보기 메시는 기존 레일과 캐리지의 로컬 좌표를 사용한다. 피킹과 이동 범위는 위의 상자가 맡는다.
        var preview = Scene3DPartModelLibrary.OverrideFolder is not null;
        if (!preview || !emit.Mesh("stage-drive", originX, originY, lift, 0, 1, 1, 1, PartColors(dark, palette)))
        {
            emit.DetailBox(originX - 31, originY - 12, originX - 7, originY + 12, lift + 1, lift + 25, Rgb(0x2F3A44));
            emit.Detail(Scene3DPartModelLibrary.UnitRollerY, originX - 5, originY, lift + 13, 10, 4, 10, metal, 90);
            emit.DetailBox(originX - 26, originY + 12, originX - 18, originY + 15, lift + 14, lift + 20, metal);
        }
        var carriageColor = palette.Axis;
        // 캐리지: 윗면 장착판(캐리지 색을 조금 밝게)과 볼트, 레일 위 안내 블록 띠(어두운 색)
        var plate = new Scene3DColor(Math.Min(1f, carriageColor.R * 1.12f), Math.Min(1f, carriageColor.G * 1.12f), Math.Min(1f, carriageColor.B * 1.12f));
        if (!preview || !emit.Mesh("stage-carriage", carriageX, carriageY, lift + 50, 0, 1, 1, 1, PartColors(plate, palette)))
        {
            emit.DetailBox(carriageX + 3, carriageY - 15, carriageX + 57, carriageY + 15, lift + 50, lift + 51.2, plate);
            foreach (var (bx, by) in new[] { (9d, -10d), (51d, -10d), (9d, 10d), (51d, 10d) })
                emit.DetailBox(carriageX + bx - 2, carriageY + by - 2, carriageX + bx + 2, carriageY + by + 2, lift + 51.2, lift + CarriageTop, dark);
        }
        emit.DetailBox(carriageX - 0.3, carriageY - 18.3, carriageX + 60.3, carriageY + 18.3, lift + 26, lift + 31, dark);
    }

    // 유닛 바닥판(작업대 · 프레임) 코드 세부: 윗면 둘레 테두리(폭 6, 높이 1)와 네 모서리 판. 판 색을 조금 어둡게 한 색이다.
    private static void AddPlateDetails(Emitter emit, double left, double back, double right, double front, Scene3DColor plate)
    {
        if (!emit.AllowMeshes || right - left < 40 || front - back < 40) return;
        var trim = new Scene3DColor(plate.R * 0.86f, plate.G * 0.86f, plate.B * 0.86f);
        emit.DetailBox(left, back, right, back + 6, 0, 1, trim);
        emit.DetailBox(left, front - 6, right, front, 0, 1, trim);
        emit.DetailBox(left, back + 6, left + 6, front - 6, 0, 1, trim);
        emit.DetailBox(right - 6, back + 6, right, front - 6, 0, 1, trim);
        var corner = new Scene3DColor(plate.R * 0.7f, plate.G * 0.7f, plate.B * 0.7f);
        foreach (var (x, y) in new[] { (left, back), (right - 14, back), (left, front - 14), (right - 14, front - 14) })
            emit.DetailBox(x, y, x + 14, y + 14, 0, 1.6, corner);
    }

    private static RobotSnapshot? FindRobotSnapshot(MachineSceneViewport.LayoutRenderItem item, BuildContext context) =>
        context.Snapshot?.Robots.FirstOrDefault(robot => robot.ComponentId == item.Item.Id)
        ?? (item.Item.BehaviorBindingId is { } binding ? context.Snapshot?.Robots.FirstOrDefault(robot => robot.DeviceId == binding) : null);

    // 런타임에 Z가 없어 그리기 규칙으로 정한다: 멈춰 있고 그리퍼가 닫혔으면(집기 · 놓기 · 든 채 정지) TCP 아래 면 + 10까지 내리고, 아니면 시안 값 132다. 면 = 컨베이어 · 인덱스 테이블 위 80, 아니면 0.
    private static double GetRobotGripperBottom(RobotSnapshot? robot, BuildContext context) =>
        robot is { IsMoving: false, GripClosed: true } ? (IsInsideConveyor(context, robot.TcpX, robot.TcpY) || IsOnIndexTable(context, robot.TcpX, robot.TcpY) ? 80 : 0) + 10 : 132;

    // 픽 앤 플레이스 로봇(P2h): 받침 · 기둥(고르기 · 윤곽 기준)과 링크 2개 · 손목 · 그리퍼(받침 도형), 티칭 점마다 점선 원과 이름 표지. 장치나 로봇 정의가 없으면 받침 · 기둥만 그린다.
    private static void AddRobot(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, DeviceDefinition? device)
    {
        double x = item.X, y = item.Y;
        var id = item.Item.Id;
        var pole = Rgb(0x55707C);
        var link = Rgb(0xC7D3D8);
        var steel = Rgb(0x9AA5AE);
        emit.Begin(id);
        emit.Cylinder(x, y, 70, 0, 20, pole);
        emit.Cylinder(x, y, 36, 20, 200, steel);
        if (device?.Robot is not { } definition) return;
        var points = definition.Points ?? [];
        var state = FindRobotSnapshot(item, context);
        // 손끝 XY: 스냅샷이 있으면 그 TCP, 없으면 대기 자세 = 첫 점(라인 B 런타임의 대기 상태 TCP와 같다), 점도 없으면 받침 + X 200.
        var (tx, ty) = state is not null ? (state.TcpX, state.TcpY) : points.Count > 0 ? (points[0].X, points[0].Y) : (x + 200, y);

        // 팔꿈치: 받침 → TCP 거리 d, 링크 길이 L = max(0.6 d, 60), 중점에서 받침→TCP 방향의 왼쪽(+회전 쪽)으로 √(L² − (d/2)²).
        double dx = tx - x, dy = ty - y, distance = Math.Sqrt(dx * dx + dy * dy), length = Math.Max(0.6 * distance, 60);
        double ex = x + length, ey = y;
        if (distance > 1e-9)
        {
            var offset = Math.Sqrt(Math.Max(0, length * length - distance * distance / 4));
            ex = x + dx / 2 - dy / distance * offset;
            ey = y + dy / 2 + dx / distance * offset;
        }

        void Link(double ax, double ay, double bx, double by, double thickness, double bottom, double top)
        {
            double cx = (ax + bx) / 2, cy = (ay + by) / 2, span = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            emit.Begin(id, cx, cy, Math.Atan2(by - ay, bx - ax) * 180d / Math.PI);
            emit.Box(cx - span / 2, cy - thickness / 2, cx + span / 2, cy + thickness / 2, bottom, top, link, support: true);
            emit.Begin(id);
        }

        Link(x, y, ex, ey, 24, 184, 200);
        Link(ex, ey, tx, ty, 20, 168, 184);
        var gripperBottom = GetRobotGripperBottom(state, context);
        emit.Box(tx - 8, ty - 8, tx + 8, ty + 8, 160, 168, pole, support: true);
        // 내려간 그리퍼는 링크 2 아랫면(168)에서 수직 축으로 이어 팔이 떠 보이지 않게 한다.
        if (gripperBottom + 28 < 160) emit.Box(tx - 6, ty - 6, tx + 6, ty + 6, gripperBottom + 28, 160, pole, support: true);
        var spread = state is { GripClosed: true } ? 8 : 14;
        var fingerColor = state?.HeldInstanceId is not null ? Rgb(0x2F9E8F) : steel;
        // 부품 모델(robot-vacuum · robot-gripper): 원점 = 도구 바닥의 TCP(z = 그리퍼 아랫면). 손가락은 spread(닫힘 8에서 벌어진 양)만큼 X로 벌어진다.
        // 손가락 · 패드(ovl.accent)는 잡은 동안 파지 색이다. 모델을 놓으면 아래 손가락 · 막대 · 패드 상자는 고르기 · 범위에만 남는다.
        var toolColors = PartColors(steel, context.Palette, fingerColor);
        toolColors["ovl.metal"] = steel;
        emit.Covering = emit.Mesh(definition.IsVacuum ? "robot-vacuum" : "robot-gripper", tx, ty, gripperBottom, 0, 1, 1, 1, toolColors,
            new Dictionary<string, double>(StringComparer.Ordinal) { ["spread"] = spread - 8 });
        if (definition.IsVacuum)
        {
            // R5R5 (2): 흡착 도구는 그리퍼 상자 대신 짧은 막대 + 납작한 패드다.
            emit.Box(tx - 3, ty - 3, tx + 3, ty + 3, gripperBottom + VacuumPadThickness, gripperBottom + VacuumPadThickness + VacuumRodLength, steel, support: true);
            emit.Box(tx - VacuumPadHalf, ty - VacuumPadHalf, tx + VacuumPadHalf, ty + VacuumPadHalf, gripperBottom, gripperBottom + VacuumPadThickness, fingerColor, support: true);
        }
        else
        foreach (var side in new[] { -1, 1 }) emit.Box(tx + side * spread - 3, ty - 10, tx + side * spread + 3, ty + 10, gripperBottom, gripperBottom + 28, fingerColor, support: true);
        emit.Covering = false;

        // 티칭 점: 반지름 30의 24각 점선 원(짝수 변만)과 점 이름 표지. 컨베이어 발자국 안이면 컨베이어 윗면 위 81, 아니면 1.
        var dash = Rgb(0x7C8B96);
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            var elevation = IsInsideConveyor(context, point.X, point.Y) ? 81 : 1;
            for (var side = 0; side < 24; side += 2)
            {
                double a0 = side * Math.PI / 12, a1 = (side + 1) * Math.PI / 12;
                emit.Segment(point.X + 30 * Math.Cos(a0), point.Y + 30 * Math.Sin(a0), point.X + 30 * Math.Cos(a1), point.Y + 30 * Math.Sin(a1), elevation, dash);
            }

            emit.Markers.Add(new Scene3DMarker($"{id}:point-{index}", id, OpenVisionLab.MachineStudio.ViewModel.ScreenNames.RobotPoint(point), point.X, point.Y, elevation));
        }
    }

    private readonly record struct IoPoint(string Name, string ShortName, bool IsOn, bool IsOutput);

    // IoBlock 없이 tower 프리셋만 있을 때 쓰는 3단(점 0이 맨 위 = 빨강, AddIoBlock tower 규칙). 신호가 없어 모두 꺼짐이다.
    private static readonly IoPoint[] TowerLampPoints = [new("Red", "Red", false, true), new("Yellow", "Yellow", false, true), new("Green", "Green", false, true)];

    // 신호 이름 생성 규칙 "{프리셋 영어 이름} {n} {점 이름}"에서 점 이름만 뗀다. 못 떼면 그대로다.
    private static readonly System.Text.RegularExpressions.Regex PointNamePattern = new(@"^.*? \d+ (.+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // I/O 점 블록(p2f): 장치가 IoBlock이면 ChannelIds 순서가 점 순서다. 값 = 스냅샷 Signals의 같은 id(없으면 꺼짐), 이름 = 신호 이름(없으면 채널 id),
    // 방향 = 신호 Kind(없으면 프리셋 IoPoints의 출력 여부). IoBlock이 아니면 null(채널 1개 바인딩은 지금 규칙).
    private static IReadOnlyList<IoPoint>? GetIoPoints(MachineSceneViewport.LayoutRenderItem item, DeviceDefinition? device, BuildContext context)
    {
        if (device is not { Kind: DeviceKind.IoBlock } block) return null;
        var presetPoints = item.Item.Component?.Preset is { } presetId ? LayoutComponentPresetCatalog.Find(presetId)?.IoPoints : null;
        // The pressure value is analog. Only its paired digital ready channel drives the indicator.
        string? readyChannel = item.Item.Component?.Preset == "sens-press-an"
            ? block.Properties.GetValueOrDefault("pressure.ready") : null;
        var points = new List<IoPoint>(block.ChannelIds.Count);
        for (var index = 0; index < block.ChannelIds.Count; index++)
        {
            var id = block.ChannelIds[index];
            if (readyChannel is not null && id != readyChannel) continue;
            var signal = context.Snapshot?.Signals.FirstOrDefault(candidate => candidate.Id == id);
            var name = signal?.Name ?? id;
            var match = PointNamePattern.Match(name);
            var isOutput = signal is not null ? signal.Kind == ChannelKind.DigitalOutput : presetPoints is not null && index < presetPoints.Count && presetPoints[index].IsOutput;
            points.Add(new IoPoint(name, match.Success ? match.Groups[1].Value : name, signal?.Value == true, isOutput));
        }

        return points;
    }

    // I/O 점 블록 모양(p2f 표). 방향 기둥은 받침(IsSupport)이고 윤곽 · 이름표는 도형 기준이다.
    private static void AddIoBlock(Emitter emit, MachineSceneViewport.LayoutRenderItem item, string? preset, IReadOnlyList<IoPoint> points, Scene3DPalette palette, bool viewerDetails = false)
    {
        double x = item.X, y = item.Y;
        var pole = Rgb(0x55707C);
        var body = Rgb(0x3F4B55);
        var lit = points[0].IsOn;
        switch (preset)
        {
            case "tower":
                // 점 0이 맨 위 단이고 아래 단이 z 110부터다. 이름이 Red/Yellow/Green이면 그 색, 아니면 순서대로 빨강 · 노랑 · 초록.
                emit.Box(x - 5, y - 5, x + 5, y + 5, 0, 110, pole, support: true);
                var lampColors = new Scene3DColor[points.Count];
                for (var index = 0; index < points.Count; index++)
                {
                    var color = points[index].ShortName.ToUpperInvariant() switch { "RED" => 0, "YELLOW" => 1, "GREEN" => 2, _ => index % 3 };
                    lampColors[index] = Rgb(points[index].IsOn ? new[] { 0xFF4D4D, 0xFFD24D, 0x4ADE80 }[color] : new[] { 0x5A3432, 0x5C5030, 0x2F4F3A }[color]);
                }

                // 부품 모델 tower-lamp(3단) · tower-lamp-1 · -2 · -4: 원점 = 맨 아래 단 바닥(z 110), 역할 ovl.lamp0(맨 위 = 점 0) ~ ovl.lamp〈n−1〉. 단마다 그 점의 켜짐 색이다.
                // 모델이 없는 단 수(5단 이상)는 코드 모델 그대로다.
                if (Scene3DPartModelLibrary.TowerLampKey(points.Count) is { } towerKey)
                {
                    var towerColors = PartColors(pole, palette);
                    towerColors["ovl.dark"] = pole;
                    for (var index = 0; index < points.Count; index++) towerColors["ovl.lamp" + index] = lampColors[index];
                    emit.Covering = emit.Mesh(towerKey, x, y, 110, 0, 1, 1, 1, towerColors);
                }

                for (var index = 0; index < points.Count; index++)
                {
                    var bottom = 110 + (points.Count - 1 - index) * 18;
                    if (viewerDetails) emit.Box(x - 10, y - 10, x + 10, y + 10, bottom, bottom + 18, lampColors[index]);
                    else emit.Cylinder(x, y, 20, bottom, bottom + 18, lampColors[index]);
                }

                if (!viewerDetails) emit.Cylinder(x, y, 16, 110 + points.Count * 18, 114 + points.Count * 18, pole);
                emit.Covering = false;
                break;
            case "light":
                emit.Box(x - 4, y - 4, x + 4, y + 4, 0, 100, pole, support: true);
                // 부품 모델 light: 원점 = 바닥 가운데(z 100). 빛나는 판(ovl.lamp)이 켜짐 색, 테두리(ovl.dark)는 몸체 색이다.
                var lightColors = PartColors(body, palette);
                lightColors["ovl.dark"] = body;
                lightColors["ovl.lamp"] = Rgb(lit ? 0xFFF3B0 : 0x6B6B5A);
                emit.Covering = emit.Mesh("light", x, y, 100, 0, 1, 1, 1, lightColors);
                emit.Box(x - 16, y - 16, x + 16, y + 16, 100, 108, Rgb(lit ? 0xFFF3B0 : 0x6B6B5A));
                emit.Covering = false;
                break;
            case "buzzer":
                emit.Box(x - 4, y - 4, x + 4, y + 4, 0, 60, pole, support: true);
                emit.Cylinder(x, y, 20, 60, 76, Rgb(lit ? 0xFF9F43 : 0x5A4632));
                break;
            case "valve":
                emit.Box(x - 12, y - 8, x + 12, y + 8, 0, 20, body);
                emit.Box(x - 6, y - 6, x + 6, y + 6, 20, 34, Rgb(lit ? 0x38BDF8 : 0x3A5560));
                break;
            case "relay":
                emit.Box(x - 10, y - 7, x + 10, y + 7, 0, 24, Rgb(lit ? 0xA78BFA : 0x4B4560));
                break;
            case "trigger" or "gen-in" or "sens-limit" or "sens-home" or "sens-press" or "sens-press-an":
                emit.Box(x - 8, y - 6, x + 8, y + 6, 0, 20, body);
                emit.Box(x - 4, y - 4, x + 4, y + 4, 20, 24, lit ? palette.On : Rgb(0x4B5563));
                // C6-3: 어두운 블록만으로는 용도를 알 수 없어 프리셋 약어를 이름표 배치기 표지로 단다.
                emit.Markers.Add(new Scene3DMarker($"{item.Item.Id}:io-abbr", item.Item.Id, preset switch { "trigger" => "TRIG", "gen-in" => "IN", "sens-limit" => "LIMIT", "sens-home" => "HOME", _ => "PRESS" }, x, y, 26));
                break;
            default:
                // iox · 프리셋 없는 2점 이상: 받침 상자 (점 수 × 10 + 8) × 20 위에 점마다 X 간격 10의 표시등. 출력 켜짐은 붉은색, 입력 켜짐은 팔레트 On이다.
                var half = (points.Count * 10 + 8) / 2d;
                emit.Box(x - half, y - 10, x + half, y + 10, 0, 30, body);
                for (var index = 0; index < points.Count; index++)
                {
                    var lampX = x - (points.Count - 1) * 5 + index * 10;
                    emit.Box(lampX - 4, y - 4, lampX + 4, y + 4, 30, 33, points[index].IsOn ? points[index].IsOutput ? Rgb(0xFF6B5E) : palette.On : Rgb(0x2B2F36));
                }

                break;
        }
    }

    private static IndexTableDefinition? FindIndexTable(string componentId, BuildContext context) =>
        context.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == componentId)?.IndexTable;

    // 작업물 바닥 중심이 인덱스 테이블 원판 안(중심 거리 ≤ 원판 반지름 = 반지름 + 40)인지.
    private static bool IsOnIndexTable(BuildContext context, double x, double y)
    {
        foreach (var part in context.All)
        {
            if (part.Item.Kind != LayoutItemKind.RotaryStage || FindIndexTable(part.Item.Id, context) is not { } table) continue;
            if (Math.Sqrt((x - part.X) * (x - part.X) + (y - part.Y) * (y - part.Y)) <= table.DiscRadius) return true;
        }

        return false;
    }

    // 회전 인덱스 테이블(p2f): 받침 · 원판 · 허브, 칸 경계선과 번호 표지는 세계에 고정(작성 회전 기준), 자리(nest)는 런타임 스테이지 회전(item.RotationDegrees)을 따라 돈다.
    // 0번 칸 = 엔진 규칙(DeterministicMachineLayout 219-229: 제품 = 중심 + 반지름 × (cos, sin)(스테이지 회전))이라 투입 위치 쪽이 아니다. 시안 R5R7은 0번이 투입 위치 쪽이라 했다 — 결정 대기, 3D는 엔진을 따른다.
    private static void AddIndexTable(Emitter emit, MachineSceneViewport.LayoutRenderItem item, IndexTableDefinition table, BuildContext context)
    {
        double x = item.X, y = item.Y, r = table.Radius, step = 2 * Math.PI / Math.Max(1, table.StationCount);
        var a0 = item.Item.RotationDegrees * Math.PI / 180d;
        var theta = (item.RotationDegrees - item.Item.RotationDegrees) * Math.PI / 180d;
        var pole = Rgb(0x55707C);
        emit.Begin(item.Item.Id);
        emit.Cylinder(x, y, 60, 0, 60, pole, support: true);
        emit.Cylinder(x, y, 2 * (r + 30), 60, 80, Rgb(0x9AA5AE));
        emit.Cylinder(x, y, 30, 80, 84, pole);
        for (var index = 0; index < table.StationCount; index++)
        {
            var boundary = a0 + (index + 0.5) * step;
            emit.Segment(x + (r - 40) * Math.Cos(boundary), y + (r - 40) * Math.Sin(boundary), x + (r + 30) * Math.Cos(boundary), y + (r + 30) * Math.Sin(boundary), 80.5, Rgb(0x5E6B76));
            var nest = a0 + index * step + theta;
            emit.Shapes.Add(new Scene3DShape(item.Item.Id, Scene3DShapeKind.Box, x + r * Math.Cos(nest), y + r * Math.Sin(nest), 80.5, 40, 40, 1, nest * 180d / Math.PI, Rgb(0x6B7A86)));
            var station = a0 + index * step;
            var text = index == 0 ? OpenVisionLanguageService.T("Scene.View3DIndexStationFeed", "칸 {0} · 투입", "Station {0} · Feed") : OpenVisionLanguageService.T("Scene.View3DIndexStation", "칸 {0}", "Station {0}");
            emit.Markers.Add(new Scene3DMarker($"{item.Item.Id}:station-{index}", item.Item.Id, string.Format(text, index), x + r * Math.Cos(station), y + r * Math.Sin(station), 81));
        }
    }

    // shortcut: VP:2201 사선 카메라 머리 비율(35/52 · 35/67) + VP:1914 장비 머리 36 상한. 높이 34는 그대로.
    private static (double HalfW, double HalfD) GetCameraHeadHalfSize(MachineSceneViewport.LayoutRenderItem item, double referenceHeadSize = 35) =>
        (Math.Max(12, Math.Min(36, item.Width * referenceHeadSize / 52)) / 2,
         Math.Max(12, Math.Min(36, item.Height * referenceHeadSize / 67)) / 2);

    private static void AddCamera(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, DeviceDefinition? device)
    {
        var camera = device?.Camera;
        var preset = item.Item.Component?.Preset;
        var view = camera?.Geometry?.View ?? CameraViewDirection.Top;
        // 머리 X = EquipmentCameraX(장착 해석)와 같은 값, 머리 Y = 부품 Y + 스테이지 Y 이동(회전 · 쌓인 스테이지).
        var placement = GetCameraPlacement(item, camera, context);
        var cameraX = placement.X;
        var cameraY = placement.HeadY;
        var lens = GetLensHeight(item, device);
        var (dx, dy) = GetViewDirection(view);
        var hc = Math.Max(lens, 50);
        var viewerTop = context.ViewerDetails && UsesReferenceTopCamera(item, camera);
        var armBaseOffset = viewerTop ? 0 : 4;
        var (halfW, halfD) = GetCameraHeadHalfSize(item, viewerTop ? 36 : 35);
        // 머리 상자 z 범위: 위에서 보면 렌즈가 아래(L ~ L+34), 아래에서 보면 렌즈가 위(L-34 ~ L), 측면은 가운데 높이 hc ±17. 기둥·팔 높이는 머리 윗면 기준이다.
        var (headBottom, top) = view switch
        {
            CameraViewDirection.Top => (lens, lens + 34),
            CameraViewDirection.Bottom => (lens - 34, lens),
            _ => (hc - 17, hc + 17)
        };
        // 걸린 스테이지(축 지정 또는 장착 부모)가 있으면 같은 브래킷으로 캐리지(ResolveWorldPosition + 방향 × 30)에 건다.
        emit.Begin(item.Item.Id);
        if (placement.Stage is { } stage)
        {
            var stageDirection = LayoutMountResolver.StageDirection(stage.Transform.RotationDegrees);
            double carriageX = placement.StageX + stageDirection.X * 30, carriageY = placement.StageY + stageDirection.Y * 30;
            // 캐리지 높이는 스테이지 레일 높이(문형이면 140)를 따른다. 머리가 캐리지 윗면보다 낮으면 받침판은 캐리지 아랫면에 붙고 기둥이 거기서 머리 윗면까지 내려온다(p2m 3).
            var stageItem = context.All.FirstOrDefault(part => part.Item.Id == stage.Id);
            var stageLift = stageItem is null ? 0 : GetStageLift(stageItem, context);
            double carriageTop = stageLift + 50, carriageBottom = stageLift + 26;
            // 연결선은 레일 전체의 중심이 아니라 실제 장착판을 따라간다.
            if (context.SelectedId == item.Item.Id || context.SelectedId == stage.Id)
            {
                emit.CameraMounts ??= new(StringComparer.Ordinal);
                emit.CameraMounts[item.Item.Id] = new(stage.Id, cameraX, cameraY, top, carriageX, carriageY,
                    top >= carriageTop ? carriageTop : carriageBottom);
            }
            // spec5 821: 축 장착 카메라 브래킷(기둥 · 받침판 · 팔)은 #a6bacb다.
            if (top >= carriageTop)
            {
                emit.Box(carriageX - 6, carriageY - 6, carriageX + 6, carriageY + 6, carriageTop, top + 10, CameraBracket, support: true);
                emit.Box(carriageX - 12, carriageY - 12, carriageX + 12, carriageY + 12, carriageTop, carriageTop + 3, CameraBracket, support: true);
            }
            else
            {
                emit.Box(carriageX - 6, carriageY - 6, carriageX + 6, carriageY + 6, top + 4, Math.Max(carriageBottom, top + 10), CameraBracket, support: true);
                emit.Box(carriageX - 12, carriageY - 12, carriageX + 12, carriageY + 12, carriageBottom - 3, carriageBottom, CameraBracket, support: true);
            }

            // R5P2: 오프셋이 범위 밖이면(레시피 파일 · 옛 값) 팔을 경고색으로 그리고 팔 가운데 위에 안내 글자를 단다.
            var armColor = CameraBracket;
            if (camera?.Geometry?.OffsetX is { } armOffset && (armOffset < CameraOffsetMin || armOffset > CameraOffsetMax))
            {
                armColor = CameraOffsetWarning;
                emit.Markers.Add(new Scene3DMarker($"{item.Item.Id}:offset-warning", item.Item.Id,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.View3DCameraOffsetOutOfRange", "오프셋 {0} mm — 범위 {1}~{2} mm 밖 (시야가 장치 · 제품 자리에 닿지 않음)", "Offset {0} mm — outside {1} to {2} mm (the view does not reach the device or product)"), armOffset, CameraOffsetMin, CameraOffsetMax),
                    (carriageX + cameraX) / 2, (carriageY + cameraY) / 2, top + 10));
            }

            double armDx = cameraX - carriageX, armDy = cameraY - carriageY, armLength = Math.Sqrt(armDx * armDx + armDy * armDy);
            if (Math.Abs(armDx) > ArmOffsetTolerance && Math.Abs(armDy) > ArmOffsetTolerance)
            {
                // R5ZU1: X · Y가 모두 어긋나면 두 토막("4"자) 대신 기둥 꼭대기에서 머리 가장자리까지 곧은 팔 하나다.
                var reach = Math.Max(0, armLength - Math.Min(halfW, halfD));
                var angle = Math.Atan2(armDy, armDx);
                double midX = carriageX + Math.Cos(angle) * reach / 2, midY = carriageY + Math.Sin(angle) * reach / 2;
                emit.Begin(item.Item.Id, midX, midY, angle * 180d / Math.PI);
                emit.Box(midX - reach / 2, midY - ArmHalfThickness, midX + reach / 2, midY + ArmHalfThickness, top + armBaseOffset, top + 10, armColor, support: true);
                emit.Begin(item.Item.Id);
            }
            else
            {
                emit.Box(carriageX - 4, Math.Min(carriageY, cameraY) - 4, carriageX + 4, Math.Max(carriageY, cameraY) + 4, top + armBaseOffset, top + 10, armColor, support: true);
                // spec5 821: X 방향 토막은 기둥 X ~ 카메라 X(양 끝 +4)다.
                emit.Box(Math.Min(carriageX, cameraX) - 4, cameraY - 4, Math.Max(carriageX, cameraX) + 4, cameraY + 4, top + armBaseOffset, top + 10, armColor, support: true);
            }
        }
        else if (viewerTop)
        {
            var poleY = cameraY + (cameraY >= 0 ? 95 : -95);
            var heading = item.RotationDegrees;
            var belt = context.Conveyors.FirstOrDefault(candidate => candidate.Item.UnitId == item.Item.UnitId &&
                IsNearBelt(candidate, cameraX, cameraY));
            if (belt is not null && !context.All.Any(part => part.Item.Kind == LayoutItemKind.Robot && part.Item.UnitId == item.Item.UnitId))
            {
                var (_, across) = InBeltCoordinates(belt, cameraX, cameraY);
                poleY = cameraY - across - belt.Height / 2 - 24;
                heading = belt.RotationDegrees;
            }
            var armEnd = cameraY + (poleY > cameraY ? halfD : -halfD);
            var arm = Rgb(0x3F566A);
            emit.Begin(item.Item.Id, cameraX, cameraY, heading);
            emit.Box(cameraX - 16, poleY - 16, cameraX + 16, poleY + 16, 0, 4, Rgb(0x8FA4B4), support: true);
            emit.Box(cameraX - 5, poleY - 5, cameraX + 5, poleY + 5, 0, top + 14, CameraBracket, support: true);
            emit.Box(cameraX - 9, Math.Min(poleY, armEnd) - 5, cameraX + 9, Math.Max(poleY, armEnd) + 5, top - 4, top + 16, arm, support: true);
            emit.Box(cameraX - 9, poleY - 9, cameraX + 9, poleY + 9, top - 4, top + 16, arm, support: true);
        }
        else if (view == CameraViewDirection.Top)
        {
            var poleY = cameraY + (cameraY >= 0 ? 95 : -95);
            var armEnd = cameraY + (poleY > cameraY ? halfD : -halfD);
            emit.Box(cameraX - 5, poleY - 5, cameraX + 5, poleY + 5, 0, top + 10, Support, support: true);
            emit.Box(cameraX - 4, Math.Min(poleY, armEnd), cameraX + 4, Math.Max(poleY, armEnd), top + 4, top + 10, Support, support: true);
        }
        else if (view == CameraViewDirection.Bottom)
        {
            // 컨베이어 아래에 서는 받침: 발판 ±16 위에 기둥 ±5.
            emit.Box(cameraX - 16, cameraY - 16, cameraX + 16, cameraY + 16, 0, 3, Support, support: true);
            if (headBottom > 3) emit.Box(cameraX - 5, cameraY - 5, cameraX + 5, cameraY + 5, 3, headBottom, Support, support: true);
        }
        else
        {
            // 측면: 머리 뒤 70 mm에 기둥을 세우고 수평 팔로 머리에 잇는다.
            double poleX = cameraX - 70 * dx, poleY = cameraY - 70 * dy;
            emit.Box(poleX - 5, poleY - 5, poleX + 5, poleY + 5, 0, hc + 3, Support, support: true);
            double armEndX = cameraX - dx * halfW, armEndY = cameraY - dy * halfD;
            emit.Box(Math.Min(poleX, armEndX) - (dx == 0 ? 4 : 0), Math.Min(poleY, armEndY) - (dy == 0 ? 4 : 0), Math.Max(poleX, armEndX) + (dx == 0 ? 4 : 0), Math.Max(poleY, armEndY) + (dy == 0 ? 4 : 0), hc - 3, hc + 3, Support, support: true);
        }

        if (viewerTop) emit.Begin(item.Item.Id, cameraX, cameraY, item.RotationDegrees);
        // 부품 모델(머리 · 렌즈): 위 · 아래 보기는 원점 = 렌즈 기준점(높이 lens), 측면은 원점 = 머리 가운데(높이 hc)이고 광축이 보는 방향이다.
        // 모델 머리는 35 x 35라서 작성 머리 크기에 맞춰 X · Y만 늘인다. 모델을 놓으면 아래 머리 · 경통 상자는 고르기 · 범위에만 남는다.
        var cameraColors = PartColors(GetCameraColor(camera, preset), context.Palette);
        var (sizeAlong, sizeAcross) = dx != 0 ? (halfW * 2 / 35, halfD * 2 / 35) : (halfD * 2 / 35, halfW * 2 / 35);
        var cameraModel = view switch
        {
            CameraViewDirection.Top => emit.Mesh(preset == "cam-line" ? "camera-line" : IsHeightCamera(camera, preset) ? "camera-3d" : "camera-2d",
                cameraX, cameraY, lens, 0, halfW * 2 / 35, halfD * 2 / 35, 1, cameraColors),
            CameraViewDirection.Bottom => emit.Mesh("camera-bottom", cameraX, cameraY, lens, 0, halfW * 2 / 35, halfD * 2 / 35, 1, cameraColors),
            _ => emit.Mesh("camera-side", cameraX, cameraY, hc, Math.Atan2(dy, dx) * 180d / Math.PI, sizeAlong, sizeAcross, 1, cameraColors)
        };
        emit.Covering = cameraModel;
        emit.Box(cameraX - halfW, cameraY - halfD, cameraX + halfW, cameraY + halfD, headBottom, top, GetCameraColor(camera, preset));
        emit.Covering = false;
        if (viewerTop && placement.Stage is null)
            emit.Box(cameraX - halfW, cameraY - halfD, cameraX + halfW, cameraY + halfD, top, top + 5, Rgb(0x3F566A), support: true);
        if (view == CameraViewDirection.Top && placement.Stage is null) AddArmOverlap(emit, item, context, cameraX, cameraY, (headBottom + top) / 2, top);
        var barrel = Rgb(0x2B2F36);
        switch (view)
        {
            case CameraViewDirection.Top:
                // 라인스캔(cam-line)은 일반 경통 대신 머리 아래 길고 얇은 렌즈 막대다.
                emit.Covering = cameraModel;
                if (preset == "cam-line") emit.Box(cameraX - 3, cameraY - 40, cameraX + 3, cameraY + 40, lens - 6, lens, barrel, support: true);
                else emit.Box(cameraX - 8, cameraY - 8, cameraX + 8, cameraY + 8, lens - 6, lens, barrel, support: true);
                emit.Covering = false;
                break;
            case CameraViewDirection.Bottom:
                emit.Covering = cameraModel;
                emit.Box(cameraX - 8, cameraY - 8, cameraX + 8, cameraY + 8, lens, lens + 6, barrel, support: true);
                emit.Covering = false;
                // 컨베이어 아래라 가려지므로 머리 상자를 깊이 시험 없이 반투명 노랑으로 한 번 더 그린다.
                emit.Overlays.Add(new Scene3DOverlayBox(item.Item.Id, cameraX, cameraY, (headBottom + top) / 2, halfW * 2, halfD * 2, top - headBottom, Rgb(0xFACC15), 0.35f));
                // C5: 벨트 윗면(80) 위에 위쪽 화살촉 선과 안내 글자를 그려 "아래에서 위"로 보는 것을 읽히게 한다.
                double arrowBase = Math.Max(top, 82), arrowTip = arrowBase + 26;
                var arrowColor = Rgb(0xFACC15);
                emit.Lines.Add(new Scene3DLine(cameraX, cameraY, arrowBase, cameraX, cameraY, arrowTip, arrowColor, 2));
                emit.Lines.Add(new Scene3DLine(cameraX, cameraY, arrowTip, cameraX - 7, cameraY, arrowTip - 9, arrowColor, 2));
                emit.Lines.Add(new Scene3DLine(cameraX, cameraY, arrowTip, cameraX + 7, cameraY, arrowTip - 9, arrowColor, 2));
                emit.Markers.Add(new Scene3DMarker($"{item.Item.Id}:looks-up", item.Item.Id, OpenVisionLanguageService.T("Scene.View3DBottomCameraLooksUp", "▲ 위를 봄", "▲ Looks up"), cameraX, cameraY, arrowTip + 6));
                break;
            default:
                // 측면 렌즈 경통: 머리 면에서 보는 방향으로 10 mm, 단면 ±8.
                double faceX = cameraX + dx * halfW, faceY = cameraY + dy * halfD, tipX = cameraX + dx * (halfW + 10), tipY = cameraY + dy * (halfD + 10);
                emit.Covering = cameraModel;
                emit.Box(Math.Min(faceX, tipX) - (dx == 0 ? 8 : 0), Math.Min(faceY, tipY) - (dy == 0 ? 8 : 0), Math.Max(faceX, tipX) + (dx == 0 ? 8 : 0), Math.Max(faceY, tipY) + (dy == 0 ? 8 : 0), hc - 8, hc + 8, barrel, support: true);
                emit.Covering = false;
                break;
        }
    }

    // preset camera3d는 숫자 입력이 없어도 3D 프로파일 센서 색이다.
    private static Scene3DColor GetCameraColor(VirtualCameraDefinition? camera, string? preset) => Rgb(IsHeightCamera(camera, preset) ? 0xB48FF0 : 0x92A4ED);

    private static bool IsHeightCamera(VirtualCameraDefinition? camera, string? preset) =>
        camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D || preset == "camera3d";

    // 부품 모델 재질 역할의 기본 색. body는 종류 · 상태 색이고, 나머지는 코드 모델의 같은 자리 색(경통 #2B2F36, 로드 #C7D3D8, 받침판 #3F566A)이다.
    private static Dictionary<string, Scene3DColor> PartColors(Scene3DColor body, Scene3DPalette palette, Scene3DColor? accent = null) => new(StringComparer.Ordinal)
    {
        ["ovl.body"] = body,
        ["ovl.dark"] = Rgb(0x2B2F36),
        ["ovl.metal"] = Rgb(0xC7D3D8),
        ["ovl.glass"] = Rgb(0x2E4A66),
        ["ovl.mount"] = Rgb(0x3F566A),
        ["ovl.frame"] = Rgb(0x7A8B97),
        ["ovl.belt"] = Rgb(0xA9BECD),
        ["ovl.accent"] = accent ?? palette.On
    };

    // 시안 규칙: 위에서 보는 고정 카메라 머리 높이 중심 + 16이 160 이상일 때만, 장면의 모든 로봇(받침 + 티칭 점) 경로와 카메라 기둥이 겹치는지 본다.
    // 시안 확인(armHit 반복문, spec5 끝 "추가 추출" R5X7): 옆 · 아래 보는 카메라(r5s32Dir)와 축에 단 카메라(mount)는 대상이 아니고, 로봇은 첫 로봇만이 아니라 전부 본다. 이 함수와 같다.
    private static void AddArmOverlap(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, double headX, double headY, double headCenterZ, double top)
    {
        if (headCenterZ + 16 < 160) return;
        foreach (var robot in context.All.Where(part => part.Item.Kind == LayoutItemKind.Robot))
        {
            var points = MachineSceneViewport.EquipmentDevice(robot, context.Devices)?.Robot?.Points;
            if (points is null || points.Count == 0) continue;
            var path = new[] { new ArmPoint(robot.X, robot.Y) }.Concat(points.Select(point => new ArmPoint(point.X, point.Y))).ToArray();
            if (!CameraArmOverlap.Hits(path, headX, headY)) continue;
            // 로봇마다 hit를 새로 만들고 그 로봇의 경로로 제안 위치를 계산한다(R5X7). 겹친 로봇마다 항목이 하나 생긴다.
            emit.ArmOverlaps.Add(new Scene3DArmOverlap(item.Item.Id, GetPartLabel(item, context), headX, headY, CameraArmOverlap.PostY(headY), top, headCenterZ, CameraArmOverlap.FindFix(path, headX, headY)));
        }
    }

    // 센서 몸체 X 가운데 cx, Y back~front, z 60~100. sens-prox는 지름 12 원기둥, sens-fiber는 X ±3, 나머지는 X ±8이다(p2e C3).
    // 부품 모델(sensor-photo · sensor-prox · sensor-fiber): 원점 = 몸체 바닥 가운데(z 60), 감지면 +Y. facing은 감지면이 볼 방향(0 = +Y, 180 = −Y)이다.
    // 몸체 색(ovl.body)은 감지 상태 색, 표시등(ovl.accent)은 감지 중이면 켜짐 색이다. 모델을 놓으면 아래 몸체 도형은 고르기 · 범위에만 남는다.
    private static void AddSensorBody(Emitter emit, string? preset, double cx, double back, double front, Scene3DColor color, Scene3DPalette palette, bool detected, double facing)
    {
        var key = preset switch { "sens-prox" => "sensor-prox", "sens-fiber" => "sensor-fiber", _ => "sensor-photo" };
        var colors = PartColors(color, palette, detected ? palette.On : Rgb(0x4B5563));
        emit.Covering = emit.Mesh(key, cx, (back + front) / 2, 60, facing, 1, 1, 1, colors);
        if (emit.Covering && key == "sensor-photo" && Scene3DPartModelLibrary.OverrideFolder is not null)
            emit.Mesh("sensor-bracket", cx, (back + front) / 2, 60, facing, 1, 1, 1, colors);
        if (preset == "sens-prox") emit.Cylinder(cx, (back + front) / 2, 12, 60, 100, color);
        else emit.Box(cx - (preset == "sens-fiber" ? 3 : 8), back, cx + (preset == "sens-fiber" ? 3 : 8), front, 60, 100, color);
        emit.Covering = false;
    }

    // 점선 한 줄(조각 UnconnectedDashLength, 간격 UnconnectedDashGap). 길이 0이면 그리지 않는다.
    private static void DashedSegment(Emitter emit, double ax, double ay, double bx, double by, double z, Scene3DColor color, float width = 1)
    {
        double length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)), ux = (bx - ax) / length, uy = (by - ay) / length;
        if (length < 1e-9) return;
        for (var at = 0d; at < length; at += UnconnectedDashLength + UnconnectedDashGap)
        {
            var end = Math.Min(at + UnconnectedDashLength, length);
            emit.Segment(ax + ux * at, ay + uy * at, ax + ux * end, ay + uy * end, z, color, width);
        }
    }

    // 경사판·OK 박스는 배출 부품 본체(발자국 = 작성 크기)와 다른 부품 id로 내보낸다. 본체 발자국·도형 수를 그대로 두기 위해서다.
    private static bool UsesReferenceTopCamera(MachineSceneViewport.LayoutRenderItem item, VirtualCameraDefinition? camera) =>
        (camera?.Geometry?.View ?? CameraViewDirection.Top) == CameraViewDirection.Top && item.Item.Component?.Preset != "cam-line";

    internal static bool HasViewerDetail(MachineSceneViewport.LayoutRenderItem item, VirtualCameraDefinition? camera) =>
        item.Item.Kind == LayoutItemKind.Camera && UsesReferenceTopCamera(item, camera) || IsRejectBin(item);

    internal static bool IsRejectBin(MachineSceneViewport.LayoutRenderItem item) =>
        item.Item.Kind == LayoutItemKind.ExitPosition && item.Item.Component?.MaterialRoute == "NG";

    internal static (IReadOnlyList<Scene3DShape> Shapes, IReadOnlyList<Scene3DQuad> Quads) BuildViewerDetails(
        IReadOnlyList<MachineSceneViewport.LayoutRenderItem> geometry, SimulationSnapshot? snapshot,
        IEnumerable<VirtualAxisDefinition>? axes, IEnumerable<DeviceDefinition>? devices)
    {
        var items = geometry.ToArray();
        var context = new BuildContext(items.Select(item => item.Item).Where(item => item.Component is not null).ToArray(),
            axes?.ToArray() ?? [], devices?.ToArray() ?? [], snapshot, Scene3DPalette.Default,
            items, items.Where(item => item.Item.Kind == LayoutItemKind.Conveyor).ToArray(), null, true);
        var emit = new Emitter();
        foreach (var item in items)
        {
            if (item.Item.Kind == LayoutItemKind.Camera)
            {
                var device = MachineSceneViewport.EquipmentDevice(item, context.Devices);
                if (UsesReferenceTopCamera(item, device?.Camera)) AddCamera(emit, item, context, device);
            }
            else if (IsRejectBin(item)) AddRejectBin(emit, item, items);
        }
        return (emit.Shapes, emit.Quads);
    }

    private static (double Along, double Across) InBeltCoordinates(MachineSceneViewport.LayoutRenderItem belt, double x, double y)
    {
        var angle = belt.RotationDegrees * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        var dx = x - belt.X;
        var dy = y - belt.Y;
        return (dx * cos + dy * sin, -dx * sin + dy * cos);
    }

    private static bool IsNearBelt(MachineSceneViewport.LayoutRenderItem belt, double x, double y)
    {
        var (along, across) = InBeltCoordinates(belt, x, y);
        return Math.Abs(along) <= belt.Width / 2 && Math.Abs(across) <= belt.Height / 2 + 60;
    }

    private readonly record struct RejectChute(Scene3DVertex Start, Scene3DVertex End, double HalfWidth);

    private static double BinHalfWidth(MachineSceneViewport.LayoutRenderItem item) => Math.Max(4, item.Width / 2 - 12);

    private static RejectChute? FindRejectChute(MachineSceneViewport.LayoutRenderItem bin, IReadOnlyList<MachineSceneViewport.LayoutRenderItem> items)
    {
        var linkedBelt = bin.Item.Component?.MaterialConveyorId;
        if (items.Any(item => item.Item.UnitId == bin.Item.UnitId && item.Item.Kind == LayoutItemKind.Robot)) return null;
        foreach (var belt in items)
        {
            if (belt.Item.Kind != LayoutItemKind.Conveyor || belt.Item.UnitId != bin.Item.UnitId ||
                linkedBelt is not null && belt.Item.Id != linkedBelt) continue;
            var (along, across) = InBeltCoordinates(belt, bin.X, bin.Y);
            var gap = Math.Abs(across) - belt.Height / 2;
            if (Math.Abs(along) > belt.Width / 2 || gap <= 0) continue;
            var (sin, cos) = Math.SinCos(belt.RotationDegrees * Math.PI / 180);
            var directionX = -sin * Math.Sign(across);
            var directionY = cos * Math.Sign(across);
            var relative = (belt.RotationDegrees - bin.RotationDegrees) * Math.PI / 180;
            var (localSin, localCos) = Math.SinCos(relative);
            var reach = Math.Max(0, Math.Min(BinHalfWidth(bin) / Math.Max(Math.Abs(localSin), 1e-9),
                bin.Height / 2 / Math.Max(Math.Abs(localCos), 1e-9)) - 6);
            var halfWidth = Math.Min(BinHalfWidth(bin) / Math.Max(Math.Abs(localCos), 1e-9),
                bin.Height / 2 / Math.Max(Math.Abs(localSin), 1e-9)) - 4;
            if (gap - reach < 8 || halfWidth <= 0) continue;
            var endHeight = bin.BaseElevation + 49;
            if (endHeight >= 79) continue;
            return new(new(bin.X - directionX * gap, bin.Y - directionY * gap, 79),
                new(bin.X - directionX * reach, bin.Y - directionY * reach, endHeight), halfWidth);
        }
        return null;
    }

    internal static SequenceRejectBinDrawing[] BuildSequenceRejectBins(
        IReadOnlyList<MachineSceneViewport.LayoutRenderItem> items, IEnumerable<DeviceDefinition>? devices)
    {
        var exits = items.Where(IsRejectBin).ToArray();
        if (exits.Length == 0) return [];
        var belts = items.Where(item => item.Item.Kind == LayoutItemKind.Conveyor).ToArray();
        var context = new BuildContext([], [], devices?.ToArray() ?? [], null, Scene3DPalette.Default, items.ToArray(), belts, null, false);
        var placements = exits.Select(item => SequenceRejectBin(item, context)).ToArray();
        return placements.Select((placement, index) =>
        {
            var (bin, tableId) = placement;
            var rear = belts.Any(belt => belt.Item.UnitId == bin.Item.UnitId && bin.Y < belt.Y);
            var stagger = placements.Count(other => other.Bin.X < bin.X && bin.X - other.Bin.X <= 120 && Math.Abs(bin.Y - other.Bin.Y) <= 80) % 2 != 0;
            var label = new Scene3DVertex(bin.X, bin.Y - (rear ? 44 : 0), bin.BaseElevation + 46 + (rear ? 40 : 0) + (stagger ? 50 : 0));
            var emit = new Emitter();
            AddRejectBin(emit, bin, items, sequence: true);
            return new SequenceRejectBinDrawing(exits[index], bin, tableId, IsFarRejectBin(bin, context), label, emit.Shapes, emit.Quads);
        }).ToArray();
    }

    internal static (Scene3DVertex Center, double Opacity)? SampleSequenceRejectFlight(
        Scene3DRejectFlight flight, SequenceRejectBinDrawing drawing, TimeSpan now)
    {
        double t = (now - flight.StartTime).TotalSeconds / 0.6;
        if (t < 0 || t >= 1) return null;
        var bin = drawing.Bin;
        var endZ = bin.BaseElevation + (drawing.Behind ? 46 : 32);
        var z = 80 + (endZ - 80) * t + 128 * t * (1 - t);
        return (new(flight.X + (bin.X - flight.X) * t, flight.Y + (bin.Y - flight.Y) * t, z), 1 - t);
    }

    private static (MachineSceneViewport.LayoutRenderItem Bin, string? TableId) SequenceRejectBin(
        MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        var stage = context.All.FirstOrDefault(candidate => candidate.Item.UnitId == item.Item.UnitId
            && candidate.Item.Kind == LayoutItemKind.RotaryStage && FindIndexTable(candidate.Item.Id, context) is not null
            && (string.IsNullOrWhiteSpace(item.Item.Component?.MaterialConveyorId) || item.Item.Component.MaterialConveyorId == candidate.Item.Id));
        if (stage is null || FindIndexTable(stage.Item.Id, context) is not { } table) return (item, null);
        double dx = item.X - stage.X, dy = item.Y - stage.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance > table.DiscRadius) return (item, null);
        double angle = distance > 1e-6 ? Math.Atan2(dy, dx) : item.RotationDegrees * Math.PI / 180;
        return (item with { X = stage.X + (table.DiscRadius + 70) * Math.Cos(angle), Y = stage.Y + (table.DiscRadius + 70) * Math.Sin(angle) }, stage.Item.Id);
    }

    private static bool IsFarRejectBin(MachineSceneViewport.LayoutRenderItem bin, BuildContext context)
    {
        var belts = context.Conveyors.Where(belt => Math.Abs(belt.X - bin.X) <= (belt.Width + bin.Width) / 2).ToArray();
        return (belts.Length > 0 && belts.All(belt => bin.Y < belt.Y))
            || context.All.Any(stage => stage.Item.UnitId == bin.Item.UnitId && stage.Item.Kind == LayoutItemKind.RotaryStage
                && FindIndexTable(stage.Item.Id, context) is not null && bin.Y < stage.Y);
    }

    private static bool TryGetOkEndBin(MachineSceneViewport.LayoutRenderItem item, BuildContext context, out MachineSceneViewport.LayoutRenderItem bin)
    {
        bin = null!;
        if (item.Item.Component?.MaterialRoute is not ("OK" or "COMMON" or "auto")) return false;
        foreach (var belt in context.Conveyors)
        {
            if (belt.Item.UnitId != item.Item.UnitId || belt.RotationDegrees != 0 || item.RotationDegrees != 0
                || item.Item.Component.MaterialConveyorId != belt.Item.Id
                || Math.Abs(item.Y - belt.Y) > belt.Height / 2 + 30) continue;
            var side = item.X < belt.X ? -1 : 1;
            var end = belt.X + side * belt.Width / 2;
            var delta = side * (item.X - end);
            if (delta < -item.Width || delta > item.Width / 2) continue;
            bin = item with { X = end + side * 92, Y = belt.Y, Width = 64, Height = 64, RotationDegrees = 0 };
            return true;
        }
        return false;
    }

    private static void AddRejectBin(Emitter emit, MachineSceneViewport.LayoutRenderItem item, IReadOnlyList<MachineSceneViewport.LayoutRenderItem> items, bool sequence = false, bool ok = false)
    {
        var halfWidth = ok ? item.Width / 2 : sequence ? Math.Max(4, item.Width / 2 - 6) : BinHalfWidth(item);
        var halfDepth = sequence ? Math.Max(4, item.Height / 2 - 6) : item.Height / 2;
        var wall = Math.Min(5, Math.Min(halfWidth, halfDepth) / 2);
        var (left, right) = (item.X - halfWidth, item.X + halfWidth);
        var (back, front) = (item.Y - halfDepth, item.Y + halfDepth);
        var floor = item.BaseElevation;
        var rim = floor + 46;
        var color = Rgb(ok ? 0x8FD1A0 : 0xD897A8);
        emit.Begin(item.Item.Id, item.X, item.Y, item.RotationDegrees);
        var overhang = sequence ? 0 : 5;
        emit.Box(left - overhang, back - overhang, right + overhang, front + overhang, floor, floor + 3, Rgb(ok ? 0x72A780 : 0xAD7986));
        emit.Box(left, back, right, front, floor + 3, floor + 6, Rgb(ok ? 0x578467 : 0x865E68));
        emit.Box(left, back, left + wall, front, floor + 6, rim, color);
        emit.Box(right - wall, back, right, front, floor + 6, rim, color);
        emit.Box(left + wall, back, right - wall, back + wall, floor + 6, rim, color);
        emit.Box(left + wall, front - wall, right - wall, front, floor + 6, rim, color);
        // R54의 어두운 통 내부는 열린 면으로 읽히도록 안쪽 벽에만 적용한다.
        var innerLeft = left + wall + 0.05;
        var innerRight = right - wall - 0.05;
        var innerBack = back + wall + 0.05;
        var innerFront = front - wall - 0.05;
        var innerTop = rim - 0.8;
        var innerBottom = floor + 6;
        var interior = Rgb(ok ? 0x578467 : 0x865E68);
        InteriorWall(innerLeft, innerBack, innerRight, innerBack);
        InteriorWall(innerRight, innerBack, innerRight, innerFront);
        InteriorWall(innerRight, innerFront, innerLeft, innerFront);
        InteriorWall(innerLeft, innerFront, innerLeft, innerBack);

        if (sequence || ok || FindRejectChute(item, items) is not { } chute) return;
        var (start, end, width) = chute;
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        var nx = -dy / length * width;
        var ny = dx / length * width;
        var a = new Scene3DVertex(start.X + nx, start.Y + ny, start.Z);
        var b = new Scene3DVertex(start.X - nx, start.Y - ny, start.Z);
        var c = new Scene3DVertex(end.X - nx, end.Y - ny, end.Z);
        var d = new Scene3DVertex(end.X + nx, end.Y + ny, end.Z);
        emit.Begin(item.Item.Id + ExitSlideSuffix);
        emit.Surface(Rgb(0xC79AA8), a, b, c, d);
        emit.Surface(Rgb(0xA9838F), a, d, d with { Z = d.Z + 6 }, a with { Z = a.Z + 6 });
        emit.Surface(Rgb(0xA9838F), c, b, b with { Z = b.Z + 6 }, c with { Z = c.Z + 6 });

        void InteriorWall(double x0, double y0, double x1, double y1) =>
            emit.Surface(interior, new(x0, y0, innerBottom), new(x1, y1, innerBottom),
                new(x1, y1, innerTop), new(x0, y0, innerTop));
    }

    internal static double? RejectChuteProductHeight(IReadOnlyList<MachineSceneViewport.LayoutRenderItem> geometry, string unitId, double x, double y)
    {
        foreach (var bin in geometry)
        {
            if (!IsRejectBin(bin) || bin.Item.UnitId != unitId || FindRejectChute(bin, geometry) is not { } chute) continue;
            var dx = chute.End.X - chute.Start.X;
            var dy = chute.End.Y - chute.Start.Y;
            var lengthSquared = dx * dx + dy * dy;
            var t = ((x - chute.Start.X) * dx + (y - chute.Start.Y) * dy) / lengthSquared;
            if (t >= 0 && t <= 1 &&
                Math.Abs((x - chute.Start.X) * dy - (y - chute.Start.Y) * dx) <= chute.HalfWidth * Math.Sqrt(lengthSquared))
                return chute.Start.Z + t * (chute.End.Z - chute.Start.Z);
        }
        return null;
    }

    private const string ExitSlideSuffix = ":slide";

    // 시안 08: 배출 박스 윗면(46)에서 컨베이어 윗면(80)으로 이어지는 경사판을 4단 계단으로 근사한다. 같은 유닛 컨베이어가 없으면 그리지 않는다.
    private static void AddExitSlide(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, Scene3DColor color, bool endBin = false)
    {
        var conveyor = context.Conveyors.FirstOrDefault(other => other.Item.UnitId == item.Item.UnitId &&
            (item.Item.Component?.MaterialConveyorId is not { } linked || other.Item.Id == linked));
        if (conveyor is null) return;

        if (endBin && context.ViewerDetails && conveyor.RotationDegrees == 0 && item.RotationDegrees == 0)
        {
            var side = Math.Sign(item.X - conveyor.X);
            var start = new Scene3DVertex(conveyor.X + side * (conveyor.Width / 2 - 4), conveyor.Y, 79);
            var end = new Scene3DVertex(item.X - side * (item.Width / 2 - 6), item.Y, item.BaseElevation + 49);
            var halfWidth = Math.Min(conveyor.Height - 16, item.Height - 8) / 2;
            if (halfWidth > 0 && Math.Abs(end.X - start.X) >= 8)
            {
                var a = start with { Y = start.Y - halfWidth };
                var b = start with { Y = start.Y + halfWidth };
                var c = end with { Y = end.Y + halfWidth };
                var d = end with { Y = end.Y - halfWidth };
                emit.Surface(color, a, b, c, d);
                emit.Surface(Rgb(0x90AB99), a, d, d with { Z = d.Z + 6 }, a with { Z = a.Z + 6 });
                emit.Surface(Rgb(0x90AB99), c, b, b with { Z = b.Z + 6 }, c with { Z = c.Z + 6 });
                return;
            }
        }

        var radians = -item.RotationDegrees * Math.PI / 180d;
        double dx = conveyor.X - item.X, dy = conveyor.Y - item.Y;
        var localX = dx * Math.Cos(radians) - dy * Math.Sin(radians);
        var localY = dx * Math.Sin(radians) + dy * Math.Cos(radians);
        var alongX = Math.Abs(localX) >= Math.Abs(localY);
        var sign = (alongX ? localX : localY) < 0 ? -1d : 1d;
        var length = alongX ? item.Width : item.Height;
        var half = length / 2;
        var halfSide = (alongX ? item.Height : item.Width) * 0.6 / 2;
        for (var i = 0; i < 4; i++)
        {
            var near = sign * (half + length * i / 4);
            var far = sign * (half + length * (i + 1) / 4);
            var upper = 46 + (80 - 46) * (i + 0.5) / 4;
            if (alongX) emit.Box(item.X + Math.Min(near, far), item.Y - halfSide, item.X + Math.Max(near, far), item.Y + halfSide, upper - 3, upper, color);
            else emit.Box(item.X - halfSide, item.Y + Math.Min(near, far), item.X + halfSide, item.Y + Math.Max(near, far), upper - 3, upper, color);
        }
    }

    // 투입·배출 표식(p2g): 반투명 면(알파 0.3)과 테두리 선을 그리고, 고르기용 1 mm 판은 그리지 않는 도형(IsPickOnly)이다. 같은 자리 제품과 색이 겹치지 않게 하기 위해서다.
    private static void AddMarker(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, Scene3DColor color, double? elevation = null)
    {
        var (back, front, floor) = GetMarkerSpan(item, context);
        floor = elevation ?? floor;
        double left = item.X - item.Width / 2, right = item.X + item.Width / 2;
        emit.Begin(item.Item.Id, item.X, item.Y, item.RotationDegrees);
        emit.Box(left, back, right, front, floor - 0.2, floor + 0.8, color, pickOnly: true);
        if (context.ViewerDetails && item.Item.Kind == LayoutItemKind.FeedPosition && item.Item.Component?.MaterialConveyorId is { } linkedId &&
            context.Conveyors.FirstOrDefault(belt => belt.Item.Id == linkedId && belt.Item.UnitId == item.Item.UnitId) is { } linkedBelt &&
            Math.Abs(Math.IEEERemainder(item.RotationDegrees - linkedBelt.RotationDegrees, 360)) < 0.001 && linkedBelt.Height > 8)
        {
            var (along, across) = InBeltCoordinates(linkedBelt, item.X, item.Y);
            if (Math.Abs(along) <= linkedBelt.Width / 2 && Math.Abs(across) <= linkedBelt.Height / 2)
                (back, front) = (item.Y - across - linkedBelt.Height / 2 + 4, item.Y - across + linkedBelt.Height / 2 - 4);
        }
        if (!context.ViewerDetails) emit.Quad(left, back, right, front, floor + 0.5, color, 0.3f);
        if (!context.ViewerDetails && (item.Item.Kind != LayoutItemKind.FeedPosition || floor > 0))
        {
            emit.Outline(left, back, right, front, floor + 1, color);
            return;
        }

        // R5N3: 컨베이어에 연결되지 않은 투입 위치는 바닥 높이의 점선 사각형이고 앞쪽에 안내 글자를 단다.
        void Dashed(double ax, double ay, double bx, double by) => DashedSegment(emit, ax, ay, bx, by, floor + 1, color);
        Dashed(left, back, right, back);
        Dashed(right, back, right, front);
        Dashed(right, front, left, front);
        Dashed(left, front, left, back);
        if (item.Item.Kind != LayoutItemKind.FeedPosition || AppliedMaterialCarrier(item, context) is not null || (MaterialFlowRuntimeProviders.IsAvailable && item.Item.Component?.MaterialSlots is not null)) return;
        emit.Markers.Add(new Scene3DMarker($"{item.Item.Id}:no-conveyor", item.Item.Id, OpenVisionLanguageService.T("Scene.MaterialPositionUnlinked"), item.X, front, floor + 1));
    }

    // shortcut: UnitSequenceGenerator.GripToolDevice(private, 유닛 부품 목록을 쥔 인스턴스 메서드) 판정 복사본이다. 같은 유닛 로봇 Tool이 프리셋과 맞으면(vacuum ↔ IsVacuum, gripper ↔ 그 밖) 도구다. 공용 정적 판정이 나오면 그것을 읽는다.
    private static bool IsGripToolCylinder(MachineSceneViewport.LayoutRenderItem item, string? preset, BuildContext context) =>
        preset is "vacuum" or "gripper"
        && context.All.Any(robot => robot.Item.Kind == LayoutItemKind.Robot && robot.Item.UnitId == item.Item.UnitId
            && MachineSceneViewport.EquipmentDevice(robot, context.Devices)?.Robot is { } definition && definition.IsVacuum == (preset == "vacuum"));

    // 실린더(p2g): 평면 · 사선(VP:2179 GetSchematicVolumes의 PneumaticCylinder 행)과 같은 로컬 틀이다. 로컬 x = 회전한 Width 방향, 로컬 y = Height 방향, 원점은 부품 중심.
    // 몸체 x -W/2 ~ -W/2 + W·38/58, 로드는 몸체 끝에서 W·12/58 + 진행률 × 행정(깊이 H·8/32), 미는 판은 로드 끝에서 두께 W·8/58(깊이 H·27/32). 높이 z는 장비 경로 mm 그대로다.
    // shortcut: 미는 방향(B-D7)은 결정 대기라 평면 · 사선과 같게 로컬 +x로 둔다. 결정이 나면 이 방향만 바꾼다.
    private static void AddCylinder(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, DeviceDefinition? device, string? preset, Scene3DPalette palette)
    {
        double width = item.Width, depth = item.Height, left = item.X - width / 2, back = item.Y - depth / 2, front = item.Y + depth / 2;
        double bodyEnd = left + width * 38 / 58, progress = Math.Clamp(item.MotionProgress ?? 0, 0, 1), stroke = device?.Cylinder?.Stroke ?? 60;
        double tip = bodyEnd + width * 12 / 58 + progress * stroke;
        double plateBack = back + depth * 2 / 32, plateFront = back + depth * 29 / 32, thickness = width * 8 / 58;
        emit.Begin(item.Item.Id, item.X, item.Y, item.RotationDegrees);
        if (context.ViewerDetails && preset == "pusher")
        {
            var bodyColor = item.CylinderState switch { PneumaticCylinderState.Fault => palette.Fault, PneumaticCylinderState.Extended => palette.On, _ => Rgb(0x70D9C5) };
            emit.Box(item.X - 34, item.Y - 24, item.X + 34, item.Y + 24, 0, 3, Rgb(0x8FA4B4), support: true);
            emit.Box(item.X - 29, item.Y - 19, item.X + 29, item.Y + 19, 3, 64, Rgb(0x8FA4B4), support: true);
            // 부품 모델 cylinder-pusher: 원점 = 몸체 앞면의 로드 축(로컬 x + 30, z 85). 로드는 travel만큼 늘고 미는 판은 travel만큼 간다(코드 모델과 같은 자리).
            var referenceTip = item.X + 30 + progress * stroke;
            emit.Covering = emit.Mesh("cylinder-pusher", item.X + 30, item.Y, 85, 0, 1, 1, 1, PartColors(bodyColor, palette, Rgb(0xE2C46F)),
                new Dictionary<string, double>(StringComparer.Ordinal) { ["travel"] = progress * stroke });
            emit.Box(item.X - 30, item.Y - 20, item.X + 30, item.Y + 20, 64, 92, bodyColor);
            emit.Box(item.X + 30, item.Y - 5, referenceTip, item.Y + 5, 81, 89, Rgb(0xC7D3D8));
            emit.Box(referenceTip, item.Y - 26, referenceTip + 6, item.Y + 26, 76, 94, Rgb(0xE2C46F));
            emit.Covering = false;
            AddPusherGuides(emit, item, context, item.X + 30, item.X + 30 + stroke, progress);
            AddPusherSelectionLabel(emit, item, context, item.X - 30, item.X + 36 + stroke, stroke);
            return;
        }
        // spec5 820: 받침 기둥은 장치 중심(item.X) 기준 X ±6, 색 #94aabd다.
        emit.Box(item.X - 6, item.Y - 6, item.X + 6, item.Y + 6, 0, 82, CylinderPole, support: true);
        // R6C5: 컨베이어 뒤쪽 푸셔의 받침 기둥은 벨트에 가려지므로 깊이 시험 없는 반투명 받침을 한 번 더 그린다.
        // shortcut: 회전 0인 푸셔 · 컨베이어만 본다(회전한 발자국은 세계 Y 범위가 달라서). 회전 푸셔가 가려지면 그때 넓힌다.
        if (preset is not ("stopper" or "clamp" or "gripper" or "vacuum") && item.RotationDegrees == 0
            && context.All.Any(belt => belt.Item.Kind == LayoutItemKind.Conveyor && belt.RotationDegrees == 0 && Math.Abs(item.X - belt.X) <= belt.Width / 2 && item.Y < belt.Y - belt.Height / 2))
            emit.Overlays.Add(new Scene3DOverlayBox(item.Item.Id, item.X, item.Y, 41, 12, 12, 82, CylinderPole, PusherSupportOverlayAlpha));
        var stateColor = item.CylinderState switch
        {
            PneumaticCylinderState.Fault => palette.Fault,
            PneumaticCylinderState.Extended => palette.On,
            _ => Rgb(0x70D9C5)
        };
        // 부품 모델(cylinder-plate · -stopper · -clamp · -gripper · -vacuum): 원점 = 몸체 앞면의 로드 축(로컬 bodyEnd, z 94), 작성 크기 58 x 32 기준으로 X · Y를 늘인다.
        // 로드 · 끝 도구는 travel(진행률 × 행정, 모델 단위)만큼, 손가락은 open(닫힘에서 벌어진 양), 노즐 · 패드는 drop(내려간 양)만큼 움직인다. 아래 상자들은 고르기 · 범위에만 남는다.
        double scaleX = width / 58, scaleY = depth / 32, drop = 72 - Math.Max(3, 72 - progress * stroke);
        var tool = preset switch { "vacuum" => "cylinder-vacuum", "stopper" => "cylinder-stopper", "clamp" => "cylinder-clamp", "gripper" => "cylinder-gripper", _ => "cylinder-plate" };
        var toolColor = Rgb(preset switch { "stopper" => 0xF08A1C, "vacuum" => item.CylinderState == PneumaticCylinderState.Extended ? 0x14B8A6 : 0x6B7280, _ => 0xE2C46F });
        emit.Covering = scaleX > 0 && scaleY > 0 && emit.Mesh(tool, bodyEnd, item.Y, 94, 0, scaleX, scaleY, 1, PartColors(stateColor, palette, toolColor),
            new Dictionary<string, double>(StringComparer.Ordinal) { ["travel"] = progress * stroke / scaleX, ["open"] = 9.6 * (1 - progress), ["drop"] = drop });
        emit.Box(left, back, bodyEnd, front, 82, 110, stateColor);
        // 프리셋별 끝 모양(p2e C3). vacuum은 로드와 판 대신 몸체 끝 아래로 내려가는 노즐과 패드다. 모르는 프리셋은 지금 모습(미는 판)이다.
        if (preset == "vacuum")
        {
            double nozzleBottom = Math.Max(3, 72 - progress * stroke), nozzleX = bodyEnd + width * 4 / 58;
            emit.Box(nozzleX - width * 3 / 58, item.Y - depth * 3 / 32, nozzleX + width * 3 / 58, item.Y + depth * 3 / 32, nozzleBottom, 82, Rgb(0xC7D3D8));
            emit.Box(nozzleX - width * 10 / 58, item.Y - depth * 10 / 32, nozzleX + width * 10 / 58, item.Y + depth * 10 / 32, nozzleBottom - 3, nozzleBottom, Rgb(item.CylinderState == PneumaticCylinderState.Extended ? 0x14B8A6 : 0x6B7280));
            emit.Covering = false;
            return;
        }

        emit.Box(bodyEnd, item.Y - depth * 4 / 32, tip, item.Y + depth * 4 / 32, 90, 98, Rgb(0xC7D3D8));
        var coveredTool = emit.Covering;
        emit.Covering = false;
        if (preset is not ("stopper" or "clamp" or "gripper"))
        {
            AddPusherGuides(emit, item, context, bodyEnd, bodyEnd + width * 12 / 58 + stroke, progress);
            // R495 ⑨: 푸셔를 고르면 밀어내는 방향 · 전진 거리 글자 하나(전진 끝 판 앞면까지를 몸체로 본다). vacuum은 위에서 이미 반환했다.
            AddPusherSelectionLabel(emit, item, context, left, bodyEnd + width * 12 / 58 + stroke + thickness, stroke);
        }

        emit.Covering = coveredTool;
        switch (preset)
        {
            case "stopper":
                // 막이(R5ZU4 / R5ZU7, 시안 stopper box): 미는 방향 tip ~ tip + 30, 옆 품목 Y ± 8, 높이 ry - 9 ~ ry + 26, 주황 #F08A1C.
                // shortcut: 작업물 높이를 모르면 10 mm로 본다(시안 ry), 장면에 높이가 들어오면 그 값을 쓴다
                const double stopperRy = 80 + 10 / 2d;
                emit.Box(tip, item.Y - 8, tip + 30, item.Y + 8, stopperRy - 9, stopperRy + 26, Rgb(0xF08A1C));
                break;
            case "clamp":
                emit.Box(tip, plateBack, tip + width * 5 / 58, plateFront, 84, 106, Rgb(0x9AA5AE));
                emit.Box(tip + width * 5 / 58, item.Y - (plateFront - plateBack) * 22 / 52, tip + thickness, item.Y + (plateFront - plateBack) * 22 / 52, 86, 104, Rgb(0x2B2F36));
                break;
            case "gripper":
                // 진행률 1이 닫힘이다. 손가락은 깊이 방향으로 벌어지고, 가운데 간격은 0.4H × (0.25 + 0.75 × (1 - 진행률)), 손가락 깊이 0.1H.
                var fingerOffset = depth * 0.4 * (0.25 + 0.75 * (1 - progress));
                foreach (var side in new[] { -1, 1 }) emit.Box(tip, item.Y + side * fingerOffset - depth * 0.05, tip + thickness, item.Y + side * fingerOffset + depth * 0.05, 84, 106, Rgb(0xE2C46F));
                break;
            default:
                emit.Box(tip, plateBack, tip + thickness, plateFront, 84, 106, Rgb(0xE2C46F));
                break;
        }

        emit.Covering = false;
    }

    // R5R6: 축에 단 카메라(스테이지에 걸린 것)는 축 시작 · 끝 위치의 기둥 꼭대기(머리 윗면 + 10)와 이름표 여유(+60)를 맞춤 범위에 넣는다. 축 한계가 없으면 0 ~ 0이다.
    private static void AddCameraFitPoints(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context)
    {
        var device = MachineSceneViewport.EquipmentDevice(item, context.Devices);
        var camera = device?.Camera;
        if (GetCameraPlacement(item, camera, context).Stage?.BehaviorBindingId is not { } axisId) return;
        var axis = context.Axes.FirstOrDefault(candidate => candidate.Id == axisId);
        var lens = GetLensHeight(item, device);
        var top = (camera?.Geometry?.View ?? CameraViewDirection.Top) switch
        {
            CameraViewDirection.Top => lens + 34,
            CameraViewDirection.Bottom => lens,
            _ => Math.Max(lens, 50) + 17
        };
        var basePositions = GetAxisPositions(context);
        var start = axis?.SoftLimitMin ?? 0;
        foreach (var position in new[] { start, axis?.SoftLimitMax ?? start })
        {
            var placement = GetCameraPlacement(item, camera, context, id => id == axisId ? position : basePositions(id));
            emit.FitPoints.Add((placement.StageX, placement.StageY, top + 10));
            emit.FitPoints.Add((placement.StageX, placement.StageY, top + 10 + CameraFitLabelMargin));
        }
    }

    // R5ZU8 (1)(2) · R6C5: 컨베이어 라인(회전 테이블 · 로봇 없는 유닛)에서 같은 유닛에 NG 배출 박스가 있는 푸셔의 안내.
    // (1) 물러나 있으면 몸체 앞(bodyEnd)에서 전진 끝(fullTip)까지 점선 막대 자리. (2) 푸셔 앞 끝(전진 끝 판 앞면)에서 박스 가까운 가장자리까지 미는 방향 화살표(박스와 X 차이 40 mm 안, 박스가 앞에 있을 때).
    // 화살표 글자는 벨트 앞 가장자리와 박스 사이 빈 바닥(벨트가 화살표 끝 안이면 화살표 가운데) 옆에 단다. 미는 방향은 AddCylinder와 같은 로컬 +x다. 지금 호출 위치의 Begin(회전 · 기준점)을 그대로 쓴다.
    private static void AddPusherGuides(Emitter emit, MachineSceneViewport.LayoutRenderItem item, BuildContext context, double bodyEnd, double fullTip, double progress)
    {
        var unit = context.All.Where(part => part.Item.UnitId == item.Item.UnitId).ToArray();
        if (unit.Any(part => part.Item.Kind is LayoutItemKind.RotaryStage or LayoutItemKind.Robot)) return;
        var belt = unit.FirstOrDefault(part => part.Item.Kind == LayoutItemKind.Conveyor);
        var boxes = unit.Where(part => part.Item.Kind == LayoutItemKind.ExitPosition && part.Item.Component?.MaterialRoute == "NG").ToArray();
        if (belt is null || boxes.Length == 0) return;
        var rod = Rgb(0x7C8B96);
        var halfRod = item.Height * 4 / 32;
        if (context.ViewerDetails && progress < 0.99)
        {
            var currentTip = bodyEnd + (fullTip - bodyEnd) * progress;
            var guide = Rgb(0x2F9E8F);
            DashedSegment(emit, currentTip, item.Y, fullTip, item.Y, 85, guide, 3);
            emit.Segment(fullTip, item.Y - 14, fullTip, item.Y + 14, 85, guide, 2);
        }
        else if (!context.ViewerDetails && progress < 0.01)
        {
            const double z = 98.5;
            DashedSegment(emit, bodyEnd, item.Y - halfRod, fullTip, item.Y - halfRod, z, rod);
            DashedSegment(emit, fullTip, item.Y - halfRod, fullTip, item.Y + halfRod, z, rod);
            DashedSegment(emit, fullTip, item.Y + halfRod, bodyEnd, item.Y + halfRod, z, rod);
            DashedSegment(emit, bodyEnd, item.Y + halfRod, bodyEnd, item.Y - halfRod, z, rod);
        }

        // 세계 좌표에서 미는 방향 단위벡터와, 박스(회전 포함)가 그 방향으로 차지하는 반길이.
        var radians = item.RotationDegrees * Math.PI / 180d;
        double cosine = Math.Cos(radians), sine = Math.Sin(radians);
        double HalfAlong(MachineSceneViewport.LayoutRenderItem part)
        {
            var relative = radians - part.RotationDegrees * Math.PI / 180d;
            return part.Width / 2 * Math.Abs(Math.Cos(relative)) + part.Height / 2 * Math.Abs(Math.Sin(relative));
        }

        double Along(MachineSceneViewport.LayoutRenderItem part) => (part.X - item.X) * cosine + (part.Y - item.Y) * sine;
        var restingFront = context.ViewerDetails ? bodyEnd + 6 - item.X : bodyEnd + item.Width * 20 / 58 - item.X;
        var target = boxes.Where(box => Math.Abs(box.X - item.X) <= PushArrowXTolerance && Along(box) - HalfAlong(box) - restingFront >= PushArrowHead * 2)
            .OrderBy(box => Along(box)).FirstOrDefault();
        if (target is null) return;
        var near = Along(target) - HalfAlong(target) - (context.ViewerDetails ? 4 : 0);
        // 긴 행정이 박스 가장자리 안까지 닿아도 정지 상태의 푸셔에서 박스까지 안내 화살표는 남긴다.
        var front = Math.Min(fullTip + (context.ViewerDetails ? 0 : item.Width * 8 / 58) - item.X, near - PushArrowHead * 3);
        double startX = item.X + front, endX = item.X + near;
        var arrow = Rgb(context.ViewerDetails ? 0x2F9E8F : 0xC9B46A);
        var arrowHeight = context.ViewerDetails ? 85 : PushArrowHeight;
        if (context.ViewerDetails) DashedSegment(emit, startX, item.Y, endX, item.Y, arrowHeight, arrow, 3);
        else emit.Segment(startX, item.Y, endX, item.Y, arrowHeight, arrow, 2);
        emit.Segment(endX, item.Y, endX - PushArrowHead, item.Y - PushArrowHeadHalf, arrowHeight, arrow, context.ViewerDetails ? 3 : 2);
        emit.Segment(endX, item.Y, endX - PushArrowHead, item.Y + PushArrowHeadHalf, arrowHeight, arrow, context.ViewerDetails ? 3 : 2);
        var beltFront = Along(belt) + HalfAlong(belt);
        var onFloor = beltFront < near - PushArrowHead * 2;
        var at = context.ViewerDetails && beltFront + 15 > front && beltFront + 15 < near - 10 ? beltFront + 15 : onFloor ? (Math.Max(beltFront, front) + near) / 2 : (front + near) / 2;
        emit.Markers.Add(new Scene3DMarker(item.Item.Id + PusherDirectionMarkerSuffix, item.Item.Id, string.Format(OpenVisionLanguageService.T("Scene.View3DPusherDirectionTo", "푸셔 미는 방향 ▶ {0}", "Pusher push direction ▶ {0}"), GetPartLabel(target, context)),
            item.X + cosine * at - sine * (context.ViewerDetails ? 100 : PushLabelSideOffset), item.Y + sine * at + cosine * (context.ViewerDetails ? 100 : PushLabelSideOffset), context.ViewerDetails ? 101 : onFloor ? 1 : 81.5));
    }

    // 실행의 XY 판정 영역은 바닥 또는 컨베이어에 표시한다. 측면 광선과 시야 면은 설정한 렌즈-제품 거리에서 그린다.
    private static void AddCameraViews(Emitter emit, MachineSceneViewport.LayoutRenderItem[] all, BuildContext context)
    {
        foreach (var item in all.Where(item => item.Item.Kind == LayoutItemKind.Camera))
        {
            var device = MachineSceneViewport.EquipmentDevice(item, context.Devices);
            var camera = device?.Camera;
            var view = camera?.Geometry?.View ?? CameraViewDirection.Top;
            var placement = GetCameraPlacement(item, camera, context);
            var cameraX = placement.X;
            var fovWidth = camera?.Geometry?.FieldOfViewWidth ?? camera?.NumericalInput?.FieldOfView ?? 120;
            var fovHeight = camera?.Geometry?.FieldOfViewHeight ?? camera?.NumericalInput?.FieldOfViewHeight ?? fovWidth;
            // 시야 가운데 Y는 ResolveCameraPosition 그대로(CenterY + 스테이지 Y 이동).
            var fovY = placement.FieldY;
            var z = IsInsideConveyor(context, cameraX, fovY) ? 81.5 : 1.5;
            var head = GetCameraColor(camera, item.Item.Component?.Preset);
            var selected = context.SelectedId == item.Item.Id;
            var background = context.Palette.Background ?? Background;
            var color = selected || context.ViewerDetails ? head : new Scene3DColor(head.R * 0.35f + background.R * 0.65f, head.G * 0.35f + background.G * 0.65f, head.B * 0.35f + background.B * 0.65f);
            var width = selected ? 2f : context.ViewerDetails ? 1.2f : 1;
            emit.Begin(item.Item.Id);
            double left = cameraX - fovWidth / 2, right = cameraX + fovWidth / 2, back = fovY - fovHeight / 2, front = fovY + fovHeight / 2;
            // 시안 시야는 점선이다(사각형 "6 4", 렌즈선 "2 4"). 그리기만 바꾸고 고르기 · 도형 수에는 관여하지 않는다.
            DashedLine(emit, left, back, z, right, back, z, color, width);
            DashedLine(emit, right, back, z, right, front, z, color, width);
            DashedLine(emit, right, front, z, left, front, z, color, width);
            DashedLine(emit, left, front, z, left, back, z, color, width);
            var (headHalfW, headHalfD) = GetCameraHeadHalfSize(item);
            var lens = GetLensPoint(view, cameraX, placement.HeadY, GetLensHeight(item, device), headHalfW, headHalfD);
            if (view is CameraViewDirection.Top or CameraViewDirection.Bottom)
            {
                DashedLine(emit, lens.X, lens.Y, lens.Z, left, back, z, color, width);
                DashedLine(emit, lens.X, lens.Y, lens.Z, right, front, z, color, width);
                continue;
            }

            if (camera?.Geometry?.Wd is not { } distance || !double.IsFinite(distance) || distance <= 0) continue;
            var (dx, dy) = GetViewDirection(view);
            var centerX = lens.X + dx * distance;
            var centerY = lens.Y + dy * distance;
            var sideX = -dy * fovWidth / 2;
            var sideY = dx * fovWidth / 2;
            var low = lens.Z - fovHeight / 2;
            var high = lens.Z + fovHeight / 2;
            var a = (X: centerX - sideX, Y: centerY - sideY);
            var b = (X: centerX + sideX, Y: centerY + sideY);
            DashedLine(emit, a.X, a.Y, low, b.X, b.Y, low, color, width);
            DashedLine(emit, b.X, b.Y, low, b.X, b.Y, high, color, width);
            DashedLine(emit, b.X, b.Y, high, a.X, a.Y, high, color, width);
            DashedLine(emit, a.X, a.Y, high, a.X, a.Y, low, color, width);
            DashedLine(emit, lens.X, lens.Y, lens.Z, a.X, a.Y, low, color, width);
            DashedLine(emit, lens.X, lens.Y, lens.Z, b.X, b.Y, high, color, width);
        }
    }

    // 3차원 점선(조각 UnconnectedDashLength, 간격 UnconnectedDashGap). 선 길이가 0이면 그리지 않는다.
    private static void DashedLine(Emitter emit, double ax, double ay, double az, double bx, double by, double bz, Scene3DColor color, float width)
    {
        double dx = bx - ax, dy = by - ay, dz = bz - az, length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (length < 1e-9) return;
        for (var at = 0d; at < length; at += UnconnectedDashLength + UnconnectedDashGap)
        {
            double from = at / length, to = Math.Min(at + UnconnectedDashLength, length) / length;
            emit.Lines.Add(new Scene3DLine(ax + dx * from, ay + dy * from, az + dz * from, ax + dx * to, ay + dy * to, az + dz * to, color, width));
        }
    }

    /// <summary>도형·선·면을 모으는 작은 도우미. Begin의 기준점·회전은 컨베이어처럼 몸체 중심으로 도는 부품에만 쓴다.</summary>
    private sealed class Emitter
    {
        private string _partId = string.Empty;
        private double _pivotX, _pivotY, _rotation;

        public List<Scene3DShape> Shapes { get; } = [];
        public List<Scene3DLine> Lines { get; } = [];
        public List<Scene3DQuad> Quads { get; } = [];
        public List<Scene3DOverlayBox> Overlays { get; } = [];
        public List<Scene3DMarker> Markers { get; } = [];
        public List<(double X, double Y, double Z)> FitPoints { get; } = [];
        public List<Scene3DArmOverlap> ArmOverlaps { get; } = [];
        public List<Scene3DMotionSource> Motions { get; } = [];
        public List<Scene3DMeshInstance> Meshes { get; } = [];
        public Dictionary<string, Scene3DModel.CameraMount>? CameraMounts { get; set; }
        public Scene3DTeachingTravel? TeachingTravel { get; set; }

        /// <summary>부품 모델 · 코드 세부를 놓을지(GL 장면 Build만 true). false면 Mesh · Detail은 아무것도 하지 않고 false다.</summary>
        public bool AllowMeshes { get; init; }

        /// <summary>true인 동안 내보내는 상자 · 원기둥은 IsModelCovered(모델이 대신 그림)다. 모델을 놓았을 때만 켠다.</summary>
        public bool Covering { get; set; }

        public void Begin(string partId, double pivotX = 0, double pivotY = 0, double rotation = 0) => (_partId, _pivotX, _pivotY, _rotation) = (partId, pivotX, pivotY, rotation);

        /// <summary>
        /// Blender 부품 모델을 로컬 (x, y, z)에 놓는다(Begin의 기준점 · 회전을 적용하고, extraRotation은 Begin 회전에 더한다). 배율은 부품 틀 기준이다.
        /// 모델이 꺼졌거나 없으면 아무것도 놓지 않고 false다(부르는 쪽은 코드 도형을 덮지 않는다).
        /// </summary>
        public bool Mesh(string key, double x, double y, double z, double extraRotation, double scaleX, double scaleY, double scaleZ,
            IReadOnlyDictionary<string, Scene3DColor> colors, IReadOnlyDictionary<string, double>? parameters = null)
        {
            if (!AllowMeshes || Scene3DPartModelLibrary.Get(key) is not { } asset) return false;
            var (wx, wy) = Rotate(x, y);
            Meshes.Add(new Scene3DMeshInstance(_partId, asset, wx, wy, z, _rotation + extraRotation, scaleX, scaleY, scaleZ, colors, parameters));
            return true;
        }

        /// <summary>코드 세부(단위 상자 · 단위 롤러)를 가운데 로컬 (x, y, z), 크기 (sizeX, sizeY, sizeZ)로 놓는다. 고르기 · 범위에는 들어가지 않는 그림 전용이다.</summary>
        public bool Detail(Scene3DMeshAsset unit, double x, double y, double z, double sizeX, double sizeY, double sizeZ, Scene3DColor color, double extraRotation = 0)
        {
            if (!AllowMeshes) return false;
            var (wx, wy) = Rotate(x, y);
            Meshes.Add(new Scene3DMeshInstance(_partId, unit, wx, wy, z, _rotation + extraRotation, sizeX, sizeY, sizeZ, new Dictionary<string, Scene3DColor>(StringComparer.Ordinal) { ["ovl.body"] = color }));
            return true;
        }

        /// <summary>코드 세부 상자(Box와 같은 인수 꼴).</summary>
        public bool DetailBox(double left, double back, double right, double front, double bottom, double upper, Scene3DColor color) =>
            Detail(Scene3DPartModelLibrary.UnitBox, (left + right) / 2, (back + front) / 2, (bottom + upper) / 2, right - left, front - back, upper - bottom, color);

        public void Box(double left, double back, double right, double front, double bottom, double upper, Scene3DColor color, bool support = false, bool pickOnly = false, bool excludeFromFit = false)
        {
            var (x, y) = Rotate((left + right) / 2, (back + front) / 2);
            Shapes.Add(new Scene3DShape(_partId, Scene3DShapeKind.Box, x, y, (bottom + upper) / 2, right - left, front - back, upper - bottom, _rotation, color, support, pickOnly) { ExcludeFromFit = excludeFromFit, IsModelCovered = Covering });
        }

        public void Quad(double left, double back, double right, double front, double z, Scene3DColor color, float alpha)
        {
            var (x, y) = Rotate((left + right) / 2, (back + front) / 2);
            double halfX = (right - left) / 2, halfY = (front - back) / 2;
            Quads.Add(new Scene3DQuad(_partId, x - halfX, y - halfY, x + halfX, y + halfY, z, color, alpha, _rotation));
        }

        public void Surface(Scene3DColor color, params Scene3DVertex[] corners)
        {
            for (var index = 0; index < corners.Length; index++)
            {
                var (x, y) = Rotate(corners[index].X, corners[index].Y);
                corners[index] = corners[index] with { X = x, Y = y };
            }
            Quads.Add(new(_partId, 0, 0, 0, 0, 0, color, 1, Corners: corners));
        }

        // 모션 원천(가운데 좌표는 Begin의 회전을 적용하고, 회전각은 그대로 넘긴다).
        public void Motion(bool isConveyor, double centerX, double centerY, double z, double width, double height, double direction = 1)
        {
            var (x, y) = Rotate(centerX, centerY);
            Motions.Add(new Scene3DMotionSource(isConveyor, x, y, z, width, height, _rotation, direction));
        }

        public void Cylinder(double centerX, double centerY, double diameter, double bottom, double upper, Scene3DColor color, bool support = false)
        {
            var (x, y) = Rotate(centerX, centerY);
            Shapes.Add(new Scene3DShape(_partId, Scene3DShapeKind.Cylinder, x, y, (bottom + upper) / 2, diameter, diameter, upper - bottom, _rotation, color, support) { IsModelCovered = Covering });
        }

        public void Segment(double x0, double y0, double x1, double y1, double z, Scene3DColor color, float width = 1)
        {
            var (ax, ay) = Rotate(x0, y0);
            var (bx, by) = Rotate(x1, y1);
            Lines.Add(new Scene3DLine(ax, ay, z, bx, by, z, color, width));
        }

        public void Outline(double left, double back, double right, double front, double z, Scene3DColor color, float width = 1)
        {
            Segment(left, back, right, back, z, color, width);
            Segment(right, back, right, front, z, color, width);
            Segment(right, front, left, front, z, color, width);
            Segment(left, front, left, back, z, color, width);
        }

        private (double X, double Y) Rotate(double x, double y)
        {
            if (_rotation == 0) return (x, y);
            var radians = _rotation * Math.PI / 180d;
            double cosine = Math.Cos(radians), sine = Math.Sin(radians), dx = x - _pivotX, dy = y - _pivotY;
            return (_pivotX + dx * cosine - dy * sine, _pivotY + dx * sine + dy * cosine);
        }
    }

    // 바닥 격자는 판(MinZ) 아래 0.5에 둔다. 이미 만든 선(판 격자·카메라 시야 등)은 앞에 그대로 둔다.
    private static List<Scene3DLine> CreateFloorGrid(List<Scene3DShape> shapes, List<Scene3DLine> existing)
    {
        var lines = new List<Scene3DLine>(existing);
        if (shapes.Count == 0) return lines;
        var bounds = new Scene3DModel(shapes, []).Bounds;
        var floor = bounds.MinZ - 0.5;
        var x0 = Math.Floor((bounds.MinX - GridMargin) / GridSpacing) * GridSpacing;
        var x1 = Math.Ceiling((bounds.MaxX + GridMargin) / GridSpacing) * GridSpacing;
        var y0 = Math.Floor((bounds.MinY - GridMargin) / GridSpacing) * GridSpacing;
        var y1 = Math.Ceiling((bounds.MaxY + GridMargin) / GridSpacing) * GridSpacing;
        for (var x = x0; x <= x1; x += GridSpacing) lines.Add(new Scene3DLine(x, y0, floor, x, y1, floor, GridColor));
        for (var y = y0; y <= y1; y += GridSpacing) lines.Add(new Scene3DLine(x0, y, floor, x1, y, floor, GridColor));
        return lines;
    }
}
