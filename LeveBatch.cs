using System.Text.Json;
using System.Text.Json.Serialization;

namespace SentinelWorkshop;

// Only the IPC envelope contains a character ID. The journal is already keyed
// by character and stores neither account identifiers nor incoming JSON.
public sealed record LeveProduct(uint Item, int Quantity, ushort Leve=0);
public sealed record LeveSpec
{
    public Guid Id { get; init; }
    public LeveProduct[] Items { get; init; } = [];
    public bool RequireHq { get; init; }
    public bool PreferHq { get; init; } = true;
    public bool PreserveHq { get; init; }
    public bool Gather { get; init; }
    public bool Hunt { get; init; }
    public bool Storage { get; init; }
    public bool Buy { get; init; }
    public bool Teleport { get; init; }
    public int Fare { get; init; }
    public int MaxGil { get; init; }
    public int MinGil { get; init; }
    public int Job { get; init; }
    public int Target { get; init; }
    public AcquisitionMode Acquisition { get; init; }

    internal bool Valid => Enum.IsDefined(Acquisition) && Id!=Guid.Empty && Items is {Length:>0 and <=128} &&
        Items.All(x=>x!=null && x.Item is >19 and <500000 && x.Quantity is >0 and <=999999) &&
        Items.GroupBy(x=>x.Item).All(g=>g.Sum(x=>(long)x.Quantity)<=999999) &&
        !(RequireHq && PreserveHq) && Fare is >=0 and <=99999 && MaxGil>=0 && MinGil>=0 &&
        (Job==0 && Target==0 || Job is >=8 and <=18 && Target is >=0 and <=255);
    internal bool Same(LeveSpec request) => request.Items!=null && this == (request with {Items=Items}) &&
        Items.OrderBy(x=>x.Item).ThenBy(x=>x.Leve).ThenBy(x=>x.Quantity)
            .SequenceEqual(request.Items.OrderBy(x=>x.Item).ThenBy(x=>x.Leve).ThenBy(x=>x.Quantity));
    internal Dictionary<uint,int> Goals() => Items.GroupBy(x=>x.Item).ToDictionary(x=>x.Key,x=>x.Sum(a=>a.Quantity));
    internal int Eligible(Stock stock,uint item) => RequireHq ? stock.Hq.GetValueOrDefault(item) :
        PreserveHq ? Math.Max(0,stock.Count(item)-stock.Hq.GetValueOrDefault(item)) : stock.Count(item);
}

public sealed record LeveReceipt(Guid Id,string State,string Message,int Done,int Total,int Spent);

public sealed class LeveBatch
{
    public LeveSpec Request = new();
    public string State = "Queued", Message = "Waiting for the Workshop queue.";
    public int Spent, Charged, PurchaseFloor;
    // The logical order is the entire handoff. Resume rebuilds child recipe rows.
    public long VendorDebit, VendorFares;
    internal void RestoreVendorLedger(IEnumerable<Order> prior)
    {
        var linked=prior.Where(o=>o.Batch==Request.Id).ToArray();
        VendorDebit=Math.Max(VendorDebit,linked.Sum(o=>Math.Max(0,o.VendorDebit)));
        VendorFares=Math.Max(VendorFares,linked.Sum(o=>Math.Max(0,o.VendorFares)));
    }
    public long? LastGil;
    public int Done, Total, Seconds, Cost=-1;
    public Dictionary<uint,int> Goals=[], HqFloor=[];
    public Dictionary<uint,uint> Recipes=[];
    public Dictionary<uint,int> ProductReserve=[];
    public HashSet<uint> Gathered=[];
    public bool Attached;
    internal static LeveBatch Create(LeveSpec request,Stock stock) => new()
    {
        Request=request, Goals=request.Goals(), Total=request.Items.Sum(i=>i.Quantity),
        HqFloor=request.PreserveHq ? new(stock.Hq):[]
    };
    internal int Eligible(Stock stock,uint item) => Gathered.Contains(item)?stock.Count(item):Request.Eligible(stock,item);
    internal int Progress(Stock stock) => Goals.Sum(x=>Math.Min(x.Value,Math.Max(0,Eligible(stock,x.Key)-ProductReserve.GetValueOrDefault(x.Key))));
    internal bool CanSpend(long price,long balance) => price>=0 && balance>=price && Spent>=0 &&
        price<=Request.MaxGil-Math.Max(Charged,Spent) && balance-price>=Request.MinGil;
    internal bool CanTravel(long fare,long gil) =>
        Request.Teleport && fare<=Request.Fare && CanSpend(fare,gil);
    internal void ObserveGil(long gil)
    {
        // Only account outgoing deltas. Income cannot finance a second purchase.
        if(LastGil is {} old && old>gil)
            Spent=(int)Math.Min(int.MaxValue,Spent+old-gil);
        LastGil=gil;
    }
    internal int Floor(uint item,int inBags,int keep) =>
        Math.Max(keep,Math.Min(inBags,Math.Max(HqFloor.GetValueOrDefault(item),Goals.GetValueOrDefault(item)+ProductReserve.GetValueOrDefault(item))));
    internal bool Reached(Func<uint,int> level) => Request.Job>0 && Request.Target>0 && level((uint)Request.Job)>=Request.Target;
    internal void Set(string state,string reason) { State=state; Message=reason; }
}

