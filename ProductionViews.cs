using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;
using Lumina.Excel.Sheets;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    
    private string ItemName(uint id) => data?.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? catalog.Name(id);
    private string Where(uint map) => data?.GetExcelSheet<Map>().GetRowOrDefault(map)?.PlaceName.ValueNullable?.Name.ExtractText()?? $"Map #{map}";
    private void LookupAtlas(uint id)
    {
        try { if (!Gate<bool,string>(SentinelCore.Ipc.Production.AtlasLookup,catalog.Name(id))) Tell("Atlas did not find that item."); }
        catch { Tell("Enable Sentinel Atlas for acquisition lookups."); }
    }
    private Material Source(Journal j, uint item)
    {
        if (!j.Sources.TryGetValue(item,out var rule)) j.Sources[item]=rule=new();
        return rule;
    }
    private void Materials(ObsidianCanvas c,Journal j,int page)
    {
        Heading(c,Pages[page].Label,page switch
        {
            4 => "Built-in routes use saved Miner and Botanist gearsets, MappingTheRealm and Lifestream.",
            10 => "Open a saddlebag or select a retainer at a bell to verify contents.",
            _ => all.Error!=""?all.Error:"All orders   ·   Each held item is reserved only once."
        });
        float y=110;
        if (page==4)
        {
            if (c.Button("gather-orders","Gather items",16,y,208,45,ObsidianIcon.Plus,Mint))
                showGatherOrders=true;
            c.Text("Gather materials without a recipe",242,y+22,19,c.Width-255,Silver);
            y+=61;
            string[] modes=["Built-in first","Built-in only","GatherBuddy only"];
            if (editable) Choice(c,y,"Gathering provider",ref j.GatheringProvider,modes);
            else Line(c,y+22,"Gathering provider",modes[Math.Clamp(j.GatheringProvider,0,2)]);
            y+=53;
            Hint(c,y+18,"Fishing, timed nodes and rated collectables need GatherBuddy or manual gathering.");
            y+=45;
        }
        if(page!=3)
        {
            if (editable)
            {
                if (page==4) Switch(c,y,"Gather missing ingredients on Start and Resume",ref j.AutoGather);
                else
                {
                    Switch(c,y,"Retrieve verified whole stacks",ref j.AutoStorage);
                    if(j.AutoStorage)
                    {
                        y+=56;
                        Switch(c,y,"Open saddlebags for linked Leves batches",ref j.OpenLeveSaddle);
                    }
                }
            }
            else if (page==4) Hint(c,y+22,"Gathering "+(automaticOrder||j.AutoGather?"on":"off")+"   ·   "+j.Last,Gold);
            else Hint(c,y+22,j.Last,Gold);
            y+=62;
            if (page==4 && CanAutomate(j)) { AutoButton(c,j,y); y+=62; }
        }
        if(page==10)
        {
            Hint(c,y+14,LocateBell()?bellHint:"No targetable bell in view.",Silver);y+=49;
        }
        if (all.Needs.Count==0)
        {
            Hint(c,y+34,"Queue an order to see materials.");
            if (c.Button("recipes","Recipe browser",16,y+78,212,44,ObsidianIcon.Book,Mint)) settings.Page=2;
            End(c,y+145);return;
        }
        if(!all.Needs.TryGetValue(material,out var selected))
        {
            selected=all.Needs.Values.FirstOrDefault(x=>x.Short>0)??all.Needs.Values.First();
            material=selected.Item;storageTime=0;
        }
        var box=Card(c,y,page==3?421:232,catalog.Name(material),ObsidianIcon.Layers);
        Line(box,96,$"Need {selected.Total} · Held {stock.Count(material)}",$"Reserved {selected.Held}  ·  To source {selected.Short}",selected.Short>0?Gold:Mint);
        if (page==3)
        {
            if (editable)
            {
                var rule=Source(j,material);
                var key=(int)rule.Method;
                if (Choice(box,122,"Acquisition",ref key,Routes)) rule.Method=(Route)key;
                Number(box,170,"Minimum to keep",ref rule.Keep);
                Switch(box,220,"Protect this ingredient",ref rule.Protected);
                if (catalog.ByItem.TryGetValue(material,out var recipes))
                {
                    var i=Math.Max(0,recipes.FindIndex(r=>r.Id==rule.Recipe));
                    if (Choice(box,266,"Recipe",ref i,recipes.Select(r=>$"{Job(r.Job)} {r.Level} · #{r.Id} · Yield {r.Yield}").ToArray()))
                    { rule.Recipe=recipes[i].Id;rule.Method=Route.Craft; }
                }
                else Hint(box,286,"Choose a source or leave on Auto for approved providers.");
            }
            else Hint(box,143,"Pause production to change sources.");
            if(editable)
            {
                var ceiling=Source(j,material);
                Number(box,364,"Unit cap · 0 inherits",ref ceiling.MaxUnit,0,999999999);
            }
            if(box.Button("vendors","Find vendors",403,312,172,40))
            {
                try { if(!Gate<bool,uint>(SentinelCore.Ipc.Production.VendorSearch,material))Tell("No Exchange results available."); }
                catch {Tell("Enable Sentinel Exchange for vendor search.");}
            }
            if(box.Button("autoBuy","Permissions",586,312,169,40))settings.Page=16;
            if (box.Button("atlas","Atlas",15,312,117,40,ObsidianIcon.Map)) LookupAtlas(material);
            if (box.Button("buy","Shop",144,312,118,40,ObsidianIcon.Bag))
            {marketQuery=catalog.Name(material);offset=0;SearchMarket();settings.Page=9;}
            if (box.Button("hunt","Hunt",274,312,118,40,ObsidianIcon.Target)) settings.Page=5;
        }
        else if (page==4)
        {
            var locations=catalog.Nodes.GetValueOrDefault(material)??[];
            Hint(box,141,HasNative(material)?$"Built-in route available   ·   {catalog.NativeSites[material][0].Area}":
                locations.FirstOrDefault()??"Check GatherBuddy or gather this material manually.");
            Hint(box,184,locations.ElementAtOrDefault(1)??"Inventory targets include held and reserved items.");
        }
        else
        {
            if (storageTime<Environment.TickCount64)
            {
                storageTime=Environment.TickCount64+5000;
                try
                {
                    var text=Gate<string,uint>(SentinelCore.Ipc.Production.Stock,material);
                    var rows=JsonConvert.DeserializeObject<SentinelCore.Ipc.Production.Observation[]>(text);
                    storageHint=rows is {Length:>0}?string.Join(" · ",rows.Take(8).Select(x=>$"{x.Location} × {x.Count}")):"No observations";
                }
                catch { storageHint="Enable Sentinel Inventory to view remembered locations."; }
            }
            Hint(box,142,storageHint);
            Hint(box,186,"Remembered quantities are never credited or moved without a live check.",Gold);
        }
        y+=box.Height+18;
        foreach(var n in all.Needs.Values.Skip(cursor).Take(7))
        {
            bool active=n.Item==material;
            c.Fill(0,y,c.Width,74,Panel,10);c.Edge(0,y,c.Width,74,active?Mint:Rule,10);
            c.Text(catalog.Name(n.Item),16,y+22,21,c.Width-176,Ink,true);
            c.Text($"{n.Held}/{n.Total} reserved   ·   {n.Planned} planned   ·   {n.Route}",16,y+52,18,c.Width-62,Silver);
            c.Text(n.Short==0?"Covered":$"{n.Short:N0} short",c.Width-171,y+23,20,151,n.Short>0?Gold:Mint,align:1);
            if (c.Hit("material"+n.Item,0,y,c.Width,74)) {material=n.Item;storageTime=0;}
            y+=84;
        }
        Pager(c,y,ref cursor,all.Needs.Count,7);
        y+=62;
        if (page==3 && all.Steps.Count>0)
        {
            var count=Math.Min(48,all.Steps.Count);
            var steps=Card(c,y,88+41*count,"Craft sequence",ObsidianIcon.List);
            float pos=95;
            foreach(var step in all.Steps.Take(count))
            {
                Line(steps,pos,step.Recipe.Name,$"{Job(step.Recipe.Job)} {step.Recipe.Level}  ·  {step.Crafts} × {step.Recipe.Yield}",step.Final?Mint:Silver);
                pos+=41;
            }
            y+=steps.Height;
        }
        End(c,y+12);
    }
    private void Monsters(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Monster farming","FFXIV Teamcraft   ·   Select an ingredient and a local hunt target.");
        var list=all.Needs.Keys.Where(x=>DropTable.ByItem.Contains(x)).ToList();
        if(!list.Contains(material) && list.Count>0) material=list[0];
        float y=113;
        if (list.Count>0)
        {
            int sel=list.IndexOf(material);
            if(Choice(c,y,"Ingredient",ref sel,list.Select(catalog.Name).ToArray())) {material=list[sel];cursor=0;}
            y+=60;
            var choices=DropTable.ByItem[material].GroupBy(x=>(x.Map,x.NameId)).Select(g=>g.First()).ToArray();
            var rule=Source(j,material);
            foreach(var mob in choices.Skip(cursor).Take(5))
            {
                string name=data?.GetExcelSheet<BNpcName>().GetRowOrDefault(mob.NameId)?.Singular.ExtractText()??$"Target #{mob.NameId}";
                c.Fill(0,y,c.Width,76,Panel,10);
                c.Text($"{name} · Lv. {mob.Level}",14,y+21,22,c.Width-211,Ink,true);
                c.Text($"{Where(mob.Map)} ({mob.X:N1}, {mob.Y:N1})",14,y+51,18,c.Width-211,Silver);
                if(c.Button("map"+mob.Map+":"+mob.NameId,"Map",c.Width-205,y+17,77,41)) ShowDrop(mob);
                bool chosen=rule.Monster==mob.NameId && rule.Method==Route.Monster;
                if(editable && c.Button("target"+mob.Map+":"+mob.NameId,chosen?"Selected":"Use",c.Width-118,y+17,108,41,color:chosen?Mint:Ink))
                { rule.Method=Route.Monster;rule.Monster=mob.NameId;Changed(); }
                y+=86;
            }
            Pager(c,y,ref cursor,choices.Length,5); y+=60;
        }
        else {Hint(c,y+12,"No mapped drops for current materials. Additional sources may exist."); y+=47;}
        if(!editable) {Hint(c,y+24,j.Last,Mint);End(c,y+85);return;}
        var box=Card(c,y,660,"Combat and companion",ObsidianIcon.Target);
        Switch(box,74,"Allow local combat for selected materials",ref j.AutoHunt);
        Switch(box,122,"Approach nearby targets with MappingTheRealm",ref j.Approach);
        Number(box,172,"Combat job ID",ref j.CombatJob,1,99);
        int gear=j.Gearsets.GetValueOrDefault((uint)j.CombatJob);
        if(Number(box,222,"Gearset · 0 manual",ref gear,0,100)) j.Gearsets[(uint)j.CombatJob]=gear;
        Field(box,272,"Action IDs by priority",()=>{if(ImGui.InputText("##actions",ref j.Actions,115)) Changed();});
        Number(box,322,"Range in yalms",ref j.Range,2,22);
        Number(box,372,"Maximum targets",ref j.MaxKills,1,999);
        Number(box,422,"Maximum minutes",ref j.Minutes,1,180);
        Switch(box,472,$"Summon companion   ·   {stock.Count(Green)} Greens",ref j.Greens);
        Switch(box,522,"Continue alone when unavailable",ref j.AllowAlone);
        Choice(box,572,"Stance",ref j.Stance,["Keep current","Free","Defender","Attacker","Healer"]);
        End(c,y+box.Height+17);
    }
    private void History(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Production history","Sessions are grouped by start time in UTC.");
        Choice(c,106,"Period",ref period,["Today","Week","Month","All sessions"]);
        var today=Clock().UtcDateTime.Date;
        var from=period switch{0=>today,1=>today.AddDays(-((int)today.DayOfWeek+6)%7),2=>today.AddDays(1-today.Day),_=>DateTime.MinValue};
        var rows=j.History.Where(s=>s.At.UtcDateTime>=from).ToArray();
        var duration=rows.Sum(x=>x.Seconds);
        Metric(c,171,0,"Crafts",rows.Sum(x=>x.Crafts).ToString());
        Metric(c,171,1,"HQ results",rows.Sum(x=>x.Hq).ToString(),Ink);
        Metric(c,171,2,"Scrips per hour",duration>0?$"{rows.Sum(x=>x.Earned)*3600d/duration:N0}":"—",Gold);
        float y=296;
        foreach(var s in rows.Skip(cursor).Take(4))
        {
            var box=Card(c,y,349,s.Name,ObsidianIcon.History);
            Hint(box,93,$"{s.At.LocalDateTime:g}  ·  {TimeSpan.FromSeconds(s.Seconds):g}  ·  {(s==session?"Running":s.Outcome)}",s==session?Mint:Silver);
            Line(box,137,"Items · HQ · failed",$"{s.Items} · {s.Hq} · {s.Failed}");
            Line(box,181,"Gathered · retrieved",$"{s.Gathered} · {s.Retrieved}",Ink);
            Line(box,224,"Defeats · drops",$"{s.Monsters} · {s.Drops}",Ink);
            Line(box,268,"Gil · bought · currency",$"{s.Gil:N0} · {s.Purchases} · +{s.Earned} / −{s.Spent}",Gold);
            Line(box,311,"Collectability",s.Ratings.Count>0?string.Join(", ",s.Ratings.Select(x=>$"{x.Key} × {x.Value}")):"—",Silver);
            y+=365;
        }
        if(rows.Length==0)Hint(c,y+24,"No sessions for this period.");
        Pager(c,y,ref cursor,rows.Length,4);End(c,y+70);
    }
    private void Plugins(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Plugins","Each order uses only enabled routes. Keep competing automation paused.");
        RefreshProviders(Environment.TickCount64);
        float y=103;
        if (j.Leves is {} batch)
        {
            Hint(c,y+18,$"Leves · {batch.State} · {batch.Done:N0}/{batch.Total:N0} products · {batch.Spent:N0} gil", Mint);
            Hint(c,y+52,batch.Message);
            if (!running && j.Pending==null && c.Button("detach-leves","Cancel Leves batch",12,y+76,256,42,color:Danger))
                CancelBatch(j,batch);
            y+=running?90:132;
        }
        if (!running)
        {
            Switch(c,y,"Allow Leves batches after local orders finish",ref j.AllowLeveOrders);
            y+=63;
        }
        if(!running && Guarded.Any(Loaded))
        {
            Switch(c,y,"Leves and Scheduler are paused for this session",ref confirmedIdle);
            y+=63;
        }
        if (!running && artisanUnloaded && requestedArtisan==null)
        {
            if (c.Button("restore-artisan","Restore Artisan",14,y,210,44,color:Mint)) ToggleArtisan(true);
            y+=60;
        }
        c.Cursor(0,y);
        var order=j.Orders.FirstOrDefault();
        var route=ProductionRoute.For(j,automaticOrder);
        var item=order==null?null:catalog.All.GetValueOrDefault(order.Recipe);
        bool gathering=route.Gather && plan.Needs.Values.Any(x=>x.Short>0 && GatherRoute(x.Route)) || item?.Gathered==true;
        bool fallback=gathering && (j.GatheringProvider==2 || j.GatheringProvider==0 &&
            (item is { Gathered:true } && !HasNative(item.Item) || plan.Needs.Values.Any(x=>x.Short>0 && GatherRoute(x.Route) && !HasNative(x.Item))));
        bool needsMtr=j.Vendors.Enabled && j.Vendors.Travel || deliveryEnabled || gathering && j.GatheringProvider!=2 || j.AutoHunt && j.Approach;
        SentinelCore.Navigation.MtrDependency.Draw(pi,c.Scale,
            "Used for built-in gathering, local monster approaches, appraisal and scrip trips.",needsMtr,nav);
        var peers=new (string Id,bool Need,string Description)[]
        {
            ("SentinelHub",false,"Readiness checks and gear repair while Workshop releases control."),
            ("SentinelInventory",false,"Last observed storage locations. Actual transfers require open containers."),
            ("SentinelExchange",j.Vendors.Enabled || deliveryEnabled || order?.Farm!=null || j.BuyMaterials && plan.Needs.Values.Any(x=>x.Route==Route.Exchange),"Fixed gil shops, scrip shopping and collectable turn-ins. Use a current Exchange for ingredient purchases."),
            ("GatherBuddyReborn",fallback,j.GatheringProvider==1?"Built-in only. GatherBuddy will not start.":"Optional for ordinary nodes. Handles fishing, timed nodes and gathered collectables."),
            ("Lifestream",j.Vendors.Enabled && j.Vendors.Travel || deliveryEnabled || gathering || route.Inn && order!=null && !AtInn,"Travel to gathering areas, inn rooms and Revenant’s Toll. Teleport fees apply."),
            ("vnavmesh",false,"Only GatherBuddy Reborn may need this for external automatic gathering."),
            ("SentinelAtlas",false,"Find an ingredient or explore a territory."),
            ("Artisan",false,"Separate crafting provider. Disable before automatic crafting.")
        };
        foreach(var (id,required,hint) in peers)
        {
            bool on=Loaded(id);
            if (id=="Artisan" && on)
            {
                SentinelStatusCard.Draw(id,id,"CRAFTING CONFLICT",SentinelCardTone.Warning,c.Scale,
                    "Use Unload Artisan on Dashboard before Workshop crafts. Restore it here after production.");
                continue;
            }
            SentinelStatusCard.DrawPlugin(id,id.Replace("Sentinel","Sentinel "),on?"LOADED":providers.ContainsKey(id)?"INACTIVE":"MISSING",on,required,c.Scale,hint);
        }
        End(c,(ImGui.GetCursorScreenPos().Y-c.Origin.Y)/c.Scale+10);
    }
    private void Options(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Settings","Start and Resume use these settings. Use /sworkshop stop at any time.");
        if (!editable) {Hint(c,127,"Stop the order and resolve Exchange before changing settings.");End(c,199);return;}
        var t=Card(c,106,471,"Production safeguards",ObsidianIcon.Shield);
        Number(t,74,"Free slot reserve",ref j.Reserve,0,139);
        Number(t,123,"Repair threshold %",ref j.Repair,1,99);
        Number(t,172,"Dark Matter reserve",ref j.DarkMatter,0,999);
        Number(t,221,"Stall limit · minutes",ref j.StallMinutes,1,240);
        Switch(t,270,"Use Lifestream for inn travel",ref j.AutoInn);
        Choice(t,319,"Preferred inn",ref j.Inn,InnNames);
        Choice(t,368,"Alternative",ref j.AltInn,["None",..InnNames.Skip(1)]);
        Switch(t,417,"Lock tracker position",ref j.Lock);
        t=Card(c,592,245,"Job switching",ObsidianIcon.Gear);
        Switch(t,73,"Equip configured gearsets",ref j.AutoGear);
        Choice(t,126,"Job",ref gear,Jobs);
        var key=(uint)gear+8;
        int g=j.Gearsets.GetValueOrDefault(key);
        if (Number(t,181,"Gearset · 0 manual",ref g,0,100)) j.Gearsets[key]=g;
        Hint(c,875,"Built-in gathering can find saved MIN and BTN sets. Hub repair thresholds take priority.",Silver);
        End(c,908);
    }
}
