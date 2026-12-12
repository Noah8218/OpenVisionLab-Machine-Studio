using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpGL;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 역할: 부품 모델 인스턴스를 뷰포트의 현재 GL 문맥에 그린다. 모델마다 VBO · IBO를 문맥에서 한 번만 올리고, 노드마다 행렬, 재질 역할마다 색을 정해 그린다.
/// 음영은 상자 면과 같은 규칙이다: 윗면 1.0, ±X 0.90, ±Y · 아랫면 0.79. 법선이 기울어진 모따기 면은 조금 어둡게 해 상자 모서리 선 대신 윤곽이 읽히게 한다.
/// 상태: 올린 버퍼 목록과 셰이더. Scene3DGl4Pipeline이 소유하고, 파이프라인을 버릴 때(문맥 해제 직전) 함께 버린다.
/// </summary>
internal sealed class Scene3DMeshRenderer : IDisposable
{
    private const string VertexSource = """
        #version 400 core
        layout(location = 0) in vec3 position;
        layout(location = 1) in vec3 normal;
        uniform mat4 worldToClip;
        uniform mat4 model;
        uniform mat3 normalMatrix;
        uniform vec4 color;
        out vec4 vertexColor;

        void main()
        {
            gl_Position = worldToClip * (model * vec4(position, 1.0));
            vec3 n = normalize(normalMatrix * normal);
            float shade = 0.79 + 0.21 * max(n.y, 0.0) + 0.11 * n.x * n.x;
            float facing = max(max(abs(n.x), abs(n.y)), abs(n.z));
            shade *= 0.82 + 0.18 * pow(facing, 8.0);
            vertexColor = vec4(color.rgb * shade, color.a);
        }
        """;

    private const string FragmentSource = """
        #version 400 core
        in vec4 vertexColor;
        layout(location = 0) out vec4 color;
        void main() { color = vertexColor; }
        """;

