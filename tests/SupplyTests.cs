using Newtonsoft.Json;
using SentinelWorkshop;

internal static class SupplyTests
{
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidDataException("Supply · "+name);
    }
    internal static void Run()
    {
        var old=JsonConvert.DeserializeObject<Journal>("{\"BuyMaterials\":true,\"Orders\":[{\"Source\":2}]}")!;
        Check(old.Orders[0].Strategy==AcquisitionMode.Automatic && old.Orders[0].Source==Route.Gather &&
            !old.Vendors.Enabled && !old.Vendors.Travel,"old approvals grant no new spending");
        var o=new Order{Recipe=1,Quantity=100};
        var j=new Journal{Orders=[o],GilLimit=12000,BuyMaterials=true};
        var v=j.Vendors;
        var book=new Recipes();
        // 100 finished, 100 intermediate, 200 NPC ingredients split between two shops,
        // 400 shared gathered items, and 50 monster drops after pre-owned stock.
        book.Add(new(1,101,"Final",8,1,1,false,true,[new(102,1),new(201,2),new(301,2),new(401,1)]));
        book.Add(new(2,102,"Part",8,1,1,false,true,[new(202,1),new(301,3)]));
        var stock=new Stock{Slots=20,Condition=100,Bags=new(){[201]=100,[301]=100,[401]=50}};
        j.Sources[301]=new(){Method=Route.Gather};j.Sources[401]=new(){Method=Route.Monster};
        var left=Plan.Build(book,j,stock,true);
        Check(left.Crafts==200 && left.Needs[201].Short+left.Needs[202].Short==200 &&
            left.Needs[301].Short==400 && left.Needs[401].Short==50,"adjusted quantities");
        Offer Quote(uint id,uint npc,int unit)=>new(id,"Material",npc+90,"Supplier",1,unit,1,stock.Count(id),false,10000,null,20,
            AutoBuy:true,Npc:npc,X:4,Y:5,Z:6,Teleport:10);
        var a=Quote(201,1,12);var b=Quote(202,2,8);
        Check(v.Quantity(j,o,a,100,10000)==0,"disabled");
        v.Enabled=v.Travel=true;v.OrderLimit=3000;v.SessionLimit=3500;v.MinGil=500;v.UnitLimit=12;v.MaxFare=200;
        Check(VendorRoute.Select([(a,99,50),(b,99,50),(b with {Npc=1},99,50)],20,AcquisitionMode.Automatic)?.Npc==1,"multi-buy stop");
        Check(v.Quantity(j,o,a,100,10000)==99 && v.Quantity(j,o,a,100,1000)==0,"funds and transaction ceiling");
        Check(v.Quantity(j,o,a with {Cost=13},1,10000)==0 && !VendorRoute.Matches(a,a with {Cost=11}),"price change");
        Check(!VendorRoute.Valid(a with {Npc=0}) && !VendorRoute.Valid(a with {Currency=2}) &&
            !VendorRoute.Valid(a with {X=float.NaN}) && !VendorRoute.Valid(a with {AutoBuy=false}),"seller unavailable");
        Check(!stock.Space(20) && !Feature.NativePathSafe(default,new(55,0,0),[new(5,0,0)]),"bag and path blockers");
        Check(!v.CanPayFare(j,o,-1,10000) && !v.CanPayFare(j,o,201,10000) && v.CanPayFare(j,o,150,10000),"journey limit");
        var bundle=a with {Yield=3,Cost=30};
        Check(v.Quantity(j,o,bundle,4,10000)==0,"disallow rounding");
        v.Round=true;Check(v.Quantity(j,o,bundle,4,10000)==6,"explicit rounding");v.Round=false;
        v.Partial=true;Check(v.Quantity(j,o,a,100,524)==2,"partial protected wallet");v.Partial=false;
        o.Strategy=AcquisitionMode.SelfSufficient;
        Check(v.Quantity(j,o,a,1,10000)==0,"self sufficient");o.Strategy=AcquisitionMode.Automatic;
        j.Lists[0].Items.Add(new Wish{Item=201,When=Trigger.Material});
        Check(v.Quantity(j,o,a,1,10000)==0,"explicit restrictions win");j.Lists[0].Items.Clear();
        int wallet=10000,bought=0,visits=0;
        foreach(var seller in new[]{a,b})
        {
            ++visits;
            v.Debit(j,o,100,true);wallet-=100;
            while(Plan.Build(book,j,stock,true).Needs[seller.Item].Short is >0 and var count)
            {
                int qty=v.Quantity(j,o,seller,count,wallet);
                Check(qty>0 && visits<3,"no repeated travel");
                int cost=qty*seller.Cost;
                j.Pending=new(Guid.NewGuid(),Guid.Empty,o.Id,seller.Item,1,qty,cost,false,seller.Shop,seller.Npc,
                    stock.Count(seller.Item),0,500,true,wallet,seller.Cost,1);
                var t=j.Pending;
                // Simulate interruption after submission. Only reconcile the exact receipt.
                j=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(j))!;
                v=j.Vendors;o=j.Orders[0];
                var reply=new Reply("Completed","",t.Id,wallet-cost,null,qty,cost,0,null,0,false,t.Item,1,false,t.Shop,true,t.Npc,t.ExpectedHeld,0,500,cost,
                    true,true,qty,t.ExpectedHeld,wallet);
                var cancelled=reply with {Status="Cancelled",Quantity=0,Spent=0,Issued=false};
                Check(Reconcile.ConfirmedNoDebit(t,cancelled,t.ExpectedHeld,wallet) &&
                    !Reconcile.ConfirmedNoDebit(t,cancelled with {Issued=true},t.ExpectedHeld,wallet) &&
                    !Reconcile.ConfirmedNoDebit(t,cancelled,t.ExpectedHeld+1,wallet) &&
                    !Reconcile.ConfirmedNoDebit(t,cancelled,t.ExpectedHeld,wallet-1),"cancellation requires no issue or debit");
                Check(j.Pending==t && !Reconcile.Apply(j,reply with {Id=Guid.NewGuid()},null) &&
                    !Reconcile.Apply(j,reply with {Review=true},null) && !Reconcile.Apply(j,reply with {Spent=cost+1},null),"uncertain pending");
                Check(Reconcile.Apply(j,reply,null) && !Reconcile.Apply(j,reply,null),"post-restart exactly once");
                stock.Bags[t.Item]=stock.Count(t.Item)+qty;wallet-=cost;bought+=qty;
            }
        }
        Check(bought==200 && wallet==7800 && o.VendorDebit==2200 && v.Debited==2200 &&
            j.GilSpent==2200 && v.Remaining(j,o,wallet)==800 && !v.CanPayFare(j,o,900,wallet),"cumulative limits");
        stock.Bags[301]+=400;stock.Bags[401]+=50;
        int sub=0;
        for(int i=0;i<200;++i)
        {
            left=Plan.Build(book,j,stock,true);
            Check(left.Needs.Values.All(n=>n.Short==0) && left.Error=="","no extra orders");
            var step=left.Steps[0];
            foreach(var part in step.Recipe.Parts)stock.Bags[part.Item]-=part.Count;
            uint id=step.Recipe.Item;
            stock.Bags[id]=stock.Count(id)+1;
            if(step.Final)o.Done++;else sub++;
        }
        Check(sub==100 && o.Done==100 && stock.Count(101)==100 && Plan.Build(book,j,stock,true).Crafts==0,"complete");
        var settings=new Settings();
        var owner=settings.Open(1);
        owner.Vendors=new(){Enabled=true,OrderLimit=1000,SessionLimit=2000,UnitLimit=10};
        owner.BuyMaterials=true;owner.GilLimit=5000;
        Check(!settings.Open(2).Vendors.Enabled && !settings.Open(2).BuyMaterials,"character scope");
        var batch=new LeveBatch{Attached=true,Request=new(){Id=Guid.NewGuid(),Buy=true,MaxGil=5000}};
        owner.Leves=batch;
        var row=new Order{Batch=batch.Request.Id};
        owner.Vendors.Debit(owner,row,500,false);
        owner.Vendors.Debit(owner,row,100,true);
        batch.RestoreVendorLedger([row]);
        var reopened=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(owner))!;
        var rebuilt=new Order{Batch=batch.Request.Id};
        Check(reopened.Vendors.Remaining(reopened,rebuilt,5000)==400 &&
            VendorPolicy.Reserved(reopened,rebuilt)==100,"linked order survives interruption and replan");
        reopened.Vendors.Debit(reopened,rebuilt,400,false);
        Check(reopened.Vendors.Remaining(reopened,new Order{Batch=batch.Request.Id},5000)==0 &&
            reopened.Vendors.Remaining(reopened,new Order(),5000)==1000,"batch cap survives product transitions");
        Console.WriteLine("PASS simulated 100 finals / 100 intermediate crafts / 200 purchased / 400 gathered / 50 drops / two sellers with restart and receipt checks");
    }
}
