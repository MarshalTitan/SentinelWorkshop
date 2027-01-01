using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace SentinelWorkshop;

internal static class NativeGatherTests
{
    public static void Run()
    {
        int checks=0;
        void Check(bool passed,string message)
        {
            if (!passed) throw new InvalidDataException("Native gathering · "+message);
            checks++;
        }

        Check(NativePlan.Ordinary(1,1,0,0,65535,65535) && NativePlan.Ordinary(1,1,3,0,65535,65535),"ordinary land nodes");
        Check(!NativePlan.Ordinary(1,1,4,0,65535,65535) && !NativePlan.Ordinary(1,1,0,1,65535,65535)
            && !NativePlan.Ordinary(1,1,0,0,400,800) && !NativePlan.Ordinary(2,1,0,0,65535,65535),"no fishing, timed or instanced nodes");
        Check(NativePlan.Eligible(new Need(5116){Short=150,Route=Route.Auto}) &&
            !NativePlan.Eligible(new Need(5116){Short=150,Route=Route.Manual}) &&
            !NativePlan.Eligible(new Need(5116){Short=0,Route=Route.Gather}),"respect sources and reservations");
        Check(NativePlan.Goal(8,2030,388,out int crystals) && crystals==2418,"absolute fire crystal target");
        Check(NativePlan.Goal(19955,2,206,out int sand) && sand==208,"absolute Doman sand target");
        Check(!NativePlan.Goal(11,9900,100,out _) && !NativePlan.Goal(5116,1,int.MaxValue,out _),"caps and overflow");

        var cobalt=new NativeSite(189,147,16,47,"Cobalt",[30536,30537],[21,22]);
        var local=new NativeSite(139,134,17,26,"Botany",[30321],[52]);
        Check(NativePlan.Routes([cobalt,local],134,16,90,90,_=>true).First()==new NativeDestination(local,0),"local route before teleport");
        Check(NativePlan.Routes([cobalt,local],134,16,90,90,_=>true,botanyReady:false).First().Site==cobalt,
            "a usable MIN gearset takes priority over an unavailable local BTN route");
        Check(NativePlan.Routes([cobalt,local],1186,16,90,90,i=>i!=21).First()==new NativeDestination(cobalt,22),"attuned alternative for equipped job");
        Check(!NativePlan.Routes([cobalt,local],1186,16,46,90,i=>i!=52).Any(),"under-level or no attunement");
        Check(NativePlan.Routes([cobalt],147,9,47,0,_=>false).Single().Teleport==0,"gather locally without teleport");

        var ids=new uint[8];ids[5]=5116;
        var values=new AtkValue[111];
        const int row=5+5*11;
        values[row+1]=new(){Type=AtkValueType.UInt,UInt=5116};
        values[row+5]=new(){Type=AtkValueType.UInt,UInt=0};
        values[row+10]=new(){Type=AtkValueType.UInt,UInt=0};
        Check(Feature.NativeSlot(5116,ids,values)==5,"verified Cobalt Ore slot");
        Check(Feature.NativeSlot(5116,ids,values.AsSpan(0,83))<0 && Feature.NativeSlot(19955,ids,values)<0,"incomplete or wrong item");
        ids[3]=5116;
        Check(Feature.NativeSlot(5116,ids,values)<0,"ambiguous slot");
        ids[3]=0;
        values[row+1].UInt=8;
        Check(Feature.NativeSlot(5116,ids,values)<0,"stale item record");
        values[row+1].UInt=5116;
        values[row+5].UInt=1;
        Check(Feature.NativeSlot(5116,ids,values)<0,"blocked by perception");
        values[row+5].UInt=0;values[row+10].UInt=2;
        Check(Feature.NativeSlot(5116,ids,values)<0,"collectable blocked");
        Check(!Feature.ExitMatches("","") && !Feature.ExitMatches("Accept offer?","Leave?") &&
            Feature.ExitMatches("  Aufhören?","Aufhören?"),"exact localized node-exit prompt");
        var end=new Vector3(20,0,12);
        Check(Feature.OwnNativePath(end,[end]) && !Feature.OwnNativePath(null,[end]) &&
            !Feature.OwnNativePath(end,[Vector3.Zero]),"stop only owned paths");
        Check(Feature.NativePathSafe(Vector3.Zero,end,[new(6,0,2),end]) &&
            !Feature.NativePathSafe(Vector3.Zero,end,[Vector3.Zero]) &&
            !Feature.NativePathSafe(Vector3.Zero,end,[new(float.NaN,0,0),end]),"reject partial and non-finite paths");
        var via=new Vector3(-15,0,5);
        var bend=new Vector3(1988,0,5);
        var goal=new Vector3(0,0,5);
        Check(Feature.NativePathSafe(via,goal,[bend,goal]) &&
            !Feature.NativePathSafe(Vector3.Zero,goal,[via,bend,goal]),"both detour legs share the route length limit");
        Check(!Feature.NativePathSafe(Vector3.Zero,end,Enumerable.Repeat(end,4097).ToList()),
            "reject oversized gathering and vendor detours");
        Console.WriteLine($"Native gathering · {checks} checks passed");
    }
}
