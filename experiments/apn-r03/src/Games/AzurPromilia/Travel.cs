using Apn.Core;
using OpenCvSharp;
using Box=Apn.Core.Box;

namespace Apn.AzurPromilia;

public sealed class Travel : IDisposable
{
    readonly Game game;
    readonly Atlas atlas;
    readonly Ground ground;
    readonly Segment[] plan;
    readonly Route route;
    readonly Mat gray=new();
    World? near,previous,pulseStart;
    double speed=5;
    long sampled,pulseEnd,turnEnd;
    double? heading,camera;
    int misses,blocked,anchorTries,mapAttempts,turnAttempts,interactionAttempts,independentMisses,corridorMisses;
    bool needsMap=true,interrupted;
    Located? settled;
    long stopTicket,stopRequested;
    const long Freshness=1200*TimeSpan.TicksPerMillisecond;
    Anchor? teleport;
    World[] path=[];
    int leg;
    long frame=-1;
    long requestedAt;
    double? turnFrom;
    int turnPixels;
    double sensitivity;

    public Travel(Game game,string directory,Route route,int index)
    {
        this.game=game;
        this.route=route;
        var spec=game.Profile.Map;
        if(route.MapVersion!=spec.Version) throw new InvalidDataException("路线与新芽山谷底图版本不一致");
        ground=new([..spec.Roads,..route.Corridors??[]],route.Fences);
        plan=ground.Preview(route);
        atlas=new(directory,spec);
        sensitivity=Math.Clamp(game.Keys.PixelsPerDegree,.2,100);
        if(route.Teleport && index==0) teleport=Closest(route.Points[index]);
    }

    Anchor? Closest(Waypoint point)=>atlas.Spec.Anchors.Where(a=>a.Layer==point.Layer)
        .OrderBy(a=>a.Landing.Distance(point.Point)).FirstOrDefault();
    public void Reset()
    {
        game.Lost();
        near=previous=pulseStart=null;
        needsMap=true;
        misses=leg=0;
        turnFrom=heading=camera=null;
        path=[];
        sampled=turnEnd=pulseEnd=0;
        speed=5;
        stopTicket=0;
        settled=null;
        requestedAt=0;
        sensitivity=Math.Clamp(game.Keys.PixelsPerDegree,.2,100);
        frame=-1;
    }

    public void Next()
    {
        blocked=anchorTries=leg=mapAttempts=turnAttempts=interactionAttempts=independentMisses=corridorMisses=0;
        path=[];
        pulseStart=null;
        stopTicket=0;
        settled=null;
        requestedAt=0;
    }

