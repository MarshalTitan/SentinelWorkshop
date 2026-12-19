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
    private CraftEngine? engine;
    private Session? session;
    private bool running, repairHold, traveling, alternate, confirmedIdle;
    internal Plan all = new();
    private Plan plan = new();
    private long progressAt, travelAt, blockedAt, probeAt;
    private Step? craft;
    private int before, beforeHq;
    private uint territory;
    private long completedAt, settleUntil;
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
    }
    private void OnPlugins(IActivePluginsChangedEventArgs _) { invalidate = true; confirmedIdle = false; }
    private T Gate<T>(string name) => pi!.GetIpcSubscriber<T>(name).InvokeFunc();
    private T Gate<T,U>(string name,U input) => pi!.GetIpcSubscriber<U,T>(name).InvokeFunc(input);
    private void Do(string name) => pi!.GetIpcSubscriber<object>(name).InvokeAction();
    private bool Blocked()
    {
        if (Guarded.Any(Loaded) && !confirmedIdle)
        { Stop("Pause Leves and Scheduler, then confirm in Plugins."); return true; }
        foreach (var (name, check) in Checks)
        {
            if (!Loaded(name) || name=="Lifestream" && (traveling || runId!=null)
                || name=="GatherBuddyReborn" && runId!=null || name=="Artisan" && craft!=null) continue;
            if (Gate<bool>(check)) { Stop(name+" is busy. Pause its automation first."); return true; }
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
        var stage = j.Pending!=null?"Exchange":craft!=null?"Crafting":traveling?"Traveling":repairHold?"Repair":runId!=null?"Gathering":huntId!=0?"Hunting":"Production";
        return $"{Clean(title,38)} · {o.Done}/{o.Quantity}\n{(running?"Running":"Paused")} · {stage} · {j.Orders.Count} orders";
    }
    private void Start(Journal j)
    {
        if (!Live || running || j.Pending != null || j.Orders.Count==0 || index!=null || saveFailed || engine==null)
        { Tell("Resolve pending receipts or unavailable data first."); return; }
        if (!catalog.All.TryGetValue(j.Orders[0].Recipe, out var row)) { Tell("Missing recipe."); return; }
        invalidate=true;
        RefreshProviders(Environment.TickCount64);
        if (Guarded.Any(Loaded) && !confirmedIdle) { Tell("Pause Leves and Scheduler, then confirm in Plugins."); settings.Page=12; return; }
        engine.Stop();
        running=true; progressAt=Environment.TickCount64; tickAt=0; alternate=false; blockedAt=0;
        BeginSession(j,j.Orders[0],row);
        Status("Checking the production plan"); Changed(); Persist();
    }
    private void BeginSession(Journal j, Order o, Formula r)
    {
        o.Began ??= Clock();
        session = new(){ At=Clock(), End=Clock(), Order=o.Id, Name=r.Name };
        j.History.Insert(0,session);
        if (j.History.Count>500) j.History.RemoveRange(500,j.History.Count-500);
        capRisk=false; attempts=0; progressAt=Environment.TickCount64; alternate=false;
    }
    private void Stop(string text, bool cancelOrder = true)
    {
        var was=running;
        running=false;
        try { engine?.Stop(); } catch { }
        try { CancelGather(); } catch { }
        try { CancelHunt(); } catch { }
        try { if (traveling && Gate<bool>("Lifestream.IsBusy")) Do("Lifestream.Abort"); } catch { }
        if (session != null) { session.Outcome=text; session.End=Clock(); }
        session=null; moving=null; traveling=false; runId=null; craft=null;
        lease.Release();
        equipJob=0; repairHold=false; confirmedIdle=false; blockedAt=0; completedAt=0;
        if (Book == null) return;
        if (cancelOrder && Book.Pending != null && Live) Poll(Book,Environment.TickCount64,true);
        if (!was) return;
        Status(text); Changed();
    }
    private void FinishOrder(Journal j, Order o, string reason)
    {
        if (session!=null) { session.Outcome=reason; session.End=Clock(); session=null; }
        j.Orders.Remove(o);
        lease.Release();
        if (j.Orders.Count==0) Stop(reason);
        else Status("Checking next order");
        Changed(); Persist();
    }
    private bool Unsafe => condition![BetweenAreas] || condition[BetweenAreas51] || condition[LoggingOut] || condition[OccupiedInCutSceneEvent];
    internal static bool NeedsRepair(int condition,int threshold) => condition < 0 || condition<100 && condition<=threshold;
    internal static bool EnoughMatter(int held,int reserve,int damaged) =>
        reserve>=0 && held>=reserve && held-reserve>=Math.Max(1,damaged);
    private bool CheckRepair(Journal j,long now)
    {
        int threshold = readiness?.RepairEnabled == true ? Math.Clamp(readiness.RepairThreshold,1,100) : j.Repair;
        if (!NeedsRepair(stock.Condition,threshold))
        {
            if (repairHold)
            {
                repairHold=false; dirty=true; progressAt=now;
                Status("Repairs verified. Rechecking equipment and materials."); return true;
            }
            return false;
        }
        if (!repairHold) { repairHold=true; progressAt=now; CancelGather(); CancelHunt(); }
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
        plan=Plan.Build(catalog,j,stock,true);
        all=j.Orders.Count>1? Plan.Build(catalog,j,stock):plan;
        Refresh();
    }
    private void Tick(Journal j,long now)
    {
        if (Unsafe || objects?.LocalPlayer == null)
        {
            if (running && !traveling && runId==null) Stop("Transition interrupted the order. Check inventory.");
            else if (running && now-progressAt > 180000) Stop("Transition timed out.");
            return;
        }
        if (!running) engine?.UpdatePreview();
        if (dirty || now>=inventoryAt || moving!=null || completedAt>0)
        {
            inventoryAt=now+(running?1100:5000);
            if (ReadStock() is not {} state)
            { if (running) Stop("Inventory unavailable. Check bags and restart."); return; }
            bool changed=dirty || stock.Bags.Count!=state.Bags.Count || state.Bags.Any(p=>stock.Count(p.Key)!=p.Value);
            stock=state;
            if (changed || running) { preview=null; Recalculate(j); }
        }
        if (j.Pending!=null)
        {
            lease.Release();
            Poll(j,now);
            return;
        }
        if (!running) return;
        if (client!.IsPvP || condition![BoundByDuty] || condition[BoundByDuty56] || condition[BoundByDuty95] || objects.LocalPlayer.IsDead)
        { Stop("Unavailable while dead, in PvP or in a duty."); return; }
        if (j.Orders.FirstOrDefault() is not {} order || !catalog.All.TryGetValue(order.Recipe,out var formula)
            || order.Farm!=null && !j.Farms.Any(x=>x.Id==order.Farm && x.Recipe==formula.Id))
        { Stop("The order or scrip profile changed."); return; }
        if (session==null) BeginSession(j,order,formula);
        if (session!.Order!=order.Id) { Stop("Order changed. Review the queue."); return; }
        session.End=Clock();
        if (craft==null && now-progressAt>Math.Clamp(j.StallMinutes,1,240)*60000L) { Stop("No verified progress. Check the current source."); return; }
        if (saveFailed) { Stop("Settings could not be saved."); return; }
        RefreshProviders(now);
        if (Blocked()) return;
        if (traveling) { CheckTravel(j,now); return; }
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
                { Stop("Stock changed before synthesis. Recheck the plan."); return; }
                if (CheckRepair(j,now)) { engine?.Stop(); craft=null; return; }
            }
            Craft(j,order,craft,now); return;
        }
        if (moving is {} transfer) { VerifyMove(transfer,now); return; }
        if (now<settleUntil && (condition[Crafting] || condition[Occupied])) return;
        if (condition[Crafting] || condition[Performing] || condition[OccupiedInQuestEvent] || condition[InCombat] && huntId==0)
        { Stop("A different activity requires control. Resolve it and restart."); return; }
        if (now>=blockedAt)
        {
            blockedAt=now+1000;
            readiness = Loaded("SentinelHub")?JsonConvert.DeserializeObject<SentinelCore.Ipc.Production.Readiness>(Gate<string>(SentinelCore.Ipc.Production.HubState)):null;
            if (Loaded("SentinelHub") && readiness==null) { Stop("Waiting for a compatible Hub Readiness provider."); return; }
        }
        if (CheckRepair(j,now)) return;
        if (readiness?.Busy==true) { Status("Waiting for Hub · "+readiness.Status); return; }
        if (!lease.TryAcquire()) { Status("Waiting for "+SentinelActivityLease.CurrentOwner); return; }
        if (plan.Error!="") { Stop(plan.Error); return; }
        if (runId!=null) { CheckGather(j,now); return; }
        if (huntId>0) { CheckHunt(j,now); return; }
        var farm = j.Farms.Find(x=>x.Id==order.Farm);
        if (farm!=null && !Loaded("SentinelExchange")) { Stop("Scrip profiles need Sentinel Exchange. Regular crafting works independently.");return; }
        if (farm!=null && formula.Gathered && !CreditGathered(order,formula,farm)) return;
        if (farm!=null && FarmStep(j,order,farm,formula,Clock())) return;
        if (formula.Gathered && farm!=null)
        {
            if (condition[OccupiedInEvent] || condition[Occupied] || condition[Casting]) { Status("Close the current interaction.");return; }
            int count=GatherQuantity(stock.Slots,j.Reserve,farm.Free,order.Quantity-order.Done);
            if (count<1) { Stop("Collectable inventory reserve reached."); return; }
            if (j.AutoGather && Gather([new Need(formula.Item){Short=count,Route=formula.Job==18?Route.Fishing:Route.Gather}],now)) return;
            lease.Release(); Status($"Gather {formula.Name} at rating {farm.Tier} or higher, or enable a supported Gathering route.");return;
        }
        if (Plan.Left(order,stock,formula)==0) { FinishOrder(j,order,"Order complete"); return; }
        if (!stock.Space(Math.Max(j.Reserve,farm?.Free??0))) { Stop("Inventory reserve reached."); return; }
        var missing=plan.Needs.Values.Where(n=>n.Short>0).ToArray();
        if (missing.Length>0)
        {
            var storageNeed = condition[OccupiedSummoningBell]?missing.FirstOrDefault(x=>x.Route==Route.Retainer):
                Window("InventoryBuddy")?missing.FirstOrDefault(x=>x.Route==Route.Saddlebag):null;
            if (Withdraw(j,storageNeed??missing[0],now)) return;
        }
        if (condition[OccupiedSummoningBell] || Window("InventoryBuddy") || condition[OccupiedInEvent] || condition[Occupied] || condition[Casting])
        { Status("Finish the current interaction to continue."); return; }
        if (missing.Length>0)
        {
            if (j.AutoGather && Gather(missing,now)) return;
            if (j.BuyMaterials)
                foreach (var n in missing.Where(x=>x.Route==Route.Exchange))
                foreach (var w in j.Lists.SelectMany(l=>l.Items).Where(w=>w.Item==n.Item && w.When==Trigger.Material))
                    if (Buy(j,w,n.Short,order)) return;
            if (j.AutoHunt && missing.FirstOrDefault(x=>x.Route==Route.Monster) is {} hunt)
            { BeginHunt(j,hunt,now); return; }
            lease.Release();
            Status($"Waiting for {catalog.Name(missing[0].Item)} × {missing[0].Short}. See Materials."); return;
        }
        if (!AtInn)
        {
            if (!j.AutoInn || !Loaded("Lifestream"))
            { lease.Release(); Status("Enter an inn room. Public crafting is blocked."); return; }
            Travel(farm?.Inn ?? j.Inn,now); return;
        }
        if (plan.Steps.FirstOrDefault() is not {} step) { Stop("No craftable step."); return; }
        if (!Gear(j,step.Recipe.Job,now)) return;
        if (step.Final && order.RequireHq && !step.Recipe.Hq) { Stop("Recipe cannot be HQ."); return; }
        var yield = step.Recipe.Collectable?step.Recipe.Yield:1;
        if (!stock.Space(Math.Max(j.Reserve,farm?.Free??0),yield)) {Stop("Insufficient room for this synthesis.");return;}
        craft = step; before=stock.Count(step.Recipe.Item); beforeHq=stock.Hq.GetValueOrDefault(step.Recipe.Item);
        territory=client.TerritoryType; completedAt=0;
        Craft(j,order,step,now);
    }
    private void Travel(int inn,long now)
    {
        if (inn < 0 || inn>=InnNames.Length) { Stop("Check selected inn."); return; }
        if (Gate<bool>("Lifestream.IsBusy")) { Stop("Lifestream is busy."); return; }
        pi!.GetIpcSubscriber<int?,object>("Lifestream.EnqueueLocalInnShortcut").InvokeAction(inn==0?null:inn-1);
        traveling=true; travelAt=now; Status("Traveling to inn · "+InnNames[inn]);
    }
    private void CheckTravel(Journal j,long now)
    {
        if (now-travelAt>150000) { Stop("Inn unavailable. Enter manually and restart."); return; }
        if (Gate<bool>("Lifestream.IsBusy") || now-travelAt<4000) return;
        traveling=false;
        if (AtInn) { dirty=true; progressAt=now; return; }
        if (!alternate && j.AltInn>0 && j.AltInn!=j.Inn)
        { alternate=true; Travel(j.AltInn,now); return; }
        Stop("Inn arrival unconfirmed. Enter an inn room manually.");
    }
    private void Craft(Journal j,Order order,Step step,long now)
    {
        if (completedAt==0)
        {
            var outcome = engine!.Tick(step.Recipe.Id,!step.Final,step.Final?order.Rotation:"",
                step.Final && order.RequireHq,step.Final?order.Profile:0,step.Final?order.Target:0);
            Status(step.Recipe.Name+" · "+engine.Status);
            if (outcome==CraftResult.Running) return;
            if (outcome!=CraftResult.Completed)
            { if (outcome==CraftResult.Failed) session!.Failed++; Stop(engine.Status); return; }
            completedAt=now; dirty=true;
            return;
        }
        int made=stock.Count(step.Recipe.Item)-before;
        if (made != step.Recipe.Yield)
        { if (now-completedAt>5000) Stop("Output unconfirmed. Reconcile inventory before restarting."); return; }
        int hq=Math.Clamp(stock.Hq.GetValueOrDefault(step.Recipe.Item)-beforeHq,0,made);
        var ok = !step.Final || !order.RequireHq || hq==made;
        session!.Crafts++; session.Items+=made; session.Hq+=hq;
        if (!step.Final) session.Intermediate+=made;
        else if (ok) order.Done+=made;
        if (stock.Ratings.TryGetValue(step.Recipe.Item,out var tier))
        { session.Collectables++; session.Ratings[tier]=session.Ratings.GetValueOrDefault(tier)+1; }
        craft=null; completedAt=0; dirty=true; progressAt=now; settleUntil=now+5500;
        if (!ok) Stop("The result did not meet the HQ requirement.");
        else Status("Verified "+step.Recipe.Name+" × "+made);
        Persist();
    }
}