    // 레이아웃 (x, y, z) → GL (x, z, y). MachineScene3DViewport.ScenePoint와 같다.
    private static readonly Matrix4x4 LayoutToGl = new(1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
    private static readonly Scene3DColor Fallback = Scene3DColor.FromRgb(0x92A4ED);

    private readonly OpenGL _gl;
    private readonly Dictionary<Scene3DMeshAsset, (uint Vao, uint Vbo, uint Ibo)> _uploaded = new(ReferenceEqualityComparer.Instance);
    private readonly float[] _matrix = new float[16];
    private readonly float[] _normal = new float[9];
    private readonly uint _program;
    private readonly int _worldToClip, _model, _normalMatrix, _color;
    private bool _disposed;

    /// <summary>마지막 Draw의 삼각형 수.</summary>
    public int Triangles { get; private set; }

    public Scene3DMeshRenderer(OpenGL gl)
    {
        _gl = gl;
        uint vertex = Compile(OpenGL.GL_VERTEX_SHADER, VertexSource), fragment = Compile(OpenGL.GL_FRAGMENT_SHADER, FragmentSource);
        _program = gl.CreateProgram();
        gl.AttachShader(_program, vertex);
        gl.AttachShader(_program, fragment);
        gl.LinkProgram(_program);
        var status = new int[1];
        gl.GetProgram(_program, OpenGL.GL_LINK_STATUS, status);
        gl.DeleteShader(vertex);
        gl.DeleteShader(fragment);
        if (status[0] == 0) throw new InvalidOperationException("part model program link failed");
        _worldToClip = gl.GetUniformLocation(_program, "worldToClip");
        _model = gl.GetUniformLocation(_program, "model");
        _normalMatrix = gl.GetUniformLocation(_program, "normalMatrix");
        _color = gl.GetUniformLocation(_program, "color");
    }

    /// <summary>
    /// 인스턴스를 순서대로 그린다. effect는 부품 id로 (불투명도, 들어올림 mm)를 돌려준다(작업물 등장 효과와 같은 값). null이면 (1, 0)이다.
    /// 불투명도가 1보다 작으면 섞기(blend)가 켜진 상태에서 그 알파로 그린다.
    /// </summary>
    public void Draw(Matrix4x4 worldToClip, IReadOnlyList<Scene3DMeshInstance> instances, Func<string, (float Alpha, float Lift)>? effect = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Triangles = 0;
        if (instances.Count == 0) return;
        _gl.UseProgram(_program);
        Upload(_worldToClip, worldToClip);
        Scene3DMeshAsset? bound = null;
        foreach (var instance in instances)
        {
            var (alpha, lift) = effect?.Invoke(instance.PartId) ?? (1f, 0f);
            if (alpha <= 0.001f) continue;
            var asset = instance.Asset;
            if (!ReferenceEquals(asset, bound))
            {
                _gl.BindVertexArray(Ensure(asset).Vao);
                bound = asset;
            }

            var place = Matrix4x4.CreateScale((float)instance.ScaleX, (float)instance.ScaleY, (float)instance.ScaleZ)
                * Matrix4x4.CreateRotationZ((float)(instance.RotationDegrees * Math.PI / 180))
                * Matrix4x4.CreateTranslation((float)instance.X, (float)instance.Y, (float)(instance.Z + lift)) * LayoutToGl;
            var lastNode = -1;
            foreach (var primitive in asset.Primitives)
            {
                if (primitive.Node != lastNode)
                {
                    lastNode = primitive.Node;
                    var model = asset.NodeMatrix(primitive.Node, instance.Parameters) * place;
                    Upload(_model, model);
                    UploadNormal(model);
                }

                var color = instance.Colors.TryGetValue(primitive.Role, out var roleColor) ? roleColor
                    : instance.Colors.TryGetValue("ovl.body", out var body) ? body : Fallback;
                _gl.Uniform4(_color, color.R, color.G, color.B, alpha);
                _gl.DrawElements(OpenGL.GL_TRIANGLES, primitive.IndexCount, OpenGL.GL_UNSIGNED_INT, (IntPtr)(primitive.IndexStart * sizeof(uint)));
                Triangles += primitive.IndexCount / 3;
            }
        }

        _gl.BindVertexArray(0);
        _gl.UseProgram(0);
    }

    private (uint Vao, uint Vbo, uint Ibo) Ensure(Scene3DMeshAsset asset)
    {
        if (_uploaded.TryGetValue(asset, out var buffers)) return buffers;
        var vao = new uint[1];
        var ids = new uint[2];
        _gl.GenVertexArrays(1, vao);
        _gl.GenBuffers(2, ids);
        if (vao[0] == 0 || ids[0] == 0 || ids[1] == 0) throw new InvalidOperationException("OpenGL could not allocate part model buffers.");
        _gl.BindVertexArray(vao[0]);
        var vertices = GCHandle.Alloc(asset.Vertices, GCHandleType.Pinned);
        var indices = GCHandle.Alloc(asset.Indices, GCHandleType.Pinned);
        try
        {
            _gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, ids[0]);
            _gl.BufferData(OpenGL.GL_ARRAY_BUFFER, asset.Vertices.Length * sizeof(float), vertices.AddrOfPinnedObject(), OpenGL.GL_STATIC_DRAW);
            _gl.BindBuffer(OpenGL.GL_ELEMENT_ARRAY_BUFFER, ids[1]);
            _gl.BufferData(OpenGL.GL_ELEMENT_ARRAY_BUFFER, asset.Indices.Length * sizeof(uint), indices.AddrOfPinnedObject(), OpenGL.GL_STATIC_DRAW);
        }
        finally
        {
            vertices.Free();
            indices.Free();
        }

        _gl.VertexAttribPointer(0, 3, OpenGL.GL_FLOAT, false, 6 * sizeof(float), IntPtr.Zero);
        _gl.VertexAttribPointer(1, 3, OpenGL.GL_FLOAT, false, 6 * sizeof(float), (IntPtr)(3 * sizeof(float)));
        _gl.EnableVertexAttribArray(0);
        _gl.EnableVertexAttribArray(1);
        // VAO를 먼저 풀어야 색인 버퍼 연결이 VAO에 남는다.
        _gl.BindVertexArray(0);
        _gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, 0);
        _gl.BindBuffer(OpenGL.GL_ELEMENT_ARRAY_BUFFER, 0);
        buffers = (vao[0], ids[0], ids[1]);
        _uploaded[asset] = buffers;
        // Draw 중이면 이 모델의 VAO로 다시 묶는다(부르는 쪽이 바로 BindVertexArray를 한다).
        return buffers;
    }

    private void Upload(int location, Matrix4x4 m)
    {
        // 행 벡터 System.Numerics의 메모리 순서 = 열 우선 GLSL의 전치(Scene3DGl4Pipeline.BeginFrame과 같다).
        (_matrix[0], _matrix[1], _matrix[2], _matrix[3]) = (m.M11, m.M12, m.M13, m.M14);
        (_matrix[4], _matrix[5], _matrix[6], _matrix[7]) = (m.M21, m.M22, m.M23, m.M24);
        (_matrix[8], _matrix[9], _matrix[10], _matrix[11]) = (m.M31, m.M32, m.M33, m.M34);
        (_matrix[12], _matrix[13], _matrix[14], _matrix[15]) = (m.M41, m.M42, m.M43, m.M44);
        _gl.UniformMatrix4(location, 1, false, _matrix);
    }

    private void UploadNormal(Matrix4x4 m)
    {
        // 행 벡터 법선은 n (A^-1)^T, 곧 GLSL(열) 행렬 A^-1이다. GLSL은 열 단위로 읽으므로 A^-1을 열마다 담는다.
        Matrix4x4.Invert(m, out var inverse);
        (_normal[0], _normal[1], _normal[2]) = (inverse.M11, inverse.M21, inverse.M31);
        (_normal[3], _normal[4], _normal[5]) = (inverse.M12, inverse.M22, inverse.M32);
        (_normal[6], _normal[7], _normal[8]) = (inverse.M13, inverse.M23, inverse.M33);
        _gl.UniformMatrix3(_normalMatrix, 1, false, _normal);
    }

    private uint Compile(uint type, string source)
    {
        var shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        var status = new int[1];
        _gl.GetShader(shader, OpenGL.GL_COMPILE_STATUS, status);
        if (status[0] != 0) return shader;
        var log = new StringBuilder(1024);
        _gl.GetShaderInfoLog(shader, 1024, IntPtr.Zero, log);
        _gl.DeleteShader(shader);
        throw new InvalidOperationException("part model shader: " + log);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var (vao, vbo, ibo) in _uploaded.Values)
        {
            _gl.DeleteVertexArrays(1, [vao]);
            _gl.DeleteBuffers(2, [vbo, ibo]);
        }

        _uploaded.Clear();
        _gl.DeleteProgram(_program);
    }
}