    Decision OnMap(int index)
    {
        if(game.Screen.Page=="ap:detail" && teleport is { } anchor)
        {
            // Require the identity of the selected free anchor and an explicit
            // free-teleport control. The map marker is never an arrival.
            if(game.Find("anchor-"+anchor.Id)!=null && game.Find("teleportFree") is { } button)
            {
                if(!game.CanAct(Gesture.Click)) return game.Report("切回游戏以免费传送",index);
                teleport=null;
                needsMap=true;
                near=null;
                return game.Report("传送后重新配准",index,Command.Click(button),1800);
            }
            if(++anchorTries>2) teleport=null;
            return Go("ap:zone",index);
        }
        if(game.Screen.Page!="ap:zone") return Go("ap:zone",index);
        var area=atlas.Spec.BigMap.Pixels(game.Bounds);
        if(atlas.Register(gray,area) is not { } registration)
        {
            if(!game.CanAct(Gesture.Key)) return game.Report("切回游戏以重开区域地图",index);
            if(++mapAttempts>3) return Skip(index,"多次重开区域地图仍无法配准");
            return game.Report("地形匹配不足，重新打开区域地图",index,Command.Key(game.Keys.Return),1000);
        }
        if(teleport is { } destination)
        {
            var mark=registration.Invert(atlas.Spec.AtlasAt(destination.Marker));
            bool inArea=area.Contains(mark);
            if(!game.CanAct(inArea?Gesture.Click:Gesture.Drag)) return game.Report("切回游戏以查找锚点",index);
            if(++anchorTries>5)
            {
                teleport=null;
                return game.Report("锚点不可达，改从实测位置接回",index);
            }
            if(!inArea)
            {
                var center=area.Center;
                Pixel end=new(center.X+Math.Clamp(center.X-mark.X,-area.Width/3,area.Width/3),
                    center.Y+Math.Clamp(center.Y-mark.Y,-area.Height/3,area.Height/3));
                return game.Report("调整地图交互区域",index,new(Gesture.Drag,0,420,center,end),800);
            }
            if(game.Find("marker-"+destination.Id) is { } icon && area.Contains(icon) &&
                Math.Abs(icon.X-mark.X)+Math.Abs(icon.Y-mark.Y)<Math.Max(20,area.Height/15))
                return game.Report("核对传送锚点",index,Command.Click(icon),800);
            return game.Report("无法核对锚点图标",index);
        }
        if(game.Find("player") is not { } player || !area.Contains(player))
        {
            var center=game.Find("center");
            if(!game.CanAct(center!=null?Gesture.Click:Gesture.Key)) return game.Report("切回游戏以定位玩家",index);
            if(++mapAttempts>3)
            {
                if(Closest(route.Points[index]) is { } fallback && anchorTries==0)
                {
                    teleport=fallback;
                    return game.Report("找不到玩家标记，尝试已标定锚点",index);
                }
                return Skip(index,"区域地图未能确认玩家标记");
            }
            if(center is { } at) return game.Report("重新居中",index,Command.Click(at),800);
            return game.Report("未发现玩家标记，重开区域地图",index,Command.Key(game.Keys.Return),1000);
        }
        var pixel=registration.Project(player);
        near=atlas.Spec.WorldAt(pixel.X,pixel.Y);
        mapAttempts=0;
        previous=null;
        path=[];
        misses=0;
        needsMap=false;
        return Go("ap:world",index);
    }

