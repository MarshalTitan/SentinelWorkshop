using Newtonsoft.Json;

namespace SentinelWorkshop;

internal static class GatherOrderTests
{
    public static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if (!ok) throw new InvalidDataException("Gathering order · "+label);
            ++checks;
        }
        var catalog=new Recipes();
        catalog.GatheringSource(123,"Cobalt Ore",16,46,false);
        catalog.GatheringSource(124,"Rarefied Cobalt Ore",16,46);
        catalog.GatheringSource(125,"Log",17,10,false);
        catalog.GatheringSource(126,"River fish",18,10,false);
        catalog.GatheringSource(127,"Rarefied Log",17,10);
        catalog.GatheringSource(128,"Rarefied fish",18,10);
        catalog.GatheringSource(123,"Cobalt Ore",16,46,false);
        catalog.Add(new(1,777,"Cobalt Ingot",9,46,1,false,true,[new(123,2)]));
        var ore=GatherOrder.Find(catalog,"  COBALT  ").Single();
        Check(ore.Item==123 && ore.Id==0x8000007bu && !catalog.ByItem.ContainsKey(ore.Item),
            "stable IDs, duplicate nodes and recipe isolation");
        Check(GatherOrder.Find(catalog,"123").Single()==ore && GatherOrder.Find(catalog,"12").Length==0,
            "exact item ID search");
        Check(GatherOrder.Find(catalog,"").Length==3 && GatherOrder.Find(catalog,"fish").Single().Job==18,
            "include ordinary fishing, separate rated items");
        Check(catalog.All.Values.Count(f=>f.Gathered && f.Collectable)==3,"preserve gatherable collectables");
        Check(new uint[]{0,1,6}.All(t=>Index.GatheringJob(t)==16) &&
            new uint[]{2,3,5}.All(t=>Index.GatheringJob(t)==17) &&
            new uint[]{4,7}.All(t=>Index.GatheringJob(t)==18) && Index.GatheringJob(99)==0,"node jobs");

        var journal=new Journal();
        var order=new Order{Recipe=ore.Id,Quantity=150,Source=Route.Gather};
        journal.Add(order);
        var stock=new Stock { Slots=20,Bags={[123]=400} };
        var plan=Plan.Build(catalog,journal,stock);
        Check(plan.Error=="" && plan.Count==150 && plan.Crafts==0 && plan.Needs.Count==0 && plan.Steps.Count==0,
            "standalone fixed order ignores existing stock");
        var batch=new GatherBatch();
        bool Begin(int quantity)=>batch.Prepare([new(123){Short=quantity,Route=Route.Gather}],stock,_=>true);
        Check(Begin(plan.Count) && !batch.Observe(stock,out _),"existing bags do not complete the run");
        stock.Bags[123]+=47;
        Check(!batch.Observe(stock,out int gain) && GatherOrder.Credit(order,ore,gain) && order.Done==47,
            "pause keeps verified partial gains");
        batch.Observe(stock,out gain);
        Check(!GatherOrder.Credit(order,ore,gain) && order.Done==47,"repeat poll and pause do not double credit");
        var restored=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(journal))!;
        order=restored.Orders.Single();
        stock.Bags.Clear();
        plan=Plan.Build(catalog,restored,stock);
        Check(order.Done==47 && plan.Count==103 && Begin(plan.Count),"restart after clearing bags resumes remaining amount");
        stock.Bags[123]=108;
        Check(batch.Observe(stock,out gain) && gain==103 && GatherOrder.Credit(order,ore,gain) &&
            order.Done==150 && Plan.Build(catalog,restored,stock).Count==0,"cap overshoot and finish once");
        Check(!GatherOrder.Credit(order,ore,1) && order.Copy().Done==0,"completed and copied orders");
        var bad=order.Copy() with { Farm=Guid.NewGuid() };
        Check(!GatherOrder.Credit(bad,ore,1) && Plan.Build(catalog,new(){Orders=[bad]},stock).Error!="",
            "ordinary gathering cannot trigger scrip exchange");
        var rated=catalog.All[0x8000007cu];
        var profile=new Order{Recipe=rated.Id,Farm=Guid.NewGuid()};
        Check(!GatherOrder.Credit(profile,rated,1) && Plan.Build(catalog,new(){Orders=[profile]},stock).Error=="",
            "collectable profiles retain rating-based credit");
        Check(GatherOrder.Batch(2500,500,5,4,999,false,0)==1498 &&
            GatherOrder.Batch(150,0,4,4,999,false,0)==0,"slot reserve and partial stacks");
        Check(GatherOrder.Batch(100,9990,8,4,9999,false,11)==9 &&
            GatherOrder.Batch(100,9999,8,4,9999,false,11)==0,"crystal holding limit");
        Check(GatherOrder.Batch(2,0,7,4,1,true,0)==1 && GatherOrder.Batch(2,1,7,4,1,false,18)==0,
            "unique items and maps require manual space");
        Console.WriteLine($"PASS {checks} gathering search, saved orders, partial progress and bag limits");
    }
}
