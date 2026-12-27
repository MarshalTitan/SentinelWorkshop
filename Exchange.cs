using Newtonsoft.Json;

namespace SentinelWorkshop;

public sealed partial class Journal
{
    public List<FarmProfile> Farms = [];
    [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)]
    public List<Shopping> Lists = [new()];
    public Ticket? Pending;
    public long GilLimit;
    public long GilSpent;
    public bool BuyMaterials;
    public string LastReceipt = "";
}
public sealed class FarmProfile
{
    public Guid Id = Guid.NewGuid(), List;
    public string Name = "New scrip run";
    public uint Recipe, Currency, Shop;
    public int Batch = 5, Free = 5, Tier, Inn, Threshold = 90, Cycles = 1, MaxEarned, Minutes, MaxItems;
    public bool StopAtCap = true, StopWhenPurchased;
    public bool AutoDeliver, AutoSpend;
    internal bool Done(Order o, DateTimeOffset now, bool atCap, bool bought) =>
        (StopAtCap && atCap) || (StopWhenPurchased && bought) || (Cycles > 0 && o.Cycles >= Cycles) ||
        (MaxEarned > 0 && o.Earned >= MaxEarned) || (MaxItems > 0 && o.Sent >= MaxItems) ||
        (Minutes > 0 && o.Began != null && (now - o.Began.Value).TotalMinutes >= Minutes);
}
public sealed class Shopping
{
    public Guid Id = Guid.NewGuid();
    public string Name = "Workshop";
    public List<Wish> Items = [];
}
public enum Trigger { AtThreshold, AvoidCap, AfterBatch, Affordable, End, Material }
public sealed class Wish
{
    public Guid Id = Guid.NewGuid();
    public string Name = "", Vendor = "";
    public uint Item, Shop, Currency, Territory;
    public int Cost, Yield = 1, Quantity = 1, Spent, Purchased, Reserve, Limit;
    public bool Enabled, Partial, Maintain, SkipOwned = true;
    public bool AutoBuy;
    public Trigger When;
    public int Remaining(int held) => Math.Max(0,Quantity-(Maintain?held:Purchased));
    public int Next(int held, int balance, int missing = int.MaxValue, bool? owned = null)
    {
        if (!Enabled || SkipOwned && owned == true || Cost <= 0 || Yield <= 0 || Yield > 9999 || Reserve < 0 ||
            Limit <= 0 || Spent < 0 || Purchased < 0 || Quantity < 1 || Quantity > 999999) return 0;
        var qty = Math.Min(missing, Remaining(held));
        var funds = Math.Min((long)Limit - Spent, (long)balance - Reserve);
        int units = (int)Math.Min(99, Math.Max(0,Math.Min(funds/Cost,qty/Yield)));
        return Partial || units*Yield == qty ? units*Yield : 0;
    }
}
public sealed record Ticket(Guid Id, Guid Wish, Guid Order, uint Item, uint Currency, int Quantity, int Limit, bool TurnIn, uint Shop=0,
    uint Npc=0,int ExpectedHeld=0,int MinRating=0,int Reserve=0,
    bool Ingredient=false,int ExpectedGil=0,int Price=0,int Yield=1);
internal sealed record Offer(uint Item, string Name, uint Shop, string Vendor, uint Currency, int Cost, int Yield,
    int Held, bool? Owned, int? Balance, int? Cap, uint Territory, int Low=0, int Mid=0, int High=0, int First=0, int Second=0, int Third=0,bool AutoBuy=false,
    uint Npc=0,float X=0,float Y=0,float Z=0,uint Teleport=0,string Travel="");
internal sealed record Reply(string Status, string Message, Guid Id, int? Balance, int? Cap, int Quantity, int Spent,
    int Earned, Offer[]? Rows, int Total, bool Review, uint Item=0, uint Currency=0, bool TurnIn=false, uint Shop=0, bool Workshop=false,
    uint Npc=0,int ExpectedHeld=0,int MinRating=0,int Reserve=0,int Limit=0,
    bool Material=false,bool Issued=false,int Requested=0,int Before=0,int Funds=0);
