using System.Text.Json;

namespace SentinelWorkshop;

internal static class CraftTests
{
    public static void Run()
    {
        int tests = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Crafting check failed · "+label);
            ++tests;
        }
        void Reject<T>(Action a,string label) where T : Exception
        {
            try { a(); } catch (T) { ++tests; return; }
            throw new Exception("Expected rejection · "+label);
        }
        Check(CraftEngine.ParseMacro("/ac \"Master’s Mend\" <wait.3>\n/ac \"Basic Synthesis\" <me> <wait.3>\n/echo done").SequenceEqual([100003u,100001u]),"macro lines");
        Check(CraftEngine.ParseMacro("Waste Not II\n/ac Innovation").SequenceEqual([4639u,19004u]),"macro variants");
        Reject<InvalidDataException>(()=>CraftEngine.ParseMacro("/ac \"Unknown\""),"unknown skill");
        Reject<InvalidDataException>(()=>CraftEngine.ParseMacro("/say invalid"),"macro excludes chat");
        Reject<InvalidDataException>(()=>CraftEngine.ParseMacro(string.Concat(Enumerable.Repeat("Observe\n",81))),"rotation step cap");
        var generic = new CraftRotation { Auto=true, Name="generic", Job=8, Actions=[100001] };
        var exact = new CraftRotation { Auto=true, Name="exact", Recipe=123, Stage=2, Actions=[100283,100323] };
        var other = new CraftRotation { Auto=false, Name="manual", Actions=[100323] };
        var cfg = new CraftConfig { Rotations=[generic,exact,other] };
        Check(CraftEngine.Choose(cfg,123,8,60,70,1200,false,"")==exact,"recipe before profile");
        Check(CraftEngine.Choose(cfg,123,8,60,70,1200,true,"")==generic,"separate intermediate selection");
        Check(CraftEngine.Choose(cfg,123,8,60,70,1200,false,"manual")==other,"order override");
        Check(CraftEngine.Choose(cfg,100,9,60,70,1200,false,"")==null,"Raphael by default");
        Reject<InvalidOperationException>(()=>CraftEngine.Choose(cfg,123,8,60,70,1200,false,"removed"),"missing override");
        Check(!cfg.AllowRaphaelFallback && cfg.Ingredients==2 && !cfg.RequireHqSubcrafts,"HQ first with best achievable quality");
        var import = CraftEngine.Import(JsonSerializer.Serialize(exact,new JsonSerializerOptions{IncludeFields=true}));
        Check(!import.Auto && import.Ingredients==1 && import.Actions.SequenceEqual(exact.Actions),"safe import");
        Reject<InvalidDataException>(()=>CraftEngine.Import("""{"Name":"bad","Actions":[12345]}"""),"unrecognized action ID");
        Check(new uint[]{177,178,179,429,629,843,990,1205}.All(t=>CraftEngine.VerifiedInn(t,2)), "eight known inn rooms");
        Check(!CraftEngine.VerifiedInn(128,2) && !CraftEngine.VerifiedInn(177,null) && !CraftEngine.VerifiedInn(177,1),
            "public, unknown and mismatching locations");
        Check(CraftEngine.DesiredHq(0,5,4,4)==-1,"NQ restriction");
        Check(CraftEngine.DesiredHq(1,5,4,4)==1,"HQ as needed");
        Check(CraftEngine.DesiredHq(2,5,4,4)==4,"HQ first");
        Check(CraftEngine.DesiredHq(2,9,4,4)==-1,"no materials");
        Check(CraftEngine.BaseIncreases(5400,4900,100,100,100,100,80,80)==(433,420),"base increases modifiers");
        Check(CraftEngine.BaseIncreases(5400,4900,100,90,100,100,80,80)==(542,525),"overleveled recipe");
        Check(CraftEngine.Goal(0,0,false,true,false,500,0)==(500,0),"quality objective");
        Check(CraftEngine.Goal(4,0,true,true,false,500,0)==(500,500),"full HQ overrides speed");
        Check(CraftEngine.Goal(1,0,false,true,false,500,50)==(50,50),"mandatory quality");
        Check(CraftEngine.Goal(3,450,false,false,true,9000,0)==(4500,4500),"collectable threshold");
        Reject<InvalidOperationException>(()=>CraftEngine.Goal(3,950,false,false,true,9000,0),"invalid collectability");
        Reject<InvalidOperationException>(()=>CraftEngine.Goal(0,0,true,false,false,0,0),"HQ impossible");

        var input = new CraftInput(123,8,30,500,500,400,100,240,500,60,180,45,0,500,0,
            "100001,100002,100003,19297,4631,100339,4574,100379,100403,100387,100323,100283,100475","","item-a");
        Check(input!=input with { Cp=300 } && input!=input with { Conditions="materia-b" } && input!=input with { Initial=100 }
            && input!=input with { Allowed="100001" } && input!=input with { BaseProgress=40 },"exact cache identity");
        Reject<InvalidDataException>(()=>SolverWorker.Parse(input,"SW1 0 0 3 100001:12:50:400"),"incomplete output");
        Reject<InvalidDataException>(()=>SolverWorker.Parse(input,"SW1 0 0 3 100371:240:50:400"),"unavailable action");
        Reject<InvalidDataException>(()=>SolverWorker.Parse(input,"SW1 0 0 3 100001:240:50:500"),"CP mismatch");
        Reject<InvalidOperationException>(()=>SolverWorker.Parse(input,"SW1 500 500 6 100283:0:50:150,100323:270:40:118"),
            "reject legacy Trained Eye cost before synthesis");
        // Validate through the same worker and protocol the plugin invokes.
        string directory = AppContext.BaseDirectory;
        Check(SolverWorker.Digest.Length==64,"compiled worker hash");
        var normal = SolverWorker.Run(directory,input,15,default);
        var low = SolverWorker.Run(directory,input with { Skill = 300, BaseProgress = 40 },15,default);
        Check(normal.Floor==500 && low.Floor==500 && low.Steps.Length>normal.Steps.Length,"Raphael re-solve with equipment change");
        var manual = SolverWorker.Run(directory,input with {Custom="100283,100323"},15,default);
        Check(manual.Steps.Select(s=>s.Id).SequenceEqual([100283u,100323u]) && manual.Floor==500 &&
            manual.Steps[0].Durability==60 && manual.Steps[1].Durability==50,"custom Trained Eye simulation");
        Reject<InvalidOperationException>(()=>SolverWorker.Run(directory,input with {Custom="100283"},15,default),"incomplete manual rotation");
        Reject<InvalidOperationException>(()=>SolverWorker.Run(directory,input with {Custom="100283,100323",Cp=200},15,default),"CP shortfall");
        Reject<OperationCanceledException>(()=>SolverWorker.Run(directory,input,15,new CancellationToken(true)),"cancel");
        Console.WriteLine($"PASS {tests} Workshop rotation and solver checks, including two real Raphael solves and custom replays.");
    }
}
