using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    // Both counters are at Revenant's Toll. Resolve the world positions and handler links
    // from this client's sheets before spending gil or issuing any movement.
    private const uint Toll=24, MorDhona=156, AppraiserNpc=1013396, ScripNpc=1013397;
    private const uint AppraiserShop=3866626, AppraiserTalk=721585, ScripStore=3801094, ScripHandler=3539066;
    private enum DeskStage { Idle, Start, Teleporting, Approach, Opening }
    private DeskStage deskStage;
    private TravelAck deskAck;
    private bool ToAppraiser => deskStage!=DeskStage.Idle;
    private bool buyingAtDesk, selectedDesk, dismounted;
    private ulong departingActor;
    private int greetings;
    private long deskNext, deskLimit;
    private uint departureZone;
    private Vector3 deskPosition, requestedFrom;
    private List<Vector3>? deskWalk;
    private Task<List<Vector3>>? deskPath;
    private uint DeskNpc => buyingAtDesk ? ScripNpc : AppraiserNpc;
    private string DeskName => buyingAtDesk ? "Scrip Exchange" : "Collectable Appraiser";
    private bool AtAppraiser => AtDesk(false);
    private bool AtScripShop => AtDesk(true);

    internal static bool CorrectDeskEvent(bool buying, uint id) =>
        buying ? id is ScripStore or ScripHandler : id is AppraiserShop or AppraiserTalk;

    internal static int DeskOption(bool buying, ReadOnlySpan<(int Index,uint Event)> options)
    {
        if (options.Length is <1 or >32) return -1;
        int choice=-1;
        for (int i=0;i<options.Length;i++)
        {
            if (!CorrectDeskEvent(buying,options[i].Event)) continue;
            if (choice!=-1 || options[i].Index!=i) return -1;
            choice=i;
        }
        return choice;
    }

    internal static bool ValidDeskPath(Vector3 origin, Vector3 desk, List<Vector3>? path)
    {
        if (path is not {Count:>0 and <=1024} || !(Vector3.Distance(path[^1],desk)<=3.5f)) return false;
        float length=0;
        foreach (var point in path)
        {
            length+=Vector3.Distance(origin,point);
            origin=point;
        }
        return length<350;
    }
    // Verify that Core still tracks a suffix of our validated path to the selected desk.
    internal static bool OwnsDeskPath(List<Vector3>? requested, IReadOnlyList<Vector3>? current)
    {
        if (requested==null || current is not {Count:>0} || current.Count>requested.Count) return false;
        int start=requested.Count-current.Count;
        for (int i=0;i<current.Count;i++)
            if (requested[start+i]!=current[i]) return false;
        return true;
    }

    private static unsafe bool DeskEvent(IGameObject npc, uint id)
    {
        var events=EventFramework.Instance();
        if (events==null || npc.Address==0) return false;
        var handler=events->GetEventHandlerById(id);
        if (handler!=null && handler->GetEventId().Id==id &&
            ((nint)handler->EventGameObject==npc.Address || (nint)handler->SceneGameObject==npc.Address)) return true;
        return events->EventState1.EventId.Id==id && events->EventState1.ObjectId.Id==npc.GameObjectId ||
            events->EventState2.EventId.Id==id && events->EventState2.ObjectId.Id==npc.GameObjectId;
    }
    private IGameObject? NearbyDesk(uint id) =>
        client?.TerritoryType==MorDhona && objects?.LocalPlayer is {} me ?
            objects.FirstOrDefault(n=>n.ObjectKind==ObjectKind.EventNpc && n.BaseId==id && n.Address!=0 &&
                Vector3.Distance(me.Position,n.Position)<=5f) : null;

    private unsafe bool AtDesk(bool buying)
    {
        if (!Live || !Window(buying?"InclusionShop":"CollectablesShop") ||
            NearbyDesk(buying?ScripNpc:AppraiserNpc) is not {} npc) return false;
        if (!buying) return DeskEvent(npc,AppraiserShop) || DeskEvent(npc,AppraiserTalk);
        var menu=AgentInclusionShop.Instance();
        return menu!=null && menu->IsAgentActive() && menu->IsAddonShown() && menu->Data!=null &&
            menu->Data->InclusionShopId==ScripStore && (DeskEvent(npc,ScripHandler) || DeskEvent(npc,ScripStore));
    }

    private unsafe void BeginAppraiserTrip(long now,bool buying=false)
    {
        if (ToAppraiser) return;
        if (!Live || !lease.IsHeld || !Loaded("Lifestream") || !nav.Compatible || !Loaded("SentinelExchange"))
        { Stop("Appraisals need Sentinel Exchange, Lifestream and MappingTheRealm 2.0+."); return; }
        if (QuestManager.Instance()==null || !QuestManager.IsQuestComplete(67631u))
        { Stop("Complete Inscrutable Tastes to unlock appraisals at Revenant’s Toll."); return; }
        buyingAtDesk=buying;
        if (data!.GetExcelSheet<Level>().GetRowOrDefault(buying?5909670u:5909668u) is not {} location ||
            location.Type!=8 || location.Object.RowId!=DeskNpc || location.Territory.RowId!=MorDhona ||
            data.GetExcelSheet<ENpcBase>().GetRowOrDefault(DeskNpc) is not {} npc ||
            !npc.ENpcData.Any(h=>h.RowId==(buying?ScripHandler:AppraiserTalk)) ||
            (buying ? data.GetExcelSheet<PreHandler>().GetRowOrDefault(ScripHandler)?.Target.RowId!=ScripStore :
                data.GetExcelSheet<CustomTalk>().GetRowOrDefault(AppraiserTalk)?.SpecialLinks.RowId!=AppraiserShop))
        { Stop("The Revenant’s Toll shop or location changed. Check game data."); return; }
        if (!ReserveTravel(buying ? "Scrip vendor" : "Collectable appraiser")) return;
        deskPosition=new(location.X,location.Y,location.Z);
        deskStage=DeskStage.Start;
        deskLimit=now+20000; deskNext=now;
        departureZone=client!.TerritoryType;
        selectedDesk=dismounted=false; greetings=0; deskAck=TravelAck.None;
        Status("Preparing travel · "+DeskName);
    }

    private CancellationTokenSource? deskQuery;

    private void CancelDeskQuery()
    {
        deskQuery?.Cancel();
        deskQuery?.Dispose();
        deskQuery=null;
        deskPath=null;
    }

    private void CancelAppraiserTrip()
    {
        deskStage=DeskStage.Idle;
        departingActor=0;
        CancelDeskQuery();
        var walk=deskWalk;
        deskWalk=null;
        if (walk!=null && nav.Owns && OwnsDeskPath(walk,nav.Waypoints))
            nav.Stop();
    }

    private static unsafe bool HasTollTeleport()
    {
        var telepo=Telepo.Instance();
        if (telepo==null) return false;
        telepo->UpdateAetheryteList();
        foreach (var entry in telepo->TeleportList)
            if (entry.AetheryteId==Toll && entry.SubIndex==0 && entry.TerritoryId==MorDhona) return true;
        return false;
    }

    private unsafe void CheckAppraiserTrip(long now)
    {
        if (!ToAppraiser || !TravelReady(ref deskAck,deskNext,now,MorDhona)) return;
        deskNext=0;
        if (!Live || !lease.IsHeld || !Loaded("Lifestream") || !nav.Compatible || !Loaded("SentinelExchange") ||
            condition![InCombat] || condition[InFlight] || condition[Crafting] || condition[PreparingToCraft])
        { Stop("Exchange travel interrupted. Check plugins and character state."); return; }
        if (now>=deskLimit) { Stop(DeskName+" timed out. Check travel, access and open menus."); return; }
        if (Window("SelectYesno") || Window("ContentsFinderConfirm") || Window("InputNumeric") || Window("ShopExchangeCurrencyDialog"))
        { Stop("Resolve the game prompt before continuing Exchange travel."); return; }
        if (objects?.LocalPlayer is not {} me || Unsafe) return;
        uint zone=client!.TerritoryType;
        if (zone!=MorDhona && (zone!=departureZone || deskStage is DeskStage.Approach or DeskStage.Opening))
        { Stop("Unexpected territory during Exchange travel."); return; }
        if (deskStage==DeskStage.Opening)
        {
            if (AtDesk(buyingAtDesk))
            {
                deskStage=DeskStage.Idle;
                dirty=true; progressAt=now;
                Status(DeskName+" verified. Rechecking inventory.");
            }
            else if (NearbyDesk(DeskNpc) is {} npc) ContinueDeskInteraction(npc,now);
            return;
        }
        if (condition[Casting] || condition[Occupied] || condition[OccupiedInEvent] || condition[OccupiedInQuestEvent] ||
            !me.IsTargetable || Window("Talk") || Window("SelectString") || Window("SelectIconString") ||
            Window("InclusionShop") || Window("CollectablesShop"))
        {
            if (deskWalk!=null) Stop("A different activity interrupted the walk to "+DeskName+".");
            return;
        }
        if (Gate<bool>("Lifestream.IsBusy"))
        {
            if (deskStage==DeskStage.Teleporting) { Status("Waiting for Lifestream to finish Exchange travel."); return; }
            Stop("Another Lifestream request interrupted Exchange travel."); return;
        }
        if (deskStage==DeskStage.Start)
        {
            if (nav.Busy)
            { Stop("Another route is active in MappingTheRealm."); return; }
            if (zone!=MorDhona || Vector3.Distance(me.Position,deskPosition)>150)
            {
                var am=ActionManager.Instance();
                if (am==null || am->AnimationLock>0 || am->GetActionStatus(ActionType.Action,5)!=0) return;
                if (!HasTollTeleport()) { Stop("Attune to Revenant’s Toll before using automatic turn-ins."); return; }
                if (!ApproveTravel(Toll))return;
                if (!pi!.GetIpcSubscriber<uint,byte,bool>("Lifestream.Teleport").InvokeFunc(Toll,0))
                { Stop("Lifestream declined travel to Revenant’s Toll."); return; }
                deskStage=DeskStage.Teleporting; deskLimit=now+90000; deskNext=now+1000;
                if (zone!=MorDhona) deskAck=TravelAck.Teleport;
                Status("Teleporting to Revenant’s Toll · "+DeskName);
                return;
            }
        }
        if (deskStage==DeskStage.Teleporting && (zone!=MorDhona || Vector3.Distance(me.Position,deskPosition)>150)) return;
        if (deskStage!=DeskStage.Approach)
        {
            deskStage=DeskStage.Approach; deskLimit=now+105000;
            progressAt=now;
            Status("Approaching "+DeskName);
        }
        if (condition[Mounted])
        {
            var am=ActionManager.Instance();
            if (!dismounted && am!=null && am->GetActionStatus(ActionType.GeneralAction,23)==0)
            { dismounted=am->UseAction(ActionType.GeneralAction,23);if (dismounted) deskAck=TravelAck.Dismount;deskNext=now+1000; }
            return;
        }
        ApproachDesk(me.Position,now);
    }

    private unsafe void ApproachDesk(Vector3 position,long now)
    {
        bool movingNow=nav.Owns;
        if (nav.Busy && !movingNow || movingNow && !OwnsDeskPath(deskWalk,nav.Waypoints))
        { Stop("Another route has taken over navigation."); return; }
        if (WaitForDetour(deskWalk!=null,DeskName)) return;
        if (Vector3.Distance(position,deskPosition)<=5f && NearbyDesk(DeskNpc) is {IsTargetable:true} npc &&
            Vector3.Distance(position,npc.Position)<=3.8f)
        {
            if (movingNow)
            {
                nav.Stop(); deskWalk=null; deskNext=NextApproach(now,450);
                return;
            }
            var actions=ActionManager.Instance();
            if (actions==null || actions->AnimationLock>0 || actions->ActionQueued ||
                condition![MountOrOrnamentTransition] || condition[Mounting] || condition[Mounting71]) return;
            var target=TargetSystem.Instance();
            if (target==null) return;
            CancelDeskQuery(); deskWalk=null;
            var obj=(NativeObject*)npc.Address;
            target->SetHardTarget(obj);
            target->InteractWithObject(obj,true);
            deskStage=DeskStage.Opening; deskLimit=now+20000; deskNext=now+750;
            Status("Opening "+DeskName);
            return;
        }
        if (movingNow) return;
        if (Vector3.Distance(position,deskPosition)<=3.8f) { Status("Waiting for "+DeskName); return; }
        if (deskWalk!=null) { Stop("Navigation stopped outside interaction range."); return; }
        if (!nav.IsReady) { Status("Mor Dhona · "+nav.Status); deskNext=now+600; return; }
        if (deskPath==null)
        {
            requestedFrom=position;
            deskQuery=new(TimeSpan.FromSeconds(18));
            deskPath=nav.Calculate(position,deskPosition,false,deskQuery.Token,2f);
            return;
        }
        if (!deskPath.IsCompleted) return;
        if (Vector3.Distance(requestedFrom,position)>3f || !deskPath.IsCompletedSuccessfully || !ValidDeskPath(position,deskPosition,deskPath.Result))
        { Stop("No verified ground route to "+DeskName+"."); return; }
        var path=deskPath.Result;
        CancelDeskQuery(); deskWalk=path;
        if (!nav.FollowRecoverable(path,false,allowFlight:false,
                validateDetour:(start,detour)=>ValidDeskPath(start,deskPosition,detour)))
        { Stop(DeskName+" route rejected. "+nav.Status); return; }
        deskNext=now+350;
    }

    private unsafe AtkUnitBase* DeskSelector(IGameObject npc,out int choice)
    {
        choice=-1;
        // Match the native handler, never a fixed list position or the obsolete scrip conversion.
        var selector=EventHandlerSelector.Instance();
        if (selector==null || (nint)selector->Target!=npc.Address || selector->AddonId==0 ||
            selector->OptionsCount is <1 or >32 || Window("SelectString")==Window("SelectIconString")) return null;
        var addon=gui!.GetAddonByName<AtkUnitBase>(Window("SelectString")?"SelectString":"SelectIconString");
        if (addon==null || !addon->IsVisible || !addon->IsReady || addon->Id!=selector->AddonId) return null;
        Span<(int,uint)> options=stackalloc (int,uint)[selector->OptionsCount];
        for (int i=0;i<options.Length;i++)
        {
            var option=selector->Options[i];
            options[i]=(option.GlobalIndex,option.Handler==null ? 0u : option.Handler->GetEventId().Id);
        }
        choice=DeskOption(buyingAtDesk,options);
        return choice>=0 ? addon : null;
    }

    private unsafe void ContinueDeskInteraction(IGameObject npc,long now)
    {
        if (!selectedDesk && DeskSelector(npc,out int choice)!=null)
        {
            var events=EventFramework.Instance();
            if (events!=null)
            {
                selectedDesk=true; deskNext=now+750;
                events->InteractWithHandlerFromSelector(choice);
            }
            return;
        }
        AdvanceDeskTalk(npc,now);
    }

    private unsafe void AdvanceDeskTalk(IGameObject npc,long now)
    {
        if (greetings>=4 || !Window("Talk") || Window("SelectString") || Window("SelectIconString") ||
            !DeskEvent(npc,buyingAtDesk?ScripHandler:AppraiserTalk)) return;
        var talk=gui!.GetAddonByName<AtkUnitBase>("Talk");
        var stage=AtkStage.Instance();
        if (talk==null || stage==null) return;
        greetings++; deskNext=now+950;
        AtkEvent click=new(){ Listener=(AtkEventListener*)talk, Target=&stage->AtkEventTarget };
        AtkEventData args=default;
        talk->ReceiveEvent(AtkEventType.MouseDown,0,&click,&args);
        talk->ReceiveEvent(AtkEventType.MouseClick,0,&click,&args);
        talk->ReceiveEvent(AtkEventType.MouseUp,0,&click,&args);
    }

    // Some shops return to the NPC selector when closed. Never choose an entry
    // on the way out, and never dismiss a different NPC's menu or a confirmation.
    private void LeavingCounter(bool buying)
    {
        buyingAtDesk=buying;
        departingActor=NearbyDesk(DeskNpc)?.GameObjectId??0;
        selectedDesk=false; greetings=0; deskNext=0;
    }
    private unsafe bool CounterCleared(long now)
    {
        if (!Live || !lease.IsHeld || Unsafe || ToAppraiser || condition![InCombat] || client!.TerritoryType!=MorDhona)
        { Stop("Lost control while leaving the Exchange counter."); return false; }
        if (Window("SelectYesno") || Window("ContentsFinderConfirm") || Window("InputNumeric") ||
            Window("ShopExchangeCurrencyDialog") || Window("ShopExchangeItemDialog"))
        { Stop("Review the open confirmation before leaving the counter."); return false; }
        if (now<deskNext) return false;
        bool menu=Window("SelectString") || Window("SelectIconString");
        bool talk=Window("Talk");
        if (!menu && !talk && !condition[Occupied] && !condition[OccupiedInEvent] && !condition[OccupiedInQuestEvent])
        { departingActor=0; return true; }
        if (now>=closingUntil)
        { Stop("Finish the vendor conversation and resume."); return false; }
        if (departingActor==0 || NearbyDesk(DeskNpc) is not {} npc || npc.GameObjectId!=departingActor) return false;
        if (!menu)
        {
            if (talk) AdvanceDeskTalk(npc,now);
            return false;
        }
        if (selectedDesk || talk) return false;
        var selector=DeskSelector(npc,out _);
        if (selector==null) return false;
        selectedDesk=true; deskNext=now+750;
        AtkValue cancel=new(){Type=AtkValueType.Int,Int=-1};
        selector->FireCallback(1,&cancel,true);
        return false;
    }
}
