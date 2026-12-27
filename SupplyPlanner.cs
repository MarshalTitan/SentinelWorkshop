using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private readonly Dictionary<uint,(long Expires, Offer[] Rows)> quoteCache=[];
    private readonly Dictionary<uint,int> fares=[];
    private long faresUntil;
    private uint faresFrom;
    private string supplyReason="";
    private long priceEstimate;
    private readonly Dictionary<uint,Offer> stops=[];
    private readonly HashSet<(uint Item,uint Npc,uint Shop)> refused=[];

    private void ClearSupply()
    {
        quoteCache.Clear();stops.Clear();refused.Clear();fares.Clear();
        faresUntil=vendorSettle=0;
        supplyReason="";
        priceEstimate=0;
        authorization=null;
    }

    private unsafe void ReadFares(long now)
    {
        if(now<faresUntil && client!.TerritoryType==faresFrom)return;
        faresUntil=now+15000;faresFrom=client!.TerritoryType;
        fares.Clear();
        var agent=Telepo.Instance();
        if(agent==null)return;
        agent->UpdateAetheryteList();
        foreach(var entry in agent->TeleportList)
            if(entry.SubIndex==0 && entry.Plot==0 && entry.Ward==0 && !entry.IsSharedHouse && !entry.IsApartment &&
                entry.GilCost<=int.MaxValue)fares[entry.AetheryteId]=(int)entry.GilCost;
    }
    private Offer[] Quotes(uint item,bool fresh=false)
    {
        var now=Environment.TickCount64;
        if(!fresh && quoteCache.TryGetValue(item,out var cached) && cached.Expires>now)return cached.Rows;
        var response=Exchange(new {Op="vendors",Item=item,Currency=1});
        var rows=response is {Status:"Completed",Rows:not null} ?
            response.Rows.Where(r=>r.Item==item && VendorRoute.Valid(r)).Take(128).ToArray() : Array.Empty<Offer>();
        if(quoteCache.Count>=512)quoteCache.Clear();
        quoteCache[item]=(now+(rows.Length==0?3000:30000),rows);
        if(response is null || response.Status!="Completed")supplyReason="Waiting for verified gil shops in Exchange.";
        return rows;
    }

    private bool CanGatherItem(Journal j,uint item)
    {
        if(!ProductionRoute.For(j,automaticOrder).Gather)return false;
        if(j.GatheringProvider!=2 && catalog.NativeSites.TryGetValue(item,out var sites) &&
            nav.Compatible && sites.Any(s=>LeveLevel(s.Job)>=s.Level && NativeGearAvailable(s.Job) &&
                (s.Zone==client!.TerritoryType || ActiveLeves?.Request.Teleport!=false && Loaded("Lifestream") && s.Teleports.Length>0)))
            return true;
        if(ActiveLeves!=null || j.GatheringProvider==1 || !Loaded("GatherBuddyReborn"))return false;
        try{return Gate<bool,uint>("GatherBuddyReborn.AutoGather.CanGather",item);}
        catch{return false;}
    }
    private static unsafe bool UnlockedBook(Recipe recipe)
    {
        var book=recipe.SecretRecipeBook.RowId;
        var state=PlayerState.Instance();
        return book==0 || state!=null && state->IsSecretRecipeBookUnlocked(book);
    }

    private bool UsableFormula(Formula r) => !r.Gathered &&
        LeveLevel(r.Job)>=r.Level && NativeGearAvailable(r.Job) &&
        data!.GetExcelSheet<Recipe>().GetRowOrDefault(r.Id) is { IsExpert:false } recipe && UnlockedBook(recipe) &&
        recipe.MaxAdjustableJobLevel.RowId==0 && recipe.ItemRequired.RowId==0 && recipe.StatusRequired.RowId==0;

    private Plan SupplyPlan(Journal j)
    {
        stops.Clear();
        priceEstimate=0;
        if(!Live || framework?.IsInFrameworkUpdateThread!=true || j.Orders.FirstOrDefault() is not {} o ||
            catalog.All.GetValueOrDefault(o.Recipe) is not {Gathered:false} || j.Pending!=null)
            return Plan.Build(catalog,j,stock,true);

        var candidates=new Dictionary<uint,Offer[]>();
        var accessible=new Dictionary<uint,Formula?>();
        long gil=Gil();
        bool allowed=j.Vendors.Remaining(j,o,gil)>0 && Loaded("SentinelExchange");
        supplyReason="";
        if(j.Vendors.Enabled && !allowed && o.Strategy!=AcquisitionMode.SelfSufficient)
            supplyReason=Loaded("SentinelExchange")?"Check material permission, wallet and remaining budget.":"Enable Sentinel Exchange.";
        var many=new Dictionary<uint,Route>();
        Route Decide(Order order,uint id,int missing)
        {
            if(many.TryGetValue(id,out var prior))return prior;
            var rule=j.Sources.GetValueOrDefault(id);
            if(rule?.Protected==true || order.Source is not (Route.Auto or Route.Exchange) || id<=19)return Route.Auto;
            catalog.ByItem.TryGetValue(id,out var recipes);
            Formula? recipe=recipes?.FirstOrDefault(r=>!r.Collectable && UsableFormula(r));
            accessible[id]=recipe;
            bool hq=j.Craft.RequireHqSubcrafts && recipes?.Any(x=>x.Hq)==true;
            bool gather=CanGatherItem(j,id);
            bool hunt=j.AutoHunt && ActiveLeves?.Request.Hunt!=false && rule?.Monster>0;
            if(order.Strategy==AcquisitionMode.GatherFirst && gather && !hq)return many[id]=Route.Gather;
            if(allowed && !hq && j.Vendors.Allows(j,order,id))
            {
                var seconds=recipe==null ? j.SecondsPerGather : j.SecondsPerCraft;
                int estimate=(int)Math.Min(int.MaxValue,(long)Math.Max(1,seconds)*missing);
                var offers=Quotes(id).Where(r=>Eligible(r,missing,out var qty,out var fare) &&
                    VendorRoute.CanBuy(order,rule,gather,hunt,recipe!=null,hq,(long)qty/r.Yield*r.Cost+fare,
                        estimate,r.Territory==client!.TerritoryType?30:90)).ToArray();
                if(offers.Length>0)
                {
                    candidates[id]=offers;
                    return many[id]=Route.Exchange;
                }
            }
            if(recipe==null && hunt && !gather && !hq)return many[id]=Route.Monster;
            if(recipe==null && gather && !hq && recipes!=null)return many[id]=Route.Gather;
            return many[id]=Route.Auto;
        }
        bool Eligible(Offer row,int qty,out int amount,out int fare)
        {
            fare=0;
            amount=j.Vendors.Quantity(j,o,row,qty,gil);
            if(amount<=0 || refused.Contains((row.Item,row.Npc,row.Shop)))return false;
            if(row.Territory==client!.TerritoryType)return j.Vendors.Travel || InRange(row);
            if(!j.Vendors.Travel || row.Teleport==0 || !Loaded("Lifestream") || !nav.Compatible)return false;
            ReadFares(Environment.TickCount64);
            if(!fares.TryGetValue(row.Teleport,out fare) || !j.Vendors.CanPayFare(j,o,fare,gil))return false;
            var charge=(long)amount/row.Yield*row.Cost+fare;
            return charge<=j.Vendors.Remaining(j,o,gil) && (ActiveLeves?.CanSpend(charge,gil)??true);
        }
        Formula? Resolve(uint id,List<Formula> rows)=>accessible.GetValueOrDefault(id)??rows.FirstOrDefault(r=>!r.Collectable && UsableFormula(r))??rows[0];
        var result=Plan.Build(catalog,j,stock,true,Resolve,Decide);
        var choices=new List<(Offer Row,int Amount,int Fare)>();
        if(allowed && result.Needs.Values.Any(n=>n.Short>0 && n.Route==Route.Exchange) &&
            result.Steps.FirstOrDefault(s=>!UsableFormula(s.Recipe)) is {} blocked)
        {
            result.Error="Check recipe unlock, level and saved gear before spending · "+blocked.Recipe.Name;
            return result;
        }
        foreach(var n in result.Needs.Values.Where(n=>n.Route==Route.Exchange && n.Short>0))
        {
            if(!allowed || !j.Vendors.Allows(j,o,n.Item))continue;
            if(j.Craft.RequireHqSubcrafts && catalog.ByItem.GetValueOrDefault(n.Item)?.Any(x=>x.Hq)==true)
            { supplyReason="HQ subcraft required. Review the material source.";continue; }
            foreach(var offer in candidates.GetValueOrDefault(n.Item)??Quotes(n.Item))
                if(Eligible(offer,n.Short,out int amount,out int fare))
                    choices.Add((offer,amount,fare));
            if(!choices.Any(x=>x.Row.Item==n.Item))
                supplyReason="No accessible offer within permissions, unit price or budget. Review Vendors.";
        }
        // Pick the largest shared stop in the current territory before a paid journey.
        // A single debit can invalidate the rest, so every receipt rebuilds this view.
        uint here=client!.TerritoryType;
        while(choices.Count>0 && VendorRoute.Select(choices,here,o.Strategy) is {} seller)
        {
            var next=choices.Where(x=>x.Row.Territory==seller.Territory && x.Row.Npc==seller.Npc)
                .GroupBy(x=>x.Row.Item).Select(g=>g.MinBy(t=>(long)t.Amount*t.Row.Cost/t.Row.Yield)).ToArray();
            if(seller.Territory!=here)priceEstimate+=next[0].Fare;
            foreach(var (offer,_,_) in next)
            {
                stops[offer.Item]=offer;
                priceEstimate+=((long)result.Needs[offer.Item].Short+offer.Yield-1)/offer.Yield*offer.Cost;
            }
            choices.RemoveAll(x=>stops.ContainsKey(x.Row.Item));
            here=seller.Territory;
        }
        return result;
    }
}
