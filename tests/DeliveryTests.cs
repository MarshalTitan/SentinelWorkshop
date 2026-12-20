using Newtonsoft.Json;

namespace SentinelWorkshop;

internal static class DeliveryTests
{
    public static void Run()
    {
        int checks=0;
        void Check(bool pass,string reason)
        {
            if(!pass) throw new InvalidDataException("Delivery · "+reason);
            ++checks;
        }
        const uint item=30995,scrip=33913;
        var pliers=new Formula(34072,item,"Rarefied Molybdenum Pliers",9,70,1,true,false,[]);
        var row=new Offer(item,pliers.Name,3866626,"",scrip,0,1,0,null,0,4000,156,198,270,342,45,49,54);
        var order=new Order{Recipe=pliers.Id,Quantity=200};
        var profile=new FarmProfile{Cycles=0,MaxItems=5};
        var j=new Journal();
        Check(!DeliveryPlan.Enabled(order,pliers,null,false) && DeliveryPlan.Enabled(order,pliers,null,true),"one-run delivery, saved start unchanged");
        Check(!DeliveryPlan.Enabled(order with{KeepCollectables=true},pliers,null,true) &&
            !DeliveryPlan.Enabled(order with{Maintain=true},pliers,null,true),"opt-out and stock targets");
        Check(!DeliveryPlan.Enabled(order,pliers,profile,true),"old profiles stay manual");
        profile.AutoDeliver=true;
        var gathered=pliers with {Gathered=true,Job=16};
        Check(DeliveryPlan.Enabled(order,gathered,profile,false) &&
            !DeliveryPlan.Enabled(order,gathered with {Collectable=false},profile,true),"only rated gathering targets can be delivered");
        Check(DeliveryPlan.Remaining(order,profile)==5 && DeliveryPlan.Remaining(order with{Done=5},profile)==0 &&
            profile.Done(order with{Done=200,Sent=5},DateTimeOffset.UtcNow,false,false),"short final batch and maximum hand-ins");
        Check(DeliveryPlan.Outstanding(order with {Cycles=2,Done=50,Sent=425})==25,"continuous production totals");
        Check(CraftEngine.Goal(0,0,false,false,true,5000,0,198)==(5000,1980) &&
            CraftEngine.Goal(3,342,false,false,true,5000,0,198)==(3420,3420),"respect minimum and higher quality override");
        Check(Feature.SelectGearset(j,16,false,default,[9,16,17],true)==1 &&
            Feature.SelectGearset(j,17,false,default,[9,16,17],true)==2,"discover native MIN and BTN gear");
        int[] ratings=[197,198,269,270,341,342];
        Check(ratings.Select(x=>DeliveryPlan.Payout(row,x)).SequenceEqual(new[]{0,45,45,49,49,54}),"payout boundaries");
        var mixed=new Stock{ Bags={[item]=2}, Tiers={[item]=[198,342]} };
        Check(!DeliveryPlan.EligibleCopies(row,mixed,order with{Done=1},198,out _) &&
            !DeliveryPlan.EligibleCopies(row,mixed,order with{Done=2},270,out _),"protect pre-existing stock and reject low ratings");
        Check(DeliveryPlan.EligibleCopies(row,mixed,order with{Done=2},198,out int max) && max==54 &&
            !DeliveryPlan.WouldOverflow(3946,4000,max) && DeliveryPlan.WouldOverflow(3947,4000,max),"all possible awards must fit");
        profile.List=order.SpendList=j.Lists[0].Id;
        Check(DeliveryPlan.List(order,profile)==Guid.Empty && order.Copy().SpendList==Guid.Empty,"no implicit spend on copy or manual profile");
        profile.AutoSpend=true;
        Check(DeliveryPlan.List(order,profile)==profile.List && DeliveryPlan.Reserve(j,order,null)==5,"opt-in list and reserve an extra reward slot");
        Check(!DeliveryPlan.Triggered(Trigger.Material,3900,4000,90,true,true,true) &&
            !DeliveryPlan.Triggered(Trigger.AfterBatch,3900,4000,90,true,false,false) &&
            DeliveryPlan.Triggered(Trigger.AtThreshold,3600,4000,90,false,false,false),"triggers do not expand permission");
        foreach(bool auto in new[]{false,true})
        {
            // 114 free slots on entry. Subsequent trips retain the same inventory baseline.
            var book=new Journal();
            var o=order with {SpendList=auto?book.Lists[0].Id:Guid.Empty};
            book.Orders.Add(o);
            var wish=new Wish{Enabled=true,AutoBuy=true,When=Trigger.AvoidCap,Item=999,Shop=5,
                Currency=scrip,Cost=100,Limit=7000,Quantity=70,Reserve=100,Partial=true};
            book.Lists[0].Items.Add(wish);
            int trips=0, balance=0,holds=0;
            while(o.Done<200)
            {
                int reserve=DeliveryPlan.Reserve(book,o,null);
                while(!DeliveryPlan.Due(o,114-(int)DeliveryPlan.Outstanding(o),reserve,1))o.Done++;
                o.Delivering=true;
                trips++;
                while(DeliveryPlan.Outstanding(o)>0)
                {
                    if(!DeliveryPlan.Due(o,114,reserve,1))throw new Exception("premature return to inn");
                    int count=(int)DeliveryPlan.Outstanding(o);
                    var bags=new Stock{Bags={[item]=count},Tiers={[item]=Enumerable.Repeat(342,count).ToList()}};
                    if(!DeliveryPlan.EligibleCopies(row,bags,o,198,out int reward))throw new Exception("eligible stock");
                    if(DeliveryPlan.WouldOverflow(balance,4000,reward))
                    {
                        holds++;
                        if(holds==1)Check(o.Sent==74 && balance==3996,"pause before 75th high-tier turn-in");
                        if(DeliveryPlan.List(o,null)==Guid.Empty)balance=0; // simulated manual wallet change
                        else
                        {
                            int units=wish.Next(wish.Purchased,balance);
                            if(units<=0)throw new Exception("no authorized spending room");
                            var buy=book.Pending=new(Guid.NewGuid(),wish.Id,o.Id,wish.Item,scrip,units,units*wish.Cost,false,
                                wish.Shop,1013397,wish.Purchased,0,wish.Reserve);
                            balance-=buy.Limit;
                            Check(balance>=wish.Reserve && Reconcile.Apply(book,new("Completed","",buy.Id,balance,4000,units,buy.Limit,0,
                                null,0,false,wish.Item,scrip,false,wish.Shop,true,buy.Npc,buy.ExpectedHeld,0,wish.Reserve,buy.Limit),null),"confirmed spend");
                        }
                    }
                    balance+=reward;
                    var t=book.Pending=new(Guid.NewGuid(),Guid.Empty,o.Id,item,scrip,1,0,true,row.Shop,1013396,count,198);
                    var reply=new Reply("Completed","",t.Id,balance,4000,1,0,reward,null,0,false,item,scrip,true,row.Shop,true,t.Npc,count,198);
                    if(o.Sent==50)
                    {
                        var loaded=JsonConvert.DeserializeObject<Journal>(JsonConvert.SerializeObject(book))!;
                        var a=new Approval(t.Id,item,scrip,row.Shop,t.Npc,true,count,1,198,0,0);
                        Check(loaded.Orders[0].Delivering && a.Matches(loaded.Pending!) && !(a with{Item=item+1}).Matches(t) &&
                            !(a with{ExpectedHeld=count-1}).Matches(t),"restart preserves exact receipt");
                        Check(!Reconcile.Apply(loaded,reply with{MinRating=1},null) && !Reconcile.Apply(loaded,reply with{Npc=0},null) &&
                            Reconcile.Apply(loaded,reply,null) && !Reconcile.Apply(loaded,reply,null),"no altered or replayed receipt");
                    }
                    if(balance>4000 || !Reconcile.Apply(book,reply,null))throw new Exception("invalid payout");
                }
                o.Delivering=false;
            }
            Check(trips==2 && holds==2 && o.Sent==200 && o.Done==200 && o.Earned==10800 &&
                wish.Spent==(auto?7000:0) && balance==(auto?3800:2808),"two trips, all outputs reconciled, no excess spending");
        }
        Console.WriteLine($"PASS {checks} hand-in, spending, restart and 200-plier checks");
    }
}
