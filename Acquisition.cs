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
    internal static bool Summon(bool requested, float time, int count, bool attempted) =>
        requested && time==0 && count>0 && !attempted;
    internal static bool Complete(int now, int target) => target>0 && now>=target;
    internal static int Increase(int now,int previous,int target) => Math.Max(0, Math.Min(now,target)-previous);
}

internal sealed partial class Feature
{
    private const uint Green = 4868;
    private string? runId;
    private long gatherPoll;
    private readonly Dictionary<uint,(int Previous,int Goal)> targets = [];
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
        if (!Loaded("GatherBuddyReborn")) return false;
        if (Gate<int>("GatherBuddyReborn.Automation.ApiVersion")!=1)
        { Stop("GatherBuddy Reborn automation API v1 required."); return true; }
        targets.Clear();
        foreach (var n in list)
        {
            if (n.Route is not (Route.Gather or Route.Fishing or Route.Auto)) continue;
            if (!Gate<bool,uint>("GatherBuddyReborn.AutoGather.CanGather",n.Item)) continue;
            int held = stock.Count(n.Item);
            targets[n.Item] = (held,checked(held+n.Short));
            if (targets.Count>=16) break;
        }
        if (targets.Count==0) return false;
        var text=Gate<string,string>("GatherBuddyReborn.AutoGather.StartList",JsonConvert.SerializeObject(new
        {
            name="Workshop",exclusive=true,countRetainers=false,
            items=targets.Select(x=>new{itemId=x.Key,quantity=x.Value.Goal})
        }));
        var reply = JObject.Parse(text);
        if ((bool?)reply["ok"] != true || (string?)reply["runId"] is not { Length:>0 } run)
        { Stop("GatherBuddy declined. Check gathering gearsets, GP, lists and route settings."); return true; }
        runId=run; gatherPoll=now+750; Status("GatherBuddy · Acquiring materials");
        return true;
    }
    private void CancelGather()
    {
        if (runId==null) return;
        var id=runId;
        runId=null;
        var current=JObject.Parse(Gate<string>("GatherBuddyReborn.AutoGather.GetRunStatus"));
        if ((string?)current["runId"]==id && (bool?)current["active"]==true)
            Gate<bool>("GatherBuddyReborn.AutoGather.Stop");
    }
    private void CheckGather(Journal j,long now)
    {
        if (now<gatherPoll) return;
        gatherPoll=now+1000;
        var current=JObject.Parse(Gate<string>("GatherBuddyReborn.AutoGather.GetRunStatus"));
        bool met=true;
        foreach (var target in targets)
        {
            int count=stock.Count(target.Key);
            int gain=FarmGuard.Increase(count,target.Value.Previous,target.Value.Goal);
            if (gain>0)
            {
                targets[target.Key]=(count,target.Value.Goal);
                session!.Gathered+=gain; progressAt=now; SaveSoon();
            }
            if (!FarmGuard.Complete(count,target.Value.Goal)) met=false;
        }
        var order=j.Orders[0];
        var farm=j.Farms.Find(f=>f.Id==order.Farm);
        if (!met && !stock.Space(Math.Max(j.Reserve,farm?.Free??0)))
        { Stop("Gathering stopped at the inventory reserve."); return; }
        if ((bool?)current["active"]==true && (string?)current["runId"]==runId)
        { Status("Gathering · "+Clean((string?)current["statusText"]??"Active",100)); return; }
        runId=null;
        if (farm!=null && catalog.All[order.Recipe] is {Gathered:true} gathered)
        {
            if (!CreditGathered(order,gathered,farm)) return;
            if (met && order.Done<order.Quantity && stock.Rated(gathered.Item,farm.Tier)<stock.Count(gathered.Item))
            { Stop("Check collectability. Some results are below the requested rating."); return; }
        }
        if (!met) Stop("Gathering ended with outstanding materials. Check bags and provider.");
        else { dirty=true; Status("Gathering verified"); progressAt=now; }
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
        huntName=monster; huntId=n.Item; huntMap=client!.MapId; huntAt=now; huntNext=0;
        huntPrev=stock.Count(huntId); huntTarget=checked(huntPrev+n.Short); attempts=0; mobId=0;
        greenSent=false; stanceSet=false; walking=false;
    }
    private void StopWalking()
    {
        if (walking) { walking=false; Do("vnavmesh.Path.Stop"); }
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
        if (!stock.Space(j.Reserve) || client!.MapId!=huntMap || player!.ClassJob.RowId!=j.CombatJob ||
            now-huntAt > j.Minutes*60000L || attempts>=j.MaxKills || condition![ConditionFlag.Mounted])
        { Stop("Farming limit reached, job changed, mounted or inventory full."); return; }
        if (now<huntNext) return;
        huntNext=now+450;
        if (!CompanionTick(j)) return;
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
        int range=Math.Clamp(j.Range,2,22);
        float distance=Vector3.Distance(local.Position,mob.Position)-mob.HitboxRadius-local.HitboxRadius;
        if (distance>range)
        {
            if (!j.Approach) { Status("Approach the selected monster."); return; }
            if (walking) { if (now-approachAt>18000) Stop("Target unreachable."); return; }
            if (!Gate<bool>("vnavmesh.Nav.IsReady") || Gate<bool>("vnavmesh.Path.IsRunning") || Gate<bool>("vnavmesh.SimpleMove.PathfindInProgress"))
            { Stop("Navigation unavailable or in use."); return; }
            walking=pi!.GetIpcSubscriber<Vector3,bool,float,bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo")
                .InvokeFunc(mob.Position,false,Math.Max(1,range-1+mob.HitboxRadius));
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
