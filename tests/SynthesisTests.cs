using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace SentinelWorkshop;

internal static class SynthesisTests
{
    // Blacksmith example. 616 base progress produces 739 with Basic Synthesis.
    internal static readonly CraftInput Ingot=new(3626,9,68,5400,4900,550,100,490,2736,40,616,525,0,2736,2736,
        "100001,100002,100003,100203,100283,100323,100403","","ingot");

    internal static unsafe void Run()
    {
        int count=0;
        void Check(bool pass,string label)
        {
            if (!pass) throw new InvalidDataException("Synthesis gate · "+label);
            ++count;
        }
        const uint item=19947;
        Check(CraftEngine.MatchesCompleted(3626,item,0,3626,item) &&
            CraftEngine.MatchesCompleted(3626,item,3626,3626,item),"returned log with cleared or retained agent");
        Check(!CraftEngine.MatchesCompleted(3626,item,3623,3626,item) &&
            !CraftEngine.MatchesCompleted(3626,item,0,3623,item) &&
            !CraftEngine.MatchesCompleted(3626,item,0,3626,19945) &&
            !CraftEngine.MatchesCompleted(0,item,0,0,item),"never reuse or dismiss an unrelated log");
        var input=Ingot;
        var result=SolverWorker.Run(AppContext.BaseDirectory,input,15,default);
        var steps=result.Steps;
        Check(result.Normal==2736 && steps.Length>=2 && steps[^1].Progress>=490,"real ingot solve");
        // Replay the normal synthesis window with the Crafting Log agent no longer reporting a row.
        AddonSynthesis addon=default;
        AtkValue* v=stackalloc AtkValue[18];
        new Span<AtkValue>(v,18).Clear();
        addon.AtkValues=v;
        addon.AtkValuesCount=18;
        v[1]=new(){Type=AtkValueType.Bool,Bool=false};
        foreach (var (index,value) in new (int,uint)[]{(5,0),(6,490),(7,40),(8,40),(9,0),(15,1),(17,2736)})
            v[index]=new(){Type=AtkValueType.UInt,UInt=value};
        var ids=new SynthesisIdentity(0,3626,19947,0,0);
        var f=CraftEngine.FromAddon(&addon,ids,false,true,550);
        StepCheck Gate(SynthesisFrame x,int sent=0)=>x.Check(input,item,steps,sent);
        Check(Gate(f)==StepCheck.Ready,"step one via crafting event");
        foreach (var source in new SynthesisIdentity[]{new(3626,0,0,0,0),new(0,0,0,3626,0),new(0,0,0,0,3626)})
            Check(Gate(f with {Identity=source})==StepCheck.Ready,"alternate live recipe field");
        Check(Gate(f with {Identity=default})==StepCheck.UnknownCraft,"unidentified synthesis");
        Check(CraftEngine.SameItemName("Molybdenum Ingot"," Molybdenum Ingot ") &&
            !CraftEngine.SameItemName("Molybdenum Ingot","Molybdenum Ingot Replica") &&
            !CraftEngine.SameItemName("","") && Gate(f with {Identity=default,NameMatches=true})==StepCheck.Ready,"exact caption fallback");
        foreach (var clash in new[]{ids with {Agent=3623},ids with {Event=3623},ids with {Result=19945},
                                    ids with {Crafting=3623},ids with {Active=3623}})
            Check(Gate(f with {Identity=clash,NameMatches=true})==StepCheck.WrongCraft,"conflicting live identifier");
        v[1].Bool=true;
        Check(Gate(CraftEngine.FromAddon(&addon,ids,false,true,550))==StepCheck.Trial,"trial");
        v[1].Bool=false;
        addon.AtkValuesCount=17;
        Check(Gate(CraftEngine.FromAddon(&addon,ids,false,true,550))==StepCheck.WrongLimits,"missing maximum");
        addon.AtkValuesCount=18;
        Check(Gate(f with {MaxProgress=489})==StepCheck.WrongLimits && Gate(f with {MaxDurability=60})==StepCheck.WrongLimits,"different recipe limits");
        Check(Gate(f with {Idle=false})==StepCheck.Animation,"crafting action in flight");
        Check(Gate(f with {Quality=1})==StepCheck.Changed && Gate(f with {Cp=549})==StepCheck.Changed &&
              Gate(f with {Progress=1})==StepCheck.Changed && Gate(f with {Durability=30})==StepCheck.Changed,"changed starting state");
        Check(Gate(f with {Step=2})==StepCheck.Unexpected,"manual action before dispatch");
        // Ingot regression. The first cast fills quality and spends CP, but
        // leaves progress at zero. Never credit the item or repeat the opener.
        Check(steps.Length==2 && steps[0]==new CraftStep(100283,0,40,300) &&
            steps[1]==new CraftStep(100001,739,30,300),"Trained Eye preserves durability before Basic Synthesis");
        var stale=f with {Cp=300};
        SynthesisFrame Display(SynthesisFrame raw)=>raw.ConfirmDisplay(input,item,steps,1,2,0,40,2736);
        Check(Gate(stale,1)==StepCheck.Unconfirmed && Gate(Display(stale),1)==StepCheck.Ready,
            "visible step two confirms a stale opening snapshot");
        Check(Gate(Display(stale with {Step=2}),1)==StepCheck.Ready,"delayed quality counter");
        Check(Gate(stale.ConfirmDisplay(input,item,steps,1,1,0,40,2736),1)!=StepCheck.Ready &&
            Gate(stale.ConfirmDisplay(input,item,steps,1,2,0,30,2736),1)!=StepCheck.Ready &&
            Gate(stale.ConfirmDisplay(input,item,steps,1,2,0,40,-1),1)!=StepCheck.Ready,
            "partial counters cannot trigger the finisher");
        foreach (var blocked in new[]{stale with {Cp=299},stale with {Idle=false},stale with {Trial=true},
            stale with {Step=3},stale with {Identity=default},stale with {Identity=ids with {Event=3623}},
            stale with {MaxQuality=0},stale with {Progress=1},stale with {Durability=20}})
            Check(Gate(Display(blocked),1)!=StepCheck.Ready,"visible counters cannot bypass the synthesis guards");
        v[15].UInt=2;
        v[7].UInt=40;
        v[9].UInt=2736;
        var capped=CraftEngine.FromAddon(&addon,ids,false,true,300);
        Check(Gate(capped with {Quality=2735},1)==StepCheck.Changed &&
            Gate(capped with {Durability=30},1)==StepCheck.Changed &&
            Gate(capped with {Cp=301},1)==StepCheck.Changed &&
            Gate(capped with {Progress=1},1)==StepCheck.Changed,"reject incomplete or conflicting opener");
        Check(Gate(capped,1)==StepCheck.Ready && Gate(capped,2)==StepCheck.Unconfirmed &&
            !SynthesisFrame.Output(true,1,2,450,451,1),"full quality permits one finisher, never early credit");
        var slow=input with {BaseProgress=210,Allowed="100001,100283"};
        var longer=SolverWorker.Run(AppContext.BaseDirectory,slow,15,default).Steps;
        var second=capped with {Step=3,Progress=252,Durability=30};
        Check(longer.Length==3 && capped.Check(slow,item,longer,1)==StepCheck.Ready &&
            second.Check(slow,item,longer,2)==StepCheck.Ready &&
            (second with {Durability=20}).Check(slow,item,longer,2)==StepCheck.Changed &&
            longer[2]==new CraftStep(100001,504,20,300),"carry the correct durability through two progress actions");
        for (int i=0;i<steps.Length;i++)
        {
            Check(Gate(f,i)==StepCheck.Ready && Gate(f,i+1)==StepCheck.Unconfirmed,"advance once per confirmed step");
            f=f with {Step=i+2,Progress=steps[i].Progress,Durability=steps[i].Durability,Cp=steps[i].Cp,Quality=2736};
        }
        int n=steps.Length;
        Check(SynthesisFrame.Output(true,n,n,450,451,1),"one verified ingot");
        Check(!SynthesisFrame.Output(false,n,n,450,451,1) && !SynthesisFrame.Output(true,n-1,n,450,451,1) &&
              !SynthesisFrame.Output(true,n,n,450,450,1) && !SynthesisFrame.Output(true,n,n,450,452,1),"reject unverified or ambiguous output");
        Console.WriteLine($"PASS {count} synthesis checks including full quality after one cast, delayed counters and ingot output.");
    }
}
