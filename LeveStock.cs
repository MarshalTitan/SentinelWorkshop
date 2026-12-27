using System.Text.Json;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace SentinelWorkshop;

public sealed partial class Journal
{
    public bool OpenLeveSaddle;
}

internal sealed record LeveStored(uint Item,string Location,long Nq,long Hq,bool Cached,long ObservedUnix);
internal readonly record struct StockObservation(long Retainer,long Saddle,long Nq,long Hq,long Cached,long Observed,long SaddleHq=0)
{
    internal Route Select(bool high,bool normal,bool saddleChecked)
    {
        if(Saddle<0 || Retainer<0 || high && normal)return Route.Auto;
        long onMount=high ? SaddleHq : normal ? Saddle-SaddleHq : Saddle;
        long elsewhere=high ? Hq-SaddleHq : normal ? Nq-(Saddle-SaddleHq) : Retainer;
        if(!saddleChecked && onMount>0)return Route.Saddlebag;
        return elsewhere>0 ? Route.Retainer : Route.Auto;
    }
    internal static Dictionary<uint,StockObservation> Read(IEnumerable<LeveStored> rows)
    {
        var result=new Dictionary<uint,StockObservation>();
        foreach(var r in rows)
        {
            if(r==null || r.Item is <=19 or >=500000 || r.Location==null || r.ObservedUnix<=0 ||
                r.Nq is <0 or >999999 || r.Hq is <0 or >999999)continue;
            bool saddle=r.Location.Contains("saddlebag",StringComparison.OrdinalIgnoreCase);
            bool retainer=r.Location.StartsWith("Retainer ",StringComparison.Ordinal) && r.Location.Contains(" · bag ");
            if(!saddle && !retainer)continue;
            long count=r.Nq+r.Hq;
            if(count<=0)continue;
            var found=result.GetValueOrDefault(r.Item);
            result[r.Item]=new(found.Retainer+(retainer?count:0),found.Saddle+(saddle?count:0),
                found.Nq+r.Nq,found.Hq+r.Hq,found.Cached+(r.Cached?count:0),
                found.Observed==0?r.ObservedUnix:Math.Min(found.Observed,r.ObservedUnix),
                found.SaddleHq+(saddle?r.Hq:0));
        }
        return result;
    }
}

internal sealed partial class Feature
{
    private Dictionary<uint,StockObservation> stockHints=[];
    private long stockHintExpiry;
    private bool storageKnown;
    private StockObservation StockHint(uint item)
    {
        long now=Environment.TickCount64;
        if(now>=stockHintExpiry)
        {
            stockHints.Clear();storageKnown=false;stockHintExpiry=now+5000;
            try
            {
                if(Loaded("SentinelInventory"))
                {
                    var json=Gate<string>("Sentinel.SentinelInventory.QualityStock.v1");
                    if(json.Length is >1 and <4000000 && JsonSerializer.Deserialize<LeveStored[]>(json) is {} rows)
                    {
                        stockHints=StockObservation.Read(rows);
                        storageKnown=true;
                    }
                }
            }
            catch { /* Carried stock remains authoritative when Inventory cannot answer. */ }
        }
        return storageKnown ? stockHints.GetValueOrDefault(item) : new(-1,-1,-1,-1,-1,-1);
    }

    internal static Dictionary<uint,int> Reserved(Recipes catalog,Journal journal,Stock bags,Plan plan)
    {
        var held=new Dictionary<uint,int>();
        foreach(var (id,policy) in journal.Sources)
        {
            if(policy.Protected)held[id]=bags.Count(id);
            else if(policy.Keep>0)held[id]=Math.Min(bags.Count(id),policy.Keep);
        }
        void Add(uint item,int amount)
        {
            if(amount>0)held[item]=(int)Math.Min(bags.Count(item),(long)amount+held.GetValueOrDefault(item));
        }
        foreach(var n in plan.Needs.Values)Add(n.Item,n.Held);
        foreach(var o in journal.Orders)
            if(o.Batch==Guid.Empty && catalog.All.TryGetValue(o.Recipe,out var row))
                Add(row.Item,o.Maintain?o.Quantity:o.Done);
        if(journal.Leves is {Attached:true} batch)
            foreach(var (item,goal) in batch.Goals)Add(item,goal);
        return held;
    }

    private Route AccessibleStorage(uint item)
    {
        if(item<=19 || data!.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.EquipSlotCategory.RowId!=0)
            return Route.Auto;
        var source=SuggestedStorage(item);
        if(ActiveLeves!=null)return source;
        if(source==Route.Retainer && !condition![ConditionFlag.OccupiedSummoningBell])return Route.Auto;
        if(source==Route.Saddlebag && !Window("InventoryBuddy") && Book?.Vendors.OpenSaddle!=true)return Route.Auto;
        return source;
    }

