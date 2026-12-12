using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpGL;
using SharpGL.RenderContextProviders;
using SharpGL.Version;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Owns the verified core context used by the WPF scene.</summary>
internal static class Scene3DGlSupport
{
    private const uint MajorVersion = 0x821B;
    private const uint MinorVersion = 0x821C;
    private const uint ContextProfileMask = 0x9126;
    private const int CoreProfile = 0x00000001;

    internal static OpenGL CreateCoreContext(out string renderer, nint drawable = 0)
    {
        var gl = new OpenGL();
        try
        {
            // The SharpGL WPF control calls legacy initialization functions; its native
            // hidden-window provider alone supplies the WGL context our FBO needs.
            var providerType = drawable == 0 ? RenderContextType.HiddenWindow : RenderContextType.NativeWindow;
            if (!gl.Create(OpenGLVersion.OpenGL4_0, providerType, 1, 1, 32, drawable == 0 ? null : drawable))
                throw new InvalidOperationException("Could not create the OpenGL 4.0 context.");
            MakeCurrent(gl);
            var version = gl.GetString(OpenGL.GL_VERSION);
            if (gl.RenderContextProvider is RenderContextProvider provider && provider.CreatedOpenGLVersion < OpenGLVersion.OpenGL4_0)
                throw new InvalidOperationException($"The provider fell back from OpenGL 4.0: {version}.");

            var value = new int[1];
            gl.GetInteger(MajorVersion, value);
            var major = value[0];
            gl.GetInteger(MinorVersion, value);
            var minor = value[0];
            gl.GetInteger(ContextProfileMask, value);
            if (major < 4 || value[0] != CoreProfile)
                throw new InvalidOperationException($"OpenGL 4.0 core is required. Driver reported {major}.{minor}, profile mask 0x{value[0]:X} ({version}).");

            gl.ClearDepth(1d);
            gl.DepthFunc(OpenGL.GL_LEQUAL);
            RequireNoError(gl, "context initialization");
            renderer = $"{gl.GetString(OpenGL.GL_RENDERER)} / {version} (verified {major}.{minor} core)";
            return gl;
        }
        catch
        {
            Release(gl);
            throw;
        }
    }

    internal static void MakeCurrent(OpenGL gl)
    {
        var provider = gl.RenderContextProvider;
        if (provider is null || provider.RenderContextHandle == IntPtr.Zero || provider.DeviceContextHandle == IntPtr.Zero)
            throw new InvalidOperationException("The OpenGL context provider has no native context.");
        gl.MakeCurrent();
        if (wglGetCurrentContext() != provider.RenderContextHandle || wglGetCurrentDC() != provider.DeviceContextHandle)
            throw new InvalidOperationException("Could not make the scene's OpenGL context current.");
    }

    internal static void RequireNoError(OpenGL gl, string stage)
    {
        var error = gl.GetError();
        if (error != OpenGL.GL_NO_ERROR)
            throw new InvalidOperationException($"OpenGL error 0x{error:X} during {stage}.");
    }

    internal static string? Release(OpenGL gl, Scene3DRenderTarget? target = null, Scene3DGl4Pipeline? pipeline = null)
    {
        var provider = gl.RenderContextProvider;
        if (provider is null) return null;

        try
        {
            try
            {
                if (target is not null || pipeline is not null)
                {
                    MakeCurrent(gl);
                    try { pipeline?.Dispose(); }
                    finally { target?.Release(gl); }
                }
            }
            finally
            {
                if (provider.RenderContextHandle != IntPtr.Zero && wglGetCurrentContext() == provider.RenderContextHandle)
                    gl.MakeNothingCurrent();
                provider.Destroy();
            }
            return null;
        }
        catch (Exception error)
        {
            return error.Message;
        }
    }

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglGetCurrentContext();

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglGetCurrentDC();
}

