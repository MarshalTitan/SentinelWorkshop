using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GameAction = Lumina.Excel.Sheets.Action;
using MapSheet = Lumina.Excel.Sheets.Map;

namespace SentinelWorkshop;

public sealed partial class Journal
{
    public int CombatJob, MaxKills=30, Minutes=15, Range=2, Stance;
    public string Actions="";
    public bool Greens, AllowAlone, Approach;
}

internal static class FarmGuard
{
    internal static bool CanRecover(bool approach,bool leaseHeld,bool routeOwned,bool combat,ulong target) =>
        approach && leaseHeld && routeOwned && !combat && target!=0;

    internal static bool Summon(bool requested, float time, int count, bool attempted) =>
        requested && time==0 && count>0 && !attempted;
    internal static bool Complete(int now, int target) => target>0 && now>=target;
    internal static int Increase(int now,int previous,int target) => Math.Max(0, Math.Min(now,target)-previous);
}

// GatherBuddy v1 takes absolute bag targets, not amounts to gather. Keep the
// targets fixed while the planner recalculates shortages on inventory changes.
internal sealed class GatherBatch
{
    private readonly Dictionary<uint,(int Previous,int Goal)> targets = [];

    internal bool Prepare(Need[] list, Stock stock, Func<uint,bool> supported)
    {
        targets.Clear();
        foreach (var n in list)
        {
            if (n.Item==0 || n.Short<=0 || !Feature.GatherRoute(n.Route) || !supported(n.Item)) continue;
            int held=stock.Count(n.Item);
            targets[n.Item]=(held,checked(held+n.Short));
            if (targets.Count>=16) break;
        }
        return targets.Count>0;
    }

    internal string Request() => JsonConvert.SerializeObject(new
    {
        name="Workshop", exclusive=true, countRetainers=false,
        items=targets.Select(x=>new{itemId=x.Key,quantity=x.Value.Goal})
    });

    internal bool Observe(Stock stock,out int gain,Action<uint,int>? observe=null)
    {
        gain=0;
        bool met=targets.Count>0;
        foreach (var (item,target) in targets)
        {
            int count=stock.Count(item);
            if (count>target.Previous)
            {
                var increase=FarmGuard.Increase(count,target.Previous,target.Goal);
                gain+=increase;
                if(increase>0 && increase==count-target.Previous)observe?.Invoke(item,increase);
                targets[item]=(count,target.Goal);
            }
            if (!FarmGuard.Complete(count,target.Goal)) met=false;
        }
        return met;
    }

    internal static string? StartError(JObject reply,out string? id)
    {
        id=null;
        if ((bool?)reply["ok"]!=true)
            return (string?)reply["error"] ?? "List refused. Check gathering gearsets and routes.";
        if (string.IsNullOrWhiteSpace((string?)reply["runId"])) return "No run ID returned. Check active lists.";
        id=(string?)reply["runId"];
        if (reply["rejected"] is JArray rejected && rejected.Count>0)
            return (string?)rejected[0]["reason"] ?? "A requested item was rejected.";
        return (string?)reply["state"] is "running" or "completed" ? null : "Unexpected list state.";
    }

    // Stop has no run ID parameter. Never invoke it for another plugin's list.
    internal static bool Owns(JObject status,string id) =>
        (bool?)status["ok"]!=false && (bool?)status["active"]==true && (string?)status["runId"]==id;

    internal static string? ResultError(JObject reply,string id)
    {
        if ((bool?)reply["ok"]!=true || (string?)reply["runId"]!=id)
            return "Lost the run result. Check GatherBuddy and your inventory.";
        if ((string?)reply["state"]=="completed") return null;
        return "Stopped · "+((string?)reply["reason"] ?? "Check gathering gearsets and routes.");
    }
}