internal static class Reconcile
{
    internal static bool MaterialReceipt(Ticket t,Reply r) =>
        t.Ingredient && r.Material && r.Workshop && !r.TurnIn && r.Id==t.Id && r.Requested==t.Quantity &&
        r.Item==t.Item && r.Shop==t.Shop && r.Npc==t.Npc && r.Currency==t.Currency &&
        r.ExpectedHeld==t.ExpectedHeld && r.Reserve==t.Reserve && r.Limit==t.Limit && r.MinRating==0;
    internal static bool ConfirmedNoDebit(Ticket t,Reply r,int held,long gil) =>
        MaterialReceipt(t,r) && r.Status is "Failed" or "Cancelled" or "VendorUnavailable" or "InventoryFull" or "InsufficientCurrency" &&
        !r.Review && !r.Issued && r.Quantity==0 && r.Spent==0 && r.Earned==0 && held==t.ExpectedHeld && gil==t.ExpectedGil;

    public static bool Apply(Journal j, Reply r, Session? s)
    {
        if (j.Pending is not { } ticket || ticket.Id != r.Id || !r.Workshop || ticket.Item!=r.Item || ticket.Currency!=r.Currency || ticket.TurnIn!=r.TurnIn || ticket.Shop!=r.Shop || r.Review || r.Status != "Completed" || r.Quantity <= 0 || r.Quantity != ticket.Quantity) return false;
        var order = j.Orders.Find(x => x.Id == ticket.Order);
        if (ticket.Npc!=0 && (order==null || r.Npc!=ticket.Npc || r.ExpectedHeld!=ticket.ExpectedHeld ||
            r.MinRating!=ticket.MinRating || r.Limit!=ticket.Limit || r.Reserve!=ticket.Reserve)) return false;
        if (ticket.TurnIn)
        {
            if (order == null || order.Done < 1 || order.Sent >= order.Cycles*(long)order.Quantity+order.Done || r.Quantity != 1 || r.Earned <= 0 || r.Spent != 0) return false;
            order.Earned += r.Earned;
            order.Sent++;
            if (s != null) s.Earned += r.Earned;
        }
        else
        {
            if(ticket.Ingredient)
            {
                if(!MaterialReceipt(ticket,r) || !r.Issued || r.Before!=ticket.ExpectedHeld || r.Funds!=ticket.ExpectedGil ||
                    r.Balance!=ticket.ExpectedGil-ticket.Limit || order==null || ticket.Npc==0 || ticket.Currency!=1 || ticket.Wish!=Guid.Empty ||
                    ticket.Price<=0 || ticket.Yield<=0 || ticket.Quantity%ticket.Yield!=0 ||
                    ticket.Limit!=(long)ticket.Quantity/ticket.Yield*ticket.Price ||
                    r.Spent!=ticket.Limit || r.Earned!=0 || ticket.ExpectedGil-r.Spent<ticket.Reserve)return false;
                j.Vendors.Debit(j,order,r.Spent,false);
            }
            else
            {
            var w = j.Lists.SelectMany(x=>x.Items).FirstOrDefault(x=>x.Id == ticket.Wish);
            if (w == null || w.Currency != ticket.Currency || w.Item != ticket.Item || r.Spent != ticket.Limit ||
                r.Earned != 0 || r.Spent <= 0 || r.Spent > w.Limit-w.Spent) return false;
            w.Purchased = (int)Math.Min(int.MaxValue,(long)w.Purchased+r.Quantity);
            w.Spent += r.Spent;
            }
            if (ticket.Currency == 1)
            {
                if(!ticket.Ingredient)j.GilSpent += r.Spent;
                if(j.Leves is {Attached:true} batch && order?.Batch==batch.Request.Id)
                {
                    // The matching receipt can arrive after logout or pause, or
                    // after the inventory observer already saw this exact debit.
                    int floor=batch.PurchaseFloor>0 ? batch.PurchaseFloor : Math.Max(batch.Charged,r.Spent);
                    batch.Spent=Math.Max(batch.Spent,floor);
                    batch.PurchaseFloor=0;
                    batch.LastGil=null;
                }
            }
            if (s != null)
            {
                s.Purchases += r.Quantity;
                if (ticket.Currency == 1) s.Gil += r.Spent; else s.Spent += r.Spent;
            }
        }
        j.Pending = null;
        j.LastReceipt = ticket.TurnIn ? $"Verified turn-in · +{r.Earned} currency" : $"Bought {r.Quantity} · {r.Spent:N0} spent";
        return true;
    }
}

