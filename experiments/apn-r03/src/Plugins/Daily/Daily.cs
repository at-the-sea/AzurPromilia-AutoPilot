using Apn.Core;
using Apn.AzurPromilia;

namespace Apn.Plugins;

public sealed class Daily(Game game,string category) : IStep
{
    public static Plan Create(string builtin,string profile,string category) =>
        new("日常奖励","0.1.0","daily:"+category+":"+DateTime.Now.ToString("yyyyMMdd"),0,
            (run,_)=>new Daily(new Game(run,builtin,profile),category));

    long waitUntil;
    int attempts;
    public Decision Inspect(Frame frame)
    {
        game.Observe(frame);
        if(game.Blocked)
        {
            if(game.Screen.Overlay=="ap:reward" && attempts>0) waitUntil=0;
            return game.Clear(0);
        }
        if(game.Now<waitUntil) return game.Report("等待结算结果",0);
        if(game.Screen.Page!="ap:daily")
        {
            var navigation=game.Go("ap:daily",0);
            return game.Stranded?navigation with{Done=true,Outcome="无法进入奖励页",Event="奖励页未到达"}:navigation;
        }
        if(game.Find(category+"Claimed")!=null)
            return game.Report("已核实领取："+category,1,done:true,milestone:"已领取");
        if(game.Find(category+"Disabled")!=null)
            return game.Report("当前不可领取",0,done:true,milestone:"不可领取") with{Outcome="不可领取"};
        if(game.Ready && game.Find(category+"Claim") is { } button)
        {
            if(!game.CanAct(Gesture.Click)) return game.Report("切回游戏以领取",0);
            if(attempts++>=4)
                return game.Report("未取得领取证据",0,done:true,milestone:"未证实领取") with{Outcome="无法确认领取"};
            waitUntil=game.Now+1300;
            return game.Report("领取免费奖励",0,Command.Click(button),1000);
        }
        return game.Report("正在核对领取状态",0);
    }
    public void Lost() { waitUntil=0; game.Lost(); }
    public void Dispose()=>game.Dispose();
}
