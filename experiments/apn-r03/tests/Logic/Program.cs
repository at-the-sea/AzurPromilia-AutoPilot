using Apn.Core;
using Apn.AzurPromilia;
using System.Text.Json;

int total=0;
void Check(string name,bool pass)
{
    if(!pass) throw new InvalidOperationException("FAIL "+name);
    ++total;
    Console.WriteLine($"PASS {total:00} {name}");
}
static bool Invalid(Route route)
{
    try { route.Validate(); return false; }
    catch(InvalidDataException) { return true; }
}

var pages=new[]{new Screen("g:a",["a"]),new Screen("g:b",["b"]),new Screen("g:c",["c"])};
var graph=new Graph(pages,[
    new("fast","g:a","g:b","go"),new("slow","g:a","g:b","menu",Cost:4),
    new("pay","g:a","g:c","pay",Consumes:true),new("oneway","g:a","g:c","jump",Reversible:false),
    new("direct","g:a","g:c","next",Cost:6),new("finish","g:b","g:c","finish")]);
Dictionary<string,int> misses=[];
Check("Dijkstra chooses cheapest reversible path",graph.First("g:a","g:c",_=>true,misses)?.Id=="fast");
Check("Explicit permission for paid edge",graph.First("g:a","g:c",_=>true,misses,true)?.Id=="pay");
Check("Hidden entrance is not selected",graph.First("g:a","g:c",e=>e.Id!="fast",misses)?.Id=="slow");
Check("Same-page needs no action",graph.First("g:a","g:a",_=>true,misses)==null);
Check("Directed edges",graph.First("g:c","g:a",_=>true,misses)==null);
misses["fast"]=1;
Check("Penalty selects parallel entrance",graph.First("g:a","g:c",_=>true,misses)?.Id=="slow");
misses["slow"]=1;
Check("Direct route after two blocked paths",graph.First("g:a","g:c",_=>true,misses)?.Id=="direct");
misses["fast"]=misses["slow"]=misses["direct"]=4;
Check("Exhausted entries excluded",graph.First("g:a","g:c",_=>true,misses)==null);
var conflicts=new Graph([..pages,pages[0],new("x",["x"])],[new("bad","g:a","g:x","")]);
Check("Page collisions and dangling edges isolated",conflicts.Warnings.Count==3 && conflicts.Pages.Count==3 && conflicts.Edges.Count==0);

Check("OCR rejects 已领取",!TextMatch.Is("已 领取","领取",["已领取","不可领取"]));
Check("OCR rejects 不可领取",!TextMatch.Is("不可领取","领取",["已领取","不可领取"]));
Check("OCR positive",TextMatch.Is(" 领 取 ","领取",["已领取"]));
Check("OCR case folding",TextMatch.Is("CLAIM","claim",["claimed"]));
Check("Anchored pixel crop",new Region(.25,.25,.5,.5).Pixels(new(10,20,200,100))==new Box(60,45,100,50));
Check("Clamp screen ROI",new Box(-4,-4,8,8).Crop(100,100)==new Box(0,0,4,4));

World a=new(0,0), b=new(10,0), c=new(0,10), d=new(10,10);
Check("North is 0 degrees",a.Bearing(c)==0);
Check("East is 90 degrees",a.Bearing(b)==90);
Check("Signed shortest turn",Ground.Turn(350,10)==20 && Ground.Turn(-170,170)==-20);
Check("Projection interior",Ground.Project(new(4,7),a,b).Foot==new World(4,0));
Check("Projection endpoint",Ground.Project(new(-4,7),a,b).Foot==a);
Check("Zero-length projection",Ground.Project(d,a,a).Foot==a);
Check("Fence overlap",Ground.Intersects(a,b,new(5,0),new(11,0)));
Check("Fence crossing",Ground.Intersects(a,d,b,c));
Check("Parallel corridor",!Ground.Intersects(a,b,c,d));
Check("Disjoint collinear road",!Ground.Intersects(a,b,new(11,0),new(15,0)));
var fence=new Fence(new(5,-2),new(5,2));
var terrain=new Ground([], [fence]);
Check("Hard fence gap",terrain.Path(a,b,0).Length==0);
Check("Unknown ground never cuts straight to target",terrain.Path(a,b,1).Length==0);
Check("Layer-specific fence",new Ground([new(a,b,1)],[fence]).Path(a,b,1).Length==2);
Check("No remote attachment across unknown ground",new Ground([new(a,b)],[]).Path(c,b,0).Length==0);
Check("Declared corridor supports near-edge attachment",new Ground([new(a,b)],[]).Path(new(0,1),b,0).Length==3);
var detour=new Ground([new(a,b),new(a,c),new(c,d),new(b,d)],[fence]);
Check("A* known detour",detour.Path(a,b,0).SequenceEqual([a,c,d,b]));
var weighted=new Ground([new(a,b,0,10),new(a,c),new(c,d),new(b,d)],[]);
Check("A* road weights",weighted.Path(a,b,0).SequenceEqual([a,c,d,b]));
Check("Disconnected roads remain disconnected",new Ground([new(a,b),new(c,d)],[]).Path(a,d,0).Length==0);
Check("No invented layer connection",detour.Path(a,b,1).Length==0);
Check("Projection preserves certified junction",new Ground([new(a,b),new(b,new(20,0))],[]).Path(new(2,0),new(17,0),0).SequenceEqual([new(2,0),b,new(17,0)]));
var transform=new Registration(.4,.7,123,-12);
var point=new Pixel(100,250);
Check("Affine round trip",transform.Invert(transform.Project(point))==point);
var map=MapSpec.Empty with{Origin=new(-3,20),MetersPerPixel=.25};
var pixel=map.AtlasAt(b);
Check("Atlas northing conversion",map.WorldAt(pixel.X,pixel.Y)==b && pixel.Y==80);