/// <summary>
/// 역할: 장면을 SharpGL provider와 별개로 직접 만든 FBO(장치 픽셀 크기)에 그리고, 안티에일리어싱한 결과를 WriteableBitmap으로 읽어 준다.
/// 흐름: Ensure(크기 변경 때만 재생성) → EnsureBitmap → (호출자가 비트맵 잠금) → Bind → 그리기 → ReadFrame(멀티샘플이면 해소 FBO로 Blit 후 잠긴 뒤 버퍼로 glReadPixels) → (호출자가 Unlock) → Release.
/// 상태: 렌더·해소 FBO와 렌더버퍼 id, 모드(MSAA 4x → SSAA 2x → none 순 폴백), 멀티샘플 실패 플래그. GL 문맥이 선택된 스레드에서만 쓴다.
/// 연관 클래스:
/// - MachineScene3DViewport: RenderFrame에서 호출한다.
/// - Scene3DGlSupport: Release 때 이 객체의 GL 자원을 해제한다.
/// </summary>
internal sealed class Scene3DRenderTarget
{
    private const uint GlFramebuffer = 0x8D40, GlReadFramebuffer = 0x8CA8, GlDrawFramebuffer = 0x8CA9, GlRenderbuffer = 0x8D41;
    private const uint GlColorAttachment0 = 0x8CE0, GlDepthAttachment = 0x8D00, GlFramebufferComplete = 0x8CD5;
    private const uint GlRgba8 = 0x8058, GlDepthComponent24 = 0x81A6, GlMaxSamples = 0x8D57, GlFramebufferBinding = 0x8CA6, GlMaxRenderbufferSize = 0x84E8;
    private const uint GlBgra = 0x80E1, GlUnsignedByte = 0x1401, GlPackAlignment = 0x0D05, GlColorBufferBit = 0x4000, GlNearest = 0x2600;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void GenObjects(int count, out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void DeleteObjects(int count, ref uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void BindObject(uint target, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void RenderbufferStorage(uint target, uint format, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void RenderbufferStorageMultisample(uint target, int samples, uint format, int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void FramebufferRenderbuffer(uint target, uint attachment, uint renderbufferTarget, uint renderbuffer);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint CheckFramebufferStatus(uint target);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void BlitFramebuffer(int sx0, int sy0, int sx1, int sy1, int dx0, int dy0, int dx1, int dy1, uint mask, uint filter);

    private GenObjects? _genFramebuffers, _genRenderbuffers;
    private DeleteObjects? _deleteFramebuffers, _deleteRenderbuffers;
    private BindObject? _bindFramebuffer, _bindRenderbuffer;
    private RenderbufferStorage? _renderbufferStorage;
    private RenderbufferStorageMultisample? _renderbufferStorageMultisample;
    private FramebufferRenderbuffer? _framebufferRenderbuffer;
    private CheckFramebufferStatus? _checkStatus;
    private BlitFramebuffer? _blit;
    private bool _functionsLoaded;
    private bool _multisampleFailed;
    private uint _renderFbo, _colorBuffer, _depthBuffer, _resolveFbo, _resolveBuffer;
    private int _deviceWidth, _deviceHeight, _savedBinding;
    private bool _multisample;

    public int RenderWidth { get; private set; }

    public int RenderHeight { get; private set; }

    public int SupersampleFactor { get; private set; } = 1;

    public string ModeText { get; private set; } = "none";

    /// <summary>장치 픽셀 크기가 바뀔 때만 렌더버퍼를 다시 만든다. 호출 전에 GL 문맥이 선택돼 있어야 한다.</summary>
    public void Ensure(OpenGL gl, int devicePixelWidth, int devicePixelHeight)
    {
        int width = Math.Max(1, devicePixelWidth), height = Math.Max(1, devicePixelHeight);
        if (_renderFbo != 0 && width == _deviceWidth && height == _deviceHeight) return;
        LoadFunctions();
        var previous = QueryBinding(gl);
        Release(gl);
        _deviceWidth = width;
        _deviceHeight = height;
        var built = false;
        if (!_multisampleFailed)
        {
            try
            {
                built = BuildMultisample(gl, width, height);
            }
            catch (Exception)
            {
                built = false;
            }

            if (!built)
            {
                // 이 문맥에서는 멀티샘플을 다시 시도하지 않는다.
                _multisampleFailed = true;
                Release(gl);
            }
        }

        if (!built) BuildSingle(gl, width, height);
        _bindFramebuffer!(GlFramebuffer, (uint)previous);
    }

    /// <summary>현재 FBO 바인딩을 저장하고 렌더 FBO를 바인딩한다.</summary>
    public void Bind(OpenGL gl)
    {
        _savedBinding = QueryBinding(gl);
        _bindFramebuffer!(GlFramebuffer, _renderFbo);
    }

    internal uint CreateSharedColorBuffer()
    {
        _genRenderbuffers!(1, out var buffer);
        return buffer;
    }

    internal void AttachSharedColorBuffer(uint buffer, ref uint framebuffer)
    {
        _genFramebuffers!(1, out framebuffer);
        _bindFramebuffer!(GlFramebuffer, framebuffer);
        try
        {
            _framebufferRenderbuffer!(GlFramebuffer, GlColorAttachment0, GlRenderbuffer, buffer);
            if (_checkStatus!(GlFramebuffer) != GlFramebufferComplete)
                throw new InvalidOperationException("The OpenGL framebuffer for the shared surface is incomplete.");
        }
        finally { _bindFramebuffer(GlFramebuffer, (uint)_savedBinding); }
    }

    internal void ResolveToSharedFramebuffer(uint framebuffer)
    {
        try
        {
            _bindFramebuffer!(GlReadFramebuffer, _renderFbo);
            _bindFramebuffer(GlDrawFramebuffer, framebuffer);
            _blit!(0, 0, RenderWidth, RenderHeight, 0, 0, RenderWidth, RenderHeight, GlColorBufferBit, GlNearest);
        }
        finally { _bindFramebuffer!(GlFramebuffer, (uint)_savedBinding); }
    }

    internal void ResolveToDrawable()
    {
        try
        {
            _bindFramebuffer!(GlReadFramebuffer, _renderFbo);
            _bindFramebuffer(GlDrawFramebuffer, 0);
            // The scene FBO has its first row at the top. GL window pixels start at the bottom.
            _blit!(0, 0, RenderWidth, RenderHeight, 0, RenderHeight, RenderWidth, 0, GlColorBufferBit, GlNearest);
        }
        finally { _bindFramebuffer!(GlFramebuffer, (uint)_savedBinding); }
    }

    internal void ReleaseSharedColorBuffer(ref uint buffer, ref uint framebuffer)
    {
        Delete(_deleteFramebuffers!, ref framebuffer);
        Delete(_deleteRenderbuffers!, ref buffer);
    }

    /// <summary>렌더 크기 · DPI에 맞는 프레임 비트맵을 돌려준다. 크기나 DPI가 바뀌었을 때만 새로 만든다.</summary>
    public WriteableBitmap EnsureBitmap(WriteableBitmap? bitmap, double dipWidth, double dipHeight)
    {
        int width = RenderWidth, height = RenderHeight;
        double dpiX = 96d * width / Math.Max(1d, dipWidth), dpiY = 96d * height / Math.Max(1d, dipHeight);
        if (bitmap is null || bitmap.PixelWidth != width || bitmap.PixelHeight != height || Math.Abs(bitmap.DpiX - dpiX) > 0.01 || Math.Abs(bitmap.DpiY - dpiY) > 0.01)
            bitmap = new WriteableBitmap(width, height, dpiX, dpiY, PixelFormats.Bgr32, null);
        return bitmap;
    }

    /// <summary>
    /// 그린 프레임을 호출자가 이미 잠근(Lock · TryLock) 비트맵의 뒤 버퍼로 읽고 바뀐 영역을 알린다. Unlock은 호출자가 한다.
    /// 잠그기(WPF 렌더 스레드의 앞 프레임 복사 대기)를 호출자에게 둔 것은, 화면 갱신 경로가 기다리지 않고 다음 UI 프레임으로 미룰 수 있게 하기 위해서다.
    /// 호출자가 투영을 Y 반전해 그리므로 행 0이 화면 위쪽이다. 저장해 둔 FBO 바인딩을 복원한다.
    /// </summary>
    public void ReadFrame(OpenGL gl, WriteableBitmap lockedBitmap)
    {
        int width = RenderWidth, height = RenderHeight;
        try
        {
            if (_multisample)
            {
                _bindFramebuffer!(GlReadFramebuffer, _renderFbo);
                _bindFramebuffer(GlDrawFramebuffer, _resolveFbo);
                _blit!(0, 0, width, height, 0, 0, width, height, GlColorBufferBit, GlNearest);
                _bindFramebuffer(GlFramebuffer, _resolveFbo);
            }
            else
            {
                _bindFramebuffer!(GlFramebuffer, _renderFbo);
            }

            gl.PixelStore(GlPackAlignment, 4);
            var stride = width * 4;
            if (lockedBitmap.BackBufferStride == stride)
            {
                gl.ReadPixels(0, 0, width, height, GlBgra, GlUnsignedByte, lockedBitmap.BackBuffer);
            }
            else
            {
                // 방어: 행 간격이 다르면 임시 버퍼에 읽은 뒤 행 복사한다.
                var temp = new byte[stride * height];
                var handle = GCHandle.Alloc(temp, GCHandleType.Pinned);
                try
                {
                    gl.ReadPixels(0, 0, width, height, GlBgra, GlUnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                for (var row = 0; row < height; row++)
                    Marshal.Copy(temp, row * stride, lockedBitmap.BackBuffer + row * lockedBitmap.BackBufferStride, stride);
            }

            lockedBitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally
        {
            _bindFramebuffer!(GlFramebuffer, (uint)_savedBinding);
        }
    }

    /// <summary>렌더버퍼와 FBO를 삭제한다. GL 문맥이 선택돼 있어야 한다.</summary>
    public void Release(OpenGL gl)
    {
        if (!_functionsLoaded) return;
        Delete(_deleteFramebuffers!, ref _renderFbo);
        Delete(_deleteFramebuffers!, ref _resolveFbo);
        Delete(_deleteRenderbuffers!, ref _colorBuffer);
        Delete(_deleteRenderbuffers!, ref _depthBuffer);
        Delete(_deleteRenderbuffers!, ref _resolveBuffer);
        _multisample = false;
        _deviceWidth = _deviceHeight = 0;
    }

    private static void Delete(DeleteObjects delete, ref uint id)
    {
        if (id != 0) delete(1, ref id);
        id = 0;
    }

    private bool BuildMultisample(OpenGL gl, int width, int height)
    {
        if (_blit is null || _renderbufferStorageMultisample is null) return false;
        var maxSize = new int[1];
        gl.GetInteger(GlMaxRenderbufferSize, maxSize);
        if (width > maxSize[0] || height > maxSize[0]) return false;
        var maxSamples = new int[1];
        gl.GetInteger(GlMaxSamples, maxSamples);
        var samples = Math.Min(4, maxSamples[0]);
        if (samples < 2) return false;

        _genFramebuffers!(1, out _renderFbo);
        _genRenderbuffers!(1, out _colorBuffer);
        _genRenderbuffers(1, out _depthBuffer);
        _bindRenderbuffer!(GlRenderbuffer, _colorBuffer);
        _renderbufferStorageMultisample(GlRenderbuffer, samples, GlRgba8, width, height);
        _bindRenderbuffer(GlRenderbuffer, _depthBuffer);
        _renderbufferStorageMultisample(GlRenderbuffer, samples, GlDepthComponent24, width, height);
        _bindFramebuffer!(GlFramebuffer, _renderFbo);
        _framebufferRenderbuffer!(GlFramebuffer, GlColorAttachment0, GlRenderbuffer, _colorBuffer);
        _framebufferRenderbuffer(GlFramebuffer, GlDepthAttachment, GlRenderbuffer, _depthBuffer);
        if (_checkStatus!(GlFramebuffer) != GlFramebufferComplete) return false;

        _genFramebuffers(1, out _resolveFbo);
        _genRenderbuffers(1, out _resolveBuffer);
        _bindRenderbuffer(GlRenderbuffer, _resolveBuffer);
        _renderbufferStorage!(GlRenderbuffer, GlRgba8, width, height);
        _bindFramebuffer(GlFramebuffer, _resolveFbo);
        _framebufferRenderbuffer(GlFramebuffer, GlColorAttachment0, GlRenderbuffer, _resolveBuffer);
        if (_checkStatus(GlFramebuffer) != GlFramebufferComplete) return false;

        _multisample = true;
        RenderWidth = width;
        RenderHeight = height;
        SupersampleFactor = 1;
        ModeText = $"MSAA {samples}x";
        return true;
    }

    private void BuildSingle(OpenGL gl, int width, int height)
    {
        var maxSize = new int[1];
        gl.GetInteger(GlMaxRenderbufferSize, maxSize);
        var factor = width * 2 <= maxSize[0] && height * 2 <= maxSize[0] ? 2 : 1;
        int renderWidth = width * factor, renderHeight = height * factor;
        _genFramebuffers!(1, out _renderFbo);
        _genRenderbuffers!(1, out _colorBuffer);
        _genRenderbuffers(1, out _depthBuffer);
        _bindRenderbuffer!(GlRenderbuffer, _colorBuffer);
        _renderbufferStorage!(GlRenderbuffer, GlRgba8, renderWidth, renderHeight);
        _bindRenderbuffer(GlRenderbuffer, _depthBuffer);
        _renderbufferStorage(GlRenderbuffer, GlDepthComponent24, renderWidth, renderHeight);
        _bindFramebuffer!(GlFramebuffer, _renderFbo);
        _framebufferRenderbuffer!(GlFramebuffer, GlColorAttachment0, GlRenderbuffer, _colorBuffer);
        _framebufferRenderbuffer(GlFramebuffer, GlDepthAttachment, GlRenderbuffer, _depthBuffer);
        if (_checkStatus!(GlFramebuffer) != GlFramebufferComplete) throw new InvalidOperationException($"FBO incomplete: {renderWidth}x{renderHeight}.");
        _multisample = false;
        RenderWidth = renderWidth;
        RenderHeight = renderHeight;
        SupersampleFactor = factor;
        ModeText = factor == 2 ? "SSAA 2x" : "none";
    }

    private static int QueryBinding(OpenGL gl)
    {
        var binding = new int[1];
        gl.GetInteger(GlFramebufferBinding, binding);
        return binding[0];
    }

    private void LoadFunctions()
    {
        if (_functionsLoaded) return;
        _genFramebuffers = Get<GenObjects>("glGenFramebuffers") ?? throw new InvalidOperationException("glGenFramebuffers missing.");
        _bindFramebuffer = Get<BindObject>("glBindFramebuffer") ?? throw new InvalidOperationException("glBindFramebuffer missing.");
        _deleteFramebuffers = Get<DeleteObjects>("glDeleteFramebuffers") ?? throw new InvalidOperationException("glDeleteFramebuffers missing.");
        _genRenderbuffers = Get<GenObjects>("glGenRenderbuffers") ?? throw new InvalidOperationException("glGenRenderbuffers missing.");
        _bindRenderbuffer = Get<BindObject>("glBindRenderbuffer") ?? throw new InvalidOperationException("glBindRenderbuffer missing.");
        _deleteRenderbuffers = Get<DeleteObjects>("glDeleteRenderbuffers") ?? throw new InvalidOperationException("glDeleteRenderbuffers missing.");
        _renderbufferStorage = Get<RenderbufferStorage>("glRenderbufferStorage") ?? throw new InvalidOperationException("glRenderbufferStorage missing.");
        _framebufferRenderbuffer = Get<FramebufferRenderbuffer>("glFramebufferRenderbuffer") ?? throw new InvalidOperationException("glFramebufferRenderbuffer missing.");
        _checkStatus = Get<CheckFramebufferStatus>("glCheckFramebufferStatus") ?? throw new InvalidOperationException("glCheckFramebufferStatus missing.");
        _renderbufferStorageMultisample = Get<RenderbufferStorageMultisample>("glRenderbufferStorageMultisample");
        _blit = Get<BlitFramebuffer>("glBlitFramebuffer");
        _functionsLoaded = true;
    }

    // 문맥이 선택된 상태에서만 올바른 주소를 돌려준다.
    private static T? Get<T>(string name) where T : Delegate
    {
        var address = wglGetProcAddress(name);
        return address.ToInt64() is 0 or 1 or 2 or 3 or -1 ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    [DllImport("opengl32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr wglGetProcAddress(string name);
}
