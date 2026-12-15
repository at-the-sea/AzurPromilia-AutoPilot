using Apn.Core;
using System.Runtime.InteropServices;

namespace Apn.Windows;

// All calls into the OS, including key-up, happen on this one thread.
public sealed class Input : IDisposable
{
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct Packet
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Wheel;
        [FieldOffset(20)] public uint MouseFlags;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Hwnd; public uint Id; public nuint W; public nint L; public uint Time; public Pixel At; public uint Reserved; }

    [DllImport("user32")] static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32")] static extern bool PeekMessageW(out Message msg,nint hwnd,uint min,uint max,uint remove);
    [DllImport("user32")] static extern uint SendInput(uint count,ref Packet input,int size);
    [DllImport("user32")] static extern bool PostMessageW(nint hwnd,uint msg,nint w,nint l);
    [DllImport("user32")] static extern int GetSystemMetrics(int id);
    [DllImport("user32")] static extern uint MapVirtualKeyW(uint key,uint type);

    sealed record Dispatch(Run Run, Command Order, int Width, int Height,long Until,int Generation);
    sealed record Held(Run Run,Target Window,Command Order,bool Message,long Since,long Until,int Generation);
    sealed record Retirement(Run Run,int Generation,long Ticket,long PublishAfter=0);
    const int ReleaseLimit=4;
    int releaseAttempts;
    long retryAt;
    Pixel mouseAt;
    bool releaseBlocked, retryExhausted;

    readonly Thread thread;
    readonly AutoResetEvent wake = new(false);
    readonly Action emergency;
    readonly Frames frames;
    readonly Lock gate;
    Dispatch? pending;
    Held? held;
    volatile bool ending;
    // Binding, cancellation, dispatch and revocation have one linearization
    // lock. Tick is the only producer of native input.
    int generation;
    Run? owner;
    Target? target;
    Retirement? retirement;
    bool emergencyInProgress;
    public volatile bool Registered;
    public volatile string DispatchNote="";
    public bool ReleaseFault=>Volatile.Read(ref releaseBlocked);

    public Input(Frames frames,Action emergency,Lock gate)
    {
        this.gate=gate;
        this.emergency=emergency;
        this.frames=frames;
        thread=new(Loop){Name="APN · F10",Priority=ThreadPriority.Highest,IsBackground=true};
        thread.Start();
    }

    public void Send(Run run,Command order,Frame frame)
    {
        if(order.Kind==Gesture.Release) { Release(run,order.Barrier); return; }
        lock(gate)
        {
            if(ending || emergencyInProgress || run.Token.IsCancellationRequested || owner?.Id>run.Id) return;
            if(owner!=run) { Revoke(); owner=run; }
            if(retirement!=null) return;
            pending=new(run,order,frame.Width,frame.Height,Environment.TickCount64+200,generation);
            wake.Set();
        }
    }

    public void Bind(Target? window)
    {
        lock(gate)
        {
            Revoke();
            target=window;
        }
    }

    public void Retire(Run run)
    {
        lock(gate)
        {
            run.Cancel();
            if(owner==run) Revoke();
        }
    }

    public void Release(Run run,long ticket=0)
    {
        lock(gate)
        {
            if(ending || emergencyInProgress || run.Token.IsCancellationRequested || owner?.Id>run.Id) return;
            if(ticket==0 && (owner!=run || retirement!=null)) return;
            Revoke();
            owner=run;
            if(ticket>0) retirement=new(run,generation,ticket);
        }
    }

    void Revoke()
    {
        generation++;
        pending=null;
        retirement=null;
        if(!ending) wake.Set();
    }

    void Loop()
    {
        Registered=RegisterHotKey(0,1,0x4000,0x79);
        try
        {
            while(!ending)
            {
                try
                {
                    if(PeekMessageW(out _,0,0x0312,0x0312,1))
                    {
                        lock(gate)
                        {
                            emergencyInProgress=true;
                            try
                            {
                                owner?.Cancel();
                                Revoke();
                                RetryRelease();
                                Up();
                                emergency();
                            }
                            finally { emergencyInProgress=false; }
                        }
                        continue;
                    }
                    lock(gate)
                    {
                        if(!ending) Tick();
                    }
                }
                catch(Exception e)
                {
                    DispatchNote=e.Message;
                    lock(gate) Up();
                }
                wake.WaitOne(4);
            }
        }
        finally
        {
            RetryRelease();
            while(held!=null && !retryExhausted)
            {
                Up();
                if(held!=null && !retryExhausted) Thread.Sleep(12);
            }
            UnregisterHotKey(0,1);
        }
    }

    Target? ReadyTarget(Run run,bool message)
    {
        var window=target;
        if(window==null || run.Hwnd!=window.Window || run.Token.IsCancellationRequested ||
            (!message && Target.GetForegroundWindow()!=window.Window)) return null;
        using var image=frames.Read();
        return image?.Hwnd==window.Window && window.Client is {Width:>0,Height:>0}?window:null;
    }

    nint previousFocus;
    void Tick()
    {
        long now=Environment.TickCount64;
        if(retirement is { } barrier)
        {
            // Start the interval on the input thread. Keep the same closeout
            // window on success and failure; the acknowledgment is not an OS receipt.
            if(barrier.PublishAfter==0)
                retirement=barrier=barrier with{PublishAfter=now+80};
            Up();
            if(now>=barrier.PublishAfter && barrier.Generation==generation &&
                owner==barrier.Run && !barrier.Run.Token.IsCancellationRequested)
            {
                barrier.Run.AcknowledgeBarrier(barrier.Ticket,CaptureClock.Now);
                retirement=null;
            }
            return;
        }
        if(releaseBlocked)
        {
            Up();
            return;
        }
        if(held is { } h)
        {
            var focus=Apn.Windows.Target.GetForegroundWindow();
            bool lost=previousFocus==h.Run.Hwnd && focus!=previousFocus;
            previousFocus=focus;
            if(lost)
            {
                if(h.Generation==generation) Revoke();
            }
            if(releaseAttempts>0 || h.Generation!=generation || ReadyTarget(h.Run,h.Message)==null) Up();
            else
            {
                if(h.Order.Kind==Gesture.Drag)
                {
                    double t=Math.Min(1,(double)(now-h.Since)/(h.Until-h.Since));
                    var a=h.Order.At; var b=h.Order.To;
                    mouseAt=new((int)(a.X+(b.X-a.X)*t),(int)(a.Y+(b.Y-a.Y)*t));
                    Move(h.Run.Hwnd,h.Message,mouseAt,true);
                }
                if(now>=h.Until) Up();
            }
        }
        if(releaseAttempts>0 || releaseBlocked) return;
        var d=pending;
        pending=null;
        if(d==null || d.Generation!=generation || d.Until<now) return;
        var cmd=d.Order;
        nint hwnd=d.Run.Hwnd;
        bool msg=Command.WindowMode(cmd.Kind,d.Run.Keys);
        if(ReadyTarget(d.Run,msg) is not { } target) { DispatchNote="等待目标窗口或前台焦点"; return; }
        var area=target.Client;
        if(area.Width!=d.Width || area.Height!=d.Height) return;
        if(!Up() || d.Run.Token.IsCancellationRequested || d.Generation!=generation) return;
        previousFocus=Apn.Windows.Target.GetForegroundWindow();
        DispatchNote=msg?"窗口消息":"前台";
        switch(cmd.Kind)
        {
            case Gesture.Key:
                held=new(d.Run,target,cmd,msg,now,now+Math.Clamp(cmd.DurationMs,15,1500),d.Generation);
                Key(hwnd,msg,cmd.Value,false);
                break;
            case Gesture.Drag:
            case Gesture.Click:
                if(!new Box(0,0,d.Width,d.Height).Contains(cmd.At)) break;
                Move(hwnd,msg,cmd.At,false);
                mouseAt=cmd.At;
                held=new(d.Run,target,cmd,msg,now,now+Math.Clamp(cmd.DurationMs,15,1200),d.Generation);
                if(msg) Post(hwnd,0x201,1,Pack(cmd.At));
                else Inject(new(){MouseFlags=2});
                break;
            case Gesture.Turn:
                if(msg) Move(hwnd,true,new(d.Width/2+cmd.Value,d.Height/2),false);
                else Inject(new(){MouseFlags=1,X=cmd.Value});
                break;
            case Gesture.Scroll:
                if(msg) Post(hwnd,0x20A,cmd.Value<<16,Pack(Screen(hwnd,cmd.At)));
                else { Move(hwnd,false,cmd.At,false); Inject(new(){MouseFlags=0x800,Wheel=cmd.Value}); }
                break;
        }
    }

    // A new human emergency press or orderly exit may try again. It
    // cannot reopen the blocked channel or change the original recipient.
    void RetryRelease()
    {
        if(held==null) return;
        retryExhausted=false;
        releaseAttempts=0;
        retryAt=0;
    }

    bool Up()
    {
        if(held is not { } h) return true;
        if(retryExhausted || Environment.TickCount64<retryAt) return false;
        bool delivered=false;
        try
        {
            delivered=h.Message && !h.Window.Alive ||
                (h.Order.Kind==Gesture.Key?Key(h.Run.Hwnd,h.Message,h.Order.Value,true):
                    h.Message?Post(h.Run.Hwnd,0x202,0,Pack(mouseAt)):Inject(new(){MouseFlags=4}));
        }
        catch(Exception e) { DispatchNote=e.Message; }
        if(delivered)
        {
            held=null;
            releaseAttempts=0;
            retryAt=0;
            return true;
        }
        retryAt=Environment.TickCount64+12;
        if(++releaseAttempts>=ReleaseLimit)
        {
            // Retire the input channel, not the task. Processing of image
            // evidence is independent. No later run can take over this key.
            releaseBlocked=retryExhausted=true;
            DispatchNote="抬键未能提交，输入已隔离；请确认游戏按键状态并重启 APN";
        }
        return false;
    }

    bool Key(nint hwnd,bool msg,int key,bool up) =>
        msg?Post(hwnd,up?0x101u:0x100u,key,(nint)(1u | MapVirtualKeyW((uint)key,0)<<16 | (up?0xC0000000u:0))):
            Inject(new(){Type=1,Key=(ushort)key,KeyFlags=up?2u:0});

    static Pixel Screen(nint hwnd,Pixel at) { Apn.Windows.Target.ClientToScreen(hwnd,ref at); return at; }
    static nint Pack(Pixel p) => (p.Y<<16)|(p.X&0xFFFF);
    void Move(nint hwnd,bool msg,Pixel at,bool held)
    {
        if(msg) { Post(hwnd,0x200,held?1:0,Pack(at)); return; }
        var p=Screen(hwnd,at);
        static int Unit(int x,int origin,int size) => (int)((x-GetSystemMetrics(origin))*65535L/Math.Max(1,GetSystemMetrics(size)-1));
        Inject(new(){MouseFlags=0xC001,X=Unit(p.X,76,78),Y=Unit(p.Y,77,79)});
    }
    bool Post(nint hwnd,uint code,nint w,nint l)
    {
        bool sent=PostMessageW(hwnd,code,w,l);
        if(!sent) DispatchNote="PostMessage 未提交";
        return sent;
    }
    bool Inject(Packet value)
    {
        bool sent=SendInput(1,ref value,40)==1;
        if(!sent) DispatchNote="SendInput 未提交";
        return sent;
    }
    public void Dispose()
    {
        lock(gate) { ending=true; Revoke(); wake.Set(); }
        thread.Join();
        wake.Dispose();
    }
}