    public Decision Move(Frame current,int index)
    {
        game.Observe(current);
        if(game.Blocked)
        {
            if(!interrupted) { interrupted=true; Reset(); }
            return game.Clear(index);
        }
        interrupted=false;
        var point=route.Points[index];
        if(point.Mode!="ground" || point.Action is "takeoff" or "land" ||
            index>0 && route.Points[index-1].Layer!=point.Layer)
            return Skip(index,plan[index].Gap??"未校准的跨层区域");
        if(!game.Ready) return game.Report("等待操作结果",index,position:previous);
        bool fresh=frame!=current.Sequence;
        if(fresh)
        {
            frame=current.Sequence;
            Cv2.CvtColor(game.Bgr,gray,ColorConversionCodes.BGR2GRAY);
        }
        if(needsMap || near==null || teleport!=null) return OnMap(index);
        if(game.Screen.Page!="ap:world") return Go("ap:world",index);
        long? stoppedAt=stopTicket==0?null:game.StopProcessedAt(stopTicket);
        bool recent=current.CapturedAt>0 && CaptureClock.Now-current.CapturedAt<Freshness;
        bool mayLocate=recent && fresh && (stopTicket==0 ||
            stoppedAt is { } fence && current.CapturedAt>fence);
        if(stopTicket!=0 && game.Now-stopRequested>2400)
        {
            if(++independentMisses>=3) return Skip(index,"停步后没有稳定的独立观测");
            stopTicket=0;
            settled=null;
            needsMap=true;
            return game.Report("停步证据不足，重定位",index,Command.Release,position:previous)
                with { ProbeCapture=!recent };
        }
        if(!mayLocate)
        {
            if(stopTicket!=0)
                return game.Report("等待输入屏障后的独立画面",index,position:previous)
                    with { ProbeCapture=!recent };
            if(!recent)
            {
                pulseStart=null;
                turnFrom=null;
                return game.Report("移动缺少新观测，停步检查采集",index,Command.Release,position:previous)
                    with { ProbeCapture=true };
            }
            return game.Report("等待当前世界画面",index,position:previous);
        }

        var area=atlas.Spec.MiniMap.Pixels(game.Bounds);
        if(game.Find("miniCenter") is { } c)
            area=new Box(c.X-area.Width/2,c.Y-area.Height/2,area.Width,area.Height).Crop(current.Width,current.Height);
        var now=game.Now;
        var match=atlas.Track(gray,area,near.Value,misses<2?56:200);
        double seconds=Math.Max(.01,(current.CapturedAt-sampled)/(double)TimeSpan.TicksPerSecond);
        if(match is not { } position || previous is { } p && p.Distance(position)>Math.Max(10,seconds*30))
        {
            if(++misses>=5) { needsMap=true; pulseStart=null; turnFrom=null; }
            return game.Report(needsMap?"重开大地图定位":"小地图失配，扩大搜索",index,Command.Release);
        }
        misses=0;
        var last=previous;
        previous=near=position;
        sampled=current.CapturedAt;
        double? Bearing(string feature)
        {
            if(game.Find(feature) is not { } tip || tip==area.Center) return null;
            return Math.Atan2(tip.X-area.Center.X,area.Center.Y-tip.Y)*180/Math.PI;
        }
        heading=Bearing("heading");
        camera=Bearing("camera");
        double distance=position.Distance(point.Point);
        Decision Report(string status,Command? input=null)=> game.Report(status,index,input,0,position:position)
            with { Heading=heading, Camera=camera, Rejoin=path };
        bool crossed=point.Action=="pass" && last.HasValue && seconds<1.5 &&
            Ground.Project(point.Point,last.Value,position).Foot.Distance(point.Point)<=point.Radius &&
            ground.Covers(last.Value,position,point.Layer);
        if(crossed || distance<=point.Radius && ground.Covers(position,point.Point,point.Layer))
        {
            if(point.Action!="pass")
            {
                if(stopTicket==0)
                {
                    stopTicket=game.StopTicket();
                    stopRequested=game.Now;
                    settled=null;
                    pulseStart=null;
                    return Report("停步，等待输入线程屏障",Command.Release with{Barrier=stopTicket});
                }
                var sample=new Located(current.Sequence,current.CapturedAt,position);
                // MayLocate ensures this is sampled only after the matching
                // input-thread retirement. A single post-stop frame never passes.
                if(settled is not { } first || first.Point.Distance(position)>.35)
                {
                    settled=sample;
                    return Report("停步后已定位，等待第二次观测");
                }
                if(!sample.StationaryAfter(first,stoppedAt!.Value))
                    return Report("停步后再次核对位置");
            }
            if(point.Action=="interact" && game.Find("interactionDone")==null)
            {
                if(game.Find("interactFree") is { } hit)
                {
                    if(!game.CanAct(Gesture.Click)) return Report("切回游戏以交互");
                    if(interactionAttempts++<4)
                    {
                        stopTicket=0;
                        settled=null;
                        return game.Report("核对免费交互结果",index,Command.Click(hit),900,position:position);
                    }
                }
                return Skip(index,"未取得交互完成证据");
            }
            return game.Report("实测通过目标",index+1,Command.Release,milestone:"到达",position:position);
        }
        stopTicket=0;
        settled=null;
        if(now<turnEnd || now<pulseEnd) return Report("观察实际位移");
        if(pulseStart is { } start)
        {
            if(!game.CanAct(Gesture.Key)) { pulseStart=null; return Report("切回游戏以继续移动",Command.Release); }
            double moved=start.Distance(position);
            pulseStart=null;
            if(moved<.45)
            {
                path=[];
                if(++blocked==1)
                {
                    double reverse=(camera??heading??start.Bearing(point.Point))+180;
                    var retreat=ground.Pulse(position,reverse,speed,450,point.Layer);
                    if(retreat.DurationMs>0)
                    {
                        pulseEnd=now+retreat.DurationMs+50;
                        return Report("受阻，沿已确认走廊短距后退",Command.Key(game.Keys.Back,retreat.DurationMs));
                    }
                    return Turn(35,"受阻，原地调向");
                }
                if(blocked==2) return Turn(35,"受阻，局部调向");
                if(blocked==3 && Closest(point) is { } anchor)
                {
                    teleport=anchor;
                    needsMap=true;
                    return Report("退回附近锚点",Command.Release);
                }
                return Skip(index,"连续受阻");
            }
            blocked=0;
            speed=Math.Clamp(moved/Math.Max(.5,(pulseEnd-requestedAt)/1000d),1,20);
        }
        if(path.Length>0 && leg<path.Length && !ground.Covers(position,path[leg],point.Layer))
            return Replan("偏出已确认的当前路段");
        if(path.Length==0 || leg>=path.Length)
        {
            path=ground.Path(position,point.Point,point.Layer);
            if(path.Length<2) return Skip(index,"没有安全接回路径");
            leg=1;
        }
        while(leg<path.Length-1 && position.Distance(path[leg])<=1.5 && ground.Covers(position,path[leg+1],point.Layer)) leg++;
        var aim=path[leg];
        double left=position.Distance(aim);
        bool bend=leg<path.Length-1 && Math.Abs(Ground.Turn(position.Bearing(aim),aim.Bearing(path[leg+1])))>35;
        if(!bend && leg<path.Length-1 && left<speed)
        {
            var after=path[leg+1];
            var ahead=aim.Mix(after,Math.Clamp((speed-left)/Math.Max(.1,aim.Distance(after)),0,1));
            if(ground.Covers(position,ahead,point.Layer)) aim=ahead;
        }
        if(!ground.Covers(position,aim,point.Layer)) return Replan("实际执行段未落在已确认走廊");
        if((camera??heading) is not { } bearing) return Report("等待朝向标定",Command.Release);
        if(turnFrom is { } old)
        {
            double diff=Ground.Turn(old,bearing);
            if(Math.Abs(diff)>3 && Math.Sign(diff)==Math.Sign(turnPixels))
            {
                sensitivity=Math.Clamp(Math.Abs(turnPixels/diff),.2,100);
                turnAttempts=0;
            }
            else if(++turnAttempts>=4)
            {
                turnFrom=null;
                turnAttempts=0;
                if(++blocked==1) { needsMap=true; return Report("转向未证实，重定位",Command.Release); }
                return Skip(index,"转向缺少可确认变化");
            }
            turnFrom=null;
        }
        double angle=Ground.Turn(bearing,position.Bearing(aim));
        if(Math.Abs(angle)>(left<7?6:12)) return Turn(angle,"转向修正");
        if(!game.CanAct(Gesture.Key)) return Report("切回游戏以继续前进");
        double maxSeconds=Math.Min(bend?.7:1.5,position.Distance(aim)/speed);
        int requestedMs=(int)(Math.Clamp((left-Math.Min(point.Radius*.5,1))/speed,.08,1.5)*1000);
        var (duration,predicted)=ground.Pulse(position,bearing,speed,Math.Min(requestedMs,(int)(maxSeconds*1000)),point.Layer);
        if(duration==0)
        {
            if(Math.Abs(angle)>1.5) return Turn(angle,"走廊边缘先精确调向");
            return Replan("即使短脉冲也不能确认在走廊内");
        }
        corridorMisses=0;
        pulseStart=position;
        requestedAt=now;
        pulseEnd=now+duration;
        return Report("前进 · "+Math.Round(distance,1)+" m",Command.Key(game.Keys.Forward,duration)) with{Prediction=predicted};

        Decision Replan(string reason)
        {
            path=[];
            pulseStart=null;
            turnFrom=null;
            if(++corridorMisses>=3) return Skip(index,reason+"，无法安全接回");
            return Report(reason+"，先停步再重规划",Command.Release);
        }

        Decision Turn(double degrees,string status)
        {
            if(!game.CanAct(Gesture.Turn)) return Report("切回游戏以转向");
            turnEnd=now+300;
            turnFrom=camera??heading;
            turnPixels=(int)Math.Round(Math.Clamp(degrees,-70,70)*sensitivity);
            return Report(status,new(Gesture.Turn,turnPixels));
        }
    }

    Decision Go(string page,int index)
    {
        var decision=game.Go(page,index);
        return game.Stranded?Skip(index,decision.Status):decision;
    }

    Decision Skip(int index,string reason)=>game.Report("跳过："+reason,index+1,Command.Release,milestone:"未抵达："+reason);
    public void Dispose() { gray.Dispose(); atlas.Dispose(); game.Dispose(); }
}
