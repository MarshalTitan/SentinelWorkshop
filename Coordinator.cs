using SentinelCore.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SentinelCore;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;


internal sealed partial class Feature
{
    private readonly SentinelActivityLease lease = new("SentinelWorkshop");
    private readonly SentinelCore.Navigation.MtrNavigation nav=null!;
    private bool travelHeld,travelPaused;

    // A single lease covers teleport, local approach and arrival verification.
    // Returning to synthesis or stock checks releases it even on early returns.
    private bool ReserveTravel(string workflow)
    {
        if (lease.IsHeld && !nav.Blocked && !nav.Busy && nav.Reserve(workflow))
        {
            travelHeld=true;
            return true;
        }
        Stop("Travel unavailable. Check active routes. "+nav.Status);
        return false;
    }

    private void YieldTravel()
    {
        if (!travelHeld) return;
        travelHeld=false;
        nav.Stop();
        nav.Release();
    }

    private void NavigationControl(string command)
    {
        if (disposed) return;
        if (travelHeld && running && command is "pause" or "stop" or "cancel" or "failed")
        {
            Stop(command=="pause" && nav.Error.Length==0 ? "Paused" : "Navigation stopped. "+nav.Status+" "+nav.Error);
            travelPaused=command=="pause";
        }
        else if (command is "resume" or "retry" && travelPaused && Live && Book is {} journal &&
                 journal.Orders.FirstOrDefault() is {} first && (first.Id==suspended || first.Id==interrupted))
            Start(journal,resumeAutomation);
    }
    private CraftEngine? engine;
    private Session? session;
    private bool running, repairHold, traveling, alternate, confirmedIdle;
    internal Plan all = new();
    private Plan plan = new();
    private long progressAt, blockedAt, probeAt, transitionAt, stockMissingAt;
    private bool automaticOrder;
    private long artisanDeadline;
    private bool? requestedArtisan;
    private bool artisanUnloaded;
    private readonly InnTrip trip = new();
    private Step? craft;
    private CraftGoal craftGoal;
    private int before, beforeHq;
    private uint territory;
    private long completedAt, settleUntil;
    private long closeLogAt;
    private uint completedRecipe;
    private SentinelCore.Ipc.Production.Readiness? readiness;
    private Dictionary<string, bool> providers = [];
    private volatile bool invalidate;
    private string[] InnNames = ["Any available","Limsa Lominsa","Ul’dah","Gridania","Ishgard","Kugane","The Crystarium","Old Sharlayan","Tuliyollal"];
    private static readonly string[] Guarded = ["SentinelScheduler","SentinelLeves"];
    private static readonly (string Name, string Check)[] Checks =
    [
        ("SRankSentinel","SentinelSRank.Workflow.IsBusy"), ("SentinelTrain","SentinelTrain.Workflow.IsBusy"),
        ("Lifestream","Lifestream.IsBusy"), ("GatherBuddyReborn","GatherBuddyReborn.Automation.IsBusy"),
        ("Artisan","Artisan.IsBusy")
    ];
    private bool Loaded(string name) => providers.GetValueOrDefault(name);
    private void RefreshProviders(long ms)
    {
        if (pi == null || !invalidate && ms < probeAt) return;
        invalidate = false;
        probeAt = ms+3000;
        providers.Clear();
        foreach (var i in pi.InstalledPlugins) providers[i.InternalName] = i.IsLoaded || Loaded(i.InternalName);
        if (requestedArtisan is {} expected)
        {
            if (Loaded("Artisan")==expected)
            {
                artisanUnloaded=!expected;
                requestedArtisan=null;
                Tell(expected?"Artisan restored.":"Artisan unloaded for this game session.");
            }
            else if (ms>=artisanDeadline)
            {
                requestedArtisan=null;
                Tell("Artisan did not change state. Check the Dalamud installer.");
            }
        }
        if (Loaded("Artisan")) artisanUnloaded=false;
    }
    // Explicit buttons only. Temporary overrides leave saved Dalamud collections alone.
    private void ToggleArtisan(bool enable)
    {
        if (!Live || requestedArtisan!=null || InTransit || Unsafe || craft!=null || engine?.Busy==true ||
            condition![Crafting] || condition[InCombat] || enable && (running || !artisanUnloaded))
        { Tell("Finish the current activity before switching Artisan."); return; }
        try
        {
            if (!enable && Gate<bool>("Artisan.IsBusy"))
            { Tell("Finish Artisan's current task first."); return; }
            string command=enable?"/xlenableplugintemp":"/xldisableplugintemp";
            if (commands==null || !commands.Commands.ContainsKey(command) ||
                !commands.ProcessCommand(command+" \"Artisan\""))
            { Tell("Use the Dalamud installer to switch Artisan."); return; }
            artisanDeadline=Environment.TickCount64+15000;
            requestedArtisan=enable;
            invalidate=true;
        }
        catch { Tell("Check Artisan in the Dalamud installer."); }
    }
    private void OnPlugins(IActivePluginsChangedEventArgs change)
    {
        invalidate = true;
        if (!change.AffectedInternalNames.Any() || change.AffectedInternalNames.Any(n=>Guarded.Contains(n)))
            confirmedIdle = false;
    }
    private T Gate<T>(string name) => pi!.GetIpcSubscriber<T>(name).InvokeFunc();
    private T Gate<T,U>(string name,U input) => pi!.GetIpcSubscriber<U,T>(name).InvokeFunc(input);
    private void Do(string name) => pi!.GetIpcSubscriber<object>(name).InvokeAction();
    private bool Blocked()
    {
        if (requestedArtisan!=null) { Status("Waiting for Dalamud to switch Artisan."); return true; }
        if (!PeersReady())
        { Stop("Pause Leves and Scheduler, then confirm in Plugins.",fault:Fault.Ownership); return true; }
        foreach (var (name, check) in Checks)
        {
            if (!Loaded(name) || name=="Lifestream" && InTransit
                || name=="GatherBuddyReborn" && runId!=null || name=="Artisan" && craft!=null) continue;
            try
            {
                if (Gate<bool>(check)) { Stop(name+" is busy. Pause its automation first."); return true; }
            }
            catch
            {
                Stop(name=="GatherBuddyReborn" ? "Update GatherBuddy Reborn. Automation API v1 is unavailable."
                    : $"Cannot check {name}. Update it or disable it before restarting.");
                return true;
            }
        }
        return false;
    }
    private void Status(string text)
    {
        if (Book == null || Book.Last == text) return;
        Book.Last = text; Refresh();
    }
    private string Describe(Journal j)
    {
        if (j.Orders.Count==0) return "No pending orders";
        var o = j.Orders[0];
        var title = catalog.All.GetValueOrDefault(o.Recipe)?.Name ?? "Production";
        string quality=engine?.PredictedQuality is int q ? $" · predicted Q {q}/{engine.MaxQuality}" : "";
        int missing=plan.Needs.Values.Count(n=>n.Short>0);
        return $"{Clean(title,38)} · {o.Done}/{o.Quantity}\n{(running?Stage:"Paused")} · {plan.Needs.Count-missing}/{plan.Needs.Count} materials{quality}";
    }
    private bool CanAutomate(Journal j) => !automaticOrder && j.Pending==null && craft==null &&
        !InTransit && huntId==0 && moving==null && equipJob==0 && !repairHold &&
        j.Orders.FirstOrDefault() is {} o && catalog.All.GetValueOrDefault(o.Recipe) is {Gathered:false};

