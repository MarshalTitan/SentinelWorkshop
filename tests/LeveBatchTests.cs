using Newtonsoft.Json;
using System.Text.Json;

namespace SentinelWorkshop;

internal static class LeveBatchTests
{
    public static void Run()
    {
        int passed=0;
        void Check(bool ok,string scenario)
        {
            if(!ok)throw new InvalidOperationException("Leves batch · "+scenario);
            passed++;
        }
        Check(Feature.PeerReady("Waiting",true) && !Feature.PeerReady("Paused",true) &&
            !Feature.PeerReady("Idle",true) && !Feature.PeerReady("Running",true) &&
            !Feature.PeerReady("",true) && Feature.PeerReady("Idle",false),"linked batch requires continued handoff");
        var settings=new Settings();
        var journal=settings.Open(1);
        var catalog=new Recipes();
        catalog.Add(new(1,200,"Biscuits",15,70,3,false,true,[new(300,1),new(400,1),new(2,6)]));
        catalog.Add(new(2,300,"Flour",15,80,2,false,true,[new(500,1)]));
        catalog.Add(new(3,300,"Flour",15,20,2,false,true,[new(500,2),new(2,1)]));
        catalog.Add(new(4,600,"Rolls",15,50,3,false,true,[new(300,1),new(2,2)]));
        catalog.Add(new(5,400,"Syrup",14,40,1,false,true,[new(501,2)]));
        catalog.GatheringSource(700,"Fish",18,10,false);
        var input=new LeveSpec { Id=Guid.NewGuid(),Items=[new(200,90,20),new(200,90,20)],Gather=true,MaxGil=100,MinGil=20,Job=15,Target=76 };
        Check(input.Valid && input.Goals()[200]==180,"duplicate lines combine for 20 triple deliveries");
        Check(input.Same(input with {Items=[..input.Items]}) && !input.Same(input with {MaxGil=200}),"replay or changed authority");
        Check(!(input with {RequireHq=true,PreserveHq=true}).Valid && !(input with {Items=[]}).Valid &&
            !(input with {Items=[new(200,999999),new(200,1)]}).Valid && !(input with {MinGil=-1}).Valid,"bad permissions, ranges, totals");
        var stock=new Stock{Bags={[200]=72,[300]=1,[500]=26,[2]=80},Hq={[200]=15,[300]=1},Slots=50,Condition=100};
        var b=LeveBatch.Create(input,stock);
        LeveEstimate Estimate(LeveBatch? test=null,int support=70,bool qualified=true)=>
            LeveEstimate.Build(catalog,journal,stock,test??b,j=>j==14?support:75,j=>j!=14||qualified,_=>999);
        var result=Estimate();
        Check(result.Error=="" && b.Done==72 && b.Total==180 && result.Orders.Single().Quantity==180,"absolute target plus observed stock");
        Check(result.Plan.Steps.Single(x=>x.Final).Crafts==36 && result.Plan.Steps.First().Recipe.Id==3 &&
            result.Plan.Needs[500].Short==10,"108 missing and alternate eligible nested recipe with surplus");
        Check(result.Plan.Needs[2].Short==154 && result.Plan.Needs[501].Short==72,"nested inputs including shards");
        Check(Estimate(support:30) is {SupportJob:14,SupportLevel:40,Error.Length:>0},"supporting job requirement");
        Check(Estimate(qualified:false).Error.Contains("gearset"),"shared gearset must be usable");
        Check(!b.Reached(_=>75) && b.Reached(_=>76),"craft XP can stop before another production order");
        journal.Craft.ReserveHqForFinal=true;
        stock.Hq[500]=10;
        var reservedTree=Estimate();
        Check(reservedTree.Plan.Needs[500].Short==20 && journal.Craft.MaterialsFor(new(){Ingredients=3},true)==0 &&
            journal.Craft.MaterialsFor(null,false)==2,"final-only HQ includes both planning and custom rotation restrictions");
        journal.Craft.PreferHqSubcrafts=false;
        Check(CraftGoal.For(reservedTree.Orders.Single(),reservedTree.Plan.Steps.First(),journal.Craft,0,0).Profile==1,
            "prefer speed for non-strict intermediates");
        journal.Craft.RequireHqSubcrafts=true;
        Check(CraftGoal.For(reservedTree.Orders.Single(),reservedTree.Plan.Steps.First(),journal.Craft,0,0).Profile==0,
            "required HQ takes priority");
        journal.Craft=new();stock.Hq.Remove(500);
        var both=LeveBatch.Create(input with {Items=[new(200,180),new(600,3)]},stock);
        Check(Estimate(both).Plan.Needs[500].Short==10,"share surplus between orders");
        var high=LeveBatch.Create(input with {RequireHq=true},stock);
        Check(Estimate(high).Plan.Steps.Last().Crafts==55 && high.Done==15,"HQ-only eligibility");
        var normal=LeveBatch.Create(input with {PreserveHq=true},stock);
        Check(Estimate(normal).Plan.Steps.Last().Crafts==41 && normal.Done==57 &&
            normal.Floor(300,1,0)==1,"NQ hand-ins and HQ ingredient reserve");
        var fish=LeveBatch.Create(input with {Items=[new(700,3)]},stock);
        Check(Estimate(fish).Orders.Single() is {Source:Route.Fishing,Quantity:3,Maintain:false},"fish queue");
        stock.Slots=4;
        Check(Estimate().Error.Contains("free slots"),"reserve room for deliveries");
        stock.Slots=50;
        Check(b.CanSpend(100,120) && !b.CanSpend(101,150) && !b.CanSpend(81,100),"maximum and minimum");
        b.ObserveGil(150);b.ObserveGil(90);b.ObserveGil(130);b.ObserveGil(125);
        Check(b.Spent==65 && b.CanSpend(35,125) && !b.CanSpend(36,125),"income cannot reset spending");
        b.Charged=80;
        Check(!b.CanSpend(21,125),"in-flight travel and vendor authorization");
        Check(!b.CanTravel(0,500),"legacy and disabled requests cannot travel even for free");
        var journey=LeveBatch.Create(input with {Teleport=true,Fare=60},stock);
        Check(journey.CanTravel(60,80) && !journey.CanTravel(61,1000) && !journey.CanTravel(-1,1000) &&
            !journey.CanTravel(60,79),"per-teleport cap, unknown fare and minimum balance");
        journey.Charged=45;
        Check(!journey.CanTravel(60,1000) && journey.CanTravel(55,1000),"total budget also applies to each journey");
        Check(!(input with {Fare=-1}).Valid && !(input with {Fare=100000}).Valid &&
            !input.Same(input with {Teleport=true}) && !input.Same(input with {Fare=1000}),"travel permissions and batch identity");
        Check(LeveBatch.Create(input with {Teleport=true,Fare=0},stock).CanTravel(0,20),"free journeys with explicit permission");
        var route=new Journal { Leves=LeveBatch.Create(input,stock), AutoInn=true };
        route.Leves.Attached=true;
        Check(!ProductionRoute.For(route,true).Inn,"Workshop options cannot override denied teleport permission");
        foreach(bool observed in new[]{false,true})
        {
            var order=new Order {Batch=input.Id,Recipe=1};
            var wish=new Wish {Item=501,Currency=1,Limit=50};
            var claim=new Ticket(Guid.NewGuid(),wish.Id,order.Id,wish.Item,1,5,25,false);
            var owner=LeveBatch.Create(input,stock);
            owner.Attached=true;owner.Spent=observed?40:15;owner.PurchaseFloor=40;owner.Charged=40;owner.LastGil=200;
            var withTicket=new Journal{Leves=owner,Orders=[order],Pending=claim};
            withTicket.Lists[0].Items.Add(wish);
            var ledger=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(withTicket))!;
            var paid=new Reply("Completed","",claim.Id,175,null,5,25,0,null,0,false,wish.Item,1,false,0,true);
            Check(!Reconcile.Apply(ledger,paid with {Id=Guid.NewGuid()},null) && ledger.Leves!.Spent==owner.Spent,
                "unmatched vendor receipt never credits the order");
            Check(Reconcile.Apply(ledger,paid,null) && !Reconcile.Apply(ledger,paid,null) &&
                ledger.Leves is {Spent:40,PurchaseFloor:0,LastGil:null},"paused purchase counted once across reload and observed debit");
        }
        var saved=JsonConvert.DeserializeObject<Journal>("{}")!;
        Check(saved.Leves==null && !saved.AllowLeveOrders && saved.LeveReceipts.Count==0,"old settings migrate opt-in");
        var local=new Order{Recipe=4,Quantity=2};
        journal.Orders.Add(local);journal.Leves=b;
        Check(settings.Open(2).Leves==null,"character isolation");
        var restored=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(journal))!;
        Check(restored.Leves?.Request.Same(input)==true && restored.Leves.Spent==65 && restored.Leves.Charged==80,
            "reload retains ownership, request and budget");
        journal.Orders.AddRange(result.Orders); journal.CloseBatch(b,"Cancelled","Cancelled");
        Check(journal.Orders.SequenceEqual([local]) && journal.LeveReceipts.Single().Id==input.Id,"cancel only owned work");
        journal.CloseBatch(b,"Cancelled","Cancelled");
        Check(journal.LeveReceipts.Count==1,"duplicate cancellation");
        var orphan=Guid.NewGuid();
        var recovery=new Journal {Orders=[local]};
        int saves=0;
        LeveReceipt? Recover(string verb="Cancel",bool healthy=true,bool loaded=true,bool write=true)=>
            recovery.ResolveReceipt(orphan,verb,healthy,()=>loaded,()=>{saves++;return write;});
        Check(Recover("Status")==null && Recover("Pause")==null && Recover("Resume")==null && Recover("Start")==null &&
            saves==0 && recovery.LeveReceipts.Count==0,"never infer cancellation from missing, status, pause, retry or resume");
        Check(Recover(healthy:false)?.State=="Unknown" && Recover(loaded:false)?.State=="Unknown" && saves==0,
            "unavailable journal never creates a receipt");
        recovery.Pending=new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),200,1,3,1,false);
        Check(Recover()?.State=="Unknown" && saves==0,"unresolved Exchange ticket prevents retirement");
        recovery.Pending=null;
        recovery.Orders.Add(new(){Batch=Guid.NewGuid()});
        Check(Recover()?.State=="Unknown" && saves==0,"unreconciled linked order prevents retirement");
        recovery.Orders.RemoveAt(1);
        recovery.Leves=LeveBatch.Create(input with {Id=orphan},stock);
        recovery.Leves.Set("Blocked","Review");
        Check(Recover()==null && recovery.Leves.State=="Blocked" && saves==0,"active Blocked retains normal cancellation checks");
        recovery.Leves=null;
        Check(Recover(write:false)?.State=="Unknown" && Recover("Status")==null && saves==1 && recovery.LeveReceipts.Count==0,
            "failed cancellation writes cannot appear on a later poll");
        Check(Recover()?.State=="Cancelled" && recovery.LeveReceipts.Single().Id==orphan &&
            recovery.Orders.Count==1 && ReferenceEquals(recovery.Orders[0],local) && saves==2,
            "verified cancellation before submission preserves unrelated work");
        recovery=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(recovery))!;
        Check(new[]{"Status","Pause","Start","Cancel","Resume"}.All(action=>Recover(action)?.State=="Cancelled") && saves==2,
            "saved cancellation survives reload, polling and late starts");
        recovery.LeveReceipts=[new(orphan,"Blocked","Initial refusal",3,12,80)];
        Check(Recover("Status")?.State=="Blocked" && Recover(write:false)?.State=="Unknown" &&
            Recover("Status")?.State=="Blocked" && Recover() is {State:"Cancelled",Spent:80,Done:3,Total:12} &&
            recovery.LeveReceipts.Count==1,"archive rejection atomically and preserve its budget receipt");
        recovery.LeveReceipts=[new(orphan,"Complete","Done",100,100,80)];
        Check(Recover()?.State=="Complete" && Recover(healthy:false)?.State=="Unknown","never overwrite a terminal success or expose an unsaved result");
        using(var response=JsonDocument.Parse(Feature.LeveResponse(input.Id,"Preview","Estimate",72,180,0,200,-1,result)))
        {
            var row=response.RootElement;
            Check(row.GetProperty("Missing").GetInt32()==108 && row.GetProperty("Id").GetGuid()==input.Id &&
                row.GetProperty("Crafts").GetInt32()==result.Plan.Crafts && !row.TryGetProperty("Character",out _),"IPC preview");
        }
        stock.Bags[200]=180;
        Check(Estimate().Orders.Count==0 && b.Done==180,"resume from verified stock avoids duplicate crafting");
        var observations=StockObservation.Read([
            new(200,"Inventory 1",60,12,false,1000),new(200,"Premium saddlebag 1",3,5,false,1000),
            new(200,"Retainer 1 · bag 1",20,2,true,960),new(200,"Retainer 1 · equipped",1,0,false,1000)]);
        Check(observations[200] is {Saddle:8,Retainer:22,Cached:22,Observed:960,Nq:23,Hq:7},
            "separate remote stock, timestamps, quality and caches, exclude equipment and bags");
        Check(observations[200].Select(true,false,false)==Route.Saddlebag && observations[200].Select(true,false,true)==Route.Retainer &&
            observations[200].Select(false,true,true)==Route.Retainer &&
            new StockObservation(0,1,1,0,0,1).Select(true,false,false)==Route.Auto &&
            new StockObservation(0,1,0,1,0,1,1).Select(false,true,false)==Route.Auto,"match eligible HQ, NQ and fallback storage");
        Check(StockObservation.Read([new(200,"Retainer 1 · bag 1",-1,1,true,20)]).Count==0,"ignore invalid observations");
        var kept=new Journal { Orders=[new(){ Recipe=4,Quantity=9 }] };
        kept.Sources[300]=new(){Keep=1};
        var reservations=Feature.Reserved(catalog,kept,stock,Plan.Build(catalog,kept,stock));
        Check(reservations[300]==1 && reservations[2]==6,"existing subcraft stock, floors and shards reserved once");
        Check(Estimate(LeveBatch.Create(input with {Items=[new(700,5)],RequireHq=true},stock)).Orders.Single()
            is {RequireHq:false,Quantity:5},"gathered products have no HQ requirement");
        journal.Sources[200]=new(){Keep=7};
        Check(Estimate().Orders.Single().Quantity==187 && b.Done==173,"final target preserves the protected minimum");
        journal.Sources[200].Protected=true;
        Check(Estimate().Error.Contains("Protected"),"protected final products cannot be submitted");
        var sample=System.Text.Json.JsonSerializer.Deserialize<LeveSpec>(
            System.Text.Json.JsonSerializer.Serialize(new {Id=input.Id.ToString("D"),Character=123456,Action="Start",
                input.Items,input.Gather,input.MaxGil,input.MinGil,input.Job,input.Target}));
        Check(sample!=null && input.Same(sample),"Leves JSON request and journal identity interoperate");
        Console.WriteLine($"PASS {passed} Leves handoff, stock, crafting, budgeting, recovery and progression checks.");
    }
}
