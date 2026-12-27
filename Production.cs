namespace SentinelWorkshop;

public enum Route { Auto, Craft, Gather, Fishing, Monster, Exchange, Saddlebag, Retainer, Armoury, Manual }
public sealed record Material
{
    public Route Method;
    public int Keep;
    public bool Protected;
    public int MaxUnit;
    public uint Recipe;
    public uint Monster;
}
public sealed record Order
{
    public Guid Id = Guid.NewGuid();
    public uint Recipe;
    public int Quantity = 1, Done, Profile, Target, Priority;
    public bool Maintain, RequireHq, NormalOnly;
    public Guid Batch;
    public string Rotation = "";
    public Route Source;
    public AcquisitionMode Strategy;
    public long VendorDebit, VendorFares;
    public Guid? Farm;
    public int Cycles;
    public long Earned;
    public int Sent;
    public bool Delivering, KeepCollectables;
    public Guid SpendList;
    public int? GatherBaseline;
    public DateTimeOffset? Began;
    public Order Copy() => this with { Id = Guid.NewGuid(), Batch=Guid.Empty, NormalOnly=false, VendorDebit=0, VendorFares=0, GatherBaseline=null, Done = 0, Cycles = 0, Earned = 0, Sent = 0, Began = null, Delivering=false, SpendList=Guid.Empty };
}

public sealed record Session
{
    public Guid Order;
    public uint Recipe;
    public bool Complete;
    public double EstimatedSeconds, CraftSeconds;
    public long PredictedCost=-1;
    public int ExpectedCrafts,Unverified;
    public Dictionary<uint,long> Consumed=[];
    public string Name = "";
    public DateTimeOffset At, End;
    public int Crafts, Intermediate, IntermediateHq, Failed, Hq, Items, Gathered, Retrieved, Drops, Monsters, Collectables, Purchases;
    public long Earned, Spent, Gil;
    public Dictionary<int, int> Ratings = [];
    public string Outcome = "Interrupted";
    public double Seconds => Math.Max(0, (End - At).TotalSeconds);
}
public sealed partial class Journal
{
    public List<Order> Orders = [], Templates = [];
    public Dictionary<uint, Material> Sources = [];
    public List<Session> History = [];
    public Dictionary<uint, int> Gearsets = [];
    public int Reserve = 4, Repair = 15, DarkMatter, Inn, AltInn, StallMinutes = 15;
    public bool AllowLeveOrders;
    public bool AutoGear, AutoInn, AutoGather, AutoStorage, AutoHunt;
    public int GatheringProvider;
    public bool Overlay, OverlayMinimized, Lock;
    public float OverlayWidth = 474, OverlayHeight = 239, X = 48, Y = 85;
    public float? OverlayOpacity;
    public CraftConfig Craft = new();
    public string Last = "Select a recipe to create your first order.";
    public void Add(Order order)
    {
        var before = Orders.FindIndex(x => x.Priority < order.Priority);
        Orders.Insert(before < 0 ? Orders.Count : before, order);
    }
    public void Move<T>(List<T> list, int from, int to)
    {
        if (from == to || from < 0 || from >= list.Count || to < 0 || to >= list.Count) return;
        var row = list[from]; list.RemoveAt(from); list.Insert(to, row);
    }
}

