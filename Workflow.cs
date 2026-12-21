using SentinelCore;
using SentinelCore.Ipc;
using SentinelCore.UI;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private Guid suspended, interrupted;
    private bool resumeAutomation;
    private GameIcons? orderIcons;
    private string Stage => Book?.Pending!=null ? "Exchange" : craft!=null ? "Crafting" :
        ToAppraiser ? "Travel to Exchange" : waitingForScrips ? "Scrip cap" : traveling ? "Traveling" :
        repairHold ? "Repair" : NativeGathering ? "Built-in gathering" : runId!=null ? "Gathering" :
        huntId!=0 ? "Hunting" : "Production";

    internal WorkflowState Workflow()
    {
        if (Book?.Orders.FirstOrDefault() is not {} order) return new("Idle","Production orders",CanStop:running);
        bool ready=Live && Book.Pending==null && engine!=null && !saveFailed && index==null && !InTransit && !Unsafe;
        bool paused=order.Id==suspended || order.Began!=null && Book.Last!="Stopped";
        bool error=order.Id==interrupted;
        var phase=running ? repairHold || !lease.IsHeld ? "Waiting" : "Running" : error ? "Error" : paused ? "Paused" : "Idle";
        var item=catalog.All.GetValueOrDefault(order.Recipe);
        int seconds=(int)Math.Clamp(session?.Seconds??0,0,int.MaxValue);
        int eta=session is { Crafts: >0 } && seconds>0 ? (int)Math.Clamp(session.Seconds/session.Crafts*plan.Crafts,0,int.MaxValue) : -1;
        var missing=plan.Needs.Values.Count(n=>n.Short>0);
        string quality=engine?.PredictedQuality is int q ? $" · predicted quality {q}/{engine.MaxQuality}" : "";
        int done=order.Maintain && item!=null ? order.Quantity-Plan.Left(order,stock,item) : order.Done;
        return new(phase,Clean(item?.Name??"Production order",64),
            $"{Stage} · {plan.Needs.Count-missing}/{plan.Needs.Count} materials{quality}",Math.Max(0,done),order.Quantity,
            seconds,eta,repairHold ? "Hub readiness" : traveling ? "Lifestream" : runId!=null ? "GatherBuddy Reborn" : "",
            error ? "Production interrupted. Review the last entry in Workshop." : "",
            CanStart:ready && phase=="Idle", CanPause:running && craft==null && Book.Pending==null && !InTransit,
            CanResume:ready && !running && (paused||error), CanStop:running);
    }

    internal bool Control(string action)
    {
        if (framework?.IsInFrameworkUpdateThread!=true || Book==null || disposed ||
            !Workflow().Allows(action,"SentinelWorkshop",SentinelActivityLease.CurrentOwner)) return false;
        switch (action)
        {
            case "Start": Start(Book); return running;
            case "Resume": Start(Book,suspended==Book.Orders[0].Id && resumeAutomation); return running;
            case "Pause": Stop("Paused"); return !running;
            case "Stop": Stop("Stopped"); return !running;
            default: return false;
        }
    }
}
