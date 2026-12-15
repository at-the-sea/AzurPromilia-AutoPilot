global using System.IO;
global using System.Text.Json;
global using Apn.Core;
global using Apn.Windows;
global using Apn.AzurPromilia;
using Apn.Plugins;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Apn.Desktop;

public record Settings(Bindings Keys,Source Source=Source.Wgc,bool Developer=false,
    string? Preferred=null,string? ProfileId=null,string? ProfileVersion=null,string? Catalog=null);

public sealed partial class Workbench : Window
{
    [STAThread]
    static int Main(string[] args)
    {
        using var instance=new Mutex(true,args.Contains("--check")?"Local\\APN.Check":"Local\\APN.Workbench",out bool first);
        if(!first) return 2;
        var app=new Application();
        try { return app.Run(new Workbench(args.Contains("--check"))); }
        catch(Exception error)
        {
            if(!args.Contains("--check")) MessageBox.Show(error.Message,"APN");
            return 1;
        }
    }

    const string Home="https://apn.local/index.html";
    readonly string builtin=Path.Combine(AppContext.BaseDirectory,"builtin");
    readonly string data;
    readonly string local;
    readonly string routes;
    string ProfileDir => config.ProfileId is { } id && config.ProfileVersion is { } version
        ? workshop.DirectoryOf(id,version) : local;
    readonly Journal journal;
    readonly Workshop workshop;
    readonly Frames frames=new();
    readonly Capture capture;
    readonly Engine engine;
    readonly Lock commandGate=new();
    readonly Input? input;
    readonly bool check;
    readonly WebView2 browser=new();
    readonly TextBlock native=new(){Margin=new(18,0,18,0),VerticalAlignment=VerticalAlignment.Center};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(160)};
    readonly DispatcherTimer timeout=new(){Interval=TimeSpan.FromSeconds(35)};
    Settings config;
    Target? target;
    bool ready,exiting;
    int ticks;

    Workbench(bool check)
    {
        this.check=check;
        data=check?Path.Combine(Path.GetTempPath(),"APN.Check",Guid.NewGuid().ToString("N")):
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"APN");
        local=Path.Combine(data,"personal","calibration");
        routes=Path.Combine(data,"personal","routes");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(routes);
        journal=new(Path.Combine(data,"records"));
        workshop=new(Path.Combine(data,"workshop"),"AzurPromilia","sprout");
        config=new(new());
        try
        {
            var path=Path.Combine(data,"settings.json");
            if(File.Exists(path)) config=Json.Read<Settings>(path);
            if(config.ProfileId is { } id && config.ProfileVersion is { } version)
            {
                var active=workshop.CheckedVersion(id,version);
                if(!File.Exists(Path.Combine(active,"profile.json"))) throw new InvalidDataException("选择的版本不含标定");
            }
        }
        catch(Exception e) { config=new(new()); journal.Note("恢复本地设置："+e.Message); }
        capture=new(frames);
        engine=new(frames,(run,cmd,frame)=>input?.Send(run,cmd,frame),run=>input?.Release(run),
            run=>{if(input!=null)input.Retire(run);else run.Cancel();},journal,Target.Foreground,commandGate);
        if(!check) input=new(frames,()=>engine.Stop("紧急停止"),commandGate);
        Title="APN  ·  新芽工作台";
        Width=1360; Height=880; MinWidth=940; MinHeight=650;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        if(check) { ShowActivated=false; ShowInTaskbar=false; Opacity=0; }
        var root=new DockPanel();
        var top=new DockPanel{Background=Brushes.White,Height=44};
        Button Control(string text,Action click)
        {
            var button=new Button{Content=text,Padding=new(14,4,14,4),Margin=new(0,6,12,6),Background=Brushes.White};
            button.Click+=(_,_)=>click();
            DockPanel.SetDock(button,Dock.Right);
            top.Children.Add(button);
            return button;
        }
        buttonStop=Control("停止   F10",()=>engine.Stop());
        buttonStop.Foreground=Brushes.Firebrick;
        buttonPause=Control("暂停",TogglePause);
        top.Children.Add(native);
        DockPanel.SetDock(top,Dock.Top);
        root.Children.Add(top);
        root.Children.Add(browser);
        Content=root;
        Loaded+=OnLoad;
        timer.Tick+=Tick;
        timeout.Tick+=(_,_)=>Application.Current.Shutdown(5);
        Closed+=(_,_)=>Shutdown();
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Shutdown();
        AppDomain.CurrentDomain.UnhandledException+=(_,_)=>Shutdown();
    }
    readonly Button buttonPause,buttonStop;
    void TogglePause()
    {
        if(engine.Snapshot.State=="已暂停") engine.Resume(target?.Window??0,config.Keys);
        else engine.Pause();
    }

    readonly Lock shutdownGate=new();
    void Shutdown()
    {
        lock(shutdownGate)
        {
            if(exiting) return;
            exiting=true;
            engine.Dispose();
            input?.Dispose();
            capture.Dispose();
            frames.Dispose();
            frozen?.Dispose();
            journal.Dispose();
        }
    }

    async void OnLoad(object sender,RoutedEventArgs args)
    {
        try
        {
            if(check)
            {
                timeout.Start();
                var pages=Json.Read<Pages>(Path.Combine(builtin,"pages.json"));
                var graph=new Graph(pages.Screens,pages.Edges);
                if(graph.Warnings.Count!=0) throw new InvalidDataException(string.Join("; ",graph.Warnings));
                using var sift=OpenCvSharp.Features2D.SIFT.Create();
                _=OpenCvSharp.Cv2.GetVersionString();
            }
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"webview"));
            await browser.EnsureCoreWebView2Async(env);
            var web=browser.CoreWebView2;
            web.Settings.AreDevToolsEnabled=config.Developer;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.Settings.AreHostObjectsAllowed=false;
            web.Settings.IsWebMessageEnabled=true;
            web.SetVirtualHostNameToFolderMapping("apn.local",Path.Combine(AppContext.BaseDirectory,"web"),CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting+=(_,e)=>{e.Cancel=e.Uri!=Home; if(!e.Cancel) ready=false;};
            web.NewWindowRequested+=(_,e)=>e.Handled=true;
            web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            web.DownloadStarting+=(_,e)=>e.Cancel=true;
            web.WebMessageReceived+=Receive;
            web.Navigate(Home);
            timer.Start();
        }
        catch(Exception e)
        {
            native.Text="WebView2 未启动："+e.Message;
            if(check) Application.Current.Shutdown(4);
        }
    }

    void Send(string type,object? value)
    {
        if(!exiting && browser.CoreWebView2?.Source==Home)
            browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{type,value},Json.Web));
    }

    void Tick(object? sender,EventArgs args)
    {
        if(exiting) return;
        if(!check && ++ticks%15==0 && (target==null || !target.Alive)) Detect();
        if(!check && ticks%5==0)
        {
            using var current=frames.Read();
            timer.Interval=TimeSpan.FromMilliseconds(current!=null && Environment.TickCount64-current.TakenMs>500?200:160);
        }
        if(!ready || WindowState==WindowState.Minimized || !IsVisible) return;
        var state=engine.Snapshot;
        buttonPause.Content=state.State=="已暂停"?"继续":"暂停";
        native.Text=$"APN    /    {target?.Title??"未绑定游戏窗口"}    ·    {state.State}   {state.Plugin}    ·    "+
            (input?.ReleaseFault==true?"抬键未确认，请检查游戏并重启 APN":
                input?.Registered==true?"F10 急停就绪":"F10 不可用，请使用停止按钮");
        using var frame=frames.Read();
        Send("snapshot",new {state.Id,state.Plugin,state.State,state.Result,
            captureState=capture.State,capture.SourceNote,input=input?.DispatchNote,hotkey=input?.Registered,
            title=target?.Title,dpi=target?.Dpi,channel=frame?.Channel,width=frame?.Width,height=frame?.Height,
            frame=frame?.Sequence,ageMs=frame==null?(long?)null:Environment.TickCount64-frame.TakenMs});
    }

    static readonly string[] Processes=["AzurPromilia","AzurPromiliaJP"];
    List<Target> windows=[];
    void Detect()
    {
        windows=Target.List(Processes);
        Send("windows",windows.Select(t=>new{t.Handle,t.Pid,t.Title,t.Executable}));
        var candidate=windows.FirstOrDefault(t=>t.Executable==config.Preferred)??windows.FirstOrDefault();
        if(target?.Alive==true) return;
        if(target!=null)
        {
            engine.WindowLost();
            Bind(null);
        }
        // Resolve candidates on startup, but capture only following an explicit
        // bind or a user's saved selection.
        if(candidate!=null && config.Preferred==candidate.Executable)
        {
            Bind(candidate);
            engine.WindowRestored(candidate.Window,config.Keys);
        }
    }

    void Bind(Target? next)
    {
        input?.Bind(next);
        target=next;
        capture.Bind(next,config.Source);
    }

    void Save(Settings? replacement=null)
    {
        Json.Save(Path.Combine(data,"settings.json"),replacement??config);
        if(replacement!=null) config=replacement;
        Send("config",config);
    }

    void Start(JsonElement args)
    {
        if(target==null || !target.Alive) throw new InvalidOperationException("请先绑定游戏窗口");
        string kind=args.GetProperty("kind").GetString()!;
        string directory=ProfileDir;
        List<Plan> plans=[];
        if(kind is "daily" or "both")
            plans.Add(Daily.Create(builtin,directory,args.GetProperty("category").GetString()=="mail"?"mail":"daily"));
        if(kind is "patrol" or "both")
        {
            var route=args.GetProperty("route").Deserialize<Route>(Json.Web)!;
            route.Validate();
            plans.Add(Patrol.Create(builtin,directory,route,args.GetProperty("resume").GetBoolean()?journal.Progress(route.Key()):0));
        }
        if(plans.Count==0) throw new InvalidDataException("任务类型无效");
        engine.Start(plans,target.Window,config.Keys);
    }
}