public sealed partial class Journal
{
    // One multi-item handoff can wait behind any number of local orders.
    public LeveBatch? Leves;
    public List<LeveReceipt> LeveReceipts=[];
    // Leves saves its ID before Start. An interruption at that point can
    // leave neither an active batch nor a receipt. Only explicit Cancel may
    // retire such an ID. Ordinary orders are unrelated and must not be touched.
    internal LeveReceipt? ResolveReceipt(Guid id,string action,bool saved,
        Func<bool> available,Func<bool> checkpoint)
    {
        var previous=LeveReceipts.Find(r=>r.Id==id);
        LeveReceipt Unknown()=>new(id,"Unknown","Cancellation not confirmed. Check Workshop storage and pending orders.",0,0,0);
        if(previous!=null && !saved)return Unknown();
        if(action!="Cancel" || previous!=null && previous.State!="Blocked")return previous;
        // A live blocked order has its own cancellation checks and Exchange
        // reconciliation. Do not mistake it for a retired first submission.
        if(Leves!=null)return previous;
        if(id==Guid.Empty || !saved || Pending!=null || Orders.Any(o=>o.Batch!=Guid.Empty) || !available())
            return Unknown();
        var closed=new LeveReceipt(id,"Cancelled","No active production for this request. Cancellation recorded.",
            previous?.Done??0,previous?.Total??0,previous?.Spent??0);
        var before=LeveReceipts;
        LeveReceipts=[closed,..before.Where(r=>r.Id!=id).Take(127)];
        bool stored=false;
        try
        {
            stored=checkpoint();
            return stored?closed:Unknown();
        }
        finally
        {
            // A failed write must not turn a later poll into an acknowledgement.
            if(!stored)LeveReceipts=before;
        }
    }
    internal void CloseBatch(LeveBatch batch,string state,string reason)
    {
        if(Leves!=batch)return;
        Orders.RemoveAll(x=>x.Batch==batch.Request.Id);
        LeveReceipts.Insert(0,new(batch.Request.Id,state,reason,batch.Done,batch.Total,batch.Spent));
        if(LeveReceipts.Count>128)LeveReceipts.RemoveRange(128,LeveReceipts.Count-128);
        Leves=null;
    }
}

