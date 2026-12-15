using System.Diagnostics;
using System.Runtime.InteropServices;
using Apn.Core;

namespace Apn.Windows;

public sealed record Target(long Handle,int Pid,string Title,string Executable)
{
    public nint Window => (nint)Handle;

    [DllImport("user32")] static extern bool GetClientRect(nint window,out Bounds bounds);
    [DllImport("user32")] static extern bool IsIconic(nint window);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window,out int pid);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    public static bool Foreground(nint window)=>GetForegroundWindow()==window;
    [DllImport("user32")] internal static extern bool ClientToScreen(nint window,ref Pixel point);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint window);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint window,int key,out Bounds rect,int size);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int L,T,R,B; }

    public bool Alive => GetWindowThreadProcessId(Window,out var owner)!=0 && owner==Pid;
    public uint Dpi => GetDpiForWindow(Window);
    public Box Client
    {
        get
        {
            Pixel origin=default;
            if(!Alive || IsIconic(Window) || !IsWindowVisible(Window) ||
                !GetClientRect(Window,out var r) || !ClientToScreen(Window,ref origin)) return default;
            return new(origin.X,origin.Y,r.R,r.B);
        }
    }

    internal Pixel FrameOrigin => DwmGetWindowAttribute(Window,9,out var rect,16)==0 ? new(rect.L,rect.T) : default;

    public static List<Target> List(string[] processes)
    {
        List<Target> result=[];
        foreach(var name in processes)
        foreach(var p in Process.GetProcessesByName(name))
        {
            using(p)
            {
                try
                {
                    if(p.MainWindowHandle!=0)
                        result.Add(new(p.MainWindowHandle,p.Id,p.MainWindowTitle,p.ProcessName));
                }
                catch(InvalidOperationException) { /* closed during enumeration */ }
            }
        }
        return result;
    }
}
