using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelWorkshop;

internal sealed partial class Feature
{
    private static readonly string[] Modes=["Automatic","Gather First","Purchase First","Craft First",
        "Lowest Cost","Fastest Completion","Self-Sufficient","Custom"];
    private bool confirmSession;
    private void Suppliers(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Material vendors","Character permissions · Automatic chooses sources. Spending requires separate approval.");
        var o=j.Orders.FirstOrDefault();
        var v=j.Vendors;
        long paid=o==null?0:VendorPolicy.Applied(j,o), reserved=o==null?0:VendorPolicy.Reserved(j,o);
        var first=vendorTrip?.Seller??authorization??stops.Values.FirstOrDefault();
        var state=Card(c,105,367,"Workshop · "+(o==null?"No order":catalog.All.GetValueOrDefault(o.Recipe)?.Name??"Production"),ObsidianIcon.Layers);
        long left=Math.Max(0,Math.Min(j.GilLimit-j.GilSpent,v.SessionLimit-v.Debited));
        Line(state,93,"Acquisition",o==null?"Automatic":Modes[Math.Clamp((int)o.Strategy,0,7)]);
        Line(state,132,"Destination",first==null?"—":Clean(first.Vendor+" · "+first.Travel,48));
        Line(state,171,"NPC gil · fare reserved",$"{paid-reserved:N0} · {reserved:N0}");
        Line(state,210,"Order left · session left",$"{Math.Max(0,v.OrderLimit-paid):N0} · {left:N0}",Gold);
        Line(state,249,"Projected stops · gil",stops.Count>0?$"{stops.Values.Select(x=>x.Npc).Distinct().Count()} · ~{priceEstimate:N0}":"Awaiting verified quotes");
        Hint(state,286,supplyReason.Length>0?supplyReason:j.Last,Gold);
        if(state.Button("shopping","Review receipts",15,310,210,42))settings.Page=9;
        if(state.Button("replan","Recalculate",240,310,181,42))
        {quoteCache.Clear();faresUntil=0;dirty=true;}
        if(state.Button("materials","Materials",434,310,165,42))settings.Page=3;
        if(state.Button("health","Plugins",612,310,152,42))settings.Page=12;
        float y=489;
        if(editable)
        {
            var form=Card(c,y,783,"Permissions and limits · gil only",ObsidianIcon.Tune);
            Switch(form,71,"Request approved materials while producing",ref j.BuyMaterials);
            Switch(form,121,"Authorize automatic NPC gil purchases for missing ingredients",ref v.Enabled);
            Switch(form,171,"Allow vendor travel, mounting and flight",ref v.Travel);
            Switch(form,221,"Allow partially affordable quantities",ref v.Partial);
            Switch(form,271,"Allow rounding up to a whole vendor bundle",ref v.Round);
            int total=(int)Math.Clamp(j.GilLimit,0,int.MaxValue);
            if(Number(form,321,"Total shopping limit",ref total,0,int.MaxValue))j.GilLimit=total;
            Number(form,371,"Per order",ref v.OrderLimit,0,999999999);
            Number(form,421,"Per session",ref v.SessionLimit,0,999999999);
            Number(form,471,"Per ingredient unit",ref v.UnitLimit,0,999999999);
            Number(form,521,"Minimum wallet",ref v.MinGil,0,999999999);
            Number(form,571,"Per teleport",ref v.MaxFare,0,99999);
            Hint(form,649,$"{j.GilSpent:N0} total allocated · {v.Debited:N0} this session · {v.Fares:N0} fare reserved",Gold);
            if(form.Button("resetSession",confirmSession?"Confirm new session":"New session",15,681,242,43))
            {
                if(confirmSession){v.Debited=v.Fares=0;confirmSession=false;Changed("Session reset. Order and total limits retained.");}
                else confirmSession=true;
            }
            if(confirmSession && form.Button("cancelSession","Cancel",272,681,146,43))confirmSession=false;
            Hint(form,751,"Session survives pauses and restarts. Set lower per-item prices in Materials.");
            y+=798;
            Switch(c,y,"Open saddlebags for regular orders when storage is enabled",ref v.OpenSaddle);y+=50;
            Switch(c,y,"Continue the queue after automatic turn-ins using saved settings",ref j.ContinueProduction);y+=50;
        }
        else { Hint(c,y+22,"Pause and reconcile outstanding orders before editing permissions.");y+=60; }
        Hint(c,y+19,"All spending limits apply. Zero blocks paid purchases. Manual material entries keep their review step.");y+=39;
        Hint(c,y+19,"Only fixed gil shops support automatic material purchases. Market Board purchases stay off.");y+=39;
        Hint(c,y+19,"Scrip rewards follow their separate shopping list. Teleport reserves include the maximum inn fare.");y+=48;
        foreach(var n in plan.Needs.Values.Where(x=>x.Short>0))
        {
            string source=stops.TryGetValue(n.Item,out var row)?$"{row.Vendor} · {row.Cost:N0} gil × {row.Yield}":n.Route.ToString();
            Line(c,y+17,$"{catalog.Name(n.Item)} × {n.Short:N0}",source);y+=41;
        }
        End(c,y+15);
    }
}
