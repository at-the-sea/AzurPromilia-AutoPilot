using System.Buffers;
using System.Runtime.InteropServices;
using Apn.Core;

namespace Apn.Windows;

public enum Source { Wgc, Dxgi, Print, Gdi }
public sealed class Capture(Frames frames) : IDisposable
{
    sealed record Binding(Target Window,Source First);
    readonly Lock gate=new();
    Binding? current;
    long sequence;
    public volatile string State="窗口未绑定";
    public volatile string SourceNote="";

    public void Bind(Target? window,Source first)
    {
        lock(gate)
        {
            frames.Publish(null);
            current=window==null?null:new(window,first);
            State=window==null?"窗口未绑定":"等待画面";
            SourceNote="";
            if(current is { } selected)
                new Thread(()=>Loop(selected)){IsBackground=true,Name="APN · Capture"}.Start();
        }
    }

    void Loop(Binding binding)
    {
        var window=binding.Window;
        var channel=binding.First;
        Box previous=default;
        Graphics? graphics=null;
        long started=0,lastSequence=0,lastUpdate=0;
        int black=0;
        bool hasFrame=false;
        void Reset(string reason,bool next=true)
        {
            lock(gate)
            {
                if(!ReferenceEquals(current,binding)) return;
                State=reason;
                frames.Publish(null);
                hasFrame=false;
                if(next) channel=(Source)(((int)channel+1)%4);
            }
            graphics?.Dispose();
            graphics=null;
            started=Environment.TickCount64;
            black=0;
        }
        try
        {
            while(ReferenceEquals(Volatile.Read(ref current),binding))
            {
                Thread.Sleep(45);
                var area=window.Client;
                if(area.Width<=0 || area.Height<=0)
                {
                    Reset(window.Alive?"窗口已最小化或隐藏":"窗口未找到",false);
                    previous=default;
                    Thread.Sleep(300);
                    continue;
                }
                if(previous!=area) { Reset("客户区变化，重新采集",false); previous=area; }
                if(channel is Source.Dxgi or Source.Gdi && Target.GetForegroundWindow()!=window.Window)
                {
                    Reset("桌面采集需要可见窗口");
                    continue;
                }
                byte[]? pixels=ArrayPool<byte>.Shared.Rent(checked(area.Width*area.Height*4));
                try
                {
                    // For a synchronous source the call start is a conservative
                    // lower bound; WGC and DXGI supply the actual composition time.
                    long capturedAt=CaptureClock.Now;
                    bool updated=channel switch
                    {
                        Source.Wgc => (graphics??=new()).Capture(window,area,pixels,out capturedAt),
                        Source.Dxgi => (graphics??=new()).Duplicate(area,pixels,out capturedAt),
                        _ => Copy(window.Window,area,pixels,channel==Source.Print)
                    };
                    if(!updated)
                    {
                        // A static view can legitimately yield no new frames. Do not
                        // restamp it or let an uninitialized source wait indefinitely.
                        long now=Environment.TickCount64;
                        if(!hasFrame && now-started>1200) Reset("无画面，切换采集");
                        else if(hasFrame && frames.ProbeRequested(lastSequence) && now-lastUpdate>650)
                            Reset("运动或核验缺少独立帧，切换采集");
                        else if(hasFrame && now-lastUpdate>1500)
                            State="静态画面或采集暂未更新";
                        continue;
                    }
                    long taken=Environment.TickCount64;
                    var bounds=Content(pixels,area.Width,area.Height);
                    if(bounds.Width<=0)
                    {
                        if(++black>=3) Reset("持续黑屏，切换采集");
                        continue;
                    }
                    black=0;
                    lock(gate)
                    {
                        if(!ReferenceEquals(current,binding)) return;
                        lastSequence=++sequence;
                        lastUpdate=taken;
                        frames.Publish(new(window.Window,lastSequence,taken,channel.ToString(),area.Width,area.Height,pixels,bounds,capturedAt));
                        pixels=null;
                        hasFrame=true;
                        State="画面可用";
                    }
                }
                catch(Exception e)
                {
                    SourceNote=channel+": "+e.Message;
                    Reset("采集不可用，正在切换");
                    Thread.Sleep(150);
                }
                finally { if(pixels!=null) ArrayPool<byte>.Shared.Return(pixels); }
            }
        }
        finally { graphics?.Dispose(); }
    }

    // Symmetric black bars only. Dark UI elements on a single edge do not
    // change the anchor coordinate system.
    static Box Content(byte[] pixels,int w,int h)
    {
        bool Lit(int x,int y)
        {
            int i=4*(y*w+x);
            return (pixels[i]|pixels[i+1]|pixels[i+2])>7;
        }
        bool Row(int y) { for(int x=0;x<w;x+=Math.Max(1,w/128)) if(Lit(x,y)) return true; return false; }
        bool Col(int x) { for(int y=0;y<h;y+=Math.Max(1,h/128)) if(Lit(x,y)) return true; return false; }
        int top=0,left=0;
        while(top<h/2 && !Row(top) && !Row(h-1-top)) top++;
        if(top>=h/2) return default;
        while(left<w/2 && !Col(left) && !Col(w-1-left)) left++;
        return new(left,top,w-2*left,h-2*top);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public int Size,Width,Height;
        public short Planes,Bits;
        public int Compression,ImageSize,X,Y,Colors,Important;
    }
    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window,nint dc);
    [DllImport("user32")] static extern bool PrintWindow(nint window,nint dc,uint flags);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern nint CreateDIBSection(nint dc,ref Header info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32")] static extern bool BitBlt(nint dst,int x,int y,int w,int h,nint src,int sx,int sy,uint op);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern bool GdiFlush();

    static bool Copy(nint hwnd,Box r,byte[] pixels,bool print)
    {
        var header=new Header{Size=40,Width=r.Width,Height=-r.Height,Planes=1,Bits=32};
        var source=GetDC(0);
        var dc=CreateCompatibleDC(source);
        var bitmap=CreateDIBSection(source,ref header,0,out var bits,0,0);
        var old=SelectObject(dc,bitmap);
        try
        {
            if(bits==0 || !(print?PrintWindow(hwnd,dc,3):BitBlt(dc,0,0,r.Width,r.Height,source,r.X,r.Y,0xCC0020)))
                throw new InvalidOperationException("无法读取客户区");
            GdiFlush();
            Marshal.Copy(bits,pixels,0,r.Width*r.Height*4);
            return true;
        }
        finally
        {
            SelectObject(dc,old);
            DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(0,source);
        }
    }
    public void Dispose() => Bind(null,default);
}
