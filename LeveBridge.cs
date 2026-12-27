using System.Text.Json;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using SentinelCore;
using SentinelCore.UI;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private bool startingBatch, batchCall;
    private long lastLevePoll;
    private LeveBatch? ActiveLeves => Book?.Leves is { Attached:true } batch ? batch : null;


    private void ConnectBatches(IDalamudPluginInterface game)
    {
        try
        {
            var port=game.GetIpcProvider<string,string>("Sentinel.SentinelWorkshop.LeveBatch.v1");
            port.RegisterFunc(LeveCall);
            detach+=port.UnregisterFunc;
        }
        catch { /* Older hosts still have the single-order contract. */ }
        try
        {
            var panel=game.GetIpcProvider<string,bool>("Sentinel.SentinelWorkshop.DrawHub.v1");
            panel.RegisterFunc(DrawHub);
            detach+=panel.UnregisterFunc;
        }
        catch { /* An unavailable Hub must not affect independent production. */ }
    }

    internal static string LeveResponse(Guid id,string state,string message,int done=0,int total=0,int spent=0,
        int seconds=0,int cost=-1,LeveEstimate? estimate=null,object[]? materials=null,object[]? reserved=null)
    {
        return JsonSerializer.Serialize(new
        {
            Id=id,State=state,Message=Clean(message,320),Done=done,Total=total,Spent=spent,Seconds=seconds,Cost=cost,
            Missing=Math.Max(0,total-done),Crafts=estimate?.Plan.Crafts??0,
            HasRecipe=estimate?.HasRecipe??true,Blocked=state=="Blocked" || estimate?.Error.Length>0,
            SupportJob=estimate?.SupportJob??0,SupportLevel=estimate?.SupportLevel??0,
            Materials=materials??[],Reserved=reserved??[]
        });
    }
    internal static string DescribeBatch(LeveBatch batch) => LeveResponse(batch.Request.Id,batch.State,batch.Message,
        batch.Done,batch.Total,batch.Spent,batch.Seconds,batch.Cost);

    private int LeveLevel(uint job) => player!.GetClassJobLevel(data!.GetExcelSheet<ClassJob>().GetRow(job));
    private int Stack(uint item) => (int)Math.Max(1u,data!.GetExcelSheet<Item>().GetRowOrDefault(item)?.StackSize??1u);
    private LeveEstimate Estimate(Journal j,Stock bags,LeveBatch batch)
    {
        var levels=new Dictionary<uint,int>();
        var gear=new Dictionary<uint,bool>();
        int Level(uint job) => levels.TryGetValue(job,out int n)?n:levels[job]=LeveLevel(job);
        bool Available(uint job) => gear.TryGetValue(job,out bool found)?found:gear[job]=NativeGearAvailable(job);
        return LeveEstimate.Build(catalog,j,bags,batch,Level,Available,Stack);
    }

    private string PreviewLeves(Journal j,Stock bags,LeveSpec input)
    {
        // Other pending orders keep their currently allocated materials. Never credit
        // remembered remote stock until a checked transfer has changed the bag count.
        var reserved=new Dictionary<uint,int>();
        if(j.Leves?.Request.Id!=input.Id)
        {
            var local=Plan.Build(catalog,j,bags);
            if(local.Error.Length>0)return LeveResponse(input.Id,"Blocked","Resolve the existing Workshop plan first.");
            reserved=Reserved(catalog,j,bags,local);
            var free=new Stock{Slots=bags.Slots,Condition=bags.Condition,Bags=new(bags.Bags),Hq=new(bags.Hq)};
            foreach(var (item,count) in reserved)
            {
                // Plan.Build separately applies the user's minimum-to-keep floor.
                var extra=Math.Max(0,count-Math.Max(0,j.Sources.GetValueOrDefault(item)?.Keep??0));
                free.Bags[item]=Math.Max(0,bags.Count(item)-extra);
                free.Hq[item]=Math.Min(free.Bags[item],Math.Max(0,bags.Hq.GetValueOrDefault(item)-(input.PreserveHq?0:extra)));
            }
            bags=free;
        }
        var batch=LeveBatch.Create(input,bags);
        var estimate=Estimate(j,bags,batch);
        var materials=estimate.Plan.Needs.Values.Take(128).Select(n=>
        {
            var storage=StockHint(n.Item);
            long stored=storage.Saddle<0 || storage.Retainer<0?-1:storage.Saddle+storage.Retainer;
            return (object)new {n.Item,Name=Clean(catalog.Name(n.Item)),Required=n.Total,n.Held,Stored=stored,
                Reserved=reserved.GetValueOrDefault(n.Item),n.Short,Route=n.Route.ToString(),n.Planned,
                StoredHq=storage.Hq,StoredNq=storage.Nq,Cached=storage.Cached,ObservedUnix=storage.Observed};
        }).ToArray();
        return LeveResponse(input.Id,"Preview",estimate.Error.Length>0?estimate.Error:"Estimated from current inventory and recipe yields.",
            batch.Done,batch.Total,0,estimate.Seconds,estimate.Cost,estimate,materials,
            reserved.Where(x=>x.Value>0 && batch.Goals.ContainsKey(x.Key))
                .Select(x=>(object)new { Item=x.Key,Quantity=x.Value }).ToArray());
    }

    private string LeveCall(string raw)
    {
        Guid id=Guid.Empty;
        bool authorized=false;
        if(batchCall || framework?.IsInFrameworkUpdateThread!=true || !Live || Book==null ||
            raw==null || raw.Length is <2 or >65536)
            return LeveResponse(id,"Unknown","Workshop needs a loaded character on the game thread.");
        batchCall=true;
        try
        {
            using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(!root.GetProperty("Id").TryGetGuid(out id) || id==Guid.Empty ||
               !root.GetProperty("Character").TryGetUInt64(out var owner) || owner!=character)
                return LeveResponse(id,"Unknown","Character or order identity changed.");
            string? action=root.GetProperty("Action").GetString();
            if(action is not ("Preview" or "Start" or "Status" or "Pause" or "Cancel" or "Resume"))
                return LeveResponse(id,"Unknown","Unknown batch action.");
            var j=Book;
            LeveSpec? request=null;
            if(action is "Preview" or "Start")
            {
                request=root.Deserialize<LeveSpec>();
                if(request?.Valid!=true || request.Id!=id)
                    return LeveResponse(id,"Blocked","Check products, permissions, quantities, job and HQ policy.");
            }
            if(action=="Preview")
            {
                if(index!=null || Unsafe || (CurrentBags ? stock:ReadStock()) is not {} bags)
                    return LeveResponse(id,"Unknown","Waiting for Workshop inventory and recipes.");
                return PreviewLeves(j,bags,request!);
            }
            bool ConfirmJournal()=>Live && !Unsafe && index==null && engine!=null && !saveFailed &&
                Book==j && LoadedLeveProvider() && ReadStock()!=null;
            bool SaveReceipt()
            {
                // Do not invoke Persist's production stop on an unrelated local order.
                SaveSoon();
                Flush();
                return !saveFailed;
            }
            if(j.ResolveReceipt(id,action,!saveFailed,ConfirmJournal,SaveReceipt) is {} receipt)
                return LeveResponse(id,receipt.State,receipt.Message,receipt.Done,receipt.Total,receipt.Spent);
            var batch=j.Leves;
            if(batch!=null && batch.Request.Id!=id)
                return LeveResponse(id,action=="Start"?"Blocked":"Unknown","Another Leves batch is still pending.");
            if(batch==null)
            {
                if(action!="Start")return LeveResponse(id,"Unknown","No saved Workshop receipt. Verify carried stock.");
                if(!j.AllowLeveOrders)return LeveResponse(id,"Blocked","Enable Leves batches under Workshop → Plugins.");
                if(j.Pending!=null && j.Orders.Count==0)return LeveResponse(id,"Blocked","Resolve the outstanding Workshop exchange receipt.");
                if(!Live || Unsafe || index!=null || saveFailed || engine==null || !LoadedLeveProvider() || ReadStock() is not {} current)
                    return LeveResponse(id,"Blocked","Wait for current inventory, recipe data and a live Leves provider.");
                j.Leves=batch=LeveBatch.Create(request!,current);
                if(!Persist()){j.Leves=null;return LeveResponse(id,"Blocked","Workshop could not save this batch.");}
            }
            else if(request!=null && !batch.Request.Same(request))
                return LeveResponse(id,"Blocked","Batch ID already belongs to a different request.");
            authorized=true;
            lastLevePoll=Environment.TickCount64;
            if(action=="Cancel")return CancelBatch(j,batch);
            if(action=="Pause")
            {
                if(batch.Attached && running)Stop("Paused");
                batch.Set("Paused","Paused by Leves. Recheck inventory before continuing.");
                Persist();
            }
            else if((action=="Resume" && !running || batch.State=="Queued") && !running &&
                     (batch.Attached || j.Orders.Count==0))
                return ActivateBatch(j,batch,action=="Start");
            else if(action=="Resume" && !batch.Attached && batch.State=="Paused")
            {
                batch.Set("Queued","Waiting for local production orders.");
                Persist();
            }
            if(batch.Attached && running)batch.Message=j.Last;
            return DescribeBatch(batch);
        }
        catch
        {
            if(authorized && id!=Guid.Empty && Book?.Leves is {} batch && batch.Request.Id==id)
            {
                try
                {
                    if(batch.Attached && running)Stop("Leves interrupted. Verify the queue.");
                    batch.Set("Blocked","Check the Workshop queue and revalidate before retrying.");
                    Persist();
                }
                catch { /* Never report successful activation after an exception. */ }
            }
            return LeveResponse(id,"Unknown","Batch state unavailable. Check the Workshop queue and revalidate before retrying.");
        }
        finally { batchCall=false; }
    }

    private bool LoadedLeveProvider()=>pi!=null && pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="SentinelLeves");
    private string CancelBatch(Journal j,LeveBatch batch)
    {
        if(batch.Attached && running)Stop("Stopped");
        if(batch.Attached && j.Pending!=null)
        {
            batch.Set("Blocked","Resolve the existing Exchange receipt before cancelling.");Persist();return DescribeBatch(batch);
        }
        return FinishBatch(j,batch,"Cancelled","Batch cancelled. Carried materials and products retained.");
    }
    private string FinishBatch(Journal j,LeveBatch batch,string state,string reason)
    {
        j.CloseBatch(batch,state,reason);
        Changed();
        if(!Persist())return LeveResponse(batch.Request.Id,"Blocked","Workshop needs a successful save before continuing.");
        return LeveResponse(batch.Request.Id,state,reason,batch.Done,batch.Total,batch.Spent);
    }

    private string ActivateBatch(Journal j,LeveBatch batch,bool fresh)
    {
        string Block(string reason)
        {
            // Leves retires unsuccessful first submissions and may select another leve.
            if(fresh && !running && j.Pending==null)return FinishBatch(j,batch,"Blocked",reason);
            batch.Set("Blocked",reason);Persist();
            return DescribeBatch(batch);
        }
        if(!j.AllowLeveOrders)return Block("Enable Leves batches under Workshop → Plugins.");
        if(j.Pending!=null || saveFailed || Unsafe || index!=null || engine==null || !LoadedLeveProvider() || ReadStock() is not {} bags)
            return Block("Resolve pending Exchange receipts, zone changes and inventory before resuming.");
        if(draft!=null)return Block("Save or close the current Workshop draft first.");
        if(j.Orders.Any(o=>o.Batch!=batch.Request.Id))return Block("Local orders have priority. Resolve the queue first.");
        if(batch.Reached(LeveLevel))return FinishBatch(j,batch,"Target","The selected job reached its target.");
        if(!PeersReady(true))return Block("Wait for Leves and Scheduler to release activity control.");
        var estimate=Estimate(j,bags,batch);
        batch.Seconds=estimate.Seconds;batch.Cost=estimate.Cost;
        if(estimate.Error.Length!=0)return Block(estimate.Error);
        if(estimate.Orders.Count==0)return FinishBatch(j,batch,"Complete","All requested products verified in inventory.");
        if(!lease.TryAcquire())return Block("Another Sentinel activity is still running.");
        try
        {
            batch.RestoreVendorLedger(j.Orders);
            batch.Attached=true;
            j.Orders.RemoveAll(o=>o.Batch==batch.Request.Id);
            j.Orders.AddRange(estimate.Orders);
            batch.Set("Running","Verifying material availability.");
            batch.LastGil=Gil();
            stock=bags;dirty=true;tickAt=0;
            if(!Persist())return Block("Workshop could not checkpoint the batch.");
            saddleChecked.Clear();
            startingBatch=true;
            Start(j);
            if(!running)return Block("Workshop could not start. Check gear, permissions and activity ownership.");
            return DescribeBatch(batch);
        }
        finally
        {
            startingBatch=false;
            if(!running)lease.Release();
        }
    }

    private static unsafe long Gil()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)throw new InvalidOperationException("Inventory unavailable.");
        return inv->GetGil();
    }

    private bool WatchBatch(Journal j,LeveBatch batch,long now)
    {
        if(!j.AllowLeveOrders || invalidate && !LoadedLeveProvider() || !Loaded("SentinelLeves") || now-lastLevePoll>120000 ||
            j.Pending!=null && !PeersReady())
        { Stop("Leves coordination interrupted. Verify the active workflow before resuming.",fault:Fault.Ownership);return true; }
        if(j.Orders.FirstOrDefault()?.Batch!=batch.Request.Id)
        { Stop("Leves ownership changed. Review the queue.",fault:Fault.Ownership);return true; }
        batch.ObserveGil(Gil());
        if(batch.Spent>batch.Request.MaxGil || batch.LastGil<batch.Request.MinGil)
        { Stop("Leves spending limit or minimum balance reached.");return true; }
        batch.Done=batch.Progress(stock);
        if(j.Pending==null && craft==null && moving==null && !traveling && batch.Reached(LeveLevel))
        {
            // Prevent a same-recipe repeat after XP was granted by synthesis itself.
            if(completedRecipe!=0 && engine?.CompletedLogReady(completedRecipe)==true)
                engine.CloseCompletedLog(completedRecipe);
            Stop("Selected job reached target level.");
            FinishBatch(j,batch,"Target","Selected job reached its target during production.");
            return true;
        }
        return false;
    }

    // Reserve before requesting a journey. Fare and arrival can be observed in
    // different frames. A reserved cost never increases the remaining allowance.
    private unsafe bool ApproveTravel(uint aetheryte)
    {
        var batch=ActiveLeves;
        var j=Book!;
        var order=j.Orders.FirstOrDefault();
        bool bounded=j.Vendors.Enabled && j.BuyMaterials && order!=null && order.Strategy!=AcquisitionMode.SelfSufficient;
        if(batch==null && !bounded)return true;
        if(batch?.Request.Teleport==false)
        { Stop("Travel is disabled in Leves. Enter the required area manually.");return false; }
        var agent=Telepo.Instance();
        var list=agent==null?null:agent->UpdateAetheryteList();
        long maximum=-1;
        if(list!=null)
            foreach(ref var entry in *list)
            {
                if(entry.SubIndex!=0 || entry.Plot!=0 || entry.Ward!=0 || entry.IsSharedHouse || entry.IsApartment)continue;
                if(aetheryte==0 || entry.AetheryteId==aetheryte)maximum=Math.Max(maximum,entry.GilCost);
            }
        if(maximum<0 || maximum>int.MaxValue || batch!=null && !batch.CanTravel(maximum,Gil()))
        {
            Stop(aetheryte==0?"Cannot guarantee the inn fare within the teleport and spending limits. Enter the inn manually.":
                "Gathering teleport exceeds the fare or spending limit, or the cost is unknown.");
            return false;
        }
        if(bounded)
        {
            if(maximum>j.Vendors.MaxFare || maximum>j.Vendors.Remaining(j,order!,Gil()) || Gil()-maximum<j.Vendors.MinGil)
            { Stop("Trip exceeds the travel ceiling or remaining material budget. Review Vendors.");return false; }
            j.Vendors.Debit(j,order!,(int)maximum,true);
        }
        if(batch!=null)batch.Charged=checked(Math.Max(batch.Charged,batch.Spent)+(int)maximum);
        return Persist();
    }
}
