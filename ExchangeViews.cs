using Dalamud.Bindings.ImGui;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private int selectedList, totalOffers;
    private string marketQuery = "";
    private Offer[]? offers, appraisers;
    internal FarmProfile? draftFarm;
    private long balanceAt;
    private uint wallet;
    private int? balance;
    private bool acknowledge, restockOnly, autoOffer;
    private uint rewardCurrency;
    private int? walletCap, appraisalCap;
    private static readonly string[] Triggers = ["Currency threshold","Avoid cap","After batch","Affordable","End of run","Order ingredient"];
    private static readonly string[] RewardTriggers = Triggers[..5];
    private static bool IsReward(Offer o) =>
        o.AutoBuy && o.Territory==MorDhona && o.Shop!=0 && o.Currency>1 && o.Cost>0 && o.Yield==1;

    private void OpenRewards(Journal j,Guid listId,uint currency=0)
    {
        var index=j.Lists.FindIndex(x=>x.Id==listId);
        if(index>=0) selectedList=index;
        settings.Page=9;
        marketQuery="";
        offset=0;
        rewardCurrency=currency;
        SearchMarket(true);
    }
    private void SearchMarket(bool restock=false)
    {
        editing=Guid.Empty;
        restockOnly=restock;
        if(!restock) rewardCurrency=0;
        var r = Exchange(new { Op="search", Search=marketQuery.Trim(), Offset=offset,
            RestockOnly=restock, Currency=rewardCurrency });
        offers=r is {Status:"Completed"} ? r.Rows : null;
        // Earlier Exchange versions ignore RestockOnly. Never offer those rows for automation.
        if(restock && offers!=null && offers.Any(o=>!IsReward(o) || rewardCurrency!=0 && o.Currency!=rewardCurrency))
            offers=null;
        totalOffers=offers==null?0:r!.Total;
        marketMessage=offers==null?"Check Sentinel Exchange is updated and ready.":
            restock?$"{totalOffers:N0} automatic rewards in Mor Dhona":$"{totalOffers:N0} supported offers";
    }
    private void LoadAppraisers(FarmProfile f,uint item)
    {
        var r=Exchange(new { Op=f.AutoDeliver?"deliveryInfo":"appraisals", Item=item });
        appraisalCap=f.AutoDeliver?r?.Cap:null;
        appraisers=r is {Status:"Completed",Rows:not null}
            ? r.Rows.Where(a=>a.Item==item && a.Currency!=0 && a.Shop!=0 &&
                (!f.AutoDeliver || a.Shop==AppraiserShop && a.Low>0 && a.First>0 && a.Currency==r.Currency &&
                 r.Item==item && r.Shop==a.Shop && r.Npc==AppraiserNpc && r.Cap>0)).ToArray()
            : [];
        if(f.AutoDeliver && appraisers.Length!=1) appraisers=[];
        var a=appraisers.FirstOrDefault(x=>x.Currency==f.Currency && x.Shop==f.Shop)??appraisers.FirstOrDefault();
        if(a?.Currency!=f.Currency || a?.Shop!=f.Shop) f.AutoSpend=false;
        f.Currency=a?.Currency??0;
        f.Shop=a?.Shop??0;
        if(a!=null) f.Tier=Math.Max(f.Tier,a.Low);
    }
    private bool ReadyReward(Wish w,uint currency) =>
        w.Enabled && w.AutoBuy && w.Territory==MorDhona && w.Shop!=0 && w.Currency==currency && w.Yield==1 &&
        w.When is (Trigger.AvoidCap or Trigger.AtThreshold or Trigger.Affordable or Trigger.AfterBatch or Trigger.End) &&
        w.Next(stock.Count(w.Item),appraisalCap??0)>0;

    private void EditFarm(ObsidianCanvas c,Journal j,FarmProfile f,Formula r)
    {
        var box=Card(c,109,540,$"{r.Name}  ·  {Job(r.Job)}",ObsidianIcon.Star);
        Field(box,75,"Profile name",()=>ImGui.InputText("##profile",ref f.Name,48));
        if(Switch(box,124,"Automatic turn-ins in Mor Dhona",ref f.AutoDeliver))
        {
            f.AutoSpend=false;
            LoadAppraisers(f,r.Item);
        }
        if(box.Button("shops","Appraisers",15,177,168,41,ObsidianIcon.Search) ||
            f.AutoDeliver && appraisers==null)
            LoadAppraisers(f,r.Item);
        box.Text(f.Currency==0?"Check Exchange and retry":ItemName(f.Currency),201,198,20,c.Width-225,Silver);
        if(appraisers is {Length:>0})
        {
            int i=Math.Max(0,Array.FindIndex(appraisers,x=>x.Shop==f.Shop && x.Currency==f.Currency));
            if(f.AutoDeliver)
                Hint(box,250,r.Gathered?"Gather, deliver and resume gathering.":"Gather, craft at the inn, deliver and return.");
            else if(Choice(box,229,"Appraisal",ref i,appraisers.Select(a=>$"{ItemName(a.Currency)} · #{a.Shop}").ToArray()))
            { f.Currency=appraisers[i].Currency;f.Shop=appraisers[i].Shop;f.Tier=appraisers[i].Low; }
            var a=appraisers[i];
            Hint(box,292,$"Rating / reward    {a.Low} / {a.First}    ·    {a.Mid} / {a.Second}    ·    {a.High} / {a.Third}");
        }
        else
        {
            Hint(box,250,f.AutoDeliver?"No verified automatic route. Check Exchange.":"Select Appraisers for available turn-ins.",Gold);
            if(f.AutoDeliver) Hint(box,292,"Turn off automatic turn-ins to choose manually.");
        }
        Number(box,320,"Minimum rating",ref f.Tier,appraisers?.FirstOrDefault(x=>x.Shop==f.Shop && x.Currency==f.Currency)?.Low??1,65535);
        Number(box,370,"Batch size",ref f.Batch,1,999);
        Number(box,420,"Free slot reserve",ref f.Free,j.Reserve,139);
        if(r.Gathered) Hint(box,492,"GatherBuddy uses its configured gear and rotation.");
        else Choice(box,470,"Inn room",ref f.Inn,InnNames);

        var rewards=Card(c,667,f.AutoDeliver?391:285,"Shopping list",ObsidianIcon.Bag);
        int choice=j.Lists.FindIndex(x=>x.Id==f.List)+1;
        if(Choice(rewards,76,"Selected list",ref choice,["None",..j.Lists.Select(x=>x.Name)]))
        {
            f.List=choice>0?j.Lists[choice-1].Id:Guid.Empty;
            f.AutoSpend=false;
        }
        var list=j.Lists.Find(x=>x.Id==f.List);
        Number(rewards,126,"Threshold %",ref f.Threshold,1,100);
        Switch(rewards,176,"Stop when the list is complete",ref f.StopWhenPurchased);
        int ready=list?.Items.Count(w=>ReadyReward(w,f.Currency))??0;
        if(f.AutoDeliver)
        {
            if(ready>0 || f.AutoSpend)
                Switch(rewards,226,"Spend scrips on approved rewards in this list",ref f.AutoSpend);
            else Hint(rewards,248,"Enable a matching reward and set its spend limit.",Gold);
            Hint(rewards,290,f.AutoSpend?"Uses existing scrips above each entry’s reserve.":"Automatic purchases are off.",f.AutoSpend?Gold:Silver);
            if(rewards.Button("rewards","Choose rewards",15,326,206,43,ObsidianIcon.Search,Mint))
                OpenRewards(j,f.List,f.Currency);
            rewards.Text($"{ready} ready",238,348,19,rewards.Width-250,ready>0?Mint:Silver);
        }
        else if(rewards.Button("lists","Shopping lists",15,226,206,43,ObsidianIcon.Bag))
        {
            if(choice>0) selectedList=choice-1;
            marketQuery="";offset=0;SearchMarket();settings.Page=9;
        }

        float top=667+rewards.Height+18;
        var limits=Card(c,top,375,"Stopping conditions",ObsidianIcon.Clock);
        Number(limits,76,"Cycles",ref f.Cycles,0,9999);
        Number(limits,126,"Scrip earnings",ref f.MaxEarned,0,100000000);
        Number(limits,176,"Total turn-ins",ref f.MaxItems);
        Number(limits,226,"Minutes",ref f.Minutes,0,1440);
        if(f.AutoDeliver) Hint(limits,298,"Pauses before overflow if spending cannot help.",Gold);
        else Switch(limits,276,"Stop at currency cap",ref f.StopAtCap);
        Hint(limits,344,f.Cycles==0?"Continuous until another limit or manual stop.":"0 disables a limit. Set cycles to 0 to repeat.",f.Cycles==0?Gold:Silver);
        float y=top+limits.Height+20;
        if(c.Button("cancelFarm","Cancel",14,y,142,45)) { draftFarm=null; return; }
        if(editable && c.Button("saveFarm","Save profile",168,y,185,45,color:Mint))
        {
            if(f.Currency==0 || f.Shop==0 || Clean(f.Name).Length==0)
                Tell("Name the profile and select a verified appraisal.");
            else if(f.AutoDeliver && (f.Shop!=AppraiserShop || appraisers is not [var route] ||
                    route.Item!=r.Item || route.Currency!=f.Currency || route.Shop!=f.Shop || f.Tier<route.Low))
                Tell("Select Appraisers to verify the Mor Dhona route.");
            else if(f.AutoSpend && (!f.AutoDeliver || ready==0))
                Tell("Enable a matching automatic reward with remaining budget.");
            else if(f.StopWhenPurchased && (list==null || !list.Items.Any(w=>w.Enabled) || f.AutoDeliver && !f.AutoSpend))
                Tell("Enable spending and choose a list, or turn off the list stop.");
            else if(!(f.AutoDeliver||f.StopAtCap||f.Cycles>0||f.Minutes>0||f.MaxItems>0||f.MaxEarned>0))
                Tell("Choose at least one stopping condition.");
            else
            {
                if(f.AutoDeliver) f.StopAtCap=true;
                f.Name=Clean(f.Name); j.Farms.Add(f); draftFarm=null; Changed("Profile saved.");
            }
        }
        End(c,y+65);
    }

    private void FarmPage(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Scrip farming","Queue a saved profile, then start it on the dashboard.");
        if (draftFarm is {} f && catalog.All.TryGetValue(f.Recipe,out var r))
        {
            EditFarm(c,j,f,r);return;
        }
        if(c.Button("newFarm","Choose collectable",1,111,261,46,ObsidianIcon.Plus,Mint))
        { draft=null;query="";settings.Page=7; }
        float y=179;
        if(j.Farms.Count==0) Hint(c,y+28,"Select a collectable and choose Scrip farm.");
        foreach(var profile in j.Farms)
        {
            var box=Card(c,y,309,profile.Name,ObsidianIcon.Calendar);
            var recipe=catalog.All.GetValueOrDefault(profile.Recipe);
            Line(box,89,recipe?.Name??"Recipe unavailable",$"{profile.Batch} per batch");
            Line(box,132,ItemName(profile.Currency),$"Minimum rating {profile.Tier}",Gold);
            Line(box,175,profile.AutoDeliver?"Automatic turn-ins":"Manual review",profile.Cycles==0?"Continuous":$"{profile.Cycles} cycles",profile.Cycles==0?Gold:Silver);
            Line(box,218,j.Lists.Find(x=>x.Id==profile.List)?.Name??"No list",profile.AutoSpend?"Auto spending on":"Auto spending off",profile.AutoSpend?Gold:Silver);
            if(editable && box.Button($"farm{profile.Id}","Queue",15,247,128,42,color:Mint))
            {
                j.Add(new(){Recipe=profile.Recipe,Quantity=profile.Batch,Profile=recipe?.Gathered==true?3:2,Target=profile.Tier,Farm=profile.Id});
                Changed("Queued. Start on the dashboard.");
            }
            if(editable && !j.Orders.Any(x=>x.Farm==profile.Id) && box.Button("delete"+profile.Id,"Delete",box.Width-144,247,124,42,color:Danger))
            { j.Farms.Remove(profile);Changed();break; }
            y+=328;
        }
        End(c,y+69);
    }
    private void ShoppingPage(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Shopping lists",marketMessage.Length>0?marketMessage:j.LastReceipt.Length>0?j.LastReceipt:"Only explicitly enabled lines within their budgets can be requested.");
        float y=110;
        if(j.Pending is {} t)
        {
            var pending=Card(c,y,230,"Awaiting Exchange",ObsidianIcon.Clock);
            Line(pending,91,ItemName(t.Item),$"{t.Quantity} × {(t.TurnIn?"turn-in":"purchase")}");
            Hint(pending,130,"Finish or cancel the existing request. Never submit a second copy.",Gold);
            if(pending.Button("cancel","Cancel request",17,158,205,46,color:Danger)) Poll(j,Environment.TickCount64,true);
            if(pending.Button("check","Check status",232,158,174,46)) { marketAt=0;Poll(j,Environment.TickCount64); }
            y+=248;
            if (!running && acknowledge && c.Button("review","I reconciled this order in Exchange",15,y,390,41,color:Gold))
            {
                ReconcileManual(j);
            }
            else if (!running && !acknowledge && c.Button("review","Review unresolved receipt",15,y,314,41)) acknowledge=true;
            End(c,y+82);return;
        }
        if(Choice(c,y,"Active list",ref selectedList,j.Lists.Select(x=>x.Name).ToArray()))
        { editing=Guid.Empty; drag=-1; }
        var list=j.Lists[selectedList];y+=58;
        if (!editable)
        {
            foreach(var w in list.Items)
            { Line(c,y+23,w.Name,$"{w.Purchased} bought · {w.Remaining(stock.Count(w.Item))} left"); y+=55; }
            End(c,y+35);return;
        }
        if(list.Items.Find(x=>x.Id==editing) is {} wish)
        { EditWish(c,j,list,wish,y);return; }
        if(draftFarm is {} f)
        {
            if(c.Button("link","Use list for profile",14,y,220,42,color:Mint))
            {
                if(f.List!=list.Id) f.AutoSpend=false;
                f.List=list.Id; settings.Page=8;
            }
            if(c.Button("return","Back to profile",246,y,174,42)) settings.Page=8;
            y+=58;
        }
        Field(c,y,"New list name",()=>ImGui.InputText("##new",ref name,40));
        if(c.Button("add","Create list",14,y+54,154,41,ObsidianIcon.Plus,Mint) && Clean(name).Length>0)
        {
            if(j.Lists.Any(x=>string.Equals(x.Name,Clean(name),StringComparison.OrdinalIgnoreCase)))
            { Tell("Choose a unique list name."); return; }
            j.Lists.Add(new(){Name=Clean(name)});selectedList=j.Lists.Count-1;name="";Changed();return;
        }
        y+=114;
        int max=(int)Math.Clamp(j.GilLimit,0,int.MaxValue);
        if (Number(c,y,"Total gil budget",ref max,0,int.MaxValue)) j.GilLimit=max;
        Switch(c,y+51,"Request approved materials while producing",ref j.BuyMaterials);
        y+=112;
        foreach(var group in list.Items.Where(w=>w.Enabled && w.Yield>0).GroupBy(w=>w.Currency))
        {
            long total=group.Sum(w => (w.Remaining(stock.Count(w.Item))+(long)w.Yield-1)/w.Yield*w.Cost);
            Line(c,y+21,ItemName(group.Key),$"{total:N0} remaining",Gold); y+=50;
        }
        var box=Card(c,y,75+95*Math.Max(1,list.Items.Count),list.Name,ObsidianIcon.Bag);
        float pos=76;
        if(list.Items.Count==0) Hint(box,109,"Find a reward below and configure its quantity.");
        for(int i=0;i<list.Items.Count;i++)
        {
            var w=list.Items[i];
            string mode=!w.Enabled?"Off":w.AutoBuy?"Auto":"Manual";
            box.Text($"{mode}  ·  {w.Name}",52,pos+20,21,box.Width-235,w.Enabled?Mint:Ink,true);
            box.Text($"{w.Purchased} bought  ·  {w.Remaining(stock.Count(w.Item))} left  ·  {w.Spent:N0}/{w.Limit:N0} spent",16,pos+60,18,c.Width-163,Silver);
            if(Reorder(box,j,pos,list.Items,i,c.Width-15)) break;
            if(box.Button("edit"+w.Id,"Edit",box.Width-127,pos+48,108,35)) { editing=w.Id;balanceAt=0; }
            pos+=95;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) drag=-1;
        y+=box.Height+22;
        if(Switch(c,y,"Automatic scrip rewards only  ·  Mor Dhona",ref restockOnly))
        { offset=0; SearchMarket(restockOnly); }
        y+=53;
        if(restockOnly && rewardCurrency!=0)
        {
            c.Text(ItemName(rewardCurrency),16,y+20,20,c.Width-188,Mint);
            if(c.Button("allScrips","All scrips",c.Width-166,y,150,41))
            { rewardCurrency=0;offset=0;SearchMarket(true); }
            y+=52;
        }
        Field(c,y,"Exchange reward",()=>ImGui.InputText("##query",ref marketQuery,64));y+=55;
        if(c.Button("search","Search",14,y,150,43,ObsidianIcon.Search,Mint)) {offset=0;SearchMarket(restockOnly);}
        if(offset>0 && c.Button("back","Previous",175,y,130,43)){offset=Math.Max(0,offset-30);SearchMarket(restockOnly);}
        if(offset+30<totalOffers && c.Button("more","Next",314,y,106,43)){offset+=30;SearchMarket(restockOnly);}
        y+=64;
        if(offers is {Length:0}) Hint(c,y+14,"No matching rewards.");
        int idx=0;
        foreach(var row in offers??[])
        {
            c.Fill(0,y,c.Width,106,Panel,10);
            c.Text(row.Name,16,y+23,21,c.Width-144,Ink,true);
            c.Text($"{row.Yield} for {row.Cost} {ItemName(row.Currency)}  ·  {row.Vendor}",16,y+54,18,c.Width-148,Silver);
            c.Text($"Held {row.Held}   ·   Balance {row.Balance?.ToString()??"—"}   ·   {(row.Owned==true?"Unlocked":row.Owned==false?"Missing":"Unlock unknown")}",16,y+83,18,c.Width-139,Silver);
            if(c.Button("add"+idx++,"Add",c.Width-119,y+28,106,43,ObsidianIcon.Plus,Mint))
            {
                var w=new Wish{Item=row.Item,Name=row.Name,Shop=row.Shop,Vendor=row.Vendor,Currency=row.Currency,Territory=row.Territory,
                    Cost=row.Cost,Yield=row.Yield,Quantity=row.Yield,
                    When=IsReward(row)?Trigger.AvoidCap:Trigger.AtThreshold};
                list.Items.Add(w);editing=w.Id;balanceAt=0;Changed();
            }
            y+=116;
        }
        End(c,y+35);
    }
    private void EditWish(ObsidianCanvas c,Journal j,Shopping list,Wish w,float y)
    {
        if(Environment.TickCount64>=balanceAt || wallet!=w.Currency)
        {
            wallet=w.Currency;balanceAt=Environment.TickCount64+4000;
            var info=Exchange(new{Op="balance",w.Currency});
            balance=info?.Balance;
            walletCap=info?.Cap;
            autoOffer=w.Territory==MorDhona && w.Currency>1 &&
                Exchange(new { Op="search", RestockOnly=true, w.Item,w.Currency,w.Shop,w.Territory })
                    is {Status:"Completed",Rows:[var match]} && IsReward(match) &&
                match.Item==w.Item && match.Shop==w.Shop && match.Currency==w.Currency &&
                match.Cost==w.Cost && match.Yield==w.Yield;
        }
        int held=stock.Count(w.Item), remaining=w.Remaining(held);
        long cost=(remaining+(long)Math.Max(1,w.Yield)-1)/Math.Max(1,w.Yield)*w.Cost;
        bool showAuto=autoOffer || w.AutoBuy;
        var b=Card(c,y,showAuto?835:660,w.Name,ObsidianIcon.BagCheck);
        Hint(b,89,$"{w.Vendor}  ·  {w.Cost:N0} {ItemName(w.Currency)} per {w.Yield}");
        Line(b,128,$"{held} held · {w.Purchased} bought",$"{remaining} left · {cost:N0} cost");
        Line(b,167,$"Balance {balance?.ToString()??"—"} / {walletCap?.ToString()??"—"}",$"Short {(balance is int n?Math.Max(0,cost+w.Reserve-n).ToString():"—")}",Gold);
        Number(b,202,"Quantity",ref w.Quantity,1);
        Number(b,255,"Minimum balance",ref w.Reserve,0,int.MaxValue);
        Number(b,308,"Total spend limit",ref w.Limit,w.Spent,int.MaxValue);
        Switch(b,361,"Maintain inventory quantity",ref w.Maintain);
        Switch(b,414,"Allow partial purchases",ref w.Partial);
        Switch(b,467,"Skip owned permanent unlocks",ref w.SkipOwned);
        if(Switch(b,520,"Authorize this shopping entry",ref w.Enabled) && !w.Enabled)
            w.AutoBuy=false;
        if(showAuto && Switch(b,573,"Allow automatic scrip purchases",ref w.AutoBuy) &&
            w.AutoBuy && w.When==Trigger.Material) w.When=Trigger.AvoidCap;
        int when=(int)w.When;
        if (Choice(b,showAuto?626:578,"Trigger",ref when,w.AutoBuy?RewardTriggers:Triggers)) w.When=(Trigger)when;
        if(showAuto)
        {
            Hint(b,694,w.When switch
            {
                Trigger.AvoidCap=>"Buy before the next turn-in would overflow.",
                Trigger.AtThreshold=>"Buy at the threshold or before overflow.",
                Trigger.AfterBatch=>"Buy after a complete batch of turn-ins.",
                Trigger.Affordable=>"Buy when the balance covers the purchase.",
                Trigger.End=>"Buy after the final cycle. Cap pauses may come first.",
                _=>"Ingredient requests require manual review."
            });
            Hint(b,735,"The limit covers all runs. Allow partial buys over 99.");
            string status=!autoOffer?"Offer unavailable. Recheck Exchange.":
                !w.Enabled?"Authorize the entry to allow purchases.":
                !w.AutoBuy?"Automatic purchases are off.":
                w.Limit-w.Spent<w.Cost?"Raise the limit to cover at least one purchase.":
                remaining<=0?"Target reached.":
                remaining<w.Yield?"Increase quantity to a whole offer.":
                walletCap is not >0?"Cannot verify the scrip cap.":
                w.Next(held,walletCap.Value)==0?"Review reserve and quantity or allow partial buys.":
                "Enable spending on the order or profile to use this entry.";
            Hint(b,782,status,Gold);
        }
        y+=b.Height+20;
        if(c.Button("back","Back",12,y,100,42)) editing=Guid.Empty;
        if(c.Button("buy","Request",130,y,136,42,color:Mint)) Buy(j,w);
        if(j.Pending==null && c.Button("remove","Remove",c.Width-135,y,123,42,color:Danger))
        {list.Items.Remove(w);editing=Guid.Empty;Changed();}
        End(c,y+68);
    }
}
