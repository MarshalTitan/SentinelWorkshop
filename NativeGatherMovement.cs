using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    // Timer fallback for rejected or unanswered requests. Only a native
    // acknowledgement for the same action may bypass its wait.
    internal enum TravelAck { None, Mount, Dismount, Teleport }
    internal static bool CanContinue(TravelAck expected, bool mounted, bool airborne, bool atDestination,
        bool transitioning, bool fastMount, bool fastDismount, bool fastTransfer)
        => !transitioning && (expected switch
        {
            TravelAck.Mount => fastMount && mounted,
            TravelAck.Dismount => fastDismount && !mounted && !airborne,
            TravelAck.Teleport => fastTransfer && atDestination,
            _ => false
        });

    private bool TravelReady(ref TravelAck expected, long delayUntil, long now, uint destination)
    {
        var settings=nav.Optimization;
        if (now<delayUntil && (!settings.Enabled || expected==TravelAck.None ||
            !CanContinue(expected,condition![Mounted],condition[InFlight],client!.TerritoryType==destination,
                condition[MountOrOrnamentTransition] || condition[Mounting] || condition[Mounting71] ||
                condition[Casting] || condition[BetweenAreas] || condition[BetweenAreas51] ||
                condition[Jumping] || condition[Jumping61] || objects?.LocalPlayer is not { IsCasting:false, IsTargetable:true },
                settings.FastMounting,settings.FastDismount,settings.ResumeAfterTeleport))) return false;
        expected=TravelAck.None;
        return true;
    }

    private long NextApproach(long now,int normalMs) =>
        nav.Optimization.Enabled && nav.Optimization.AdaptiveUpdates ? now : now+normalMs;

    private bool UseWorkshopFlight => nav.TravelPreferences.UseFlight!=false &&
        (!nav.Optimization.Enabled || nav.Optimization.PreferFlight);

    // Check the route and its deadline first. Core retains the original endpoint
    // while detouring, including any landing and dismount before interaction.
    private bool WaitForDetour(bool sent,string destination)
    {
        if (!sent) return false;
        if (nav.Owns && nav.RecoveringObstacle)
        {
            Status("Navigating around an obstacle · "+destination);
            return true;
        }
        if (nav.Owns || !nav.ObstacleBlocked) return false;
        Stop("No safe detour to "+destination+". Check the route before restarting.");
        return true;
    }

    private bool ShouldMountForTrip(float distance)
    {
        if (nav.TravelPreferences.UseMount==false) return false;
        var p=nav.Optimization;
        return p.Enabled && p.FastMounting ? p.ShouldMount(distance,nav.CanFly && UseWorkshopFlight) : distance>65;
    }

    private unsafe bool TryWorkshopMount()
    {
        var am=ActionManager.Instance();
        if (am==null || am->AnimationLock>0 || am->ActionQueued) return false;
        var prefs=nav.TravelPreferences;
        var state=PlayerState.Instance();
        if (prefs.UseMountRoulette!=true && prefs.MountId is uint id && id>0 &&
            state!=null && state->IsMountUnlocked(id) && am->GetActionStatus(ActionType.Mount,id)==0)
            return am->UseAction(ActionType.Mount,id);
        return prefs.UseMountRoulette!=false && am->GetActionStatus(ActionType.GeneralAction,9)==0 &&
            am->UseAction(ActionType.GeneralAction,9);
    }

    // The endpoint must still belong to the current node as well as our MTR caller.
    internal static bool OwnNativePath(Vector3? endpoint,IReadOnlyList<Vector3>? path) =>
        endpoint is {} end && path is {Count:>0} && path[^1]==end;
    internal static bool NativePathSafe(Vector3 from,Vector3 to,List<Vector3>? path)
    {
        if (path is not {Count:>0 and <=4096} || !(Vector3.DistanceSquared(path[^1],to)<=9f)) return false;
        float length=0;
        foreach (var point in path)
        {
            length+=Vector3.Distance(from,point);
            from=point;
        }
        return length<=4000;
    }

    internal static bool FlyToNode(bool airborne,bool mounted,bool unlocked,bool flightMesh,float distance,bool? landable) =>
        airborne || mounted && unlocked && flightMesh && distance>45f && landable!=false;

    private void HaltNative(GatheringRun r)
    {
        var endpoint=r.Endpoint;
        r.Query?.Cancel();
        r.Query?.Dispose();
        r.Query=null;
        r.Path=null;r.Endpoint=null;
        if (endpoint!=null && nav.Owns &&
            OwnNativePath(endpoint,nav.Waypoints))
            nav.Stop();
    }

    private IGameObject? NativePoint(GatheringRun r) =>
        r.Node!=0 && objects!.SearchById(r.Node) is {ObjectKind:ObjectKind.GatheringPoint} obj &&
        obj.Address!=0 && obj.BaseId==r.Point && r.Site.Points.Contains(obj.BaseId) ? obj : null;

    private void SkipNativePoint(GatheringRun r,long now)
    {
        HaltNative(r);
        if (r.Node!=0) r.IgnoreUntil[r.Node]=now+12000;
        r.Point=0;r.Node=0;r.Next=now+400;
        if (++r.Failed>=8) Stop($"No reachable nodes for {catalog.Name(r.Item)}. Check job, tools and navigation.");
    }

    private unsafe void RouteNative(GatheringRun r,Vector3 position,long now)
    {
        if (!nav.IsReady)
        { Status($"{nav.Status} · {r.Site.Area}");r.Next=now+700;return; }
        bool movingNow=nav.Owns;
        if (nav.Busy && !movingNow ||
            movingNow && !OwnNativePath(r.Endpoint,nav.Waypoints))
        { Stop("Another controller took over navigation.");return; }
        IGameObject? point=NativePoint(r);
        if (r.Node!=0 && point is not {IsTargetable:true}) { SkipNativePoint(r,now);return; }
        if (movingNow && now>r.MoveLimit)
        { Stop("Gathering route timed out. Check movement and terrain.");return; }
        if (WaitForDetour(r.Endpoint.HasValue,r.Site.Area)) return;
        if (point==null)
        {
            point=objects!.Where(x=>x.ObjectKind==ObjectKind.GatheringPoint && x.Address!=0 &&
                    x.IsTargetable && r.Site.Points.Contains(x.BaseId) && r.IgnoreUntil.GetValueOrDefault(x.GameObjectId)<=now)
                .MinBy(x=>Vector3.DistanceSquared(position,x.Position));
            if (point!=null)
            {
                HaltNative(r);
                r.Node=point.GameObjectId;
                r.Point=point.BaseId;
                r.Next=NextApproach(now,300);
                return;
            }
        }
        if (point!=null && Vector3.Distance(position,point.Position)<=3.5f)
        {
            if (movingNow || r.Path!=null || r.Endpoint!=null)
            { HaltNative(r);r.Next=NextApproach(now,400);return; }
            if (condition![Mounted]) { NativeDismount(r,now);return; }
            if (condition[InFlight] || condition[Jumping] || condition[Jumping61]) return;
            var actions=ActionManager.Instance();
            if (actions==null || actions->AnimationLock>0 || actions->ActionQueued) return;
            var target=TargetSystem.Instance();
            if (target==null || !point.IsTargetable || point.Address==0) return;
            target->OpenObjectInteraction((GameObject*)point.Address);
            r.Opened=now;r.Next=now+650;r.Visited=false;r.Integrity=-1;r.Closing=r.Confirmed=false;
            r.AttemptedMount=false;
            Status($"Opening {Job(r.Site.Job)} node · {catalog.Name(r.Item)}");
            return;
        }
        if (movingNow) return;
        if (r.Endpoint is {} endpoint)
        {
            r.Endpoint=null;
            if (Vector3.Distance(position,endpoint)>5f) { Stop("Movement interrupted before reaching the gathering route.");return; }
            if (r.Node!=0) { SkipNativePoint(r,now);return; }
            r.Next=now+700;
            return;
        }
        if (r.Path is {} pending)
        {
            if (!pending.IsCompleted) return;
            r.Query?.Dispose(); r.Query=null;
            r.Path=null;
            if (!pending.IsCompletedSuccessfully || !NativePathSafe(r.Start,r.Destination,pending.Result))
            { SkipNativePoint(r,now);return; }
            if (Vector3.Distance(position,r.Start)>4f || r.Flying && !condition![Mounted])
            { Stop("Position changed while calculating the gathering route.");return; }
            r.Endpoint=pending.Result[^1];
            if (!nav.FollowRecoverable(pending.Result,r.Flying,allowFlight:UseWorkshopFlight,
                    validateDetour:(start,detour)=>NativePathSafe(start,r.Destination,detour)))
            { Stop("Gathering route rejected. "+nav.Status); return; }
            r.Next=now+400;r.MoveLimit=now+150000;
            return;
        }
        if (point==null && r.Search is not {Length:>0})
        { Stop($"No gathering coordinates for {catalog.Name(r.Item)}. Use GatherBuddy or approach a node.");return; }
        var raw=point?.Position ?? r.Search![r.Probe%r.Search.Length];
        if (!condition![Mounted] && !r.AttemptedMount &&
            ShouldMountForTrip(Vector2.Distance(new(position.X,position.Z),new(raw.X,raw.Z))))
        {
            r.AttemptedMount=true;
            if (TryWorkshopMount())
            { r.Await=TravelAck.Mount;r.Next=now+2200;return; }
        }
        if (point==null) r.Probe++;
        var floor=nav.Floor(raw with {Y=raw.Y+3f},false,point==null ? 18f : 3f);
        if (floor==null && raw.Y>=900f)
        { SkipNativePoint(r,now);return; }
        var destination=floor??raw;
        if (point!=null && Vector3.Distance(destination,point.Position)>3f) destination=point.Position;
        if (point==null && Vector3.Distance(position,destination)<6f) { r.Next=now+550;return; }
        var state=PlayerState.Instance();
        var distance=Vector3.Distance(position,destination);
        r.Flying=FlyToNode(condition[InFlight],condition[Mounted],state!=null && state->CanFly && UseWorkshopFlight,nav.CanFly,
            distance,nav.CanFly && distance>45f ? nav.Landable(destination) : null);
        r.Start=position;r.Destination=destination;
        r.Query=new(TimeSpan.FromSeconds(18));
        r.Path=nav.Calculate(position,destination,r.Flying,r.Query.Token);
        Status($"{(point==null?"Finding":"Approaching")} {Job(r.Site.Job)} node · {r.Site.Area}");
    }
}
