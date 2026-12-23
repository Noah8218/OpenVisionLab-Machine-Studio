using System.IO;
using System.Numerics;
using System.Text.Json;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 역할: 부품 모델용 최소 glTF 2.0 바이너리(.glb) 읽기. 노드(TRS · 행렬 · 자식 · extras)와 삼각형 메시(POSITION · NORMAL · 색인 · 재질 이름)만 읽는다.
/// 흐름: tools\blender\*.py가 만든 파일을 Scene3DPartModelLibrary가 넘기면, 꼭짓점을 부품 틀(레이아웃 mm, 위 Z)의 쉼 자세로 구워 Scene3DMeshAsset을 만든다.
/// 상태: 없음. 형식이 맞지 않으면 InvalidDataException을 던지고, 부르는 쪽이 코드 모델로 돌아간다.
/// 노드 extras: ovl_motion(translate · rotate · stretch), ovl_axis(x · y · z, 앞에 '-' 가능), ovl_param(값 이름), ovl_rest(stretch 쉼 길이 mm).
/// </summary>
internal static class Scene3DGlbReader
{
    private const uint Magic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;

    public static Scene3DMeshAsset Read(string key, byte[] glb)
    {
        if (glb.Length < 28 || BitConverter.ToUInt32(glb, 0) != Magic || BitConverter.ToUInt32(glb, 4) != 2)
            throw new InvalidDataException("not a glTF 2.0 binary");
        var jsonLength = BitConverter.ToInt32(glb, 12);
        if (BitConverter.ToUInt32(glb, 16) != JsonChunk || 20 + jsonLength + 8 > glb.Length) throw new InvalidDataException("first chunk is not JSON");
        var binOffset = 20 + jsonLength + 8;
        if (BitConverter.ToUInt32(glb, 20 + jsonLength + 4) != BinaryChunk) throw new InvalidDataException("second chunk is not BIN");
        using var document = JsonDocument.Parse(new ReadOnlyMemory<byte>(glb, 20, jsonLength));
        var root = document.RootElement;

        var materials = root.TryGetProperty("materials", out var materialArray)
            ? materialArray.EnumerateArray().Select(material => material.TryGetProperty("name", out var name) ? name.GetString() ?? "ovl.body" : "ovl.body").ToArray()
            : [];
        var accessors = root.GetProperty("accessors").EnumerateArray().ToArray();
        var views = root.GetProperty("bufferViews").EnumerateArray().ToArray();
        var gltfNodes = root.GetProperty("nodes").EnumerateArray().ToArray();
        var meshes = root.GetProperty("meshes").EnumerateArray().ToArray();

        var parents = Enumerable.Repeat(-1, gltfNodes.Length).ToArray();
        for (var index = 0; index < gltfNodes.Length; index++)
            if (gltfNodes[index].TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                {
                    int id = child.GetInt32();
                    if ((uint)id >= (uint)parents.Length || parents[id] >= 0)
                        throw new InvalidDataException("invalid part hierarchy");
                    parents[id] = index;
                }

        var locals = gltfNodes.Select(LocalMatrix).ToArray();
        var globals = new Matrix4x4[gltfNodes.Length];
        for (var index = 0; index < gltfNodes.Length; index++)
        {
            var matrix = Matrix4x4.Identity;
            int depth = 0;
            for (var node = index; node >= 0; node = parents[node])
            {
                if (++depth > parents.Length) throw new InvalidDataException("cyclic part hierarchy");
                matrix *= locals[node];
            }
            globals[index] = matrix;
        }

        var vertices = new List<float>();
        var indices = new List<uint>();
        var primitives = new List<Scene3DMeshPrimitive>();
        var nodes = new Scene3DMeshNode[gltfNodes.Length];
        for (var index = 0; index < gltfNodes.Length; index++)
        {
            var node = gltfNodes[index];
            var extras = node.TryGetProperty("extras", out var extra) && extra.ValueKind == JsonValueKind.Object ? extra : default;
            string? Text(string name) => extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            double Number(string name) => extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
            var motion = Text("ovl_motion") switch
            {
                "translate" => Scene3DNodeMotion.Translate,
                "rotate" => Scene3DNodeMotion.Rotate,
                "stretch" => Scene3DNodeMotion.Stretch,
                null => Scene3DNodeMotion.None,
                var other => throw new InvalidDataException($"node motion '{other}' is not supported")
            };
            var axis = ParseAxis(Text("ovl_axis"));
            var pivot = ToLayout(Vector3.Transform(Vector3.Zero, globals[index]));
            var name = node.TryGetProperty("name", out var nodeName) ? nodeName.GetString() ?? $"node{index}" : $"node{index}";
            nodes[index] = new Scene3DMeshNode(name, parents[index], motion, axis, pivot, Text("ovl_param"), Number("ovl_rest"));
            if (!node.TryGetProperty("mesh", out var meshIndex)) continue;

            Matrix4x4.Invert(globals[index], out var inverse);
            var normalMatrix = Matrix4x4.Transpose(inverse);
            foreach (var primitive in meshes[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
            {
                if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue;
                var attributes = primitive.GetProperty("attributes");
                var positions = ReadFloats(glb, binOffset, accessors[attributes.GetProperty("POSITION").GetInt32()], views);
                var normals = attributes.TryGetProperty("NORMAL", out var normalAccessor) ? ReadFloats(glb, binOffset, accessors[normalAccessor.GetInt32()], views) : null;
                var baseVertex = (uint)(vertices.Count / 6);
                for (var vertex = 0; vertex < positions.Length / 3; vertex++)
                {
                    var p = ToLayout(Vector3.Transform(new Vector3(positions[vertex * 3], positions[vertex * 3 + 1], positions[vertex * 3 + 2]), globals[index]));
                    var n = normals is null ? Vector3.UnitZ : ToLayout(Vector3.Normalize(Vector3.TransformNormal(new Vector3(normals[vertex * 3], normals[vertex * 3 + 1], normals[vertex * 3 + 2]), normalMatrix)));
                    vertices.AddRange([p.X, p.Y, p.Z, n.X, n.Y, n.Z]);
                }

                var start = indices.Count;
                if (primitive.TryGetProperty("indices", out var indexAccessor))
                    foreach (var value in ReadIndices(glb, binOffset, accessors[indexAccessor.GetInt32()], views)) indices.Add(baseVertex + value);
                else
                    for (uint vertex = 0; vertex < positions.Length / 3; vertex++) indices.Add(baseVertex + vertex);
                var role = primitive.TryGetProperty("material", out var material) && material.GetInt32() < materials.Length ? materials[material.GetInt32()] : "ovl.body";
                primitives.Add(new Scene3DMeshPrimitive(index, role, start, indices.Count - start));
            }
        }

        if (indices.Count == 0) throw new InvalidDataException("no triangles");
        if (indices.Any(value => value >= vertices.Count / 6)) throw new InvalidDataException("index out of range");
        // 같은 노드의 묶음을 붙여 두면 그리기가 노드마다 행렬을 한 번만 올린다.
        var ordered = primitives.OrderBy(primitive => primitive.Node).ToArray();
        return new Scene3DMeshAsset { Key = key, Nodes = nodes, Primitives = ordered, Vertices = vertices.ToArray(), Indices = indices.ToArray() };
    }

    // glTF는 +Y가 위다. Blender 스크립트는 레이아웃 틀(바닥 XY, 위 Z)로 만들고, 내보내기가 (x, z, -y)로 쓴다.
    private static Vector3 ToLayout(Vector3 gltf) => new(gltf.X, -gltf.Z, gltf.Y);

    private static Vector3 ParseAxis(string? text) => text switch
    {
        "y" => Vector3.UnitY,
        "z" => Vector3.UnitZ,
        "-x" => -Vector3.UnitX,
        "-y" => -Vector3.UnitY,
        "-z" => -Vector3.UnitZ,
        _ => Vector3.UnitX
    };

    private static Matrix4x4 LocalMatrix(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var m))
        {
            var v = m.EnumerateArray().Select(item => item.GetSingle()).ToArray();
            // glTF 열 우선 M(열 벡터) = M^T의 행 우선 저장 = System.Numerics의 행 벡터 꼴.
            return new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
        }

        var scale = node.TryGetProperty("scale", out var s) ? new Vector3(s[0].GetSingle(), s[1].GetSingle(), s[2].GetSingle()) : Vector3.One;
        var rotation = node.TryGetProperty("rotation", out var r) ? new Quaternion(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()) : Quaternion.Identity;
        var translation = node.TryGetProperty("translation", out var t) ? new Vector3(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle()) : Vector3.Zero;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    private static float[] ReadFloats(byte[] glb, int binOffset, JsonElement accessor, JsonElement[] views)
    {
        if (accessor.GetProperty("componentType").GetInt32() != 5126) throw new InvalidDataException("only float attributes are supported");
        int count = accessor.GetProperty("count").GetInt32(), width = accessor.GetProperty("type").GetString() == "VEC3" ? 3 : 4;
        var (offset, stride) = Locate(binOffset, accessor, views, width * 4);
        if (offset + (count - 1) * stride + width * 4 > glb.Length) throw new InvalidDataException("attribute outside the buffer");
        var values = new float[count * width];
        for (var item = 0; item < count; item++)
            for (var component = 0; component < width; component++)
                values[item * width + component] = BitConverter.ToSingle(glb, offset + item * stride + component * 4);
        return values;
    }

    private static uint[] ReadIndices(byte[] glb, int binOffset, JsonElement accessor, JsonElement[] views)
    {
        int count = accessor.GetProperty("count").GetInt32(), type = accessor.GetProperty("componentType").GetInt32();
        var size = type switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException("index type " + type) };
        var (offset, stride) = Locate(binOffset, accessor, views, size);
        if (offset + (count - 1) * stride + size > glb.Length) throw new InvalidDataException("indices outside the buffer");
        var values = new uint[count];
        for (var item = 0; item < count; item++)
        {
            var at = offset + item * stride;
            values[item] = size switch { 1 => glb[at], 2 => BitConverter.ToUInt16(glb, at), _ => BitConverter.ToUInt32(glb, at) };
        }

        return values;
    }

    private static (int Offset, int Stride) Locate(int binOffset, JsonElement accessor, JsonElement[] views, int packed)
    {
        var view = views[accessor.GetProperty("bufferView").GetInt32()];
        var offset = binOffset + (view.TryGetProperty("byteOffset", out var viewOffset) ? viewOffset.GetInt32() : 0)
            + (accessor.TryGetProperty("byteOffset", out var accessorOffset) ? accessorOffset.GetInt32() : 0);
        var stride = view.TryGetProperty("byteStride", out var viewStride) ? viewStride.GetInt32() : packed;
        return (offset, stride);
    }
}
