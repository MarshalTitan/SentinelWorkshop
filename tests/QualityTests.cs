using Newtonsoft.Json;

namespace SentinelWorkshop;

internal static class QualityTests
{
    internal static void Run()
    {
        int tests=0;
        void Check(bool success,string label)
        {
            if (!success) throw new InvalidDataException("Quality · "+label);
            tests++;
        }

        var settings=new Settings();
        var cfg=settings.Open(1).Craft;
        Check(cfg.MaterialsFor(null)==2 && cfg.MaterialsFor(new())==2,"HQ first through inherited rotations");
        Check(cfg.MaterialsFor(new(){Ingredients=1})==0 && cfg.MaterialsFor(new(){Ingredients=2})==1,
            "explicit rotation restrictions");
        Check(CraftEngine.DesiredHq(cfg.Ingredients,3,450,150)==3,"prefer HQ despite enough normal");
        Check(CraftEngine.DesiredHq(cfg.Ingredients,3,450,1)==1 && CraftEngine.DesiredHq(cfg.Ingredients,3,3,0)==0,
            "mix qualities and allow ordinary raw materials");
        Check(CraftEngine.DesiredHq(cfg.Ingredients,3,1,1)==-1,"reject shortages");
        var legacy=JsonConvert.DeserializeObject<Journal>("""{"Craft":{"Ingredients":0},"Orders":[{"Quantity":200,"Done":9}]}""")!;
        Check(legacy.Craft.Ingredients==0 && !legacy.Craft.RequireHqSubcrafts && legacy.Orders.Single().Done==9,"preserve existing settings and order progress");
        settings.Open(2).Craft.Ingredients=1;
        cfg.RequireHqSubcrafts=true;
        var reloaded=JsonConvert.DeserializeObject<Settings>(JsonConvert.SerializeObject(settings))!;
        Check(reloaded.Open(1).Craft.RequireHqSubcrafts && reloaded.Open(1).Craft.Ingredients==2 &&
            !reloaded.Open(2).Craft.RequireHqSubcrafts && reloaded.Open(2).Craft.Ingredients==1,"per-character persistence");

        var pliers=new Order{Recipe=34072,Profile=3,Target=198,Farm=Guid.NewGuid()};
        var ingot=new Step(new(3626,19947,"Molybdenum Ingot",9,68,1,false,true,[]),1,false,pliers.Id);
        var collectable=new Step(new(34072,30995,"Rarefied Molybdenum Pliers",9,70,1,true,false,[]),1,true,pliers.Id);
        var sub=CraftGoal.For(pliers,ingot,cfg,270,342);
        Check(sub==new CraftGoal(0,0,0,true) && !sub.Accepts(1,0) && sub.Accepts(1,1),"strict ingredient, no final thresholds");
        Check(!CraftGoal.For(pliers,ingot with {Recipe=ingot.Recipe with {Hq=false}},cfg,270,342).RequireHq,
            "ordinary-only intermediates remain usable");
        var farm=CraftGoal.For(pliers,collectable,cfg,270,342);
        Check(farm==new CraftGoal(2,0,342,false) && farm.Accepts(1,0),"old farm maximizes rating without requiring HQ");
        Check(CraftEngine.Goal(farm.Profile,farm.Target,farm.RequireHq,false,true,4800,0,farm.MinRating)==(4800,3420),
            "maximum collectability and hard appraisal floor");
        Check(CraftGoal.For(pliers,collectable,cfg,270,0).MinRating==270 &&
            CraftGoal.For(pliers with {Profile=2,Target=320},collectable,cfg,270,198).MinRating==320,
            "manual delivery and queued farm minima");
        Check(CraftGoal.For(pliers with {Farm=null},collectable,cfg,0,198)==new CraftGoal(3,198,198,false),
            "explicit target profile stays explicit");
        var strictFinal=new Order{RequireHq=true,Profile=4};
        Check(CraftGoal.For(strictFinal,ingot with {Final=true},cfg,0,0).RequireHq,"strict final still enforced");
        cfg.RequireHqSubcrafts=false;
        Check(CraftGoal.For(strictFinal,ingot,cfg,0,0)==new CraftGoal(0,0,0,false),"final speed setting never lowers intermediate goal");

        // One normal ingot is already in the bags. Make the missing two,
        // verify both, then recalculate the parent from the updated stock.
        var recipes=new Recipes();
        recipes.Add(ingot.Recipe with {Parts=[new(1,1)]});
        recipes.Add(collectable.Recipe with {Parts=[new(19947,3)]});
        var journal=new Journal {Craft=cfg,Orders=[pliers]};
        var stock=new Stock {Bags={[1]=2,[19947]=1}};
        var plan=Plan.Build(recipes,journal,stock,true);
        Check(plan.Error=="" && plan.Steps.Count==2 && plan.Steps[0].Crafts==2 &&
            !plan.Steps[0].Final,"plan missing intermediates first");
        for (int made=1;made<=2;made++)
        {
            stock.Bags[1]--;
            stock.Bags[19947]++;
            stock.Hq[19947]=made;
            plan=Plan.Build(recipes,journal,stock,true);
            Check(plan.Error=="" && plan.Steps[0].Final==(made==2) && pliers.Done==0,
                "verified intermediate yields advance only the material plan");
        }
        var required=plan.Steps.Single().Recipe.Parts.Single();
        int high=stock.Hq[required.Item];
        Check(CraftEngine.DesiredHq(cfg.MaterialsFor(null),required.Count,stock.Count(required.Item)-high,high)==2,
            "parent selects both HQ ingots and fills the remainder with normal");

        var input=new CraftInput(3626,9,68,5400,4900,600,100,490,2736,40,542,525,0,2736,0,
            "100001,100002,100003,100283,100323,100403","","ingot");
        CraftPrediction Solve(CraftInput x)=>SolverWorker.Run(AppContext.BaseDirectory,x,15,default);
        var strict=input with {Minimum=CraftEngine.Goal(sub.Profile,sub.Target,sub.RequireHq,true,false,2736,0).Minimum};
        var full=Solve(strict);
        Check(full.MeetsMinimum(strict) && full.Floor==2736 && full.Steps[^1].Progress>=490,"full-quality ingot completes");
        var careful=Solve(strict with {BaseProgress=350,Allowed="100001,100203,100283,100323"});
        Check(careful.Steps.Select(s=>s.Id).SequenceEqual([100283u,100203u]) &&
            careful.Steps[^1].Progress>=490,"use Careful Synthesis when Basic cannot finish");
        var multiple=Solve(strict with {BaseProgress=210,Allowed="100001,100283"});
        Check(multiple.Steps.Select(s=>s.Id).SequenceEqual([100283u,100001u,100001u]) &&
            multiple.Steps[1].Progress<490 && multiple.Steps[2].Progress>=490,"keep all necessary progress actions");
        var chained=Solve(strict with {Initial=1368,Conditions="HQ ingots"});
        Check(chained.Floor==2736 && chained.Steps[^1].Progress>=490,"HQ inputs still require complete progress");
        var low=input with {Cp=50,Allowed="100001,100002"};
        var plain=Solve(low);
        var mixed=Solve(low with {Initial=1368,Conditions="HQ inputs"});
        Check(plain.MeetsMinimum(low) && plain.Floor>0 && plain.Floor<2736 && plain.Steps[^1].Progress>=490,
            "best effort under insufficient CP");
        Check(mixed.Floor>plain.Floor && mixed.Steps[^1].Progress>=490,"HQ starting quality improves the next craft");
        Check(!mixed.MeetsMinimum(low with {Minimum=2736}),"strict setting blocks a sub-maximal prediction");
        Console.WriteLine($"PASS {tests} HQ policy, saved preferences, collectability and real Raphael quality checks.");
    }
}
