using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Apn.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;
using Box = Apn.Core.Box;

namespace Apn.Windows;

internal sealed class Graphics : IDisposable
{
    [DllImport("d3d11")] static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device,out nint inspectable);
    [DllImport("combase")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string value,int length,out nint text);
    [DllImport("combase")] static extern int WindowsDeleteString(nint text);
    [DllImport("combase")] static extern int RoGetActivationFactory(nint text,ref Guid id,out nint factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateItem(nint self,nint window,ref Guid guid,out nint value);


    [ComImport,Guid("5B0D3235-4DBA-4D44-8650-1D26397932C0"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMemoryBufferByteAccess { unsafe void GetBuffer(out byte* bytes,out uint length); }

    ID3D11Device? gpu;
    ID3D11DeviceContext? context;
    IDirect3DDevice? device;
    GraphicsCaptureSession? session;
    Direct3D11CaptureFramePool? pool;
    GraphicsCaptureItem? item;
    IDXGIOutputDuplication? duplication;
    ID3D11Texture2D? staging;
    Pixel origin;
    volatile bool closed;

    static GraphicsCaptureItem Item(nint window)
    {
        const string type="Windows.Graphics.Capture.GraphicsCaptureItem";
        Guid interop=new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        Guid iid=new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(WindowsCreateString(type,type.Length,out var text));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text,ref interop,out var factory));
            try
            {
                var entry=Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),3*IntPtr.Size);
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<CreateItem>(entry)(factory,window,ref iid,out var value));
                try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(value); }
                finally { Marshal.Release(value); }
            }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(text); }
    }

    void InitDevice()
    {
        D3D11.D3D11CreateDevice(null,DriverType.Hardware,DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0,FeatureLevel.Level_10_1],out gpu,out context).CheckError();
    }

    public bool Capture(Target target,Box client,byte[] pixels,out long capturedAt)
    {
        capturedAt=0;
        if(pool==null)
        {
            if(!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("WGC 不可用");
            InitDevice();
            item=Item(target.Window);
            item.Closed+=OnClosed;
            using var dxgi=gpu!.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer,out var inspectable));
            try { device=MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
            finally { Marshal.Release(inspectable); }
            pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size);
            session=pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled=false;
            session.StartCapture();
        }
        if(closed) throw new InvalidOperationException("窗口已关闭");
        using var frame=pool.TryGetNextFrame();
        if(frame==null) return false;
        // SystemRelativeTime is the compositor's QPC, not the copy timestamp.
        capturedAt=frame.SystemRelativeTime.Ticks;
        var border=target.FrameOrigin;
        var size=frame.ContentSize;
        if(size.Width!=item!.Size.Width || size.Height!=item.Size.Height)
            throw new InvalidOperationException("重新建立帧池");
        int x=Math.Clamp(client.X-border.X,0,Math.Max(0,size.Width-client.Width));
        int y=Math.Clamp(client.Y-border.Y,0,Math.Max(0,size.Height-client.Height));
        using var bitmap=SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask().GetAwaiter().GetResult();
        if(size.Width==client.Width && size.Height==client.Height)
            bitmap.CopyToBuffer(pixels.AsBuffer(0,client.Width*client.Height*4));
        else
        {
            using var buffer=bitmap.LockBuffer(BitmapBufferAccessMode.Read);
            var plane=buffer.GetPlaneDescription(0);
            if(x+client.Width>plane.Width || y+client.Height>plane.Height) throw new InvalidOperationException("客户区超出窗口");
            using var reference=buffer.CreateReference();
            unsafe
            {
                reference.As<IMemoryBufferByteAccess>().GetBuffer(out var bytes,out var length);
                var source=new ReadOnlySpan<byte>(bytes,(int)length);
                for(int row=0;row<client.Height;row++)
                    source.Slice(plane.StartIndex+(row+y)*plane.Stride+x*4,client.Width*4).CopyTo(pixels.AsSpan(row*client.Width*4));
            }
        }
        return true;
    }

    void OnClosed(GraphicsCaptureItem sender,object args) => closed=true;

    public bool Duplicate(Box area,byte[] pixels,out long capturedAt)
    {
        capturedAt=0;
        if(duplication==null)
        {
            InitDevice();
            using var dxgi=gpu!.QueryInterface<IDXGIDevice>();
            using var adapter=dxgi.GetAdapter();
            for(uint index=0;adapter.EnumOutputs(index,out var display).Success;index++)
            {
                using(display)
                {
                    var bounds=display.Description.DesktopCoordinates;
                    if(area.X<bounds.Left || area.Y<bounds.Top || area.X+area.Width>bounds.Right || area.Y+area.Height>bounds.Bottom) continue;
                    origin=new(bounds.Left,bounds.Top);
                    using var output=display.QueryInterface<IDXGIOutput1>();
                    duplication=output.DuplicateOutput(gpu!);
                    staging=gpu!.CreateTexture2D(new Texture2DDescription
                    {
                        Width=(uint)area.Width,Height=(uint)area.Height,
                        Format=Format.B8G8R8A8_UNorm, MipLevels=1,ArraySize=1,
                        SampleDescription=new SampleDescription(1,0),Usage=ResourceUsage.Staging,CPUAccessFlags=CpuAccessFlags.Read
                    });
                    break;
                }
            }
            if(duplication==null) throw new InvalidOperationException("客户区跨屏或无法复制");
        }
        var status=duplication.AcquireNextFrame(12,out var info,out var resource);
        if(status.Code==unchecked((int)0x887A0027)) return false;
        status.CheckError();
        try
        {
            using(resource)
            {
                if(info.LastPresentTime==0) return false;
                capturedAt=CaptureClock.FromQpc(info.LastPresentTime);
                using var texture=resource.QueryInterface<ID3D11Texture2D>();
                int x=area.X-origin.X,y=area.Y-origin.Y;
                if(x+area.Width>texture.Description.Width || y+area.Height>texture.Description.Height)
                    throw new NotSupportedException("桌面旋转，切换兼容采集");
                context!.CopySubresourceRegion(staging!,0,0,0,0,texture,0,
                    new Vortice.Mathematics.Box(x,y,0,x+area.Width,y+area.Height,1));
                context.Map(staging!,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None,out var mapped).CheckError();
                try
                {
                    for(int row=0;row<area.Height;row++)
                        Marshal.Copy(mapped.DataPointer+row*(int)mapped.RowPitch,pixels,row*area.Width*4,area.Width*4);
                }
                finally { context.Unmap(staging!,0); }
                return true;
            }
        }
        finally { duplication.ReleaseFrame(); }
    }

    public void Dispose()
    {
        if(item!=null) item.Closed-=OnClosed;
        session?.Dispose(); pool?.Dispose(); device?.Dispose();
        staging?.Dispose(); duplication?.Dispose();
        context?.Dispose(); gpu?.Dispose();
    }
}

