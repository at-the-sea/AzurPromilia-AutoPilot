using Apn.Core;
using OpenCvSharp;
using Box=Apn.Core.Box;
using View=Apn.Core.View;

namespace Apn.AzurPromilia;

public record Pages(string Version,Screen[] Screens,Edge[] Edges);
public record Profile(string Version,MapSpec Map,Dictionary<string,Feature> Features)
{
    public static Profile Load(string directory)
    {
        var file=Path.Combine(directory,"profile.json");
        return File.Exists(file)?Json.Read<Profile>(file):new("local",MapSpec.Empty,[]);
    }
}

public sealed class Game : IDisposable
{
    readonly Vision vision;
    readonly Graph graph;
    readonly Run run;
    public readonly Profile Profile;
    readonly Dictionary<string,int> missed=[];
    string previous="",goal="",overlay="";
    long waitUntil,unknownSince;
    int escapes,overlayAttempts;
    Edge? pending;
    readonly HashSet<(string Goal,int Progress)> probes=[];
    (string Goal,int Progress,long Sequence,long Until)? pendingProbe;
    public View Screen {get;private set;}=new("","",[]);
    public long Now=>Environment.TickCount64;
    public Bindings Keys=>run.Keys;
    public Frame Current {get;private set;}=null!;
    public Box Bounds=>Current.Content;
    public bool Ready=>Now>=waitUntil;
    public bool CanAct(Gesture kind)=>run.CanAct(kind);
    public long StopTicket()=>run.NextBarrier();
    public long? StopProcessedAt(long ticket)=>run.BarrierAt(ticket);
    public bool Stranded {get;private set;}
    public bool Combat=>Screen.Overlay=="ap:combat";
    public bool Blocked=>Screen.Overlay!="" || Screen.Page=="";
    public Mat Bgr {get;}=new();
    long processed=-1;
    public Game(Run run,string builtin,string directory)
    {
        this.run=run;
        Profile=Profile.Load(directory);
        var pages=Json.Read<Pages>(Path.Combine(builtin,"pages.json"));
        graph=new(pages.Screens,pages.Edges);
        if(!Profile.Features.ContainsKey("hud")) throw new InvalidDataException("请先在标定页采集世界 HUD");
        vision=new(directory,Profile.Features);
    }

    public Pixel? Find(string id)=>vision.Find(id,Current,Bgr);
    public void Observe(Frame frame)
    {
        run.Token.ThrowIfCancellationRequested();
        Current=frame;
        if(processed==frame.Sequence) return;
        processed=frame.Sequence;
        using var view=frame.View();
        Cv2.CvtColor(view,Bgr,ColorConversionCodes.BGRA2BGR);
        Screen=graph.Identify(Find,previous,goal,["close","safeBlank","acceptReward","reconnectFree"]);
        if(Screen.Page!=previous)
        {
            previous=Screen.Page;
            if(pending is { } journey && journey.To!=Screen.Page && Screen.Page!="")
                missed[journey.Id]=missed.GetValueOrDefault(journey.Id)+1;
            pending=null;
        }
        if(overlay!=Screen.Overlay || !Blocked)
        {
            overlay=Screen.Overlay;
            unknownSince=0;
            escapes=overlayAttempts=0;
        }
    }

    public Decision Report(string status,int progress,Command? action=null,int cooldownMs=450,
        bool done=false,string? milestone=null,World? position=null)
    {
        if(action!=null && action.Kind!=Gesture.Release)
        {
            if(!Ready || !CanAct(action.Kind)) action=null;
            else waitUntil=Now+cooldownMs;
        }
        return new(status,progress,Screen.Page,Screen.Overlay,position,action,done,milestone);
    }