    private void Start(Journal j, bool automate=false)
    {
        if(j.Orders.FirstOrDefault() is {} owned && owned.Batch!=Guid.Empty &&
            (!startingBatch || j.Leves?.Request.Id!=owned.Batch))
        { Tell("Resume the linked order in Leves, or cancel it under Plugins."); return; }
        if (!Live || (running && !automate) || (automate && !CanAutomate(j)) || j.Pending != null || j.Orders.Count==0 || index!=null || saveFailed || engine==null)
        { Tell("Resolve pending receipts or unavailable data first."); return; }
        if (requestedArtisan==true) { Tell("Wait for Artisan to reload first."); return; }
        if (!catalog.All.TryGetValue(j.Orders[0].Recipe, out var row)) { Tell("Missing recipe."); return; }
        invalidate=true;
        RefreshProviders(Environment.TickCount64);
        if (!PeersReady()) { Tell("Pause Leves and Scheduler, then confirm in Plugins."); settings.Page=12; return; }
        var first=j.Orders[0];
        var farm=j.Farms.Find(x=>x.Id==first.Farm);
        bool deliver=DeliveryPlan.Enabled(first,row,farm,automate);
        if (!deliver && first.Delivering && !first.KeepCollectables)
        { Tell("Resume the delivery with Gather + craft or select Keep in bags.");return; }
        if (deliver && (!Loaded("SentinelExchange") || !Loaded("Lifestream") || !nav.Compatible))
        { Tell("Auto turn-ins need Exchange, Lifestream and MappingTheRealm 2.0+. Select Keep in bags to craft alone.");return; }
        if (deliver && (first.RequireHq || first.Maintain))
        { Tell("Turn-ins need fixed quantities and collectability instead of HQ.");return; }
        nav.Reset();
        ClearSupply();
        saddleChecked.Clear();
        travelPaused=false;
        ResetDelivery();
        deliveryEnabled=deliver;
        automaticOrder=automate || deliver;
        if (automaticOrder || ActiveLeves!=null) RememberCrafter();
        engine.Stop();
        if (!running) BeginSession(j,j.Orders[0],row);
        signals?.Emit(first.Id==suspended?SignalKind.Resumed:SignalKind.Started);
        suspended=interrupted=Guid.Empty;
        faultCode=Fault.None;
        running=true; progressAt=Environment.TickCount64; tickAt=0; alternate=false; blockedAt=0;
        Status("Checking the production plan"); Changed(); Persist();
    }
    private void BeginSession(Journal j, Order o, Formula r)
    {
        o.Began ??= Clock();
        var forecast=Plan.Build(catalog,j,stock,true);
        var duration=Projection.Time(catalog,j,forecast,stock,true);
        session = new(){ At=Clock(), End=Clock(), Order=o.Id, Name=r.Name, Recipe=r.Id,
            ExpectedCrafts=forecast.Crafts,EstimatedSeconds=duration.Crafts+duration.Gathering,
            PredictedCost=VendorCost(forecast) };
        j.History.Insert(0,session);
        if (j.History.Count>500) j.History.RemoveRange(500,j.History.Count-500);
        capRisk=false; attempts=0; progressAt=Environment.TickCount64; alternate=false;
    }
    private enum Fault { None, MissingMaterials, Subcraft, Quality, Progress, Capacity, Ownership, Recovery, ItemMismatch }
    private Fault faultCode;

