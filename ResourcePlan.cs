namespace SentinelWorkshop;

public sealed partial class Journal
{
    public List<RestockRule> Restocks = [];
    public long LifetimeCrafts, LifetimeGathered;
    public int SecondsPerCraft=45, SecondsPerGather=10, Fare=-1;
}

public sealed class RestockRule
{
    public int Item, Minimum=10, Target=50, Limit, Reserve;
    public bool Craft=true, Gather=true, Buy, Confirm=true, Enabled, Staged;
    internal uint Row => (uint)Item;
    internal bool Valid => Item is >1 and <500000 && Minimum>0 && Target>=Minimum && Target<=999999 &&
        Limit>=0 && Reserve>=0 && (Craft || Gather || Buy && Limit>0);
    internal int Short(int held) => Valid && Enabled && held>=0 && held<Minimum ? Target-held : 0;

    internal Formula? Formula(Recipes recipes)
    {
        if(Craft && recipes.ByItem.GetValueOrDefault(Row)?.FirstOrDefault(x=>!x.Collectable) is {} craft)return craft;
        return Gather && recipes.All.GetValueOrDefault(0x80000000u|Row) is {Collectable:false,Gathered:true} source ? source:null;
    }
    internal Order? Queue(Recipes recipes,int held)
    {
        int missing=Short(held);
        return missing>0 && Formula(recipes) is {} r ? new Order { Recipe=r.Id, Quantity=missing, RequireHq=r.Hq && !r.Gathered } : null;
    }
    internal bool Approves(Wish line,int held,int funds,int quantity,long cost) =>
        Buy && Enabled && line.Enabled && line.When==Trigger.Material && line.Item==Row &&
        quantity>0 && quantity<=Short(held) && cost>0 && line.Spent>=0 && cost<=(long)Limit-line.Spent &&
        funds-cost>=Reserve;
}

internal sealed record Quote(uint Currency,int Cost,int Yield,string Seller)
{
    internal long Price(int quantity) => Cost<=0 || Yield<=0 || quantity<=0 ? -1 : ((long)quantity+Yield-1)/Yield*Cost;
}
internal sealed record Stored(string Location,long Count,long ObservedUnix);
internal sealed record Comparison(Quote[] Vendors,int Market,string Storage)
{
    internal Quote? BestGil(int qty) => Vendors.Where(x=>x.Currency==1 && x.Price(qty)>0).MinBy(x=>x.Price(qty));
}

internal static class Projection
{
    // Allocate the other orders' actual bag reservations once. The normal planner
    // remains the only authority for nested yields, keep floors and protected inputs.
    internal static int Maximum(Recipes db,Journal j,Stock stock,Plan first,Plan all)
    {
        if(stock.Condition<0 || all.Error!="" || j.Orders.FirstOrDefault() is not {} o ||
           db.All.GetValueOrDefault(o.Recipe) is not { Gathered:false,Yield:>0 } r)return -1;
        var free=new Stock{Bags=new(stock.Bags)};
        foreach(var n in all.Needs.Values)
            free.Bags[n.Item]=Math.Max(0,stock.Count(n.Item)-Math.Max(0,n.Held-(first.Needs.GetValueOrDefault(n.Item)?.Held??0)));
        var sample=new Order{Recipe=r.Id,Source=o.Source};
        var test=new Journal{Sources=j.Sources,Orders=[sample]};
        int low=0,high=999999/r.Yield;
        while(low<high)
        {
            int mid=(high+low+1)/2;
            sample.Quantity=mid*r.Yield;
            var plan=Plan.Build(db,test,free);
            if(plan.Error=="" && !plan.Needs.Values.Any(n=>n.Short>0))low=mid;else high=mid-1;
        }
        return low*r.Yield;
    }
    internal static double Average(Journal j,uint recipe,bool gather)
    {
        int fallback=gather?Math.Clamp(j.SecondsPerGather,1,3600):Math.Clamp(j.SecondsPerCraft,1,3600);
        var runs=j.History.Where(s=>s.Complete && s.Recipe==recipe && s.Seconds>0 && s.Failed==0)
            .Where(s=>gather?s.Gathered>0 && s.Crafts==0:s.Crafts>0 && s.CraftSeconds>0).Take(12).ToArray();
        if(runs.Length==0)return fallback;
        return gather ? runs.Sum(s=>s.Seconds)/runs.Sum(s=>(long)s.Gathered) :
            runs.Sum(s=>s.CraftSeconds)/runs.Sum(s=>(long)s.Crafts);
    }
    internal static (double Crafts,double Gathering,long Units) Time(Recipes db,Journal j,Plan p,Stock bags,bool first)
    {
        double crafts=0,gather=0;long count=0;
        foreach(var group in p.Steps.GroupBy(s=>s.Order))
        {
            var id=group.Last().Recipe.Id;
            crafts+=group.Sum(s=>(long)s.Crafts)*Average(j,id,false);
        }
        foreach(var n in p.Needs.Values.Where(n=>n.Short>0 && Feature.GatherRoute(n.Route) &&
                    (n.Route!=Route.Auto || db.Nodes.ContainsKey(n.Item) || db.NativeSites.ContainsKey(n.Item))))
        {
            gather+=n.Short*Average(j,n.Item|0x80000000u,true);count+=n.Short;
        }
        foreach(var o in j.Orders.Take(first?1:int.MaxValue))
            if(db.All.GetValueOrDefault(o.Recipe) is {Gathered:true} r)
            {
                int qty=Plan.Left(o,bags,r);gather+=qty*Average(j,r.Id,true);count+=qty;
            }
        return (crafts,gather,count);
    }
    internal static IEnumerable<Need> Cluster(Need[] list,Dictionary<uint,List<NativeSite>> sites,uint zone)
    {
        var weights=list.Where(NativePlan.Eligible).SelectMany(n=>(sites.GetValueOrDefault(n.Item)??[]).Select(s=>s.Zone).Distinct())
            .GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count());
        return list.OrderByDescending(n=>(sites.GetValueOrDefault(n.Item)??[]).Select(s=>s.Zone==zone?int.MaxValue:weights.GetValueOrDefault(s.Zone)).DefaultIfEmpty().Max());
    }
}