internal record Part(uint Item, int Count);
internal record Formula(uint Id, uint Item, string Name, uint Job, int Level, int Yield, bool Collectable, bool Hq, Part[] Parts, bool Gathered=false);
internal record Step(Formula Recipe, int Crafts, bool Final, Guid Order);
internal readonly record struct CraftGoal(int Profile, int Target, int MinRating, bool RequireHq)
{
    // Resolve once for this synthesis. Final-item settings never lower the
    // quality target for an ingredient or apply appraisal tiers to ingots.
    internal static CraftGoal For(Order order, Step step, CraftConfig config, int farmTier, int appraisal)
    {
        if (!step.Final)
            return new(config.RequireHqSubcrafts || config.PreferHqSubcrafts ? 0:1,0,0,config.RequireHqSubcrafts && step.Recipe.Hq && !step.Recipe.Collectable);
        if (order.Farm != null && step.Recipe.Collectable)
        {
            // Previous farm orders used the minimum rating as the solve target.
            int minimum=Math.Max(appraisal,Math.Max(farmTier,order.Target));
            return new(2,0,minimum,false);
        }
        return new(order.Profile,order.Target,appraisal,order.RequireHq);
    }

    internal bool Accepts(int made,int high) => made>0 && (!RequireHq || high==made);
}
internal sealed class Need(uint id)
{
    public uint Item => id;
    public int Total, Held, Planned, Short;
    public Route Route;
}
internal sealed class Stock
{
    public Dictionary<uint, int> Bags = [], Hq = [], Ratings = [];
    public Dictionary<uint,List<int>> Tiers = [];
    public int Rated(uint item,int threshold) => Tiers.TryGetValue(item,out var ratings)?ratings.Count(x=>x>=threshold):0;
    public int Slots, Damaged, Condition = -1;
    public int Count(uint id) => Bags.GetValueOrDefault(id);
    public bool Space(int reserve, int slots = 1) => reserve >= 0 && slots > 0 && Slots - slots >= reserve;
}
internal sealed class Recipes
{
    public Dictionary<uint,List<NativeSite>> NativeSites = [];
    public Dictionary<uint, Formula> All = [];
    public Dictionary<uint, List<Formula>> ByItem = [];
    public Dictionary<uint, string> Names = [];
    public Dictionary<uint, List<string>> Nodes = [];
    public void GatheringSource(uint item,string name,uint job,int level,bool collectable=true)
    {
        if (item==0 || item>0x7fffffffu || job is <16 or >18 || string.IsNullOrWhiteSpace(name)) return;
        // Preserve the existing saved IDs for collected items. Never register
        // gathering as an intermediate crafting recipe in ByItem.
        uint key=0x80000000u|item;
        All.TryAdd(key,new(key,item,name,job,level,1,collectable,false,[],true));
        Names[item]=name;
    }
    public void Add(Formula r)
    {
        if (r.Yield <= 0 || r.Item == 0 || r.Parts.Length == 0 || r.Parts.Any(x => x.Count <= 0 || x.Item == 0)) return;
        All[r.Id] = r;
        Names[r.Item] = r.Name;
        if (!ByItem.TryGetValue(r.Item, out var options)) ByItem[r.Item] = options = [];
        options.Add(r);
    }
    public string Name(uint id) => Names.GetValueOrDefault(id, $"Item #{id}");
}
internal sealed class Plan
{
    public Dictionary<uint, Need> Needs = [];
    public List<Step> Steps = [];
    public string Error = "";
    public int Count, Crafts;
    public static int Left(Order o, Stock s, Formula r) => Math.Max(0, o.Quantity -
        (o.Maintain ? (o.RequireHq ? s.Hq.GetValueOrDefault(r.Item) : o.NormalOnly ? s.Count(r.Item)-s.Hq.GetValueOrDefault(r.Item) : s.Count(r.Item)) : o.Done));

