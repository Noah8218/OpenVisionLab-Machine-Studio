using System.Runtime.InteropServices;
using System.Threading;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Owns the Direct3D 9Ex device for the viewport's WPF window.</summary>
/// <remarks>The viewport serializes creation, interop access, and disposal on the window thread.</remarks>
internal sealed class Scene3DInteropDevice : IDisposable
{
    private const uint SdkVersion = 32;
    private const uint HardwareDevice = 1;
    private const uint PreserveFpu = 0x2;
    private const uint Multithreaded = 0x4;
    private const uint HardwareVertexProcessing = 0x40;
    private const uint DiscardSwapEffect = 1;
    private const uint X8R8G8B8 = 22;
    private const uint NoMultisampling = 0;
    private const uint MonitorDefaultToNull = 0;

    // Zero-based COM slots (including IUnknown) from the Windows SDK d3d9.h.
    private const int GetAdapterCountSlot = 4;
    private const int GetAdapterMonitorSlot = 15;
    private const int CreateDeviceExSlot = 20;
    private const int CreateRenderTargetSlot = 28;
    private const int CheckDeviceStateSlot = 128;

    private readonly nint _window;
    private readonly nint _monitor;
    private nint _device;

    internal Scene3DInteropDevice(nint hwnd)
    {
        if (hwnd == 0 || IsWindow(hwnd) == 0)
            throw new ArgumentException("A valid WPF host window handle is required.", nameof(hwnd));

        _window = hwnd;
        _monitor = MonitorFromWindow(hwnd, MonitorDefaultToNull);
        if (_monitor == 0)
            throw new InvalidOperationException("The scene window has no display monitor.");

        nint direct3D = 0;
        try
        {
            RequireSuccess(Direct3DCreate9Ex(SdkVersion, out direct3D), "Direct3DCreate9Ex");
            if (direct3D == 0)
                throw new InvalidOperationException("Direct3DCreate9Ex returned no interface.");

            uint adapter = FindAdapter(direct3D, _monitor);
            var parameters = new PresentParameters
            {
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                BackBufferCount = 1,
                SwapEffect = DiscardSwapEffect,
                DeviceWindow = hwnd,
                Windowed = 1,
            };

            var createDevice = GetMethod<CreateDeviceEx>(direct3D, CreateDeviceExSlot);
            const uint behavior = PreserveFpu | Multithreaded | HardwareVertexProcessing;
            RequireSuccess(createDevice(direct3D, adapter, HardwareDevice, hwnd, behavior, ref parameters, 0, out _device), "CreateDeviceEx");
            if (_device == 0)
                throw new InvalidOperationException("CreateDeviceEx returned no device.");
        }
        catch
        {
            Release(ref _device);
            throw;
        }
        finally
        {
            Release(ref direct3D);
        }
    }

    internal nint DevicePointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_device == 0, this);
            return _device;
        }
    }

    internal RenderTarget CreateRenderTarget(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        nint device = DevicePointer;
        if (MonitorFromWindow(_window, MonitorDefaultToNull) != _monitor)
            throw new InvalidOperationException("The scene window changed display monitors. Recreate the Direct3D device for its current monitor.");

        var checkState = GetMethod<CheckDeviceState>(device, CheckDeviceStateSlot);
        RequireSuccess(checkState(device, _window), "CheckDeviceState");

        nint surface = 0;
        try
        {
            nint shareHandle = 0;
            var createTarget = GetMethod<CreateRenderTargetNative>(device, CreateRenderTargetSlot);
            int result = createTarget(device, (uint)width, (uint)height, X8R8G8B8, NoMultisampling, 0, 0, out surface, ref shareHandle);
            RequireSuccess(result, "CreateRenderTarget");
            if (surface == 0 || shareHandle == 0)
                throw new InvalidOperationException("CreateRenderTarget returned no shareable surface.");

            return new RenderTarget(surface, shareHandle);
        }
        catch
        {
            Release(ref surface);
            throw;
        }
    }

    public void Dispose() => Release(ref _device);

    private static uint FindAdapter(nint direct3D, nint monitor)
    {
        var getCount = GetMethod<GetAdapterCount>(direct3D, GetAdapterCountSlot);
        var getMonitor = GetMethod<GetAdapterMonitor>(direct3D, GetAdapterMonitorSlot);
        uint count = getCount(direct3D);
        for (uint adapter = 0; adapter < count; adapter++)
        {
            if (getMonitor(direct3D, adapter) == monitor)
                return adapter;
        }

        throw new InvalidOperationException("No Direct3D 9Ex adapter matches the scene window's display monitor.");
    }

    private static T GetMethod<T>(nint instance, int slot) where T : Delegate
    {
        nint table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
    }

    private static void RequireSuccess(int result, string operation)
    {
        if (result < 0)
            throw new COMException($"{operation} failed (HRESULT 0x{result:X8}).", result);
    }

    private static void Release(ref nint ownedPointer)
    {
        nint pointer = Interlocked.Exchange(ref ownedPointer, 0);
        if (pointer != 0)
            Marshal.Release(pointer);
    }

    /// <summary>Owns one reference to the WPF-compatible shared render target.</summary>
    /// <remarks>Detach it from D3DImage and unregister it from OpenGL before disposal.</remarks>
    internal sealed class RenderTarget : IDisposable
    {
        private readonly nint _sharedHandle;
        private nint _surface;

        internal RenderTarget(nint surface, nint sharedHandle)
        {
            _surface = surface;
            _sharedHandle = sharedHandle;
        }

        internal nint Pointer
        {
            get
            {
                ObjectDisposedException.ThrowIf(_surface == 0, this);
                return _surface;
            }
        }

        // The D3D9Ex share token is tied to the surface lifetime.
        internal nint SharedHandle
        {
            get
            {
                ObjectDisposedException.ThrowIf(_surface == 0, this);
                return _sharedHandle;
            }
        }

        public void Dispose() => Release(ref _surface);
    }

    // d3d9types.h uses x86 pack(4) and default x64 alignment. HWND supplies
    // the native alignment here, while both BOOL fields remain 32-bit.
    [StructLayout(LayoutKind.Sequential)]
    private struct PresentParameters
    {
        internal uint BackBufferWidth;
        internal uint BackBufferHeight;
        internal uint BackBufferFormat;
        internal uint BackBufferCount;
        internal uint MultiSampleType;
        internal uint MultiSampleQuality;
        internal uint SwapEffect;
        internal nint DeviceWindow;
        internal int Windowed;
        internal int EnableAutoDepthStencil;
        internal uint AutoDepthStencilFormat;
        internal uint Flags;
        internal uint FullScreenRefreshRateInHz;
        internal uint PresentationInterval;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetAdapterCount(nint self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint GetAdapterMonitor(nint self, uint adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateDeviceEx(
        nint self, uint adapter, uint deviceType, nint focusWindow, uint behaviorFlags,
        ref PresentParameters parameters, nint fullscreenMode, out nint device);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckDeviceState(nint self, nint destinationWindow);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateRenderTargetNative(
        nint self, uint width, uint height, uint format, uint multiSample, uint multiSampleQuality,
        int lockable, out nint surface, ref nint sharedHandle);

    [DllImport("d3d9.dll", ExactSpelling = true)]
    private static extern int Direct3DCreate9Ex(uint sdkVersion, out nint direct3D);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int IsWindow(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
