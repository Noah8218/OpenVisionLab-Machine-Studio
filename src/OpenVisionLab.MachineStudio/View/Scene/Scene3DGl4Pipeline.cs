using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpGL;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Submits ordered, colored world-space primitives on the calling viewport's current GL context.</summary>
internal sealed class Scene3DGl4Pipeline : IDisposable
{
    private const int FloatsPerVertex = 7;
    private const int Stride = FloatsPerVertex * sizeof(float);

    private const string VertexSource = """
        #version 400 core
        layout(location = 0) in vec3 position;
        layout(location = 1) in vec4 rgba;
        uniform mat4 worldToClip;
        out vec4 vertexColor;

        void main()
        {
            gl_Position = worldToClip * vec4(position, 1.0);
            vertexColor = rgba;
        }
        """;

    private const string FragmentSource = """
        #version 400 core
        in vec4 vertexColor;
        layout(location = 0) out vec4 color;

        void main()
        {
            color = vertexColor;
        }
        """;

    // Core implementations may support only width 1 for GL_LINES. Expand wider strokes in pixel space
    // without changing the endpoint depth or the frame's viewport/readback orientation.
    private const string WideLineSource = """
        #version 400 core
        layout(lines) in;
        layout(triangle_strip, max_vertices = 4) out;
        uniform vec2 viewportSize;
        uniform float lineWidthPixels;
        in vec4 vertexColor[];
        out vec4 lineColor;

        void emitEndpoint(int index, vec2 offset)
        {
            vec4 position = gl_in[index].gl_Position;
            position.xy += offset * position.w;
            gl_Position = position;
            lineColor = vertexColor[index];
            EmitVertex();
        }

        void main()
        {
            vec4 a = gl_in[0].gl_Position;
            vec4 b = gl_in[1].gl_Position;
            if (a.w <= 0.0 || b.w <= 0.0)
                return;

            vec2 delta = (b.xy / b.w - a.xy / a.w) * viewportSize;
            float lengthInPixels = length(delta);
            if (lengthInPixels == 0.0)
                return;

            vec2 offset = vec2(-delta.y, delta.x) / lengthInPixels * lineWidthPixels / viewportSize;
            emitEndpoint(0, offset);
            emitEndpoint(0, -offset);
            emitEndpoint(1, offset);
            emitEndpoint(1, -offset);
            EndPrimitive();
        }
        """;

    private const string WideLineFragmentSource = """
        #version 400 core
        in vec4 lineColor;
        layout(location = 0) out vec4 color;

        void main()
        {
            color = lineColor;
        }
        """;

    private readonly OpenGL _gl;
    private readonly uint[] _vao = new uint[1];
    private readonly uint[] _vbo = new uint[1];
    private readonly float[] _matrix = new float[16];
    private readonly List<DrawRange> _ranges = [];
    private float[] _vertices = new float[4096];
    private uint _solidProgram;
    private uint _wideLineProgram;
    private int _solidMatrix;
    private int _wideLineMatrix;
    private int _wideLineViewport;
    private int _wideLineWidth;
    private int _vertexCount;
    private bool _hasFrame;
    private bool _disposed;
    private Scene3DMeshRenderer? _meshes;

    internal int DrawSubmissions { get; private set; }