var route=new Route("R","1",[new(a),new(b)],[fence]);
Check("JSON round trip preserves checkpoint",JsonSerializer.Deserialize<Route>(JsonSerializer.Serialize(route,Json.Web),Json.Web)?.Key()==route.Key());
Check("Map version isolates checkpoint",(route with{MapVersion="2"}).Key()!=route.Key());
Check("Route version isolates checkpoint",(route with{Version="2"}).Key()!=route.Key());
Check("Route gap is visible",terrain.Preview(route)[1].Gap!=null);
Check("Air extension is not driven as ground",terrain.Preview(route with{Points=[new(a,Mode:"air")]})[0].Gap!=null);
Check("Empty route invalid",Invalid(route with{Points=[]}));
Check("Invalid radius rejected",Invalid(route with{Points=[new(a,0)]}));
Check("Non-finite coordinates rejected",Invalid(route with{Points=[new(new(double.NaN,0))]}));
Check("Unknown action rejected",Invalid(route with{Points=[new(a,Action:"buy")]}));
Check("Degenerate fence rejected",Invalid(route with{Fences=[new(a,a)]}));
Check("Safe package identifier",Workshop.Safe("sprout-route_2.1"));
foreach(var name in new[]{"../route.json","x/y",@"x\y","C:file","file:stream","CON","lpt1.png","x..z","id.","x\n"})
    Check("Unsafe name "+JsonSerializer.Serialize(name),!Workshop.Safe(name));
const long ms=TimeSpan.TicksPerMillisecond;
const long retired=1000*ms;
Located before=new(21,retired-10*ms,a), at=new(22,retired,a), justAfter=new(23,retired+1*ms,a);
Located later=new(24,retired+101*ms,new(.1,0));
Check("Buffered pre-barrier frame cannot qualify",!before.After(retired));
Check("Frame simultaneous with barrier cannot qualify",!at.After(retired));
Check("Second sample must also follow first",!justAfter.StationaryAfter(later,retired));
Check("Two samples must both follow barrier",!later.StationaryAfter(before,retired));
Check("Duplicate capture sequence cannot establish rest",!(later with{Sequence=23}).StationaryAfter(justAfter,retired));
Check("Insufficient separation cannot establish rest",!(later with{At=retired+99*ms}).StationaryAfter(justAfter,retired));
Check("Movement after release cannot establish rest",!(later with{Point=new(.8,0)}).StationaryAfter(justAfter,retired));
Check("Two actual post-barrier observations establish rest",later.StationaryAfter(justAfter,retired));
var corner=new Ground([new(a,b),new(b,d)],[]);
Check("Confirmed leg covers its own corridor",corner.Covers(a,b,0));
Check("Unfenced diagonal cannot cut verified corner",!corner.Covers(a,d,0));
Check("Corridor cannot shortcut on mismatched floor",!corner.Covers(a,b,1));
var lane=new Ground([new(a,b)],[]);
Check("Ordinary leg rejects a three-meter sideways drift",!lane.Covers(new(4,3),b,0));
Check("Measured attachment within corridor remains usable",lane.Covers(new(4,1.4),b,0));
Check("A zero-fence path is not a corridor",new Ground([],[]).Clear(a,b,0) && !new Ground([],[]).Covers(a,b,0));
Check("Pulse refuses starting outside the corridor",lane.Pulse(new(4,3),90,5,500,0).DurationMs==0);
var clamped=lane.Pulse(new(9,0),90,5,1000,0);
Check("Pulse shortens to stay inside corridor",clamped.DurationMs==500 && clamped.End.Distance(new(11.5,0))<.01);
Check("Crossing a fence shortens the pulse",new Ground([new(a,b)],[fence]).Pulse(a,90,6,1000,0).DurationMs==500);
Check("Pulse rejects the wrong floor",lane.Pulse(a,90,5,500,1).DurationMs==0);
var release=new Manifest("p","1","A","route","AzurPromilia","0.1","sprout",
    new(){["route.json"]="AABB",["map.png"]="CCDD"});
Check("Identical package content supports idempotent re-subscription",
    release.SameRelease(release with{Files=new(){["map.png"]="ccdd",["route.json"]="aabb"}}));
Check("Re-subscription rejects different same-version bytes",
    !release.SameRelease(release with{Files=new(){["route.json"]="00",["map.png"]="CCDD"}}));
Check("Re-subscription rejects a different package author",!release.SameRelease(release with{Author="B"}));
Check("Re-subscription rejects an added file",!release.SameRelease(release with{
    Files=new(){["route.json"]="AABB",["map.png"]="CCDD",["extra.png"]="EEEE"}}));
Console.WriteLine($"{total} pure checks passed");
