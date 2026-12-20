using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;

namespace SentinelWorkshop;

internal sealed record Approval(Guid Id,uint Item,uint Currency,uint Shop,uint Npc,bool TurnIn,int ExpectedHeld,
    int Quantity,int MinRating,int Reserve,int Limit)
{
    internal bool Matches(Ticket t) => t.Npc!=0 && t.Id==Id && t.Item==Item && t.Currency==Currency &&
        t.Shop==Shop && t.TurnIn==TurnIn && t.Npc==Npc && t.ExpectedHeld==ExpectedHeld && t.Quantity==Quantity &&
        t.MinRating==MinRating && t.Reserve==Reserve && t.Limit==Limit;
}

internal static class DeliveryPlan
{
    internal static bool Enabled(Order o, Formula recipe,FarmProfile? farm,bool automatic) =>
        recipe.Collectable && (farm?.AutoDeliver ?? (automatic && !o.KeepCollectables && !o.Maintain));
    internal static Guid List(Order o,FarmProfile? f) => f==null ? o.SpendList : f.AutoSpend ? f.List : Guid.Empty;
    internal static int Reserve(Journal j,Order o,FarmProfile? f) =>
        Math.Min(139,Math.Max(1,Math.Max(j.Reserve,f?.Free??0))+(List(o,f)!=Guid.Empty?1:0));
    internal static long Outstanding(Order o) => (long)o.Cycles*o.Quantity+o.Done-o.Sent;
    internal static int Remaining(Order o,FarmProfile? farm) =>
        (int)Math.Max(0,Math.Min(o.Quantity-o.Done,farm is {MaxItems:>0} ?
            (long)farm.MaxItems-o.Sent-Outstanding(o):int.MaxValue));
    internal static bool Due(Order o, int free, int reserve,int yield) =>
        o.Delivering || o.Done>=o.Quantity || Outstanding(o)>0 && free-reserve<yield;
    internal static bool Triggered(Trigger when, int funds,int cap,int threshold,bool risk,bool batch,bool end) =>
        when switch
        {
            Trigger.AvoidCap=>risk,
            Trigger.AtThreshold=>risk || (long)funds*100>=(long)cap*threshold,
            Trigger.Affordable=>true,
            Trigger.AfterBatch=>batch,
            Trigger.End=>end,
            _=>false
        };
    internal static int Payout(Offer a,int rating) =>
        rating<a.Low?0:a.High>0 && rating>=a.High?a.Third:a.Mid>0 && rating>=a.Mid?a.Second:a.First;
    internal static bool WouldOverflow(int funds,int cap,int amount) =>
        funds<0 || cap<=0 || amount<=0 || (long)funds+amount>cap;

    internal static bool EligibleCopies(Offer row,Stock stock,Order order,int tier,out int payout)
    {
        payout=0;
        int count=stock.Count(row.Item);
        if (count!=Outstanding(order) || count<1 || !stock.Tiers.TryGetValue(row.Item,out var ratings) || ratings.Count!=count)
            return false;
        foreach (int rating in ratings)
        {
            int reward=Payout(row,rating);
            if (rating<tier || reward<=0) return false;
            payout=Math.Max(payout,reward);
        }
        return true;
    }
}

internal sealed partial class Feature
{
    private bool deliveryEnabled,waitingForScrips;
    private int deliveryTier,deliveryFunds,deliveryCap;
    private Offer? appraisal;
    private long deliveryNext,deliveryBalanceAt,deliveryLoadUntil,closingUntil;
    private int idleBalance=-1;

    private void ResetDelivery()
    {
        deliveryEnabled=waitingForScrips=false;
        deliveryTier=deliveryFunds=deliveryCap=0;
        deliveryNext=deliveryBalanceAt=deliveryLoadUntil=closingUntil=0;
        idleBalance=-1;
        appraisal=null;
    }

