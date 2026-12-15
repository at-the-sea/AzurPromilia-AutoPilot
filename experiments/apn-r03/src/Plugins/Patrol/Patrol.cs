using Apn.Core;
using Apn.AzurPromilia;

namespace Apn.Plugins;

public sealed class Patrol(Travel travel,Route route,int index) : IStep
{
    public static Plan Create(string builtin,string profile,Route route,int saved)
    {
        route.Validate();
        var next=saved>=0&&saved<route.Points.Length?saved:0;
        return new("新芽巡航","0.1.0",route.Key(),next,(run,start)=>
        {
            var game=new Game(run,builtin,profile);
            try { return new Patrol(new(game,profile,route,start),route,start); }
            catch { game.Dispose(); throw; }
        });
    }

    int skipped;
    public Decision Inspect(Frame frame)
    {
        var step=travel.Move(frame,index);
        if(step.Progress>index)
        {
            if(step.Event?.StartsWith("未抵达：",StringComparison.Ordinal)==true) skipped++;
            index=step.Progress;
            travel.Next();
            if(index==route.Points.Length)
                return step with { Done=true, Outcome=skipped>0?$"已结束，跳过 {skipped} 点":"已完成巡航" };
        }
        return step;
    }

    public void Lost()=>travel.Reset();
    public void Dispose()=>travel.Dispose();
}
