namespace Apn.Core;

public sealed class Engine(Frames frames, Action<Run,Command,Frame> send, Action<Run> release,Action<Run> retire,Journal journal,Func<nint,bool> foreground,Lock gate)
    : IDisposable
{
    // Shared with the input thread. No recognition, UI dispatch or disk work
    // under this gate; it only orders run retirement and result commits.
    long sequence;
    Run? active;
    Queue<Plan> jobs = new();
    Plan? current;
    const string Paused="已暂停", Recovering="等待窗口恢复";
    volatile Snapshot snapshot = new(0, "", "空闲", new("等待选择任务",0));
    public Snapshot Snapshot => snapshot;

    public void Start(IEnumerable<Plan> plans, nint hwnd, Bindings keys)
    {
        lock(gate)
        {
            Stop();
            jobs = new(plans);
            Next(hwnd,keys);
        }
    }

    void Next(nint hwnd, Bindings keys)
    {
        if(!jobs.TryDequeue(out current)) return;
        Begin(current,hwnd,keys,current.Progress);
    }

    void Begin(Plan plan, nint hwnd, Bindings keys, int progress)
    {
        var run = active = new(++sequence,hwnd,keys,foreground);
        snapshot = new(run.Id,plan.Plugin,"运行中",new("等待有效画面，重新确认页面和位置",progress));
        journal.Record(plan.Key,progress,"启动",run.Id);
        _ = Task.Run(() => Execute(plan,run,progress));
    }

    async Task Execute(Plan plan, Run run, int progress)
    {
        int failures=0;
        try
        {
            while(!run.Token.IsCancellationRequested)
            {
                try
                {
                    using (var first=frames.Read())
                    {
                        if(first?.Hwnd!=run.Hwnd)
                        {
                            await Task.Delay(120,run.Token).ConfigureAwait(false);
                            continue;
                        }
                    }
                    using var step = plan.Open(run,progress);
                    bool observing = true;
                    while(!run.Token.IsCancellationRequested)
                    {
                        using var frame = frames.Read();
                        Decision result;
                        if(frame==null || frame.Hwnd!=run.Hwnd)
                        {
                            if(observing) { release(run); step.Lost(); observing=false; }
                            result = new("无画面，正在重建采集",progress);
                        }
                        else
                        {
                            observing=true;
                            result=step.Inspect(frame);
                        }
                        lock(gate)
                        {
                            if(active!=run || run.Token.IsCancellationRequested) return;
                            if(frame!=null && !result.Done)
                            {
                                if(result.Input is { } action) send(run,action,frame);
                                if(result.ProbeCapture) frames.Probe(frame.Sequence);
                            }
                            if(result.Status!=snapshot.Result.Status) journal.Note(result.Status);
                            if(result.Progress!=progress || result.Event!=null)
                            {
                                progress=result.Progress;
                                journal.Record(plan.Key,progress,result.Event??"断点",run.Id,result.Position);
                            }
                            snapshot = new(run.Id,plan.Plugin,"运行中",result);
                            if(result.Done) { Finish(run,result.Outcome??"完成"); return; }
                        }
                        failures=0;
                        await Task.Delay(70,run.Token).ConfigureAwait(false);
                    }
                }
                catch(OperationCanceledException) when(run.Token.IsCancellationRequested) { return; }
                catch(Exception e)
                {
                    release(run);
                    lock(gate)
                    {
                        if(active!=run || run.Token.IsCancellationRequested) return;
                        journal.Note(e.Message);
                        snapshot = snapshot with { Result=new("恢复任务："+e.Message,progress) };
                        if(++failures>=3) { Finish(run,"错误"); return; }
                    }
                    await Task.Delay(600,run.Token).ConfigureAwait(false);
                }
            }
        }
        catch(OperationCanceledException) when(run.Token.IsCancellationRequested) { }
        finally { release(run); }
    }

    void Finish(Run run, string state)
    {
        // Callers hold the shared gate from validation through the queue handoff.
        if(active!=run || run.Token.IsCancellationRequested) return;
        Stop(state);
        Next(run.Hwnd,run.Keys);
    }

    public void Pause()
    {
        lock(gate)
        {
            if(active!=null || snapshot.State==Recovering) Stop(Paused);
        }
    }

    public void WindowLost()
    {
        lock(gate)
        {
            if(active!=null) Stop(Recovering);
        }
    }

    public void WindowRestored(nint hwnd, Bindings keys)
    {
        lock(gate)
        {
            if(current!=null && snapshot.State==Recovering)
                Begin(current,hwnd,keys,snapshot.Result.Progress);
        }
    }

    public void Resume(nint hwnd, Bindings keys)
    {
        lock(gate)
        {
            if(current==null || snapshot.State!=Paused) return;
            if(hwnd!=0) Begin(current,hwnd,keys,snapshot.Result.Progress);
            else snapshot=snapshot with { State=Recovering };
        }
    }

    public void Stop(string state="已停止")
    {
        lock(gate)
        {
            var run=active;
            if(run!=null)
            {
                retire(run);
                active=null;
                journal.Record(current!.Key,snapshot.Result.Progress,state,run.Id);
            }
            if(state!=Paused && state!=Recovering) current=null;
            if(state is "已停止" or "紧急停止") jobs.Clear();
            snapshot=snapshot with { State=state };
        }
    }

    public void Dispose() => Stop();
}