internal sealed partial class Feature
{
    private long observedAt,maintainAt;
    private readonly Dictionary<uint,int> baseline=[];
    private long craftStarted;
    private sealed record BagDelta(long At,uint Item,int Change,string Source);
    private readonly List<BagDelta> recentChanges=[];
    private void RecordChange(uint item,int change,string source)
    {
        recentChanges.Add(new(Clock().ToUnixTimeMilliseconds(),item,change,source));
        if(recentChanges.Count>96)recentChanges.RemoveRange(0,recentChanges.Count-96);
    }
    private void GatherGain(uint id,int amount) => RecordChange(id,amount,"Gathering");
    private void CountMaterials(Session run,Formula row,int made,long now)
    {
        run.CraftSeconds+=Math.Max(0,now-craftStarted)/1000d;
        RecordChange(row.Item,made,"Synthesis");
        foreach(var part in row.Parts.GroupBy(x=>x.Item))
        {
            int decrease=baseline.GetValueOrDefault(part.Key)-stock.Count(part.Key);
            if(decrease!=part.Sum(x=>(long)x.Count)){run.Unverified++; continue;}
            run.Consumed[part.Key]=run.Consumed.GetValueOrDefault(part.Key)+decrease;
            RecordChange(part.Key,-decrease,"Synthesis");
        }
    }

    private bool CurrentBags => observedAt>0 && Environment.TickCount64-observedAt is >=0 and <6500 && stock.Condition>=0 && !dirty;
    private bool CanRestock(Journal j)=> Live && editable && j.Leves==null && j.Orders.Count==0 && index==null && !saveFailed &&
        !InTransit && !Unsafe && CurrentBags && objects?.LocalPlayer is {IsDead:false} && !client!.IsPvP &&
        !condition![Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] &&
        !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty] &&
        !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty56] &&
        !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty95];

    private void Maintain(Journal j,long now)
    {
        if(now<maintainAt || j.Restocks.Count==0 || !CanRestock(j))return;
        maintainAt=now+10000;
        foreach(var r in j.Restocks)
        {
            if(!r.Enabled || !r.Valid)continue;
            if(stock.Count(r.Row)>=r.Minimum){if(r.Staged){r.Staged=false;SaveSoon();}continue;}
            // Automatic enrollment only creates an ordinary queue entry. It never
            // accepts a transaction, starts movement, or reissues a removed order.
            if(!r.Confirm && !r.Staged && r.Formula(catalog)!=null){StageRestock(j,r);return;}
        }
    }
    private Wish? PurchaseLine(Journal j,RestockRule r) => r.Buy && r.Limit>0 ?
        j.Lists.SelectMany(l=>l.Items).FirstOrDefault(w=>w.Enabled && w.Item==r.Row && w.When==Trigger.Material) : null;
    private void StageRestock(Journal j,RestockRule r)
    {
        if(!CanRestock(j)){Tell("Finish the current order and wait for fresh bag counts.");return;}
        int count=stock.Count(r.Row);
        if(r.Short(count)<=0 || !j.Restocks.Contains(r))return;
        if(r.Queue(catalog,count) is {} o)
        {
            j.Add(o); r.Staged=true;
            Changed($"Queued {ItemName(r.Row)} × {o.Quantity:N0}. Review before starting.");Persist();
        }
        else if(PurchaseLine(j,r) is {} line)
        {
            if(!Buy(j,line,r.Short(count),rule:r))Tell(marketMessage);
            else Tell("Check the purchase and its receipt in Exchange.");
        }
        else Tell("Enable a matching Material shopping entry with a spending limit.");
    }
}