    // Exchange calls back before selection, dispatch and any scoped confirmation.
    // Reloaded tickets are for receipt reconciliation only.
    private bool ApproveExchange(string payload)
    {
        if(!running || !deliveryEnabled || !Live || saveFailed || framework?.IsInFrameworkUpdateThread!=true ||
            client!.IsPvP || client.TerritoryType!=MorDhona || Unsafe || condition![ConditionFlag.InCombat] ||
            Window("ContentsFinderConfirm") || Window("SelectIconString") || Window("SelectYesno") ||
            objects?.LocalPlayer is not {IsDead:false} || payload is not {Length:>0 and <1024} ||
            Book is not {} j || j.Pending is not {} t || j.Orders.FirstOrDefault() is not {} o ||
            o.Id!=t.Order || session?.Order!=o.Id || !o.Delivering || appraisal?.Currency!=t.Currency) return false;
        try
        {
            if(JsonConvert.DeserializeObject<Approval>(payload)?.Matches(t)!=true)return false;
            if(t.TurnIn)return t.Npc==AppraiserNpc && AtAppraiser && t.Shop==AppraiserShop &&
                t.Item==appraisal.Item && t.Quantity==1 && t.ExpectedHeld==DeliveryPlan.Outstanding(o) &&
                t.MinRating==deliveryTier && t.Limit==0;
            var list=DeliveryPlan.List(o,j.Farms.Find(x=>x.Id==o.Farm));
            return t.Npc==ScripNpc && AtScripShop && list!=Guid.Empty &&
                j.Lists.Find(l=>l.Id==list)?.Items.Find(w=>w.Id==t.Wish) is {Enabled:true,AutoBuy:true} w &&
                w.Item==t.Item && w.Shop==t.Shop && w.Currency==t.Currency && w.Reserve==t.Reserve &&
                w.Yield==1 && w.Next(t.ExpectedHeld,deliveryFunds)==t.Quantity &&
                (long)w.Cost*t.Quantity==t.Limit;
        }
        catch { return false; }
    }

    private bool LoadDelivery(Formula r,FarmProfile? farm,long now)
    {
        if(appraisal!=null)return true;
        if(deliveryLoadUntil==0) deliveryLoadUntil=now+30000;
        var reply=Exchange(new { Op="deliveryInfo",r.Item });
        if(reply?.Status=="Loading" && now<deliveryLoadUntil)
        { Status("Waiting for Exchange to load appraisal data.");deliveryNext=now+1000;lease.Release();return false; }
        if(reply is not {Status:"Completed",Rows:[var row],Npc:AppraiserNpc,Cap:>0,Balance:>=0}
            || row.Item!=r.Item || row.Currency!=reply.Currency || row.Shop!=AppraiserShop || row.Low<=0
            || farm!=null && (farm.Shop!=row.Shop || farm.Currency!=row.Currency))
        { Stop("No verified appraisal. Update Exchange or select Keep in bags.");return false; }
        appraisal=row;
        deliveryTier=Math.Max(row.Low,farm?.Tier??0);
        deliveryCap=reply.Cap.Value;deliveryFunds=reply.Balance.Value;
        deliveryBalanceAt=now+1000;
        return true;
    }

    private unsafe bool CloseCounter(long now)
    {
        if(!Window("CollectablesShop") && !Window("InclusionShop"))
        {
            if(closingUntil!=0 && !CounterCleared(now))return false;
            closingUntil=0;
            return true;
        }
        if(closingUntil!=0)
        {
            if(now>closingUntil) Stop("Close the vendor window and resume.");
            return false;
        }
        if(Window("SelectYesno") || Window("ShopExchangeItemDialog") || Window("InputNumeric") || Window("ShopExchangeCurrencyDialog"))
        { Stop("Check the open confirmation before continuing.");return false; }
        string? name=AtAppraiser?"CollectablesShop":AtScripShop?"InclusionShop":null;
        if(name==null) { Stop("Unexpected shop. Close it and resume.");return false; }
        var addon=gui!.GetAddonByName<AtkUnitBase>(name);
        if(addon!=null && addon->IsReady && addon->IsVisible)
        {
            LeavingCounter(name=="InclusionShop");
            closingUntil=now+7000;deliveryNext=now+650;
            ushort id=addon->Id;
            if(name=="CollectablesShop")
            {
                AtkValue cancel=new(){Type=AtkValueType.Int,Int=-1};
                addon->FireCallback(1,&cancel,true);
                addon=gui.GetAddonByName<AtkUnitBase>(name);
            }
            if(addon!=null && addon->Id==id && addon->IsReady && addon->IsVisible) addon->Close(true);
            Status("Leaving the counter");
        }
        return false;
    }