    private void Stop(string text, bool cancelOrder = true, Fault fault = Fault.Recovery)
    {
        var was=running;
        if (was)
        {
            var id=Book?.Orders.FirstOrDefault()?.Id??Guid.Empty;
            suspended=text=="Paused" ? id : Guid.Empty;
            resumeAutomation=automaticOrder;
            interrupted=text is "Paused" or "Stopped" or "Unloaded" or "Signed out" || session==null ? Guid.Empty : id;
            faultCode=interrupted!=Guid.Empty?fault:Fault.None;
            signals?.Emit(interrupted!=Guid.Empty ? SignalKind.UnexpectedStop : text=="Paused" ? SignalKind.Paused :
                session==null ? SignalKind.ActivityCompleted : SignalKind.Cancelled);
        }
        // Never close a user-owned storage window or interfere with an outstanding transfer.
        if(OwnSaddle && moving==null && Live && !Unsafe)try { CloseSaddle(); } catch { }
        saddleId=0;saddleRequested=0;
        running=automaticOrder=false;
        stockMissingAt=transitionAt=settleUntil=0;
        completedRecipe=0;
        try { engine?.Stop(); } catch { }
        try { if(runId!=null)CaptureOrdinary(); } catch { }
        try { CancelNative(); } catch { }
        try { CancelAppraiserTrip(); } catch { }
        try { CancelVendorTrip(); } catch { }
        authorization=null;
        ResetDelivery();
        try { CancelGather(); } catch { }
        try { CancelHunt(); } catch { }
        // IsBusy alone cannot prove the current inn shortcut is ours.
        // Never abort an unrelated Lifestream task through its global channel.
        if (traveling) text+=" Check Lifestream for any remaining inn travel.";
        YieldTravel();
        if (session != null) { session.Outcome=text; session.End=Clock(); }
        session=null; moving=null; traveling=false; runId=null; craft=null;
        lease.Release();
        equipJob=0; repairHold=false; confirmedIdle=false; blockedAt=0; completedAt=0;
        if (Book == null) return;
        if (cancelOrder && Book.Pending != null && Live) Poll(Book,Environment.TickCount64,true);
        if (!was) return;
        if (ActiveLeves is {} batch)
            batch.Set(text is "Paused" or "Unloaded" or "Signed out" or "Stopped" ? "Paused":"Blocked",text);
        if(engine!=null)engine.ReservedHq=engine.ReservedNq=null;
        Status(text); Changed();
    }
    private void FinishOrder(Journal j, Order o, string reason)
    {
        if (session!=null)
        {
            Tell($"{session.Name} complete · {session.Crafts:N0} crafts · {session.Purchases:N0} bought · {o.VendorDebit:N0} gil allocated");
        }
        ClearSupply();
        saddleChecked.Clear();
        if (session!=null) { session.Complete=true;session.Outcome=reason; session.End=Clock(); session=null; }
        signals?.Emit(SignalKind.Milestone,1);
        j.Orders.Remove(o);
        lease.Release();
        if(o.Batch!=Guid.Empty && j.Leves is {} batch && batch.Request.Id==o.Batch)
        {
            batch.Done=batch.Progress(stock);
            if(batch.Done==batch.Total && j.Pending==null)
            {
                j.CloseBatch(batch,"Complete","All requested items and quality verified in inventory.");
                Stop("Leves batch verified.");
            }
            else if(j.Orders.Count==0 || j.Orders[0].Batch!=o.Batch)
                Stop("Requested stock changed. Recheck inventory and resume through Leves.",fault:Fault.ItemMismatch);
            else { progressAt=Environment.TickCount64; Status("Checking next Leves product."); }
        }
        else if (j.Orders.Count==0 || automaticOrder && !j.ContinueProduction) Stop(reason);
        else
        {
            var following=j.Orders[0];
            ResetDelivery();
            if(!catalog.All.TryGetValue(following.Recipe,out var followingRecipe) || following.Batch!=Guid.Empty)
            { Stop("Next order unavailable. Review the queue.");return; }
            var profile=j.Farms.Find(f=>f.Id==following.Farm);
            deliveryEnabled=DeliveryPlan.Enabled(following,followingRecipe,profile,false);
            automaticOrder=deliveryEnabled;
            if(deliveryEnabled && (!Loaded("SentinelExchange") || !Loaded("Lifestream") || !nav.Compatible ||
                following.RequireHq || following.Maintain || !j.ContinueProduction))
            { Stop("Review next order before automated turn-ins.");return; }
            if(automaticOrder)RememberCrafter();
            Status("Checking next order");
        }
        Changed(); Persist();
    }
    private bool Unsafe => condition![BetweenAreas] || condition[BetweenAreas51] || condition[LoggingOut] || condition[OccupiedInCutSceneEvent];
    internal static bool NeedsRepair(int condition,int threshold) => condition < 0 || condition<100 && condition<=threshold;
    internal static bool EnoughMatter(int held,int reserve,int damaged) =>
        reserve>=0 && held>=reserve && held-reserve>=Math.Max(1,damaged);
    private bool RefreshReadiness(long now)
    {
        if (now<blockedAt) return true;
        blockedAt=now+1000;
        readiness = Loaded("SentinelHub")?JsonConvert.DeserializeObject<SentinelCore.Ipc.Production.Readiness>(Gate<string>(SentinelCore.Ipc.Production.HubState)):null;
        if (!Loaded("SentinelHub") || readiness!=null) return true;
        Stop("Waiting for a compatible Hub Readiness provider.");
        return false;
    }
    private int RepairThreshold(Journal j) =>
        readiness?.RepairEnabled == true ? Math.Clamp(readiness.RepairThreshold,1,100) : j.Repair;

