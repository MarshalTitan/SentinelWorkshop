using Dalamud.Bindings.ImGui;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;
using Newtonsoft.Json;
using Lumina.Excel.Sheets;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    public ObsidianPage[] Pages { get; } =
    [
        new(0,"Dashboard",ObsidianIcon.Grid), new(1,"Orders",ObsidianIcon.List),
        new(2,"Recipe browser",ObsidianIcon.Book), new(3,"Materials",ObsidianIcon.Layers),
        new(4,"Gathering",ObsidianIcon.Map), new(5,"Monster farming",ObsidianIcon.Target),
        new(6,"Rotations",ObsidianIcon.Tune), new(7,"Collectables",ObsidianIcon.Star),
        new(8,"Scrip farming",ObsidianIcon.Calendar), new(9,"Shopping lists",ObsidianIcon.BagCheck),
        new(10,"Storage",ObsidianIcon.Bag), new(11,"History",ObsidianIcon.History),
        new(12,"Plugins",ObsidianIcon.Plug,true), new(13,"Settings",ObsidianIcon.Gear),
        new(14,"Production costs",ObsidianIcon.Layers),new(15,"Restock rules",ObsidianIcon.BagCheck),
        new(16,"Material vendors",ObsidianIcon.BagCheck)
    ];
    private static readonly string[] Profiles=["Maximum quality","Guaranteed completion","Maximum collectability","Target collectability","Fast production","Custom rotation"];
    private static readonly string[] Routes=Enum.GetNames<Route>();
    private int cursor, previousPage=-1, drag=-1, period, offset;
    private uint material;
    internal string query="";
    private string name="";
    private Formula[]? results;
    private bool onlyCollectable,showGatherOrders;
    internal Order? draft;
    private Guid deleting, edit, editing;
    private Plan? preview;
    private int gear;
    private long storageTime;
    private string storageHint="";
    private bool editable => !running && Book?.Pending==null && Book?.Leves?.Attached!=true;

    public bool Command(string args)
    {
        var s=args.Trim().ToLowerInvariant();
        if (s is "stop" or "pause") { Stop(s=="pause"?"Paused":"Stopped"); return true; }
        if (Book!=null && s=="overlay") { Book.Overlay=!Book.Overlay; Changed(); return true; }
        settings.Page=s switch
        {
            "dashboard"=>0, "orders"=>1,"browser"=>2,"materials"=>3,"gather"=>4,"hunt"=>5,
            "rotations"=>6,"collectables"=>7,"scrips"=>8,"shopping"=>9,"storage"=>10,
            "history"=>11,"plugins"=>12,"settings"=>13,"costs"=>14,"restock"=>15,"vendors"=>16,_=>settings.Page
        };
        if (s=="browser") draft=null;
        SaveSoon(); return false;
    }
    private void ResetView()
    {
        ClearSupply();confirmSession=false;
        recentChanges.Clear();baseline.Clear();comparison.Clear();observedAt=maintainAt=0;
        maxFirst=-1;lastQuote=0;currentRule=null;historyPos=0;costPage=0;
        balance=null; wallet=0; balanceAt=0; acknowledge=false; confirmedIdle=false;
        draft=null; results=null; query=name=""; cursor=offset=0; drag=-1; previousPage=-1;
        draftFarm=null; material=0; deleting=edit=editing=Guid.Empty;
        marketQuery=marketMessage=storageHint=""; offers=appraisers=null; selectedList=0;
        restockOnly=false; rewardCurrency=0; showGatherOrders=false;
        stock=new(); plan=all=new(); dirty=true; preview=null; overlayFirst=true; onlyCollectable=false;
        bellAt=0; bellHint=""; retainer=0; storageTime=marketAt=0; readiness=null; inventoryAt=0; engine?.Stop();
        if (Book is {} j)
        {
            if (j.Lists.Count==0) j.Lists.Add(new());
            if (j.Orders.Count>0) j.Last="Paused. Review materials before starting.";
        }
    }
    private void Page(int page,ObsidianCanvas c,Journal j)
    {
        if (page!=previousPage)
        { cursor=0; drag=-1; deleting=Guid.Empty; previousPage=page; results=null; showGatherOrders=false; }
        switch(page)
        {
            case 1: Orders(c,j); break;
            case 2: case 7: Browser(c,j,page==7); break;
            case 4 when showGatherOrders: GatheringOrders(c,j); break;
            case 3: case 4: case 10: Materials(c,j,page); break;
            case 5: Monsters(c,j); break;
            case 6:
                Heading(c,"Crafting rotations","Recipe override  /  matching profile  /  Raphael  /  optional fallback");
                c.Cursor(8,111);
                if (engine!=null)
                {
                    if (running && !engine.Busy) { c.Text("Pause production to edit.",8,133,21,c.Width-12,Gold); End(c,182); }
                    else engine.Draw();
                }
                else CraftEngine.DrawEmpty(j.Craft);
                break;
            case 8: FarmPage(c,j); break;
            case 9: ShoppingPage(c,j); break;
            case 11: History(c,j); break;
            case 12: Plugins(c,j); break;
            case 13: Options(c,j); break;
            case 14: Costs(c,j);break;
            case 15: Rules(c,j);break;
            case 16: Suppliers(c,j);break;
            default: Dashboard(c,j); break;
        }
    }
    private bool Choice(ObsidianCanvas c,float y,string label,ref int value,string[] options)
    {
        if (options.Length==0) return false;
        var index=Math.Clamp(value,0,options.Length-1);
        bool changed=false;
        Field(c,y,label,()=>changed=ImGui.Combo("##choose",ref index,options,options.Length));
        if (changed) { value=index; Changed(); preview=null; }
        return changed;
    }
    private bool Number(ObsidianCanvas c,float y,string label,ref int value,int min=0,int max=999999)
    {
        var number=value;
        bool changed=false;
        Field(c,y,label,()=>changed=ImGui.InputInt("##value",ref number,1,10));
        if (changed) { value=Math.Clamp(number,min,max); Changed(); preview=null; }
        return changed;
    }
    private bool Switch(ObsidianCanvas c,float y,string label,ref bool on)
    {
        c.Text(label,18,y+22,20,c.Width-106);
        c.Toggle(c.Width-73,y+22,on);
        if (!c.Hit("toggle"+label,10,y,c.Width-20,44)) return false;
        on=!on; Changed(); preview=null; return true;
    }
    private static void Hint(ObsidianCanvas c,float y,string label,uint color=Silver) =>
        c.Text(label,14,y,19,c.Width-28,color);
    private void AutoButton(ObsidianCanvas c,Journal j,float y)
    {
        if (c.Button("one-order","Gather + craft",16,y,205,45,color:Mint,
            hint:"Run this order only. Includes gathering, paid teleports, saved gearsets and the selected turn-in policy."))
            Start(j,true);
        c.Text(c.Width<800?"One order   ·   Paid travel":"This order only   ·   Paid travel, inn crafting and saved gearsets",239,y+22,19,c.Width-254,Silver);
    }
    private void DeliveryControls(ObsidianCanvas c,Journal j,Order o,float y)
    {
        int selected=j.Lists.FindIndex(l=>l.Id==o.SpendList);
        if(editable && o.Farm==null)
        {
            int choice=o.KeepCollectables?1:o.SpendList==Guid.Empty?0:selected<0?2+j.Lists.Count:selected+2;
            string[] options=["Until scrip cap","Keep in bags",..j.Lists.Select(l=>"Spend · "+l.Name),
                ..(choice==2+j.Lists.Count?new[]{"List missing"}:Array.Empty<string>())];
            if(Choice(c,y,"Gather + craft turn-ins",ref choice,options))
            {
                o.KeepCollectables=choice==1;
                o.SpendList=choice>=2 ? j.Lists[choice-2].Id : Guid.Empty;
                if (o.KeepCollectables) o.Delivering=false;
                Changed();
            }
            if(c.Button("rewards","Rewards",16,y+54,152,40,ObsidianIcon.BagCheck))
                OpenRewards(j,o.SpendList);
            string info=o.KeepCollectables?"Pause at the bag reserve.":o.SpendList!=Guid.Empty?
                "Only approved rewards within your list limits.":"Exchange in Mor Dhona   ·   No automatic spending";
            c.Text(info,186,y+74,18,c.Width-204,o.SpendList==Guid.Empty?Silver:Gold);
        }
        else
        {
            var f=j.Farms.Find(f=>f.Id==o.Farm);
            bool active=running?deliveryEnabled:f?.AutoDeliver==true;
            var list=j.Lists.Find(l=>l.Id==DeliveryPlan.List(o,f));
            string policy=!active?"Saved settings":list==null?"Until scrip cap":"Spend · "+list.Name;
            Line(c,y+22,"Turned in · scrips earned",$"{o.Sent:N0}  ·  +{o.Earned:N0}",Mint);
            Line(c,y+72,policy,deliveryCap>0?$"{deliveryFunds:N0} / {deliveryCap:N0} at last check":"",Silver);
        }
    }
    private void Dashboard(ObsidianCanvas c,Journal j)
    {
        var o=j.Orders.FirstOrDefault();
        var r=o==null?null:catalog.All.GetValueOrDefault(o.Recipe);
        string job=player==null?"":Job(player.ClassJob.RowId);
        var place=data?.GetExcelSheet<TerritoryType>().GetRowOrDefault(client!.TerritoryType)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
        Heading(c,"Production",string.IsNullOrEmpty(place)?"Orders, materials and rotations":$"{job}   ·   {place}   ·   {(AtInn?"Inn verified":"Outside inn")}",188);
        if (c.Button("overlay",j.Overlay?"Hide tracker":"Show tracker",c.Width-184,10,180,45,ObsidianIcon.List,j.Overlay?Mint:Silver))
        { j.Overlay=!j.Overlay; Changed(); }
        Metric(c,108,0,"Orders",j.Orders.Count.ToString());
        Metric(c,108,1,"Free slots",stock.Condition>=0?stock.Slots.ToString():"—",stock.Space(j.Reserve)?Ink:Gold);
        Metric(c,108,2,"Equipment",ConditionText,stock.Condition>j.Repair?Mint:Gold);
        if (o==null || r==null)
        {
            var start=Card(c,230,244,"Plan an order",ObsidianIcon.Book);
            Hint(start,97,index is {IsFaulted:true}?"Recipe data unavailable. Reload the plugin.":index!=null?"Reading recipes…":$"{catalog.All.Count:N0} recipes   ·   Choose a quantity and review your ingredients.");
            Hint(start,137,"Crafting stays inside an inn. Nothing starts automatically.");
            if (start.Button("browse","Browse recipes",15,174,224,47,ObsidianIcon.Search,Mint)) settings.Page=2;
            if (c.Button("history","Recent sessions",0,494,219,45,ObsidianIcon.History)) settings.Page=11;
            if(c.Button("restock","Restock rules",232,494,188,45))settings.Page=15;
            End(c,570);return;
        }
        RefreshProviders(Environment.TickCount64);
        bool offer=CanAutomate(j);
        bool artisan=!r.Gathered && (Loaded("Artisan") || requestedArtisan!=null);
        bool delivery=r.Collectable && !o.Maintain;
        bool full=r.Collectable && o.Farm==null && (!delivery || o.KeepCollectables || running && !deliveryEnabled) && stock.Condition>=0 && Plan.Left(o,stock,r)>stock.Slots-j.Reserve;
        bool ingredients=editable && !r.Gathered;
        bool subcrafts=ingredients && plan.Steps.Any(x=>!x.Final && x.Recipe.Hq && !x.Recipe.Collectable);
        bool explainHq=ingredients && j.Craft.Ingredients!=CraftConfig.HqFirst;
        float extra=(offer || automaticOrder && !r.Gathered?58:0)+(artisan?58:0)+(full?39:0)+(ingredients?53:0)
            +(delivery?106:0)+(explainHq?53:0)+(subcrafts?53:0);
        var active=Card(c,230,268+extra,r.Name,ObsidianIcon.Gear);
        int done=o.Maintain?o.Quantity-Plan.Left(o,stock,r):o.Done;
        Line(active,96,$"{Job(r.Job)}  ·  Lv. {r.Level}",$"{done:N0} / {o.Quantity:N0}");
        active.Meter(19,130,c.Width-38,Math.Clamp(done/(float)Math.Max(1,o.Quantity),0,1),Mint);
        Hint(active,164,plan.Error!=""?plan.Error:j.Last,plan.Error!=""?Danger:running && lease.IsHeld?Mint:Gold);
        float buttons=199;
        if (ingredients)
        {
            Choice(active,buttons,"Ingredients",ref j.Craft.Ingredients,CraftEngine.Materials);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Saved for this character. HQ first uses available HQ ingredients at every stage. Custom rotation overrides still apply.");
            buttons+=53;
            if (explainHq)
            {
                if (active.Button("hqFirst","Use HQ first",16,buttons,180,42,color:Mint,
                    hint:"Save HQ first, then normal for this character. This can use HQ items already in your bags."))
                {
                    j.Craft.Ingredients=CraftConfig.HqFirst;
                    Changed("HQ first saved for this character.");
                }
                active.Text("Use HQ stock before normal at every stage",210,buttons+21,19,active.Width-225,Silver);
                buttons+=53;
            }
            if (subcrafts)
            {
                Switch(active,buttons,"Require 100% HQ subcrafts",ref j.Craft.RequireHqSubcrafts);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off aims for the highest achievable quality. On pauses before an HQ-capable subcraft if the predicted minimum is below full quality.");
                buttons+=53;
            }
        }
        if (delivery) { DeliveryControls(active,j,o,buttons); buttons+=106; }
        if (offer || automaticOrder && !r.Gathered)
        {
            if (offer) AutoButton(active,j,buttons);
            else Hint(active,buttons+22,"Gather + craft   ·   Gathering, inn travel and crafting gearsets enabled for this order",Mint);
            buttons+=58;
        }
        if (artisan)
        {
            if (requestedArtisan!=null) Hint(active,buttons+22,"Waiting for Dalamud to switch Artisan…",Gold);
            else if (InTransit || craft!=null)
                Hint(active,buttons+22,"Artisan loaded. Unload it before Workshop starts crafting.",Gold);
            else
            {
                if (active.Button("unload","Unload Artisan",16,buttons,205,45,color:Gold,
                    hint:"Temporarily disable idle Artisan until restart. Restore it from Plugins after production."))
                    ToggleArtisan(false);
                active.Text("Artisan blocks crafting. Unload until game restart.",239,buttons+22,19,c.Width-254,Gold);
            }
            buttons+=58;
        }
        if (full)
        {
            Hint(active,buttons+15,"Collectables need one slot each. This order will pause at your bag reserve.",Gold);
            buttons+=39;
        }
        float w=(c.Width-70)/3;
        if (active.Button("run",running?"Pause":o.Began==null?"Start":"Resume",16,buttons,w,47,running?ObsidianIcon.Pause:ObsidianIcon.Play,offer?Ink:Mint,
            running?"Pause this session.":"Run the queue using saved automation settings."))
        { if (running) Stop("Paused"); else Start(j); }
        if (active.Button("plan","Materials",33+w,buttons,w,47)) settings.Page=3;
        if (active.Button("stop","Stop",50+2*w,buttons,w,47,color:Danger)) Stop("Stopped");
        float selection=!r.Gathered?42:0;
        var box=Card(c,514+extra,453+selection,"Production stages",ObsidianIcon.Layers);
        var s=session??j.History.FirstOrDefault(x=>x.Order==o.Id);
        int shortages=plan.Needs.Values.Count(x=>x.Short>0);
        Line(box,93,"Materials",$"{plan.Needs.Count-shortages} / {plan.Needs.Count} sourced",shortages>0?Gold:Mint);
        Line(box,135,"Storage · gathering · drops",$"{s?.Retrieved??0} · {s?.Gathered??0} · {s?.Drops??0}",Ink);
        Line(box,177,"Crafts · failed",$"{s?.Crafts??0} · {s?.Failed??0}",Ink);
        Line(box,219,"Rotation",engine?.Rotation is {Length:>0} label?label:o.Rotation.Length>0?o.Rotation:"Raphael");
        Line(box,261,"Quality · predicted minimum",engine?.PredictedQuality is int q?
            $"{q} / {engine.MaxQuality}  ·  {engine.MinimumQuality}":"Awaiting solve",engine?.BelowTarget==true?Gold:Silver);
        Line(box,303,"Gil · earned · spent",$"{s?.Gil??0:N0} · +{s?.Earned??0:N0} · −{s?.Spent??0:N0}",Gold);
        var estimate=s is {Crafts:>0}?s.Seconds/s.Crafts*plan.Crafts:0;
        Line(box,344,"Crafts left · estimate",$"{plan.Crafts:N0}  ·  {(estimate>0?$"{estimate/60:N1} min":"—")}",Silver);
        Line(box,385,"Intermediate items · HQ",$"{s?.Intermediate??0:N0}  ·  {s?.IntermediateHq??0:N0}");
        var list=j.Lists.Find(x=>x.Id==(j.Farms.Find(p=>p.Id==o.Farm)?.List??o.SpendList));
        var wishes=(list!=null?list.Items:j.Lists.SelectMany(x=>x.Items)).Where(w=>w.Enabled);
        Line(box,426,"Shopping · received · left",$"{wishes.Sum(x=>(long)x.Purchased):N0} · {wishes.Sum(x=>(long)x.Remaining(stock.Count(x.Item))):N0}",Mint);
        if (!r.Gathered)
        {
            var policy=engine is {Busy:true}?engine.IngredientPolicy:CraftEngine.Materials[Math.Clamp(j.Craft.Ingredients,0,2)];
            Line(box,468,"Ingredients",engine?.SelectedHq is int count?$"{policy}  ·  {count} HQ":policy,Silver);
        }
        if(c.Button("costs","Review costs",0,986+extra+selection,205,46,ObsidianIcon.Layers,Mint))settings.Page=14;
        if(c.Button("restock","Restock rules",217,986+extra+selection,196,46))settings.Page=15;
        if(c.Button("vendors","Material vendors",425,986+extra+selection,231,46))settings.Page=16;
        End(c,1050+extra+selection);
    }
    private bool Reorder<T>(ObsidianCanvas c,Journal j,float y,List<T> list,int i,float width)
    {
        bool moving=false;
        c.Icon(ObsidianIcon.List,23,y+24,25,Silver);
        c.Hit("drag"+i,2,y,43,47,"Drag to change priority");
        if (ImGui.IsItemActivated()) drag=i;
        if (drag>=0 && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.IsMouseHoveringRect(c.Point(0,y),c.Point(c.Width,y+55)))
        { j.Move(list,drag,i); Changed(); drag=-1; moving=true; }
        if (i>0 && c.Button("up"+i,"Up",width-155,y,67,43)) { j.Move(list,i,i-1); Changed(); moving=true; }
        if (i+1<list.Count && c.Button("down"+i,"Down",width-82,y,82,43)) { j.Move(list,i,i+1); Changed(); moving=true; }
        return moving;
    }
    private void Orders(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Production orders",editable?"Drag a row by its handle or move it up and down.":"Stop production and finish Exchange requests to edit.",195);
        if (c.Button("new","New order",c.Width-173,8,168,45,ObsidianIcon.Plus,Mint))
        { draft=null; settings.Page=2; }
        float y=114;
        for (int i=0;i<j.Orders.Count;i++)
        {
            var o=j.Orders[i]; var name=catalog.All.GetValueOrDefault(o.Recipe)?.Name??$"Recipe #{o.Recipe}";
            c.Fill(0,y,c.Width,102,Panel,12);c.Edge(0,y,c.Width,102,i==0?Mint:Rule,12);
            if (orderIcons!=null && catalog.All.GetValueOrDefault(o.Recipe) is {} recipe)
            {
                var before=ImGui.GetCursorScreenPos();
                c.Cursor(52,y+10);
                orderIcons.Draw(SentinelCore.UI.GameIconKind.Item,recipe.Item,new System.Numerics.Vector2(36*c.Scale));
                ImGui.SetCursorScreenPos(before);
            }
            c.Text(name,98,y+28,22,c.Width-279,Ink,true);
            c.Text($"{o.Done} / {o.Quantity}   ·   P{o.Priority}",14,y+77,18,c.Width-285,Silver);
            if (editable)
            {
                if (Reorder(c,j,y+9,j.Orders,i,c.Width-10)) break;
                if (o.Farm==null && o.Sent==0 && !o.Delivering && catalog.All.GetValueOrDefault(o.Recipe)?.Gathered!=true && c.Button("change"+i,"Edit",c.Width-265,y+57,88,36))
                { draft=o with {}; edit=o.Id; preview=null; settings.Page=2; }
                if (c.Button("cancel"+i,deleting==o.Id?"Confirm":"Cancel",c.Width-163,y+57,151,36,color:Danger))
                {
                    if (deleting==o.Id) { j.Orders.Remove(o); Changed(); break; }
                    deleting=o.Id;
                }
            }
            y+=114;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) drag=-1;
        if (j.Orders.Count==0) { Hint(c,y+32,"No orders in the queue.");y+=83; }
        var t=Card(c,y,112+59*j.Templates.Count,"Saved templates",ObsidianIcon.Star);
        float p=77;
        if (j.Templates.Count==0) Hint(t,86,"Save a template from a recipe.");
        foreach(var o in j.Templates)
        {
            t.Text($"{catalog.All.GetValueOrDefault(o.Recipe)?.Name} × {o.Quantity}",15,p+20,20,t.Width-235);
            if (editable && t.Button("queue"+o.Id,"Queue",t.Width-210,p,90,40,color:Mint)) { j.Add(o.Copy()); Changed(); }
            if (editable && t.Button("forget"+o.Id,"Delete",t.Width-110,p,94,40,color:Danger))
            { j.Templates.Remove(o); Changed(); break; }
            p+=59;
        }
        End(c,y+t.Height+12);
    }
    private void Browser(ObsidianCanvas c,Journal j,bool collectable)
    {
        if (draft!=null && catalog.All.TryGetValue(draft.Recipe,out var selected) && (!collectable || selected.Collectable))
        { EditOrder(c,j,draft,selected);return; }
        Heading(c,collectable?"Collectables":"Recipe browser","Search by item, recipe ID or result ID. Choose an alternate recipe here.");
        if (onlyCollectable!=collectable) { onlyCollectable=collectable; results=null; }
        Field(c,108,"Search",()=>{if(ImGui.InputText("##recipe",ref query,65)){ results=null;cursor=0; }});
        if (results==null)
        {
            uint.TryParse(query,out uint key);
            results=catalog.All.Values.Where(r=>(collectable?r.Collectable:!r.Gathered) &&
                (r.Id==key||r.Item==key||r.Name.Contains(query.Trim(),StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        float y=177;
        if (results.Length==0) Hint(c,y+10,index!=null?"Loading recipe data…":"No matching recipes.");
        int i=cursor;
        foreach(var r in results.Skip(cursor).Take(7))
        {
            c.Fill(0,y,c.Width,81,Panel,10);
            c.Text(r.Name,16,y+24,22,c.Width-148,Ink,true);
            c.Text(r.Gathered?$"{Job(r.Job)} · Gathered · {stock.Count(r.Item)} held":$"{Job(r.Job)} {r.Level}  ·  #{r.Id}  ·  Yield {r.Yield}  ·  {stock.Count(r.Item)} held",16,y+56,18,c.Width-151,Silver);
            if (c.Button("select"+i,"Plan",c.Width-118,y+19,103,43,color:Mint))
            {
                if (r.Gathered)
                {
                    draftFarm=new(){Recipe=r.Id, Free=j.Reserve, Inn=j.Inn, AutoDeliver=true};
                    appraisers=null;settings.Page=8;
                }
                else { draft=new(){ Recipe=r.Id,Profile=r.Collectable?2:0 }; edit=Guid.Empty; preview=null; }
            }
            i++;y+=92;
        }
        Pager(c,y,ref cursor,results.Length,7); End(c,y+56);
    }
    private void EditOrder(ObsidianCanvas c,Journal j,Order o,Formula r)
    {
        Heading(c,r.Name,$"{Job(r.Job)} {r.Level}  ·  {r.Parts.Length} ingredients  ·  {r.Yield} per synthesis",148);
        if (c.Button("back","Back",c.Width-133,9,126,44)) {draft=null;return;}
        var box=Card(c,104,540,"Order details",ObsidianIcon.Tune);
        Number(box,77,"Quantity",ref o.Quantity,1);
        Switch(box,127,"Craft until held quantity is reached",ref o.Maintain);
        Number(box,177,"Priority",ref o.Priority,0,10);
        Choice(box,227,"Quality",ref o.Profile,Profiles);
        Number(box,277,"Target collectability",ref o.Target,0,99999);
        if (r.Hq && !r.Collectable || o.RequireHq) Switch(box,327,"Require 100% HQ final items",ref o.RequireHq);
        else Hint(box,349,r.Collectable?"Collectables use a rating instead of HQ.":"This recipe cannot produce HQ items.");
        string[] names=["Automatic",..j.Craft.Rotations.Select(x=>x.Name)];
        int rotation=Array.IndexOf(names,o.Rotation);
        if (Choice(box,377,"Custom rotation",ref rotation,names)) o.Rotation=rotation<1?"":names[rotation];
        int method=(int)o.Source;
        if (Choice(box,427,"Raw materials",ref method,Routes)) o.Source=(Route)method;
        int strategy=(int)o.Strategy;
        if(Choice(box,477,"Acquisition",ref strategy,Modes))o.Strategy=(AcquisitionMode)strategy;
        preview??=Plan.Build(catalog,new(){Orders=[o],Sources=j.Sources},stock);
        var n=preview.Needs.Count;
        var list=Card(c,659,129+41*Math.Min(n,12),$"{preview.Crafts:N0} syntheses  ·  {n} materials",ObsidianIcon.Layers);
        float y=92;
        foreach (var m in preview.Needs.Values.Take(12))
        { Line(list,y,catalog.Name(m.Item),$"{m.Total:N0} need · {m.Held:N0} held · {m.Short:N0} short",m.Short>0?Gold:Mint); y+=41; }
        Hint(list,y,preview.Error!=""?preview.Error:"Preview uses current bags. Materials combines reservations for all orders.");
        y=675+list.Height;
        if (editable)
        {
            float width=(c.Width-24)/3;
            if(c.Button("save",edit==Guid.Empty?"Queue":"Save",0,y,width,46,color:Mint))
            {
                if (edit!=Guid.Empty) j.Orders.RemoveAll(x=>x.Id==edit);
                j.Add(o); draft=null; settings.Page=1; Changed("Order saved. Start from the dashboard.");
            }
            if (c.Button("template","Template",width+12,y,width,46)) { j.Templates.Add(o.Copy()); Changed("Template saved."); }
            if (r.Collectable && c.Button("farm","Scrip farm",width*2+24,y,width,46))
            { draftFarm=new(){Recipe=r.Id, Tier=o.Target, Free=j.Reserve, Inn=j.Inn, AutoDeliver=true}; appraisers=null; settings.Page=8; }
        }
        End(c,y+60);
    }
}