    public static Plan Build(Recipes catalog, Journal j, Stock s, bool firstOnly = false,
        Func<uint,List<Formula>,Formula?>? resolve=null, Func<Order,uint,int,Route>? decide=null)
    {
        var p = new Plan();
        var available = new Dictionary<uint,int>();
        var extra = new Dictionary<uint,int>();
        var unusedHigh = new Dictionary<uint,int>();
        var chain = new HashSet<uint>();
        int budget = 32768;
        try
        {
            foreach (var o in j.Orders)
            {
                if (!catalog.All.TryGetValue(o.Recipe, out var r)) throw new InvalidDataException("Recipe unavailable. Check the recipe ID or remove the order.");
                if (o.Quantity is < 1 or > 999999 || o.Done < 0) throw new InvalidDataException("Invalid order quantity.");
                var qty = Left(o, s, r);
                if (r.Gathered)
                {
                    if (r.Collectable && o.Farm==null) throw new InvalidDataException("Choose a gathering profile.");
                    if (!r.Collectable && (o.Farm!=null || o.Maintain || o.RequireHq || o.Done>o.Quantity))
                        throw new InvalidDataException("Choose a fixed quantity for a gathering order.");
                    p.Count=checked(p.Count+qty);
                }
                else if (qty > 0) Expand(o, r, qty, true);
                if (firstOnly) break;
            }
        }
        catch (InvalidDataException e) { p.Error = e.Message; }
        catch (OverflowException) { p.Error = "Plan exceeds the quantity limit. Split it into smaller orders."; }
        return p;
        int Expand(Order order, Formula formula, int count, bool final)
        {
            checked
            {
                if (chain.Count > 30 || --budget < 0 || !chain.Add(formula.Item))
                    throw new InvalidDataException("Recipe chain is cyclic or too large. Change an ingredient source.");
                int crafts = (count + formula.Yield - 1) / formula.Yield;
                foreach (var part in formula.Parts)
                {
                    uint id = part.Item;
                    if (!p.Needs.TryGetValue(id, out var n)) p.Needs[id] = n = new(id);
                    var policy = j.Sources.GetValueOrDefault(id);
                    var method = policy?.Method ?? Route.Auto;
                    int want = part.Count * crafts;
                    if (!available.TryGetValue(id, out int owned))
                    {
                        int keep=Math.Max(0,policy?.Keep??0);
                        int bag=s.Count(id);
                        if(order.Batch!=Guid.Empty && j.Leves is {} batch && batch.Request.Id==order.Batch)
                            keep=batch.Floor(id,bag,keep);
                        // Allocate any unfunded keep amount once. A new transfer or gather
                        // target must cover this floor before any units can be consumed.
                        want+=Math.Max(0,keep-bag);
                        owned = policy?.Protected == true ? 0 : SentinelCore.Ipc.Production.Spendable(bag,0,keep);
                    }
                    n.Total += want;
                    int use = Math.Min(want, owned);
                    if(j.Craft.ReserveHqForFinal)
                    {
                        if(!unusedHigh.TryGetValue(id,out int high))
                        {
                            int protectedHigh=0;
                            if(order.Batch!=Guid.Empty && j.Leves is {} b && b.Request.Id==order.Batch)
                                protectedHigh=b.Request.RequireHq ? b.Goals.GetValueOrDefault(id)+b.ProductReserve.GetValueOrDefault(id)
                                    : b.HqFloor.GetValueOrDefault(id);
                            high=Math.Clamp(s.Hq.GetValueOrDefault(id)-protectedHigh,0,owned);
                        }
                        if(!final)use=Math.Min(use,owned-high);
                        // Mixed final rotations may prefer NQ. Keep a conservative
                        // remainder here and refresh it from bags after synthesis.
                        unusedHigh[id]=Math.Min(high,owned-use);
                    }
                    available[id] = owned - use;
                    n.Held += use;
                    int missing = want - use;
                    var spare = extra.GetValueOrDefault(id);
                    extra[id] = Math.Max(0, spare - missing);
                    missing -= Math.Min(spare, missing);
                    if (missing == 0) continue;
                    if (policy?.Protected == true) throw new InvalidDataException($"Protected ingredient · {catalog.Name(id)}. Change its source policy before continuing.");
                    if(method==Route.Auto && policy?.Recipe is null or 0 && decide!=null)
                        method=decide(order,id,missing);
                    if ((method is Route.Auto or Route.Craft) && catalog.ByItem.TryGetValue(id, out var options))
                    {
                        var pinned=policy?.Recipe??0;
                        if(pinned==0 && order.Batch!=Guid.Empty && j.Leves is {} route && route.Request.Id==order.Batch)
                            pinned=route.Recipes.GetValueOrDefault(id);
                        var next = pinned>0 ? options.Find(r => r.Id == pinned) :
                            resolve!=null ? resolve(id,options) : options[0];
                        if (next == null) throw new InvalidDataException("Selected intermediate recipe is unavailable.");
                        var made = Expand(order, next, missing, false);
                        n.Planned += made;
                        extra[id] += made - missing;
                        n.Route = Route.Craft;
                    }
                    else
                    {
                        n.Short += missing;
                        n.Route = method == Route.Auto ? order.Source : method;
                    }
                }
                chain.Remove(formula.Item);
                p.Steps.Add(new Step(formula, crafts, final, order.Id));
                p.Crafts += crafts;
                if (final) p.Count += count;
                return crafts * formula.Yield;
            }
        }
    }
}
