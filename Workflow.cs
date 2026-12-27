using SentinelCore;
using SentinelCore.Ipc;
using SentinelCore.UI;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    // The caller supplies an item and the remaining quantity, never commands or a recipe from another character.
    internal static Order? ForLeve(Recipes catalog,uint item,int count,bool preferHq,uint job)
    {
        if (item==0 || count is <1 or >9999 || !catalog.ByItem.TryGetValue(item,out var options)) return null;
        var formula=options.Where(f=>!f.Gathered && !f.Collectable && f.Item==item)
            .OrderByDescending(f=>preferHq && f.Hq).ThenByDescending(f=>f.Job==job)
            .ThenBy(f=>f.Level).ThenBy(f=>f.Id).FirstOrDefault();
        return formula==null ? null : new Order {Recipe=formula.Id,Quantity=count,RequireHq=preferHq && formula.Hq};
    }
    private bool LeveRequest(uint item,int count,bool preferHq,bool run)
    {
        if (framework?.IsInFrameworkUpdateThread!=true || !Live || Book==null || !editable ||
            index!=null || InTransit || Unsafe || saveFailed || draft!=null || !LoadedLeves()) return false;
        var order=ForLeve(catalog,item,count,preferHq,player!.ClassJob.RowId);
        if (order==null) return false;
        if (!run)
        {
            draft=order; edit=Guid.Empty; preview=null; settings.Page=2; reveal?.Invoke();
            return true;
        }
        // A handoff must not append to another order, interrupt it or inherit a prior manual override.
        if (!Book.AllowLeveOrders || Book.Leves!=null || Book.Orders.Count!=0 || engine==null || !PeersReady(true) ||
            !lease.TryAcquire()) return false;
        var journal=Book;
        try
        {
            journal.Add(order);
            Start(journal);
            return running;
        }
        finally
        {
            if (!running) { journal.Orders.Remove(order); lease.Release(); }
        }
        bool LoadedLeves()=>pi!=null && pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="SentinelLeves");
    }

    private bool PeersReady(bool handoff=false)
    {
        if (pi==null) return false;
        if (handoff) { invalidate=true; RefreshProviders(Environment.TickCount64); }
        foreach(var id in Guarded)
        {
            if (!Loaded(id)) continue;
            var state=WorkflowPort.Read(pi,id);
            // Older installations still allow the local idle confirmation. A live conflict always wins.
            if (state==null)
            {
                if (handoff || ActiveLeves!=null || !confirmedIdle) return false;
                continue;
            }
            if (!PeerReady(state.Phase,ActiveLeves!=null && id=="SentinelLeves")) return false;
        }
        return true;
    }

    // A linked order can only work while Leves is yielding the activity.
    // An idle Leves after an unexpected plugin reload is not a valid handoff.
    internal static bool PeerReady(string phase,bool linked) =>
        phase=="Waiting" || !linked && phase is "Idle" or "Paused";

    private Guid suspended, interrupted;
    private bool resumeAutomation;
    private GameIcons? orderIcons;
    private string Stage => Book?.Pending!=null ? "Exchange" : craft!=null ? "Crafting" :
        vendorTrip!=null ? "Vendor · "+vendorTrip.Seller.Vendor : ToAppraiser ? "Travel to Exchange" : waitingForScrips ? "Scrip cap" : traveling ? "Traveling" :
        repairHold ? "Repair" : NativeGathering ? "Built-in gathering" : runId!=null ? "Gathering" :
        huntId!=0 ? "Hunting" : "Production";

    internal WorkflowState Workflow()
    {
        if (Book?.Orders.FirstOrDefault() is not {} order) return new("Idle","Production orders",CanStop:running);
        bool ready=order.Batch==Guid.Empty && Live && Book.Pending==null && engine!=null && !saveFailed && index==null && !InTransit && !Unsafe;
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
            seconds,eta,order.Batch!=Guid.Empty ? "SentinelLeves" : repairHold ? "Hub readiness" : traveling ? "Lifestream" : runId!=null ? "GatherBuddy Reborn" : "",
            error ? Clean(Book.Last,120) : "",
            CanStart:ready && phase=="Idle", CanPause:running && craft==null && moving==null && huntId==0 && equipJob==0 && Book.Pending==null && !InTransit,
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
