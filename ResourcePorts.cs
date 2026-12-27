using Dalamud.Plugin;
using SentinelCore.Ipc;
using SentinelCore.UI;
using System.Text.Json;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private const string WorkshopId="SentinelWorkshop";
    private void ConnectPlanning(IDalamudPluginInterface game)
    {
        void Register(string name,Func<string> read)
        {
            var endpoint=game.GetIpcProvider<string>($"Sentinel.{WorkshopId}.{name}.v1");
            endpoint.RegisterFunc(()=>
            {
                try { return framework?.IsInFrameworkUpdateThread==true && Live && Book!=null ? read():""; }
                catch { return ""; }
            });
            detach+=endpoint.UnregisterFunc;
        }
        try
        {
            var planning=new PlanningPort(game,WorkshopId,Recommend,
                id=>Live && framework?.IsInFrameworkUpdateThread==true && id is >1 and <500000 && LookupRecipe(id),
                ()=>Live && Book is {} j?JsonSerializer.Serialize(new {j.SecondsPerCraft,j.SecondsPerGather,j.Fare,j.OverlayWidth,j.OverlayHeight}):"",RestorePlan);
            detach+=planning.Dispose;
            Register("Production",ProgressReading);
            Register("Reserved",()=> !CurrentBags || all.Error!="" ? "" :
                JsonSerializer.Serialize(Reserved(catalog,Book!,stock,all)));
            Register("Evidence",()=>JsonSerializer.Serialize(recentChanges));
            Register("Needs",()=>Book!.Orders.Count==0?"{}":!CurrentBags || all.Error!=""?"":
                JsonSerializer.Serialize(all.Needs.ToDictionary(p=>p.Key,p=>p.Value.Total)));
        }
        catch {/* Planning works without IPC. */}
    }
    private bool LookupRecipe(uint id)
    {
        if(!catalog.ByItem.ContainsKey(id))return false;
        draft=null; query=id.ToString(); settings.Page=2;results=null;reveal?.Invoke();return true;
    }
    private string ProgressReading()
    {
        bool crafting=craft!=null && engine?.Synthesizing==true;
        var frame=crafting ? engine!.Observed:null;
        var j=Book!;
        var active=j.Orders.FirstOrDefault();
        long paid=active==null?0:VendorPolicy.Applied(j,active),reserved=active==null?0:VendorPolicy.Reserved(j,active);
        var seller=vendorTrip?.Seller??authorization??stops.Values.FirstOrDefault();
        return JsonSerializer.Serialize(new { Owner="SentinelWorkshop",Stage,Status=Clean(j.Last,160),
            Strategy=active?.Strategy.ToString(),Vendor=seller?.Vendor,Destination=seller?.Travel,
            UnitsLeft=plan.Needs.Values.Sum(n=>(long)n.Short),Purchases=session?.Purchases??0,
            Paid=paid-reserved,FareReserved=reserved,
            SessionLeft=Math.Max(0,j.Vendors.SessionLimit-j.Vendors.Debited),
            OrderLeft=Math.Max(0,j.Vendors.OrderLimit-paid),
            ProjectedGil=priceEstimate,Orders=j.Orders.Count,Crafts=session?.Crafts??-1,
            Diagnostic=interrupted!=Guid.Empty && j.Orders.FirstOrDefault()?.Id==interrupted ? faultCode.ToString():"None",
            Batch=j.Leves?.State??"None",Spent=j.Leves?.Spent??-1,Done=j.Leves?.Done??-1,Total=j.Leves?.Total??-1,
            j.LifetimeCrafts,j.LifetimeGathered,Quality=frame?.Quality??-1,MaxQuality=frame?.MaxQuality??-1,
            Progress=frame?.Progress??-1,MaxProgress=frame?.MaxProgress??-1,Durability=frame?.Durability??-1,
            MaxDurability=frame?.MaxDurability??-1,Crafting=crafting,
            Gathered=session?.Gathered??-1,Intermediate=session?.Intermediate??-1,
            Items=session?.Items??-1,Retrieved=session?.Retrieved??-1,
            Needed=CurrentBags && plan.Error==""?plan.Needs.Count:-1,
            Short=CurrentBags && plan.Error==""?plan.Needs.Values.Count(n=>n.Short>0):-1 });
    }
    private bool RestorePlan(string json,bool apply)
    {
        if(!Live || Book==null || !editable)return false;
        try
        {
            using var doc=JsonDocument.Parse(json);
            var p=doc.RootElement;
            if(p.EnumerateObject().Count()!=5)return false;
            int craft=p.GetProperty("SecondsPerCraft").GetInt32(), gather=p.GetProperty("SecondsPerGather").GetInt32(),
                fare=p.GetProperty("Fare").GetInt32();
            float w=p.GetProperty("OverlayWidth").GetSingle(),h=p.GetProperty("OverlayHeight").GetSingle();
            if(craft is <1 or >3600 || gather is <1 or >3600 || fare is <-1 or >999999 ||
                w is <200 or >3000 || h is <100 or >3000)return false;
            if(apply)
            {
                Book.SecondsPerCraft=craft;Book.SecondsPerGather=gather;Book.Fare=fare;
                Book.OverlayWidth=w;Book.OverlayHeight=h;Changed();
            }
            return true;
        }catch{return false;}
    }
    private IEnumerable<ActivityOffer> Recommend()
    {
        if(!Live || Book is not {} j || !CurrentBags || index!=null || running || j.Pending!=null)yield break;
        if(j.Orders.FirstOrDefault() is {} o && catalog.All.GetValueOrDefault(o.Recipe) is {} r && plan.Error=="")
        {
            var left=Plan.Left(o,stock,r);
            int shortage=plan.Needs.Values.Count(n=>n.Short>0);
            var duration=Projection.Time(catalog,j,plan,stock,true);
            var minutes=(int)Math.Max(1,Math.Ceiling((duration.Crafts+duration.Gathering)/60));
            bool review=shortage>0 || minutes>1440 || minutes<=0;
            if(left>0)yield return new(r.Gathered?"Gather":"Craft",(review?"Prepare ":"")+Clean(r.Name),
                $"Queued · {left:N0} remaining · {shortage} materials short",review?"Review sources and approved costs":$"Order target × {left:N0}",
                review?5:minutes,35,50,RowId:r.Item,Job:r.Job,Level:r.Level);
        }
        foreach(var restock in j.Restocks.Where(x=>x.Short(stock.Count(x.Row))>0).Take(8))
        {
            var kind=restock.Formula(catalog)?.Gathered==true?"Gather":restock.Formula(catalog)==null?"Gil":"Craft";
            yield return new(kind,"Review "+Clean(ItemName(restock.Row)),
                $"{stock.Count(restock.Row):N0} in bags · minimum {restock.Minimum:N0}",
                $"Restock to {restock.Target:N0}",5,65,45,RowId:restock.Row);
        }
    }
}
