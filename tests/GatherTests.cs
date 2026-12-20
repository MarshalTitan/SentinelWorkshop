using Newtonsoft.Json.Linq;

namespace SentinelWorkshop;

internal static class GatherTests
{
    public static void Run()
    {
        int tests=0;
        void Check(bool ok,string label)
        {
            if (!ok) throw new InvalidDataException("Gathering · "+label);
            ++tests;
        }

        // Synthetic item IDs, with quantities from the 200-pliers order.
        const uint cobalt=101, fire=102, sand=103, ingot=104;
        var stock=new Stock { Bags={[fire]=2030,[sand]=2,[ingot]=450} };
        var batch=new GatherBatch();
        Need[] needs=
        [
            new(cobalt){Short=150,Route=Route.Auto},
            new(fire){Short=388,Route=Route.Auto},
            new(sand){Short=206,Route=Route.Gather},
            new(ingot){Short=0,Planned=150,Route=Route.Craft},
            new(105){Short=50,Route=Route.Manual},
            new(106){Short=2,Route=Route.Auto}
        ];
        var probes=new List<uint>();
        Check(batch.Prepare(needs,stock,item=>{ probes.Add(item); return item!=106; }),"supported materials");
        Check(probes.SequenceEqual([cobalt,fire,sand,106u]),"probe only missing gatherable routes");
        var request=JObject.Parse(batch.Request());
        Check((bool?)request["exclusive"]==true && (bool?)request["countRetainers"]==false,"temporary bag-only list");
        var amounts=((JArray)request["items"]!).ToDictionary(row=>(uint)row["itemId"]!,row=>(int)row["quantity"]!);
        Check(amounts.Count==3 && amounts[cobalt]==150 && amounts[fire]==2418 && amounts[sand]==208,
            "held plus missing including crystals");
        Check(!batch.Observe(stock,out int gain) && gain==0,"exclude pre-existing materials");
        stock.Bags[cobalt]=155;
        stock.Bags[fire]=2300;
        Check(!batch.Observe(stock,out gain) && gain==420,"partial gains capped to target");
        Check(!batch.Observe(stock,out gain) && gain==0,"do not double count");
        stock.Bags[fire]=2418;
        stock.Bags[sand]=208;
        Check(batch.Observe(stock,out gain) && gain==324,"all targets held");
        stock.Bags[cobalt]=149;
        Check(!batch.Observe(stock,out gain) && gain==0,"recheck bags after a premature completion");
        Check(!batch.Prepare(needs,stock,_=>false) && !batch.Observe(stock,out _),"unsupported items clear old targets");
        Check(Enum.GetValues<Route>().Where(Feature.GatherRoute).SequenceEqual([Route.Auto,Route.Gather,Route.Fishing]),
            "respect manual, storage, shopping, crafting and monster routes");
        Check(batch.Prepare(Enumerable.Range(1,20).Select(i=>new Need((uint)i){Short=1}).ToArray(),stock,_=>true)
            && ((JArray)JObject.Parse(batch.Request())["items"]!).Count==16,"bound list size");

        var refused=JObject.Parse("""{"ok":false,"error":"Auto-gather is running."}""");
        Check(GatherBatch.StartError(refused,out var id)=="Auto-gather is running." && id==null,"explain busy provider");
        var reply=JObject.Parse("""{"ok":true,"state":"running","runId":"mine","rejected":[]}""");
        Check(GatherBatch.StartError(reply,out id)==null && id=="mine","track successful start");
        reply["state"]="completed";
        Check(GatherBatch.StartError(reply,out id)==null && id=="mine","immediate completion");
        reply["rejected"]=JArray.Parse("""[{"itemId":101,"reason":"Unavailable"}]""");
        Check(GatherBatch.StartError(reply,out id)=="Unavailable" && id=="mine","partial refusal retains cleanup ID");
        Check(GatherBatch.StartError(new JObject { ["ok"]=true },out id)!=null && id==null,"missing run ID");
        var status=JObject.Parse("""{"active":true,"runId":"mine","statusText":"Teleporting..."}""");
        Check(GatherBatch.Owns(status,"mine") && !GatherBatch.Owns(status,"other"),"cancel only our running list");
        status["active"]=false;
        Check(!GatherBatch.Owns(status,"mine") && !GatherBatch.Owns(refused,"mine"),"ignore inactive or lost status");
        var result=JObject.Parse("""{"ok":true,"runId":"mine","state":"completed"}""");
        Check(GatherBatch.ResultError(result,"mine")==null && GatherBatch.ResultError(result,"other")!=null,
            "match completion to our run");
        result["state"]="stopped";
        result["reason"]="Interrupted";
        Check(GatherBatch.ResultError(result,"mine")?.Contains("Interrupted")==true,"surface stopped reason");
        Check(GatherBatch.ResultError(refused,"mine")!=null,"missing result blocks handoff");
        Console.WriteLine($"PASS {tests} GatherBuddy targeting, progress and ownership checks");
    }
}