internal sealed partial class Feature
{
    private const uint Green = 4868;
    private string? runId;
    private long gatherPoll,gatherRetryAt;
    private int gatherMisses;
    private string gatherHint="";
    private readonly GatherBatch gatherBatch=new();
    internal static bool GatherRoute(Route route) => route is Route.Gather or Route.Fishing or Route.Auto;
    internal static int GatherQuantity(int free,int reserve,int profile,int wanted) =>
        Math.Max(0,Math.Min(free-Math.Max(reserve,profile),wanted));
    internal static int Credit(Order o,int held)
    {
        o.GatherBaseline??=held;
        long expected=(long)o.GatherBaseline.Value+o.Cycles*(long)o.Quantity+o.Done-o.Sent;
        if (held<expected) return -1;
        return (int)Math.Min(o.Quantity-o.Done,held-expected);
    }
    private bool CreditGathered(Order o,Formula item,FarmProfile farm)
    {
        var first=o.GatherBaseline==null;
        int held=stock.Rated(item.Item,farm.Tier);
        int credit=Credit(o,held);
        if (credit<0) { Stop("Collectables moved outside the order. Recheck ratings and queue."); return false; }
        if (first) return Persist();
        if (credit==0) return true;
        o.Done+=credit;
        session!.Collectables+=credit;
        progressAt=Environment.TickCount64;
        dirty=true;
        return Persist();
    }
    private bool Gather(Need[] list,long now)
    {
        if (!list.Any(n=>n.Short>0 && GatherRoute(n.Route)))
        { gatherHint="Check the selected source in Materials."; return false; }
        if(ActiveLeves?.Request.Gather==false){ gatherHint="Gathering disabled in Leves.";return false; }
        int provider=Book?.GatheringProvider??0;
        if (provider!=2)
        {
            if (StartNative(list,now)) return true;
            if (provider==1 || !Loaded("GatherBuddyReborn")) return false;
        }
        if (ActiveLeves!=null)
        { gatherHint="GatherBuddy cannot enforce Leves travel limits. Use a supported built-in route or prepare this item separately."; return false; }
        if (!Loaded("GatherBuddyReborn"))
        { gatherHint="GatherBuddy Reborn is unavailable."; return false; }
        if (now<gatherRetryAt) return false;
        gatherHint="";
        try
        {
            if (Gate<int>("GatherBuddyReborn.Automation.ApiVersion")!=1)
            { Stop("GatherBuddy Reborn automation API v1 required."); return true; }
            if (!gatherBatch.Prepare(list,stock,id=>Gate<bool,uint>("GatherBuddyReborn.AutoGather.CanGather",id)))
            {
                gatherRetryAt=now+5000;
                gatherHint="No GatherBuddy route. Check Materials.";
                return false;
            }
            if (!ReserveTravel("GatherBuddy Reborn")) return true;
            var reply=JObject.Parse(Gate<string,string>("GatherBuddyReborn.AutoGather.StartList",gatherBatch.Request()));
            if (GatherBatch.StartError(reply,out runId) is {} error)
            { Stop("GatherBuddy · "+Clean(error,100)); return true; }
        }
        catch (OverflowException) { Stop("Gathering target too large. Split the order."); return true; }
        catch (Exception) { Stop("GatherBuddy start failed. Check API v1 and active lists before restarting."); return true; }
        gatherMisses=0; gatherPoll=now+750; Status("GatherBuddy · Acquiring materials");
        return true;
    }
    private void CancelGather()
    {
        gatherRetryAt=0;
        if (runId==null) return;
        var id=runId;
        runId=null;
        var current=JObject.Parse(Gate<string>("GatherBuddyReborn.AutoGather.GetRunStatus"));
        if (GatherBatch.Owns(current,id))
            Gate<bool>("GatherBuddyReborn.AutoGather.Stop");
    }
    private void CheckGather(Journal j,long now)
    {
        if (now<gatherPoll || runId is not {} id) return;
        gatherPoll=now+1000;
        if (!Loaded("GatherBuddyReborn")) { Stop("GatherBuddy unloaded. Check your inventory before restarting."); return; }
        string? activeStatus=null, error=null;
        try
        {
            var current=JObject.Parse(Gate<string>("GatherBuddyReborn.AutoGather.GetRunStatus"));
            // v1 omits ok on a successful status call.
            if ((bool?)current["ok"]==false || current["active"]?.Type!=JTokenType.Boolean)
                throw new InvalidDataException();
            if ((bool?)current["active"]==true)
            {
                if (!GatherBatch.Owns(current,id))
                { runId=null; Stop("GatherBuddy switched lists. Check the active run before restarting."); return; }
                activeStatus=(string?)current["statusText"] ?? "Active";
            }
            else
                error=GatherBatch.ResultError(JObject.Parse(Gate<string,string>("GatherBuddyReborn.AutoGather.GetResult",id)),id);
            gatherMisses=0;
        }
        catch (Exception)
        {
            if (++gatherMisses>=3) Stop("GatherBuddy status lost. Check the active list before restarting.");
            else Status("Rechecking GatherBuddy status");
            return;
        }
        if (activeStatus==null)
        {
            // The final inventory event can land between the normal stock and IPC polls.
            if (ReadStock() is not {} fresh)
            { dirty=true; Status("Rechecking bags after gathering."); return; }
            runId=null;
            stock=fresh; dirty=true;
        }
        bool met=gatherBatch.Observe(stock,out int gain,GatherGain);
        if (gain>0) { session!.Gathered+=gain; CreditOrdinary(j,gain); progressAt=now; SaveSoon(); }
        var order=j.Orders[0];
        var farm=j.Farms.Find(f=>f.Id==order.Farm);
        if (!met && !stock.Space(Math.Max(j.Reserve,farm?.Free??0)))
        { Stop("Gathering stopped at the inventory reserve."); return; }
        if (activeStatus!=null)
        {
            Status(activeStatus.Contains("No Nav Mode",StringComparison.OrdinalIgnoreCase)
                ? "GatherBuddy · Enable Use vnavmesh for automatic movement."
                : "Gathering · "+Clean(activeStatus,100));
            return;
        }
        if (farm!=null && catalog.All[order.Recipe] is {Gathered:true} gathered)
        {
            if (!CreditGathered(order,gathered,farm)) return;
            if (met && order.Done<order.Quantity && stock.Rated(gathered.Item,farm.Tier)<stock.Count(gathered.Item))
            { Stop("Check collectability. Some results are below the requested rating."); return; }
        }
        if (error!=null) Stop("GatherBuddy · "+Clean(error,100));
        else if (!met) Stop("Gathering ended with outstanding materials. Check bags and provider.");
        else { Status("Gathering verified"); progressAt=now; }
    }

