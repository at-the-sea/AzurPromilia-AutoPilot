using System.Buffers;
using OpenCvSharp;

namespace Apn.Core;

public readonly record struct Pixel(int X, int Y);
public readonly record struct World(double X, double Y)
{
    public double Distance(World b) => Math.Sqrt(Math.Pow(b.X-X, 2) + Math.Pow(b.Y-Y, 2));
    public double Bearing(World b) => Math.Atan2(b.X-X, b.Y-Y)*180/Math.PI;
    public World Mix(World b, double t) => new(X+(b.X-X)*t, Y+(b.Y-Y)*t);
}

public readonly record struct Box(int X, int Y, int Width, int Height)
{
    public Pixel Center => new(X+Width/2, Y+Height/2);
    public Rect Rect => new(X,Y,Width,Height);
    public bool Contains(Pixel p) => X <= p.X && p.X < X+Width && Y <= p.Y && p.Y < Y+Height;
    public Box Crop(int w, int h)
    {
        int x = Math.Clamp(X,0,w-1), y = Math.Clamp(Y,0,h-1);
        return new(x,y,Math.Clamp(Width-(x-X),1,w-x),Math.Clamp(Height-(y-Y),1,h-y));
    }
}

// One owner in Frames plus one reference for each active consumer. Mat headers over
// these arrays must never outlive the corresponding reference.
public sealed class Frame(nint hwnd, long sequence, long takenMs, string channel,
    int width, int height, byte[] bgra, Box content,long capturedAt) : IDisposable
{
    int references = 1;
    public readonly nint Hwnd = hwnd;
    public readonly long Sequence = sequence, TakenMs = takenMs, CapturedAt=capturedAt;
    public readonly int Width = width, Height = height;
    public readonly Box Content = content;
    public readonly string Channel = channel;
    public readonly byte[] Bgra = bgra;
    public Mat View() => Mat.FromPixelData(Height, Width, MatType.CV_8UC4, Bgra);
    internal Frame Retain() { Interlocked.Increment(ref references); return this; }
    public void Dispose()
    {
        if (Interlocked.Decrement(ref references)==0) ArrayPool<byte>.Shared.Return(Bgra);
    }
}

public sealed class Frames : IDisposable
{
    readonly Lock gate = new();
    Frame? slot;
    long probeSequence=-1;
    public void Probe(long sequence)=>Interlocked.Exchange(ref probeSequence,sequence);
    public bool ProbeRequested(long sequence)=>Volatile.Read(ref probeSequence)==sequence;
    public Frame? Read() { lock(gate) return slot?.Retain(); }
    public void Publish(Frame? frame)
    {
        Frame? old;
        lock(gate) { old = slot; slot = frame; }
        old?.Dispose();
    }
    public void Dispose() => Publish(null);
}

public enum Gesture { Key, Click, Drag, Scroll, Turn, Release }
public record Command(Gesture Kind, int Value=0, int DurationMs=60, Pixel At=default, Pixel To=default, long Barrier=0)
{
    public static Command Key(int key, int durationMs=60) => new(Gesture.Key,key,durationMs);
    public static Command Click(Pixel at) => new(Gesture.Click,At:at);
    public static readonly Command Release = new(Gesture.Release);
    public static bool WindowMode(Gesture kind,Bindings keys) => kind switch
    {
        Gesture.Key=>keys.WindowKeys, Gesture.Turn=>keys.WindowTurn,
        Gesture.Scroll=>keys.WindowScroll, Gesture.Drag=>keys.WindowDrag, _=>keys.WindowClick
    };
}

public record Bindings(int Forward=87, int Back=83, int Map=77, int Return=27,
    double PixelsPerDegree=8, bool WindowKeys=false, bool WindowClick=false,
    bool WindowTurn=false, bool WindowDrag=false, bool WindowScroll=false);

public sealed class Run(long id, nint hwnd, Bindings bindings,Func<nint,bool> foreground)
{
    readonly CancellationTokenSource cancellation = new();
    public long Id {get;} = id;
    public readonly nint Hwnd = hwnd;
    public readonly Bindings Keys = bindings;
    public CancellationToken Token => cancellation.Token;
    public void Cancel() => cancellation.Cancel();
    public bool CanAct(Gesture kind)=>Command.WindowMode(kind,Keys)||foreground(Hwnd);

    // The decision thread requests unique tickets. Only the input thread
    // may acknowledge the retirement of its in-process dispatch generation.
    long ticket;
    sealed record Acknowledged(long Ticket,long At);
    Acknowledged? acknowledged;
    public long NextBarrier()=>++ticket;
    public void AcknowledgeBarrier(long id,long at)=>Volatile.Write(ref acknowledged,new(id,at));
    public long? BarrierAt(long id)
    {
        var ack=Volatile.Read(ref acknowledged);
        return ack?.Ticket==id?ack.At:null;
    }
}

public static class CaptureClock
{
    public static long Now=>FromQpc(System.Diagnostics.Stopwatch.GetTimestamp());
    public static long FromQpc(long qpc)=> (long)((Int128)qpc*TimeSpan.TicksPerSecond/System.Diagnostics.Stopwatch.Frequency);
}

public record Plan(string Plugin, string Version, string Key, int Progress, Func<Run,int,IStep> Open);
public interface IStep : IDisposable
{
    Decision Inspect(Frame frame);
    void Lost();
}

public record Decision(string Status, int Progress, string Page="", string Layer="",
    World? Position=null, Command? Input=null, bool Done=false, string? Event=null,
    World[]? Rejoin=null, double? Heading=null, double? Camera=null, World? Prediction=null, string? Outcome=null,bool ProbeCapture=false);
public record Snapshot(long Id, string Plugin, string State, Decision Result);