    public Decision Clear(int progress)
    {
        if(unknownSince==0) unknownSince=Now;
        Decision Wait(string reason)=>Report(reason,progress,Command.Release);
        if(Combat) return Wait("战斗中，保留当前目标");
        if(Screen.Overlay=="ap:risk") return Wait("检测到消费或退出确认，等待关闭");
        if(!Ready) return Wait("等待画面确认");
        if(overlayAttempts<4)
        {
            if(Screen.Overlay=="ap:reconnect" && Find("reconnectFree") is { } retry)
            {
                if(!CanAct(Gesture.Click)) return Wait("切回游戏以重新连接");
                overlayAttempts++;
                return Report("重新连接",progress,Command.Click(retry),1800);
            }
            if(Screen.Overlay=="ap:reward" && Find("acceptReward") is { } settlement)
            {
                if(!CanAct(Gesture.Click)) return Wait("切回游戏以关闭结算");
                overlayAttempts++;
                return Report("关闭结算",progress,Command.Click(settlement));
            }
        }
        if(Now-unknownSince<(Screen.Overlay=="ap:loading"?12000:900)) return Wait("页面过渡，正在重认");
        if(escapes==0)
        {
            if(Find("close") is { } close)
            {
                if(!CanAct(Gesture.Click)) return Wait("切回游戏以关闭浮层");
                escapes++;
                return Report("关闭阻挡浮层",progress,Command.Click(close));
            }
            escapes++;
        }
        if(escapes==1)
        {
            if(Find("safeBlank") is { } blank)
            {
                if(!CanAct(Gesture.Click)) return Wait("切回游戏以处理浮层");
                escapes++;
                return Report("轻触安全区",progress,Command.Click(blank));
            }
            escapes++;
        }
        if(escapes==2)
        {
            if(!CanAct(Gesture.Key)) return Wait("切回游戏以返回");
            escapes++;
            return Report("单次返回后重新识别",progress,Command.Key(Keys.Return),850);
        }
        return Wait("未识别画面，安全脱困无效，请检查窗口");
    }

    public Decision Go(string target,int progress)
    {
        Stranded=false;
        if(goal!=target) { goal=target; missed.Clear(); pending=null; }
        if(Blocked) return Clear(progress);
        if(Screen.Page==target) { missed.Clear(); return Report("目标页面已就绪",progress); }
        if(!Ready) return Report("等待页面切换",progress);
        if(pendingProbe is { } observed && observed.Goal==target && observed.Progress==progress &&
            Current.Sequence!=observed.Sequence)
        {
            pendingProbe=null;
            missed.Clear();
            return Report("已取得独立画面，重新辨认入口",progress,Command.Release);
        }
        if(pending!=null && pending.From==Screen.Page)
        {
            missed[pending.Id]=missed.GetValueOrDefault(pending.Id)+1;
            pending=null;
        }
        var edge=graph.First(Screen.Page,target,e=>e.Requires==null || Screen.Has(e.Requires),missed);
        if(edge==null)
        {
            if(Screen.Page!="ap:world" && target!="ap:world")
                edge=graph.First(Screen.Page,"ap:world",e=>e.Requires==null || Screen.Has(e.Requires),missed);
            if(edge==null)
            {
                if(pendingProbe is { } probe && probe.Goal==target && probe.Progress==progress)
                {
                    if(Now<probe.Until)
                        return Report("等待采集健康探测，保留目标："+target,progress,Command.Release) with { ProbeCapture=true };
                    pendingProbe=null;
                }
                if(CaptureClock.Now-Current.CapturedAt>1500*TimeSpan.TicksPerMillisecond && probes.Add((target,progress)))
                {
                    pendingProbe=(target,progress,Current.Sequence,Now+2400);
                    return Report("入口耗尽且无新观测，探测采集："+target,progress,Command.Release) with { ProbeCapture=true };
                }
                Stranded=true;
                return Report("尝试过的入口不可用："+target,progress,Command.Release);
            }
        }
        var action=edge.Operation switch
        {
            "map"=>Command.Key(Keys.Map), "return"=>Command.Key(Keys.Return),
            _=>Command.Click(Screen.Hits[edge.Requires!])
        };
        if(!CanAct(action.Kind)) return Report("切回游戏以继续前往 "+target,progress);
        pending=edge;
        return Report("前往 "+target+" · "+edge.Id,progress,action,650);
    }

    public void Lost()
    {
        processed=-1;
        previous=goal=overlay="";
        pending=null;
        waitUntil=unknownSince=escapes=overlayAttempts=0;
        missed.Clear();
    }
    public void Dispose() { vision.Dispose(); Bgr.Dispose(); }
}