    private Route SuggestedStorage(uint item,bool high=false) =>
        StockHint(item).Select(high,ActiveLeves?.Request.PreserveHq==true,saddleChecked.Contains(item));

    private bool ProductTransfer(Journal j,LeveBatch batch,Formula product,Order order,long now)
    {
        var id=product.Item;
        var missing=batch.Goals[id]+batch.ProductReserve.GetValueOrDefault(id)-batch.Eligible(stock,id);
        if(missing<=0)
        {
            if(OwnSaddle && CloseSaddle())return true;
            FinishOrder(j,order,"Delivery stock verified.");
            return true;
        }
        // Gather orders use incremental receipts while the Leves contract is an
        // absolute bag target. Reconcile a transferred stack before a new route.
        if(product.Gathered && order.Quantity-order.Done!=missing)
        {
            if(missing>order.Quantity){Stop("Product stock changed. Reconcile before resuming.",fault:Fault.ItemMismatch);return true;}
            order.Done=order.Quantity-missing;
            Changed();
        }
        if(batch.Request.Storage && j.AutoStorage &&
            j.Sources.GetValueOrDefault(id)?.Method is null or Route.Auto &&
            data!.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.EquipSlotCategory.RowId==0)
        {
            var source=SuggestedStorage(id,order.RequireHq);
            if(source!=Route.Auto)
            {
                if(OwnSaddle && source!=Route.Saddlebag && CloseSaddle())return true;
                return Withdraw(j,new Need(id){Route=source,Short=missing},now,order.RequireHq);
            }
        }
        return product.Gathered && OwnSaddle && CloseSaddle();
    }

    private long saddleRequested;
    private uint saddleId;
    private readonly HashSet<uint> saddleChecked=[];
    private bool OwnSaddle=>saddleRequested!=0 || saddleId!=0;
    private static unsafe bool StorageReady()
    {
        var stage=AtkStage.Instance();
        return stage!=null && !stage->DragDropManager.IsDragging && !stage->DragDropManager.ReclickToDrop;
    }
    private unsafe bool MayTransfer()=>StorageReady() && !Window("InputNumeric") && !Window("SelectYesno") &&
        !Window("ContextMenu") && !Window("Repair") && !condition![ConditionFlag.InCombat] &&
        !condition[ConditionFlag.Crafting] && !condition[ConditionFlag.Casting] && !condition[ConditionFlag.Gathering];

    private unsafe bool OpenSaddle(long now)
    {
        if(OwnSaddle)return true;
        if(!MayTransfer() || Window("InventoryBuddy") || condition![ConditionFlag.OccupiedSummoningBell] ||
            condition[ConditionFlag.Occupied] || condition[ConditionFlag.OccupiedInEvent])return false;
        var ui=UIModule.Instance();
        var map=AgentMap.Instance();
        var agents=AgentModule.Instance();
        if(ui==null || map==null || agents==null || map->IsPlayerMoving || !ui->IsMainCommandUnlocked(77))return false;
        var agent=agents->GetAgentByInternalId(AgentId.InventoryBuddy);
        if(agent==null || agent->IsAgentActive() || gui!.GetAddonByName("InventoryBuddy").IsVisible)return false;
        saddleRequested=now;
        ui->ExecuteMainCommand(77);
        Status("Checking saddlebag inventory.");
        return true;
    }

    private unsafe bool SaddleTransition(long now)
    {
        if(!OwnSaddle)return false;
        var window=gui!.GetAddonByName<AtkUnitBase>("InventoryBuddy");
        if(window==null || !window->IsReady || !window->IsVisible)
        {
            if(saddleId!=0 || now-saddleRequested>8000)Stop("Saddlebag unavailable. Recheck the storage window.");
            return true;
        }
        if(saddleId!=0 && window->Id!=saddleId){Stop("Storage window changed.");return true;}
        saddleId=window->Id;
        if(now-saddleRequested<1000)return true;
        var self=FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        if(self==null || !self->IsLoaded || Container(InventoryType.SaddleBag1)==null || Container(InventoryType.SaddleBag2)==null ||
           self->HasPremiumSaddlebag && (Container(InventoryType.PremiumSaddleBag1)==null || Container(InventoryType.PremiumSaddleBag2)==null))
        {
            if(now-saddleRequested>8000)Stop("Saddlebag inventory is not fully loaded.");
            return true;
        }
        return false;
    }

    private unsafe bool CloseSaddle()
    {
        if(!OwnSaddle)return false;
        var window=gui!.GetAddonByName<AtkUnitBase>("InventoryBuddy");
        if(!MayTransfer())return true;
        if(window!=null && window->IsReady && window->IsVisible && window->Id==saddleId)
            window->Close(true);
        saddleId=0;saddleRequested=0;stockHintExpiry=0;
        return true;
    }
}
