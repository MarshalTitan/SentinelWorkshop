using System.Text.Json;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private readonly Dictionary<uint,Comparison> comparison=[];
    private int maxFirst=-1,historyPos,costPage;
    private long lastQuote;
    private RestockRule? currentRule;
    private static readonly HashSet<uint> dropIds=DropTable.All.Select(x=>x.Item).ToHashSet();
    private Comparison Inspect(uint id)
    {
        int value=-1;
        Quote[] vendors=[];
        string note="Storage unknown";
        try
        {
            var raw=Gate<string,uint>("Sentinel.SentinelExchange.Cost.v1",id);
            if(raw.Length is >1 and <100000)
                vendors=(JsonSerializer.Deserialize<Quote[]>(raw)??[]).Where(x=>x.Cost>0 && x.Currency>0 && x.Yield>0).Take(64).ToArray();
        }catch{}
        try { value=Gate<int,uint>("Sentinel.SentinelInventory.Estimate.v1",id); }catch{}
        try
        {
            var raw=Gate<string,uint>(SentinelCore.Ipc.Production.Stock,id);
            if(raw.Length is >1 and <100000)
            {
                var available=(JsonSerializer.Deserialize<Stored[]>(raw)??[]).Where(x=>x.Count>0 &&
                    x.Location!=null && !x.Location.Contains("equipped") &&
                    (x.Location.StartsWith("Retainer ") || x.Location.Contains("saddlebag",StringComparison.OrdinalIgnoreCase))).ToArray();
                var remote=available.Where(x=>x.Location.StartsWith("Retainer ")).Sum(x=>x.Count);
                var bags=available.Sum(x=>x.Count)-remote;
                note=available.Length==0?"No remote stock observed":
                    $"Retainers {remote:N0} · saddlebag {bags:N0} · oldest {DateTimeOffset.FromUnixTimeSeconds(available.Min(x=>x.ObservedUnix)).LocalDateTime:g}";
            }
        }catch{}
        return new(vendors,value,note);
    }
    private long VendorCost(Plan p)
    {
        long total=0;
        foreach(var n in p.Needs.Values.Where(n=>n.Short>0 && n.Route==Route.Exchange))
        {
            if(comparison.GetValueOrDefault(n.Item)?.BestGil(n.Short) is not {} offer)return -1;
            long cost=offer.Price(n.Short);
            if(cost<0 || cost>long.MaxValue-total)return -1;
            total+=cost;
        }
        return total;
    }
    private static string Money(decimal? amount)=>amount.HasValue?$"{amount.Value:N0} gil":"Unknown";
    private void RefreshCosts(Journal j)
    {
        Recalculate(j);comparison.Clear();
        maxFirst=Projection.Maximum(catalog,j,stock,plan,all);
        foreach(var item in j.Orders.Select(x=>catalog.All.GetValueOrDefault(x.Recipe)?.Item??0)
            .Concat(all.Needs.Keys).Where(x=>x>0).Distinct().Take(128))
            comparison[item]=Inspect(item);
        lastQuote=Clock().ToUnixTimeSeconds();
    }
    private void Costs(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Production costs","Queued orders · estimates use your prices, complete runs and adjustable assumptions.");
        float w=(c.Width-24)/3;
        if(c.Button("estimate","Refresh quotes",0,103,w,44,color:Mint))
        {
            if(Live && CurrentBags && index==null)RefreshCosts(j);
            else Tell("Wait for current inventory and recipe data.");
        }
        if(c.Button("sources","Change sources",w+12,103,w,44))settings.Page=3;
        if(c.Button("report","Report Issue",2*w+24,103,w,44) && (pi==null || !PlanningPort.Report(pi,WorkshopId)))Tell("Enable Sentinel Rewind to prepare a report.");
        Number(c,158,"Seconds per craft",ref j.SecondsPerCraft,1,3600);
        Number(c,202,"Seconds per gather",ref j.SecondsPerGather,1,3600);
        Number(c,246,"Trip total gil · −1 unknown",ref j.Fare,-1,999999);
        float y=307;
        if(all.Error!=""){Hint(c,y,all.Error,Danger);y+=36;}
        else if(j.Orders.Count>0)
        {
            bool snapshot=lastQuote>0;
            Hint(c,y,snapshot?$"Quote snapshot {DateTimeOffset.FromUnixTimeSeconds(lastQuote).LocalDateTime:g} · refresh after changing orders":
                "Refresh to check Exchange, remembered storage, prices and the first order’s capacity.",Gold);y+=36;
            var t=Projection.Time(catalog,j,all,stock,false);
            long intermediate=all.Steps.Where(x=>!x.Final).Sum(x=>(long)x.Crafts);
            var limit=maxFirst>=0?$"{maxFirst:N0} units":"Unknown";
            Line(c,y,"First order · bag capacity",limit);y+=36;
            Line(c,y,"Syntheses · subcrafts",$"{all.Crafts:N0} · {intermediate:N0} · ~{t.Crafts/60:N1} min");y+=36;
            Line(c,y,"Gathering · known routes",$"{t.Units:N0} items · ~{t.Gathering/60:N1} min");y+=36;
            var target=all.Steps.Where(x=>x.Recipe.Hq && (x.Final?j.Orders.Any(o=>o.Id==x.Order && o.RequireHq):j.Craft.RequireHqSubcrafts))
                .Sum(x=>(long)x.Crafts*x.Recipe.Yield);
            Line(c,y,"Required HQ · subject to solve",$"{target:N0} units · subcrafts {(j.Craft.RequireHqSubcrafts?"required":"best effort")}");y+=36;
            decimal? market=0;
            foreach(var o in j.Orders)
            {
                if(catalog.All.GetValueOrDefault(o.Recipe) is not {} r || r.Collectable ||
                    comparison.GetValueOrDefault(r.Item) is not {Market:>0} card){market=null;break;}
                var need=Plan.Left(o,stock,r);
                market+=((long)need+r.Yield-1)/r.Yield*(decimal)r.Yield*card.Market;
            }
            var vendor=VendorCost(all);
            bool unknown=all.Needs.Values.Any(n=>n.Short>0 && n.Route is Route.Manual or Route.Auto);
            decimal? profit=j.Fare<0 || vendor<0 || unknown ? null:market-vendor-j.Fare;
            Line(c,y,"Est. vendors · travel",Money(vendor<0?null:vendor)+" · "+Money(j.Fare<0?null:j.Fare),Gold);y+=36;
            Line(c,y,"Market · est. cash profit",Money(market)+" · "+Money(profit),Gold);y+=36;
            Hint(c,y,"Cash profit excludes existing stock, labor and tax. Travel and setup time are extra.");y+=36;
            Hint(c,y,"Remote stock is advisory until verified. Unknown prices and unassigned sources can hide profit.");y+=36;
            var details=all.Needs.Values.OrderByDescending(n=>n.Short>0).ThenBy(n=>n.Item).ToArray();
            costPage=Math.Clamp(costPage,0,Math.Max(0,(details.Length-1)/5*5));
            foreach(var n in details.Skip(costPage).Take(5))
            {
                var card=comparison.GetValueOrDefault(n.Item);
                int held=stock.Count(n.Item),hq=stock.Hq.GetValueOrDefault(n.Item);
                int other=Math.Max(0,n.Held-(plan.Needs.GetValueOrDefault(n.Item)?.Held??0));
                var best=card?.BestGil(Math.Max(1,n.Short));
                string vendorName=best!=null?Clean(best.Seller??"",42):"No gil quote";
                string shop=best==null?card?.Vendors.FirstOrDefault() is {} otherCost ?
                    $"{otherCost.Cost:N0} × {ItemName(otherCost.Currency)} per {otherCost.Yield:N0}" : vendorName :
                    $"{vendorName} · {best.Cost:N0} gil per {best.Yield:N0}";
                string recipe=catalog.ByItem.TryGetValue(n.Item,out var choices)?$"craft × {choices[0].Yield}":"";
                string nodes=catalog.Nodes.ContainsKey(n.Item)||catalog.NativeSites.ContainsKey(n.Item)?"gather":"";
                string monster=dropIds.Contains(n.Item)?"monster":"";
                string sources=string.Join(" · ",new[]{recipe,nodes,monster}.Where(x=>x!=""));
                string item=catalog.Name(n.Item)+(n.Item is >=2 and <=18?" · crystal supply":"");
                var b=Card(c,y,246,item,ObsidianIcon.Layers);
                Line(b,84,$"Need {n.Total:N0} · in bags {held:N0}",$"Held for later orders {other:N0}",Ink);
                Line(b,118,$"Subcraft output {n.Planned:N0}",$"Short {n.Short:N0} · {n.Route}",n.Short>0?Gold:Mint);
                Hint(b,151,card?.Storage??"Remote storage unknown");
                Hint(b,184,(sources==""?"":sources+" · ")+shop);
                Hint(b,218,"Market per unit · "+Money(card is {Market:>0}?card.Market:null),Gold);
                if(b.Button($"mat{n.Item}","Review",b.Width-136,198,122,40))
                {material=n.Item;settings.Page=3;}
                if(orderIcons!=null)ItemInspector.Tooltip(orderIcons,new ItemFacts(n.Item,item,"Queued production",held-hq,hq,
                    Storage:card?.Storage??"",Acquisition:sources,Vendors:shop,Reserved:n.Held,MarketEstimate:card?.Market??-1));
                y+=256;
            }
            Pager(c,y,ref costPage,details.Length,5);y+=62;
        }
        else {Hint(c,y,"Queue a recipe to calculate materials before starting.");y+=44;}
        if(j.History.Count>0)
        {
            historyPos=Math.Clamp(historyPos,0,j.History.Count-1);
            if(historyPos>0 && c.Button("newer","Newer",0,y,132,42))historyPos--;
            if(historyPos+1<j.History.Count && c.Button("older","Older",c.Width-132,y,132,42))historyPos++;
            var s=j.History[historyPos];
            y+=55;
            Hint(c,y,$"{s.At.LocalDateTime:g} · {s.Name} · {s.Outcome}",Mint);y+=40;
            Line(c,y,"Est. work · actual elapsed",(s.Recipe==0?"—":$"{s.EstimatedSeconds/60:N1} min")+$" · {s.Seconds/60:N1} min");y+=39;
            Line(c,y,"Forecast crafts · actual",$"{(s.Recipe>0?s.ExpectedCrafts.ToString():"—")} · {s.Crafts:N0} · {s.Hq:N0} HQ items");y+=39;
            Line(c,y,"Est. vendors · actual purchases",Money(s.PredictedCost>=0?s.PredictedCost:null)+" · "+Money(s.Gil),Gold);y+=39;
            Hint(c,y,s.Consumed.Count==0?"No verified consumption recorded.":$"Verified inputs · {s.Unverified} uncertain deltas excluded");y+=37;
            foreach(var pair in s.Consumed.OrderBy(x=>x.Key)){Line(c,y,ItemName(pair.Key),$"−{pair.Value:N0}",Silver);y+=34;}
        }
        End(c,y+24);
    }

    private void Rules(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Maintenance orders","Below minimum, queue the difference to the target. Priority is craft, gather, then purchase.");
        float y=108;
        if(!editable)
        {
            Hint(c,y,"Pause production and resolve outstanding purchases before editing.",Gold);
            End(c,y+45);return;
        }
        if(currentRule==null)
        {
            if(c.Button("new-rule","Add item",0,y,175,44,ObsidianIcon.BagCheck,Mint))currentRule=new RestockRule();
            if(c.Button("shopping","Shopping lists",185,y,207,44))settings.Page=9;
            y+=73;
            Hint(c,y,"Automatic rules add one order to an empty queue. Start normally or use an approved handoff.");y+=37;
            Hint(c,y,"Purchases always require review and an enabled Material entry. All spending safeguards apply.");y+=32;
            foreach(var rule in j.Restocks.Skip(cursor).Take(5).ToList())
            {
                int held=stock.Count(rule.Row),shortage=rule.Short(held);
                var row=Card(c,y,232,ItemName(rule.Row),ObsidianIcon.BagCheck);
                Line(row,86,$"Bags {(stock.Condition>=0?held.ToString():"—")} · min {rule.Minimum:N0}",$"Target {rule.Target:N0} · {(rule.Enabled?"on":"off")}");
                var choice=rule.Formula(catalog);
                var wish=PurchaseLine(j,rule);
                string route=choice!=null?choice.Gathered?"Gather":"Craft":wish!=null?
                    $"Buy with {ItemName(wish.Currency)} · {wish.Vendor}":"No enabled source";
                Hint(row,122,route+(rule.Staged?" · previously queued":rule.Confirm||choice==null?" · review required":" · auto queue"));
                if(wish!=null && choice==null)Hint(row,155,$"Per {wish.Yield} · {wish.Cost:N0} · rule limit {rule.Limit:N0} · spent {wish.Spent:N0} · reserve {rule.Reserve:N0}",Gold);
                if(row.Button($"edit-rule{rule.Row}","Edit",15,180,110,40))currentRule=rule;
                if(shortage>0 && (choice!=null || wish!=null) && row.Button($"queue-rule{rule.Row}",
                    (choice==null?"Review purchase ≤ ":"Queue × ")+shortage,138,180,255,40,color:Mint))StageRestock(j,rule);
                if(row.Button($"view-rule{rule.Row}","Exchange",row.Width-165,180,150,40))
                    if(pi==null || !PlanningPort.Find(pi,"SentinelExchange",rule.Row))Tell("Enable Exchange for vendor details.");
                y+=245;
            }
            Pager(c,y,ref cursor,j.Restocks.Count,5);End(c,y+55);return;
        }
        var r=currentRule;
        bool exists=j.Restocks.Contains(r);
        if(exists) { Line(c,y+21,"Item",ItemName(r.Row)); }
        else Number(c,y,"Item ID",ref r.Item,2,499999);
        y+=48;
        if(r.Item>1)Hint(c,y+15,ItemName(r.Row)+" · "+(r.Formula(catalog) is {} f ? f.Gathered?"Gatherable":"Craftable":PurchaseLine(j,r)!=null?"Shopping entry":"Check shopping entries"));
        y+=37;
        if(exists && r.Enabled)Hint(c,y+15,"Disable before editing. Auto queue is available for craft and gather only.",Gold);
        else
        {
            Number(c,y,"Minimum",ref r.Minimum,1);y+=45;
            Number(c,y,"Restock to",ref r.Target,1);y+=45;
            Switch(c,y,"Allow crafting · require HQ when supported",ref r.Craft);y+=45;
            Switch(c,y,"Allow normal gathering",ref r.Gather);y+=45;
            Switch(c,y,"Allow purchases with an approved Material entry",ref r.Buy);y+=45;
            if(r.Buy)
            {
                Number(c,y,"Entry budget",ref r.Limit,0,int.MaxValue);y+=45;
                Number(c,y,"Currency reserve",ref r.Reserve,0,int.MaxValue);y+=45;
                Hint(c,y+15,"Limits are in the enabled entry’s currency. A zero budget blocks purchases.");y+=43;
            }
            Switch(c,y,"Confirm before adding to queue",ref r.Confirm);y+=51;
        }
        if(exists)
        {
            y+=42;
            if(r.Enabled || r.Valid)
            {
                if(c.Button("enable",r.Enabled?"Disable":"Enable",0,y,161,44,color:Mint))
                {r.Enabled=!r.Enabled;r.Staged=false;currentRule=null;Changed();}
            }
            else Hint(c,y+17,"Check targets and sources.",Gold);
            if(!r.Enabled && c.Button("remove","Remove",178,y,151,44,color:Danger))
            {j.Restocks.Remove(r);currentRule=null;Changed();}
        }
        else if(r.Valid && !j.Restocks.Any(x=>x.Item==r.Item) && j.Restocks.Count<128)
        {
            if(c.Button("save-rule","Save and enable",0,y,238,44,color:Mint))
            {r.Enabled=true;j.Restocks.Insert(0,r);cursor=0;currentRule=null;Changed();}
        }
        else Hint(c,y+20,"Check ID, duplicates, targets and sources.",Gold);
        if(c.Button("back","Back",c.Width-136,y,136,44))currentRule=null;
        End(c,y+66);
    }
}