    /// <summary>부품 모델 그리기(같은 문맥). 처음 쓸 때 만들고, 이 파이프라인을 버릴 때 올린 버퍼와 함께 버린다.</summary>
    internal Scene3DMeshRenderer Meshes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _meshes ??= new Scene3DMeshRenderer(_gl);
        }
    }

    public Scene3DGl4Pipeline(OpenGL gl)
    {
        _gl = gl;
        uint vertex = 0, fragment = 0, geometry = 0, lineFragment = 0;
        try
        {
            vertex = Compile(OpenGL.GL_VERTEX_SHADER, VertexSource, "vertex");
            fragment = Compile(OpenGL.GL_FRAGMENT_SHADER, FragmentSource, "fragment");
            geometry = Compile(OpenGL.GL_GEOMETRY_SHADER, WideLineSource, "wide-line geometry");
            lineFragment = Compile(OpenGL.GL_FRAGMENT_SHADER, WideLineFragmentSource, "wide-line fragment");
            _solidProgram = Link("scene", vertex, fragment);
            _wideLineProgram = Link("wide line", vertex, geometry, lineFragment);
            _solidMatrix = Uniform(_solidProgram, "worldToClip");
            _wideLineMatrix = Uniform(_wideLineProgram, "worldToClip");
            _wideLineViewport = Uniform(_wideLineProgram, "viewportSize");
            _wideLineWidth = Uniform(_wideLineProgram, "lineWidthPixels");

            gl.GenVertexArrays(1, _vao);
            gl.GenBuffers(1, _vbo);
            if (_vao[0] == 0 || _vbo[0] == 0)
                throw new InvalidOperationException("OpenGL could not allocate the scene VAO/VBO.");

            gl.BindVertexArray(_vao[0]);
            gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, _vbo[0]);
            gl.VertexAttribPointer(0, 3, OpenGL.GL_FLOAT, false, Stride, IntPtr.Zero);
            gl.VertexAttribPointer(1, 4, OpenGL.GL_FLOAT, false, Stride, (IntPtr)(3 * sizeof(float)));
            gl.EnableVertexAttribArray(0);
            gl.EnableVertexAttribArray(1);
            gl.BindVertexArray(0);
            gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (vertex != 0) gl.DeleteShader(vertex);
            if (fragment != 0) gl.DeleteShader(fragment);
            if (geometry != 0) gl.DeleteShader(geometry);
            if (lineFragment != 0) gl.DeleteShader(lineFragment);
        }
    }

    public void BeginFrame(Matrix4x4 worldToClip, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (_vertexCount != 0)
            throw new InvalidOperationException("Flush the scene primitives before beginning another frame.");

        // System.Numerics applies row vectors. The same memory order represents its transpose as
        // a column-major GLSL matrix, so GL's transpose flag must remain false.
        _matrix[0] = worldToClip.M11;
        _matrix[1] = worldToClip.M12;
        _matrix[2] = worldToClip.M13;
        _matrix[3] = worldToClip.M14;
        _matrix[4] = worldToClip.M21;
        _matrix[5] = worldToClip.M22;
        _matrix[6] = worldToClip.M23;
        _matrix[7] = worldToClip.M24;
        _matrix[8] = worldToClip.M31;
        _matrix[9] = worldToClip.M32;
        _matrix[10] = worldToClip.M33;
        _matrix[11] = worldToClip.M34;
        _matrix[12] = worldToClip.M41;
        _matrix[13] = worldToClip.M42;
        _matrix[14] = worldToClip.M43;
        _matrix[15] = worldToClip.M44;

        _gl.UseProgram(_solidProgram);
        _gl.UniformMatrix4(_solidMatrix, 1, false, _matrix);
        _gl.UseProgram(_wideLineProgram);
        _gl.UniformMatrix4(_wideLineMatrix, 1, false, _matrix);
        _gl.Uniform2(_wideLineViewport, (float)width, (float)height);
        _gl.UseProgram(0);
        _gl.LineWidth(1f);
        DrawSubmissions = 0;
        _hasFrame = true;
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector4 rgba)
    {
        Reserve(OpenGL.GL_TRIANGLES, 0, 3);
        Append(a, rgba);
        Append(b, rgba);
        Append(c, rgba);
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 rgba)
    {
        Reserve(OpenGL.GL_TRIANGLES, 0, 6);
        Append(a, rgba);
        Append(b, rgba);
        Append(c, rgba);
        Append(a, rgba);
        Append(c, rgba);
        Append(d, rgba);
    }

    public void Line(Vector3 a, Vector3 b, Vector4 rgba, float width)
    {
        if (!float.IsFinite(width))
            throw new ArgumentOutOfRangeException(nameof(width));

        Reserve(OpenGL.GL_LINES, Math.Max(1f, width), 2);
        Append(a, rgba);
        Append(b, rgba);
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_vertexCount == 0)
            return;

        var pinned = GCHandle.Alloc(_vertices, GCHandleType.Pinned);
        try
        {
            _gl.BindVertexArray(_vao[0]);
            _gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, _vbo[0]);
            _gl.BufferData(OpenGL.GL_ARRAY_BUFFER, checked(_vertexCount * Stride), pinned.AddrOfPinnedObject(), OpenGL.GL_STREAM_DRAW);

            uint bound = 0;
            foreach (var range in _ranges)
            {
                uint program = range.Width > 1f ? _wideLineProgram : _solidProgram;
                if (program != bound)
                {
                    _gl.UseProgram(program);
                    bound = program;
                }

                if (program == _wideLineProgram)
                    _gl.Uniform1(_wideLineWidth, range.Width);
                _gl.DrawArrays(range.Mode, range.Start, range.Count);
                DrawSubmissions++;
            }
        }
        finally
        {
            pinned.Free();
            _vertexCount = 0;
            _ranges.Clear();
            _gl.UseProgram(0);
            _gl.BindVertexArray(0);
            _gl.BindBuffer(OpenGL.GL_ARRAY_BUFFER, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _meshes?.Dispose();
        _meshes = null;
        if (_vao[0] != 0) _gl.DeleteVertexArrays(1, _vao);
        if (_vbo[0] != 0) _gl.DeleteBuffers(1, _vbo);
        if (_solidProgram != 0) _gl.DeleteProgram(_solidProgram);
        if (_wideLineProgram != 0) _gl.DeleteProgram(_wideLineProgram);
    }

    private void Reserve(uint mode, float width, int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_hasFrame)
            throw new InvalidOperationException("Begin the OpenGL scene frame before submitting primitives.");

        int needed = checked((_vertexCount + count) * FloatsPerVertex);
        if (needed > _vertices.Length)
            Array.Resize(ref _vertices, Math.Max(needed, checked(_vertices.Length * 2)));

        if (_ranges.Count > 0 && _ranges[^1] is var last && last.Mode == mode && last.Width == width)
            _ranges[^1] = last with { Count = last.Count + count };
        else
            _ranges.Add(new DrawRange(mode, width, _vertexCount, count));
    }

    private void Append(Vector3 position, Vector4 rgba)
    {
        int i = _vertexCount++ * FloatsPerVertex;
        _vertices[i] = position.X;
        _vertices[i + 1] = position.Y;
        _vertices[i + 2] = position.Z;
        _vertices[i + 3] = rgba.X;
        _vertices[i + 4] = rgba.Y;
        _vertices[i + 5] = rgba.Z;
        _vertices[i + 6] = rgba.W;
    }

    private uint Compile(uint type, string source, string label)
    {
        uint shader = _gl.CreateShader(type);
        if (shader == 0)
            throw new InvalidOperationException($"OpenGL could not create the scene {label} shader.");

        try
        {
            _gl.ShaderSource(shader, source);
            _gl.CompileShader(shader);
            var status = new int[1];
            _gl.GetShader(shader, OpenGL.GL_COMPILE_STATUS, status);
            if (status[0] == 0)
            {
                _gl.GetShader(shader, OpenGL.GL_INFO_LOG_LENGTH, status);
                int length = Math.Max(status[0], 1);
                var log = new StringBuilder(length);
                _gl.GetShaderInfoLog(shader, length, IntPtr.Zero, log);
                throw new InvalidOperationException($"OpenGL scene {label} shader compilation failed. {log}");
            }
            return shader;
        }
        catch
        {
            _gl.DeleteShader(shader);
            throw;
        }
    }

    private uint Link(string label, params uint[] shaders)
    {
        uint program = _gl.CreateProgram();
        if (program == 0)
            throw new InvalidOperationException($"OpenGL could not create the {label} program.");

        try
        {
            foreach (uint shader in shaders)
                _gl.AttachShader(program, shader);
            _gl.LinkProgram(program);
            var status = new int[1];
            _gl.GetProgram(program, OpenGL.GL_LINK_STATUS, status);
            if (status[0] == 0)
            {
                _gl.GetProgram(program, OpenGL.GL_INFO_LOG_LENGTH, status);
                int length = Math.Max(status[0], 1);
                var log = new StringBuilder(length);
                _gl.GetProgramInfoLog(program, length, IntPtr.Zero, log);
                throw new InvalidOperationException($"OpenGL {label} program linking failed. {log}");
            }

            foreach (uint shader in shaders)
                _gl.DetachShader(program, shader);
            return program;
        }
        catch
        {
            _gl.DeleteProgram(program);
            throw;
        }
    }

    private int Uniform(uint program, string name)
    {
        int location = _gl.GetUniformLocation(program, name);
        return location >= 0
            ? location
            : throw new InvalidOperationException($"OpenGL scene program is missing uniform {name}.");
    }

    private readonly record struct DrawRange(uint Mode, float Width, int Start, int Count);
}