    private uint huntId,huntMap,huntName;
    private int huntTarget,huntPrev,attempts;
    private long huntAt,huntNext,approachAt;
    private ulong mobId;
    private bool greenSent,stanceSet,walking;
    private uint[] skills=[];
    private void BeginHunt(Journal j,Need n,long now)
    {
        var monster=j.Sources.GetValueOrDefault(n.Item)?.Monster ?? 0;
        if (monster==0 || !DropTable.ByItem[n.Item].Any(x=>x.NameId==monster && x.Map==client!.MapId))
        { Stop("Select a monster for this ingredient and travel to a listed map."); return; }
        if (j.CombatJob<1 || j.CombatJob is >=8 and <=18 || !Gear(j,(uint)j.CombatJob,now))
        { if (j.CombatJob<1 || j.CombatJob is >=8 and <=18) Stop("Select a combat job in Monster Farming."); return; }
        skills=j.Actions.Split([',',' '],StringSplitOptions.RemoveEmptyEntries).Select(x=>uint.TryParse(x,out var id)?id:0).ToArray();
        if (skills.Length is 0 or >12 || skills.Any(x=>x==0 || data!.GetExcelSheet<GameAction>().GetRowOrDefault(x) is not { CanTargetHostile:true, IsPvP:false }))
        { Stop("Enter up to 12 valid hostile PvE actions in priority order."); return; }
        if (j.Approach && !nav.Compatible) { Stop("Check MappingTheRealm on the Plugins page before approaching targets. "+nav.Status); return; }
        if (j.Approach && !ReserveTravel("Material hunt")) return;
        huntName=monster; huntId=n.Item; huntMap=client!.MapId; huntAt=now; huntNext=0;
        huntPrev=stock.Count(huntId); huntTarget=checked(huntPrev+n.Short); attempts=0; mobId=0;
        greenSent=false; stanceSet=false; walking=false;
    }
    private void StopWalking()
    {
        if (walking) { walking=false; nav.Stop(); }
    }
    private void CancelHunt()
    {
        huntId=0; mobId=0; StopWalking();
    }
    private unsafe bool CompanionTick(Journal j)
    {
        if (!j.Greens) return true;
        var ui=UIState.Instance();
        var actions=ActionManager.Instance();
        if (ui==null || actions==null) return false;
        var companion=ui->Buddy.CompanionInfo;
        if (companion.TimeLeft > 0)
        {
            greenSent=false;
            if (!stanceSet && j.Stance is >=1 and <=4)
            {
                uint stance=(uint)(3+j.Stance);
                if (companion.ActiveCommand==stance || actions->GetActionStatus(ActionType.BuddyAction,stance)==0
                    && actions->UseAction(ActionType.BuddyAction,stance)) stanceSet=true;
            }
            return true;
        }
        if (FarmGuard.Summon(true,companion.TimeLeft,stock.Count(Green),greenSent) && !condition![ConditionFlag.InCombat]
            && actions->GetActionStatus(ActionType.Item,Green)==0)
        {
            greenSent=true;
            actions->UseAction(ActionType.Item,Green,0xE0000000,ushort.MaxValue,ActionManager.UseActionMode.Macro);
            huntNext=Environment.TickCount64+5000;
            Status("Checking companion summon"); return false;
        }
        if (!j.AllowAlone)
        { Stop(stock.Count(Green)==0?"No Gysahl Greens. Restock or allow solo farming.":"Companion unavailable. Check summon requirements."); return false; }
        if (!greenSent) Tell("Companion unavailable. Continuing alone.");
        greenSent=true; return true;
    }
    private unsafe void CheckHunt(Journal j,long now)
    {
        int count=stock.Count(huntId);
        if (count>huntPrev)
        {
            session!.Drops+=FarmGuard.Increase(count,huntPrev,huntTarget);
            huntPrev=count; progressAt=now; SaveSoon();
        }
        if (FarmGuard.Complete(count,huntTarget)) { CancelHunt(); dirty=true; Status("Drops verified"); return; }
        bool recovering=walking && nav.RecoveringObstacle;
        if (recovering && !FarmGuard.CanRecover(j.Approach,travelHeld && lease.IsHeld,nav.Owns,
                condition![ConditionFlag.InCombat],mobId))
        { Stop("Hunt detour interrupted. Check the target, combat and movement ownership."); return; }
        if (!stock.Space(j.Reserve) || client!.MapId!=huntMap || player!.ClassJob.RowId!=j.CombatJob ||
            now-huntAt > j.Minutes*60000L || attempts>=j.MaxKills ||
            !recovering && (condition![ConditionFlag.Mounted] || condition[ConditionFlag.InFlight]))
        { Stop("Farming limit reached, job changed, mounted or inventory full."); return; }
        if (now<huntNext) return;
        huntNext=now+450;
        if (!recovering && !CompanionTick(j)) return;
        var local=objects!.LocalPlayer!;
        IBattleNpc? mob = mobId==0 ? null : objects.SearchById(mobId) as IBattleNpc;
        if (mobId!=0 && (mob==null || mob.IsDead || mob.CurrentHp==0 || !mob.IsTargetable || mob.NameId!=huntName))
        {
            if (mob!=null && mob.NameId==huntName && mob.IsDead) session!.Monsters++;
            mobId=0; StopWalking(); attempts++; huntNext=now+2800; return;
        }
        if (mob==null)
        {
            if (condition![ConditionFlag.InCombat]) { Stop("Unexpected combat. Resolve manually."); return; }
            mob=objects.OfType<IBattleNpc>().Where(x=>x.BattleNpcKind==BattleNpcSubKind.Combatant && x.IsTargetable && !x.IsDead
                && x.CurrentHp>0 && x.NameId==huntName && !x.StatusFlags.HasFlag(StatusFlags.InCombat)
                && Vector3.Distance(local.Position,x.Position)<60).MinBy(x=>Vector3.DistanceSquared(local.Position,x.Position));
            if (mob==null) { Status("Waiting for a nearby unengaged target."); huntNext=now+1600; return; }
            mobId=mob.GameObjectId;
        }
        if (mob.StatusFlags.HasFlag(StatusFlags.InCombat) && !condition![ConditionFlag.InCombat])
        { StopWalking(); mobId=0; return; }
        if (recovering)
        {
            // Only the short approach watchdog yields. Farm limits, stock and
            // ownership checks still apply while Core reaches the ground.
            approachAt=now;
            Status("Navigating around an obstacle on the way to the target.");
            return;
        }
        int range=Math.Clamp(j.Range,2,22);
        float distance=Vector3.Distance(local.Position,mob.Position)-mob.HitboxRadius-local.HitboxRadius;
        if (distance>range)
        {
            if (!j.Approach) { Status("Approach the selected monster."); return; }
            if (walking) { if (now-approachAt>18000) Stop("Target unreachable."); return; }
            if (local.IsCasting) return;
            if (!travelHeld || nav.Busy || !nav.Compatible) { Stop("Approach unavailable. "+nav.Status); return; }
            if (!nav.IsReady) { Status(nav.Status); huntNext=now+900; return; }
            walking=nav.MoveClose(mob.Position,false,Math.Max(1,range-1+mob.HitboxRadius));
            approachAt=now;
            if (!walking) Stop("No ground route to the target.");
            return;
        }
        StopWalking();
        var am=ActionManager.Instance();
        if (am==null || am->AnimationLock>0 || am->ActionQueued || local.StatusFlags.HasFlag(StatusFlags.IsCasting)) return;
        foreach (uint id in skills)
        {
            if (am->GetActionStatus(ActionType.Action,id,mobId)!=0) continue;
            if (am->UseAction(ActionType.Action,id,mobId))
            { Status($"Hunting · {catalog.Name(huntId)} × {huntTarget-count} left"); return; }
        }
        Status("No available attack. Check loadout or range.");
    }
    private void ShowDrop(Drop d)
    {
        if (data?.GetExcelSheet<MapSheet>().GetRowOrDefault(d.Map) is not {} map) return;
        gui?.OpenMapWithMapLink(new MapLinkPayload(map.TerritoryType.RowId,d.Map,d.X,d.Y));
    }
}
