using Apn.Core;
using System.Security.Cryptography;
using System.Text.Json;

namespace Apn.AzurPromilia;

public record Waypoint(World Point, double Radius=3, string Action="stop", int Layer=0, double? Height=null,
    string Mode="ground", double? Clearance=null);
public record Fence(World A, World B, int Layer=0);
public record Road(World A, World B, int Layer=0, double Cost=1);
public record Anchor(string Id,World Marker,World Landing,int Layer=0);
public record Route(string Name,string Version,Waypoint[] Points,Fence[] Fences,
    string Map="sprout",string MapVersion="local",bool Teleport=false,Road[]? Corridors=null)
{
    public string Key() => "patrol:"+Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this,Json.Web)));
    public void Validate()
    {
        if(string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Version) || Map!="sprout")
            throw new InvalidDataException("缺少路线名称、版本或地图不匹配");
        if(Points is not {Length:>0 and <=2000} || Fences==null || Fences.Length>1000)
            throw new InvalidDataException("路线需要 1–2000 个点，围栏最多 1000 条");
        static bool Finite(World p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
        if(Points.Any(p=>p==null || !Finite(p.Point) || p.Radius<=0 || !double.IsFinite(p.Radius)
            || p.Action is not ("stop" or "pass" or "interact" or "takeoff" or "land")
            || p.Mode is not ("ground" or "air")))
            throw new InvalidDataException("检查点位、半径、动作和通行方式");
        if(Fences.Any(f=>f==null || !Finite(f.A) || !Finite(f.B) || f.A==f.B))
            throw new InvalidDataException("围栏端点无效");
        if(Corridors is { } paths && (paths.Length>4000 ||
            paths.Any(p=>p==null || !Finite(p.A) || !Finite(p.B) || p.A==p.B || !double.IsFinite(p.Cost) || p.Cost<1)))
            throw new InvalidDataException("已确认走廊无效");
    }
}

public readonly record struct Located(long Sequence,long At,World Point)
{
    public bool After(long barrier)=>At>barrier;
    public bool StationaryAfter(Located first,long barrier)=>
        first.After(barrier) && After(barrier) && Sequence>first.Sequence &&
        At-first.At>=TimeSpan.TicksPerMillisecond*100 && Point.Distance(first.Point)<=.35;
}

public record Segment(int Index,World[] Path,int Layer,string Mode,double? Clearance,string? Gap=null);
public sealed class Ground(Road[] roads,Fence[] fences)
{
    public static double Turn(double from,double to) => ((to-from+180)%360+360)%360-180;
    public static (World Foot,double Fraction) Project(World at,World a,World b)
    {
        double x=b.X-a.X,y=b.Y-a.Y;
        var t=x==0&&y==0?0:Math.Clamp(((at.X-a.X)*x+(at.Y-a.Y)*y)/(x*x+y*y),0,1);
        return (a.Mix(b,t),t);
    }

    public static bool Intersects(World a,World b,World c,World d)
    {
        static double Side(World s,World e,World p) => (e.X-s.X)*(p.Y-s.Y)-(e.Y-s.Y)*(p.X-s.X);
        static bool Overlap(double a,double b,double c,double d) => Math.Max(Math.Min(a,b),Math.Min(c,d))<=Math.Min(Math.Max(a,b),Math.Max(c,d));
        return Overlap(a.X,b.X,c.X,d.X) && Overlap(a.Y,b.Y,c.Y,d.Y)
            && Side(a,b,c)*Side(a,b,d)<=0 && Side(c,d,a)*Side(c,d,b)<=0;
    }

    public bool Clear(World a,World b,int layer) => !fences.Any(f=>f.Layer==layer && Intersects(a,b,f.A,f.B));

    // A road's confirmed narrow corridor is convex. Both endpoints must be on
    // the same lane so a corner shortcut cannot infer open ground from fences.
    public bool Covers(World a,World b,int layer) => Clear(a,b,layer) && roads.Any(road=>road.Layer==layer
        && Project(a,road.A,road.B).Foot.Distance(a)<=1.5
        && Project(b,road.A,road.B).Foot.Distance(b)<=1.5);

