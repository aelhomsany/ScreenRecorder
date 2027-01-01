using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ScreenRecorder.Recording;

/// <summary>A Direct3D 11 device shared by screen capture (WinRT) and the video encoder (Media Foundation).</summary>
internal sealed class GraphicsDevice : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    /// <summary>Enter/Leave around a series of Context calls that belongs together; the encoder uses the device from its own threads.</summary>
    public ID3D11Multithread Lock { get; }
    /// <summary>The same device, as Windows.Graphics.Capture wants it.</summary>
    public IDirect3DDevice WinRTDevice { get; }

    public GraphicsDevice()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        // Without VideoSupport some drivers refuse to share textures with the encoder; without a GPU
        // (virtual machines), WARP draws in software.
        (DriverType Driver, DeviceCreationFlags Flags)[] attempts =
        [
            (DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport),
            (DriverType.Hardware, DeviceCreationFlags.BgraSupport),
            (DriverType.Warp, DeviceCreationFlags.BgraSupport),
        ];
        var result = Result.Fail;
        foreach (var (driver, flags) in attempts)
        {
            result = D3D11.D3D11CreateDevice((IDXGIAdapter?)null, driver, flags, levels, out ID3D11Device? device, out ID3D11DeviceContext? context);
            if (result.Failure || device == null || context == null) continue;
            (Device, Context) = (device, context);
            break;
        }
        if (Device == null || Context == null) throw new InvalidOperationException($"Direct3D 11 isn't available ({result}).");

        Lock = Device.QueryInterface<ID3D11Multithread>();
        Lock.SetMultithreadProtected(true);

        using var dxgi = Device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var inspectable));
        try { WinRTDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
        finally { Marshal.Release(inspectable); }
    }

    /// <summary>The D3D11 texture behind a captured frame.</summary>
    public static ID3D11Texture2D TextureOf(IDirect3DSurface surface)
    {
        var access = CastExtensions.As<IDirect3DDxgiInterfaceAccess>(surface);
        var id = typeof(ID3D11Texture2D).GUID;
        return new ID3D11Texture2D(access.GetInterface(ref id));
    }

    public void Dispose()
    {
        WinRTDevice.Dispose();
        Lock.Dispose();
        Context.Dispose();
        Device.Dispose();
    }

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface([In] ref Guid iid);
    }
}
