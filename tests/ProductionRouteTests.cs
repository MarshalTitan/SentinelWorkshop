namespace SentinelWorkshop;

internal static class ProductionRouteTests
{
    internal static void Run()
    {
        int checks=0;
        void Check(bool value,string label)
        {
            if (!value) throw new InvalidDataException("Production route · "+label);
            ++checks;
        }
        // Recipe sheet ingredients. Simulate one remaining earth crystal as the fourth shortage.
        var recipes=new Recipes();
        recipes.Add(new(34072,30995,"Rarefied Molybdenum Pliers",9,70,1,true,false,
            [new(19947,3),new(19945,1),new(8,6),new(11,5)]));
        recipes.Add(new(3626,19947,"Molybdenum Ingot",9,68,1,false,true,
            [new(19957,4),new(5116,1),new(8,5)]));
        recipes.Add(new(3620,19943,"Oroshigane Ingot",9,63,1,false,true,
            [new(19953,4),new(5111,1),new(8,4)]));
        recipes.Add(new(3623,19945,"Tama-hagane Ingot",9,66,1,false,true,
            [new(19955,4),new(19943,1),new(8,5)]));
        var j=new Journal();
        var o=new Order{Recipe=34072,Quantity=200};
        j.Add(o);
        var stock=new Stock{Slots=114,Condition=100,Bags={
            [19947]=450,[19957]=600,[8]=2030,[19945]=148,[19955]=2,[19953]=208,[5111]=52,[11]=999}};
        Plan Refresh()=>Plan.Build(recipes,j,stock,true);
        Need[] Missing()=>Refresh().Needs.Values.Where(x=>x.Short>0).ToArray();
        var plan=Refresh();
        Check(plan.Error=="" && plan.Crafts==454 && plan.Needs.Count==10 && Missing().Length==4,"200 pliers and 254 intermediate crafts");
        Check(plan.Needs[5116].Short==150 && plan.Needs[8].Short==388 && plan.Needs[19955].Short==206,"ore, crystal and sand shortfalls");
        var saved=ProductionRoute.For(j,false);
        var automatic=ProductionRoute.For(j,true);
        Check(saved.Next(Missing(),false,true,false)==NextStage.Supply,"regular start with automatic routes off");
        Check(automatic.Next(Missing(),false,true,true)==NextStage.Gather,"explicit gather while idle Artisan is installed");
        Check(automatic.Next(Missing(),true,true,false)==NextStage.Gather,"source missing items even if already in the inn");
        Check(!j.AutoGather && !j.AutoInn && !j.AutoGear && !j.BuyMaterials && !j.AutoHunt,"no persistent changes or extra permissions");
        Check(automatic.Next([new(5116){Route=Route.Manual,Short=1}],false,true,false)==NextStage.Supply,"manual route preserved");
        stock.Bags[5116]=150; stock.Bags[8]=2418; stock.Bags[19955]=208;
        Check(automatic.Next(Missing(),false,true,false)==NextStage.Gather,"one missing crystal blocks travel");
        stock.Bags[11]=1000;
        Check(saved.Next(Missing(),false,true,false)==NextStage.EnterInn,"manual travel retained");
        Check(automatic.Next(Missing(),false,false,false)==NextStage.NeedLifestream,"missing provider");
        Check(automatic.Next(Missing(),false,true,true)==NextStage.Travel,"travel once stocked");
        Check(!CraftEngine.VerifiedInn(1186,0) && !CraftEngine.VerifiedInn(177,0),"Solution Nine and invalid classifications rejected");
        var trip=new InnTrip();
        trip.Start(0,100);
        Check(trip.Observe(110,false,false)==Arrival.Wait && trip.Observe(32000,true,true)==Arrival.Wait,"wait for travel to finish");
        Check(trip.Observe(40000,false,false)==Arrival.Wait && trip.Observe(40500,false,true)==Arrival.Verified,"late room load");
        trip.Start(1,50000);
        Check(trip.Observe(60001,false,false)==Arrival.Retry && trip.Observe(200001,true,false)==Arrival.TimedOut,"bounded retry and timeout");
        Check(automatic.Next(Missing(),true,false,true)==NextStage.WaitForArtisan,"no competing synthesis");
        stock.Bags[5116]--;
        Check(automatic.Next(Missing(),true,true,false)==NextStage.Gather,"recheck inventory on arrival");
        stock.Bags[5116]++;

        var final=recipes.All[34072];
        Step? Repeat(uint id, bool deliver=false, uint job=9, FarmProfile? farm=null) =>
            ProductionRoute.Repeat(id,job,j,o,final,Refresh(),stock,j.Repair,farm,deliver,DateTimeOffset.UnixEpoch);
        Check(Repeat(3626)?.Recipe.Id==3626 && Repeat(3626,true)?.Recipe.Id==3626,
            "same recipe repeats with or without automatic turn-ins");
        Check(Repeat(0)==null && Repeat(3620)==null && Repeat(3626,job:10)==null,
            "fresh start, other recipe and other job cannot reuse the log");
        stock.Condition=j.Repair;
        Check(Repeat(3626)==null,"leave crafting mode for repairs");
        stock.Condition=100;
        stock.Bags[5116]--;
        Check(Repeat(3626)==null,"recheck ingredient shortages");
        stock.Bags[5116]++;
        var farm=new FarmProfile{Recipe=34072,Minutes=1};
        o.Farm=farm.Id;
        o.Began=DateTimeOffset.UnixEpoch.AddMinutes(-1);
        Check(Repeat(3626,true,farm:farm)==null && Repeat(3626,farm:farm)==null,
            "farm time limit stops a batch before the next synthesis");
        o.Began=null;
        farm.StopWhenPurchased=true;
        var list=j.Lists.First();
        farm.List=list.Id;
        farm.AutoSpend=true;
        list.Items.Add(new(){Enabled=true,AutoBuy=true,Quantity=1,Purchased=1});
        Check(Repeat(3626,true,farm:farm)==null && Repeat(3626,farm:farm)==null,"stop on reward completion");
        list.Items.Clear();
        Check(Repeat(3626,true,farm:farm)!=null,"empty shopping list is not a completed goal");
        o.Farm=null;

        var input=SynthesisTests.Ingot;
        var rotation=SolverWorker.Run(AppContext.BaseDirectory,input,15,default).Steps;
        var afterEye=new SynthesisFrame(new(0,3626,19947,0,0),false,false,true,2,0,40,2736,300,490,40,2736);
        int actions=0, pauses=0, usedHq=0, nestedHq=0, firstPliersHq=0;
        var made=new Dictionary<uint,int>();
        int reused=0, boundaries=0;
        uint previous=0;
        while (o.Done<o.Quantity && actions<455)
        {
            var current=Refresh();
            if (current.Error!="" || automatic.Next(Missing(),true,false,false)!=NextStage.PrepareCraft)
                throw new InvalidDataException("Unexpected production interruption");
            var step=current.Steps.First();
            var repeat=Repeat(previous);
            if (repeat!=null)
            {
                if (repeat.Recipe.Id!=previous || repeat.Recipe.Id!=step.Recipe.Id)
                    throw new InvalidDataException("Reused another recipe");
                ++reused;
            }
            else ++boundaries;
            if (actions==2)
                Check(current.Crafts==452 && o.Done==0 && step.Recipe.Id==3626 && step.Crafts==148,
                    "452 crafts remaining with no premature final credit");
            if (step.Recipe.Id==3626 && (afterEye.Check(input,step.Recipe.Item,rotation,1)!=StepCheck.Ready ||
                rotation.Length!=2 || rotation[1].Id!=100001 || rotation[1].Progress<input.Progress))
                throw new InvalidDataException("Ingot blocked after Trained Eye");
            if (step.Final && o.Done==0)
                Check(actions==254 && stock.Count(19947)==600 && stock.Count(19945)==200,
                    "all required intermediates in bags before the first pliers");
            if (step.Final && !stock.Space(j.Reserve))
            {
                Check(repeat==null && Repeat(previous,true)==null,"free-slot reserve exits crafting before delivery");
                ++pauses;
                Check(o.Done==110 && stock.Slots==4,"stop at reserve without discarding");
                stock.Slots=114; // simulate the user freeing space before resuming
            }
            foreach (var ingredient in step.Recipe.Parts)
            {
                var hq=stock.Hq.GetValueOrDefault(ingredient.Item);
                int use=CraftEngine.DesiredHq(j.Craft.MaterialsFor(null),ingredient.Count,stock.Count(ingredient.Item)-hq,hq);
                if (use<0 || use>hq) throw new InvalidDataException("Unavailable intermediate");
                if (step.Recipe.Id==3623 && ingredient.Item==19943) nestedHq+=use;
                if (step.Final && o.Done==0) firstPliersHq+=use;
                usedHq+=use;
                stock.Hq[ingredient.Item]=hq-use;
                stock.Bags[ingredient.Item]-=ingredient.Count;
            }
            int before=stock.Count(step.Recipe.Item);
            stock.Bags[step.Recipe.Item]=before+step.Recipe.Yield;
            if (step.Recipe.Id==3626 && !SynthesisFrame.Output(true,2,rotation.Length,before,
                stock.Count(step.Recipe.Item),step.Recipe.Yield))
                throw new InvalidDataException("Unverified ingot output");
            made[step.Recipe.Id]=made.GetValueOrDefault(step.Recipe.Id)+1;
            if (!step.Final)
                stock.Hq[step.Recipe.Item]=stock.Hq.GetValueOrDefault(step.Recipe.Item)+step.Recipe.Yield;
            if (step.Final) { ++o.Done; --stock.Slots; }
            previous=step.Recipe.Id;
            ++actions;
        }
        Check(actions==454 && o.Done==200 && pauses==1 && Refresh().Steps.Count==0 && stock.Bags.Values.All(x=>x>=0),"simulated full order, one space break");
        Check(reused==449 && boundaries==5 && Repeat(previous)==null,
            "reuse 449 times, opening only for four recipes and one bag-space break");
        Check(made[3626]==150 && made[3620]==52 && made[3623]==52 && made[34072]==200,"all four recipes");
        Check(usedHq==254 && stock.Hq.Values.Sum()==0,"all HQ intermediate outputs used with permission");
        Check(nestedHq==52 && firstPliersHq==4,"HQ Oroshigane into Tama-hagane, then all four HQ ingots before existing normal stock");
        Check(ProductionRoute.For(j,false)==saved,"no authority carried into the next order");
        j.AutoInn=j.AutoGather=true;
        Check(ProductionRoute.For(j,false)==automatic,"saved automatic routes still honored");
        Console.WriteLine($"PASS {checks} gathering, inn and crafting handoff checks with {actions} simulated syntheses and {reused} same-recipe repeats");
    }
}
