using System.Numerics;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>한 노드의 삼각형 묶음. Role은 glTF 재질 이름(ovl.body, ovl.dark …)이고 색은 장면이 인스턴스마다 정한다.</summary>
internal sealed record Scene3DMeshPrimitive(int Node, string Role, int IndexStart, int IndexCount);

/// <summary>노드 움직임 종류. 값은 인스턴스 매개변수(ovl_param 이름)에서 읽는다(mm 또는 도).</summary>
internal enum Scene3DNodeMotion
{
    None,
    /// <summary>축 방향으로 값만큼 옮긴다.</summary>
    Translate,
    /// <summary>노드 원점을 지나는 축으로 값(도)만큼 돌린다.</summary>
    Rotate,
    /// <summary>노드 원점에서 축 방향 길이를 쉼 길이(Rest) + 값으로 늘인다(실린더 로드처럼 길이가 바뀌는 막대).</summary>
    Stretch
}

/// <summary>
/// glTF 노드 하나. 꼭짓점은 이미 부품 틀(레이아웃 mm, 바닥 XY, 위 Z)의 쉼 자세로 구워져 있다.
/// Pivot은 쉼 자세의 노드 원점, Axis는 움직임 방향(부호 포함), Parent는 부모 노드 번호(없으면 -1)다.
/// </summary>
internal sealed record Scene3DMeshNode(string Name, int Parent, Scene3DNodeMotion Motion, Vector3 Axis, Vector3 Pivot, string? Param, double Rest);

/// <summary>
/// 역할: 부품 모델 하나(노드 · 재질 역할별 삼각형 묶음 · 꼭짓점)의 불변 자료(WPF · GL 타입 없음).
/// 흐름: Scene3DGlbReader가 .glb에서, Scene3DPartModelLibrary가 코드 단위 도형으로 만들고, Scene3DModelBuilder가 인스턴스로 놓고,
/// Scene3DMeshRenderer가 문맥마다 한 번 GPU에 올려 그린다.
/// 상태: 생성 뒤 바뀌지 않는다. NodeMatrix는 인스턴스 매개변수로 그때그때 계산한다.
/// </summary>
internal sealed class Scene3DMeshAsset
{
    public required string Key { get; init; }
    public required Scene3DMeshNode[] Nodes { get; init; }
    public required Scene3DMeshPrimitive[] Primitives { get; init; }
    /// <summary>부품 틀의 위치(3) + 법선(3) float를 번갈아 담는다.</summary>
    public required float[] Vertices { get; init; }
    public required uint[] Indices { get; init; }
    public int TriangleCount => Indices.Length / 3;

    /// <summary>쉼 자세의 꼭짓점 범위(부품 틀).</summary>
    public (Vector3 Min, Vector3 Max) Bounds
    {
        get
        {
            if (_bounds is { } known) return known;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var index = 0; index + 2 < Vertices.Length; index += 6)
            {
                var point = new Vector3(Vertices[index], Vertices[index + 1], Vertices[index + 2]);
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }

            _bounds = (min, max);
            return _bounds.Value;
        }
    }

    private (Vector3 Min, Vector3 Max)? _bounds;

    public IEnumerable<string> Roles => Primitives.Select(primitive => primitive.Role).Distinct(StringComparer.Ordinal);

    /// <summary>노드의 행 벡터 행렬(부품 틀). 자기 움직임을 먼저, 그다음 조상 노드의 움직임을 차례로 곱한다.</summary>
    public Matrix4x4 NodeMatrix(int index, IReadOnlyDictionary<string, double>? parameters)
    {
        var matrix = Matrix4x4.Identity;
        if (parameters is null || parameters.Count == 0) return matrix;
        for (var node = index; node >= 0; node = Nodes[node].Parent)
            matrix *= Motion(Nodes[node], parameters);
        return matrix;
    }

    private static Matrix4x4 Motion(Scene3DMeshNode node, IReadOnlyDictionary<string, double> parameters)
    {
        if (node.Motion == Scene3DNodeMotion.None || node.Param is null || !parameters.TryGetValue(node.Param, out var value) || !double.IsFinite(value))
            return Matrix4x4.Identity;
        switch (node.Motion)
        {
            case Scene3DNodeMotion.Translate:
                return Matrix4x4.CreateTranslation(node.Axis * (float)value);
            case Scene3DNodeMotion.Rotate:
                return Matrix4x4.CreateTranslation(-node.Pivot) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(node.Axis), (float)(value * Math.PI / 180))
                    * Matrix4x4.CreateTranslation(node.Pivot);
            default:
                if (node.Rest <= 0) return Matrix4x4.Identity;
                // 길이 = 쉼 길이 + 값. 0보다 짧아지지 않게 아주 작은 길이에서 멈춘다.
                var factor = (float)Math.Max(1e-3, (node.Rest + value) / node.Rest);
                var axis = Vector3.Abs(node.Axis);
                var scale = new Vector3(axis.X > 0.5f ? factor : 1, axis.Y > 0.5f ? factor : 1, axis.Z > 0.5f ? factor : 1);
                return Matrix4x4.CreateTranslation(-node.Pivot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(node.Pivot);
        }
    }
}

/// <summary>
/// 장면에 놓은 부품 모델 하나. (X, Y, Z)는 부품 원점의 레이아웃 mm, 회전은 Z축 둘레(레이아웃 X에서 Y 쪽이 양), 크기는 부품 틀 기준 배율이다.
/// Colors는 재질 역할 → 색, Parameters는 노드 움직임 값(ovl_param 이름 → mm 또는 도)이다. PartId는 효과(불투명도 · 들어올림)를 찾는 부품 id다.
/// </summary>
internal sealed record Scene3DMeshInstance(string PartId, Scene3DMeshAsset Asset, double X, double Y, double Z, double RotationDegrees,
    double ScaleX, double ScaleY, double ScaleZ, IReadOnlyDictionary<string, Scene3DColor> Colors, IReadOnlyDictionary<string, double>? Parameters = null);
