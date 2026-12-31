using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using static Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    // Game UI values use eight records of eleven values, beginning at index 5.
    // Require both the native addon and the current record to identify the same ordinary item.
    internal static int NativeSlot(uint item,ReadOnlySpan<uint> ids,ReadOnlySpan<AtkValue> values)
    {
        if (item==0 || ids.Length!=8 || values.Length<111) return -1;
        int slot=ids.IndexOf(item);
        if (slot<0 || ids.LastIndexOf(item)!=slot) return -1;
        var row=values.Slice(5+slot*11,11);
        return Number(row[1])==item && Number(row[5]) is {} flags && (flags&1)==0 &&
            Number(row[10]) is 0 or 1 ? slot : -1;
    }

    private static uint? Number(AtkValue value) => value.Type switch
    {
        AtkValueType.UInt=>value.UInt,
        AtkValueType.Int when value.Int>=0=>(uint)value.Int,
        _=>null
    };

    internal static bool ExitMatches(string? text,string? expected) =>
        !string.IsNullOrWhiteSpace(expected) && string.Equals(text?.Trim(),expected.Trim(),StringComparison.Ordinal);

    private unsafe bool NativeExitPrompt(GatheringRun r,long now)
    {
        if (!r.Closing || r.Confirmed || now-r.LastClick>5000 || client!.TerritoryType!=r.Site.Zone ||
            !condition![Gathering] || NativePoint(r)==null || stock.Count(r.Item)<r.Goal) return false;
        var prompt=gui!.GetAddonByName<AddonSelectYesno>("SelectYesno");
        if (prompt==null || !prompt->IsVisible || !prompt->IsReady || prompt->PromptText==null ||
            prompt->YesButton==null || !prompt->YesButton->IsEnabled) return false;
        string? expected=data!.GetExcelSheet<Addon>().GetRowOrDefault(12679)?.Text.ExtractText();
        if (!ExitMatches(prompt->PromptText->NodeText.ToString(),expected)) return false;
        r.Confirmed=true;r.Next=now+850;
        var yes=new AtkValue { Type=AtkValueType.Int,Int=0 };
        prompt->FireCallback(1,&yes,true);
        return true;
    }

    private unsafe bool AtNativeNode(GatheringRun r,Vector3 position)
    {
        if (NativePoint(r) is not {} point || Vector3.Distance(position,point.Position)>5f) return false;
        var events=EventFramework.Instance();
        var target=TargetSystem.Instance();
        return events!=null && (events->EventState1.ObjectId.Id==r.Node || events->EventState2.ObjectId.Id==r.Node) ||
            target!=null && ((nint)target->Target==point.Address || (nint)target->SoftTarget==point.Address);
    }

    private unsafe void WorkNativeNode(Journal j,GatheringRun r,Vector3 position,long now)
    {
        if (condition![ExecutingGatheringAction]) return;
        var addon=gui!.GetAddonByName<AddonGathering>("Gathering");
        if (addon==null || !addon->IsReady || !addon->IsVisible || !condition[Gathering])
        {
            if (condition[Gathering] || addon!=null && addon->IsVisible)
            {
                if (now-Math.Max(r.LastClick,r.Opened)>10000) Stop("Waiting for the Gathering window. Check the current interaction.");
                return;
            }
            if (!r.Visited && now-r.Opened<4000) return;
            if (!r.Visited) SkipNativePoint(r,now);
            else
            {
                r.IgnoreUntil[r.Node]=now+4500;
                r.Next=nav.Optimization.Enabled && nav.Optimization.ResumeAfterInteraction ? now : now+700;
                r.Node=0;r.Point=0;
                dirty=true;
            }
            r.Opened=0;
            return;
        }
        if (!AtNativeNode(r,position))
        { Stop("Could not verify the active gathering point. Check your target.");return; }
        r.Visited=true;
        if (r.Closing)
        {
            if (now-r.LastClick>5000) Stop("Finish closing the gathering node before resuming.");
            return;
        }
        if (addon->AtkValues==null || addon->AtkValuesCount<111)
        { Stop("Unknown Gathering window version. Update Workshop.");return; }
        var values=addon->AtkValuesSpan;
        if (addon->GatherStatus==2 || values[107].Type==AtkValueType.Bool && values[107].Bool) return;
        if (Number(values[109]) is not {} integrity || integrity==0 || integrity>20) return;
        int slot=NativeSlot(r.Item,addon->ItemIds,values);
        if (slot<0)
        { Stop($"Cannot verify {catalog.Name(r.Item)} on this node. Check tools, perception and Gathering Log.");return; }
        int held=stock.Count(r.Item);
        if (held>=r.Goal)
        {
            r.Closing=true;r.LastClick=now;r.Next=now+400;
            var exit=new AtkValue {Type=AtkValueType.Int,Int=-1};
            addon->FireCallback(1,&exit,true);
            return;
        }
        if (!stock.Space(Math.Max(j.Reserve,j.Farms.Find(x=>x.Id==j.Orders[0].Farm)?.Free??0)))
        { Stop("Gathering reached the inventory reserve. Close the node.");return; }
        if (r.Integrity==(int)integrity)
        {
            if (now-r.LastClick>8000) Stop("Gathering action unconfirmed. Check the selected item and tools.");
            return;
        }
        if (now-r.LastClick<1400) return;
        // Never repeat a slot callback until the game confirms an attempt through integrity.
        r.Integrity=(int)integrity;
        r.LastClick=now;r.Next=now+800;r.Deadline=now+180000;
        Status($"Gathering {catalog.Name(r.Item)} · {held:N0}/{r.Goal:N0} · {r.Site.Area}");
        AtkValue* args=stackalloc AtkValue[2];
        args[0]=new AtkValue{Type=AtkValueType.Int,Int=slot};
        args[1]=new AtkValue{Type=AtkValueType.Int,Int=0};
        addon->FireCallback(2,args,true);
    }
}
