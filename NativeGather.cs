using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private sealed class GatheringRun(uint item, int held, int goal, uint from, NativeDestination route, long now)
    {
        internal readonly uint Item = item, Origin = from, Teleport = route.Teleport;
        internal readonly NativeSite Site = route.Site;
        internal readonly int Goal = goal;
        internal int Previous = held;
        internal bool TeleportSent, Arrived, Equipped, Visited, Closing, Confirmed, AttemptedMount;
        internal long Next, Opened, Deadline = now+120000, LastClick, MoveLimit;
        internal uint Point;
        internal ulong Node;
        internal bool Flying;
        internal TravelAck Await;
        internal Vector3 Destination, Start;
        internal Vector3? Endpoint;
        internal Task<List<Vector3>>? Path;
        internal CancellationTokenSource? Query;
        internal int Probe, Failed, Integrity = -1;
        internal Vector3[]? Search;
        internal readonly Dictionary<ulong,long> IgnoreUntil = [];
        internal int Observe(int count)
        {
            int gain = FarmGuard.Increase(count,Previous,Goal);
            Previous = Math.Max(Previous,count);
            return gain;
        }
    }

    private GatheringRun? native;
    private bool NativeGathering => native != null;
    private readonly Dictionary<uint, Task<Dictionary<uint,Vector3[]>>> nativeLocations = [];

    private unsafe bool NativeGearAvailable(uint job)
    {
        if (player!.ClassJob.RowId==job) return true;
        var module=RaptureGearsetModule.Instance();
        if (module==null || module->CharacterContentId!=character) return false;
        int assignment=Book!.Gearsets.GetValueOrDefault(job);
        if (assignment!=0) return assignment>0 && SavedGearJob(module,assignment-1)==job;
        for (int i=0;i<module->Entries.Length;i++)
            if (SavedGearJob(module,i)==job) return true;
        return false;
    }

    private unsafe bool StartNative(Need[] list,long now)
    {
        if (native!=null) return true;
        gatherHint = "No ordinary MIN/BTN node. Use GatherBuddy for special routes.";
        if (!list.Any(n=>NativePlan.Eligible(n) && HasNative(n.Item))) return false;
        if (!nav.Compatible) { gatherHint="Built-in gathering needs MappingTheRealm 2.0+. "+nav.Status;return false; }
        var jobs = data!.GetExcelSheet<ClassJob>();
        int miner = player!.GetClassJobLevel(jobs.GetRow(16));
        int botanist = player.GetClassJobLevel(jobs.GetRow(17));
        uint zone = client!.TerritoryType;
        bool Unlocked(uint id) => ActiveLeves?.Request.Teleport!=false && Loaded("Lifestream") && UIState.Instance()!=null && UIState.Instance()->IsAetheryteUnlocked(id);
        gatherHint = "Check gathering levels, attunements and Lifestream.";
        foreach (var need in Projection.Cluster(list,catalog.NativeSites,zone))
        {
            if (!NativePlan.Eligible(need) || !catalog.NativeSites.TryGetValue(need.Item,out var sites)) continue;
            bool both=sites.Any(x=>x.Job==16) && sites.Any(x=>x.Job==17);
            foreach (var route in NativePlan.Routes(sites,zone,player.ClassJob.RowId,miner,botanist,Unlocked,
                         !both || NativeGearAvailable(16),!both || NativeGearAvailable(17)))
            {
                int held=stock.Count(need.Item);
                if (!NativePlan.Goal(need.Item,held,need.Short,out var goal))
                { Stop("Gathering target exceeds inventory limits. Split the order.");return true; }
                if (Window("Gathering") || condition![Gathering] || condition[InFlight] ||
                    nav.Busy)
                { Stop("Finish gathering, land and pause other movement first.");return true; }
                if (!ReserveTravel("Gathering")) return true;
                var site=route.Site;
                if (!nativeLocations.ContainsKey(site.Zone))
                    nativeLocations[site.Zone]=Task.Run(()=>NodeLocations.Load(data,site.Zone),cancel.Token);
                native=new(need.Item,held,goal,zone,route,now);
                gatherHint="";
                Status($"Preparing {Job(site.Job)} · {catalog.Name(need.Item)} · {site.Area}");
                return true;
            }
        }
        return false;
    }

    private void CountNative(Journal j,GatheringRun r,Stock bags,long now)
    {
        if (session==null || r.LastClick==0) return;
        int gain=r.Observe(bags.Count(r.Item));
        if (gain<=0) return;
        session.Gathered+=gain;GatherGain(r.Item,gain);
        CreditOrdinary(j,gain);
        progressAt=now;
        r.Failed=0;
        SaveSoon();
    }

    private void CancelNative()
    {
        if (native is not {} r) return;
        native=null;
        try
        {
            if (Live && !Unsafe && Book is {} j && session!=null && r.LastClick!=0)
                CountNative(j,r,framework?.IsInFrameworkUpdateThread==true ? ReadStock()??stock : stock,Environment.TickCount64);
        }
        finally { HaltNative(r); }
    }

    private unsafe void CheckNative(Journal j,long now)
    {
        if (native is not {} r) return;
        if (!Live || !lease.IsHeld || !nav.Compatible || condition![InCombat] || condition[PreparingToCraft] ||
            condition[Performing] || condition[OccupiedSummoningBell] || plan.Error.Length>0)
        { Stop("Gathering interrupted. Check character, equipment and route.");return; }
        CountNative(j,r,stock,now);
        if (!TravelReady(ref r.Await,r.Next,now,r.Site.Zone)) return;
        r.Next=0;
        if (Window("SelectYesno"))
        {
            if (!NativeExitPrompt(r,now)) Stop("Resolve the game prompt before gathering.");
            return;
        }
        if (Window("ContentsFinderConfirm") || Window("InputNumeric") || Window("SelectString") || Window("Talk") ||
            Window("GatheringMasterpiece") || Window("InventoryBuddy"))
        { Stop("Another interaction interrupted gathering.");return; }
        if (objects?.LocalPlayer is not {} me || Unsafe) return;
        var site=r.Site;
        uint zone=client!.TerritoryType;
        if (zone!=site.Zone && (zone!=r.Origin || r.Arrived) || zone!=r.Origin && !r.TeleportSent)
        { Stop("Unexpected territory during gathering.");return; }
        if (now>r.Deadline)
        { Stop($"Gathering timed out · Check {Job(site.Job)} access and navigation in {site.Area}.");return; }
        if (r.Opened!=0)
        {
            if (player!.ClassJob.RowId!=site.Job) { Stop("Gathering job changed.");return; }
            WorkNativeNode(j,r,me.Position,now);
            return;
        }
        if (condition[Gathering] || condition[ExecutingGatheringAction] || Window("Gathering"))
        { Stop("An unrelated gathering window is active.");return; }
        if (stock.Count(r.Item)>=r.Goal)
        {
            CancelNative();
            dirty=true;
            progressAt=now;
            Status($"Gathered {catalog.Name(r.Item)} · Rechecking inventory");
            return;
        }
        if (!stock.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==j.Orders[0].Farm)?.Free??0)))
        { Stop("Gathering reached your inventory reserve.");return; }
        if (condition[Casting] || me.IsCasting || condition[MountOrOrnamentTransition] || condition[Mounting] || condition[Mounting71] ||
            condition[Occupied] || condition[OccupiedInEvent] || condition[OccupiedInQuestEvent]) return;
        if (!r.Equipped)
        {
            // A different job or a teleport still requires dismounting.
            var prefs=nav.Optimization;
            if (condition[Mounted] && !(prefs.Enabled && prefs.RemainMounted && zone==site.Zone &&
                player!.ClassJob.RowId==site.Job && equipJob==0))
            { NativeDismount(r,now);return; }
            if (!Gear(j,site.Job,now)) return;
            r.Equipped=true;
        }
        if (player!.ClassJob.RowId!=site.Job) { Stop("Gathering job changed.");return; }
        if (zone!=site.Zone)
        {
            if (r.TeleportSent) return;
            if (nav.Busy || r.Teleport==0 || !Loaded("Lifestream") || !site.Teleports.Contains(r.Teleport) ||
                UIState.Instance()==null || !UIState.Instance()->IsAetheryteUnlocked(r.Teleport) || Gate<bool>("Lifestream.IsBusy"))
            { Stop($"No available teleport to {site.Area}.");return; }
            var am=ActionManager.Instance();
            if (am==null || am->AnimationLock>0 || am->GetActionStatus(ActionType.Action,5)!=0) return;
            if(!ApproveTravel(r.Teleport))return;
            if (!pi!.GetIpcSubscriber<uint,byte,bool>("Lifestream.Teleport").InvokeFunc(r.Teleport,0))
            { Stop($"Lifestream declined teleport to {site.Area}.");return; }
            r.TeleportSent=true;r.Await=TravelAck.Teleport;r.Next=now+900;
            Status($"Traveling to {site.Area} · {catalog.Name(r.Item)}");
            return;
        }
        if (!r.Arrived)
        {
            if (r.TeleportSent && Loaded("Lifestream") && Gate<bool>("Lifestream.IsBusy"))
            { Status("Waiting for Lifestream to finish gathering travel."); return; }
            r.Arrived=true;r.Deadline=now+180000;
            r.Next=nav.Optimization.Enabled && nav.Optimization.ResumeAfterTeleport && nav.IsReady ? now : now+800;
            Status($"Checking {Job(site.Job)} nodes · {site.Area}");
            return;
        }
        if (Loaded("Lifestream") && Gate<bool>("Lifestream.IsBusy"))
        { Stop("Another Lifestream route started.");return; }
        if (r.Search==null)
        {
            var loading=nativeLocations[zone];
            if (!loading.IsCompleted) return;
            var known=loading.IsCompletedSuccessfully ? loading.Result : [];
            var exact=site.Points.Where(known.ContainsKey).SelectMany(p=>known[p]).Distinct()
                .OrderBy(p=>Vector3.DistanceSquared(me.Position,p));
            r.Search=[..exact,..NodeLocations.SearchProbes(data!,site.Base)];
        }
        if (!condition[Mounted] && !nav.RecoveringObstacle)
        {
            uint effect=site.Job==16?225u:217u;
            if (!me.StatusList.Any(s=>s.StatusId==effect))
            {
                uint action=site.Job==16?227u:210u;
                var am=ActionManager.Instance();
                if (am!=null && am->AnimationLock<=0 && am->GetActionStatus(ActionType.Action,action)==0)
                { am->UseAction(ActionType.Action,action);r.Next=now+1600; }
                Status(site.Job==16?"Activating Prospect.":"Activating Triangulate.");
                return;
            }
        }
        RouteNative(r,me.Position,now);
    }

    private static unsafe void NativeDismount(GatheringRun r,long now)
    {
        var am=ActionManager.Instance();
        if (am!=null && am->GetActionStatus(ActionType.Mount,0)==0)
        { if (am->UseAction(ActionType.Mount,0)) r.Await=TravelAck.Dismount;r.Next=now+1200; }
    }
}