internal sealed record LeveEstimate
{
    public List<Order> Orders=[];
    public Plan Plan=new();
    public int Seconds, Cost, SupportJob, SupportLevel;
    public string Error="";
    public bool HasRecipe=true;
    internal static LeveEstimate Build(Recipes book,Journal source,Stock stock,LeveBatch batch,
        Func<uint,int> level,Func<uint,bool> gear,Func<uint,int> stack)
    {
        var estimate=new LeveEstimate();
        var input=batch.Request;
        var work=new Journal { Sources=source.Sources,Craft=source.Craft,Orders=estimate.Orders,Leves=batch,History=source.History,
            SecondsPerCraft=source.SecondsPerCraft,SecondsPerGather=source.SecondsPerGather };
        int capacity=0;
        batch.Recipes.Clear();
        foreach(var item in batch.Goals.Keys)
        {
            if(book.All.GetValueOrDefault(item|0x80000000u) is {Gathered:true,Collectable:false} && !book.ByItem.ContainsKey(item))
                batch.Gathered.Add(item);
            var protectedItem=source.Sources.GetValueOrDefault(item);
            if(protectedItem?.Protected==true)
            { estimate.Error="Protected product · "+book.Name(item);return estimate; }
            int reserve=Math.Max(0,protectedItem?.Keep??0);
            if(reserve>999999-batch.Goals[item]){estimate.Error="Split the order to preserve the configured reserve.";return estimate;}
            batch.ProductReserve[item]=reserve;
        }
        batch.Done=batch.Progress(stock);
        foreach(var (item,goal) in batch.Goals)
        {
            int target=goal+batch.ProductReserve[item];
            int missing=target-batch.Eligible(stock,item);
            if(missing<=0)continue;
            var policy=source.Sources.GetValueOrDefault(item);
            Formula? formula=null;
            if(book.ByItem.TryGetValue(item,out var recipes))
                formula=Choose(recipes,policy?.Recipe??0,input.RequireHq,(uint)input.Job,level,gear);
            if(formula==null && input.Gather && (!input.RequireHq || batch.Gathered.Contains(item)) &&
                book.All.GetValueOrDefault(item|0x80000000u) is {Gathered:true,Collectable:false} gathered)formula=gathered;
            if(formula==null)
            {
                estimate.HasRecipe=false;
                estimate.Error="No eligible "+(input.RequireHq?"HQ ":"")+"recipe or gathering source for "+book.Name(item)+".";
                return estimate;
            }
            int size=Math.Max(1,stack(item));
            capacity+=(int)Math.Ceiling((double)missing/size);
            var order=new Order { Recipe=formula.Id,Quantity=formula.Gathered?missing:target,
                Batch=input.Id,Strategy=input.Acquisition,Maintain=!formula.Gathered,RequireHq=input.RequireHq && !formula.Gathered,NormalOnly=input.PreserveHq && !formula.Gathered,
                Profile=input.PreserveHq || !input.PreferHq && !input.RequireHq?1:0,
                Source=formula.Gathered ? (formula.Job==18?Route.Fishing:Route.Gather):Route.Auto };
            estimate.Orders.Add(order);
        }
        if(estimate.Orders.Count==0)return estimate;
        // Resolve alternate subrecipes lazily. A manually pinned recipe always wins.
        estimate.Plan=Plan.Build(book,work,stock,false,(item,rows)=>
        {
            var candidate=Choose(rows,0,false,0,level,gear);
            if(candidate!=null)batch.Recipes[item]=candidate.Id;
            return candidate;
        });
        if(estimate.Plan.Error.Length>0){estimate.Error=estimate.Plan.Error;return estimate;}
        foreach(var step in estimate.Plan.Steps)
        {
            var r=step.Recipe;
            if(r.Collectable || level(r.Job)<r.Level || !gear(r.Job))
            {
                estimate.SupportJob=(int)r.Job;
                estimate.SupportLevel=r.Level;
                estimate.Error=r.Collectable ? $"Unsupported collectable ingredient · {r.Name}" :
                    level(r.Job)<r.Level ? $"{r.Name} needs crafting job {r.Job} level {r.Level}." :
                    $"No usable gearset for job {r.Job} · {r.Name}.";
                return estimate;
            }
        }
        if(!stock.Space(source.Reserve,capacity))estimate.Error="Not enough free slots for final products and reserves. Request a smaller batch.";
        var duration=Projection.Time(book,work,estimate.Plan,stock,false);
        estimate.Seconds=(int)Math.Clamp(Math.Ceiling(duration.Crafts+duration.Gathering),0,int.MaxValue);
        long cost=0;
        foreach(var n in estimate.Plan.Needs.Values.Where(n=>n.Short>0))
        {
            var approved=source.Lists.SelectMany(l=>l.Items).FirstOrDefault(w=>w.Item==n.Item && w.Enabled &&
                w.When==Trigger.Material && w.Currency==1 && w.Cost>0 && w.Yield>0);
            if(n.Route==Route.Exchange || n.Route==Route.Auto && !book.NativeSites.ContainsKey(n.Item)
                && !book.Nodes.ContainsKey(n.Item) && !book.All.ContainsKey(n.Item|0x80000000u))
            {
                if(approved==null || !source.BuyMaterials || !input.Buy){cost=-1;break;}
                cost+=((long)n.Short+approved.Yield-1)/approved.Yield*approved.Cost;
                if(cost>int.MaxValue){cost=-1;break;}
            }
        }
        if(source.Fare>=0 && cost>=0)cost+=source.Fare;
        estimate.Cost=cost is >=0 and <=int.MaxValue?(int)cost:-1;
        return estimate;
    }

    private static Formula? Choose(IEnumerable<Formula> options,uint fixedId,bool high,uint job,
        Func<uint,int> level,Func<uint,bool> gear) =>
        options.Where(r=>!r.Gathered && !r.Collectable && (fixedId==0 || r.Id==fixedId) && (!high || r.Hq))
            .OrderByDescending(r=>level(r.Job)>=r.Level && gear(r.Job)).ThenByDescending(r=>r.Job==job)
            .ThenBy(r=>r.Level).ThenBy(r=>r.Id).FirstOrDefault();
}