    private bool OpenCounter(long now,bool buying)
    {
        if(buying?AtScripShop:AtAppraiser)return true;
        if(!CloseCounter(now)) return false;
        if(condition![ConditionFlag.Occupied] || condition[ConditionFlag.OccupiedInEvent] ||
            condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.Casting] ||
            Window("Talk") || Window("Gathering") || Window("SelectString") || Window("SelectYesno"))
        { Status("Finish the current interaction before travel.");return false; }
        BeginAppraiserTrip(now,buying);
        return false;
    }

    private bool SpendAtCounter(Journal j,Order o,Shopping list,FarmProfile? farm,long now,bool risk,bool batch,bool end)
    {
        foreach(var w in list.Items)
        {
            if(!w.Enabled || !w.AutoBuy || w.Currency!=appraisal!.Currency || w.Territory!=MorDhona || w.Yield!=1 ||
                !DeliveryPlan.Triggered(w.When,deliveryFunds,deliveryCap,farm?.Threshold??90,risk,batch,end))continue;
            int held=stock.Count(w.Item);
            int count=w.Next(held,deliveryFunds);
            if(count<1)continue;
            if(!OpenCounter(now,true))return true;
            var quote=Exchange(new { Op="search", w.Item,w.Shop,w.Currency,w.Territory,RestockOnly=true });
            if(quote is not {Status:"Completed",Rows:[var row]} || !row.AutoBuy || row.Item!=w.Item ||
                row.Currency!=w.Currency || row.Cost!=w.Cost || row.Shop!=w.Shop || row.Territory!=MorDhona ||
                row.Held!=held || row.Balance!=deliveryFunds || row.Yield!=1 || row.Owned==true)
            { Stop("Reward, price or wallet changed. Review your shopping list.");return true; }
            var t=new Ticket(Guid.NewGuid(),w.Id,o.Id,w.Item,w.Currency,count,checked(count*w.Cost),false,w.Shop,
                ScripNpc,held,0,w.Reserve);
            Submit(j,t,new {Op="restock",t.Id,t.Item,t.Shop,t.Currency,t.Quantity,t.Limit,t.Reserve,t.Npc,t.ExpectedHeld});
            return true;
        }
        return false;
    }

    // Keep the trip latched until the entire outstanding batch is verified. A single
    // released inventory slot must never send us back to the inn prematurely.
    private bool DeliveryStep(Journal j,Order o,Formula r,FarmProfile? farm,long now)
    {
        if(now<deliveryNext)return true;
        if(!Loaded("SentinelExchange")) { Stop("Load Sentinel Exchange to continue hand-ins.");return true; }
        if(!LoadDelivery(r,farm,now))return true;
        var row=appraisal!;
        if(DeliveryPlan.Outstanding(o)!=stock.Count(r.Item))
        { Stop("Collectable count differs from this order. Check existing copies and receipts.");return true; }
        Guid id=DeliveryPlan.List(o,farm);
        var list=id==Guid.Empty?null:j.Lists.Find(x=>x.Id==id);
        if(id!=Guid.Empty && list==null){ Stop("Selected scrip shopping list missing.");return true; }
        bool purchased=list!=null && list.Items.Any(w=>w.AutoBuy&&w.Enabled&&w.Currency==row.Currency) &&
            list.Items.Where(w=>w.AutoBuy&&w.Enabled&&w.Currency==row.Currency).All(w=>w.Remaining(stock.Count(w.Item))==0);
        bool ended=farm?.Done(o,Clock(),false,purchased)==true;
        bool batch=o.Done>=o.Quantity;
        int reserve=DeliveryPlan.Reserve(j,o,farm);
        if(!DeliveryPlan.Due(o,stock.Slots,reserve,r.Yield) && !ended && DeliveryPlan.Remaining(o,farm)>0)
        {
            if(stock.Slots-reserve<r.Yield && (r.Gathered || plan.Steps.FirstOrDefault()?.Final==true))
            { Stop("No room to produce the first collectable. Free bag slots and resume.");return true; }
            return false;
        }
        if(!o.Delivering)
        {
            o.Delivering=true;
            deliveryBalanceAt=0; progressAt=now;
            if(!Persist())return true;
        }
        if(ended && DeliveryPlan.Outstanding(o)>0)
        {
            if(!CloseCounter(now))return true;
            Stop("Profile limit reached. Review remaining collectables.");return true;
        }
        if(now>=deliveryBalanceAt)
        {
            var balance=Exchange(new { Op="balance",row.Currency });
            if(balance is not {Status:"Completed",Balance:>=0,Cap:>0} || balance.Currency!=row.Currency)
            { Stop("Cannot verify scrip balance. Check Exchange.");return true; }
            deliveryFunds=balance.Balance.Value;deliveryCap=balance.Cap.Value;
            if(waitingForScrips && deliveryFunds!=idleBalance)capRisk=false;
            deliveryBalanceAt=now+(waitingForScrips?2500:1200);
        }
        bool outstanding=DeliveryPlan.Outstanding(o)>0;
        int reward=0;
        if(outstanding && !DeliveryPlan.EligibleCopies(row,stock,o,deliveryTier,out reward))
        { Stop("One or more copies do not meet the required rating. Check bags.");return true; }
        bool lastBatch=batch && (farm==null || farm.Cycles>0 && o.Cycles+1>=farm.Cycles);
        bool risk=outstanding ? capRisk || DeliveryPlan.WouldOverflow(deliveryFunds,deliveryCap,reward)
            : !ended && !lastBatch && DeliveryPlan.WouldOverflow(deliveryFunds,deliveryCap,DeliveryPlan.Payout(row,deliveryTier));
        if(waitingForScrips && (Window("InclusionShop") || Window("ShopExchangeItemDialog") ||
            Window("SelectYesno") || Window("CollectablesShop") || condition![ConditionFlag.Occupied] ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent]))
        { Status("Close the shop to resume hand-ins.");lease.Release();deliveryNext=now+900;return true; }
        if(list!=null && !ended && SpendAtCounter(j,o,list,farm,now,risk,!outstanding&&batch,!outstanding&&lastBatch))
            return true;
        if(risk)
        {
            if(!waitingForScrips && !CloseCounter(now))return true;
            waitingForScrips=true;idleBalance=deliveryFunds;
            lease.Release();
            deliveryNext=deliveryBalanceAt;
            Status($"Scrip limit · {deliveryFunds:N0} / {deliveryCap:N0}. Spend scrips and close the shop to continue.");
            return true;
        }
        if(waitingForScrips)
        {
            waitingForScrips=false;progressAt=now;
        }
        if(outstanding)
        {
            if(!OpenCounter(now,false))return true;
            var ticket=new Ticket(Guid.NewGuid(),Guid.Empty,o.Id,r.Item,row.Currency,1,0,true,
                row.Shop,AppraiserNpc,stock.Count(r.Item),deliveryTier);
            Submit(j,ticket,new { Op="deliver",ticket.Id,ticket.Item,ticket.Shop,ticket.Currency,ticket.Quantity,
                ticket.Npc,ticket.ExpectedHeld,ticket.MinRating });
            return true;
        }
        if(!CloseCounter(now))return true;
        o.Delivering=false;progressAt=now;dirty=true;
        if(batch && farm!=null) { o.Cycles++;o.Done=0; }
        if(batch && farm==null || ended || farm?.Done(o,Clock(),false,purchased)==true)
        {
            FinishOrder(j,o,$"Complete · {o.Sent:N0} turned in · {o.Earned:N0} scrips earned");
            return true;
        }
        Status(r.Gathered?"Hand-ins verified. Resuming gathering.":"Hand-ins verified. Returning to production.");
        Persist();
        return true;
    }
}