    private bool CheckRepair(Journal j,long now)
    {
        if (!NeedsRepair(stock.Condition,RepairThreshold(j)))
        {
            if (repairHold)
            {
                repairHold=false; dirty=true; progressAt=now;
                Status("Repairs verified. Rechecking equipment and materials."); return true;
            }
            return false;
        }
        if (!repairHold) { repairHold=true; progressAt=now; CancelGather(); CancelHunt(); CancelNative(); }
        lease.Release();
        if (readiness?.RepairEnabled!=true) Stop("Repair required. Enable Hub auto repairs or repair manually.");
        else if (!EnoughMatter(stock.Count(33916),j.DarkMatter,stock.Damaged)) Stop("Grade 8 Dark Matter reserve reached. Restock before restarting.");
        else if (now-progressAt > 90000) Stop("Repair timed out. Check repair levels and Hub Readiness.");
        else Status("Waiting for Hub repairs · "+readiness.Status);
        return true;
    }
    internal void Recalculate(Journal j)
    {
        dirty = false;
        plan=SupplyPlan(j);
        all=j.Orders.Count>1? Plan.Build(catalog,j,stock):plan;
        Refresh();
    }
    private bool InTransit => vendorTrip!=null || traveling || runId!=null || ToAppraiser || NativeGathering;
    private void WaitForZone(long now)
    {
        if (!running) return;
        if (!InTransit || condition![LoggingOut]) { Stop("Transition interrupted the order. Check inventory."); return; }
        if (transitionAt==0) transitionAt=now;
        if (now-transitionAt>180000) Stop("Transition timed out.");
        dirty=true;
    }
    private void Tick(Journal j,long now)
    {
        if (Unsafe || objects?.LocalPlayer == null)
        {
            WaitForZone(now);
            return;
        }
        transitionAt=0;
        if (!running) engine?.UpdatePreview();
        if (dirty || now>=inventoryAt || moving!=null || completedAt>0)
        {
            inventoryAt=now+(running?1100:5000);
            if (ReadStock() is not {} state)
            {
                if (!running) return;
                if (stockMissingAt==0) stockMissingAt=now;
                if ((InTransit || equipJob!=0) && now-stockMissingAt<15000)
                { dirty=true; Status("Waiting for equipment and inventory to load."); return; }
                Stop("Inventory unavailable. Check bags and restart."); return;
            }
            stockMissingAt=0;
            bool changed=dirty || stock.Bags.Count!=state.Bags.Count || state.Bags.Any(p=>stock.Count(p.Key)!=p.Value);
            stock=state;observedAt=now;
            if (changed || running) { preview=null; Recalculate(j); }
        }
        if(running && ActiveLeves is {} liveBatch && WatchBatch(j,liveBatch,now))return;
        if (j.Pending!=null)
        {
            lease.Release();
            Poll(j,now);
            return;
        }
        if (!running) { Maintain(j,now);return; }
        if (client!.IsPvP || condition![BoundByDuty] || condition[BoundByDuty56] || condition[BoundByDuty95] || objects.LocalPlayer.IsDead)
        { Stop("Unavailable while dead, in PvP or in a duty."); return; }
        if (j.Orders.FirstOrDefault() is not {} order || !catalog.All.TryGetValue(order.Recipe,out var formula)
            || order.Farm!=null && !j.Farms.Any(x=>x.Id==order.Farm && x.Recipe==formula.Id))
        { Stop("The order or scrip profile changed."); return; }
        if (session==null) BeginSession(j,order,formula);
        if (session!.Order!=order.Id) { Stop("Order changed. Review the queue."); return; }
        session.End=Clock();
        if (craft==null && !traveling && !ToAppraiser && !waitingForScrips && now-progressAt>Math.Clamp(j.StallMinutes,1,240)*60000L) { Stop("No verified progress. Check the current source.",fault:Fault.Progress); return; }
        if (saveFailed) { Stop("Settings could not be saved."); return; }
        RefreshProviders(now);
        if (Blocked()) return;
        if (traveling) { CheckTravel(j,now); return; }
        if (vendorTrip!=null)
        {
            if(!RefreshReadiness(now))return;
            if(readiness?.Busy==true || NeedsRepair(stock.Condition,RepairThreshold(j)))
            {
                CancelVendorTrip();lease.Release();
                if(!CheckRepair(j,now)) Status("Waiting for Hub maintenance.");
                return;
            }
            CheckVendor(j,order,now);return;
        }
        if(now<vendorSettle)return;
        if (ToAppraiser)
        {
            if (!lease.IsHeld || !deliveryEnabled || condition[InCombat]) { Stop("Exchange travel interrupted.");return; }
            CheckAppraiserTrip(now); return;
        }
        if (NativeGathering)
        {
            if (!lease.IsHeld || condition[InCombat] || condition[Crafting]) { Stop("Gathering interrupted.");return; }
            if (CheckRepair(j,now))return;
            CheckNative(j,now);return;
        }
        if (craft!=null)
        {
            if (!lease.IsHeld || !AtInn || territory!=client.TerritoryType || craft.Recipe.Job!=player!.ClassJob.RowId)
            { Stop("Crafting location or job changed. Inspect the synthesis."); return; }
            if (completedAt==0 && engine?.Synthesizing!=true)
            {
                var activeFarm = j.Farms.Find(x=>x.Id==order.Farm);
                if (!stock.Space(Math.Max(j.Reserve,activeFarm?.Free??0),craft.Recipe.Collectable?craft.Recipe.Yield:1)
                    || plan.Error.Length>0 || plan.Needs.Values.Any(n=>n.Short>0)
                    || plan.Steps.FirstOrDefault()?.Recipe.Id != craft.Recipe.Id)
                { Stop("Stock changed before synthesis. Recheck the plan.",fault:Fault.MissingMaterials); return; }
                if (CheckRepair(j,now)) { engine?.Stop(); craft=null; return; }
            }
            Craft(j,order,craft,now); return;
        }
        if (moving is {} transfer) { VerifyMove(transfer,now); return; }
        if(OwnSaddle && SaddleTransition(now))return;
        if (completedRecipe!=0)
        {
            // Allow the native log to return. A close request is final for
            // this output, even while PreparingToCraft is still clearing.
            bool crafting = condition[Crafting] || condition[PreparingToCraft] || condition[ExecutingCraftingAction];
            if (crafting && now>=settleUntil)
            { Stop("Craft confirmed. Close the Crafting Log and resume.");return; }
            bool early=closeLogAt!=long.MaxValue && now<closeLogAt;
            if (early && !(nav.Optimization.Enabled && nav.Optimization.ResumeAfterInteraction && lease.IsHeld &&
                engine?.CompletedLogReady(completedRecipe)==true)) return;
            if (lease.IsHeld && closeLogAt!=long.MaxValue && (early || engine?.CompletedLogReady(completedRecipe)==true))
            {
                if (!RefreshReadiness(now)) return;
                var repeatFarm=j.Farms.Find(x=>x.Id==order.Farm);
                if (readiness?.Busy!=true && !repairHold && !Loaded("Artisan") &&
                    !condition[InCombat] && !condition[Performing] && !condition[OccupiedInQuestEvent] &&
                    !condition[OccupiedSummoningBell] && !condition[OccupiedInEvent] && !condition[Occupied] && !condition[Casting] &&
                    !Window("InventoryBuddy") && equipJob==0 && !waitingForScrips &&
                    (order.Farm==null && !deliveryEnabled || Loaded("SentinelExchange")) &&
                    (!deliveryEnabled || appraisal!=null && now>=deliveryNext) &&
                    ProductionRoute.Repeat(completedRecipe,player!.ClassJob.RowId,j,order,formula,
                        plan,stock,RepairThreshold(j),repeatFarm,deliveryEnabled,Clock()) is {} repeat)
                {
                    completedRecipe=0;
                    settleUntil=0;
                    StartCraft(j,order,repeat,repeatFarm,now,true);
                    return;
                }
                if (crafting && engine!.CloseCompletedLog(completedRecipe)) closeLogAt=long.MaxValue;
            }
            if (crafting) return;
        }
        if (now<settleUntil && (condition[Crafting] || condition[PreparingToCraft] || condition[Occupied] || condition[OccupiedInQuestEvent]))
        {
            return;
        }
        completedRecipe=0;
        if (condition[Crafting] || condition[PreparingToCraft] || condition[Performing] || condition[OccupiedInQuestEvent] && runId==null && !deliveryEnabled || condition[InCombat] && huntId==0)
        { Stop("A different activity requires control. Resolve it and restart."); return; }
        if (!RefreshReadiness(now)) return;
        if (CheckRepair(j,now)) return;
        if (readiness?.Busy==true) { if(huntId==0 && runId==null) lease.Release();Status("Waiting for Hub · "+readiness.Status); return; }
        if (!lease.TryAcquire()) { Status("Waiting for "+SentinelActivityLease.CurrentOwner); return; }
        if (plan.Error!="" && !(deliveryEnabled && order.Delivering)) { Stop(plan.Error); return; }
        if (runId!=null) { CheckGather(j,now); return; }
        if (huntId>0) { CheckHunt(j,now); return; }
        var farm = j.Farms.Find(x=>x.Id==order.Farm);
        if (ActiveLeves is {} products && ProductTransfer(j,products,formula,order,now))return;
        if (formula.Gathered && !formula.Collectable && order.Farm==null) { GatherOrdinary(j,order,formula,now);return; }
        if (farm!=null && !Loaded("SentinelExchange")) { Stop("Scrip profiles need Sentinel Exchange. Regular crafting works independently.");return; }
        if (farm!=null && formula.Gathered && !CreditGathered(order,formula,farm)) return;
        if (deliveryEnabled)
        {
            if (DeliveryStep(j,order,formula,farm,now)) return;
        }
        else if (farm!=null && FarmStep(j,order,farm,formula,Clock())) return;
        if (formula.Gathered && farm!=null)
        {
            if (condition[OccupiedInEvent] || condition[Occupied] || condition[Casting]) { Status("Close the current interaction.");return; }
            int count=GatherQuantity(stock.Slots,j.Reserve,deliveryEnabled?DeliveryPlan.Reserve(j,order,farm):farm.Free,
                deliveryEnabled?DeliveryPlan.Remaining(order,farm):order.Quantity-order.Done);
            if (count<1) { Stop("Collectable inventory reserve reached.",fault:Fault.Capacity); return; }
            if ((j.AutoGather || automaticOrder) && Gather([new Need(formula.Item){Short=count,Route=formula.Job==18?Route.Fishing:Route.Gather}],now)) return;
            lease.Release(); Status((j.AutoGather||automaticOrder) ? gatherHint : $"Gather {formula.Name} at rating {farm.Tier} or higher, or enable a Gathering route.");return;
        }
        if (Plan.Left(order,stock,formula)==0) { FinishOrder(j,order,"Order complete"); return; }
        if (!stock.Space(Math.Max(j.Reserve,farm?.Free??0))) { Stop("Inventory reserve reached.",fault:Fault.Capacity); return; }
        if(ActiveLeves?.Request.Storage!=false && j.AutoStorage && plan.Needs.Count>0)
        {
            // Reuse an intermediate held in storage before acquiring its raw inputs.
            foreach(var n in plan.Needs.Values.Where(x=>x.Planned>0 && x.Total>x.Held))
            {
                if(j.Sources.GetValueOrDefault(n.Item)?.Method is not (null or Route.Auto))continue;
                var source=AccessibleStorage(n.Item);
                if(source==Route.Auto)continue;
                if(OwnSaddle && source==Route.Retainer && CloseSaddle())return;
                if(source!=Route.Auto && Withdraw(j,new Need(n.Item){Route=source,Short=n.Total-n.Held},now))return;
            }
        }
        var missing=plan.Needs.Values.Where(n=>n.Short>0).ToArray();
        if(ActiveLeves==null && j.AutoStorage && missing.Length>0)
        {
            foreach(var n in missing)
            {
                if(n.Item<=19 || j.Sources.GetValueOrDefault(n.Item)?.Method is not (null or Route.Auto) ||
                    order.Source!=Route.Auto)continue;
                var source=AccessibleStorage(n.Item);
                if(source!=Route.Auto)n.Route=source;
            }
            missing=missing.OrderByDescending(n=>n.Route is Route.Saddlebag or Route.Retainer).ToArray();
        }
        if(ActiveLeves is {} active && missing.Length>0)
        {
            // Remote observations suggest a route but never manufacture a bag receipt.
            foreach(var n in missing)
            {
                if(active.Request.Storage && j.AutoStorage && n.Item>19 &&
                    j.Sources.GetValueOrDefault(n.Item)?.Method is null or Route.Auto)
                {
                    var storage=SuggestedStorage(n.Item);
                    if(storage!=Route.Auto)n.Route=storage;
                }
                if(n.Route!=Route.Auto)continue;
                if(active.Request.Gather && (catalog.NativeSites.ContainsKey(n.Item) || catalog.Nodes.ContainsKey(n.Item)
                    || catalog.All.ContainsKey(n.Item|0x80000000u)))continue;
                if(active.Request.Hunt && j.AutoHunt && j.Sources.GetValueOrDefault(n.Item)?.Monster>0)n.Route=Route.Monster;
                else if(active.Request.Buy && j.BuyMaterials && j.Lists.SelectMany(l=>l.Items)
                    .Any(w=>w.Item==n.Item && w.Currency==1 && w.Enabled && w.When==Trigger.Material))n.Route=Route.Exchange;
            }
            missing=missing.OrderByDescending(n=>n.Route is Route.Saddlebag or Route.Retainer).ToArray();
        }
        if(OwnSaddle && !missing.Any(n=>n.Route==Route.Saddlebag) && CloseSaddle())return;
        if (missing.Length>0)
        {
            var storageNeed = condition[OccupiedSummoningBell]?missing.FirstOrDefault(x=>x.Route==Route.Retainer):
                Window("InventoryBuddy")?missing.FirstOrDefault(x=>x.Route==Route.Saddlebag):null;
            if (Withdraw(j,storageNeed??missing[0],now)) return;
            if (ActiveLeves is {} linked && missing[0].Route is Route.Retainer or Route.Saddlebag &&
                (!linked.Request.Storage || !j.AutoStorage))
            { Stop("A storage source is assigned. Enable retrieval in both Workshop and Leves.",fault:Fault.MissingMaterials);return; }
        }
        if (condition[OccupiedSummoningBell] || Window("InventoryBuddy") || condition[OccupiedInEvent] || condition[Occupied] || condition[Casting])
        { Status("Finish the current interaction to continue."); return; }
        var route=ProductionRoute.For(j,automaticOrder);
        var next=route.Next(missing,AtInn,Loaded("Lifestream"),Loaded("Artisan"));
        if (missing.Length>0)
        {
            if(order.Strategy==AcquisitionMode.GatherFirst && next==NextStage.Gather && ActiveLeves?.Request.Gather!=false && Gather(missing,now))return;
            if(stops.Values.FirstOrDefault(row=>missing.Any(n=>n.Item==row.Item && n.Route==Route.Exchange)) is {} seller)
            { BeginVendor(j,order,seller,now); return; }
            if (order.Strategy!=AcquisitionMode.GatherFirst && next==NextStage.Gather && ActiveLeves?.Request.Gather!=false && Gather(missing,now)) return;
            if (order.Strategy!=AcquisitionMode.SelfSufficient && j.BuyMaterials && ActiveLeves?.Request.Buy!=false)
                foreach (var n in missing.Where(x=>x.Route==Route.Exchange))
                foreach (var w in j.Lists.SelectMany(l=>l.Items).Where(w=>w.Item==n.Item && w.When==Trigger.Material))
                    if (Buy(j,w,n.Short,order)) return;
            if (j.AutoHunt && ActiveLeves?.Request.Hunt!=false && missing.FirstOrDefault(x=>x.Route==Route.Monster) is {} hunt)
            { BeginHunt(j,hunt,now); return; }
            lease.Release();
            var n0=missing[0];
            string why=next==NextStage.Gather ? gatherHint :
                !route.Gather && missing.Any(n=>GatherRoute(n.Route)) ? "Gathering off. Choose Gather + craft." :
                $"{n0.Route} source. Check Materials.";
            if(supplyReason.Length>0)why=supplyReason;
            if(ActiveLeves!=null)
            {
                if(n0.Route==Route.Exchange && marketMessage.Length>0)why=marketMessage;
                Stop($"{catalog.Name(n0.Item)} × {n0.Short} · {why}",fault:Fault.MissingMaterials);return;
            }
            Status($"{catalog.Name(n0.Item)} × {n0.Short} · {why}"); return;
        }
        switch (next)
        {
            case NextStage.Travel: Travel(farm?.Inn ?? j.Inn,now); return;
            case NextStage.EnterInn:
                lease.Release(); Status(ActiveLeves!=null?"Leves travel is off. Enter an inn manually.":
                    "Inn travel off. Choose Gather + craft or enter an inn."); return;
            case NextStage.NeedLifestream:
                lease.Release(); Status("Load Lifestream for inn travel or enter an inn."); return;
            case NextStage.WaitForArtisan:
                lease.Release(); Status("Inn verified. Unload Artisan to let Workshop craft."); return;
            case NextStage.PrepareCraft: break;
            default: Stop("Recheck ingredient sources."); return;
        }
        if (plan.Steps.FirstOrDefault() is not {} step) { Stop("No craftable step.",fault:Fault.Subcraft); return; }
        if (!Gear(j,step.Recipe.Job,now)) return;
        StartCraft(j,order,step,farm,now,false);
    }
    private void StartCraft(Journal j, Order order, Step step, FarmProfile? farm, long now, bool repeat)
    {
        if (step.Final && order.RequireHq && !step.Recipe.Hq) { Stop("Recipe cannot be HQ.",fault:Fault.Quality); return; }
        var yield = step.Recipe.Collectable?step.Recipe.Yield:1;
        if (!stock.Space(Math.Max(j.Reserve,farm?.Free??0),yield)) {Stop("Insufficient room for this synthesis.",fault:Fault.Capacity);return;}
        if(engine!=null)
        {
            var batch=ActiveLeves;
            engine.ReservedHq=batch?.HqFloor;
            engine.ReservedNq=null;
            if(batch?.Request.RequireHq==true)
                engine.ReservedHq=batch.Goals.ToDictionary(x=>x.Key,x=>x.Value+batch.ProductReserve.GetValueOrDefault(x.Key));
            if(batch?.Request.PreserveHq==true)
                engine.ReservedNq=batch.Goals.ToDictionary(x=>x.Key,x=>x.Value+batch.ProductReserve.GetValueOrDefault(x.Key));
        }
        craftGoal=CraftGoal.For(order,step,j.Craft,farm?.Tier??0,deliveryEnabled?deliveryTier:0);
        baseline.Clear();craftStarted=now;
        foreach(var part in step.Recipe.Parts)baseline[part.Item]=stock.Count(part.Item);
        craft = step; before=stock.Count(step.Recipe.Item); beforeHq=stock.Hq.GetValueOrDefault(step.Recipe.Item);
        territory=client!.TerritoryType; completedAt=0;
        Craft(j,order,step,now,repeat);
    }
    private void Travel(int inn,long now)
    {
        if (inn < 0 || inn>=InnNames.Length) { Stop("Check selected inn."); return; }
        try
        {
            if (Gate<bool>("Lifestream.IsBusy")) { Stop("Lifestream is busy."); return; }
            if (!ApproveTravel(0) || !ReserveTravel("Inn travel")) return;
            pi!.GetIpcSubscriber<int?,object>("Lifestream.EnqueueLocalInnShortcut").InvokeAction(inn==0?null:inn-1);
            traveling=true; trip.Start(inn,now); Status("Traveling to inn · "+InnNames[inn]);
        }
        catch { Stop("Lifestream inn shortcut unavailable. Update Lifestream or enter an inn."); }
    }
    private void CheckTravel(Journal j,long now)
    {
        if (!Loaded("Lifestream") || !lease.IsHeld) { Stop("Lost inn travel control. Check Lifestream."); return; }
        var arrival=trip.Observe(now,Gate<bool>("Lifestream.IsBusy"),AtInn);
        if (arrival==Arrival.Wait) return;
        if (arrival==Arrival.TimedOut) { Stop("Inn unavailable. Enter manually and restart."); return; }
        traveling=false;
        if (arrival==Arrival.Verified)
        { dirty=true; progressAt=now; settleUntil=now+5500; Status("Inn verified. Rechecking materials and gear."); return; }
        if (!alternate && j.AltInn>0 && j.AltInn!=trip.Destination)
        { alternate=true; Travel(j.AltInn,now); return; }
        Stop("Inn arrival unconfirmed. Enter an inn room manually.");
    }
    private void Craft(Journal j,Order order,Step step,long now,bool repeat=false)
    {
        if (completedAt==0)
        {
            var outcome = engine!.Tick(step.Recipe.Id,!step.Final,step.Final?order.Rotation:"",
                craftGoal.RequireHq,craftGoal.Profile,craftGoal.Target,craftGoal.MinRating,repeat);
            Status(step.Recipe.Name+" · "+engine.Status);
            if (outcome==CraftResult.Running) return;
            if (outcome!=CraftResult.Completed)
            { if (outcome==CraftResult.Failed) { session!.Failed++; signals?.Emit(SignalKind.ActionFailed,Math.Min(100000,session.Failed)); } Stop(engine.Status,fault:!step.Final?Fault.Subcraft:Fault.Recovery); return; }
            completedAt=now; dirty=true;
            return;
        }
        int made=stock.Count(step.Recipe.Item)-before;
        if (made != step.Recipe.Yield)
        { if (now-completedAt>5000) Stop("Output unconfirmed. Reconcile inventory before restarting.",fault:Fault.ItemMismatch); return; }
        int hq=Math.Clamp(stock.Hq.GetValueOrDefault(step.Recipe.Item)-beforeHq,0,made);
        var ok = craftGoal.Accepts(made,hq);
        CountMaterials(session!,step.Recipe,made,now);
        j.LifetimeCrafts++;
        session!.Crafts++; session.Items+=made; session.Hq+=hq;
        if (!step.Final) { session.Intermediate+=made; session.IntermediateHq+=hq; }
        else if (ok) order.Done+=made;
        if (stock.Ratings.TryGetValue(step.Recipe.Item,out var tier))
        { session.Collectables++; session.Ratings[tier]=session.Ratings.GetValueOrDefault(tier)+1; }
        craft=null; completedAt=0; dirty=true; progressAt=now; settleUntil=now+12000;
        completedRecipe=step.Recipe.Id; closeLogAt=now+700;
        if(step.Final && order.NormalOnly && hq>0)
            Stop("HQ produced. NQ-only delivery requires manual review. No automatic retry.",fault:Fault.Quality);
        else if (!ok) Stop($"{step.Recipe.Name} did not meet the HQ requirement. Check your bags before resuming.",fault:Fault.Quality);
        else Status("Verified "+step.Recipe.Name+(hq==made?" HQ":"")+" × "+made);
        Persist();
    }
}
