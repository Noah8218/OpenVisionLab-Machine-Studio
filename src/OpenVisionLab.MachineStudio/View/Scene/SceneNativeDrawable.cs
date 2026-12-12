using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SharpGL;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>Owns the native window and drawable used by the live 3D scene.</summary>
internal sealed class SceneNativeDrawable : HwndHost
{
    private const string ClassName = "OpenVisionLab.NativeScene";
    private static readonly WindowProcedure DefaultProcedure = DefWindowProcW;
    private static readonly Lazy<ushort> Class = new(RegisterClass);
    public nint ChildHandle { get; private set; }
    public event EventHandler? ChildCreated;
    public int SwapInterval { get; private set; } = -1;
    public int SwapCount { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        _ = Class.Value;
        const uint style = 0x40000000 | 0x10000000 | 0x04000000 | 0x02000000;
        ChildHandle = CreateWindowExW(0, ClassName, "", style,
            0, 0, 1, 1, parent.Handle, 0, GetModuleHandleW(null), 0);
        if (ChildHandle == 0) throw NativeError("CreateWindowExW");
        ChildCreated?.Invoke(this, EventArgs.Empty);
        return new HandleRef(this, ChildHandle);
    }

    protected override void DestroyWindowCore(HandleRef child)
    {
        ChildHandle = 0;
        if (!DestroyWindow(child.Handle)) throw NativeError("DestroyWindow");
    }

    public (int Width, int Height) DrawableSize()
    {
        if (ChildHandle == 0) return default;
        if (!GetClientRect(ChildHandle, out var rect)) throw NativeError("GetClientRect");
        return (rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public void ConfigureSwap()
    {
        var setAddress = wglGetProcAddress("wglSwapIntervalEXT");
        var getAddress = wglGetProcAddress("wglGetSwapIntervalEXT");
        if (setAddress is 0 or 1 or 2 or 3 or -1 || getAddress is 0 or 1 or 2 or 3 or -1)
            throw new NotSupportedException("WGL_EXT_swap_control unavailable on the native drawable.");
        var set = Marshal.GetDelegateForFunctionPointer<SetSwapInterval>(setAddress);
        var get = Marshal.GetDelegateForFunctionPointer<GetSwapInterval>(getAddress);
        const int requested = 0;
        if (!set(requested) || (SwapInterval = get()) != requested) throw NativeError("wglSwapIntervalEXT");
    }

    public void Swap(OpenGL gl)
    {
        if (!SwapBuffers(gl.RenderContextProvider.DeviceContextHandle)) throw NativeError("SwapBuffers");
        SwapCount++;
    }

    private static ushort RegisterClass()
    {
        var data = new NativeWindowClass
        {
            Size = (uint)Marshal.SizeOf<NativeWindowClass>(), Style = 0x0020,
            Procedure = Marshal.GetFunctionPointerForDelegate(DefaultProcedure),
            Instance = GetModuleHandleW(null), Name = ClassName,
        };
        var atom = RegisterClassExW(ref data);
        return atom != 0 ? atom : throw NativeError("RegisterClassExW");
    }

    private static Win32Exception NativeError(string operation) => new(Marshal.GetLastWin32Error(), $"{operation} failed.");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeWindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName, Name;
        public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)] private delegate bool SetSwapInterval(int value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int GetSwapInterval();
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref NativeWindowClass data);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("opengl32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)] private static extern nint wglGetProcAddress(string name);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] private static extern bool SwapBuffers(nint dc);
}
