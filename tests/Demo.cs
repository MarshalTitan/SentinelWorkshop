namespace SentinelWorkshop;

// Offline rendering fixture, compiled exclusively into the test executable.
internal static class Demo
{
    public static Feature Create(Settings settings)
    {
        var now = new DateTimeOffset(2026, 12, 19, 17, 30, 0, TimeSpan.Zero);
        var f = new Feature(settings, () => {}) { Clock = () => now };
        f.SelectCharacter(1);
        var j = f.Book!;
        var b = f.catalog;
        b.Add(new(1,1001,"Cobalt Winglet",9,49,1,false,true,[new(1002,2),new(1003,1),new(2,4)]));
        b.Add(new(2,1002,"Cobalt Ingot",9,42,1,false,true,[new(1004,2),new(1005,1),new(2,5)]));
        b.Add(new(3,1003,"Raptor Leather",12,41,1,false,true,[new(1006,1),new(1007,1),new(5,4)]));
        b.Add(new(4,1008,"Rarefied Cobalt Ingot",9,50,1,true,false,[new(1002,2),new(2,3)]));
        b.Names[1004]="Cobalt Ore"; b.Names[1005]="Iron Ore"; b.Names[1006]="Raptor Skin";
        b.Names[1007]="Black Alumen"; b.Names[2]="Fire Shard"; b.Names[5]="Earth Shard";
        b.Nodes[1004]=["Miner · Northern Thanalan"]; b.Nodes[1007]=["Miner · South Shroud"];
        f.stock = new(){Slots=48, Condition=94, Bags = {[1002]=39,[1003]=33,[1004]=116,[1005]=25,[1007]=8,[2]=930,[5]=120}};
        j.Add(new(){Recipe=1,Quantity=100,Done=27,Priority=2});
        j.Add(new(){Recipe=2,Quantity=20,Priority=1});
        j.Add(new(){Recipe=4,Quantity=10});
        j.Templates.Add(j.Orders[0].Copy());
        j.Sources[1004]=new(){Method=Route.Gather,Keep=10};
        j.Sources[1006]=new(){Method=Route.Monster};
        j.Sources[1007]=new(){Method=Route.Retainer};
        j.Lists[0].Name="Foundry";
        j.Lists[0].Items.Add(new(){Item=1005,Name="Iron Ore",Vendor="Material supplier",Currency=1,Shop=1,Cost=18,Quantity=100,Limit=1800});
        b.Names[33913]="Purple Crafters’ Scrip"; b.Names[1]="Gil";
        j.Farms.Add(new(){Name="Metals", Recipe=4,Currency=33913,Tier=500,List=j.Lists[0].Id, Cycles=4,Batch=5});
        j.Craft.Rotations.Add(new(){Name="Ingot opener",Actions=[100283,100323,100001],Job=9,Ingredients=1});
        j.History.Add(new(){Name="Cobalt Winglet",At=now.AddMinutes(-46),End=now.AddMinutes(-12),
            Crafts=27,Items=27,Hq=22,Intermediate=36,Retrieved=36,Gathered=93,Outcome="Paused"});
        j.Last="Ready to review · Select a source for missing ingredients";
        f.Recalculate(j);
        return f;
    }
}
