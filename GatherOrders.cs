using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

internal static class GatherOrder
{
    internal static Formula[] Find(Recipes catalog,string query)
    {
        string text=query.Trim();
        bool numeric=uint.TryParse(text,out uint id);
        return catalog.All.Values
            .Where(r=>r.Gathered && !r.Collectable &&
                (numeric ? r.Item==id : r.Name.Contains(text,StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r=>r.Name.Equals(text,StringComparison.OrdinalIgnoreCase))
            .ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(r=>r.Item).ToArray();
    }

    internal static bool Credit(Order order,Formula item,int gain)
    {
        if (gain<=0 || !item.Gathered || item.Collectable || order.Recipe!=item.Id || order.Farm!=null ||
            order.Maintain || order.Done<0 || order.Done>=order.Quantity) return false;
        order.Done+=Math.Min(gain,order.Quantity-order.Done);
        return true;
    }

    // Absolute inventory limits for crystals and unique items differ from
    // ordinary stack sizes. Only ask for a batch the current bags can hold.
    internal static int Batch(int remaining,int held,int slots,int reserve,uint stackSize,bool unique,byte filterGroup)
    {
        if (remaining<=0 || held<0 || reserve<0 || slots<=reserve || stackSize==0) return 0;
        long room = filterGroup switch
        {
            11 => 9999-held,
            18 => 1-held,
            _ when unique => 1-held,
            _ => (long)(slots-reserve)*stackSize + (stackSize-held%stackSize)%stackSize
        };
        return (int)Math.Clamp(room,0,remaining);
    }
}

internal sealed partial class Feature
{
    private string gatherQuery="";
    private int gatherAmount=1, gatherOffset;
    private Formula[]? gatherMatches;
    private Recipes? gatherCatalog;
    private ulong gatherCharacter;

    private void GatheringOrders(ObsidianCanvas c,Journal j)
    {
        if (gatherCharacter!=character)
        {
            gatherCharacter=character;
            gatherQuery="";
            gatherAmount=1;
            gatherMatches=null;
        }
        Heading(c,"Gathering orders","Queue a fixed number of new items. Start gathering on the dashboard.",320);
        if (c.Button("gather-back","Back",c.Width-302,8,112,45)) showGatherOrders=false;
        if (c.Button("collectables","Collectables",c.Width-176,8,172,45,ObsidianIcon.Star))
        { draft=null; query=""; settings.Page=7; }
        var box=Card(c,108,226,"Find a material or fish",ObsidianIcon.Search);
        Field(box,76,"Name or item ID",()=>
        {
            if (ImGui.InputText("##gather-find",ref gatherQuery,80)) gatherMatches=null;
        });
        Number(box,127,"Quantity to gather",ref gatherAmount,1);
        Hint(box,198,editable
            ? "Existing stock is excluded. Free space and resume at your bag reserve."
            : "Pause production and finish any pending transfer to queue more items.",editable?Silver:Gold);
        if (gatherMatches==null || gatherCatalog!=catalog)
        {
            gatherCatalog=catalog;
            gatherMatches=GatherOrder.Find(catalog,gatherQuery);
            gatherOffset=0;
        }
        float y=351;
        if (gatherMatches.Length==0)
        {
            Hint(c,y+24,index!=null?"Loading gathering data…":"No matching materials or fish. Check Collectables for rated items.");
            End(c,y+86);
            return;
        }
        const int rows=6;
        foreach (var r in gatherMatches.Skip(gatherOffset).Take(rows))
        {
            float textWidth=c.Width-175;
            string level=r.Level>0?$"  ·  Lv. {r.Level}":"";
            c.Fill(0,y,c.Width,98,Panel,11);
            c.Edge(0,y,c.Width,98,Rule,11);
            c.Text(r.Name,16,y+24,22,textWidth,Ink,true);
            bool builtIn=catalog.NativeSites.ContainsKey(r.Item);
            string route=j.GatheringProvider==2?"GatherBuddy":builtIn?"Built-in route":
                j.GatheringProvider==1?"No built-in route":"Needs GatherBuddy";
            c.Text($"{Job(r.Job)}{level}  ·  #{r.Item}  ·  {stock.Count(r.Item):N0} held  ·  {route}",
                16,y+51,18,textWidth,!builtIn && j.GatheringProvider==1?Gold:Silver);
            c.Text(catalog.Nodes.GetValueOrDefault(r.Item)?.FirstOrDefault() ??
                (r.Job==18?"Check bait and fishing windows.":"Check the Gathering Log for locations."),
                16,y+77,17,textWidth,Silver);
            if (editable && c.Button($"queue-gather{r.Item}","Queue",c.Width-143,y+26,126,45,ObsidianIcon.Plus,Mint))
            {
                j.Add(new(){Recipe=r.Id,Quantity=gatherAmount,Source=r.Job==18?Route.Fishing:Route.Gather});
                Changed($"Queued {r.Name} × {gatherAmount:N0}. Start on the dashboard.");
                settings.Page=1;
            }
            y+=108;
        }
        Pager(c,y,ref gatherOffset,gatherMatches.Length,rows);
        End(c,y+58);
    }

    // Only deltas observed during the active gathering run advance this order.
    // Reopening the queue after moving a stack must neither erase nor invent gains.
    private void CreditOrdinary(Journal j,int gain)
    {
        j.LifetimeGathered+=gain;
        if (j.Orders.FirstOrDefault() is not {} order || session?.Order!=order.Id ||
            !catalog.All.TryGetValue(order.Recipe,out var item)) return;
        if (GatherOrder.Credit(order,item,gain)) Changed();
    }

    private void CaptureOrdinary()
    {
        if (runId==null || !Live || Unsafe || Book is not {} j || j.Orders.FirstOrDefault() is not {} order ||
            order.Farm!=null || session==null || session.Order!=order.Id ||
            catalog.All.GetValueOrDefault(order.Recipe) is not {Gathered:true,Collectable:false}) return;
        var bags=framework?.IsInFrameworkUpdateThread==true ? ReadStock()??stock : stock;
        gatherBatch.Observe(bags,out int gain,GatherGain);
        if (gain<=0) return;
        session.Gathered+=gain;
        CreditOrdinary(j,gain);
    }

    private void GatherOrdinary(Journal j,Order order,Formula formula,long now)
    {
        int remaining=order.Quantity-order.Done;
        if (remaining<=0) { FinishOrder(j,order,"Gathering order complete"); return; }
        if (condition![ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.Occupied] ||
            condition[ConditionFlag.Casting] || condition[ConditionFlag.Gathering] ||
            condition[ConditionFlag.OccupiedSummoningBell] || Window("InventoryBuddy"))
        { lease.Release(); Status("Finish the current interaction to gather."); return; }
        if (data?.GetExcelSheet<Item>().GetRowOrDefault(formula.Item) is not {} item)
        { Stop("Gathering item unavailable. Check the order."); return; }
        int count=GatherOrder.Batch(remaining,stock.Count(formula.Item),stock.Slots,j.Reserve,
            item.StackSize,item.IsUnique,item.FilterGroup);
        if (count<=0)
        {
            Stop(stock.Space(j.Reserve) ? $"At the {formula.Name} holding limit. Move a stack and resume."
                : "Bag reserve reached. Free space and resume gathering.");
            return;
        }
        var need=new Need(formula.Item){Short=count,Route=formula.Job==18?Route.Fishing:Route.Gather};
        if (Gather([need],now)) return;
        lease.Release();
        Status($"{formula.Name} × {remaining:N0} · {gatherHint}");
    }
}