internal sealed partial class Feature
{
    private long marketAt;
    private string marketMessage = "";
    private bool capRisk;
    private Reply? Exchange(object request)
    {
        try
        {
            var gate = pi?.GetIpcSubscriber<string,string>(SentinelCore.Ipc.Production.VendorOrder);
            if (gate?.HasFunction != true) return null;
            var response = gate.InvokeFunc(JsonConvert.SerializeObject(request));
            return response.Length is > 1 and < 200000 ? JsonConvert.DeserializeObject<Reply>(response) : null;
        }
        catch { return null; }
    }
    private bool Persist()
    {
        SaveSoon(); Flush();
        if (!saveFailed) return true;
        Stop("Could not save. Verify the last action before restarting.");
        return false;
    }
    private bool Buy(Journal j, Wish w, int missing = int.MaxValue, Order? order = null, RestockRule? rule=null)
    {
        if (j.Pending != null || !Live || (running && order == null)) return false;
        var info = Exchange(new { Op="balance", w.Currency });
        if (info?.Balance is not int balance || info.Status != "Completed")
        { marketMessage = "No verified balance. Open Exchange."; return false; }
        var offers = Exchange(new { Op="search", w.Item, w.Currency, w.Shop, w.Territory });
        if (offers?.Rows is not [var offer] || offer.Item!=w.Item || offer.Shop!=w.Shop || offer.Currency!=w.Currency ||
            offer.Cost!=w.Cost || offer.Yield!=w.Yield || offer.Held<0 || offer.Territory!=w.Territory)
        { marketMessage = "Offer changed or unavailable. Choose a verified vendor again."; return false; }
        int qty = w.Next(offer.Held,balance,missing,offer.Owned);
        if (qty <= 0) { marketMessage = "Check enable, quantity, limit, reserve and balance."; return false; }
        long cost = (long)(qty / w.Yield) * w.Cost;
        if(rule!=null && !rule.Approves(w,offer.Held,balance,qty,cost))
        { marketMessage = "Outside the restock target, spending limit or currency reserve.";return false; }
        if (cost > int.MaxValue || (w.Currency == 1 && cost > j.GilLimit-j.GilSpent))
        { marketMessage = "Increase the approved budget first."; return false; }
        var stack = data?.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(w.Item)?.StackSize ?? 1u;
        int room = (int)Math.Ceiling((double)qty / Math.Max(1,stack));
        if (!stock.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==order?.Farm)?.Free??0), room)) { marketMessage = "The purchase would use reserved inventory slots."; return false; }
        if (ActiveLeves is {} batch)
        {
            if(w.Currency!=1 || !batch.Request.Buy || !batch.CanSpend(cost,balance))
            { marketMessage="Leves requires an authorized gil offer within its remaining budget.";return false; }
            batch.PurchaseFloor=checked(batch.Spent+(int)cost);
            batch.Charged=checked(Math.Max(batch.Charged,batch.Spent)+(int)cost);
        }
        var t = new Ticket(Guid.NewGuid(),w.Id,order?.Id ?? Guid.Empty,w.Item,w.Currency,qty,(int)cost,false,w.Shop);
        Submit(j,t,new { Op="buy",t.Id,t.Item,t.Currency,t.Quantity,t.Limit,Reserve=Math.Max(Math.Max(w.Reserve,rule?.Reserve??0),ActiveLeves?.Request.MinGil??0),w.Shop,w.Territory });
        return true;
    }
    private void Submit(Journal j, Ticket t, object request)
    {
        if (j.Pending != null) return;
        lease.Release();
        j.Pending = t;
        if (!Persist()) return;
        Receive(j,Exchange(request));
        marketAt = Environment.TickCount64+1200;
    }
    private void Receive(Journal j, Reply? result)
    {
        if (j.Pending is not {} ticket) return;
        if (result == null || result.Id != ticket.Id)
        {
            marketMessage = "Awaiting matching Exchange receipt. Check the order in Exchange.";
            if (running) Stop(marketMessage,false);
            return;
        }
        marketMessage = result.Status+" · "+Clean(result.Message ?? "",144);
        if (result.Status is "Accepted" or "Traveling" or "Interacting" or "Purchasing" or "TurningIn")
        { Status(ticket.Npc!=0?(ticket.TurnIn?"Turning in":"Buying")+" · "+catalog.Name(ticket.Item):"Review in Exchange · " + marketMessage); return; }
        if(ticket.Ingredient && result.Status=="Completed")
        {
            // A receipt is necessary but insufficient. Independently verify the inventory
            // and wallet before advancing or consuming the purchased ingredients.
            if(ReadStock() is not {} bags || bags.Count(ticket.Item)!=(long)ticket.ExpectedHeld+ticket.Quantity ||
                Gil()!=(long)ticket.ExpectedGil-ticket.Limit)
            {
                if(running)Stop("Vendor receipt differs from current bags or wallet. Review before continuing.",false);
                return;
            }
        }
        if (Reconcile.Apply(j,result,session))
        {
            marketMessage = j.LastReceipt;
            if(ticket.Ingredient)
            {
                authorization=null;
                quoteCache.Remove(ticket.Item);
                vendorSettle=Environment.TickCount64+1200;
            }
            dirty = true; progressAt = Environment.TickCount64;
            if (ticket.Npc!=0) { deliveryNext=progressAt+600; deliveryBalanceAt=0; }
            capRisk = false;
            Status(marketMessage); Persist(); return;
        }
        if(ticket.Ingredient && (ReadStock() is not {} verified ||
            !Reconcile.ConfirmedNoDebit(ticket,result,verified.Count(ticket.Item),Gil())))
        { if(running) Stop("Exchange could not prove the transaction identity. Review in Shopping lists.",false);return; }
        if (RequiresReview(result))
        { if (running) Stop("Check the outstanding receipt in Shopping Lists.", false); return; }
        if (result.Status is not ("Failed" or "Cancelled" or "CurrencyCapped" or "InsufficientCurrency" or "VendorUnavailable" or "InventoryFull")) return;
        j.Pending = null;
        if(ticket.Ingredient)
        {
            authorization=null;
            if(ActiveLeves is {} b) b.PurchaseFloor=0;
        }
        if (result.Status == "CurrencyCapped" && ticket.TurnIn) { capRisk = true; deliveryBalanceAt=0; }
        else if (running) Stop(marketMessage,false);
        Persist();
    }
    internal static bool RequiresReview(Reply r) => r.Status == "Completed" || r.Review || r.Quantity != 0 ||
        r.Spent != 0 || r.Earned != 0 || r.Status == "Failed" && !r.Workshop;
    private void ReconcileManual(Journal j)
    {
        acknowledge=false;
        if (j.Pending is not {} t || running) return;
        var result=Exchange(new {Op="status",t.Id});
        if (result==null || result.Id!=t.Id || result.Status is not ("Cancelled" or "Failed"))
        { Tell("Resolve the outstanding request in Exchange first."); return; }
        if(t.Ingredient)
        {
            if(ReadStock() is not {} snapshot || !Reconcile.ConfirmedNoDebit(t,result,snapshot.Count(t.Item),Gil()))
            { Tell("No verified zero-change receipt. Pending vendor purchase retained.");return; }
            j.Vendors.Enabled=false;
        }
        if (j.Lists.SelectMany(x=>x.Items).FirstOrDefault(w=>w.Id==t.Wish) is {} line)
            line.Enabled=false;
        if (t.TurnIn && j.Orders.FirstOrDefault(x=>x.Id==t.Order) is {} order)
            j.Orders.Remove(order);
        j.Pending=null;
        marketMessage=t.Ingredient?"Automatic buying disabled. Review stock and limits.":t.TurnIn?"Uncertain order removed. Recount collectables before requeuing.":"Entry disabled. Check inventory and adjust quantities before resuming.";
        Changed(); Persist();
    }
    private void Poll(Journal j, long now, bool cancelOrder = false)
    {
        if (j.Pending is not { } pending || now < marketAt && !cancelOrder) return;
        if(running && !cancelOrder && pending.Ingredient && now>authorizationUntil)
        { Stop("Material authorization expired. Check the outstanding receipt.");return; }
        marketAt = now+1500;
        Receive(j, Exchange(new { Op=cancelOrder ? "cancel":"status",pending.Id }));
    }
    private bool FarmStep(Journal j, Order o, FarmProfile farm, Formula r, DateTimeOffset now)
    {
        var list = j.Lists.Find(x=>x.Id == farm.List);
        var purchased = ProductionRoute.RewardsPurchased(list,stock,null);
        bool batch = o.Done >= o.Quantity;
        bool turn = o.Sent < o.Cycles * (long)farm.Batch + o.Done && (batch || !stock.Space(Math.Max(j.Reserve,farm.Free)));
        if (!turn && !batch && !farm.Done(o,now,false,purchased)) return false;
        var bal = Exchange(new { Op = "balance",farm.Currency });
        if (bal?.Balance is not int funds || bal.Cap is not >0 || bal.Status != "Completed")
        { Stop("Scrip balance or cap unavailable. Check Exchange."); return true; }
        bool atCap = funds >= bal.Cap;
        bool done = farm.Done(o,now,atCap,purchased);
        if (atCap && farm.StopAtCap) { FinishOrder(j,o,"Currency cap reached"); return true; }
        if (list != null)
            foreach (var w in list.Items.Where(w=>w.Currency==farm.Currency && w.Enabled))
            {
                bool triggered = w.When switch
                {
                    Trigger.AvoidCap => capRisk || atCap,
                    Trigger.AfterBatch => batch && !turn,
                    Trigger.Affordable => true,
                    Trigger.AtThreshold => (long)funds*100 >= (long)bal.Cap * farm.Threshold,
                    Trigger.End => done || batch && !turn && farm.Cycles>0 && (o.Cycles+1)>=farm.Cycles,
                    _ => false
                };
                if (triggered && Buy(j,w,order:o)) return true;
            }
        if (done) { FinishOrder(j,o,"Scrip objective reached"); return true; }
        if (turn)
        {
            if (capRisk || atCap) { Stop("Scrip cap risk. Spend currency or authorize an eligible shopping entry."); return true; }
            if (!stock.Ratings.ContainsKey(r.Item)) { Stop("No matching collectable. Check your inventory and Exchange history."); return true; }
            var t = new Ticket(Guid.NewGuid(),Guid.Empty,o.Id,r.Item,farm.Currency,1,0,true,farm.Shop);
            Submit(j,t,new { Op="turnin", t.Id, t.Item, t.Currency, t.Quantity, farm.Shop, MinRating=farm.Tier });
            return true;
        }
        if (batch)
        {
            o.Cycles++; o.Done=0;
            if (farm.Done(o,now,false,purchased)) FinishOrder(j,o,"Production cycles complete");
            else { Status("Batch submitted. Reviewing materials."); Changed(); Persist(); }
            return true;
        }
        return false;
    }
}
