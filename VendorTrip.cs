using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Newtonsoft.Json;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private sealed class VendorTrip(Offer row,uint origin,long now)
    {
        internal readonly Offer Seller=row;
        internal readonly uint Origin=origin;
        internal readonly Vector3 Destination=new(row.X,row.Y,row.Z);
        internal long Next=now,Until=now+180000;
        internal bool TeleportSent,MountTried,Flying;
        internal TravelAck Await;
        internal int Paths,LandAttempts;
        internal Vector3? End;
        internal CancellationTokenSource? Query;
        internal Task<List<Vector3>>? Path;
    }
    private VendorTrip? vendorTrip;
    private Offer? authorization;
    private long vendorSettle;

    private IGameObject? Actor(Offer r)=>client?.TerritoryType==r.Territory && objects?.LocalPlayer is {} me ?
        objects.FirstOrDefault(n=>n.ObjectKind==ObjectKind.EventNpc && n.BaseId==r.Npc && n.Address!=0 &&
            Vector3.Distance(n.Position,new(r.X,r.Y,r.Z))<=4 && Vector3.Distance(me.Position,n.Position)<=3.0f):null;
    private bool InRange(Offer r)=>Actor(r) is {IsTargetable:true};

    private void CancelVendorTrip()
    {
        if(vendorTrip is not {} trip)return;
        vendorTrip=null;
        trip.Query?.Cancel();trip.Query?.Dispose();
        if(nav.Owns && OwnNativePath(trip.End,nav.Waypoints))nav.Stop();
        YieldTravel();
    }

    private void BeginVendor(Journal j,Order o,Offer row,long now)
    {
        if(!CurrentBags || j.Pending!=null || !lease.IsHeld || !Live || vendorTrip!=null)return;
        if(Window("Shop") || Window("SelectYesno") || Window("Talk") || Window("SelectString") ||
            Window("SelectIconString") || Window("InputNumeric") || Window("ContentsFinderConfirm"))
        { Stop("Finish the open interaction before buying materials.");return; }
        if(!stock.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==o.Farm)?.Free??0)))
        { Stop("Inventory reserve reached before vendor travel.",fault:Fault.Capacity);return; }
        if(InRange(row) && !condition![Mounted])
        {
            YieldTravel();
            SubmitMaterial(j,o,row);
            return;
        }
        if(!j.Vendors.Travel || !nav.Compatible || !ReserveTravel("Material vendor"))
        { if(running)Stop("Enable vendor travel and MappingTheRealm, or approach the seller.");return; }
        vendorTrip=new(row,client!.TerritoryType,now);
        Status($"Workshop · {row.Vendor} · {row.Travel} · {catalog.Name(row.Item)}");
    }

    private void RefuseVendor(Offer seller,string reason)
    {
        CancelVendorTrip();
        refused.Add((seller.Item,seller.Npc,seller.Shop));
        dirty=true;
        supplyReason=reason;
        if(refused.Count>=3 || condition![InFlight] || condition[Mounted])Stop(reason);
        else { Status(reason+" Recalculating permitted sources.");vendorSettle=Environment.TickCount64+1000; }
    }

    private unsafe void CheckVendor(Journal j,Order o,long now)
    {
        if(vendorTrip is not {} t || !TravelReady(ref t.Await,t.Next,now,t.Seller.Territory))return;
        t.Next=0;
        var r=t.Seller;
        if(!lease.IsHeld || !travelHeld || !Loaded("SentinelExchange") || !nav.Compatible ||
            !j.Vendors.Allows(j,o,r.Item) || !j.Vendors.Travel || !Live ||
            condition![InCombat] || condition[Crafting] || condition[Gathering] || Window("SelectYesno") ||
            Window("Shop") || Window("ContentsFinderConfirm") || Window("SelectIconString") || Window("SelectString"))
        { Stop("Vendor travel interrupted. Check access, prompts and movement ownership.");return; }
        if(now>t.Until)
        { Stop("Vendor travel timed out. Review the destination before restarting.");return; }
        if(!plan.Needs.TryGetValue(r.Item,out var need) || need.Short<=0)
        { CancelVendorTrip();dirty=true;return; }
        if(objects?.LocalPlayer is not {} me || !me.IsTargetable || me.IsCasting || condition[Casting] || condition[Occupied] ||
            condition[Mounting] || condition[Mounting71] || condition[MountOrOrnamentTransition] ||
            condition[OccupiedInEvent] || condition[OccupiedInQuestEvent])return;
        if(nav.Busy && !nav.Owns || nav.Owns && !OwnNativePath(t.End,nav.Waypoints))
        { Stop("Vendor path no longer belongs to Workshop.");return; }
        if(WaitForDetour(t.End.HasValue,r.Vendor))return;
        var am=ActionManager.Instance();
        if(am==null || am->AnimationLock>0)return;
        if(client!.TerritoryType!=r.Territory)
        {
            if(client.TerritoryType!=t.Origin){Stop("Unexpected vendor destination. Check the route.");return;}
            if(t.TeleportSent)return;
            if(r.Teleport==0 || !Loaded("Lifestream") || Gate<bool>("Lifestream.IsBusy") ||
                nav.Busy || condition[InFlight] || am->GetActionStatus(ActionType.Action,5)!=0)
            { Stop("Vendor teleport unavailable. Check Lifestream and attunement.");return; }
            faresUntil=0;ReadFares(now);
            int qty=j.Vendors.Quantity(j,o,r,need.Short,Gil());
            if(qty==0 || !fares.TryGetValue(r.Teleport,out int fare) ||
                !j.Vendors.CanPayFare(j,o,fare,Gil()) ||
                (long)qty/r.Yield*r.Cost+fare>j.Vendors.Remaining(j,o,Gil()) ||
                ActiveLeves?.CanSpend((long)qty/r.Yield*r.Cost+fare,Gil())==false)
            { RefuseVendor(r,"Teleport and purchase exceed the remaining budget.");return; }
            t.TeleportSent=true;
            // A dispatched teleport may outlive this plugin. Reserve its maximum
            // fare durably and do not refund an uncertain or ticket-paid journey.
            if(!ApproveTravel(r.Teleport))return;
            if(!pi!.GetIpcSubscriber<uint,byte,bool>("Lifestream.Teleport").InvokeFunc(r.Teleport,0))
            { Stop("Lifestream declined the vendor teleport. Check the reserved fare.");return; }
            t.Await=TravelAck.Teleport;t.Next=now+1200;
            Status($"Teleporting · {r.Travel} · {r.Vendor}");
            return;
        }
        if(Loaded("Lifestream") && Gate<bool>("Lifestream.IsBusy"))return;
        float distance=Vector3.Distance(me.Position,t.Destination);
        if(InRange(r))
        {
            if(nav.Owns){nav.Stop();t.Next=NextApproach(now,450);return;}
            if(condition[Mounted])
            {
                if(t.LandAttempts>=3){Stop("Land near the vendor and resume.");return;}
                if(am->GetActionStatus(ActionType.Mount,0)==0)
                { t.LandAttempts++;if(am->UseAction(ActionType.Mount,0))t.Await=TravelAck.Dismount;t.Next=now+1500; }
                return;
            }
            if(condition[InFlight] || condition[Jumping] || condition[Jumping61])return;
            CancelVendorTrip();
            if(nav.Busy || nav.Owns){Stop("Movement still active. No purchase requested.");return;}
            SubmitMaterial(j,o,r);
            return;
        }
        if(nav.Owns)return;
        if(distance<3f){Status("Waiting for the verified vendor · "+r.Vendor);return;}
        if(!nav.IsReady){Status(nav.Status+" · "+r.Vendor);t.Next=now+700;return;}
        if(t.Path==null)
        {
            if(!condition[Mounted] && !t.MountTried && ShouldMountForTrip(distance))
            {
                t.MountTried=true;
                if(TryWorkshopMount())
                { t.Await=TravelAck.Mount;t.Next=now+2400;return; }
            }
            if(++t.Paths>2){RefuseVendor(r,"No safe path to "+r.Vendor+".");return;}
            var state=PlayerState.Instance();
            t.Flying=FlyToNode(condition[InFlight],condition[Mounted],state!=null && state->CanFly && UseWorkshopFlight,
                nav.CanFly,distance,nav.CanFly && distance>45 ? nav.Landable(t.Destination) : null);
            t.Query=new(TimeSpan.FromSeconds(18));
            t.Path=nav.Calculate(me.Position,t.Destination,t.Flying,t.Query.Token,1.8f);
            Status($"Approaching {r.Vendor} · {distance:0} y");
            return;
        }
        if(!t.Path.IsCompleted)return;
        var path=t.Path;
        t.Path=null;t.Query?.Dispose();t.Query=null;
        if(!path.IsCompletedSuccessfully || !NativePathSafe(me.Position,t.Destination,path.Result))
        { t.Next=now+1000;return; }
        t.End=path.Result[^1];
        if(!nav.FollowRecoverable(path.Result,t.Flying,allowFlight:UseWorkshopFlight,
                validateDetour:(start,detour)=>NativePathSafe(start,t.Destination,detour)))
        {RefuseVendor(r,"Vendor route rejected. "+nav.Status);return;}
        t.Next=now+500;
    }

    private void SubmitMaterial(Journal j,Order o,Offer r)
    {
        if(!running || !Live || !lease.IsHeld || j.Pending!=null || travelHeld || vendorTrip!=null ||
            !InRange(r) || nav.Busy || nav.Owns || !Loaded("SentinelExchange") || ReadStock() is not {} bags)
        { Stop("Vendor arrival unconfirmed. No purchase submitted.");return; }
        stock=bags;
        plan=SupplyPlan(j);
        if(plan.Error!="" || !plan.Needs.TryGetValue(r.Item,out var n) || n.Short<=0 || n.Route!=Route.Exchange)
        { dirty=true;Status("Materials changed. Recalculating before shopping.");return; }
        var rows=Quotes(r.Item,true).Where(x=>VendorRoute.Matches(r,x)).ToArray();
        long gil=Gil();
        if(rows is not [var live] || live.Held!=bags.Count(r.Item) || live.Balance!=gil || gil>int.MaxValue)
        { RefuseVendor(r,"Vendor, price or inventory changed.");return; }
        int qty=j.Vendors.Quantity(j,o,live,n.Short,gil);
        int slots=(int)Math.Ceiling((double)qty/Stack(r.Item));
        if(qty==0 || !bags.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==o.Farm)?.Free??0),slots))
        { RefuseVendor(r,"Insufficient budget or inventory capacity.");return; }
        int cost=checked(qty/r.Yield*r.Cost);
        if(ActiveLeves is {} b)
        {
            if(!b.Request.Buy || !b.CanSpend(cost,gil)){Stop("Leves spending limit reached.");return;}
            b.PurchaseFloor=checked(b.Spent+cost);
            b.Charged=checked(Math.Max(b.Charged,b.Spent)+cost);
        }
        authorization=live;
        authorizedBags=new(bags.Bags);
        var t=new Ticket(Guid.NewGuid(),Guid.Empty,o.Id,r.Item,1,qty,cost,false,r.Shop,r.Npc,live.Held,
            Reserve:Math.Max(j.Vendors.MinGil,ActiveLeves?.Request.MinGil??0),Ingredient:true,
            ExpectedGil:(int)gil,Price:r.Cost,Yield:r.Yield);
        authorizationUntil=Environment.TickCount64+60000;
        Submit(j,t,new { Op="material",t.Id,t.Item,t.Shop,t.Npc,t.Currency,t.Quantity,t.Limit,t.Reserve,t.ExpectedHeld,r.Territory,r.Cost,r.Yield });
    }

    private long authorizationUntil;
    private bool ApproveMaterial(string payload)
    {
        if(!running || !Live || saveFailed || framework?.IsInFrameworkUpdateThread!=true || travelHeld ||
            nav.Owns || nav.Busy || Unsafe || client!.IsPvP || condition![InCombat] || condition[Mounted] ||
            condition[BoundByDuty] || Window("ContentsFinderConfirm") || payload is not {Length:>0 and <1024} ||
            authorization is not {} row || Actor(row)==null || Environment.TickCount64>authorizationUntil ||
            Book is not {} j || j.Pending is not {Ingredient:true} t || j.Orders.FirstOrDefault() is not {} o ||
            o.Id!=t.Order || session?.Order!=o.Id || t.Npc!=row.Npc || row.Item!=t.Item || t.Shop!=row.Shop ||
            t.Price!=row.Cost || t.Yield!=row.Yield || t.ExpectedHeld!=row.Held || t.ExpectedGil!=Gil() ||
            !j.Vendors.Allows(j,o,row.Item) || j.Vendors.Remaining(j,o,t.ExpectedGil)<t.Limit ||
            ActiveLeves is {} b && (!b.Request.Buy || b.Charged>b.Request.MaxGil || !j.AllowLeveOrders ||
                !LoadedLeveProvider() || !PeersReady()))return false;
        try
        {
            if(JsonConvert.DeserializeObject<Approval>(payload)?.Matches(t)!=true || ReadStock() is not {} bags ||
                bags.Count(row.Item)!=t.ExpectedHeld || !bags.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==o.Farm)?.Free??0),
                (int)Math.Ceiling((double)t.Quantity/Stack(t.Item))))return false;
            return bags.Bags.Count==authorizedBags.Count && bags.Bags.All(x=>authorizedBags.GetValueOrDefault(x.Key)==x.Value);
        }
        catch{return false;}
    }
    private Dictionary<uint,int> authorizedBags=[];
}
