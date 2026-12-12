using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using SharpGL;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Shares the live scene's GPU surface between its current GL context and the WPF compositor.</summary>
internal sealed class Scene3DSharedSurface : IDisposable
{
    private const uint GlRenderbuffer = 0x8D41;
    private const uint WglAccessWriteDiscard = 0x0002;
    private readonly Scene3DInteropDevice _device;
    private readonly Scene3DRenderTarget _target;
    private readonly nint _interop;
    private readonly nint _context;
    private readonly CloseDevice _close;
    private readonly SetShareHandle _setShareHandle;
    private readonly RegisterObject _register;
    private readonly UnregisterObject _unregister;
    private readonly LockObjects _lock;
    private readonly LockObjects _unlock;
    private Scene3DInteropDevice.RenderTarget? _surface;
    private nint _registration;
    private uint _colorBuffer, _framebuffer;
    private int _width, _height;
    private bool _attached;
    private bool _disposed;

    public D3DImage Image { get; } = new();
    public event EventHandler? FrontBufferAvailable;
    public nint Monitor { get; }
    public int LockMissCount { get; private set; }

    public Scene3DSharedSurface(nint hwnd, Scene3DRenderTarget target)
    {
        var extensions = Marshal.PtrToStringAnsi(Load<GetExtensions>("wglGetExtensionsStringARB")(wglGetCurrentDC()));
        if (extensions?.Split(' ').Contains("WGL_NV_DX_interop", StringComparer.Ordinal) != true)
            throw new NotSupportedException("The current OpenGL adapter does not support WGL_NV_DX_interop.");

        var open = Load<OpenDevice>("wglDXOpenDeviceNV");
        _close = Load<CloseDevice>("wglDXCloseDeviceNV");
        _setShareHandle = Load<SetShareHandle>("wglDXSetResourceShareHandleNV");
        _register = Load<RegisterObject>("wglDXRegisterObjectNV");
        _unregister = Load<UnregisterObject>("wglDXUnregisterObjectNV");
        _lock = Load<LockObjects>("wglDXLockObjectsNV");
        _unlock = Load<LockObjects>("wglDXUnlockObjectsNV");
        _target = target;
        _context = wglGetCurrentContext();
        Monitor = MonitorFor(hwnd);
        _device = new Scene3DInteropDevice(hwnd);
        try
        {
            _interop = open(_device.DevicePointer);
            if (_interop == 0) throw NativeFailure("wglDXOpenDeviceNV");
        }
        catch
        {
            _device.Dispose();
            throw;
        }
        Image.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
    }

    public static nint MonitorFor(nint hwnd) => MonitorFromWindow(hwnd, 2);

    private void OnFrontBufferChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is not true) _attached = false;
        else FrontBufferAvailable?.Invoke(this, EventArgs.Empty);
    }

    public bool TryLock(Duration timeout)
    {
        if (!Image.IsFrontBufferAvailable) return false;
        if (Image.TryLock(timeout)) return true;
        // D3DImage increments the lock count even if TryLock returns false.
        Image.Unlock();
        LockMissCount++;
        return false;
    }

    public void Unlock() => Image.Unlock();

    // Caller holds the D3DImage lock and owns the current GL context.
    public void Publish(OpenGL gl)
    {
        var width = _target.RenderWidth;
        var height = _target.RenderHeight;
        if (_surface is null || width != _width || height != _height)
        {
            Detach();
            UnregisterSurface();
            ReleaseSurfaceStorage(contextCurrent: true);
            _surface = _device.CreateRenderTarget(width, height);
            if (_surface.SharedHandle != 0 && !_setShareHandle(_surface.Pointer, _surface.SharedHandle))
                throw NativeFailure("wglDXSetResourceShareHandleNV");
            _colorBuffer = _target.CreateSharedColorBuffer();
            _registration = _register(_interop, _surface.Pointer, _colorBuffer, GlRenderbuffer, WglAccessWriteDiscard);
            if (_registration == 0) throw NativeFailure("wglDXRegisterObjectNV");
            _width = width;
            _height = height;
        }

        if (!_lock(_interop, 1, ref _registration)) throw NativeFailure("wglDXLockObjectsNV");
        try
        {
            if (_framebuffer == 0) _target.AttachSharedColorBuffer(_colorBuffer, ref _framebuffer);
            _target.ResolveToSharedFramebuffer(_framebuffer);
            Scene3DGlSupport.RequireNoError(gl, "shared surface resolve");
        }
        finally
        {
            if (!_unlock(_interop, 1, ref _registration)) throw NativeFailure("wglDXUnlockObjectsNV");
        }

        if (!_attached)
        {
            Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surface.Pointer);
            _attached = true;
        }
        Image.AddDirtyRect(new Int32Rect(0, 0, width, height));
    }

    private void Detach()
    {
        if (_surface is null) return;
        Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
        _attached = false;
    }

    private void UnregisterSurface()
    {
        if (_registration != 0)
        {
            if (!_unregister(_interop, _registration)) throw NativeFailure("wglDXUnregisterObjectNV");
            _registration = 0;
        }
    }

    private void ReleaseSurfaceStorage(bool contextCurrent)
    {
        try
        {
            if (contextCurrent) _target.ReleaseSharedColorBuffer(ref _colorBuffer, ref _framebuffer);
        }
        finally
        {
            _surface?.Dispose();
            _surface = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Image.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
        bool contextCurrent = wglGetCurrentContext() == _context;
        try
        {
            if (_surface is not null)
            {
                Image.Lock();
                try { Detach(); }
                finally { Image.Unlock(); }
            }
        }
        finally
        {
            try { if (contextCurrent) UnregisterSurface(); }
            finally
            {
                try
                {
                    if (!_close(_interop)) throw NativeFailure("wglDXCloseDeviceNV");
                }
                finally
                {
                    try { ReleaseSurfaceStorage(contextCurrent); }
                    finally { _device.Dispose(); }
                }
            }
        }
    }

    private static Win32Exception NativeFailure(string operation) => new(Marshal.GetLastWin32Error(), $"{operation} failed.");

    private static T Load<T>(string name) where T : Delegate
    {
        var function = wglGetProcAddress(name);
        if (function is 0 or 1 or 2 or 3 or -1) throw new NotSupportedException($"The current OpenGL adapter does not expose {name}.");
        return Marshal.GetDelegateForFunctionPointer<T>(function);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint GetExtensions(nint hdc);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate nint OpenDevice(nint device);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate bool CloseDevice(nint device);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate bool SetShareHandle(nint resource, nint shareHandle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate nint RegisterObject(nint device, nint resource, uint name, uint type, uint access);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate bool UnregisterObject(nint device, nint registration);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate bool LockObjects(nint device, int count, ref nint registration);

    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern nint wglGetCurrentDC();
    [DllImport("opengl32.dll", ExactSpelling = true)] private static extern nint wglGetCurrentContext();
    [DllImport("opengl32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)] private static extern nint wglGetProcAddress(string name);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
