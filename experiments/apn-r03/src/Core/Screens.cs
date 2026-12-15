namespace Apn.Core;

public record Screen(string Id, string[] Required, string[]? Exclude=null, bool Overlay=false);
public record Edge(string Id,string From,string To,string Operation,string? Requires=null,
    int Cost=1,bool Reversible=true,bool Consumes=false);
public record View(string Page,string Overlay,Dictionary<string,Pixel> Hits)
{
    public bool Has(string key) => Hits.ContainsKey(key);
}

public sealed class Graph
{
    public readonly Dictionary<string,Screen> Pages=[];
    public readonly List<Edge> Edges=[];
    public readonly List<string> Warnings=[];
    public Graph(IEnumerable<Screen> definitions,IEnumerable<Edge> edges)
    {
        foreach(var page in definitions)
            if(!page.Id.Contains(':') || page.Required.Length==0 || !Pages.TryAdd(page.Id,page))
                Warnings.Add("冲突或无效页面："+page.Id);
        HashSet<string> seen=[];
        foreach(var edge in edges)
        {
            if(!Pages.ContainsKey(edge.From) || !Pages.ContainsKey(edge.To) || !seen.Add(edge.Id))
                Warnings.Add("冲突或悬空入口："+edge.Id);
            else Edges.Add(edge);
        }
    }

    public View Identify(Func<string,Pixel?> find,string previous,string goal,IEnumerable<string> objects)
    {
        Dictionary<string,Pixel> hits=[];
        bool Found(string key)
        {
            if(find(key) is not { } point) return false;
            hits[key]=point;
            return true;
        }
        bool Matches(Screen page) => page.Required.All(Found) && page.Exclude?.Any(Found)!=true;
        var overlay=Pages.Values.FirstOrDefault(p=>p.Overlay && Matches(p))?.Id??"";
        IEnumerable<string> order=[previous,goal,..Edges.Where(e=>e.From==previous).Select(e=>e.To),..Pages.Keys];
        var page=order.Distinct().FirstOrDefault(id=>Pages.TryGetValue(id,out var screen) && !screen.Overlay && Matches(screen))??"";
        foreach(var key in objects) Found(key);
        foreach(var edge in Edges)
            if(edge.From==page && edge.Requires!=null) Found(edge.Requires);
        return new(page,overlay,hits);
    }

    public Edge? First(string start,string goal,Func<Edge,bool> available,
        IReadOnlyDictionary<string,int> missed,bool allowConsumes=false)
    {
        if(start==goal) return null;
        var queue=new PriorityQueue<string,long>();
        Dictionary<string,long> cost=new(){[start]=0};
        Dictionary<string,Edge> first=[];
        queue.Enqueue(start,0);
        while(queue.TryDequeue(out var page,out var distance))
        {
            if(distance!=cost[page]) continue;
            if(page==goal) return first[page];
            foreach(var edge in Edges)
            {
                if(edge.From!=page || !edge.Reversible || (edge.Consumes&&!allowConsumes)) continue;
                if(page==start && !available(edge)) continue;
                int n=missed.GetValueOrDefault(edge.Id);
                if(n>=4) continue;
                long candidate=distance+Math.Max(1,edge.Cost)+n*100L;
                if(candidate>=cost.GetValueOrDefault(edge.To,long.MaxValue)) continue;
                cost[edge.To]=candidate;
                first[edge.To]=page==start?edge:first[page];
                queue.Enqueue(edge.To,candidate);
            }
        }
        return null;
    }
}

public static class TextMatch
{
    public static bool Is(string text,string expected,string[]? exclude)
    {
        static string Compact(string s) => string.Concat(s.Where(c=>!char.IsWhiteSpace(c)));
        string value=Compact(text);
        return !string.IsNullOrWhiteSpace(expected) &&
            exclude?.Any(x=>value.Contains(Compact(x),StringComparison.OrdinalIgnoreCase))!=true &&
            value.Contains(Compact(expected),StringComparison.OrdinalIgnoreCase);
    }
}