    public static World Ahead(World start,double bearingDeg,double meters)
    {
        double radians=bearingDeg*Math.PI/180;
        return new(start.X+Math.Sin(radians)*meters,start.Y+Math.Cos(radians)*meters);
    }

    public (int DurationMs,World End) Pulse(World start,double bearingDeg,double speedMps,int requestedMs,int layer)
    {
        for(int ms=requestedMs;ms>=80;ms/=2)
        {
            var end=Ahead(start,bearingDeg,speedMps*ms/1000);
            if(Covers(start,end,layer)) return (ms,end);
        }
        return (0,start);
    }

    public World[] Path(World start,World end,int layer)
    {
        if(start==end) return [start];
        // Attach to the nearest visible point on a road, not a globally
        // convenient node across a parallel road, floor or disconnected gap.
        var lanes=roads.Where(r=>r.Layer==layer && Clear(r.A,r.B,layer)).ToArray();
        if(lanes.Length==0) return [];
        (Road lane,World foot)? Nearest(World p)
        {
            var matches=lanes.Select(r=>(lane:r,foot:Project(p,r.A,r.B).Foot))
                .Where(m=>p.Distance(m.foot)<=1.5 && Clear(p,m.foot,layer)).OrderBy(m=>m.foot.Distance(p));
            foreach(var match in matches) return match;
            return null;
        }
        if(Nearest(start) is not { } entrance || Nearest(end) is not { } exit) return [];
        Dictionary<World,List<(World Point,double Cost)>> graph=[];
        void Add(World a,World b,double cost)
        {
            if(!graph.ContainsKey(a)) graph[a]=[];
            if(!graph.ContainsKey(b)) graph[b]=[];
            double weight=Math.Max(1,cost)*a.Distance(b);
            graph[a].Add((b,weight));
            graph[b].Add((a,weight));
        }
        foreach(var road in lanes)
        {
            List<World> chain=[road.A,road.B];
            if(road==entrance.lane) chain.Add(entrance.foot);
            if(road==exit.lane) chain.Add(exit.foot);
            chain.Sort((a,b)=>a.Distance(road.A).CompareTo(b.Distance(road.A)));
            for(int i=1;i<chain.Count;i++) Add(chain[i-1],chain[i],road.Cost);
        }
        Add(start,entrance.foot,1);
        Add(end,exit.foot,1);
        PriorityQueue<World,double> open=new();
        Dictionary<World,double> dist=new(){[start]=0};
        Dictionary<World,World> parent=[];
        open.Enqueue(start,0);
        while(open.TryDequeue(out var at,out _))
        {
            if(at==end)
            {
                List<World> path=[end];
                while(parent.TryGetValue(at,out var from)) { path.Add(from); at=from; }
                path.Reverse();
                for(int i=path.Count-2;i>0;i--)
                    if(Project(path[i],path[i-1],path[i+1]).Foot.Distance(path[i])<0.001 &&
                        Covers(path[i-1],path[i+1],layer)) path.RemoveAt(i);
                return [..path];
            }
            foreach(var (next,cost) in graph[at])
            {
                double candidate=dist[at]+cost;
                if(candidate>=dist.GetValueOrDefault(next,double.PositiveInfinity)) continue;
                parent[next]=at;
                dist[next]=candidate;
                open.Enqueue(next,candidate+next.Distance(end));
            }
        }
        return [];
    }

    public Segment[] Preview(Route route)
    {
        route.Validate();
        return route.Points.Select((point,i)=>
        {
            var previous=route.Points[Math.Max(0,i-1)];
            if(point.Mode!="ground" || point.Layer!=previous.Layer || point.Action is "takeoff" or "land")
                return new Segment(i,[],point.Layer,point.Mode,point.Clearance,"待接入空地或跨层导航");
            var path=i==0?new[]{point.Point}:Path(previous.Point,point.Point,point.Layer);
            return new(i,path,point.Layer,point.Mode,point.Clearance,path.Length==0?"无已知连接":null);
        }).ToArray();
    }
}
