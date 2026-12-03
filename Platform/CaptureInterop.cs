using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;

namespace EsportsDirector.Platform;

/// <summary>
/// Windows.Graphics.Capture 所需的 COM/P-Invoke 互操作。
/// 参照 OBS 的 win-capture/graphics-hook 与微软 SimpleCapture 示例：
/// 拿到 GraphicsCaptureItem 必须走 IGraphicsCaptureItemInterop，而不是公开的 WinRT API。
/// </summary>
internal static class CaptureInterop
{
    /// <summary>IGraphicsCaptureItemInterop：唯一能把 HWND 变成 GraphicsCaptureItem 的口子。</summary>
    public static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");

    /// <summary>IDirect3DDxgiInterfaceAccess：从 WinRT 的 IDirect3DSurface 取出底层 D3D 纹理。</summary>
    public static readonly Guid IidDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    /// <summary>IGraphicsCaptureItem（注意不是 IInspectable：CreateForWindow 要求返回该接口）。</summary>
    public static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    public const string GraphicsCaptureItemRuntimeClass = "Windows.Graphics.Capture.GraphicsCaptureItem";

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);

        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    /// <summary>RoGetActivationFactory 拿到 GraphicsCaptureItem 的激活工厂，再 QI 出 IGraphicsCaptureItemInterop。</summary>
    public static IGraphicsCaptureItemInterop GetItemInterop()
    {
        int hr = WindowsCreateString(GraphicsCaptureItemRuntimeClass, GraphicsCaptureItemRuntimeClass.Length, out IntPtr hstring);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        try
        {
            Guid iid = IidGraphicsCaptureItemInterop;
            hr = RoGetActivationFactory(hstring, ref iid, out IntPtr factory);
            Marshal.ThrowExceptionForHR(hr);

            try
            {
                return (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
        var interop = GetItemInterop();
        Guid iid = IidGraphicsCaptureItem;
        IntPtr itemPtr = interop.CreateForWindow(hwnd, ref iid);
        try
        {
            return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    /// <summary>对照组：从显示器抓。用来区分"权限问题"和"窗口参数问题"。</summary>
    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmonitor)
    {
        var interop = GetItemInterop();
        Guid iid = IidGraphicsCaptureItem;
        IntPtr itemPtr = interop.CreateForMonitor(hmonitor, ref iid);
        try
        {
            return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    /// <summary>取激活工厂的裸指针（调用方负责 Marshal.Release）。诊断用。</summary>
    public static IntPtr GetItemInteropFactoryPointer()
    {
        int hr = WindowsCreateString(GraphicsCaptureItemRuntimeClass, GraphicsCaptureItemRuntimeClass.Length, out IntPtr hstring);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        try
        {
            Guid iid = IidGraphicsCaptureItemInterop;
            hr = RoGetActivationFactory(hstring, ref iid, out IntPtr factory);
            Marshal.ThrowExceptionForHR(hr);
            return factory;
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    /// <summary>
    /// 绕过 COM 封送，直接按下标调 vtable 的 CreateForWindow。
    /// vtable 布局：0 QueryInterface / 1 AddRef / 2 Release / 3 CreateForWindow / 4 CreateForMonitor。
    /// 诊断用：如果托管封送和裸调用返回的 HRESULT 不同，问题就在封送而不在权限。
    /// </summary>
    public static unsafe int RawCreateForWindow(IntPtr factory, IntPtr hwnd, Guid iid, out IntPtr result)
        => RawCreate(factory, 3, hwnd, iid, out result);

    public static unsafe int RawCreateForMonitor(IntPtr factory, IntPtr monitor, Guid iid, out IntPtr result)
        => RawCreate(factory, 4, monitor, iid, out result);

    private static unsafe int RawCreate(IntPtr factory, int slot, IntPtr target, Guid iid, out IntPtr result)
    {
        void** vtable = *(void***)factory;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[slot];
        IntPtr local;
        int hr = fn(factory, target, &iid, &local);
        result = local;
        return hr;
    }

    /// <summary>把 Vortice 的 IDXGIDevice 包装成 WinRT 的 IDirect3DDevice。</summary>
    public static IDirect3DDevice CreateDirect3DDevice(IntPtr dxgiDevice)
    {
        int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out IntPtr inspectable);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            return WinRT.MarshalInspectable<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            Marshal.Release(inspectable);
        }
    }

    /// <summary>通过 IDirect3DDxgiInterfaceAccess 从 WinRT 表面取出底层 ID3D11Texture2D 的裸指针。</summary>
    public static IntPtr GetTextureFromSurface(IDirect3DSurface surface, Guid textureIid)    {
        IntPtr surfacePtr = WinRT.MarshalInspectable<IDirect3DSurface>.FromManaged(surface);
        try
        {
            Guid accessIid = IidDirect3DDxgiInterfaceAccess;
            int hr = Marshal.QueryInterface(surfacePtr, in accessIid, out IntPtr accessPtr);
            Marshal.ThrowExceptionForHR(hr);

            try
            {
                var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(accessPtr);
                return access.GetInterface(ref textureIid);
            }
            finally
            {
                Marshal.Release(accessPtr);
            }
        }
        finally
        {
            Marshal.Release(surfacePtr);
        }
    }
}
