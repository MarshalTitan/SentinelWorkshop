namespace SentinelWorkshop;

public enum AcquisitionMode
{
    Automatic, GatherFirst, PurchaseFirst, CraftFirst, LowestCost, Fastest, SelfSufficient, Custom
}

// Spending permissions and cumulative debits belong to the character ledger, never a
// profile, template, recommendation, or a runtime Session which resets on resume.
public sealed partial class Journal
{
    public VendorPolicy Vendors = new();
    public bool ContinueProduction;
}

public sealed class VendorPolicy
{
    public bool Enabled, Travel, Partial, Round, OpenSaddle;
    public int OrderLimit, SessionLimit, UnitLimit, MinGil, MaxFare;
    public long Debited, Fares;

    internal static long Applied(Journal j,Order o) =>
        j.Leves is {Attached:true} b && b.Request.Id==o.Batch ? Math.Max(o.VendorDebit,b.VendorDebit) : o.VendorDebit;
    internal static long Reserved(Journal j,Order o) =>
        j.Leves is {Attached:true} b && b.Request.Id==o.Batch ? Math.Max(o.VendorFares,b.VendorFares) : o.VendorFares;

    internal long Remaining(Journal j,Order o,long gil)
    {
        if(!Enabled || !j.BuyMaterials || MinGil<0 || Debited<0 || j.GilSpent<0 || o.VendorDebit<0 ||
            j.GilLimit<0 || o.Strategy==AcquisitionMode.SelfSufficient || gil<MinGil)return 0;
        return Math.Max(0,Math.Min(Math.Min(gil-MinGil,OrderLimit-Applied(j,o)),
            Math.Min(SessionLimit-Debited,j.GilLimit-j.GilSpent)));
    }

    internal int Ceiling(Material? m) => m is {MaxUnit:>0} ? Math.Min(UnitLimit,m.MaxUnit) : UnitLimit;

    internal bool Allows(Journal j,Order o,uint item)
    {
        var rule=j.Sources.GetValueOrDefault(item);
        return Enabled && j.BuyMaterials && o.Strategy!=AcquisitionMode.SelfSufficient &&
            o.Source is Route.Auto or Route.Exchange &&
            rule?.Method is null or Route.Auto or Route.Exchange && rule?.Protected!=true &&
            rule?.Recipe is null or 0 && Ceiling(rule)>0 &&
            j.Leves is not {Attached:true, Request.Buy:false} &&
            // Never circumvent a disabled or more restrictive manually configured entry.
            !j.Lists.SelectMany(l=>l.Items).Any(w=>w.Item==item && w.When==Trigger.Material);
    }

    internal int Quantity(Journal j,Order o,Offer row,int missing,long gil)
    {
        if(missing<=0 || !Allows(j,o,row.Item) || !VendorRoute.Valid(row) || row.Cost>(long)Ceiling(j.Sources.GetValueOrDefault(row.Item))*row.Yield)
            return 0;
        long allowance=Remaining(j,o,gil);
        if(j.Leves is {Attached:true} b)
            allowance=Math.Min(allowance,Math.Min(gil-b.Request.MinGil,(long)b.Request.MaxGil-Math.Max(b.Charged,b.Spent)));
        long units=Round ? ((long)missing+row.Yield-1)/row.Yield : missing/row.Yield;
        if(!Partial && (units*row.Yield<missing || allowance<units*row.Cost))return 0;
        long amount=Math.Min(Math.Min(units,99/row.Yield),allowance/row.Cost)*row.Yield;
        // The 99 item native transaction cap splits a fully affordable line into receipts.
        return amount<=0 || amount>99 || amount>missing && !Round ? 0 : (int)amount;
    }

    internal bool CanPayFare(Journal j,Order o,long fare,long gil) => Travel && Enabled && j.BuyMaterials &&
        fare>=0 && fare<=MaxFare && fare<=Remaining(j,o,gil) && gil-fare>=MinGil &&
        (j.Leves is not {Attached:true} b || b.CanTravel(fare,gil));

    internal void Debit(Journal j,Order o,int amount,bool travel)
    {
        if(j.Leves is {Attached:true} b && b.Request.Id==o.Batch)
        {
            b.VendorDebit=Applied(j,o)+amount;
            if(travel)b.VendorFares=Reserved(j,o)+amount;
        }
        Debited+=amount;
        o.VendorDebit+=amount;
        if(travel) { Fares+=amount;o.VendorFares+=amount; }
        j.GilSpent+=amount;
    }
}

internal static class VendorRoute
{
    internal static bool Valid(Offer r) => r is { AutoBuy:true, Currency:1, Cost:>0, Yield:>0 and <=99,
        Npc:>0, Shop:>0, Territory:>0 and <=ushort.MaxValue, Item:>19, Held:>=0, Owned:not true } &&
        Math.Abs(r.X)<4096 && Math.Abs(r.Y)<4096 && Math.Abs(r.Z)<4096 &&
        (r.X!=0 || r.Y!=0 || r.Z!=0);

    internal static bool Matches(Offer a, Offer b) => Valid(a) && Valid(b) &&
        a.Item==b.Item && a.Shop==b.Shop && a.Currency==b.Currency && a.Npc==b.Npc &&
        a.Cost==b.Cost && a.Yield==b.Yield && a.Territory==b.Territory &&
        a.X==b.X && a.Y==b.Y && a.Z==b.Z;

    internal static bool CanBuy(Order order,Material? m,bool gather,bool hunt,bool craft,
        bool hqRequired,long gil,int estimate,int seconds)
    {
        if(hqRequired || gil<=0 || order.Strategy==AcquisitionMode.SelfSufficient ||
            m?.Method is not (null or Route.Auto or Route.Exchange))return false;
        if(m?.Method==Route.Exchange || order.Source==Route.Exchange)return true;
        return order.Strategy switch
        {
            AcquisitionMode.PurchaseFirst=>true,
            AcquisitionMode.GatherFirst=>!gather && !craft && !hunt,
            AcquisitionMode.CraftFirst=>!craft && !gather && !hunt,
            AcquisitionMode.LowestCost=>!gather && !hunt && !craft,
            AcquisitionMode.Fastest=>!gather && !hunt && !craft || estimate>seconds,
            AcquisitionMode.Custom=>false,
            _=>!craft && (!gather && !hunt || estimate>seconds*2 && gil<=estimate)
        };
    }

    internal static Offer? Select(List<(Offer Row,int Amount,int Fare)> options,uint here,AcquisitionMode mode)
    {
        if(options.Count==0)return null;
        var counts=options.GroupBy(r=>(r.Row.Territory,r.Row.Npc))
            .ToDictionary(g=>g.Key,g=>g.Select(v=>v.Row.Item).Distinct().Count());
        return options.OrderBy(t=>mode==AcquisitionMode.LowestCost ? (long)t.Amount*t.Row.Cost/t.Row.Yield+t.Fare :
                t.Row.Territory==here ? 0L : 1L)
            .ThenByDescending(t=>counts[(t.Row.Territory,t.Row.Npc)])
            .ThenBy(t=>(long)t.Amount*t.Row.Cost/t.Row.Yield+t.Fare)
            .ThenBy(t=>t.Row.Territory).ThenBy(t=>t.Row.Npc).ThenBy(t=>t.Row.Item).First().Row;
    }
}
