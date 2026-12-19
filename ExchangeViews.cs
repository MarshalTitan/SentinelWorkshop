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
    private bool acknowledge;
    private static readonly string[] Triggers = ["Currency threshold","Avoid cap","After batch","Affordable","End of run","Order ingredient"];
    private void SearchMarket()
    {
        var r = Exchange(new { Op="search", Search=marketQuery.Trim(), Offset=offset });
        offers=r?.Rows;
        totalOffers=r?.Total??0;
        marketMessage=offers==null?"Exchange unavailable or still loading.":$"{totalOffers:N0} supported offers";
    }
    private void FarmPage(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Scrip farming","Each turnover uses a checked Exchange receipt. Confirm in-game prompts.");
        if (draftFarm is {} f && catalog.All.TryGetValue(f.Recipe,out var r))
        {
            var box=Card(c,109,807,$"{r.Name}  ·  {Job(r.Job)}",ObsidianIcon.Star);
            Field(box,75,"Profile name",()=>ImGui.InputText("##profile",ref f.Name,48));
            if (box.Button("shops","Appraisers",15,135,168,41,ObsidianIcon.Search))
            {
                appraisers=Exchange(new { Op="appraisals", Item=r.Item })?.Rows;
                if (appraisers is not { Length:>0 }) Tell("No supported appraiser. Check Exchange.");
                else { f.Currency=appraisers[0].Currency;f.Shop=appraisers[0].Shop;f.Tier=appraisers[0].Low; }
            }
            box.Text(f.Currency==0?"Search supported turn-ins":ItemName(f.Currency),201,156,20,c.Width-225,Silver);
            if (appraisers is {Length:>0})
            {
                int i=Math.Max(0,Array.FindIndex(appraisers,x=>x.Shop==f.Shop && x.Currency==f.Currency));
                if(Choice(box,187,"Appraisal",ref i,appraisers.Select(a=>$"{ItemName(a.Currency)} · #{a.Shop}").ToArray()))
                { f.Currency=appraisers[i].Currency;f.Shop=appraisers[i].Shop;f.Tier=appraisers[i].Low; }
                var a=appraisers[i];
                Hint(box,255,$"Rating / reward    {a.Low} / {a.First}    ·    {a.Mid} / {a.Second}    ·    {a.High} / {a.Third}");
            }
            Number(box,281,"Minimum rating",ref f.Tier,1,65535);
            Number(box,329,"Batch size",ref f.Batch,1,999);
            Number(box,377,"Free slot reserve",ref f.Free,j.Reserve,139);
            if (r.Gathered) Hint(box,448,"GatherBuddy uses its configured job, gearset and rotation.");
            else Choice(box,425,"Inn room",ref f.Inn,InnNames);
            int choice=j.Lists.FindIndex(x=>x.Id==f.List)+1;
            if(Choice(box,473,"Shopping list",ref choice,["None",..j.Lists.Select(x=>x.Name)]))
                f.List=choice>0?j.Lists[choice-1].Id:Guid.Empty;
            Number(box,521,"Spend at %",ref f.Threshold,1,100);
            Number(box,569,"Cycles",ref f.Cycles,0,9999);
            Number(box,617,"Scrip earnings",ref f.MaxEarned,0,100000000);
            Number(box,665,"Total turn-ins",ref f.MaxItems);
            Number(box,713,"Minutes",ref f.Minutes,0,1440);
            Hint(box,780,"Zero disables that limit. The first reached limit stops production.");
            Switch(c,932,"Stop at currency cap",ref f.StopAtCap);
            Switch(c,982,"Stop when the shopping list is complete",ref f.StopWhenPurchased);
            if(c.Button("cancelFarm","Cancel",14,1040,142,45)) { draftFarm=null; return; }
            if(editable && c.Button("saveFarm","Save profile",168,1040,185,45,color:Mint))
            {
                if (f.Currency==0 || string.IsNullOrWhiteSpace(f.Name) || !(f.StopAtCap||f.Cycles>0||f.Minutes>0||f.MaxItems>0||f.MaxEarned>0))
                { Tell("Choose an appraisal and at least one bounded stopping condition."); }
                else { f.Name=Clean(f.Name); j.Farms.Add(f); draftFarm=null; Changed("Profile saved."); }
            }
            End(c,1110);return;
        }
        if(c.Button("newFarm","Choose collectable",1,111,261,46,ObsidianIcon.Plus,Mint))
        { draft=null;query="";settings.Page=7; }
        float y=179;
        if(j.Farms.Count==0) Hint(c,y+28,"Select a collectable and choose Scrip farm.");
        foreach(var profile in j.Farms)
        {
            var box=Card(c,y,228,profile.Name,ObsidianIcon.Calendar);
            Line(box,89,catalog.All.GetValueOrDefault(profile.Recipe)?.Name??"Recipe unavailable",$"{profile.Batch} per batch");
            Line(box,132,ItemName(profile.Currency),$"Minimum rating {profile.Tier}",Gold);
            if(editable && box.Button($"farm{profile.Id}","Queue",15,166,128,42,color:Mint))
            {
                j.Add(new(){Recipe=profile.Recipe,Quantity=profile.Batch,Profile=3,Target=profile.Tier,Farm=profile.Id});
                Changed("Queued. Start on the dashboard.");
            }
            if(editable && !j.Orders.Any(x=>x.Farm==profile.Id) && box.Button("delete"+profile.Id,"Delete",box.Width-144,166,124,42,color:Danger))
            { j.Farms.Remove(profile);Changed();break; }
            y+=247;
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
        Choice(c,y,"Active list",ref selectedList,j.Lists.Select(x=>x.Name).ToArray());
        var list=j.Lists[selectedList];y+=58;
        if (!editable)
        {
            foreach(var w in list.Items)
            { Line(c,y+23,w.Name,$"{w.Purchased} bought · {w.Remaining(stock.Count(w.Item))} left"); y+=55; }
            End(c,y+35);return;
        }
        if(list.Items.Find(x=>x.Id==editing) is {} wish)
        { EditWish(c,j,list,wish,y);return; }
        Field(c,y,"New list name",()=>ImGui.InputText("##new",ref name,40));
        if(c.Button("add","Create list",14,y+54,154,41,ObsidianIcon.Plus,Mint) && Clean(name).Length>0)
        { j.Lists.Add(new(){Name=Clean(name)});selectedList=j.Lists.Count-1;name="";Changed();return; }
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
            box.Text(w.Name,52,pos+20,21,box.Width-235,w.Enabled?Mint:Ink,true);
            box.Text($"{w.Purchased} bought  ·  {w.Remaining(stock.Count(w.Item))} left  ·  {w.Spent} spent",16,pos+60,18,c.Width-163,Silver);
            if(Reorder(box,j,pos,list.Items,i,c.Width-15)) break;
            if(box.Button("edit"+w.Id,"Edit",box.Width-127,pos+48,108,35)) { editing=w.Id;balanceAt=0; }
            pos+=95;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) drag=-1;
        y+=box.Height+22;
        Field(c,y,"Exchange reward",()=>ImGui.InputText("##query",ref marketQuery,64));y+=55;
        if(c.Button("search","Search",14,y,150,43,ObsidianIcon.Search,Mint)) {offset=0;SearchMarket();}
        if(offset>0 && c.Button("back","Previous",175,y,130,43)){offset=Math.Max(0,offset-30);SearchMarket();}
        if(offset+30<totalOffers && c.Button("more","Next",314,y,106,43)){offset+=30;SearchMarket();}
        y+=64;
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
                    Cost=row.Cost,Yield=row.Yield,Quantity=row.Yield};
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
            balance=Exchange(new{Op="balance",w.Currency})?.Balance;
        }
        int held=stock.Count(w.Item), remaining=w.Remaining(held);
        long cost=(remaining+(long)Math.Max(1,w.Yield)-1)/Math.Max(1,w.Yield)*w.Cost;
        var b=Card(c,y,660,w.Name,ObsidianIcon.BagCheck);
        Hint(b,89,$"{w.Vendor}  ·  {w.Cost:N0} {ItemName(w.Currency)} per {w.Yield}");
        Line(b,128,$"{held} held · {w.Purchased} bought",$"{remaining} left · {cost:N0} cost");
        Line(b,167,$"Balance {balance?.ToString()??"—"}",$"Short {(balance is int n?Math.Max(0,cost+w.Reserve-n).ToString():"—")}",Gold);
        Number(b,202,"Quantity",ref w.Quantity,1);
        Number(b,255,"Minimum balance",ref w.Reserve,0,int.MaxValue);
        Number(b,308,"Total spend limit",ref w.Limit,w.Spent,int.MaxValue);
        Switch(b,361,"Maintain inventory quantity",ref w.Maintain);
        Switch(b,414,"Allow partial purchases",ref w.Partial);
        Switch(b,467,"Skip owned permanent unlocks",ref w.SkipOwned);
        Switch(b,520,"Authorize this shopping entry",ref w.Enabled);
        int when=(int)w.When;
        if (Choice(b,578,"Trigger",ref when,Triggers)) w.When=(Trigger)when;
        y+=b.Height+20;
        if(c.Button("back","Back",12,y,100,42)) editing=Guid.Empty;
        if(c.Button("buy","Request",130,y,136,42,color:Mint)) Buy(j,w);
        if(j.Pending==null && c.Button("remove","Remove",c.Width-135,y,123,42,color:Danger))
        {list.Items.Remove(w);editing=Guid.Empty;Changed();}
        End(c,y+68);
    }
}
